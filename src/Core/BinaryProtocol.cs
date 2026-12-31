using Cindra.Core;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Cindra.Core
{
    public static class BinaryProtocol
    {
        public const int MaxAuthPayloadBytes = 4 * 1024;
        public const int MaxPayloadBytes = 512 * 1024 * 1024;
        public const int MaxNameLength = 32;

        public const int MaxAvatarBytes = 60 * 1024;
        private const int MaxAvatarSide = 256;

        public static bool IsAvatarImage(ReadOnlySpan<byte> png)
        {
            if (png.Length < 33 || png.Length > MaxAvatarBytes) return false;
            if (!png[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })) return false;
            if (!png.Slice(12, 4).SequenceEqual("IHDR"u8)) return false;

            int width = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.Slice(16));
            int height = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.Slice(20));
            return width is > 0 and <= MaxAvatarSide && height is > 0 and <= MaxAvatarSide;
        }

        private const int WriteChunkBytes = 64 * 1024;
        private static readonly TimeSpan WriteStallTimeout = TimeSpan.FromSeconds(15);

        public static async Task SendTcpAsync(Stream stream, PacketType type, byte[] payload, CancellationToken ct = default)
        {
            byte[] header = new byte[5];
            header[0] = (byte)type;
            BitConverter.GetBytes(payload.Length).CopyTo(header, 1);

            using var stallCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            stallCts.CancelAfter(WriteStallTimeout);
            await stream.WriteAsync(header.AsMemory(0, 5), stallCts.Token).ConfigureAwait(false);

            for (int offset = 0; offset < payload.Length; offset += WriteChunkBytes)
            {
                stallCts.CancelAfter(WriteStallTimeout);
                int count = Math.Min(WriteChunkBytes, payload.Length - offset);
                await stream.WriteAsync(payload.AsMemory(offset, count), stallCts.Token).ConfigureAwait(false);
            }

            await stream.FlushAsync(stallCts.Token).ConfigureAwait(false);
        }

        public static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer, int totalBytes, CancellationToken ct = default, Action? received = null)
        {
            int bytesRead = 0;
            while (bytesRead < totalBytes)
            {
                int read = await stream.ReadAsync(buffer, bytesRead, totalBytes - bytesRead, ct).ConfigureAwait(false);
                if (read == 0) return false;
                bytesRead += read;
                received?.Invoke();
            }
            return true;
        }

        public static async Task<(PacketType Type, byte[] Body)?> ReadSmallAsync(Stream stream, CancellationToken ct)
        {
            var header = new byte[5];
            if (!await ReadExactAsync(stream, header, 5, ct).ConfigureAwait(false)) return null;

            int length = BitConverter.ToInt32(header, 1);
            if (length < 0 || length > MaxAuthPayloadBytes) throw new InvalidDataException("Unexpected packet.");

            var body = new byte[length];
            if (!await ReadExactAsync(stream, body, length, ct).ConfigureAwait(false)) return null;
            return ((PacketType)header[0], body);
        }

        public static int MaxPayloadFor(PacketType type) => type switch
        {
            PacketType.ImageMessage or PacketType.VideoMessage or PacketType.FileMessage => MaxPayloadBytes,
            PacketType.AudioMessage => 16 * 1024 * 1024,
            PacketType.PinMessage => PinProtocol.MaxPacketBytes,
            PacketType.TextMessage => 1024 * 1024,
            PacketType.PostMessage => MaxPayloadBytes + ThreadProtocol.WrapBytes,
            PacketType.Posted => MaxPayloadBytes + ThreadProtocol.MaxHeaderBytes + 2,
            PacketType.EditMessage or PacketType.MessageEdited => 1024 * 1024 + 64,
            PacketType.MessageReactions => 512 * 1024,
            PacketType.Chunk => ChunkedTransfer.HeaderBytes + ChunkedTransfer.ChunkBytes,
            _ => 64 * 1024
        };

        private const int ReadStepBytes = 1024 * 1024;

        public static async Task<byte[]?> ReadPayloadAsync(Stream stream, int length, CancellationToken ct = default, Action? received = null)
        {
            if (length <= ReadStepBytes)
            {
                var small = new byte[length];
                return await ReadExactAsync(stream, small, length, ct, received).ConfigureAwait(false) ? small : null;
            }

            var parts = new List<byte[]>();
            for (int left = length; left > 0; left -= parts[^1].Length)
            {
                var part = new byte[Math.Min(ReadStepBytes, left)];
                if (!await ReadExactAsync(stream, part, part.Length, ct, received).ConfigureAwait(false)) return null;
                parts.Add(part);
            }

            var payload = new byte[length];
            int offset = 0;
            foreach (var part in parts)
            {
                part.CopyTo(payload, offset);
                offset += part.Length;
            }
            return payload;
        }

        private const int MaxFileNameBytes = 1024;

        public static byte[]? SetSender(PacketType type, byte[] body, byte id, string name)
        {
            if (type == PacketType.TextMessage)
            {
                int first = Array.IndexOf(body, (byte)'|');
                int second = first < 0 ? -1 : Array.IndexOf(body, (byte)'|', first + 1);
                if (second < 0) return null;

                byte[] prefix = Encoding.UTF8.GetBytes($"{id}|{name}|");
                if (body.AsSpan().StartsWith(prefix)) return body;
                return [.. prefix, .. body.AsSpan(second + 1)];
            }

            if (body.Length < 4) return null;
            int nameLength = BitConverter.ToInt32(body, 0);
            if (nameLength < 0 || nameLength > body.Length - 4) return null;

            var rest = body.AsSpan(4 + nameLength);
            if (type == PacketType.FileMessage)
            {
                if (rest.Length < 4) return null;
                int fileNameLength = BitConverter.ToInt32(rest);
                if (fileNameLength < 0 || fileNameLength > Math.Min(rest.Length - 4, MaxFileNameBytes)) return null;
            }

            byte[] sender = Encoding.UTF8.GetBytes($"{id}|{name}");
            if (body.AsSpan(4, nameLength).SequenceEqual(sender)) return body;

            var corrected = new byte[4 + sender.Length + rest.Length];
            BitConverter.GetBytes(sender.Length).CopyTo(corrected, 0);
            sender.CopyTo(corrected, 4);
            rest.CopyTo(corrected.AsSpan(4 + sender.Length));
            return corrected;
        }

        public static string SanitizeName(string? name)
        {
            string clean = new string((name ?? string.Empty)
                .Where(c => c != '|' && c != ';' && c != ':' && !char.IsControl(c) && !FileSafety.IsBidiControl(c))
                .ToArray()).Trim();

            if (clean.Length > MaxNameLength) clean = clean[..MaxNameLength].Trim();
            return clean.Length == 0 ? "Guest" : clean;
        }

        public static byte[] PackImage(string sender, byte[] imageBytes)
        {
            byte[] nameBytes = Encoding.UTF8.GetBytes(sender);
            byte[] packet = new byte[4 + nameBytes.Length + imageBytes.Length];

            BitConverter.GetBytes(nameBytes.Length).CopyTo(packet, 0);
            nameBytes.CopyTo(packet, 4);
            imageBytes.CopyTo(packet, 4 + nameBytes.Length);

            return packet;
        }

        public static (string Sender, byte[] ImageBytes) UnpackImage(byte[] packet)
        {
            int nameLength = BitConverter.ToInt32(packet, 0);
            string sender = Encoding.UTF8.GetString(packet, 4, nameLength);
            byte[] imageBytes = new byte[packet.Length - 4 - nameLength];
            Array.Copy(packet, 4 + nameLength, imageBytes, 0, imageBytes.Length);

            return (sender, imageBytes);
        }

        public static byte[] PackFile(string sender, string fileName, byte[] fileBytes)
        {
            byte[] senderBytes = Encoding.UTF8.GetBytes(sender);
            byte[] nameBytes = Encoding.UTF8.GetBytes(fileName);
            byte[] packet = new byte[8 + senderBytes.Length + nameBytes.Length + fileBytes.Length];

            BitConverter.GetBytes(senderBytes.Length).CopyTo(packet, 0);
            senderBytes.CopyTo(packet, 4);

            int offsetName = 4 + senderBytes.Length;
            BitConverter.GetBytes(nameBytes.Length).CopyTo(packet, offsetName);
            nameBytes.CopyTo(packet, offsetName + 4);

            fileBytes.CopyTo(packet, offsetName + 4 + nameBytes.Length);
            return packet;
        }

        public static (string Sender, string FileName, byte[] FileBytes) UnpackFile(byte[] packet)
        {
            int senderLen = BitConverter.ToInt32(packet, 0);
            string sender = Encoding.UTF8.GetString(packet, 4, senderLen);

            int offsetName = 4 + senderLen;
            int nameLen = BitConverter.ToInt32(packet, offsetName);
            string fileName = Encoding.UTF8.GetString(packet, offsetName + 4, nameLen);

            int offsetData = offsetName + 4 + nameLen;
            byte[] fileBytes = new byte[packet.Length - offsetData];
            Array.Copy(packet, offsetData, fileBytes, 0, fileBytes.Length);

            return (sender, fileName, fileBytes);
        }

    }
}
