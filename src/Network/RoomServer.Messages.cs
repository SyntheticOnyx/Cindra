using Cindra.Core;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Cindra.Network
{
    public partial class RoomServer
    {
        private const int MaxPosts = 5000;
        private const int MaxHistoryPosts = 50;
        private const long MaxHistoryBytes = 64 * 1024 * 1024;
        private const int MaxHistoryPostBytes = 16 * 1024 * 1024;

        private const string HistoryStartNotice = "Recent messages sent before you joined:";
        private const string HistoryOnNotice = "This room shows recent messages to people who join.";
        private const string HistoryOffNotice = "This room no longer shows recent messages to people who join.";

        private sealed class Post
        {
            public uint Id;
            public Guid Author;
            public byte SenderId;
            public string Sender = string.Empty;
            public PacketType Type;
            public string Key = string.Empty;
            public QuoteKind Kind;
            public string Snippet = string.Empty;
            public uint ReplyTo;
            public DateTime Time;
            public bool Edited;
            public byte[]? Body;
            public readonly List<(string Emoji, List<(Guid Author, string Name)> People)> Reactions = new();
        }

        private readonly Dictionary<uint, Post> _posts = new();
        private readonly Queue<uint> _postOrder = new();
        private readonly Queue<Post> _kept = new();
        private long _keptBytes;
        private uint _lastPostId = (uint)RandomNumberGenerator.GetInt32(1, 1_000_000_000);
        private volatile bool _shareHistory;

        public bool ShareHistory => _shareHistory;

        public void SetShareHistory(bool share)
        {
            lock (_broadcastOrderLock)
            {
                if (_shareHistory == share) return;
                _shareHistory = share;
                if (!share)
                {
                    foreach (var post in _kept) post.Body = null;
                    _kept.Clear();
                    _keptBytes = 0;
                }
                if (IsRunning && _cts is { } running)
                    _ = BroadcastTcpAsync(PacketType.SystemNotice, Encoding.UTF8.GetBytes(share ? HistoryOnNotice : HistoryOffNotice), running.Token);
            }
        }

        private Post Record(PacketType type, byte[] body, Member member, uint replyTo)
        {
            var post = new Post
            {
                Id = ++_lastPostId,
                Author = member.Author,
                SenderId = member.Id,
                Sender = member.Name,
                Type = type,
                Key = body.Length <= PinProtocol.MaxBodyBytes ? PinProtocol.KeyOf(type, body) : string.Empty,
                ReplyTo = _posts.ContainsKey(replyTo) ? replyTo : 0,
                Time = DateTime.UtcNow
            };
            (post.Kind, post.Snippet) = Describe(type, body);

            _posts[post.Id] = post;
            _postOrder.Enqueue(post.Id);
            if (_postOrder.Count > MaxPosts) _posts.Remove(_postOrder.Dequeue());

            if (_shareHistory && body.Length <= MaxHistoryPostBytes)
            {
                post.Body = body;
                _kept.Enqueue(post);
                _keptBytes += body.Length;
                TrimHistory();
            }
            return post;
        }

        private void TrimHistory()
        {
            while (_kept.Count > MaxHistoryPosts || _keptBytes > MaxHistoryBytes)
            {
                var oldest = _kept.Dequeue();
                _keptBytes -= oldest.Body?.Length ?? 0;
                oldest.Body = null;
            }
        }

        private static (QuoteKind, string) Describe(PacketType type, byte[] body)
        {
            switch (type)
            {
                case PacketType.TextMessage:
                    var parts = Encoding.UTF8.GetString(body).Split('|', 3);
                    return (QuoteKind.Text, Shorten(parts.Length == 3 ? parts[2] : string.Empty));
                case PacketType.ImageMessage:
                    return (QuoteKind.Image, string.Empty);
                case PacketType.VideoMessage:
                    return (QuoteKind.Video, string.Empty);
                case PacketType.AudioMessage:
                    return (QuoteKind.Voice, string.Empty);
                default:
                    int sender = BitConverter.ToInt32(body, 0);
                    int length = BitConverter.ToInt32(body, 4 + sender);
                    return (QuoteKind.File, Shorten(Encoding.UTF8.GetString(body, 8 + sender, length)));
            }
        }

        private static string Shorten(string text)
        {
            text = text.ReplaceLineEndings(" ").Trim();
            if (text.Length <= ThreadProtocol.MaxSnippetChars) return text;
            int cut = ThreadProtocol.MaxSnippetChars;
            if (char.IsHighSurrogate(text[cut - 1])) cut--;
            return text[..cut] + "…";
        }

        private byte[] HeaderOf(Post post, Guid reader, byte flags = 0)
        {
            if (post.Author == reader) flags |= ThreadProtocol.MineFlag;
            if (post.Edited) flags |= ThreadProtocol.EditedFlag;
            var quote = _posts.TryGetValue(post.ReplyTo, out var original)
                ? new MessageQuote(original.Kind, original.Sender, original.Snippet)
                : null;
            return ThreadProtocol.Header(new PostHeader(post.Id, flags, post.Time, post.Type, post.ReplyTo, quote));
        }

        private Task DeliverAsync(PacketType type, byte[] payload, TcpClient sender, Member author, uint replyTo, int? transferId, CancellationToken ct)
        {
            Task[] tasks;
            lock (_broadcastOrderLock)
            {
                var post = Record(type, payload, author, replyTo);
                byte[]? forOthers = null;

                tasks = _clients.ToArray().Select(kv =>
                {
                    var (client, member) = (kv.Key, kv.Value);
                    if (client == sender && transferId is int id)
                    {
                        byte[] done = [.. BitConverter.GetBytes(id), .. HeaderOf(post, member.Author)];
                        return SendToClientAsync(client, member, PacketType.UploadDone, done, ct);
                    }
                    byte[] posted = member.Author == author.Author
                        ? ThreadProtocol.Join(HeaderOf(post, member.Author), payload)
                        : forOthers ??= ThreadProtocol.Join(HeaderOf(post, member.Author), payload);
                    return SendMessageAsync(client, member, PacketType.Posted, posted, ct);
                }).ToArray();
            }

            return Task.WhenAny(Task.WhenAll(tasks), Task.Delay(BroadcastWaitLimit, ct));
        }

        private async Task SendHistoryAsync(Stream stream, Member member, bool returning, CancellationToken ct)
        {
            var packets = new List<(PacketType Type, byte[] Payload)>();
            lock (_broadcastOrderLock)
            {
                foreach (var post in _kept)
                {
                    if (post.Body == null) continue;
                    packets.Add((PacketType.Posted, ThreadProtocol.Join(HeaderOf(post, member.Author, ThreadProtocol.HistoryFlag), post.Body)));
                    if (post.Reactions.Count > 0)
                        packets.Add((PacketType.MessageReactions, ThreadProtocol.Reactions(post.Id, ReactionsFor(post, member.Author))));
                }
            }
            if (packets.Count == 0) return;

            if (!returning)
                await BinaryProtocol.SendTcpAsync(stream, PacketType.SystemNotice, Encoding.UTF8.GetBytes(HistoryStartNotice), ct);
            foreach (var (type, payload) in packets)
                await BinaryProtocol.SendTcpAsync(stream, type, payload, ct);
        }

        private static List<Reaction> ReactionsFor(Post post, Guid reader) => post.Reactions
            .Select(r => new Reaction(r.Emoji, r.People.Any(p => p.Author == reader), r.People.Select(p => p.Name).ToArray()))
            .ToList();

        private Task BroadcastPerMemberAsync(PacketType type, Func<Member, byte[]> payload, CancellationToken ct)
        {
            var tasks = _clients.ToArray()
                .Select(kv => SendToClientAsync(kv.Key, kv.Value, type, payload(kv.Value), ct))
                .ToArray();
            return Task.WhenAny(Task.WhenAll(tasks), Task.Delay(BroadcastWaitLimit, ct));
        }

        private bool TryGetOwnPost(byte[] body, Member member, out Post post) =>
            _posts.TryGetValue(BitConverter.ToUInt32(body, 0), out post!) && post.Author == member.Author;

        private Task EditAsync(byte[] body, Member member, CancellationToken ct)
        {
            if (body.Length <= 4) return Task.CompletedTask;
            string text = Encoding.UTF8.GetString(body, 4, body.Length - 4);
            if (string.IsNullOrWhiteSpace(text)) return Task.CompletedTask;

            lock (_broadcastOrderLock)
            {
                if (!TryGetOwnPost(body, member, out var post) || post.Type != PacketType.TextMessage) return Task.CompletedTask;

                byte[] updated = Encoding.UTF8.GetBytes($"{post.SenderId}|{post.Sender}|{text}");
                if (updated.Length > BinaryProtocol.MaxPayloadFor(PacketType.TextMessage)) return Task.CompletedTask;

                string oldKey = post.Key;
                post.Key = PinProtocol.KeyOf(PacketType.TextMessage, updated);
                post.Snippet = Shorten(text);
                post.Edited = true;
                if (post.Body != null)
                {
                    _keptBytes += updated.Length - post.Body.Length;
                    post.Body = updated;
                }
                Remember(PacketType.TextMessage, updated);

                var sent = BroadcastPerMemberAsync(PacketType.MessageEdited, _ => ThreadProtocol.Change(post.Id, oldKey, text), ct);

                int pinned = _pins.FindIndex(p => p.Key == oldKey);
                if (pinned >= 0 && !_posts.Values.Any(p => p.Key == oldKey))
                {
                    var old = PinProtocol.Unpack(_pins[pinned].Packet);
                    byte[] packet = PinProtocol.Pack(old.PinnedBy, old.Time, PacketType.TextMessage, updated);
                    _pins[pinned] = (post.Key, packet);
                    _ = BroadcastTcpAsync(PacketType.UnpinMessage, Encoding.ASCII.GetBytes(oldKey), ct);
                    _ = BroadcastTcpAsync(PacketType.PinMessage, packet, ct);
                }
                return sent;
            }
        }

        private Task DeleteAsync(byte[] body, Member member, CancellationToken ct)
        {
            if (body.Length != 4) return Task.CompletedTask;

            lock (_broadcastOrderLock)
            {
                if (!TryGetOwnPost(body, member, out var post)) return Task.CompletedTask;

                _posts.Remove(post.Id);
                _keptBytes -= post.Body?.Length ?? 0;
                post.Body = null;

                var sent = BroadcastPerMemberAsync(PacketType.MessageDeleted, _ => ThreadProtocol.Change(post.Id, post.Key), ct);

                if (post.Key.Length > 0 && !_posts.Values.Any(p => p.Key == post.Key))
                {
                    _relayedKeys.Remove(post.Key);
                    if (_pins.RemoveAll(p => p.Key == post.Key) > 0)
                        _ = BroadcastTcpAsync(PacketType.UnpinMessage, Encoding.ASCII.GetBytes(post.Key), ct);
                }
                return sent;
            }
        }

        private Task ReactAsync(byte[] body, Member member, CancellationToken ct)
        {
            if (body.Length < 6 || body.Length > 5 + ThreadProtocol.MaxEmojiBytes) return Task.CompletedTask;
            bool on = body[4] != 0;
            string emoji = Encoding.UTF8.GetString(body, 5, body.Length - 5);
            if (emoji.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || char.IsAsciiLetterOrDigit(c))) return Task.CompletedTask;

            lock (_broadcastOrderLock)
            {
                if (!_posts.TryGetValue(BitConverter.ToUInt32(body, 0), out var post)) return Task.CompletedTask;

                int index = post.Reactions.FindIndex(r => r.Emoji == emoji);
                if (index < 0)
                {
                    if (!on || post.Reactions.Count >= ThreadProtocol.MaxReactionKinds) return Task.CompletedTask;
                    post.Reactions.Add((emoji, new()));
                    index = post.Reactions.Count - 1;
                }

                var people = post.Reactions[index].People;
                bool had = people.RemoveAll(p => p.Author == member.Author) > 0;
                if (on) people.Add((member.Author, member.Name));
                else if (!had) return Task.CompletedTask;
                if (people.Count == 0) post.Reactions.RemoveAt(index);

                return BroadcastPerMemberAsync(PacketType.MessageReactions,
                    reader => ThreadProtocol.Reactions(post.Id, ReactionsFor(post, reader.Author)), ct);
            }
        }

        private void ClearPosts()
        {
            lock (_broadcastOrderLock)
            {
                _posts.Clear();
                _postOrder.Clear();
                _kept.Clear();
                _keptBytes = 0;
            }
        }
    }
}
