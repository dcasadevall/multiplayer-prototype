using System;

namespace Shared.Networking
{
    /// <summary>
    /// Transport-agnostic peer connect / disconnect notifications.
    /// Both the LiteNetLib (UDP) and the WebSocket server raise these so that
    /// gameplay code (e.g. player spawning) never depends on a specific transport.
    /// </summary>
    public sealed class PeerLifecycleEvents
    {
        public event Action<int>? PeerConnected;
        public event Action<int>? PeerDisconnected;

        public void RaiseConnected(int peerId) => PeerConnected?.Invoke(peerId);
        public void RaiseDisconnected(int peerId) => PeerDisconnected?.Invoke(peerId);
    }
}
