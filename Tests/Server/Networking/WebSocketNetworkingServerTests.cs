using System.Net;
using System.Net.Sockets;
using NSubstitute;
using Server.Networking;
using Shared.Input;
using Shared.Logging;
using Shared.Networking;
using Shared.Networking.Messages;
using Shared.Networking.WebSockets;
using Shared.Replication;
using Shared.Scheduling;
using Shared.Settings;
using Xunit;

namespace ServerUnitTests.Networking
{
    /// <summary>
    /// End to end over a real HttpListener and ClientWebSocket on an ephemeral port:
    /// the exact path a browser build takes, minus the browser.
    /// </summary>
    public class WebSocketNetworkingServerTests : IDisposable
    {
        private const string Secret = "s3cret";
        private readonly WebSocketNetworkingServer _server;
        private readonly WebSocketMessageReceiver _receiver;
        private readonly PeerLifecycleEvents _peerEvents = new();
        private readonly MessageFactory _messageFactory;
        private readonly PingResponder _pingResponder;
        private readonly int _port;

        public WebSocketNetworkingServerTests()
        {
            _port = FreePort();
            var componentTypeRegistry = new ComponentTypeRegistry();
            var serializer = new BinaryComponentSerializer(componentTypeRegistry);
            _messageFactory = new MessageFactory(serializer, componentTypeRegistry);
            var snapshots = Substitute.For<IWorldSnapshotProvider>();
            snapshots.ProduceEntitySnapshot().Returns(new List<EntityDelta>());
            var logger = Substitute.For<ILogger>();

            var registry = new WebSocketPeerRegistry();
            _receiver = new WebSocketMessageReceiver(registry, _messageFactory, logger);
            var sender = new WebSocketMessageSender(registry, logger);
            _pingResponder = new PingResponder(_receiver, sender);
            _pingResponder.Initialize();

            _server = new WebSocketNetworkingServer(
                new WebSocketServerSettings { Port = _port },
                new NetworkSettings { NetSecret = Secret },
                registry,
                _receiver,
                sender,
                new ConnectedMessageFactory(snapshots, serializer, componentTypeRegistry,
                    new PlayerSettings(), new ProjectileSettings(), new BotSettings(), new SimulationSettings()),
                _peerEvents,
                new TimerScheduler(),
                logger);
            _server.Initialize();
        }

        public void Dispose()
        {
            _pingResponder.Dispose();
            _server.Dispose();
        }

        private static int FreePort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        private WebSocketNetworkingClient NewClient() =>
            new(new ManagedWebSocketClientFactory(), _messageFactory, Substitute.For<ILogger>(), new TimerScheduler());

        [Fact]
        public async Task HealthEndpoint_AnswersOk()
        {
            using var http = new HttpClient();
            var body = await http.GetStringAsync($"http://127.0.0.1:{_port}/");
            Assert.Equal("OK", body);
        }

        [Fact]
        public async Task Client_Connects_SpawnsPeer_SendsInput_AndDisconnects()
        {
            var connectedPeers = new List<int>();
            var disconnectedPeers = new List<int>();
            _peerEvents.PeerConnected += connectedPeers.Add;
            _peerEvents.PeerDisconnected += disconnectedPeers.Add;

            var movementReceived = new TaskCompletionSource<(int peerId, PlayerMovementMessage msg)>();
            using var registration = _receiver.RegisterMessageHandler<PlayerMovementMessage>("test",
                (peerId, msg) => movementReceived.TrySetResult((peerId, msg)));

            using var client = NewClient();
            var connection = await client.ConnectAsync("127.0.0.1", _port, Secret, timeoutSeconds: 5);

            Assert.True(WebSocketPeerIds.IsWebSocketPeer(connection.AssignedPeerId));
            Assert.Equal(new[] { connection.AssignedPeerId }, connectedPeers);
            Assert.NotNull(connection.InitialWorldSnapshot);

            connection.MessageSender.SendMessageToServer(MessageType.PlayerMovement,
                new PlayerMovementMessage { MoveDirectionX = 1, MoveDirectionY = -1, ClientTick = 99 }, ChannelType.ReliableOrdered);
            var completed = await Task.WhenAny(movementReceived.Task, Task.Delay(3000));
            Assert.Same(movementReceived.Task, completed);
            Assert.Equal(connection.AssignedPeerId, movementReceived.Task.Result.peerId);
            Assert.Equal(99, movementReceived.Task.Result.msg.ClientTick);

            // The client pings once a second and the server echoes it back.
            await Task.Delay(1600);
            Assert.True(connection.PingMs >= 0);

            connection.Dispose();
            var deadline = DateTime.UtcNow.AddSeconds(3);
            while (disconnectedPeers.Count == 0 && DateTime.UtcNow < deadline) await Task.Delay(20);
            Assert.Equal(new[] { connection.AssignedPeerId }, disconnectedPeers);
        }

        [Fact]
        public async Task Client_WithWrongKey_IsRejected()
        {
            using var client = NewClient();
            await Assert.ThrowsAnyAsync<Exception>(() => client.ConnectAsync("127.0.0.1", _port, "wrong", timeoutSeconds: 5));
        }
    }
}
