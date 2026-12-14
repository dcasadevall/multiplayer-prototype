using System;
using Shared.Networking.Messages;
using Shared.Scheduling;

namespace Shared.Networking.WebSockets
{
    /// <summary>
    /// Server side of <see cref="PingMessage"/>: echoes every ping straight back to its sender.
    /// </summary>
    public sealed class PingResponder : IInitializable, IDisposable
    {
        private readonly IMessageReceiver _receiver;
        private readonly IMessageSender _sender;
        private IDisposable? _registration;

        public PingResponder(IMessageReceiver receiver, IMessageSender sender)
        {
            _receiver = receiver;
            _sender = sender;
        }

        public void Initialize()
        {
            _registration = _receiver.RegisterMessageHandler<PingMessage>(nameof(PingResponder),
                (peerId, ping) => _sender.SendMessage(peerId, MessageType.Ping, ping, ChannelType.ReliableOrdered));
        }

        public void Dispose()
        {
            _registration?.Dispose();
        }
    }
}
