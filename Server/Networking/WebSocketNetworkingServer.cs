using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Shared.Logging;
using Shared.Networking;
using Shared.Networking.Messages;
using Shared.Networking.WebSockets;
using Shared.Scheduling;
using Shared.Settings;

namespace Server.Networking
{
    /// <summary>
    /// HTTP listener on the TCP port Fly forwards 80/443 to. Serves the health check at "/"
    /// and upgrades "/ws" to a WebSocket game connection for clients that cannot use UDP (browsers).
    /// <para>
    /// Accepted sockets are handed to the game thread via <see cref="Poll"/>, which runs on the
    /// scheduler like LiteNetLib's event polling: it assigns a peer id, raises the lifecycle event
    /// (spawning the player), sends the handshake, then drains incoming frames.
    /// </para>
    /// </summary>
    public sealed class WebSocketNetworkingServer : IInitializable, IDisposable
    {
        private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(15);

        private readonly WebSocketServerSettings _settings;
        private readonly NetworkSettings _networkSettings;
        private readonly WebSocketPeerRegistry _registry;
        private readonly WebSocketMessageReceiver _receiver;
        private readonly IMessageSender _sender;
        private readonly ConnectedMessageFactory _connectedMessageFactory;
        private readonly PeerLifecycleEvents _peerEvents;
        private readonly IScheduler _scheduler;
        private readonly ILogger _logger;
        private readonly ConcurrentQueue<ManagedWebSocketConnection> _pendingPeers = new();

        private HttpListener? _listener;
        private CancellationTokenSource? _cts;
        private IDisposable? _pollHandle;
        private Task? _acceptLoop;
        private int _nextPeerId = WebSocketPeerIds.Base;

        public WebSocketNetworkingServer(WebSocketServerSettings settings,
            NetworkSettings networkSettings,
            WebSocketPeerRegistry registry,
            WebSocketMessageReceiver receiver,
            IMessageSender sender,
            ConnectedMessageFactory connectedMessageFactory,
            PeerLifecycleEvents peerEvents,
            IScheduler scheduler,
            ILogger logger)
        {
            _settings = settings;
            _networkSettings = networkSettings;
            _registry = registry;
            _receiver = receiver;
            _sender = sender;
            _connectedMessageFactory = connectedMessageFactory;
            _peerEvents = peerEvents;
            _scheduler = scheduler;
            _logger = logger;
        }

        /// <summary>The port the listener is bound to, for tests that pick an ephemeral one.</summary>
        public int Port => _settings.Port;

        public void Initialize()
        {
            _listener = new HttpListener();
            _listener.Prefixes.Add($"http://*:{_settings.Port}/");
            _listener.Start();
            _cts = new CancellationTokenSource();
            _receiver.PeerClosed += OnPeerClosed;
            _acceptLoop = Task.Run(() => AcceptLoopAsync(_listener, _cts.Token));
            _pollHandle = _scheduler.ScheduleAtFixedRate(Poll, TimeSpan.Zero, PollInterval, _cts.Token);
            _logger.Info(LoggedFeature.Networking, "HTTP health + WebSocket server listening on port {0} (path {1})",
                _settings.Port, _settings.Path);
        }

        private async Task AcceptLoopAsync(HttpListener listener, CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested && listener.IsListening)
            {
                HttpListenerContext context;
                try
                {
                    context = await listener.GetContextAsync().ConfigureAwait(false);
                }
                catch (Exception) when (cancellationToken.IsCancellationRequested || !listener.IsListening)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _logger.Warn(LoggedFeature.Networking, "HTTP accept failed: {0}", ex.Message);
                    continue;
                }

                _ = HandleContextAsync(context);
            }
        }

        private async Task HandleContextAsync(HttpListenerContext context)
        {
            try
            {
                var path = context.Request.Url?.AbsolutePath ?? "/";
                if (context.Request.IsWebSocketRequest && string.Equals(path, _settings.Path, StringComparison.Ordinal))
                {
                    await AcceptWebSocketAsync(context).ConfigureAwait(false);
                    return;
                }

                if (path == "/" || path == "/health")
                {
                    await WriteTextAsync(context.Response, 200, "OK").ConfigureAwait(false);
                    return;
                }

                await WriteTextAsync(context.Response, 404, "Not Found").ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.Warn(LoggedFeature.Networking, "HTTP request handling failed: {0}", ex.Message);
                try { context.Response.Abort(); } catch { /* best effort */ }
            }
        }

        private async Task AcceptWebSocketAsync(HttpListenerContext context)
        {
            var secret = _networkSettings.NetSecret ?? "";
            if (secret != "" && context.Request.QueryString["key"] != secret)
            {
                _logger.Warn(LoggedFeature.Networking, "WebSocket connection from {0} rejected: bad key",
                    context.Request.RemoteEndPoint);
                await WriteTextAsync(context.Response, 403, "Forbidden").ConfigureAwait(false);
                return;
            }

            var wsContext = await context.AcceptWebSocketAsync(subProtocol: null).ConfigureAwait(false);
            var connection = new ManagedWebSocketConnection(wsContext.WebSocket);
            connection.Start();
            _pendingPeers.Enqueue(connection);
            _logger.Info(LoggedFeature.Networking, "WebSocket connection accepted from {0}", context.Request.RemoteEndPoint);
        }

        private static async Task WriteTextAsync(HttpListenerResponse response, int status, string body)
        {
            var bytes = Encoding.UTF8.GetBytes(body);
            response.StatusCode = status;
            response.ContentType = "text/plain";
            response.ContentLength64 = bytes.Length;
            await response.OutputStream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
            response.Close();
        }

        /// <summary>Game-thread step: admit pending peers, then dispatch received messages.</summary>
        public void Poll()
        {
            while (_pendingPeers.TryDequeue(out var connection))
            {
                if (!connection.IsOpen)
                {
                    connection.Dispose();
                    continue;
                }

                var peerId = Interlocked.Increment(ref _nextPeerId) - 1;
                _registry.Add(peerId, connection);
                _logger.Info(LoggedFeature.Networking, "WebSocket peer {0} connected", peerId);

                // Same order as the UDP server: gameplay first, then the handshake with the snapshot.
                _peerEvents.RaiseConnected(peerId);
                _sender.SendMessage(peerId, MessageType.Connected, _connectedMessageFactory.Create(peerId),
                    ChannelType.ReliableOrdered);
                _logger.Info(LoggedFeature.Networking, "Sent ConnectedMessage to peer {0}", peerId);
            }

            _receiver.Poll();
        }

        private void OnPeerClosed(int peerId)
        {
            _peerEvents.RaiseDisconnected(peerId);
        }

        public void Dispose()
        {
            _receiver.PeerClosed -= OnPeerClosed;
            _cts?.Cancel();
            _pollHandle?.Dispose();
            try
            {
                _listener?.Stop();
                _listener?.Close();
            }
            catch
            {
                // already closed
            }

            foreach (var peer in _registry.Snapshot())
            {
                _registry.Remove(peer.Key, out _);
                peer.Value.Dispose();
            }

            _cts?.Dispose();
        }
    }
}
