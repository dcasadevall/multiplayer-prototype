using System;
using System.Threading;
using System.Threading.Tasks;
using Shared.Logging;
using Shared.Networking.Messages;
using Shared.Replication;
using Shared.Settings;
using Shared.Scheduling;

namespace Shared.Networking.WebSockets
{
    /// <summary>
    /// <see cref="INetworkingClient"/> over a WebSocket. Mirrors <see cref="NetLibNetworkingClient"/>:
    /// connect, wait for the server's <see cref="ConnectedMessage"/>, hand back an <see cref="IClientConnection"/>.
    /// Used by WebGL builds, where UDP is unavailable, and selectable on any platform for testing.
    /// </summary>
    public sealed class WebSocketNetworkingClient : INetworkingClient, IDisposable
    {
        /// <summary>Peer id the client uses for its single server link.</summary>
        public const int ServerPeerId = 0;
        private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(15);

        private readonly IWebSocketClientFactory _factory;
        private readonly MessageFactory _messageFactory;
        private readonly ILogger _logger;
        private readonly IScheduler _scheduler;
        private WebSocketClientConnection? _connection;

        public WebSocketNetworkingClient(IWebSocketClientFactory factory,
            MessageFactory messageFactory,
            ILogger logger,
            IScheduler scheduler)
        {
            _factory = factory;
            _messageFactory = messageFactory;
            _logger = logger;
            _scheduler = scheduler;
        }

        /// <summary>
        /// Builds the endpoint for a server. <paramref name="address"/> may be a full ws:// or wss:// URL
        /// (port ignored) or a bare host, in which case ws://host:port/ws is used.
        /// The connection key travels as the <c>key</c> query parameter.
        /// </summary>
        public static Uri BuildUri(string address, int port, string netSecret)
        {
            var builder = address.Contains("://")
                ? new UriBuilder(address)
                : new UriBuilder("ws", address, port, "/ws");

            if (!string.IsNullOrEmpty(netSecret))
            {
                var keyParam = "key=" + Uri.EscapeDataString(netSecret);
                var existing = builder.Query.TrimStart('?');
                builder.Query = string.IsNullOrEmpty(existing) ? keyParam : existing + "&" + keyParam;
            }

            return builder.Uri;
        }

        public async Task<IClientConnection> ConnectAsync(string address, int port, string netSecret = "", int timeoutSeconds = 10)
        {
            var uri = BuildUri(address, port, netSecret);
            _logger.Info(LoggedFeature.Networking, "WebSocketNetworkingClient: Connecting to {0}", uri);

            // No Task.Delay / timers here: WebGL has no threads, so every wait is driven by the
            // injected scheduler (main-thread ticks in Unity, timer ticks elsewhere).
            var timeout = TimeSpan.FromSeconds(timeoutSeconds);
            var started = DateTime.UtcNow;
            using var connectCts = new CancellationTokenSource();
            using var connectTimeout = _scheduler.ScheduleAtFixedRate(() =>
            {
                if (DateTime.UtcNow - started > timeout) connectCts.Cancel();
            }, PollInterval, PollInterval, connectCts.Token);

            IWebSocketConnection socket;
            try
            {
                socket = await _factory.ConnectAsync(uri, connectCts.Token);
            }
            catch (OperationCanceledException)
            {
                throw new TimeoutException("Connection attempt timed out.");
            }

            var registry = new WebSocketPeerRegistry();
            registry.Add(ServerPeerId, socket);
            var receiver = new WebSocketMessageReceiver(registry, _messageFactory, _logger);
            var sender = new WebSocketMessageSender(registry, _logger);

            var tcs = new TaskCompletionSource<ConnectedMessage>();
            using var handshake = receiver.RegisterMessageHandler<ConnectedMessage>(Guid.NewGuid().ToString(),
                (_, msg) => tcs.TrySetResult(msg));

            void OnClosedBeforeHandshake(int _) => tcs.TrySetException(new Exception($"Failed to connect: {socket.CloseReason}"));
            receiver.PeerClosed += OnClosedBeforeHandshake;

            var pollCts = new CancellationTokenSource();
            var pollHandle = _scheduler.ScheduleAtFixedRate(() =>
            {
                receiver.Poll();
                if (!tcs.Task.IsCompleted && DateTime.UtcNow - started > timeout)
                {
                    tcs.TrySetException(new TimeoutException("Connection attempt timed out."));
                }
            }, TimeSpan.Zero, PollInterval, pollCts.Token);

            try
            {
                var connected = await tcs.Task;
                if (connected.InitialWorldSnapshot == null)
                {
                    throw new Exception("Initial world snapshot is null.");
                }

                receiver.PeerClosed -= OnClosedBeforeHandshake;
                _connection = new WebSocketClientConnection(socket, registry, receiver, sender, pollHandle, pollCts,
                    _scheduler, _logger, connected);
                _logger.Info(LoggedFeature.Networking, "Connected over WebSocket. Assigned peer id {0}", connected.PeerId);
                return _connection;
            }
            catch
            {
                receiver.PeerClosed -= OnClosedBeforeHandshake;
                pollCts.Cancel();
                pollHandle.Dispose();
                socket.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            _connection?.Dispose();
            _connection = null;
        }
    }

    /// <summary>
    /// Live client side connection over a WebSocket. Measures ping with <see cref="PingMessage"/>
    /// round trips once per second since the socket itself exposes no RTT.
    /// </summary>
    public sealed class WebSocketClientConnection : IClientConnection
    {
        private static readonly TimeSpan PingInterval = TimeSpan.FromSeconds(1);

        private readonly IWebSocketConnection _socket;
        private readonly WebSocketMessageReceiver _receiver;
        private readonly IDisposable _pollHandle;
        private readonly IDisposable _pingHandle;
        private readonly IDisposable _pingRegistration;
        private readonly CancellationTokenSource _cts;
        private readonly ILogger _logger;
        private bool _disposed;
        private int _pingMs;

        public event Action? OnDisconnected;
        public int AssignedPeerId { get; }
        public int PingMs => _pingMs;
        public WorldDeltaMessage InitialWorldSnapshot { get; set; }
        public IMessageSender MessageSender { get; }
        public IMessageReceiver MessageReceiver => _receiver;
        public SettingsMessage Settings { get; set; }

        internal WebSocketClientConnection(IWebSocketConnection socket,
            WebSocketPeerRegistry registry,
            WebSocketMessageReceiver receiver,
            IMessageSender sender,
            IDisposable pollHandle,
            CancellationTokenSource cts,
            IScheduler scheduler,
            ILogger logger,
            ConnectedMessage connected)
        {
            _socket = socket;
            _receiver = receiver;
            _pollHandle = pollHandle;
            _cts = cts;
            _logger = logger;
            MessageSender = sender;
            AssignedPeerId = connected.PeerId;
            InitialWorldSnapshot = connected.InitialWorldSnapshot!;
            Settings = connected.Settings;

            _receiver.PeerClosed += OnPeerClosed;
            _pingRegistration = _receiver.RegisterMessageHandler<PingMessage>(nameof(WebSocketClientConnection), OnPong);
            _pingHandle = scheduler.ScheduleAtFixedRate(SendPing, PingInterval, PingInterval, cts.Token);
        }

        private void SendPing()
        {
            if (_disposed) return;
            MessageSender.SendMessageToServer(MessageType.Ping,
                new PingMessage { SentAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() },
                ChannelType.ReliableOrdered);
        }

        private void OnPong(int peerId, PingMessage pong)
        {
            var rtt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - pong.SentAtUnixMs;
            _pingMs = (int)System.Math.Max(0, System.Math.Min(int.MaxValue, rtt));
        }

        private void OnPeerClosed(int peerId)
        {
            if (_disposed) return;
            _logger.Info(LoggedFeature.Networking, "Disconnected from server: {0}", _socket.CloseReason);
            OnDisconnected?.Invoke();
            Dispose();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _receiver.PeerClosed -= OnPeerClosed;
            _pingRegistration.Dispose();
            _pingHandle.Dispose();
            _pollHandle.Dispose();
            _cts.Cancel();
            _socket.Dispose();
        }
    }
}
