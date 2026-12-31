using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;

namespace Cindra.Media
{
    public static class ColorEmoji
    {
        private const double EmSize = 64;

        private sealed record Palette(
            GlyphTypeface Typeface,
            Dictionary<ushort, (int First, int Count)> Glyphs,
            (ushort Glyph, ushort Color)[] Layers,
            Color[] Colors);

        private static readonly Lazy<Palette?> Font = new(Load);
        private static readonly Dictionary<int, ImageSource?> Cache = new();

        public static ImageSource? Get(int codepoint)
        {
            if (Cache.TryGetValue(codepoint, out var known)) return known;
            var image = Draw(codepoint);
            Cache[codepoint] = image;
            return image;
        }

        public static ImageSource? Get(string emoji) =>
            Rune.TryGetRuneAt(emoji, 0, out var rune) && IsSingle(emoji, rune) ? Get(rune.Value) : null;

        private static bool IsSingle(string emoji, Rune first) =>
            emoji.Length == first.Utf16SequenceLength
            || (emoji.Length == first.Utf16SequenceLength + 1 && emoji[^1] == '\uFE0F');

        private static ImageSource? Draw(int codepoint)
        {
            var font = Font.Value;
            if (font == null || !font.Typeface.CharacterToGlyphMap.TryGetValue(codepoint, out var glyph)
                || !font.Glyphs.TryGetValue(glyph, out var run)) return null;

            var drawing = new DrawingGroup();
            var bounds = Rect.Empty;
            for (int i = run.First; i < run.First + run.Count; i++)
            {
                var (layer, color) = font.Layers[i];
                var outline = font.Typeface.GetGlyphOutline(layer, EmSize, EmSize);
                if (outline.Bounds.IsEmpty) continue;
                bounds.Union(outline.Bounds);
                var brush = new SolidColorBrush(color < font.Colors.Length ? font.Colors[color] : Colors.White);
                drawing.Children.Add(new GeometryDrawing(brush, null, outline));
            }
            if (bounds.IsEmpty) return null;

            double side = Math.Max(font.Typeface.AdvanceWidths[glyph] * EmSize, Math.Max(bounds.Width, bounds.Height));
            var box = new Rect(bounds.X + (bounds.Width - side) / 2, bounds.Y + (bounds.Height - side) / 2, side, side);
            drawing.Children.Insert(0, new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(box)));

            var image = new DrawingImage(drawing);
            image.Freeze();
            return image;
        }

        private static Palette? Load()
        {
            try
            {
                string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "seguiemj.ttf");
                using var reader = new BinaryReader(File.OpenRead(path));
                var stream = reader.BaseStream;

                int U16() => (reader.ReadByte() << 8) | reader.ReadByte();
                long U32() => ((long)U16() << 16) | (uint)U16();

                long colr = 0, cpal = 0;
                stream.Position = 4;
                int tables = U16();
                for (int i = 0; i < tables; i++)
                {
                    stream.Position = 12 + 16 * i;
                    string tag = Encoding.ASCII.GetString(reader.ReadBytes(4));
                    stream.Position += 4;
                    long offset = U32();
                    if (tag == "COLR") colr = offset;
                    else if (tag == "CPAL") cpal = offset;
                }
                if (colr == 0 || cpal == 0) return null;

                stream.Position = colr + 2;
                int glyphCount = U16();
                long glyphsAt = U32(), layersAt = U32();
                int layerCount = U16();

                var glyphs = new Dictionary<ushort, (int, int)>(glyphCount);
                stream.Position = colr + glyphsAt;
                for (int i = 0; i < glyphCount; i++) glyphs[(ushort)U16()] = (U16(), U16());

                var layers = new (ushort, ushort)[layerCount];
                stream.Position = colr + layersAt;
                for (int i = 0; i < layerCount; i++) layers[i] = ((ushort)U16(), (ushort)U16());

                stream.Position = cpal + 2;
                int entries = U16();
                stream.Position = cpal + 8;
                long colorsAt = U32();
                int firstColor = U16();

                var colors = new Color[entries];
                stream.Position = cpal + colorsAt + 4 * firstColor;
                for (int i = 0; i < entries; i++)
                {
                    byte b = reader.ReadByte(), g = reader.ReadByte(), r = reader.ReadByte(), a = reader.ReadByte();
                    colors[i] = Color.FromArgb(a, r, g, b);
                }

                return new Palette(new GlyphTypeface(new Uri(path)), glyphs, layers, colors);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceWarning($"[ColorEmoji] Unavailable: {ex.Message}");
                return null;
            }
        }
    }
}
