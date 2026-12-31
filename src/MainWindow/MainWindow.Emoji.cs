using Cindra.Core;
using Cindra.Media;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;

namespace Cindra
{
    public partial class MainWindow
    {
        private const double EmojiScale = 1.25;
        private const double EmojiCell = 32;
        private const int EmojiColumns = 8;
        private const int EmojiRows = 6;
        private const int EmojiHistoryLimit = 200;
        private const double LoneEmojiScale = 3;
        private const string LoneEmojiMark = "lone-emoji";

        private static readonly string[] StarterEmojis = { "👍", "❤\uFE0F", "😂", "😮", "😢", "🎉", "🔥", "👀" };

        private UniformGrid? _emojiFrequent;
        private TextBlock? _emojiFrequentLabel;
        private readonly List<Button> _emojiTabs = new();
        private readonly Dictionary<int, UniformGrid> _emojiPages = new();
        private ScrollViewer? _emojiScroll;
        private int _emojiCategory;
        private Popup? _emojiPopup;
        private Action<string>? _emojiPicked;

        private void BtnEmoji_Click(object sender, RoutedEventArgs e) => OpenEmojiPicker(BtnEmoji, PlacementMode.Top, InsertEmoji);

        private void InsertEmoji(string emoji)
        {
            int at = TxtMessage.SelectionStart;
            TxtMessage.SelectedText = emoji;
            TxtMessage.SelectionLength = 0;
            TxtMessage.SelectionStart = at + emoji.Length;
            TxtMessage.Focus();
        }

        private void OpenEmojiPicker(UIElement target, PlacementMode placement, Action<string> picked)
        {
            _emojiPopup ??= BuildEmojiPicker();
            for (int i = 0; i < _emojiTabs.Count; i++)
                _emojiTabs[i].ToolTip = Localizer.T(EmojiCatalog.Categories[i].NameKey);
            ShowEmojiCategory(_emojiCategory);
            ShowFrequentEmojis();
            _emojiPicked = picked;
            _emojiPopup.PlacementTarget = target;
            _emojiPopup.Placement = placement;
            _emojiPopup.IsOpen = true;
        }

        private void CloseEmojiPicker()
        {
            if (_emojiPopup != null) _emojiPopup.IsOpen = false;
        }

        private Popup BuildEmojiPicker()
        {
            var tabs = new UniformGrid { Rows = 1 };
            for (int i = 0; i < EmojiCatalog.Categories.Count; i++)
            {
                int index = i;
                var tab = EmojiButton(EmojiCatalog.Categories[i].Icon, 17);
                tab.Click += (_, _) => ShowEmojiCategory(index);
                _emojiTabs.Add(tab);
                tabs.Children.Add(tab);
            }

            _emojiScroll = new ScrollViewer
            {
                Width = EmojiCell * EmojiColumns + 10,
                Height = EmojiCell * EmojiRows,
                VerticalScrollBarVisibility = ScrollBarVisibility.Visible,
                Focusable = false
            };

            _emojiFrequentLabel = new TextBlock
            {
                FontFamily = (FontFamily)FindResource("Font.Text"),
                FontSize = 11,
                Foreground = Paint("Brush.TextMuted"),
                Margin = new Thickness(6, 1, 0, 2)
            };
            _emojiFrequent = new UniformGrid
            {
                Rows = 1,
                Columns = EmojiColumns,
                Width = EmojiCell * EmojiColumns,
                HorizontalAlignment = HorizontalAlignment.Left
            };

            var panel = new StackPanel();
            panel.Children.Add(_emojiFrequentLabel);
            panel.Children.Add(_emojiFrequent);
            panel.Children.Add(EmojiSeparator());
            panel.Children.Add(tabs);
            panel.Children.Add(EmojiSeparator());
            panel.Children.Add(_emojiScroll);

            return new Popup
            {
                StaysOpen = false,
                AllowsTransparency = true,
                Child = new Border
                {
                    Background = Paint("Brush.Raised"),
                    BorderBrush = Paint("Brush.StrokeStrong"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(11),
                    Padding = new Thickness(5),
                    Margin = new Thickness(4),
                    Child = panel
                }
            };
        }

        private void ShowEmojiCategory(int index)
        {
            _emojiCategory = index;
            if (!_emojiPages.TryGetValue(index, out var page))
                _emojiPages[index] = page = BuildEmojiPage(EmojiCatalog.Categories[index]);

            for (int i = 0; i < _emojiTabs.Count; i++)
                _emojiTabs[i].Background = i == index ? Paint("Brush.Pressed") : Brushes.Transparent;

            if (_emojiScroll!.Content == page) return;
            _emojiScroll.Content = page;
            _emojiScroll.ScrollToTop();
        }

        private UniformGrid BuildEmojiPage(EmojiCategory category)
        {
            var drawable = category.Emojis.Where(emoji => ColorEmoji.Get(emoji) != null).ToList();
            var page = new UniformGrid { Columns = EmojiColumns, VerticalAlignment = VerticalAlignment.Top };

            foreach (var emoji in drawable.Count > 0 ? drawable : category.Emojis)
                page.Children.Add(PickButton(emoji));
            return page;
        }

        private Button PickButton(string emoji)
        {
            var button = EmojiButton(emoji, 20);
            button.Click += (_, _) =>
            {
                CloseEmojiPicker();
                _emojiPicked?.Invoke(emoji);
            };
            return button;
        }

        private static Border EmojiSeparator() =>
            new() { Height = 1, Background = Paint("Brush.StrokeStrong"), Margin = new Thickness(0, 4, 0, 4) };

        private void ShowFrequentEmojis()
        {
            _emojiFrequentLabel!.Text = Localizer.T("emoji.frequent");
            _emojiFrequent!.Children.Clear();
            foreach (var emoji in FrequentEmojis())
                _emojiFrequent.Children.Add(PickButton(emoji));
        }

        private IEnumerable<string> FrequentEmojis() => _config.EmojiHistory
            .Select((emoji, index) => (Emoji: emoji, Index: index))
            .GroupBy(use => use.Emoji)
            .OrderByDescending(uses => uses.Count())
            .ThenByDescending(uses => uses.Last().Index)
            .Select(uses => uses.Key)
            .Where(emoji => ColorEmoji.Get(emoji) != null)
            .Concat(StarterEmojis)
            .Distinct()
            .Take(EmojiColumns);

        private void RememberEmojis(string text)
        {
            var used = FindColorEmojis(text)
                .Select(found => EmojiCatalog.Present(text.Substring(found.Index, found.Length).TrimEnd('\uFE0F')))
                .Distinct()
                .ToList();
            if (used.Count == 0) return;

            var history = _config.EmojiHistory;
            history.AddRange(used);
            if (history.Count > EmojiHistoryLimit) history.RemoveRange(0, history.Count - EmojiHistoryLimit);
            _config.Save();
        }

        private static bool IsLoneEmoji(string text)
        {
            if (text.Length == 0 || StringInfo.GetNextTextElementLength(text) != text.Length) return false;
            int first = Rune.GetRuneAt(text, 0).Value;
            return first is >= 0x1F300 and <= 0x1FAFF || FindColorEmojis(text).Any();
        }

        private Button EmojiButton(string emoji, double size) => new()
        {
            Style = (Style)FindResource("Button.Icon"),
            Width = EmojiCell,
            Height = EmojiCell,
            Padding = new Thickness(0),
            Content = EmojiElement(emoji, size),
            Focusable = false
        };

        private static FrameworkElement EmojiElement(string emoji, double size) =>
            ColorEmoji.Get(emoji) is { } image
                ? new Image { Source = image, Width = size, Height = size }
                : new TextBlock { Text = emoji, FontSize = size * 0.8 };

        private static IEnumerable<(int Index, int Length, ImageSource Image)> FindColorEmojis(string text)
        {
            var runes = text.EnumerateRunes().ToList();
            int index = 0;

            for (int i = 0; i < runes.Count; i++)
            {
                int value = runes[i].Value;
                int next = i + 1 < runes.Count ? runes[i + 1].Value : 0;
                int previous = i > 0 ? runes[i - 1].Value : 0;
                bool selector = next == 0xFE0F;
                int after = selector && i + 2 < runes.Count ? runes[i + 2].Value : next;
                int length = runes[i].Utf16SequenceLength;

                bool tone = value is >= 0x1F3FB and <= 0x1F3FF;
                bool candidate = !tone && (value >= 0x1F300
                    || (value >= 0x2000 && (selector || EmojiCatalog.IsColorByDefault(value))));
                bool joined = previous == 0x200D || after is 0x200D or 0x20E3 or (>= 0x1F3FB and <= 0x1F3FF);

                if (candidate && !joined && ColorEmoji.Get(value) is { } image)
                {
                    if (selector)
                    {
                        length++;
                        i++;
                    }
                    yield return (index, length, image);
                }

                index += length;
            }
        }

        private static void AddEmojiText(InlineCollection inlines, string text, double fontSize)
        {
            int done = 0;
            double size = fontSize * EmojiScale;

            foreach (var (index, length, image) in FindColorEmojis(text))
            {
                if (index > done) inlines.Add(new Run(text[done..index]));
                inlines.Add(new InlineUIContainer(new Image
                {
                    Source = image,
                    Width = size,
                    Height = size,
                    Margin = new Thickness(0.5, 0, 0.5, 0)
                }) { BaselineAlignment = BaselineAlignment.Center });
                done = index + length;
            }

            if (done < text.Length) inlines.Add(new Run(text[done..]));
        }

        private void ResizeChatText(TextBlock block)
        {
            bool lone = block.Uid == LoneEmojiMark;
            bool drawn = block.Inlines.OfType<InlineUIContainer>().Any();
            block.FontSize = _currentChatFontSize * (lone && !drawn ? LoneEmojiScale : 1);
            double size = _currentChatFontSize * (lone ? LoneEmojiScale : EmojiScale);
            foreach (var container in block.Inlines.OfType<InlineUIContainer>())
                if (container.Child is Image image) image.Width = image.Height = size;
        }
    }
}
