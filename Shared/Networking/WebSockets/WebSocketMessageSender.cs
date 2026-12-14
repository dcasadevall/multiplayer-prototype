using LiteNetLib.Utils;
using Shared.Logging;
using Shared.Networking.Debugging;
using Shared.Networking.Messages;

namespace Shared.Networking.WebSockets
{
    /// <summary>
    /// <see cref="IMessageSender"/> over WebSocket peers. Wire format is identical to the UDP
    /// sender: one type byte followed by the message's own binary serialization, one frame per message.
    /// A WebSocket is a single ordered stream, so "unreliable" messages are simply dropped when the
    /// peer's send queue is backed up instead of piling up behind a slow link.
    /// </summary>
    public sealed class WebSocketMessageSender : IMessageSender
    {
        /// <summary>Unreliable messages are shed once this many frames are waiting on a peer.</summary>
        public const int MaxPendingForUnreliable = 8;

        private readonly WebSocketPeerRegistry _registry;
        private readonly ILogger _logger;

        public WebSocketMessageSender(WebSocketPeerRegistry registry, ILogger logger)
        {
            _registry = registry;
            _logger = logger;
        }

        public void BroadcastMessage<TMessage>(MessageType type, TMessage message, ChannelType channel = ChannelType.Unreliable)
        {
            foreach (var peer in _registry.Snapshot())
            {
                SendMessage(peer.Key, type, message, channel);
            }
        }

        public void SendMessageToServer<TMessage>(MessageType type, TMessage message, ChannelType channel = ChannelType.Unreliable)
        {
            var peers = _registry.Snapshot();
            if (peers.Count == 0)
            {
                _logger.Warn(LoggedFeature.Networking, "Failed to send message to server: Not connected to any peer.");
                return;
            }

            SendMessage(peers[0].Key, type, message, channel);
        }

        public void SendMessage<TMessage>(int peerId, MessageType type, TMessage message, ChannelType channel = ChannelType.Unreliable)
        {
            if (message is not INetSerializable serializable)
            {
                _logger.Error(LoggedFeature.Networking,
                    $"Failed to send message of type {typeof(TMessage).Name}: It does not implement INetSerializable.");
                return;
            }

            if (!_registry.TryGet(peerId, out var connection) || connection == null)
            {
                _logger.Warn(LoggedFeature.Networking, $"Failed to send message to peer {peerId}: Peer not found.");
                return;
            }

            if (channel == ChannelType.Unreliable && connection.PendingSendCount >= MaxPendingForUnreliable)
            {
                _logger.Debug(LoggedFeature.Networking,
                    "Dropping unreliable {0} for peer {1}: {2} frames pending", type, peerId, connection.PendingSendCount);
                return;
            }

            var writer = new NetDataWriter();
            writer.Put((byte)type);
            serializable.Serialize(writer);

            NetworkStats.RecordMessageSent(writer.Length);
            _logger.Debug(LoggedFeature.Networking,
                "Sending message of type {0} to peer {1} on channel {2}. Size: {3} bytes",
                type, peerId, channel, writer.Length);

            connection.Send(writer.CopyData());
        }
    }
}
