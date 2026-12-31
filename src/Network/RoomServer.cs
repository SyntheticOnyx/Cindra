using Cindra.Core;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Cindra.Network
{
    public partial class RoomServer : IDisposable
    {
        public const byte HostClientId = 1;
        private static readonly TimeSpan AuthTimeout = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan BroadcastWaitLimit = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan SilenceCheckInterval = TimeSpan.FromSeconds(5);
        private const long SilenceLimitMs = 30_000;
        private const int FarewellWaitMs = 500;
        private const int SessionTokenBytes = 16;
        private const string OldVersionReply = "This room requires the latest version of Cindra.";

        private sealed class Member
        {
            public byte Id;
            public string Name = string.Empty;
            public string Ip = string.Empty;
            public SemaphoreSlim WriteLock = null!;
            public Stream Stream = null!;
            public DatagramCipher Datagrams = null!;
            public byte[] Token = Array.Empty<byte>();
            public Guid Author = Guid.NewGuid();
            public bool Returning;
            public bool Removed;
            public long HeardAt;
        }

        private int _pendingRelaySends;
        private int _transferId;
        private readonly ConcurrentDictionary<TcpClient, Member> _clients = new();
        private readonly ConcurrentDictionary<(byte Viewer, byte Sharer), bool> _hiddenStreams = new();
        private const int MaxFormerSessions = 200;
        private readonly Dictionary<string, Guid> _formerAuthors = new();
        private readonly Queue<string> _formerOrder = new();
        private TcpListener? _tcpListener;
        private UdpClient? _udpServer;
        private CancellationTokenSource? _cts;
        private byte _nextClientId = HostClientId + 1;
        private readonly object _registrationLock = new();
        private readonly object _broadcastOrderLock = new();
        private readonly List<(string Key, byte[] Packet)> _pins = new();

        private readonly ConcurrentDictionary<byte, IPEndPoint> _udpEndpoints = new();
        private readonly ConcurrentDictionary<byte, IPAddress> _clientAddresses = new();
        private readonly ConcurrentDictionary<byte, DatagramCipher> _udpCiphers = new();
        private readonly ConcurrentDictionary<string, byte> _bannedIps = new();
        private string _roomPassword = string.Empty;
        private byte[] _passwordSalt = Array.Empty<byte>();
        private Task<byte[]> _passwordKey = Task.FromResult(Array.Empty<byte>());

        private const int MaxPendingAuth = 32;
        private const int MaxPendingAuthPerIp = 4;
        private const int MaxPasswordFailures = 5;
        private static readonly TimeSpan PasswordLockout = TimeSpan.FromMinutes(1);
        private readonly Dictionary<IPAddress, int> _pendingAuth = new();
        private readonly Dictionary<IPAddress, (int Count, DateTime Last)> _passwordFailures = new();

        private const string RoomLockedReply = "The host locked the room.";
        private const string RoomUnlockedNotice = "The host unlocked the room.";
        private volatile bool _locked;

        public bool Locked => _locked;

        public void SetLocked(bool locked)
        {
            lock (_broadcastOrderLock)
            {
                if (_locked == locked) return;
                _locked = locked;
                if (IsRunning && _cts is { } running)
                    _ = BroadcastTcpAsync(PacketType.SystemNotice, Encoding.UTF8.GetBytes(locked ? RoomLockedReply : RoomUnlockedNotice), running.Token);
            }
        }

        private const int MaxRelayedKeys = 5000;
        private readonly HashSet<string> _relayedKeys = new();
        private readonly Queue<string> _relayedOrder = new();
        private readonly Dictionary<byte, byte[]> _avatars = new();

        public bool IsRunning { get; private set; }

        public void Start(int tcpPort = 5500, int udpPort = 5501, string password = "", IPAddress? listenOn = null)
        {
            if (IsRunning) return;

            _roomPassword = password;
            byte[] salt = RoomSecurity.NewSalt();
            _passwordSalt = salt;
            _passwordKey = Task.Run(() => RoomSecurity.PasswordKey(password, salt));
            _cts = new CancellationTokenSource();

            _tcpListener = new TcpListener(listenOn ?? IPAddress.Any, tcpPort);
            _tcpListener.Start();

            _udpServer = new UdpClient(new IPEndPoint(listenOn ?? IPAddress.Any, udpPort));
            IgnoreUdpConnectionReset(_udpServer);
            _udpServer.Client.SendBufferSize = 4 * 1024 * 1024;
            _udpServer.Client.ReceiveBufferSize = 4 * 1024 * 1024;
            IsRunning = true;

            var token = _cts.Token;
            var listener = _tcpListener;
            var udp = _udpServer;

            _ = Task.Run(() => AcceptClientsAsync(listener, token));
            _ = Task.Run(() => RelayUdpAsync(udp, token));
            _ = Task.Run(() => DropSilentClientsAsync(token));
        }

        private async Task DropSilentClientsAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(SilenceCheckInterval, ct);
                }
                catch (OperationCanceledException) { break; }

                long now = Environment.TickCount64;
                foreach (var (client, member) in _clients)
                {
                    if (now - Volatile.Read(ref member.HeardAt) > SilenceLimitMs)
                        client.Close();
                }
            }
        }

        private async Task AcceptClientsAsync(TcpListener listener, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient? client = null;
                try
                {
                    client = await listener.AcceptTcpClientAsync(ct);
                    client.NoDelay = true;
                    client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                    _ = HandleClientAsync(client, ct);
                }
                catch (Exception ex)
                {
                    client?.Close();
                    if (ct.IsCancellationRequested) break;

                    Trace.TraceWarning($"[RoomServer] Accept failed: {ex.Message}");
                    try { await Task.Delay(200, ct); }
                    catch (OperationCanceledException) { break; }
                }
            }
        }

        private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
        {
            var header = new byte[5];
            IPAddress? pendingFrom = null;

            try
            {
                var network = client.GetStream();
                var remoteAddress = (client.Client.RemoteEndPoint as IPEndPoint)?.Address;
                if (remoteAddress == null) return;
                string clientIp = remoteAddress.ToString();

                if (!TryReserveAuth(remoteAddress)) return;
                pendingFrom = remoteAddress;

                string username;
                byte[] proof;
                int clientProtocol;
                byte[]? resume = null;
                SessionKeys keys;
                Stream stream;

                using (var authCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    authCts.CancelAfter(AuthTimeout);

                    if (await BinaryProtocol.ReadSmallAsync(network, authCts.Token) is not { } hello) return;
                    if (hello.Type == PacketType.AuthRequest)
                    {
                        await BinaryProtocol.SendTcpAsync(network, PacketType.AuthFailure, Encoding.UTF8.GetBytes(OldVersionReply), ct);
                        return;
                    }
                    if (hello.Type != PacketType.Hello || !KeyExchange.TryReadClientHello(hello.Body, out var clientKey)) return;

                    using var exchange = new KeyExchange();
                    byte[] serverHello = exchange.ServerHello(_passwordSalt);
                    await BinaryProtocol.SendTcpAsync(network, PacketType.Hello, serverHello, authCts.Token);
                    keys = exchange.Complete(clientKey, hello.Body, serverHello);
                    stream = keys.ServerStream(network);

                    if (await BinaryProtocol.ReadSmallAsync(stream, authCts.Token) is not { } request) return;
                    if (request.Type != PacketType.AuthRequest || request.Body.Length <= RoomSecurity.ProofBytes) return;

                    proof = request.Body[..RoomSecurity.ProofBytes];
                    string identity = Encoding.UTF8.GetString(request.Body, RoomSecurity.ProofBytes, request.Body.Length - RoomSecurity.ProofBytes);
                    int mark = identity.IndexOf(AppInfo.VersionMark);
                    if (mark < 0 || mark + 1 >= identity.Length) return;

                    clientProtocol = identity[mark + 1];
                    username = BinaryProtocol.SanitizeName(identity.Substring(0, mark));
                    if (identity.Length == mark + 2 + SessionTokenBytes * 2)
                        resume = ParseToken(identity.Substring(mark + 2));
                }

                if (_bannedIps.ContainsKey(clientIp))
                {
                    await BinaryProtocol.SendTcpAsync(stream, PacketType.AuthFailure, Encoding.UTF8.GetBytes("You are banned from this room."), ct);
                    return;
                }

                if (IsLockedOut(remoteAddress))
                {
                    await BinaryProtocol.SendTcpAsync(stream, PacketType.AuthFailure, Encoding.UTF8.GetBytes("Too many wrong passwords. Try again in a minute."), ct);
                    return;
                }

                byte[] passwordKey = await _passwordKey;
                if (!CryptographicOperations.FixedTimeEquals(proof, keys.ClientProof(passwordKey)))
                {
                    bool hasPassword = !string.IsNullOrEmpty(_roomPassword);
                    if (hasPassword) CountPasswordFailure(remoteAddress);
                    string reason = hasPassword ? "Invalid room password." : "This room has no password. Leave the password field empty.";
                    await BinaryProtocol.SendTcpAsync(stream, PacketType.AuthFailure, Encoding.UTF8.GetBytes(reason), ct);
                    return;
                }
                lock (_passwordFailures) _passwordFailures.Remove(remoteAddress);

                var writeLock = new SemaphoreSlim(0, 1);
                var member = new Member
                {
                    Name = username, Ip = clientIp, WriteLock = writeLock, Stream = stream,
                    Datagrams = keys.ServerDatagrams(), HeardAt = long.MaxValue
                };
                bool isHostEntering = IPAddress.IsLoopback(remoteAddress) && !_clientAddresses.ContainsKey(HostClientId);
                if (_locked && !isHostEntering && !IsMemberComingBack(resume))
                {
                    await BinaryProtocol.SendTcpAsync(stream, PacketType.AuthFailure, Encoding.UTF8.GetBytes(RoomLockedReply), ct);
                    return;
                }
                if (!TryRegisterClient(client, remoteAddress, member, resume, ct, out bool resumed))
                {
                    await BinaryProtocol.SendTcpAsync(stream, PacketType.AuthFailure, Encoding.UTF8.GetBytes("Room is full."), ct);
                    return;
                }
                byte assignedId = member.Id;

                try
                {
                    byte[] welcome = [.. keys.ServerProof(passwordKey), assignedId, AppInfo.ProtocolVersion, .. member.Token];
                    await BinaryProtocol.SendTcpAsync(stream, PacketType.AuthSuccess, welcome, ct);
                    await SendHistoryAsync(stream, member, resumed || member.Returning, ct);

                    byte[][] pins, avatars;
                    lock (_broadcastOrderLock)
                    {
                        pins = _pins.Select(p => p.Packet).ToArray();
                        avatars = _avatars.Values.ToArray();
                    }
                    foreach (var pin in pins)
                        await BinaryProtocol.SendTcpAsync(stream, PacketType.PinMessage, pin, ct);
                    foreach (var avatar in avatars)
                        await BinaryProtocol.SendTcpAsync(stream, PacketType.Avatar, avatar, ct);

                    await BinaryProtocol.SendTcpAsync(stream, PacketType.Avatar, new[] { assignedId }, ct);
                }
                finally
                {
                    writeLock.Release();
                }

                ReleaseAuth(pendingFrom);
                pendingFrom = null;

                if (resumed) await BroadcastTcpAsync(PacketType.ScreenStop, new[] { assignedId }, ct);
                await BroadcastUserListAsync(ct);
                if (!resumed)
                {
                    await BroadcastTcpAsync(PacketType.SystemNotice, Encoding.UTF8.GetBytes($"{username} joined the room."), ct);
                    if (clientProtocol != AppInfo.ProtocolVersion)
                        await BroadcastTcpAsync(PacketType.SystemNotice, Encoding.UTF8.GetBytes($"{username} is using a different version of Cindra."), ct);
                }

                if (!resumed && !member.Returning && _shareHistory)
                    _ = SendToClientAsync(client, member, PacketType.SystemNotice, Encoding.UTF8.GetBytes(HistoryOnNotice), ct);

                var transfers = new ChunkAssembler(maxOpen: 2);
                Action heard = () => Volatile.Write(ref member.HeardAt, Environment.TickCount64);
                heard();

                while (!ct.IsCancellationRequested)
                {
                    if (!await BinaryProtocol.ReadExactAsync(stream, header, 5, ct, heard)) break;

                    var type = (PacketType)header[0];
                    int length = BitConverter.ToInt32(header, 1);
                    if (!IsSentByClients(type) || length < 0 || length > BinaryProtocol.MaxPayloadFor(type)) break;

                    var body = await BinaryProtocol.ReadPayloadAsync(stream, length, ct, heard);
                    if (body == null) break;

                    int? transferId = null;
                    if (type == PacketType.Heartbeat)
                    {
                        _ = SendToClientAsync(client, member, PacketType.Heartbeat, Array.Empty<byte>(), ct);
                        continue;
                    }
                    if (type == PacketType.Chunk)
                    {
                        if (transfers.Add(body) is not { } done) continue;
                        (transferId, type, body) = done;
                    }
                    bool posted = type == PacketType.PostMessage;
                    uint replyTo = 0;
                    if (posted && !ThreadProtocol.TryUnwrap(body, out replyTo, out type, out body)) break;

                    if (type is PacketType.KickUser or PacketType.BanUser)
                    {
                        if (assignedId != HostClientId || body.Length == 0 || body[0] == HostClientId) continue;

                        byte targetId = body[0];
                        var targetEntry = _clients.FirstOrDefault(kv => kv.Value.Id == targetId);
                        if (targetEntry.Key != null)
                        {
                            if (type == PacketType.BanUser)
                                _bannedIps[targetEntry.Value.Ip] = 1;

                            string action = type == PacketType.BanUser ? "banned" : "kicked";
                            await BroadcastTcpAsync(PacketType.SystemNotice, Encoding.UTF8.GetBytes($"{targetEntry.Value.Name} was {action} by Host."), ct);
                            targetEntry.Value.Removed = true;
                            await Task.WhenAny(SayGoodbyeAsync(targetEntry.Key, targetEntry.Value), Task.Delay(BroadcastWaitLimit, ct));
                            targetEntry.Key.Close();
                        }
                    }
                    else if (type == PacketType.ScreenStop) await BroadcastTcpAsync(PacketType.ScreenStop, new[] { assignedId }, ct);
                    else if (type == PacketType.PinMessage) await AddPinAsync(body, assignedId, username, ct);
                    else if (type == PacketType.UnpinMessage) await RemovePinAsync(body, ct);
                    else if (type == PacketType.Avatar) await SetAvatarAsync(client, assignedId, body, ct);
                    else if (type == PacketType.EditMessage) await EditAsync(body, member, ct);
                    else if (type == PacketType.DeleteMessage) await DeleteAsync(body, member, ct);
                    else if (type == PacketType.ReactMessage) await ReactAsync(body, member, ct);
                    else if (!posted) break;
                    else
                    {
                        var message = BinaryProtocol.SetSender(type, body, assignedId, username);
                        if (message == null) break;

                        Remember(type, message);
                        await DeliverAsync(type, message, client, member, replyTo, ReferenceEquals(message, body) ? transferId : null, ct);
                    }
                }
            }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                    Trace.TraceWarning($"[RoomServer] Client connection ended: {ex.Message}");
            }
            finally
            {
                ReleaseAuth(pendingFrom);
                if (_clients.TryRemove(client, out var removed))
                {
                    lock (_broadcastOrderLock) _avatars.Remove(removed.Id);

                    _clientAddresses.TryRemove(removed.Id, out _);
                    _udpEndpoints.TryRemove(removed.Id, out _);
                    _udpCiphers.TryRemove(removed.Id, out _);
                    ForgetHiddenStreams(removed.Id);
                    RememberSession(removed);
                    client.Close();

                    if (!ct.IsCancellationRequested)
                    {
                        try
                        {
                            await BroadcastTcpAsync(PacketType.ScreenStop, new[] { removed.Id }, ct);
                            await BroadcastUserListAsync(ct);
                            await BroadcastTcpAsync(PacketType.SystemNotice, Encoding.UTF8.GetBytes($"{removed.Name} left the room."), ct);
                        }
                        catch (OperationCanceledException) { }
                    }
                }
                client.Close();
            }
        }

        private static byte[]? ParseToken(string text)
        {
            try
            {
                return Convert.FromHexString(text);
            }
            catch (FormatException)
            {
                return null;
            }
        }

        private void RememberSession(Member member)
        {
            if (member.Removed) return;
            string token = Convert.ToHexString(member.Token);
            lock (_formerAuthors)
            {
                _formerAuthors[token] = member.Author;
                _formerOrder.Enqueue(token);
                if (_formerOrder.Count > MaxFormerSessions) _formerAuthors.Remove(_formerOrder.Dequeue());
            }
        }

        private void ForgetHiddenStreams(byte id)
        {
            foreach (var key in _hiddenStreams.Keys)
                if (key.Viewer == id || key.Sharer == id) _hiddenStreams.TryRemove(key, out _);
        }

        private bool TryRegisterClient(TcpClient client, IPAddress address, Member member, byte[]? resume, CancellationToken ct, out bool resumed)
        {
            lock (_registrationLock)
            {
                byte id = 0;
                resumed = false;
                if (ct.IsCancellationRequested) return false;

                var stale = resume == null
                    ? default
                    : _clients.FirstOrDefault(kv => kv.Value.Token.Length > 0 && CryptographicOperations.FixedTimeEquals(kv.Value.Token, resume));
                if (stale.Key != null && _clients.TryRemove(stale.Key, out var previous))
                {
                    id = previous.Id;
                    resumed = true;
                    member.Author = previous.Author;
                    _udpEndpoints.TryRemove(id, out _);
                    foreach (var key in _hiddenStreams.Keys)
                        if (key.Viewer == id) _hiddenStreams.TryRemove(key, out _);
                    lock (_broadcastOrderLock) _avatars.Remove(id);
                    stale.Key.Close();
                }
                else if (IPAddress.IsLoopback(address) && !_clientAddresses.ContainsKey(HostClientId))
                {
                    id = HostClientId;
                }
                else
                {
                    for (int attempt = 0; attempt < byte.MaxValue; attempt++)
                    {
                        byte candidate = _nextClientId;
                        _nextClientId = candidate == byte.MaxValue ? (byte)(HostClientId + 1) : (byte)(candidate + 1);

                        if (!_clientAddresses.ContainsKey(candidate))
                        {
                            id = candidate;
                            break;
                        }
                    }
                    if (id == 0) return false;
                }

                if (!resumed && resume != null)
                {
                    lock (_formerAuthors)
                        if (_formerAuthors.Remove(Convert.ToHexString(resume), out var former))
                        {
                            member.Author = former;
                            member.Returning = true;
                        }
                }
                member.Id = id;
                member.Token = RandomNumberGenerator.GetBytes(SessionTokenBytes);
                _clientAddresses[id] = address;
                _udpCiphers[id] = member.Datagrams;
                _clients[client] = member;
                return true;
            }
        }

        private static bool IsSentByClients(PacketType type) => type is
            PacketType.PinMessage or PacketType.UnpinMessage or PacketType.ScreenStop
            or PacketType.KickUser or PacketType.BanUser or PacketType.Avatar or PacketType.Chunk or PacketType.Heartbeat
            or PacketType.PostMessage or PacketType.EditMessage or PacketType.DeleteMessage or PacketType.ReactMessage;

        private Task SendMessageAsync(TcpClient client, Member member, PacketType type, byte[] payload, CancellationToken ct) =>
            payload.Length > ChunkedTransfer.Threshold && ChunkedTransfer.CanSplit(type)
                ? SendInChunksAsync(client, member, type, payload, ct)
                : SendToClientAsync(client, member, type, payload, ct);

        private async Task SendInChunksAsync(TcpClient client, Member member, PacketType type, byte[] payload, CancellationToken ct)
        {
            try
            {
                if (client.Connected)
                    await ChunkedTransfer.SendAsync(member.Stream, member.WriteLock, Interlocked.Increment(ref _transferId), type, payload, ct: ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                    Trace.TraceWarning($"[RoomServer] Send {type} failed: {ex.Message}");
                client.Close();
            }
        }

        private static async Task SayGoodbyeAsync(TcpClient client, Member member)
        {
            try
            {
                await member.WriteLock.WaitAsync().ConfigureAwait(false);
                try
                {
                    await BinaryProtocol.SendTcpAsync(member.Stream, PacketType.Goodbye, Array.Empty<byte>()).ConfigureAwait(false);
                    client.Client.Shutdown(SocketShutdown.Send);
                }
                finally
                {
                    member.WriteLock.Release();
                }
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"[RoomServer] Farewell failed: {ex.Message}");
            }
        }

        private Task SetAvatarAsync(TcpClient sender, byte id, byte[] image, CancellationToken ct)
        {
            if (image.Length > 0 && !BinaryProtocol.IsAvatarImage(image)) return Task.CompletedTask;
            byte[] packet = [id, .. image];

            lock (_broadcastOrderLock)
            {
                if (image.Length > 0) _avatars[id] = packet;
                else if (!_avatars.Remove(id)) return Task.CompletedTask;
                return BroadcastTcpAsync(PacketType.Avatar, packet, ct, except: sender);
            }
        }

        private bool IsMemberComingBack(byte[]? resume)
        {
            if (resume == null) return false;
            if (_clients.Values.Any(m => m.Token.Length > 0 && CryptographicOperations.FixedTimeEquals(m.Token, resume))) return true;
            lock (_formerAuthors) return _formerAuthors.ContainsKey(Convert.ToHexString(resume));
        }

        private bool TryReserveAuth(IPAddress address)
        {
            lock (_pendingAuth)
            {
                _pendingAuth.TryGetValue(address, out int mine);
                if (mine >= MaxPendingAuthPerIp || _pendingAuth.Values.Sum() >= MaxPendingAuth) return false;
                _pendingAuth[address] = mine + 1;
                return true;
            }
        }

        private void ReleaseAuth(IPAddress? address)
        {
            if (address == null) return;
            lock (_pendingAuth)
            {
                if (!_pendingAuth.TryGetValue(address, out int count)) return;
                if (count <= 1) _pendingAuth.Remove(address);
                else _pendingAuth[address] = count - 1;
            }
        }

        private bool IsLockedOut(IPAddress address)
        {
            lock (_passwordFailures)
            {
                if (!_passwordFailures.TryGetValue(address, out var failure)) return false;
                if (DateTime.UtcNow - failure.Last >= PasswordLockout)
                {
                    _passwordFailures.Remove(address);
                    return false;
                }
                return failure.Count >= MaxPasswordFailures && !IPAddress.IsLoopback(address);
            }
        }

        private void CountPasswordFailure(IPAddress address)
        {
            lock (_passwordFailures)
            {
                _passwordFailures.TryGetValue(address, out var failure);
                _passwordFailures[address] = (failure.Count + 1, DateTime.UtcNow);
            }
        }

        private void Remember(PacketType type, byte[] body)
        {
            if (body.Length > PinProtocol.MaxBodyBytes) return;
            string key = PinProtocol.KeyOf(type, body);
            lock (_broadcastOrderLock)
            {
                if (!_relayedKeys.Add(key)) return;
                _relayedOrder.Enqueue(key);
                if (_relayedOrder.Count > MaxRelayedKeys) _relayedKeys.Remove(_relayedOrder.Dequeue());
            }
        }

        private Task AddPinAsync(byte[] packet, byte pinnerId, string pinnerName, CancellationToken ct)
        {
            var pin = PinProtocol.Unpack(packet);
            string key = PinProtocol.KeyOf(pin.Type, pin.Body);
            if (pin.PinnedBy != pinnerName) packet = PinProtocol.Pack(pinnerName, pin.Time, pin.Type, pin.Body);

            lock (_broadcastOrderLock)
            {
                if (pinnerId != HostClientId && !_relayedKeys.Contains(key)) return Task.CompletedTask;
                if (_pins.Count >= PinProtocol.MaxPins || _pins.Any(p => p.Key == key)) return Task.CompletedTask;
                _pins.Add((key, packet));
                return BroadcastTcpAsync(PacketType.PinMessage, packet, ct);
            }
        }

        private Task RemovePinAsync(byte[] body, CancellationToken ct)
        {
            string key = Encoding.ASCII.GetString(body);
            lock (_broadcastOrderLock)
            {
                if (_pins.RemoveAll(p => p.Key == key) == 0) return Task.CompletedTask;
                return BroadcastTcpAsync(PacketType.UnpinMessage, body, ct);
            }
        }

        private Task BroadcastUserListAsync(CancellationToken ct)
        {
            lock (_broadcastOrderLock)
            {
                string list = string.Join(";", _clients.Values.Select(u => $"{u.Id}:{u.Name}"));
                return BroadcastTcpAsync(PacketType.UserListUpdate, Encoding.UTF8.GetBytes(list), ct);
            }
        }

        private Task BroadcastTcpAsync(PacketType type, byte[] payload, CancellationToken ct, TcpClient? except = null)
        {
            Task[] tasks;
            lock (_broadcastOrderLock)
            {
                tasks = _clients.ToArray()
                    .Where(kv => kv.Key != except)
                    .Select(kv => SendToClientAsync(kv.Key, kv.Value, type, payload, ct))
                    .ToArray();
            }

            return Task.WhenAny(Task.WhenAll(tasks), Task.Delay(BroadcastWaitLimit, ct));
        }

        private static async Task SendToClientAsync(TcpClient client, Member member, PacketType type, byte[] payload, CancellationToken ct)
        {
            try
            {
                await member.WriteLock.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    if (client.Connected)
                        await BinaryProtocol.SendTcpAsync(member.Stream, type, payload, ct).ConfigureAwait(false);
                }
                finally
                {
                    member.WriteLock.Release();
                }
            }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                    Trace.TraceWarning($"[RoomServer] Send {type} failed: {ex.Message}");
                client.Close();
            }
        }

        private async Task RelayUdpAsync(UdpClient udp, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var result = await udp.ReceiveAsync(ct);
                    if (result.Buffer.Length < 2) continue;

                    byte senderId = result.Buffer[1];

                    if (!_clientAddresses.TryGetValue(senderId, out var expected) || !expected.Equals(result.RemoteEndPoint.Address))
                        continue;

                    if (!_udpCiphers.TryGetValue(senderId, out var cipher)) continue;
                    byte[]? packet = cipher.Open(result.Buffer);
                    if (packet == null || packet.Length < 2 || packet[1] != senderId) continue;

                    if ((PacketType)packet[0] is not (PacketType.UdpRegister or PacketType.ScreenSlice or PacketType.ScreenVideo
                        or PacketType.ScreenResend or PacketType.StreamFeedback or PacketType.Typing or PacketType.VoiceState
                        or PacketType.Ping or PacketType.LinkStats or PacketType.StreamHide or PacketType.VoiceAdpcm or PacketType.StreamAdpcm))
                        continue;

                    _udpEndpoints[senderId] = result.RemoteEndPoint;

                    if (packet[0] == (byte)PacketType.UdpRegister)
                        continue;

                    if (packet[0] == (byte)PacketType.Ping)
                    {
                        packet[0] = (byte)PacketType.Pong;
                        byte[] pong = cipher.Seal(0, packet);
                        await udp.SendAsync(pong, pong.Length, result.RemoteEndPoint);
                        continue;
                    }

                    if (packet[0] == (byte)PacketType.StreamHide)
                    {
                        if (packet.Length < 4) continue;
                        if (packet[3] != 0) _hiddenStreams[(senderId, packet[2])] = true;
                        else _hiddenStreams.TryRemove((senderId, packet[2]), out _);
                    }

                    bool isFeedback = packet[0] is (byte)PacketType.StreamFeedback or (byte)PacketType.ScreenResend or (byte)PacketType.StreamHide
                        && packet.Length >= 3;
                    bool isStream = packet[0] is (byte)PacketType.ScreenSlice or (byte)PacketType.ScreenVideo or (byte)PacketType.StreamAdpcm;

                    foreach (var kv in _udpEndpoints.ToArray())
                    {
                        if (kv.Key != senderId && (!isFeedback || kv.Key == packet[2])
                            && !(isStream && _hiddenStreams.ContainsKey((kv.Key, senderId)))
                            && _udpCiphers.TryGetValue(kv.Key, out var theirs))
                        {
                            int pending = Volatile.Read(ref _pendingRelaySends);
                            if (packet[0] == (byte)PacketType.ScreenSlice && pending > 30) continue;
                            if (packet[0] == (byte)PacketType.ScreenVideo && pending > 200) continue;

                            byte[] datagram = theirs.Seal(0, packet);
                            Interlocked.Increment(ref _pendingRelaySends);
                            try
                            {
                                _ = udp.SendAsync(datagram, datagram.Length, kv.Value)
                                    .ContinueWith(_ => Interlocked.Decrement(ref _pendingRelaySends), TaskContinuationOptions.ExecuteSynchronously);
                            }
                            catch (Exception ex)
                            {
                                Interlocked.Decrement(ref _pendingRelaySends);
                                Trace.TraceWarning($"[RoomServer] UDP relay failed: {ex.Message}");
                            }
                        }
                    }
                }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                catch (Exception ex)
                {
                    if (ct.IsCancellationRequested) break;
                    Trace.TraceWarning($"[RoomServer] UDP receive failed: {ex.Message}");
                }
            }
        }

        public void Dispose()
        {
            IsRunning = false;
            var farewells = _clients.ToArray()
                .Select(kv => SayGoodbyeAsync(kv.Key, kv.Value))
                .ToArray();
            Task.WaitAll(farewells, FarewellWaitMs);
            _cts?.Cancel();
            _tcpListener?.Stop();
            _udpServer?.Close();

            lock (_registrationLock)
            {
                foreach (var c in _clients.Keys) c.Close();
                _clients.Clear();
                _clientAddresses.Clear();
                _udpEndpoints.Clear();
                _udpCiphers.Clear();
                _bannedIps.Clear();
                _locked = false;
                _hiddenStreams.Clear();
            }
            lock (_broadcastOrderLock)
            {
                _pins.Clear();
                _avatars.Clear();
                _relayedKeys.Clear();
                _relayedOrder.Clear();
            }
            lock (_passwordFailures) _passwordFailures.Clear();
            ClearPosts();
            lock (_formerAuthors) { _formerAuthors.Clear(); _formerOrder.Clear(); }
        }

        private static void IgnoreUdpConnectionReset(UdpClient udp)
        {
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    const int SIO_UDP_CONNRESET = -1744830452;
                    udp.Client.IOControl((IOControlCode)SIO_UDP_CONNRESET, new byte[] { 0, 0, 0, 0 }, null);
                }
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"[RoomServer] SIO_UDP_CONNRESET not applied: {ex.Message}");
            }
        }
    }
}
