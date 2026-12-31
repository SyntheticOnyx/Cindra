using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Cindra.Core;

namespace Cindra
{
    public partial class MainWindow
    {
        private const int ChatBlockSize = 40;
        private const int MaxHistoryEntries = 1000;
        private const long MaxHistoryBytes = 400L * 1024 * 1024;

        private sealed class ChatEntry
        {
            public ChatMessage? Message;
            public string? SystemText;
            public DateTime Time;
            public bool IsMine;
            public bool FromPin;
            public string? PinKey;
            public long Bytes;
        }

        private readonly List<ChatEntry> _history = new();
        private long _historyBytes;
        private int _firstShown;
        private bool _chatAtEnd = true;
        private bool _loadingOlder;

        private void AddToChat(ChatEntry entry, bool jumpToEnd = false)
        {
            bool follow = jumpToEnd || _chatAtEnd;
            _history.Add(entry);
            _historyBytes += entry.Bytes;
            PanelMessages.Children.Add(BuildEntry(entry, live: true));
            DropOldHistory();

            if (follow)
            {
                TrimRendered();
                ScrollChatToEnd();
            }
            else
            {
                BtnChatLatest.Visibility = Visibility.Visible;
            }
        }

        private FrameworkElement BuildEntry(ChatEntry entry, bool live) =>
            entry.Message != null ? BuildMessageRow(entry, live) : BuildSystemNotice(entry);

        private void DropOldHistory()
        {
            while (_history.Count > 1 && (_history.Count > MaxHistoryEntries || _historyBytes > MaxHistoryBytes))
            {
                if (_firstShown == 0) ReleaseFirstRow();
                else _firstShown--;
                _historyBytes -= _history[0].Bytes;
                _history.RemoveAt(0);
            }
        }

        private void TrimRendered()
        {
            while (PanelMessages.Children.Count > ChatBlockSize)
            {
                ReleaseFirstRow();
                _firstShown++;
            }
        }

        private void ReleaseFirstRow() => ReleaseRow(0);

        private void ReleaseRow(int at)
        {
            var oldest = (FrameworkElement)PanelMessages.Children[at];
            PanelMessages.Children.RemoveAt(at);

            var parts = oldest is DockPanel row
                ? row.Children.OfType<FrameworkElement>().SelectMany(child => child is Border { Child: StackPanel stack }
                    ? stack.Children.OfType<FrameworkElement>()
                    : new[] { child })
                : new[] { oldest };
            foreach (var part in parts)
                (part.Tag as Action)?.Invoke();
        }

        private void RenderBackTo(int index)
        {
            while (_firstShown > index)
            {
                _firstShown--;
                PanelMessages.Children.Insert(0, BuildEntry(_history[_firstShown], live: false));
            }
        }

        private void LoadOlderMessages()
        {
            if (_firstShown == 0 || _loadingOlder) return;
            _loadingOlder = true;
            try
            {
                _chatAtEnd = false;
                double height = ScrollChat.ExtentHeight;
                double offset = ScrollChat.VerticalOffset;
                RenderBackTo(Math.Max(0, _firstShown - ChatBlockSize));
                ScrollChat.UpdateLayout();
                ScrollChat.ScrollToVerticalOffset(offset + ScrollChat.ExtentHeight - height);
                ScrollChat.UpdateLayout();
                BtnChatLatest.Visibility = Visibility.Visible;
            }
            finally
            {
                _loadingOlder = false;
            }
        }

        private void ScrollChat_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (e.OriginalSource != ScrollChat || _loadingOlder) return;

            if (e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0)
            {
                if (_chatAtEnd) ScrollChat.ScrollToEnd();
            }
            else if (e.VerticalChange != 0)
            {
                _chatAtEnd = ScrollChat.VerticalOffset >= ScrollChat.ScrollableHeight - 4;
                if (!_chatAtEnd && e.VerticalChange < 0 && ScrollChat.VerticalOffset < 40)
                    Dispatcher.BeginInvoke(LoadOlderMessages, DispatcherPriority.Background);
                else if (_chatAtEnd && PanelMessages.Children.Count > ChatBlockSize * 2)
                    Dispatcher.BeginInvoke(TrimRendered, DispatcherPriority.Background);
            }

            BtnChatLatest.Visibility = _chatAtEnd ? Visibility.Collapsed : Visibility.Visible;
        }

        private void ScrollChat_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (e.Delta > 0 && ScrollChat.VerticalOffset <= 0) LoadOlderMessages();
        }

        private void ScrollChatToEnd()
        {
            _chatAtEnd = true;
            ScrollChat.ScrollToEnd();
            BtnChatLatest.Visibility = Visibility.Collapsed;
        }

        private void BtnChatLatest_Click(object sender, RoutedEventArgs e)
        {
            TrimRendered();
            ScrollChatToEnd();
        }

        private void ResetHistory()
        {
            ResetSearch();
            ClearUnread();
            _history.Clear();
            _historyBytes = 0;
            _firstShown = 0;
            _chatAtEnd = true;
            _previews.Clear();
            _knownPictures.Clear();
            BtnChatLatest.Visibility = Visibility.Collapsed;
        }

        private TextBlock BuildSystemNotice(ChatEntry entry)
        {
            string raw = entry.SystemText!;
            var block = new TextBlock
            {
                Text = $"[{entry.Time:HH:mm}] {SystemNoticeText(raw)}",
                Foreground = new SolidColorBrush(Color.FromRgb(113, 113, 122)),
                FontSize = 11,
                FontStyle = FontStyles.Italic,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 6, 0, 6)
            };
            _systemNotices.Add((block, raw, entry.Time));
            block.Tag = (Action)(() => _systemNotices.RemoveAll(n => n.Block == block));
            return block;
        }
    }
}
