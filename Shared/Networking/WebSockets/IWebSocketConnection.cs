using System;
using System.Threading;
using System.Threading.Tasks;

namespace Shared.Networking.WebSockets
{
    /// <summary>
    /// A single WebSocket carrying one binary frame per game message.
    /// Poll based on purpose: the receive side is drained from the scheduler thread
    /// (main thread in Unity), the same way LiteNetLib events are polled, and the
    /// WebGL implementation has no threads at all.
    /// </summary>
    public interface IWebSocketConnection : IDisposable
    {
        /// <summary>True while frames can still be sent and received.</summary>
        bool IsOpen { get; }

        /// <summary>Why the connection closed, once <see cref="IsOpen"/> is false.</summary>
        string? CloseReason { get; }

        /// <summary>Frames queued but not yet handed to the socket. Used to shed unreliable traffic.</summary>
        int PendingSendCount { get; }

        /// <summary>Queue one binary frame. Never blocks; silently ignored when closed.</summary>
        void Send(byte[] payload);

        /// <summary>Dequeue the next complete received frame, if any.</summary>
        bool TryReceive(out byte[] payload);

        /// <summary>Begin an orderly close. Idempotent.</summary>
        void Close();
    }

    /// <summary>
    /// Opens client WebSocket connections. Implemented once over <c>ClientWebSocket</c>
    /// for desktop / editor / tests and once over a JavaScript bridge for WebGL.
    /// </summary>
    public interface IWebSocketClientFactory
    {
        Task<IWebSocketConnection> ConnectAsync(Uri uri, CancellationToken cancellationToken);
    }
}
