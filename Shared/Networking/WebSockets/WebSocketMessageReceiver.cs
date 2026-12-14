using System;
using System.Collections.Generic;
using LiteNetLib.Utils;
using Shared.Logging;
using Shared.Networking.Debugging;
using Shared.Networking.Messages;

namespace Shared.Networking.WebSockets
{
    /// <summary>
    /// <see cref="IMessageReceiver"/> over WebSocket peers. <see cref="Poll"/> must be called
    /// regularly from the game thread: it drains every peer's inbox, dispatches to handlers and
    /// reports peers whose socket has closed via <see cref="PeerClosed"/>.
    /// </summary>
    public sealed class WebSocketMessageReceiver : IMessageReceiver
    {
        private readonly WebSocketPeerRegistry _registry;
        private readonly MessageFactory _messageFactory;
        private readonly ILogger _logger;
        private readonly Dictionary<Type, Dictionary<string, MessageHandler<object>>> _handlers = new();
        private readonly List<int> _closedScratch = new();

        /// <summary>Raised from <see cref="Poll"/> after a closed peer has been removed from the registry.</summary>
        public event Action<int>? PeerClosed;

        public WebSocketMessageReceiver(WebSocketPeerRegistry registry, MessageFactory messageFactory, ILogger logger)
        {
            _registry = registry;
            _messageFactory = messageFactory;
            _logger = logger;
        }

        public void Poll()
        {
            _closedScratch.Clear();
            foreach (var peer in _registry.Snapshot())
            {
                var connection = peer.Value;
                while (connection.TryReceive(out var payload))
                {
                    Dispatch(peer.Key, payload);
                }

                if (!connection.IsOpen)
                {
                    _closedScratch.Add(peer.Key);
                }
            }

            foreach (var peerId in _closedScratch)
            {
                if (_registry.Remove(peerId, out var connection))
                {
                    _logger.Info(LoggedFeature.Networking, "WebSocket peer {0} closed: {1}", peerId, connection?.CloseReason);
                    connection?.Dispose();
                    PeerClosed?.Invoke(peerId);
                }
            }
        }

        private void Dispatch(int peerId, byte[] payload)
        {
            NetworkStats.RecordMessageReceived(payload.Length);
            if (payload.Length == 0)
            {
                return;
            }

            var reader = new NetDataReader(payload);
            var messageType = (MessageType)reader.GetByte();
            if (!Enum.IsDefined(typeof(MessageType), messageType))
            {
                _logger.Warn(LoggedFeature.Networking, "Received message with unknown type: {0}", messageType);
                return;
            }

            var message = _messageFactory.Create(messageType);
            if (!_handlers.TryGetValue(message.GetType(), out var handlers))
            {
                return;
            }

            try
            {
                message.Deserialize(reader);
                foreach (var handler in new List<MessageHandler<object>>(handlers.Values))
                {
                    handler(peerId, message);
                }
            }
            catch (Exception ex)
            {
                _logger.Error(LoggedFeature.Networking, "Error while processing message of type {0}: {1}",
                    message.GetType().Name, ex.Message);
            }
        }

        public IDisposable RegisterMessageHandler<TMessage>(string handlerId, MessageHandler<TMessage> handler)
        {
            var type = typeof(TMessage);
            if (!_handlers.TryGetValue(type, out var handlers))
            {
                handlers = new Dictionary<string, MessageHandler<object>>();
                _handlers[type] = handlers;
            }

            if (handlers.ContainsKey(handlerId))
            {
                _logger.Warn(LoggedFeature.Networking,
                    "Handler with ID '{0}' already registered for message type '{1}'. Overwriting existing handler.", handlerId, type.Name);
            }

            handlers[handlerId] = (peerId, message) => handler(peerId, (TMessage)message);
            return new HandlerRegistration(this, type, handlerId);
        }

        private sealed class HandlerRegistration : IDisposable
        {
            private readonly WebSocketMessageReceiver _receiver;
            private readonly Type _messageType;
            private readonly string _handlerId;

            public HandlerRegistration(WebSocketMessageReceiver receiver, Type messageType, string handlerId)
            {
                _receiver = receiver;
                _messageType = messageType;
                _handlerId = handlerId;
            }

            public void Dispose()
            {
                if (_receiver._handlers.TryGetValue(_messageType, out var handlers))
                {
                    handlers.Remove(_handlerId);
                }
            }
        }
    }
}
