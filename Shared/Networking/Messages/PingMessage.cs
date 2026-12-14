using LiteNetLib.Utils;

namespace Shared.Networking.Messages
{
    /// <summary>
    /// Round-trip probe. A client stamps <see cref="SentAtUnixMs"/>, the server echoes the
    /// message untouched, and the client derives its ping from the echo.
    /// Used by transports that do not measure RTT themselves (WebSocket). LiteNetLib has its own.
    /// </summary>
    public class PingMessage : INetSerializable
    {
        public long SentAtUnixMs { get; set; }

        public void Serialize(NetDataWriter writer)
        {
            writer.Put(SentAtUnixMs);
        }

        public void Deserialize(NetDataReader reader)
        {
            SentAtUnixMs = reader.GetLong();
        }
    }
}
