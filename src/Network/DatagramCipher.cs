using Cindra.Core;
using System;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Threading;

namespace Cindra.Network
{
    public sealed class DatagramCipher
    {
        private const int HeaderBytes = 10;
        private const int TagBytes = 16;
        private const int NonceBytes = 12;
        private const int ReplayWindow = 4096;
        public const int Overhead = HeaderBytes + TagBytes;

        private readonly AesGcm _seal;
        private readonly AesGcm _open;
        private readonly ulong[] _seen = new ulong[ReplayWindow / 64];
        private long _sent;
        private ulong _newest;

        internal DatagramCipher(byte[] sendKey, byte[] receiveKey)
        {
            _seal = new AesGcm(sendKey, TagBytes);
            _open = new AesGcm(receiveKey, TagBytes);
        }

        public byte[] Seal(byte senderId, ReadOnlySpan<byte> datagram)
        {
            var packet = new byte[Overhead + datagram.Length];
            ulong number = (ulong)Interlocked.Increment(ref _sent);
            packet[0] = (byte)PacketType.Sealed;
            packet[1] = senderId;
            BinaryPrimitives.WriteUInt64LittleEndian(packet.AsSpan(2), number);

            Span<byte> nonce = stackalloc byte[NonceBytes];
            BinaryPrimitives.WriteUInt64LittleEndian(nonce[4..], number);
            lock (_seal)
                _seal.Encrypt(nonce, datagram, packet.AsSpan(HeaderBytes, datagram.Length),
                    packet.AsSpan(HeaderBytes + datagram.Length, TagBytes), packet.AsSpan(0, HeaderBytes));
            return packet;
        }

        public byte[]? Open(ReadOnlySpan<byte> packet)
        {
            if (packet.Length <= Overhead || packet[0] != (byte)PacketType.Sealed) return null;

            ulong number = BinaryPrimitives.ReadUInt64LittleEndian(packet[2..]);
            var clear = new byte[packet.Length - Overhead];
            Span<byte> nonce = stackalloc byte[NonceBytes];
            BinaryPrimitives.WriteUInt64LittleEndian(nonce[4..], number);

            lock (_open)
            {
                if (Seen(number)) return null;
                try
                {
                    _open.Decrypt(nonce, packet.Slice(HeaderBytes, clear.Length), packet[^TagBytes..], clear, packet[..HeaderBytes]);
                }
                catch (CryptographicException)
                {
                    return null;
                }
                Remember(number);
            }
            return clear;
        }

        private bool Seen(ulong number)
        {
            if (number > _newest) return false;
            if (_newest - number >= ReplayWindow) return true;
            return (_seen[number / 64 % (ulong)_seen.Length] & 1UL << (int)(number % 64)) != 0;
        }

        private void Remember(ulong number)
        {
            if (number > _newest)
            {
                if (number - _newest >= ReplayWindow) Array.Clear(_seen);
                else
                    for (ulong skipped = _newest + 1; skipped <= number; skipped++)
                        _seen[skipped / 64 % (ulong)_seen.Length] &= ~(1UL << (int)(skipped % 64));
                _newest = number;
            }
            _seen[number / 64 % (ulong)_seen.Length] |= 1UL << (int)(number % 64);
        }
    }
}
