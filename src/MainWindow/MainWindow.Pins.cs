using static Cindra.Core.Localizer;
using Cindra.Core;
using Cindra.Media;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Cindra
{
    public partial class MainWindow
    {
        private const string PinMarkTag = "pin";
        private readonly List<PinnedMessage> _pins = new();
        private bool _pinsExpanded;

        private IEnumerable<Border> ChatBubbles =>
            PanelMessages.Children.OfType<DockPanel>().SelectMany(row => row.Children.OfType<Border>());

        private bool IsPinned(string? key) => key != null && _pins.Any(p => p.Key == key);

        private void SetupPinning(Border bubble, StackPanel stack, ChatMessage msg, string? key)
        {
            bubble.Tag = key;

            var menus = stack.Children.OfType<FrameworkElement>()
                .Select(child => child.ContextMenu)
                .Where(menu => menu != null)
                .ToList();
            var bubbleMenu = new ContextMenu();
            bubble.ContextMenu = bubbleMenu;
            menus.Add(bubbleMenu);

            foreach (var menu in menus)
            {
                var item = new MenuItem();
                item.Click += async (_, _) =>
                {
                    var client = _client;
                    if (client == null || !client.IsConnected || key == null) return;

                    if (IsPinned(key))
                        await client.UnpinAsync(key);
                    else if (_pins.Count >= PinProtocol.MaxPins)
                        ShowError(T("pins.limit", PinProtocol.MaxPins));
                    else if (PinProtocol.TryGetBody(msg, out var type, out var body))
                        await client.PinAsync(type, body, msg.Timestamp);
                };

                menu!.Opened += (_, _) =>
                {
                    item.IsEnabled = key != null && _client != null && _client.IsConnected;
                    item.Opacity = item.IsEnabled ? 1 : 0.5;
                    item.Header = key == null ? T("pins.tooLarge", PinProtocol.MaxBodyBytes / (1024 * 1024))
                        : T(IsPinned(key) ? "pins.unpin" : "pins.pin");
                };
                menu.Items.Add(item);
            }
        }

        private void AddPin(PinnedMessage pin)
        {
            if (IsPinned(pin.Key)) return;
            if (pin.Message.SenderId != 0 && _chatMutedUsers.Contains(pin.Message.SenderId)) return;
            _pins.Add(pin);

            if (ChatBubbles.Any(b => Equals(b.Tag, pin.Key)))
                MarkPinned(pin.Key);
            else if (!_history.Any(e => e.PinKey == pin.Key))
                RenderChatMessage(pin.Message, fromPin: true);
            RefreshPins();
        }

        private void RemovePin(string key)
        {
            _pins.RemoveAll(p => p.Key == key);
            foreach (var bubble in ChatBubbles.Where(b => Equals(b.Tag, key)))
                UnmarkPinned(bubble);
            RefreshPins();
        }

        private void ClearPins()
        {
            _pins.Clear();
            _pinsExpanded = false;
            foreach (var bubble in ChatBubbles) UnmarkPinned(bubble);
            RefreshPins();
        }

        private void MarkPinned(string key)
        {
            if (ChatBubbles.LastOrDefault(b => Equals(b.Tag, key)) is { } bubble) MarkBubble(bubble);
        }

        private void MarkBubble(Border bubble)
        {
            if (bubble.Child is not StackPanel stack || stack.Children.OfType<TextBlock>().Any(t => Equals(t.Tag, PinMarkTag))) return;

            var mark = new TextBlock
            {
                Tag = PinMarkTag,
                Foreground = new SolidColorBrush(Color.FromRgb(252, 165, 165)),
                FontSize = 10,
                Margin = new Thickness(0, 0, 0, 2)
            };
            mark.SetBinding(TextBlock.TextProperty, Localizer.BindingFor("pins.mark"));
            stack.Children.Insert(0, mark);
        }

        private static void UnmarkPinned(Border bubble)
        {
            if (bubble.Child is not StackPanel stack) return;
            foreach (var mark in stack.Children.OfType<TextBlock>().Where(t => Equals(t.Tag, PinMarkTag)).ToList())
                stack.Children.Remove(mark);
        }

        private void ShowPinned(PinnedMessage pin)
        {
            var bubble = ChatBubbles.LastOrDefault(b => Equals(b.Tag, pin.Key));
            _chatAtEnd = false;
            if (bubble == null)
            {
                int index = _history.FindLastIndex(e => e.PinKey == pin.Key);
                if (index >= 0) RenderBackTo(index);
                else RenderChatMessage(pin.Message, fromPin: true);
                bubble = ChatBubbles.LastOrDefault(b => Equals(b.Tag, pin.Key));
                if (bubble == null) return;
            }
            else
            {
                MarkPinned(pin.Key);
            }

            ScrollChat.UpdateLayout();
            bubble.BringIntoView();
            bubble.BeginAnimation(OpacityProperty, new DoubleAnimation(0.2, 1, TimeSpan.FromMilliseconds(400))
            {
                RepeatBehavior = new RepeatBehavior(2),
                FillBehavior = FillBehavior.Stop
            });
        }

        private string DescribePin(ChatMessage msg)
        {
            if (msg.ImageBytes != null) return T(ChatMediaHelper.IsGif(msg.ImageBytes) ? "pins.gif" : "pins.image");
            if (msg.VideoBytes != null) return T("pins.video");
            if (msg.AudioBytes != null) return T("pins.voice");
            if (msg.FileBytes != null) return $"📄 {msg.FileName}";
            return msg.Text.ReplaceLineEndings(" ");
        }

        private void RefreshPins()
        {
            PanelPins.Children.Clear();
            PinBar.Visibility = _pins.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_pins.Count == 0) return;

            string title = _pins.Count == 1
                ? T("pins.one")
                : T("pins.many", _pins.Count) + (_pinsExpanded ? "  ▴" : "  ▾");
            LblPins.Text = title;
            LblPins.Cursor = _pins.Count > 1 ? Cursors.Hand : null;

            var shown = _pinsExpanded ? Enumerable.Reverse(_pins) : _pins.TakeLast(1);
            foreach (var pin in shown)
            {
                var row = new Grid { Margin = new Thickness(0, 5, 0, 0) };
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var text = new TextBlock
                {
                    Text = $"{pin.Message.Sender}: {DescribePin(pin.Message)}",
                    Foreground = new SolidColorBrush(Color.FromRgb(228, 228, 231)),
                    Background = Brushes.Transparent,
                    FontSize = 12,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                    Cursor = Cursors.Hand,
                    ToolTip = T("pins.tooltip", pin.PinnedBy)
                };
                text.MouseLeftButtonDown += (_, _) => ShowPinned(pin);

                var remove = new Button
                {
                    Content = "✕",
                    Width = 20,
                    Height = 18,
                    Padding = new Thickness(0),
                    Margin = new Thickness(6, 0, 0, 0),
                    FontSize = 9,
                    Background = Brushes.Transparent,
                    Foreground = new SolidColorBrush(Color.FromRgb(161, 161, 170)),
                    ToolTip = T("pins.unpinShort")
                };
                remove.Click += async (_, _) =>
                {
                    if (_client != null) await _client.UnpinAsync(pin.Key);
                };
                Grid.SetColumn(remove, 1);

                row.Children.Add(text);
                row.Children.Add(remove);
                PanelPins.Children.Add(row);
            }
        }

        private void LblPins_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (_pins.Count < 2) return;
            _pinsExpanded = !_pinsExpanded;
            RefreshPins();
        }
    }
}
