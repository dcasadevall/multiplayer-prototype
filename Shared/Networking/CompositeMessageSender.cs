using System.Collections.Generic;
using Shared.Networking.Messages;
using Shared.Networking.WebSockets;

namespace Shared.Networking
{
    /// <summary>
    /// Server-side <see cref="IMessageSender"/> that fans out across transports.
    /// Peer ids in the WebSocket range (see <see cref="WebSocketPeerIds"/>) go to the WebSocket
    /// sender, everything else to the UDP sender. Broadcasts reach every peer on every transport.
    /// </summary>
    public sealed class CompositeMessageSender : IMessageSender
    {
        private readonly IMessageSender _udp;
        private readonly IMessageSender _webSocket;

        public CompositeMessageSender(IMessageSender udp, IMessageSender webSocket)
        {
            _udp = udp;
            _webSocket = webSocket;
        }

        public void BroadcastMessage<TMessage>(MessageType type, TMessage message, ChannelType channel = ChannelType.Unreliable)
        {
            _udp.BroadcastMessage(type, message, channel);
            _webSocket.BroadcastMessage(type, message, channel);
        }

        public void SendMessage<TMessage>(int peerId, MessageType type, TMessage message, ChannelType channel = ChannelType.Unreliable)
        {
            if (WebSocketPeerIds.IsWebSocketPeer(peerId))
            {
                _webSocket.SendMessage(peerId, type, message, channel);
            }
            else
            {
                _udp.SendMessage(peerId, type, message, channel);
            }
        }

        public void SendMessageToServer<TMessage>(MessageType type, TMessage message, ChannelType channel = ChannelType.Unreliable)
        {
            // Only meaningful on a client; the UDP sender keeps the historical behaviour.
            _udp.SendMessageToServer(type, message, channel);
        }
    }

    /// <summary>
    /// Server-side <see cref="IMessageReceiver"/> that registers every handler on every transport receiver.
    /// Handlers receive the transport-specific peer id, which is what the matching sender expects back.
    /// </summary>
    public sealed class CompositeMessageReceiver : IMessageReceiver
    {
        private readonly IReadOnlyList<IMessageReceiver> _receivers;

        public CompositeMessageReceiver(params IMessageReceiver[] receivers)
        {
            _receivers = receivers;
        }

        public System.IDisposable RegisterMessageHandler<TMessage>(string handlerId, MessageHandler<TMessage> handler)
        {
            var registrations = new List<System.IDisposable>(_receivers.Count);
            foreach (var receiver in _receivers)
            {
                registrations.Add(receiver.RegisterMessageHandler(handlerId, handler));
            }

            return new CompositeRegistration(registrations);
        }

        private sealed class CompositeRegistration : System.IDisposable
        {
            private readonly List<System.IDisposable> _registrations;

            public CompositeRegistration(List<System.IDisposable> registrations)
            {
                _registrations = registrations;
            }

            public void Dispose()
            {
                foreach (var registration in _registrations)
                {
                    registration.Dispose();
                }
            }
        }
    }
}
