using System.Collections.Concurrent;
using NSubstitute;
using Shared.Input;
using Shared.Logging;
using Shared.Networking;
using Shared.Networking.Messages;
using Shared.Networking.WebSockets;
using Shared.Replication;
using Shared.Scheduling;
using Shared.Settings;
using Xunit;

namespace SharedUnitTests.Networking
{
    /// <summary>In-memory socket pair: what one end sends, the other receives.</summary>
    internal sealed class LoopbackSocket : IWebSocketConnection
    {
        private readonly ConcurrentQueue<byte[]> _inbox = new();
        public LoopbackSocket? Peer { get; private set; }
        public bool IsOpen { get; private set; } = true;
        public string? CloseReason { get; private set; }
        public int PendingSendCount { get; set; }
        public int SentFrames { get; private set; }

        public static (LoopbackSocket a, LoopbackSocket b) Pair()
        {
            var a = new LoopbackSocket();
            var b = new LoopbackSocket();
            a.Peer = b;
            b.Peer = a;
            return (a, b);
        }

        public void Send(byte[] payload)
        {
            if (!IsOpen) return;
            SentFrames++;
            Peer?._inbox.Enqueue(payload);
        }

        public bool TryReceive(out byte[] payload) => _inbox.TryDequeue(out payload!);

        public void Close()
        {
            if (!IsOpen) return;
            IsOpen = false;
            CloseReason = "closed";
            if (Peer is { IsOpen: true }) Peer.Close();
        }

        public void Dispose() => Close();
    }

    internal sealed class LoopbackFactory : IWebSocketClientFactory
    {
        private readonly IWebSocketConnection _connection;
        public Uri? LastUri { get; private set; }
        public LoopbackFactory(IWebSocketConnection connection) => _connection = connection;

        public Task<IWebSocketConnection> ConnectAsync(Uri uri, CancellationToken cancellationToken)
        {
            LastUri = uri;
            return Task.FromResult(_connection);
        }
    }

    public class WebSocketTransportTests
    {
        private static MessageFactory CreateMessageFactory()
        {
            var registry = new ComponentTypeRegistry();
            return new MessageFactory(new BinaryComponentSerializer(registry), registry);
        }

        private static (WebSocketMessageSender sender, WebSocketPeerRegistry registry) SenderFor(int peerId, IWebSocketConnection socket)
        {
            var registry = new WebSocketPeerRegistry();
            registry.Add(peerId, socket);
            return (new WebSocketMessageSender(registry, Substitute.For<ILogger>()), registry);
        }

        private static (WebSocketMessageReceiver receiver, WebSocketPeerRegistry registry) ReceiverFor(int peerId, IWebSocketConnection socket)
        {
            var registry = new WebSocketPeerRegistry();
            registry.Add(peerId, socket);
            return (new WebSocketMessageReceiver(registry, CreateMessageFactory(), Substitute.For<ILogger>()), registry);
        }

        [Fact]
        public void SendAndReceive_RoundTripsMessageWithReceiverPeerId()
        {
            var (a, b) = LoopbackSocket.Pair();
            var (sender, _) = SenderFor(7, a);
            var (receiver, _) = ReceiverFor(3, b);
            PlayerShotMessage? received = null;
            var receivedFrom = -1;
            receiver.RegisterMessageHandler<PlayerShotMessage>("t", (peerId, msg) => { receivedFrom = peerId; received = msg; });

            var id = Guid.NewGuid();
            sender.SendMessage(7, MessageType.PlayerShot, new PlayerShotMessage { Tick = 42u, PredictedProjectileId = id }, ChannelType.ReliableOrdered);
            receiver.Poll();

            Assert.NotNull(received);
            Assert.Equal(3, receivedFrom);
            Assert.Equal(42u, received!.Tick);
            Assert.Equal(id, received.PredictedProjectileId);
        }

        [Fact]
        public void Unreliable_IsDroppedWhenPeerSendQueueIsBackedUp_ReliableIsNot()
        {
            var (a, _) = LoopbackSocket.Pair();
            var (sender, _) = SenderFor(1, a);
            a.PendingSendCount = WebSocketMessageSender.MaxPendingForUnreliable;

            sender.SendMessage(1, MessageType.PlayerMovement, new PlayerMovementMessage(), ChannelType.Unreliable);
            Assert.Equal(0, a.SentFrames);

            sender.SendMessage(1, MessageType.PlayerMovement, new PlayerMovementMessage(), ChannelType.ReliableOrdered);
            Assert.Equal(1, a.SentFrames);
        }

        [Fact]
        public void Poll_RemovesClosedPeerAndRaisesPeerClosed()
        {
            var (a, b) = LoopbackSocket.Pair();
            var (receiver, registry) = ReceiverFor(9, b);
            var closed = new List<int>();
            receiver.PeerClosed += closed.Add;

            a.Close();
            receiver.Poll();

            Assert.Equal(new[] { 9 }, closed);
            Assert.Equal(0, registry.Count);
        }

        [Fact]
        public void Broadcast_ReachesEveryRegisteredPeer()
        {
            var (a1, b1) = LoopbackSocket.Pair();
            var (a2, b2) = LoopbackSocket.Pair();
            var registry = new WebSocketPeerRegistry();
            registry.Add(WebSocketPeerIds.Base, a1);
            registry.Add(WebSocketPeerIds.Base + 1, a2);
            var sender = new WebSocketMessageSender(registry, Substitute.For<ILogger>());

            sender.BroadcastMessage(MessageType.PlayerMovement, new PlayerMovementMessage(), ChannelType.ReliableOrdered);

            Assert.True(b1.TryReceive(out _));
            Assert.True(b2.TryReceive(out _));
        }

        [Theory]
        [InlineData("multiplayer-prototype.fly.dev", 9050, "k", "ws://multiplayer-prototype.fly.dev:9050/ws?key=k")]
        [InlineData("wss://multiplayer-prototype.fly.dev/ws", 9050, "your-secret-key", "wss://multiplayer-prototype.fly.dev/ws?key=your-secret-key")]
        [InlineData("ws://127.0.0.1:8080/ws?x=1", 0, "k", "ws://127.0.0.1:8080/ws?x=1&key=k")]
        [InlineData("ws://127.0.0.1:8080/ws", 0, "", "ws://127.0.0.1:8080/ws")]
        public void BuildUri_HandlesHostsAndFullUrls(string address, int port, string secret, string expected)
        {
            Assert.Equal(expected, WebSocketNetworkingClient.BuildUri(address, port, secret).ToString());
        }

        [Fact]
        public async Task ConnectAsync_CompletesOnConnectedMessage_ThenReportsDisconnect()
        {
            var (clientEnd, serverEnd) = LoopbackSocket.Pair();
            var factory = new LoopbackFactory(clientEnd);
            var messageFactory = CreateMessageFactory();
            var client = new WebSocketNetworkingClient(factory, messageFactory, Substitute.For<ILogger>(), new TimerScheduler());

            var connectTask = client.ConnectAsync("wss://example.test/ws", 0, "secret", timeoutSeconds: 5);

            // The "server" answers with the handshake.
            var (serverSender, _) = SenderFor(WebSocketPeerIds.Base + 5, serverEnd);
            var registry = new ComponentTypeRegistry();
            var connected = new ConnectedMessage
            {
                PeerId = WebSocketPeerIds.Base + 5,
                InitialWorldSnapshot = new WorldDeltaMessage(new BinaryComponentSerializer(registry), registry),
                Settings = new SettingsMessage
                {
                    PlayerSettings = new PlayerSettings(),
                    ProjectileSettings = new ProjectileSettings(),
                    BotSettings = new BotSettings(),
                    SimulationSettings = new SimulationSettings()
                }
            };
            serverSender.SendMessage(WebSocketPeerIds.Base + 5, MessageType.Connected, connected, ChannelType.ReliableOrdered);

            var connection = await connectTask;
            Assert.Equal("wss://example.test/ws?key=secret", factory.LastUri!.ToString());
            Assert.Equal(WebSocketPeerIds.Base + 5, connection.AssignedPeerId);

            // Client -> server traffic goes out over the same socket.
            connection.MessageSender.SendMessageToServer(MessageType.PlayerShot, new PlayerShotMessage { Tick = 7u }, ChannelType.ReliableOrdered);
            Assert.True(serverEnd.TryReceive(out var frame));
            Assert.Equal((byte)MessageType.PlayerShot, frame[0]);

            // Remote close surfaces as OnDisconnected on the next poll.
            var disconnected = new TaskCompletionSource<bool>();
            connection.OnDisconnected += () => disconnected.TrySetResult(true);
            serverEnd.Close();
            var completed = await Task.WhenAny(disconnected.Task, Task.Delay(2000));
            Assert.Same(disconnected.Task, completed);
        }

        [Fact]
        public async Task ConnectAsync_TimesOutWithoutHandshake()
        {
            var (clientEnd, _) = LoopbackSocket.Pair();
            var client = new WebSocketNetworkingClient(new LoopbackFactory(clientEnd), CreateMessageFactory(),
                Substitute.For<ILogger>(), new TimerScheduler());

            await Assert.ThrowsAsync<TimeoutException>(() => client.ConnectAsync("ws://example.test/ws", 0, "", timeoutSeconds: 1));
            Assert.False(clientEnd.IsOpen);
        }
    }

    public class CompositeMessageTests
    {
        [Fact]
        public void CompositeSender_RoutesByPeerIdRange_AndBroadcastsToBoth()
        {
            var udp = Substitute.For<IMessageSender>();
            var ws = Substitute.For<IMessageSender>();
            var composite = new CompositeMessageSender(udp, ws);
            var msg = new PlayerMovementMessage();

            composite.SendMessage(5, MessageType.PlayerMovement, msg, ChannelType.Unreliable);
            composite.SendMessage(WebSocketPeerIds.Base + 1, MessageType.PlayerMovement, msg, ChannelType.Unreliable);
            composite.BroadcastMessage(MessageType.Delta, msg, ChannelType.ReliableOrdered);

            udp.Received(1).SendMessage(5, MessageType.PlayerMovement, msg, ChannelType.Unreliable);
            udp.DidNotReceive().SendMessage(WebSocketPeerIds.Base + 1, MessageType.PlayerMovement, msg, ChannelType.Unreliable);
            ws.Received(1).SendMessage(WebSocketPeerIds.Base + 1, MessageType.PlayerMovement, msg, ChannelType.Unreliable);
            ws.DidNotReceive().SendMessage(5, MessageType.PlayerMovement, msg, ChannelType.Unreliable);
            udp.Received(1).BroadcastMessage(MessageType.Delta, msg, ChannelType.ReliableOrdered);
            ws.Received(1).BroadcastMessage(MessageType.Delta, msg, ChannelType.ReliableOrdered);
        }

        [Fact]
        public void CompositeReceiver_RegistersOnEveryReceiver_AndDisposesAll()
        {
            var r1 = Substitute.For<IMessageReceiver>();
            var r2 = Substitute.For<IMessageReceiver>();
            var d1 = Substitute.For<IDisposable>();
            var d2 = Substitute.For<IDisposable>();
            r1.RegisterMessageHandler(Arg.Any<string>(), Arg.Any<MessageHandler<PlayerShotMessage>>()).Returns(d1);
            r2.RegisterMessageHandler(Arg.Any<string>(), Arg.Any<MessageHandler<PlayerShotMessage>>()).Returns(d2);

            var registration = new CompositeMessageReceiver(r1, r2).RegisterMessageHandler<PlayerShotMessage>("h", (_, _) => { });
            registration.Dispose();

            r1.Received(1).RegisterMessageHandler("h", Arg.Any<MessageHandler<PlayerShotMessage>>());
            r2.Received(1).RegisterMessageHandler("h", Arg.Any<MessageHandler<PlayerShotMessage>>());
            d1.Received(1).Dispose();
            d2.Received(1).Dispose();
        }
    }
}
