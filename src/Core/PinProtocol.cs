using System;
using System.Security.Cryptography;
using System.Text;

namespace Cindra.Core
{
    public static class PinProtocol
    {
        public const int MaxPins = 10;
        public const int MaxBodyBytes = 10 * 1024 * 1024;
        public const int MaxPacketBytes = MaxBodyBytes + 1024;

        public static string KeyOf(PacketType type, ReadOnlySpan<byte> body)
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            hash.AppendData(new[] { (byte)type });
            hash.AppendData(body);
            return Convert.ToHexString(hash.GetHashAndReset(), 0, 16);
        }

        public static bool TryGetBody(ChatMessage msg, out PacketType type, out byte[] body)
        {
            string sender = $"{msg.SenderId}|{msg.Sender}";
            byte[]? media = msg.ImageBytes ?? msg.VideoBytes ?? msg.AudioBytes ?? msg.FileBytes;
            type = msg.ImageBytes != null ? PacketType.ImageMessage
                : msg.VideoBytes != null ? PacketType.VideoMessage
                : msg.AudioBytes != null ? PacketType.AudioMessage
                : msg.FileBytes != null ? PacketType.FileMessage
                : PacketType.TextMessage;
            body = Array.Empty<byte>();

            if (msg.IsSystem || media?.Length > MaxBodyBytes - 512) return false;

            body = type == PacketType.TextMessage ? Encoding.UTF8.GetBytes($"{sender}|{msg.Text}")
                : type == PacketType.FileMessage ? BinaryProtocol.PackFile(sender, msg.FileName ?? "file", media!)
                : BinaryProtocol.PackImage(sender, media!);
            return body.Length <= MaxBodyBytes;
        }

        public static byte[] Pack(string pinnedBy, DateTime time, PacketType type, byte[] body)
        {
            byte[] name = Encoding.UTF8.GetBytes(pinnedBy);
            var packet = new byte[4 + name.Length + 9 + body.Length];
            BitConverter.GetBytes(name.Length).CopyTo(packet, 0);
            name.CopyTo(packet, 4);
            BitConverter.GetBytes(time.Ticks).CopyTo(packet, 4 + name.Length);
            packet[12 + name.Length] = (byte)type;
            body.CopyTo(packet, 13 + name.Length);
            return packet;
        }

        public static (string PinnedBy, DateTime Time, PacketType Type, byte[] Body) Unpack(byte[] packet)
        {
            int nameLength = BitConverter.ToInt32(packet, 0);
            if (nameLength < 0 || nameLength > packet.Length - 13) throw new FormatException("Invalid pin packet.");

            var type = (PacketType)packet[12 + nameLength];
            if (type is not (PacketType.TextMessage or PacketType.ImageMessage or PacketType.VideoMessage
                or PacketType.AudioMessage or PacketType.FileMessage))
                throw new FormatException("Invalid pinned message type.");

            return (Encoding.UTF8.GetString(packet, 4, nameLength),
                new DateTime(BitConverter.ToInt64(packet, 4 + nameLength)),
                type,
                packet.AsSpan(13 + nameLength).ToArray());
        }
    }

    public sealed record PinnedMessage(string Key, string PinnedBy, ChatMessage Message);
}
