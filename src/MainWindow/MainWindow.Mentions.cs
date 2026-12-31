using Cindra.Core;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace Cindra
{
    public partial class MainWindow
    {
        private static readonly Brush MentionBackground = new SolidColorBrush(Color.FromArgb(56, 255, 255, 255));
        private readonly HashSet<string> _seenNames = new(StringComparer.OrdinalIgnoreCase);
        private int _mentionStart = -1;

        private string MyName => _client == null ? string.Empty
            : _client.ConnectedUsers.TryGetValue(_client.ClientId, out var name) ? name : _client.Username;

        private List<string> MentionNames()
        {
            if (_client != null)
            {
                foreach (var name in _client.ConnectedUsers.Values) _seenNames.Add(name);
                _seenNames.Add(MyName);
            }
            return _seenNames.Where(n => n.Length > 0).OrderByDescending(n => n.Length).ToList();
        }

        private static readonly char[] MentionSigns = { '@', '\uFF20' };

        private static bool JoinsWord(char c) => char.IsLetterOrDigit(c) && !(c
            is >= '\u1100' and <= '\u11FF'
            or >= '\u2E80' and <= '\u9FFF'
            or >= '\uAC00' and <= '\uD7AF'
            or >= '\uF900' and <= '\uFAFF'
            or >= '\uFF00' and <= '\uFFEF');

        private static List<(int Index, int Length, string Name)> FindMentions(string text, IReadOnlyList<string> names)
        {
            var found = new List<(int, int, string)>();
            for (int at = text.IndexOfAny(MentionSigns); at >= 0; at = text.IndexOfAny(MentionSigns, at + 1))
            {
                if (at > 0 && JoinsWord(text[at - 1])) continue;
                foreach (var name in names)
                {
                    int end = at + 1 + name.Length;
                    if (end > text.Length || string.Compare(text, at + 1, name, 0, name.Length, StringComparison.OrdinalIgnoreCase) != 0) continue;
                    if (end < text.Length && JoinsWord(text[end])) continue;
                    found.Add((at, end - at, name));
                    at = end - 1;
                    break;
                }
            }
            return found;
        }

        private bool MentionsMe(ChatMessage message)
        {
            if (message.ImageBytes != null || message.VideoBytes != null || message.AudioBytes != null || message.FileBytes != null) return false;
            string me = MyName;
            return me.Length > 0 && FindMentions(message.Text, MentionNames()).Any(m => m.Name.Equals(me, StringComparison.OrdinalIgnoreCase));
        }

        private void AddMessageText(InlineCollection inlines, string text, double fontSize)
        {
            int done = 0;
            foreach (var (index, length, _) in FindMentions(text, MentionNames()))
            {
                if (index > done) AddEmojiText(inlines, text[done..index], fontSize);
                inlines.Add(new Run(text.Substring(index, length)) { FontWeight = FontWeights.SemiBold, Background = MentionBackground });
                done = index + length;
            }
            if (done < text.Length) AddEmojiText(inlines, text[done..], fontSize);
        }

        private void UpdateMentionSuggestions()
        {
            var matches = new List<string>();
            _mentionStart = -1;

            if (_client != null && _client.IsConnected && TxtMessage.IsKeyboardFocused && TxtMessage.SelectionLength == 0)
            {
                string before = TxtMessage.Text[..Math.Min(TxtMessage.CaretIndex, TxtMessage.Text.Length)];
                int at = before.LastIndexOfAny(MentionSigns);
                if (at >= 0 && (at == 0 || !JoinsWord(before[at - 1])))
                {
                    string typed = before[(at + 1)..];
                    if (typed.IndexOfAny(new[] { '\r', '\n' }) < 0 && !typed.StartsWith(' '))
                    {
                        matches = _client.ConnectedUsers
                            .Where(user => user.Key != _client.ClientId && user.Value.StartsWith(typed, StringComparison.OrdinalIgnoreCase))
                            .Select(user => user.Value)
                            .Distinct()
                            .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase)
                            .ToList();
                        if (matches.Count > 0) _mentionStart = at;
                    }
                }
            }

            if (matches.Count == 0)
            {
                CloseMentionSuggestions();
                return;
            }

            if (LstMentions.ItemsSource is not List<string> shown || !shown.SequenceEqual(matches))
            {
                LstMentions.ItemsSource = matches;
                LstMentions.SelectedIndex = 0;
            }
            MentionPopup.IsOpen = true;
        }

        private void CloseMentionSuggestions()
        {
            MentionPopup.IsOpen = false;
            LstMentions.ItemsSource = null;
            _mentionStart = -1;
        }

        private void AcceptMention(string name)
        {
            int start = _mentionStart, caret = TxtMessage.CaretIndex;
            CloseMentionSuggestions();
            if (start < 0 || caret < start || caret > TxtMessage.Text.Length) return;

            TxtMessage.Select(start, caret - start);
            TxtMessage.SelectedText = $"@{name} ";
            TxtMessage.Select(start + name.Length + 2, 0);
        }

        private bool HandleMentionKey(KeyEventArgs e)
        {
            if (!MentionPopup.IsOpen) return false;

            int count = LstMentions.Items.Count;
            if (e.Key is Key.Up or Key.Down)
            {
                LstMentions.SelectedIndex = (LstMentions.SelectedIndex + (e.Key == Key.Down ? 1 : count - 1)) % count;
                LstMentions.ScrollIntoView(LstMentions.SelectedItem);
            }
            else if (e.Key == Key.Escape) CloseMentionSuggestions();
            else if (e.Key is Key.Enter or Key.Tab && (Keyboard.Modifiers & ModifierKeys.Shift) == 0 && LstMentions.SelectedItem is string name)
                AcceptMention(name);
            else return false;

            e.Handled = true;
            return true;
        }

        private void TxtMessage_SelectionChanged(object sender, RoutedEventArgs e) => UpdateMentionSuggestions();

        private void TxtMessage_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => CloseMentionSuggestions();

        private void LstMentions_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (ItemsControl.ContainerFromElement(LstMentions, (DependencyObject)e.OriginalSource) is not ListBoxItem item) return;
            e.Handled = true;
            if (item.Content is string name) AcceptMention(name);
        }
    }
}
