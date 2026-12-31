using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Cindra.Core
{
    public sealed class Upload
    {
        private long _sent;

        public Upload(string? name, long total)
        {
            Name = name;
            Total = total;
        }

        public string? Name { get; }
        public long Total { get; }
        public long Sent => Interlocked.Read(ref _sent);
        public void Advance(int bytes) => Interlocked.Add(ref _sent, bytes);
    }

    public static class ChunkedTransfer
    {
        public const int ChunkBytes = 64 * 1024;
        public const int HeaderBytes = 13;
        public const int Threshold = 256 * 1024;

        public static bool CanSplit(PacketType type) =>
            type is PacketType.PinMessage or PacketType.PostMessage or PacketType.Posted;

        public static async Task SendAsync(Stream stream, SemaphoreSlim writeLock, int id, PacketType type, byte[] payload,
            Upload? upload = null, CancellationToken ct = default)
        {
            for (int offset = 0; offset < payload.Length; offset += ChunkBytes)
            {
                int count = Math.Min(ChunkBytes, payload.Length - offset);
                var chunk = new byte[HeaderBytes + count];
                BitConverter.GetBytes(id).CopyTo(chunk, 0);
                chunk[4] = (byte)type;
                BitConverter.GetBytes(payload.Length).CopyTo(chunk, 5);
                BitConverter.GetBytes(offset).CopyTo(chunk, 9);
                Buffer.BlockCopy(payload, offset, chunk, HeaderBytes, count);

                await writeLock.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    await BinaryProtocol.SendTcpAsync(stream, PacketType.Chunk, chunk, ct).ConfigureAwait(false);
                }
                finally
                {
                    writeLock.Release();
                }
                upload?.Advance(count);
            }
        }
    }

    public sealed class ChunkAssembler
    {
        private sealed class Transfer
        {
            public PacketType Type;
            public int Total;
            public int Received;
            public readonly List<byte[]> Parts = new();
        }

        private readonly Dictionary<int, Transfer> _open = new();
        private readonly int _maxOpen;

        public ChunkAssembler(int maxOpen) => _maxOpen = maxOpen;

        public (int Id, PacketType Type, byte[] Body)? Add(byte[] chunk)
        {
            if (chunk.Length <= ChunkedTransfer.HeaderBytes) throw new InvalidDataException("Empty chunk.");
            int id = BitConverter.ToInt32(chunk, 0);
            var type = (PacketType)chunk[4];
            int total = BitConverter.ToInt32(chunk, 5);
            int offset = BitConverter.ToInt32(chunk, 9);
            int count = chunk.Length - ChunkedTransfer.HeaderBytes;

            if (!_open.TryGetValue(id, out var transfer))
            {
                if (offset != 0 || _open.Count >= _maxOpen || !ChunkedTransfer.CanSplit(type)
                    || total <= 0 || total > BinaryProtocol.MaxPayloadFor(type))
                    throw new InvalidDataException("Invalid transfer.");
                _open[id] = transfer = new Transfer { Type = type, Total = total };
            }

            if (type != transfer.Type || total != transfer.Total || offset != transfer.Received || count > total - offset)
                throw new InvalidDataException("Chunk out of order.");

            transfer.Parts.Add(chunk[ChunkedTransfer.HeaderBytes..]);
            transfer.Received += count;
            if (transfer.Received < transfer.Total) return null;

            _open.Remove(id);
            var body = new byte[total];
            int written = 0;
            foreach (var part in transfer.Parts)
            {
                part.CopyTo(body, written);
                written += part.Length;
            }
            return (id, type, body);
        }
    }
}
