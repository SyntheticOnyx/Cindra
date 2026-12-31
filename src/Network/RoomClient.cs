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
    public class RoomClient : IDisposable
    {
        private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan UdpKeepAliveInterval = TimeSpan.FromSeconds(3);
        private static readonly TimeSpan PingInterval = TimeSpan.FromMilliseconds(1500);
        private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(5);
        private const long SilenceLimitMs = 20_000;
        private const long PingLostAfterMs = 2000;
        private const long LinkExpiryMs = 6000;
        private const int PingWindow = 20;
        private const int SessionTokenBytes = 16;

        private TcpClient? _tcpClient;
        private Stream? _stream;
        private UdpClient? _udpClient;
        private volatile DatagramCipher? _udpCipher;
        private IPEndPoint? _serverUdpEndPoint;
        private CancellationTokenSource? _cts;
        private readonly SemaphoreSlim _sendLock = new(1, 1);
        private readonly SemaphoreSlim _uploadTurn = new(1, 1);
        private readonly ChunkAssembler _incoming = new(maxOpen: 256);
        private readonly ConcurrentDictionary<int, (PacketType Type, byte[] Body)> _awaitingEcho = new();
        private readonly ConcurrentDictionary<int, Upload> _uploads = new();
        private readonly ConcurrentDictionary<byte, bool> _streamHidden = new();
        private readonly ConcurrentDictionary<byte, (int Ping, int Loss, long At)> _links = new();
        private readonly List<(ushort Sequence, long SentAt, bool Answered)> _pings = new();
        private ushort _pingSequence;
        private double _smoothedPing = -1;
        private int _transferId;
        private long _heardAt;

        private volatile bool _disposed;
        private volatile bool _serverTakesAvatars;
        private volatile bool _roomClosing;
        private volatile byte[]? _avatar;

        public byte ClientId { get; private set; }
        public byte ServerProtocol { get; private set; }
        public byte[]? SessionToken { get; private set; }
        public bool DroppedUnexpectedly { get; private set; }
        public string Username { get; private set; } = string.Empty;
        public bool IsConnected => !_disposed && (_tcpClient?.Connected ?? false);
        public ConcurrentDictionary<byte, string> ConnectedUsers { get; } = new();
        public IReadOnlyList<Upload> Uploads => _uploads.OrderBy(u => u.Key).Select(u => u.Value).ToList();

        public event Action<ChatMessage>? OnMessageReceived;
        public event Action<byte[]>? OnUdpPacketReceived;
        public event Action<byte>? OnScreenStopped;
        public event Action? OnUsersUpdated;
        public event Action<string>? OnDisconnected;
        public event Action<PinnedMessage>? OnPinned;
        public event Action<string>? OnUnpinned;
        public event Action<byte, byte[]?>? OnAvatarChanged;
        public event Action<uint, string, string>? OnMessageEdited;
        public event Action<uint, string>? OnMessageDeleted;
        public event Action<uint, IReadOnlyList<Reaction>>? OnReactions;

        public Task SetAvatarAsync(byte[]? png)
        {
            _avatar = png;
            return _serverTakesAvatars ? SafeSendTcpAsync(PacketType.Avatar, png ?? Array.Empty<byte>()) : Task.CompletedTask;
        }

        public async Task<(bool Success, ConnectFailure Failure, string Detail)> ConnectAsync(string ip, string username, string password = "", int tcpPort = 5500, int udpPort = 5501, byte[]? resume = null)
        {
            bool reached = false;
            try
            {
                Username = BinaryProtocol.SanitizeName(username);
                _cts = new CancellationTokenSource();

                using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                connectCts.CancelAfter(ConnectTimeout);

                _tcpClient = new TcpClient { NoDelay = true };
                _tcpClient.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                await _tcpClient.ConnectAsync(ip, tcpPort, connectCts.Token);
                var network = _tcpClient.GetStream();
                reached = true;

                using var exchange = new KeyExchange();
                byte[] clientHello = exchange.ClientHello();
                await BinaryProtocol.SendTcpAsync(network, PacketType.Hello, clientHello, connectCts.Token);

                if (await BinaryProtocol.ReadSmallAsync(network, connectCts.Token) is not { } hello)
                    return Fail(ConnectFailure.ClosedWithoutAnswer);
                if (hello.Type == PacketType.AuthFailure)
                    return Fail(ConnectFailure.Rejected, Encoding.UTF8.GetString(hello.Body));
                if (hello.Type != PacketType.Hello || !KeyExchange.TryReadServerHello(hello.Body, out var salt, out var serverKey))
                    return Fail(ConnectFailure.NotARoom);

                var keys = exchange.Complete(serverKey, clientHello, hello.Body);
                byte[] passwordKey = await Task.Run(() => RoomSecurity.PasswordKey(password, salt), connectCts.Token);
                _stream = keys.ClientStream(network);

                string session = resume == null ? "" : Convert.ToHexString(resume);
                byte[] identity = Encoding.UTF8.GetBytes($"{Username}{AppInfo.VersionMark}{(char)AppInfo.ProtocolVersion}{session}");
                byte[] authPayload = [.. keys.ClientProof(passwordKey), .. identity];
                await BinaryProtocol.SendTcpAsync(_stream, PacketType.AuthRequest, authPayload, connectCts.Token);

                if (await BinaryProtocol.ReadSmallAsync(_stream, connectCts.Token) is not { } answer)
                    return Fail(ConnectFailure.ClosedWithoutAnswer);
                if (answer.Type == PacketType.AuthFailure)
                    return Fail(ConnectFailure.Rejected, Encoding.UTF8.GetString(answer.Body));
                if (answer.Type != PacketType.AuthSuccess || answer.Body.Length < RoomSecurity.ProofBytes + 2 + SessionTokenBytes)
                    return Fail(ConnectFailure.NotARoom);
                if (!CryptographicOperations.FixedTimeEquals(answer.Body.AsSpan(0, RoomSecurity.ProofBytes), keys.ServerProof(passwordKey)))
                    return Fail(ConnectFailure.NotVerified);

                byte[] welcome = answer.Body[RoomSecurity.ProofBytes..];
                ClientId = welcome[0];
                ServerProtocol = welcome[1];
                SessionToken = welcome[2..(2 + SessionTokenBytes)];
                _udpCipher = keys.ClientDatagrams();

                var serverAddress = ((IPEndPoint)_tcpClient.Client.RemoteEndPoint!).Address;
                if (serverAddress.IsIPv4MappedToIPv6) serverAddress = serverAddress.MapToIPv4();

                _serverUdpEndPoint = new IPEndPoint(serverAddress, udpPort);
                _udpClient = IPAddress.IsLoopback(serverAddress)
                    ? new UdpClient(new IPEndPoint(serverAddress, 0))
                    : new UdpClient(0, serverAddress.AddressFamily);
                IgnoreUdpConnectionReset(_udpClient);
                _udpClient.Client.SendBufferSize = 4 * 1024 * 1024;
                _udpClient.Client.ReceiveBufferSize = 4 * 1024 * 1024;

                await SendSealedAsync(_udpClient, _serverUdpEndPoint, new byte[] { (byte)PacketType.UdpRegister, ClientId });

                var token = _cts.Token;
                var stream = _stream;
                var udp = _udpClient;
                var serverEndPoint = _serverUdpEndPoint;

                _heardAt = Environment.TickCount64;
                _ = Task.Run(() => ListenTcpAsync(stream, token));
                _ = Task.Run(() => ListenUdpAsync(udp, serverEndPoint, token));
                _ = Task.Run(() => UdpKeepAliveAsync(udp, serverEndPoint, token));
                _ = Task.Run(() => HeartbeatAsync(token));
                _ = Task.Run(() => PingAsync(token));

                return (true, ConnectFailure.None, string.Empty);
            }
            catch (OperationCanceledException)
            {
                return Fail(reached ? ConnectFailure.Silent : ConnectFailure.NoAnswer);
            }
            catch (SocketException ex)
            {
                return Fail(reached ? ConnectFailure.Interrupted : ConnectionDiagnosis.FromSocket(ex.SocketErrorCode), ex.Message);
            }
            catch (IOException ex)
            {
                bool closedByPeer = ex.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionReset or SocketError.ConnectionAborted };
                return Fail(closedByPeer ? ConnectFailure.ClosedWithoutAnswer : ConnectFailure.Interrupted, ex.Message);
            }
            catch (InvalidDataException)
            {
                return Fail(ConnectFailure.NotARoom);
            }
            catch (Exception ex)
            {
                return Fail(ConnectFailure.Unknown, ex.Message);
            }
        }

        private (bool Success, ConnectFailure Failure, string Detail) Fail(ConnectFailure failure, string detail = "")
        {
            Dispose();
            return (false, failure, detail);
        }

        private async Task SafeSendTcpAsync(PacketType type, byte[] payload, string? name = null)
        {
            if (_stream == null || !IsConnected) return;
            if (payload.Length > BinaryProtocol.MaxPayloadFor(type)) return;
            try
            {
                if (payload.Length > ChunkedTransfer.Threshold && ChunkedTransfer.CanSplit(type))
                    await UploadAsync(type, payload, name).ConfigureAwait(false);
                else
                    await SendWholeAsync(type, payload).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"[RoomClient] Send {type} failed: {ex.Message}");
                _tcpClient?.Close();
            }
        }

        private async Task SendWholeAsync(PacketType type, byte[] payload)
        {
            await _sendLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_stream != null && IsConnected)
                    await BinaryProtocol.SendTcpAsync(_stream, type, payload).ConfigureAwait(false);
            }
            finally
            {
                _sendLock.Release();
            }
        }

        private async Task UploadAsync(PacketType type, byte[] payload, string? name)
        {
            int id = Interlocked.Increment(ref _transferId);
            var upload = new Upload(name, payload.Length);
            _uploads[id] = upload;
            try
            {
                await _uploadTurn.WaitAsync().ConfigureAwait(false);
                try
                {
                    if (_stream == null || !IsConnected) return;
                    if (type != PacketType.PinMessage) _awaitingEcho[id] = (type, payload);
                    var stream = _stream;
                    var token = _cts!.Token;
                    await Task.Run(() => ChunkedTransfer.SendAsync(stream, _sendLock, id, type, payload, upload, token)).ConfigureAwait(false);
                }
                finally
                {
                    _uploadTurn.Release();
                }
            }
            finally
            {
                _uploads.TryRemove(id, out _);
            }
        }

        public Task SendTextAsync(string text, uint replyTo = 0) =>
            PostAsync(PacketType.TextMessage, Encoding.UTF8.GetBytes($"{ClientId}|{Username}|{text}"), replyTo);

        public Task SendImageAsync(byte[] imageBytes, string? name = null, uint replyTo = 0) =>
            PostAsync(PacketType.ImageMessage, BinaryProtocol.PackImage($"{ClientId}|{Username}", imageBytes), replyTo, name);

        public Task SendVideoAsync(byte[] videoBytes, string? name = null, uint replyTo = 0) =>
            PostAsync(PacketType.VideoMessage, BinaryProtocol.PackImage($"{ClientId}|{Username}", videoBytes), replyTo, name);

        public Task SendAudioAsync(byte[] wavBytes, uint replyTo = 0) =>
            PostAsync(PacketType.AudioMessage, BinaryProtocol.PackImage($"{ClientId}|{Username}", wavBytes), replyTo);

        public Task SendFileAsync(string fileName, byte[] fileBytes, uint replyTo = 0) =>
            PostAsync(PacketType.FileMessage, BinaryProtocol.PackFile($"{ClientId}|{Username}", fileName, fileBytes), replyTo, fileName);

        private Task PostAsync(PacketType type, byte[] body, uint replyTo, string? name = null)
        {
            if (body.Length > BinaryProtocol.MaxPayloadFor(type)) return Task.CompletedTask;
            return SafeSendTcpAsync(PacketType.PostMessage, ThreadProtocol.Wrap(replyTo, type, body), name);
        }

        public Task EditAsync(uint id, string text) =>
            SafeSendTcpAsync(PacketType.EditMessage, ThreadProtocol.Edit(id, text));

        public Task DeleteAsync(uint id) =>
            SafeSendTcpAsync(PacketType.DeleteMessage, BitConverter.GetBytes(id));

        public Task ReactAsync(uint id, string emoji, bool on) =>
            SafeSendTcpAsync(PacketType.ReactMessage, ThreadProtocol.React(id, emoji, on));

        public Task PinAsync(PacketType type, byte[] body, DateTime time) =>
            SafeSendTcpAsync(PacketType.PinMessage, PinProtocol.Pack(Username, time, type, body));

        public Task UnpinAsync(string key) =>
            SafeSendTcpAsync(PacketType.UnpinMessage, Encoding.ASCII.GetBytes(key));

        public Task KickUserAsync(byte targetId) =>
            SafeSendTcpAsync(PacketType.KickUser, new[] { targetId });

        public Task BanUserAsync(byte targetId) =>
            SafeSendTcpAsync(PacketType.BanUser, new[] { targetId });

        public Task NotifyScreenStoppedAsync() =>
            SafeSendTcpAsync(PacketType.ScreenStop, new[] { ClientId });

        public void SetStreamHidden(byte sharerId, bool hidden)
        {
            _streamHidden[sharerId] = hidden;
            SendStreamHidden(sharerId, hidden);
        }

        private void SendStreamHidden(byte sharerId, bool hidden)
        {
            SendUdpFast(new byte[] { (byte)PacketType.StreamHide, ClientId, sharerId, hidden ? (byte)1 : (byte)0 });
        }

        public bool TryGetLink(byte id, out int ping, out int loss)
        {
            (ping, loss) = (0, 0);
            if (!_links.TryGetValue(id, out var link) || Environment.TickCount64 - link.At > LinkExpiryMs) return false;
            (ping, loss) = (link.Ping, link.Loss);
            return true;
        }

        public void SendStreamFeedback(byte sharerId, int lossPermille, int queueDelayMs)
        {
            var datagram = new byte[7];
            datagram[0] = (byte)PacketType.StreamFeedback;
            datagram[1] = ClientId;
            datagram[2] = sharerId;
            BitConverter.GetBytes((ushort)Math.Clamp(lossPermille, 0, 1000)).CopyTo(datagram, 3);
            BitConverter.GetBytes((ushort)Math.Clamp(queueDelayMs, 0, ushort.MaxValue)).CopyTo(datagram, 5);
            SendUdpFast(datagram);
        }

        public void SendTyping(bool typing) =>
            SendUdpFast(new byte[] { (byte)PacketType.Typing, ClientId, typing ? (byte)1 : (byte)0 });

        public void SendVoiceState(bool muted) =>
            SendUdpFast(new byte[] { (byte)PacketType.VoiceState, ClientId, muted ? (byte)1 : (byte)0 });

        public void SendKeyFrameRequest(byte sharerId) =>
            SendUdpFast(new byte[] { (byte)PacketType.StreamFeedback, ClientId, sharerId, 1 });

        public void SendResendRequest(byte sharerId, ushort frameId, ushort[] chunks)
        {
            int count = Math.Min(chunks.Length, 200);
            var datagram = new byte[6 + count * 2];
            datagram[0] = (byte)PacketType.ScreenResend;
            datagram[1] = ClientId;
            datagram[2] = sharerId;
            BitConverter.GetBytes(frameId).CopyTo(datagram, 3);
            datagram[5] = (byte)count;
            Buffer.BlockCopy(chunks, 0, datagram, 6, count * 2);
            SendUdpFast(datagram);
        }

        public void SendUdpFast(byte[] datagram)
        {
            var udp = _udpClient;
            var endPoint = _serverUdpEndPoint;
            var cipher = _udpCipher;
            if (_disposed || udp == null || endPoint == null || cipher == null) return;

            try
            {
                byte[] packet = cipher.Seal(ClientId, datagram);
                udp.Send(packet, packet.Length, endPoint);
            }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                Trace.TraceWarning($"[RoomClient] UDP send failed: {ex.Message}");
            }
        }

        private Task SendSealedAsync(UdpClient udp, IPEndPoint server, byte[] datagram)
        {
            if (_udpCipher is not { } cipher) return Task.CompletedTask;
            byte[] packet = cipher.Seal(ClientId, datagram);
            return udp.SendAsync(packet, packet.Length, server);
        }

        private void Heard() => Volatile.Write(ref _heardAt, Environment.TickCount64);

        private async Task ListenTcpAsync(Stream stream, CancellationToken ct)
        {
            var header = new byte[5];

            try
            {
                while (!ct.IsCancellationRequested)
                {
                    if (!await BinaryProtocol.ReadExactAsync(stream, header, 5, ct, Heard)) break;

                    var type = (PacketType)header[0];
                    int length = BitConverter.ToInt32(header, 1);
                    if (length < 0 || length > BinaryProtocol.MaxPayloadFor(type)) break;
                    var body = await BinaryProtocol.ReadPayloadAsync(stream, length, ct, Heard);
                    if (body == null) break;

                    try
                    {
                        HandlePacket(type, body);
                    }
                    catch (Exception ex)
                    {
                        Trace.TraceWarning($"[RoomClient] Invalid {type} packet: {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                if (!_disposed)
                    Trace.TraceWarning($"[RoomClient] Connection lost: {ex.Message}");
            }
            finally
            {
                if (!_disposed)
                {
                    DroppedUnexpectedly = !_roomClosing;
                    OnDisconnected?.Invoke(DroppedUnexpectedly ? "Connection to the room was lost." : "The room was closed.");
                }
            }
        }

        private static ChatMessage? ParseMessage(PacketType type, byte[] body)
        {
            if (type == PacketType.TextMessage)
            {
                string[] parts = Encoding.UTF8.GetString(body).Split('|', 3);
                if (parts.Length == 3 && byte.TryParse(parts[0], out byte sId))
                    return new ChatMessage { SenderId = sId, Sender = parts[1], Text = parts[2] };
                return new ChatMessage { Text = Encoding.UTF8.GetString(body) };
            }

            if (type == PacketType.FileMessage)
            {
                var (rawSender, fName, fBytes) = BinaryProtocol.UnpackFile(body);
                var (sId, sName) = SplitSender(rawSender);
                return new ChatMessage { SenderId = sId, Sender = sName, FileName = fName, FileBytes = fBytes };
            }

            if (type is PacketType.ImageMessage or PacketType.VideoMessage or PacketType.AudioMessage)
            {
                var (rawSender, media) = BinaryProtocol.UnpackImage(body);
                var (sId, sName) = SplitSender(rawSender);
                return new ChatMessage
                {
                    SenderId = sId,
                    Sender = sName,
                    ImageBytes = type == PacketType.ImageMessage ? media : null,
                    VideoBytes = type == PacketType.VideoMessage ? media : null,
                    AudioBytes = type == PacketType.AudioMessage ? media : null
                };
            }

            return null;
        }

        private static (byte Id, string Name) SplitSender(string rawSender)
        {
            string[] parts = rawSender.Split('|', 2);
            byte id = parts.Length == 2 && byte.TryParse(parts[0], out byte parsed) ? parsed : (byte)0;
            return (id, parts.Length == 2 ? parts[1] : rawSender);
        }

        private void HandlePacket(PacketType type, byte[] body)
        {
            if (type == PacketType.Chunk)
            {
                if (_incoming.Add(body) is { } done) HandlePacket(done.Type, done.Body);
            }
            else if (type == PacketType.UploadDone && body.Length >= 4)
            {
                if (!_awaitingEcho.TryRemove(BitConverter.ToInt32(body), out var own)) return;
                if (body.Length > 4 && ThreadProtocol.TryUnwrap(own.Body, out _, out _, out var sent))
                    HandlePosted(ThreadProtocol.ReadHeader(body, 4, body.Length - 4), sent);
            }
            else if (type == PacketType.Posted)
            {
                var (header, content) = ThreadProtocol.Split(body);
                HandlePosted(header, content);
            }
            else if (type == PacketType.MessageEdited)
            {
                var (id, oldKey, text) = ThreadProtocol.ReadChange(body);
                OnMessageEdited?.Invoke(id, oldKey, text);
            }
            else if (type == PacketType.MessageDeleted)
            {
                var (id, oldKey, _) = ThreadProtocol.ReadChange(body);
                OnMessageDeleted?.Invoke(id, oldKey);
            }
            else if (type == PacketType.MessageReactions)
            {
                var (id, reactions) = ThreadProtocol.ReadReactions(body);
                OnReactions?.Invoke(id, reactions);
            }
            else if (type == PacketType.Goodbye)
            {
                _roomClosing = true;
            }
            else if (type == PacketType.SystemNotice)
            {
                OnMessageReceived?.Invoke(new ChatMessage { Text = Encoding.UTF8.GetString(body), IsSystem = true });
            }
            else if (type == PacketType.PinMessage)
            {
                var pin = PinProtocol.Unpack(body);
                var pinned = ParseMessage(pin.Type, pin.Body)!;
                pinned.Timestamp = pin.Time;
                OnPinned?.Invoke(new PinnedMessage(PinProtocol.KeyOf(pin.Type, pin.Body), pin.PinnedBy, pinned));
            }
            else if (type == PacketType.UnpinMessage)
            {
                OnUnpinned?.Invoke(Encoding.ASCII.GetString(body));
            }
            else if (type == PacketType.Avatar && body.Length > 0)
            {
                if (body[0] == ClientId)
                {
                    _serverTakesAvatars = true;
                    if (_avatar is { } mine) _ = SafeSendTcpAsync(PacketType.Avatar, mine);
                }
                else if (body.Length == 1) OnAvatarChanged?.Invoke(body[0], null);
                else if (BinaryProtocol.IsAvatarImage(body.AsSpan(1))) OnAvatarChanged?.Invoke(body[0], body[1..]);
            }
            else if (type == PacketType.ScreenStop && body.Length > 0)
            {
                OnScreenStopped?.Invoke(body[0]);
            }
            else if (type == PacketType.UserListUpdate)
            {
                var present = new HashSet<byte>();
                string raw = Encoding.UTF8.GetString(body);
                foreach (var entry in raw.Split(';', StringSplitOptions.RemoveEmptyEntries))
                {
                    var parts = entry.Split(':', 2);
                    if (parts.Length == 2 && byte.TryParse(parts[0], out byte id))
                    {
                        ConnectedUsers[id] = parts[1];
                        present.Add(id);
                    }
                }
                foreach (var id in ConnectedUsers.Keys)
                {
                    if (!present.Contains(id))
                        ConnectedUsers.TryRemove(id, out _);
                }
                foreach (var id in _streamHidden.Keys)
                    if (!present.Contains(id)) _streamHidden.TryRemove(id, out _);
                foreach (var id in _links.Keys)
                    if (!present.Contains(id)) _links.TryRemove(id, out _);
                OnUsersUpdated?.Invoke();
            }
        }

        private void HandlePosted(PostHeader header, byte[] body)
        {
            if (ParseMessage(header.Type, body) is not { } message) return;

            message.Id = header.Id;
            message.ReplyTo = header.ReplyTo;
            message.Quote = header.Quote;
            message.Mine = (header.Flags & ThreadProtocol.MineFlag) != 0;
            message.Edited = (header.Flags & ThreadProtocol.EditedFlag) != 0;
            message.FromHistory = (header.Flags & ThreadProtocol.HistoryFlag) != 0;
            if (message.FromHistory) message.Timestamp = header.Time.ToLocalTime();
            OnMessageReceived?.Invoke(message);
        }

        private async Task ListenUdpAsync(UdpClient udp, IPEndPoint server, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var res = await udp.ReceiveAsync(ct);
                    if (!res.RemoteEndPoint.Equals(server)) continue;

                    if (_udpCipher?.Open(res.Buffer) is not { } packet) continue;

                    if (packet.Length >= 8 && packet[0] == (byte)PacketType.Pong) NotePong(BitConverter.ToUInt16(packet, 2), BitConverter.ToInt32(packet, 4));
                    else if (packet.Length >= 5 && packet[0] == (byte)PacketType.LinkStats)
                        _links[packet[1]] = (BitConverter.ToUInt16(packet, 2), packet[4], Environment.TickCount64);
                    else OnUdpPacketReceived?.Invoke(packet);
                }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                catch (Exception ex)
                {
                    if (ct.IsCancellationRequested) break;
                    Trace.TraceWarning($"[RoomClient] UDP receive failed: {ex.Message}");
                    try { await Task.Delay(20, ct); }
                    catch (OperationCanceledException) { break; }
                }
            }
        }

        private async Task UdpKeepAliveAsync(UdpClient udp, IPEndPoint server, CancellationToken ct)
        {
            var datagram = new byte[] { (byte)PacketType.UdpRegister, ClientId };
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(UdpKeepAliveInterval, ct);
                    await SendSealedAsync(udp, server, datagram);
                    foreach (var (sharerId, hidden) in _streamHidden)
                        SendStreamHidden(sharerId, hidden);
                }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                catch (Exception ex)
                {
                    Trace.TraceWarning($"[RoomClient] UDP keep-alive failed: {ex.Message}");
                }
            }
        }

        private async Task HeartbeatAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(HeartbeatInterval, ct);
                }
                catch (OperationCanceledException) { break; }

                if (Environment.TickCount64 - Volatile.Read(ref _heardAt) > SilenceLimitMs)
                {
                    Trace.TraceWarning("[RoomClient] The room stopped answering.");
                    _tcpClient?.Close();
                    break;
                }
                _ = SafeSendTcpAsync(PacketType.Heartbeat, Array.Empty<byte>());
            }
        }

        private async Task PingAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                var datagram = new byte[8];
                datagram[0] = (byte)PacketType.Ping;
                datagram[1] = ClientId;
                long now = Environment.TickCount64;
                lock (_pings)
                {
                    _pingSequence++;
                    _pings.Add((_pingSequence, now, false));
                    if (_pings.Count > PingWindow) _pings.RemoveAt(0);
                    BitConverter.GetBytes(_pingSequence).CopyTo(datagram, 2);
                }
                BitConverter.GetBytes(Environment.TickCount).CopyTo(datagram, 4);
                SendUdpFast(datagram);
                ShareLink();

                try
                {
                    await Task.Delay(PingInterval, ct);
                }
                catch (OperationCanceledException) { break; }
            }
        }

        private void NotePong(ushort sequence, int sentTick)
        {
            int ping = Math.Clamp(unchecked(Environment.TickCount - sentTick), 1, ushort.MaxValue);
            lock (_pings)
            {
                int index = _pings.FindIndex(p => p.Sequence == sequence);
                if (index < 0) return;
                _pings[index] = (sequence, _pings[index].SentAt, true);
                _smoothedPing = _smoothedPing < 0 ? ping : _smoothedPing * 0.7 + ping * 0.3;
            }
        }

        private void ShareLink()
        {
            int ping, loss;
            lock (_pings)
            {
                if (_smoothedPing < 0) return;
                long now = Environment.TickCount64;
                var due = _pings.Where(p => p.Answered || now - p.SentAt > PingLostAfterMs).ToList();
                loss = due.Count == 0 ? 0 : due.Count(p => !p.Answered) * 100 / due.Count;
                ping = (int)Math.Round(_smoothedPing);
            }

            _links[ClientId] = (ping, loss, Environment.TickCount64);
            var datagram = new byte[5];
            datagram[0] = (byte)PacketType.LinkStats;
            datagram[1] = ClientId;
            BitConverter.GetBytes((ushort)Math.Min(ping, ushort.MaxValue)).CopyTo(datagram, 2);
            datagram[4] = (byte)loss;
            SendUdpFast(datagram);
        }

        public void Dispose()
        {
            _disposed = true;
            try { _cts?.Cancel(); } catch { }
            try { _stream?.Close(); } catch { }
            try { _tcpClient?.Close(); } catch { }
            try { _udpClient?.Close(); } catch { }
            _awaitingEcho.Clear();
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
                Trace.TraceWarning($"[RoomClient] SIO_UDP_CONNRESET not applied: {ex.Message}");
            }
        }
    }
}
