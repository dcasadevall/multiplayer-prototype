namespace Shared.Networking.WebSockets
{
    /// <summary>
    /// WebSocket peers get ids from a range that can never collide with LiteNetLib's
    /// small, reused peer ids. Gameplay code keys players by peer id, so uniqueness
    /// across transports is what makes a single server serve both.
    /// </summary>
    public static class WebSocketPeerIds
    {
        public const int Base = 1_000_000;

        public static bool IsWebSocketPeer(int peerId) => peerId >= Base;
    }
}
