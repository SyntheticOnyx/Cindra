using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Cindra.Network
{
    public static class RoomSecurity
    {
        public const byte HandshakeVersion = 1;
        public const int SaltBytes = 16;
        public const int ProofBytes = 32;
        private const int PasswordIterations = 600_000;

        public static byte[] NewSalt() => RandomNumberGenerator.GetBytes(SaltBytes);

        public static byte[] PasswordKey(string password, byte[] salt) =>
            Rfc2898DeriveBytes.Pbkdf2(password, salt, PasswordIterations, HashAlgorithmName.SHA256, 32);
    }

    public sealed class KeyExchange : IDisposable
    {
        private const int MaxPublicKeyBytes = 256;
        private readonly ECDiffieHellman _own = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);

        public byte[] ClientHello() => [RoomSecurity.HandshakeVersion, .. _own.PublicKey.ExportSubjectPublicKeyInfo()];

        public byte[] ServerHello(byte[] salt) =>
            [RoomSecurity.HandshakeVersion, .. salt, .. _own.PublicKey.ExportSubjectPublicKeyInfo()];

        public static bool TryReadClientHello(byte[] hello, out byte[] publicKey)
        {
            publicKey = Array.Empty<byte>();
            if (hello.Length < 2 || hello.Length > 1 + MaxPublicKeyBytes || hello[0] != RoomSecurity.HandshakeVersion) return false;
            publicKey = hello[1..];
            return true;
        }

        public static bool TryReadServerHello(byte[] hello, out byte[] salt, out byte[] publicKey)
        {
            salt = publicKey = Array.Empty<byte>();
            int start = 1 + RoomSecurity.SaltBytes;
            if (hello.Length <= start || hello.Length > start + MaxPublicKeyBytes || hello[0] != RoomSecurity.HandshakeVersion) return false;
            salt = hello[1..start];
            publicKey = hello[start..];
            return true;
        }

        public SessionKeys Complete(byte[] peerPublicKey, byte[] clientHello, byte[] serverHello)
        {
            using var peer = ECDiffieHellman.Create();
            peer.ImportSubjectPublicKeyInfo(peerPublicKey, out _);
            byte[] secret = _own.DeriveKeyFromHash(peer.PublicKey, HashAlgorithmName.SHA256);

            using var transcript = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (var hello in new[] { clientHello, serverHello })
            {
                transcript.AppendData(BitConverter.GetBytes(hello.Length));
                transcript.AppendData(hello);
            }
            return new SessionKeys(secret, transcript.GetHashAndReset());
        }

        public void Dispose() => _own.Dispose();
    }

    public sealed class SessionKeys
    {
        private const int KeyBytes = 32;
        private readonly byte[] _keys;
        private readonly byte[] _transcript;

        internal SessionKeys(byte[] secret, byte[] transcript)
        {
            _transcript = transcript;
            _keys = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, KeyBytes * 4, transcript,
                Encoding.ASCII.GetBytes("Cindra session keys 1"));
        }

        private byte[] Key(int index) => _keys[(index * KeyBytes)..((index + 1) * KeyBytes)];

        public Stream ClientStream(Stream network) => new SecureStream(network, Key(0), Key(1));
        public Stream ServerStream(Stream network) => new SecureStream(network, Key(1), Key(0));
        public DatagramCipher ClientDatagrams() => new(Key(2), Key(3));
        public DatagramCipher ServerDatagrams() => new(Key(3), Key(2));

        public byte[] ClientProof(byte[] passwordKey) => Proof(passwordKey, "client");
        public byte[] ServerProof(byte[] passwordKey) => Proof(passwordKey, "server");

        private byte[] Proof(byte[] passwordKey, string side)
        {
            byte[] message = [.. Encoding.ASCII.GetBytes(side), .. _transcript];
            return HMACSHA256.HashData(passwordKey, message);
        }
    }

    internal sealed class SecureStream : Stream
    {
        private const int MaxRecordBytes = 16 * 1024;
        private const int LengthBytes = 4;
        private const int TagBytes = 16;
        private const int NonceBytes = 12;

        private readonly Stream _network;
        private readonly AesGcm _seal;
        private readonly AesGcm _open;
        private readonly byte[] _outgoing = new byte[LengthBytes + MaxRecordBytes + TagBytes];
        private readonly byte[] _length = new byte[LengthBytes];
        private readonly byte[] _incoming = new byte[MaxRecordBytes + TagBytes];
        private readonly byte[] _clear = new byte[MaxRecordBytes];
        private ulong _sealed;
        private ulong _opened;
        private int _clearAt;
        private int _clearEnd;

        public SecureStream(Stream network, byte[] sendKey, byte[] receiveKey)
        {
            _network = network;
            _seal = new AesGcm(sendKey, TagBytes);
            _open = new AesGcm(receiveKey, TagBytes);
        }

        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_clearAt == _clearEnd && !await NextRecordAsync(ct).ConfigureAwait(false)) return 0;

            int count = Math.Min(buffer.Length, _clearEnd - _clearAt);
            _clear.AsMemory(_clearAt, count).CopyTo(buffer);
            _clearAt += count;
            return count;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
            ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();

        private async ValueTask<bool> NextRecordAsync(CancellationToken ct)
        {
            int got = await _network.ReadAtLeastAsync(_length, LengthBytes, throwOnEndOfStream: false, ct).ConfigureAwait(false);
            if (got == 0) return false;
            if (got < LengthBytes) throw new EndOfStreamException();

            int length = BinaryPrimitives.ReadInt32LittleEndian(_length);
            if (length <= 0 || length > MaxRecordBytes) throw new InvalidDataException("Invalid record.");

            await _network.ReadExactlyAsync(_incoming.AsMemory(0, length + TagBytes), ct).ConfigureAwait(false);
            Open(length);
            return true;
        }

        private void Open(int length)
        {
            Span<byte> nonce = stackalloc byte[NonceBytes];
            BinaryPrimitives.WriteUInt64LittleEndian(nonce[4..], _opened++);
            _open.Decrypt(nonce, _incoming.AsSpan(0, length), _incoming.AsSpan(length, TagBytes), _clear.AsSpan(0, length), _length);
            _clearAt = 0;
            _clearEnd = length;
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        {
            while (buffer.Length > 0)
            {
                int count = Math.Min(buffer.Length, MaxRecordBytes);
                Seal(buffer.Span[..count]);
                await _network.WriteAsync(_outgoing.AsMemory(0, LengthBytes + count + TagBytes), ct).ConfigureAwait(false);
                buffer = buffer[count..];
            }
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
            WriteAsync(buffer.AsMemory(offset, count), ct).AsTask();

        private void Seal(ReadOnlySpan<byte> clear)
        {
            Span<byte> nonce = stackalloc byte[NonceBytes];
            BinaryPrimitives.WriteUInt64LittleEndian(nonce[4..], _sealed++);
            BinaryPrimitives.WriteInt32LittleEndian(_outgoing, clear.Length);
            _seal.Encrypt(nonce, clear, _outgoing.AsSpan(LengthBytes, clear.Length),
                _outgoing.AsSpan(LengthBytes + clear.Length, TagBytes), _outgoing.AsSpan(0, LengthBytes));
        }

        public override Task FlushAsync(CancellationToken ct) => _network.FlushAsync(ct);
        public override void Flush() => _network.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) _network.Dispose();
            base.Dispose(disposing);
        }
    }
}
