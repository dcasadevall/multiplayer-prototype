using System;
using System.Threading;
using System.Threading.Tasks;
using Shared.Networking.WebSockets;
using Shared.Scheduling;

namespace Adapters.Networking
{
    /// <summary>
    /// Opens WebSocket connections for the Unity client. In the browser this goes through the
    /// JavaScript bridge, since WebGL has neither threads nor <c>ClientWebSocket</c>; everywhere
    /// else it uses the managed implementation.
    /// </summary>
    public sealed class UnityWebSocketClientFactory : IWebSocketClientFactory
    {
        private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(15);

#if UNITY_WEBGL && !UNITY_EDITOR
        private readonly IScheduler _scheduler;

        public UnityWebSocketClientFactory(IScheduler scheduler) => _scheduler = scheduler;

        public Task<IWebSocketConnection> ConnectAsync(Uri uri, CancellationToken cancellationToken)
        {
            return WebGLWebSocketConnection.ConnectAsync(uri,
                poll => _scheduler.ScheduleAtFixedRate(poll, TimeSpan.Zero, PollInterval),
                cancellationToken);
        }
#else
        private readonly ManagedWebSocketClientFactory _managed = new();

        public UnityWebSocketClientFactory(IScheduler scheduler)
        {
        }

        public Task<IWebSocketConnection> ConnectAsync(Uri uri, CancellationToken cancellationToken)
        {
            return _managed.ConnectAsync(uri, cancellationToken);
        }
#endif
    }
}
