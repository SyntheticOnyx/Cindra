using System;
using System.Collections.Generic;

namespace Cindra.Core
{
    public enum QuoteKind : byte { Text, Image, Video, Voice, File }

    public sealed record MessageQuote(QuoteKind Kind, string Author, string Text);

    public sealed record Reaction(string Emoji, bool Mine, string[] Names);

    public class ChatMessage
    {
        public byte SenderId { get; set; }
        public string Sender { get; set; } = string.Empty;
        public string Text { get; set; } = string.Empty;
        public byte[]? ImageBytes { get; set; }
        public byte[]? VideoBytes { get; set; }
        public byte[]? AudioBytes { get; set; }
        public bool IsSystem { get; set; }
        public DateTime Timestamp { get; set; } = DateTime.Now;
        public string? FileName { get; set; }
        public byte[]? FileBytes { get; set; }
        public uint Id { get; set; }
        public uint ReplyTo { get; set; }
        public MessageQuote? Quote { get; set; }
        public bool Edited { get; set; }
        public bool Deleted { get; set; }
        public bool FromHistory { get; set; }
        public bool? Mine { get; set; }
        public IReadOnlyList<Reaction> Reactions { get; set; } = Array.Empty<Reaction>();
    }
}
