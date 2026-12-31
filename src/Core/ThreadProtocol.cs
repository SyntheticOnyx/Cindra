using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Cindra.Core
{
    public sealed record PostHeader(uint Id, byte Flags, DateTime Time, PacketType Type, uint ReplyTo, MessageQuote? Quote);

    public static class ThreadProtocol
    {
        public const byte MineFlag = 1;
        public const byte EditedFlag = 2;
        public const byte HistoryFlag = 4;

        public const int WrapBytes = 5;
        public const int MaxHeaderBytes = 1024;
        public const int KeyChars = 32;
        public const int MaxSnippetChars = 120;
        public const int MaxEmojiBytes = 16;
        public const int MaxReactionKinds = 20;

        public static bool IsMessage(PacketType type) => type is PacketType.TextMessage or PacketType.ImageMessage
            or PacketType.VideoMessage or PacketType.AudioMessage or PacketType.FileMessage;

        public static byte[] Wrap(uint replyTo, PacketType type, byte[] body)
        {
            var packet = new byte[WrapBytes + body.Length];
            BitConverter.GetBytes(replyTo).CopyTo(packet, 0);
            packet[4] = (byte)type;
            body.CopyTo(packet, WrapBytes);
            return packet;
        }

        public static bool TryUnwrap(byte[] packet, out uint replyTo, out PacketType type, out byte[] body)
        {
            replyTo = 0;
            type = default;
            body = Array.Empty<byte>();
            if (packet.Length < WrapBytes) return false;

            replyTo = BitConverter.ToUInt32(packet, 0);
            type = (PacketType)packet[4];
            body = packet[WrapBytes..];
            return IsMessage(type) && body.Length <= BinaryProtocol.MaxPayloadFor(type);
        }

        public static byte[] Header(PostHeader header)
        {
            using var buffer = new MemoryStream();
            using var writer = new BinaryWriter(buffer, Encoding.UTF8);
            writer.Write(header.Id);
            writer.Write(header.Flags);
            writer.Write(header.Time.Ticks);
            writer.Write((byte)header.Type);
            writer.Write(header.ReplyTo);
            writer.Write(header.Quote != null);
            if (header.Quote is { } quote)
            {
                writer.Write((byte)quote.Kind);
                writer.Write(quote.Author);
                writer.Write(quote.Text);
            }
            writer.Flush();
            return buffer.ToArray();
        }

        public static PostHeader ReadHeader(byte[] data, int offset, int count)
        {
            using var reader = new BinaryReader(new MemoryStream(data, offset, count, writable: false), Encoding.UTF8);
            uint id = reader.ReadUInt32();
            byte flags = reader.ReadByte();
            var time = new DateTime(reader.ReadInt64(), DateTimeKind.Utc);
            var type = (PacketType)reader.ReadByte();
            uint replyTo = reader.ReadUInt32();
            MessageQuote? quote = reader.ReadBoolean()
                ? new MessageQuote((QuoteKind)reader.ReadByte(), reader.ReadString(), reader.ReadString())
                : null;
            if (!IsMessage(type)) throw new InvalidDataException("Invalid posted message type.");
            return new PostHeader(id, flags, time, type, replyTo, quote);
        }

        public static byte[] Join(byte[] header, byte[] body)
        {
            var packet = new byte[2 + header.Length + body.Length];
            BitConverter.GetBytes((ushort)header.Length).CopyTo(packet, 0);
            header.CopyTo(packet, 2);
            body.CopyTo(packet, 2 + header.Length);
            return packet;
        }

        public static (PostHeader Header, byte[] Body) Split(byte[] packet)
        {
            int length = BitConverter.ToUInt16(packet, 0);
            return (ReadHeader(packet, 2, length), packet[(2 + length)..]);
        }

        public static byte[] Edit(uint id, string text) => [.. BitConverter.GetBytes(id), .. Encoding.UTF8.GetBytes(text)];

        public static byte[] Change(uint id, string oldKey, string text = "") =>
            [.. BitConverter.GetBytes(id), .. Encoding.ASCII.GetBytes(oldKey.PadRight(KeyChars)), .. Encoding.UTF8.GetBytes(text)];

        public static (uint Id, string OldKey, string Text) ReadChange(byte[] packet) =>
            (BitConverter.ToUInt32(packet, 0),
             Encoding.ASCII.GetString(packet, 4, KeyChars).TrimEnd(),
             Encoding.UTF8.GetString(packet, 4 + KeyChars, packet.Length - 4 - KeyChars));

        public static byte[] React(uint id, string emoji, bool on) =>
            [.. BitConverter.GetBytes(id), on ? (byte)1 : (byte)0, .. Encoding.UTF8.GetBytes(emoji)];

        public static byte[] Reactions(uint id, IReadOnlyList<Reaction> reactions)
        {
            using var buffer = new MemoryStream();
            using var writer = new BinaryWriter(buffer, Encoding.UTF8);
            writer.Write(id);
            writer.Write((byte)reactions.Count);
            foreach (var reaction in reactions)
            {
                writer.Write(reaction.Emoji);
                writer.Write(reaction.Mine);
                writer.Write(string.Join('\n', reaction.Names));
            }
            writer.Flush();
            return buffer.ToArray();
        }

        public static (uint Id, List<Reaction> Reactions) ReadReactions(byte[] packet)
        {
            using var reader = new BinaryReader(new MemoryStream(packet, writable: false), Encoding.UTF8);
            uint id = reader.ReadUInt32();
            int count = reader.ReadByte();
            var reactions = new List<Reaction>(count);
            for (int i = 0; i < count; i++)
                reactions.Add(new Reaction(reader.ReadString(), reader.ReadBoolean(), reader.ReadString().Split('\n')));
            return (id, reactions);
        }
    }
}
