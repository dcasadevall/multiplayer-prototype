using System.Collections.Concurrent;
using System.Collections.Generic;

namespace Shared.Networking.WebSockets
{
    /// <summary>
    /// Peer id to connection map shared by the WebSocket sender and receiver.
    /// On the server it holds every browser peer; on the client it holds the single server link.
    /// </summary>
    public sealed class WebSocketPeerRegistry
    {
        private readonly ConcurrentDictionary<int, IWebSocketConnection> _peers = new();

        public int Count => _peers.Count;

        public void Add(int peerId, IWebSocketConnection connection)
        {
            _peers[peerId] = connection;
        }

        public bool Remove(int peerId, out IWebSocketConnection? connection)
        {
            return _peers.TryRemove(peerId, out connection);
        }

        public bool TryGet(int peerId, out IWebSocketConnection? connection)
        {
            return _peers.TryGetValue(peerId, out connection);
        }

        /// <summary>Snapshot of the current peers, safe to iterate while peers come and go.</summary>
        public List<KeyValuePair<int, IWebSocketConnection>> Snapshot()
        {
            return new List<KeyValuePair<int, IWebSocketConnection>>(_peers);
        }
    }
}
