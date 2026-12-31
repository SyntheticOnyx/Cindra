using static Cindra.Core.Localizer;
using Cindra.Core;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Cindra
{
    public partial class MainWindow
    {
        private const string QuoteTag = "quote";
        private const string ReactionsTag = "reactions";
        private const int QuoteSnippetChars = 120;

        private ChatEntry? _replyTo;
        private ChatEntry? _editing;
        private string _draftBeforeEdit = "";
        private uint _newestMessageId;
        private uint _clearedThrough;

        private bool CanAct(ChatEntry entry) =>
            _client is { IsConnected: true } && entry.Message is { Id: not 0, Deleted: false };

        private static bool IsPlainText(ChatMessage msg) =>
            msg.ImageBytes == null && msg.VideoBytes == null && msg.AudioBytes == null && msg.FileBytes == null;

        private bool MergeKnownMessage(ChatMessage msg)
        {
            if (msg.Id == 0) return false;
            if (msg.FromHistory && msg.Id <= _clearedThrough) return true;
            if (msg.Id > _newestMessageId) _newestMessageId = msg.Id;

            var known = _history.LastOrDefault(e => e.Message?.Id == msg.Id);
            if (known?.Message is not { } message) return false;

            known.IsMine = msg.Mine ?? known.IsMine;
            message.Mine = msg.Mine;
            if (msg.Edited && message.Text != msg.Text) ApplyEdit(msg.Id, "", msg.Text);
            ApplyReactions(msg.Id, Array.Empty<Reaction>());
            return true;
        }

        private void AddMessageActions(Border bubble, StackPanel stack, ChatEntry entry)
        {
            var menus = stack.Children.OfType<FrameworkElement>()
                .Select(child => child.ContextMenu)
                .Where(menu => menu != null)
                .Append(bubble.ContextMenu);

            foreach (var menu in menus)
            {
                var reply = MenuAction(() => StartReply(entry));
                var react = MenuAction(() => Dispatcher.BeginInvoke(() =>
                    OpenEmojiPicker(bubble, PlacementMode.Bottom, emoji => React(entry, emoji, forceOn: true))));
                var separator = new Separator();
                var edit = MenuAction(() => StartEdit(entry));
                var delete = MenuAction(() => DeleteMessage(entry));

                menu!.Items.Insert(0, reply);
                menu.Items.Insert(1, react);
                menu.Items.Add(separator);
                menu.Items.Add(edit);
                menu.Items.Add(delete);

                menu.Opened += (_, _) =>
                {
                    bool acts = CanAct(entry);
                    bool own = acts && entry.Message!.Mine == true;
                    Show(reply, acts, "chat.reply");
                    Show(react, acts, "chat.react");
                    Show(edit, own && IsPlainText(entry.Message!), "chat.edit");
                    Show(delete, own, "chat.delete");
                    separator.Visibility = own ? Visibility.Visible : Visibility.Collapsed;
                };
            }

            static MenuItem MenuAction(Action run)
            {
                var item = new MenuItem();
                item.Click += (_, _) => run();
                return item;
            }

            static void Show(MenuItem item, bool visible, string key)
            {
                item.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                item.Header = T(key);
            }
        }

        private FrameworkElement BuildQuote(ChatMessage msg)
        {
            var lines = new StackPanel();
            var quote = msg.Quote;

            if (quote == null)
            {
                var gone = new TextBlock { FontSize = 11, FontStyle = FontStyles.Italic, Opacity = 0.7 };
                gone.SetBinding(TextBlock.TextProperty, Localizer.BindingFor("chat.deleted"));
                lines.Children.Add(gone);
            }
            else
            {
                lines.Children.Add(new TextBlock
                {
                    Text = quote.Author == _client?.Username ? T("user.you") : quote.Author,
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Paint("Brush.AccentText"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 230,
                    HorizontalAlignment = HorizontalAlignment.Left
                });
                lines.Children.Add(QuoteSummary(quote));
            }

            var box = new Border
            {
                Tag = QuoteTag,
                Background = new SolidColorBrush(Color.FromArgb(0x38, 0, 0, 0)),
                BorderBrush = Paint("Brush.AccentHover"),
                BorderThickness = new Thickness(2, 0, 0, 0),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(7, 3, 8, 4),
                Margin = new Thickness(0, 0, 0, 6),
                Cursor = quote == null ? null : Cursors.Hand,
                Child = lines
            };
            if (quote != null) box.MouseLeftButtonDown += (_, _) => JumpToMessage(msg.ReplyTo);
            return box;
        }

        private TextBlock QuoteSummary(MessageQuote quote)
        {
            var text = new TextBlock
            {
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromRgb(212, 212, 216)),
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 230,
                HorizontalAlignment = HorizontalAlignment.Left
            };

            if (IsMutedName(quote.Author))
                text.SetBinding(TextBlock.TextProperty, Localizer.BindingFor("chat.mutedQuote"));
            else if (quote.Kind == QuoteKind.Text)
                AddEmojiText(text.Inlines, quote.Text, 11);
            else if (quote.Kind == QuoteKind.File)
                text.Text = $"📄 {quote.Text}";
            else
                text.SetBinding(TextBlock.TextProperty, Localizer.BindingFor(QuoteKindKey(quote.Kind)));
            return text;
        }

        private static string QuoteKindKey(QuoteKind kind) => kind switch
        {
            QuoteKind.Image => "pins.image",
            QuoteKind.Video => "pins.video",
            _ => "pins.voice"
        };

        private bool IsMutedName(string name) =>
            _client != null && _client.ConnectedUsers.Any(u => u.Value == name && _chatMutedUsers.Contains(u.Key));

        private void FillReactions(Panel panel, ChatEntry entry)
        {
            panel.Children.Clear();
            var reactions = entry.Message!.Reactions;
            panel.Visibility = reactions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            foreach (var reaction in reactions)
            {
                var content = new StackPanel { Orientation = Orientation.Horizontal };
                content.Children.Add(EmojiElement(reaction.Emoji, 14));
                content.Children.Add(new TextBlock
                {
                    Text = reaction.Names.Length.ToString(),
                    FontFamily = (FontFamily)FindResource("Font.Text"),
                    FontSize = 11,
                    Margin = new Thickness(5, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });

                var chip = new Button
                {
                    Style = (Style)FindResource("Button.Icon"),
                    Content = content,
                    Width = 40,
                    Height = 22,
                    Padding = new Thickness(0),
                    Margin = new Thickness(0, 4, 4, 0),
                    Foreground = Brushes.White,
                    Background = reaction.Mine ? Paint("Brush.Accent") : new SolidColorBrush(Color.FromArgb(0x55, 0, 0, 0)),
                    ToolTip = string.Join(", ", reaction.Names),
                    Focusable = false
                };
                string emoji = reaction.Emoji;
                bool mine = reaction.Mine;
                chip.Click += (_, _) => React(entry, emoji, forceOn: !mine);
                panel.Children.Add(chip);
            }
        }

        private async void React(ChatEntry entry, string emoji, bool forceOn)
        {
            var client = _client;
            if (client == null || !CanAct(entry)) return;
            if (forceOn) RememberEmojis(emoji);
            await client.ReactAsync(entry.Message!.Id, emoji, forceOn);
        }

        private void StartReply(ChatEntry entry)
        {
            if (!CanAct(entry)) return;
            if (_editing != null) CancelEdit();
            _replyTo = entry;
            UpdateComposeBar();
            TxtMessage.Focus();
        }

        private uint TakeReply()
        {
            uint id = _replyTo?.Message?.Id ?? 0;
            _replyTo = null;
            UpdateComposeBar();
            return id;
        }

        private void StartEdit(ChatEntry entry)
        {
            if (!CanAct(entry)) return;
            if (_editing == null) _draftBeforeEdit = TxtMessage.Text;
            _replyTo = null;
            _editing = entry;
            TxtMessage.Text = entry.Message!.Text;
            TxtMessage.CaretIndex = TxtMessage.Text.Length;
            UpdateComposeBar();
            TxtMessage.Focus();
        }

        private void CancelEdit()
        {
            if (_editing == null) return;
            _editing = null;
            TxtMessage.Text = _draftBeforeEdit;
            TxtMessage.CaretIndex = TxtMessage.Text.Length;
            _draftBeforeEdit = "";
            UpdateComposeBar();
        }

        private async void CommitEdit()
        {
            var client = _client;
            var entry = _editing;
            if (client == null || entry == null || !CanAct(entry)) return;

            string text = TxtMessage.Text.Trim();
            if (text.Length == 0) return;

            bool changed = text != entry.Message!.Text;
            uint id = entry.Message.Id;
            CancelEdit();
            if (changed) await client.EditAsync(id, text);
        }

        private void ResetCompose()
        {
            CancelEdit();
            _replyTo = null;
            CloseEmojiPicker();
            UpdateComposeBar();
        }

        private void BtnCancelCompose_Click(object sender, RoutedEventArgs e)
        {
            if (_editing != null) CancelEdit();
            else TakeReply();
            TxtMessage.Focus();
        }

        private void UpdateComposeBar()
        {
            var entry = _editing ?? _replyTo;
            ComposeBar.Visibility = entry == null ? Visibility.Collapsed : Visibility.Visible;
            LblTyping.Visibility = entry == null ? Visibility.Visible : Visibility.Hidden;
            if (entry?.Message is not { } msg) return;

            LblComposeIcon.Text = _editing != null ? "\uE70F" : "\uE97A";
            LblCompose.Text = _editing != null
                ? T("chat.editing")
                : T("chat.replyingTo", entry.IsMine ? T("user.you") : msg.Sender, DescribePin(msg));
        }

        private async void DeleteMessage(ChatEntry entry)
        {
            if (!CanAct(entry)) return;
            if (!AppDialog.Confirm(this, T("chat.deleteTitle"), T("chat.deleteConfirm"), T("chat.delete"))) return;

            var client = _client;
            if (client != null && CanAct(entry)) await client.DeleteAsync(entry.Message!.Id);
        }

        private List<ChatEntry> EntriesFor(uint id, string oldKey) => _history
            .Where(e => e.Message is { Deleted: false } m && (m.Id == id || (m.Id == 0 && oldKey.Length > 0 && e.PinKey == oldKey)))
            .ToList();

        private void ApplyEdit(uint id, string oldKey, string text)
        {
            foreach (var entry in EntriesFor(id, oldKey))
            {
                var msg = entry.Message!;
                long difference = (text.Length - msg.Text.Length) * 2L;
                entry.Bytes += difference;
                _historyBytes += difference;
                msg.Text = text;
                msg.Edited = true;
                if (entry.PinKey != null)
                    entry.PinKey = PinProtocol.TryGetBody(msg, out var type, out var body) ? PinProtocol.KeyOf(type, body) : null;
                RefreshRow(entry);
            }

            string snippet = text.ReplaceLineEndings(" ").Trim();
            if (snippet.Length > QuoteSnippetChars) snippet = snippet[..QuoteSnippetChars] + "…";
            UpdateQuotes(id, quote => quote with { Text = snippet });
            UpdateComposeBar();
        }

        private void ApplyDelete(uint id, string oldKey)
        {
            var entries = EntriesFor(id, oldKey);
            if (_editing != null && entries.Contains(_editing)) CancelEdit();
            if (_replyTo != null && entries.Contains(_replyTo)) _replyTo = null;

            foreach (var entry in entries)
            {
                var msg = entry.Message!;
                msg.Deleted = true;
                msg.Text = "";
                msg.FileName = null;
                msg.ImageBytes = msg.VideoBytes = msg.AudioBytes = msg.FileBytes = null;
                msg.Quote = null;
                msg.ReplyTo = 0;
                msg.Reactions = Array.Empty<Reaction>();
                _historyBytes -= entry.Bytes;
                entry.Bytes = 0;
                entry.PinKey = null;
                RefreshRow(entry);
            }

            UpdateQuotes(id, _ => null);
            UpdateComposeBar();
        }

        private void UpdateQuotes(uint id, Func<MessageQuote, MessageQuote?> change)
        {
            foreach (var entry in _history.Where(e => e.Message?.ReplyTo == id && e.Message.Quote != null).ToList())
            {
                entry.Message!.Quote = change(entry.Message.Quote!);
                if (BubbleStackOf(entry) is not { } stack) continue;

                var old = stack.Children.OfType<Border>().FirstOrDefault(b => Equals(b.Tag, QuoteTag));
                if (old == null) continue;
                int at = stack.Children.IndexOf(old);
                stack.Children.RemoveAt(at);
                stack.Children.Insert(at, BuildQuote(entry.Message));
            }
        }

        private void ApplyReactions(uint id, IReadOnlyList<Reaction> reactions)
        {
            foreach (var entry in EntriesFor(id, ""))
            {
                entry.Message!.Reactions = reactions;
                if (BubbleStackOf(entry)?.Children.OfType<WrapPanel>().FirstOrDefault(p => Equals(p.Tag, ReactionsTag)) is { } panel)
                    FillReactions(panel, entry);
            }
        }

        private int RenderedIndexOf(ChatEntry entry)
        {
            int index = _history.IndexOf(entry);
            int child = index - _firstShown;
            return index >= 0 && child >= 0 && child < PanelMessages.Children.Count ? child : -1;
        }

        private StackPanel? BubbleStackOf(ChatEntry entry)
        {
            int child = RenderedIndexOf(entry);
            return child >= 0 && PanelMessages.Children[child] is DockPanel row
                ? row.Children.OfType<Border>().FirstOrDefault()?.Child as StackPanel
                : null;
        }

        private void RefreshRow(ChatEntry entry)
        {
            int child = RenderedIndexOf(entry);
            if (child < 0) return;

            if (ReferenceEquals(PanelMessages.Children[child], _markedRow)) _markedRow = null;
            ReleaseRow(child);
            PanelMessages.Children.Insert(child, BuildEntry(entry, live: false));
        }

        private void JumpToMessage(uint id)
        {
            int index = _history.FindLastIndex(e => e.Message?.Id == id);
            if (index < 0) return;

            _chatAtEnd = false;
            RenderBackTo(index);
            if (PanelMessages.Children[index - _firstShown] is not FrameworkElement row) return;

            CenterInChat(row);
            row.BeginAnimation(OpacityProperty, new DoubleAnimation(0.2, 1, TimeSpan.FromMilliseconds(400))
            {
                RepeatBehavior = new RepeatBehavior(2),
                FillBehavior = FillBehavior.Stop
            });
        }
    }
}
