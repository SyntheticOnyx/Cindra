using Cindra.Core;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Cindra
{
    public partial class MainWindow
    {
        private const int SearchContext = 10;
        private readonly List<ChatEntry> _matches = new();
        private int _match = -1;
        private DockPanel? _markedRow;

        private void BtnSearchChat_Click(object sender, RoutedEventArgs e)
        {
            if (SearchBar.Visibility == Visibility.Visible) CloseSearch();
            else OpenSearch();
        }

        private void BtnSearchOlder_Click(object sender, RoutedEventArgs e) => StepSearch(-1);

        private void BtnSearchNewer_Click(object sender, RoutedEventArgs e) => StepSearch(1);

        private void BtnSearchClose_Click(object sender, RoutedEventArgs e) => CloseSearch();

        private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            FindMatches();
            _match = _matches.Count - 1;
            ShowMatch();
        }

        private void TxtSearch_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                StepSearch((Keyboard.Modifiers & ModifierKeys.Shift) == 0 ? -1 : 1);
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CloseSearch();
            }
        }

        private void OpenSearchByShortcut(KeyEventArgs e)
        {
            if (e.Key != Key.F || (Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
            if (RoomWorkspace.Visibility != Visibility.Visible || UserSettingsOverlay.Visibility == Visibility.Visible) return;

            e.Handled = true;
            if (_chatHidden) BtnToggleChat_Click(this, e);
            OpenSearch();
        }

        private void OpenSearch()
        {
            SearchBar.Visibility = Visibility.Visible;
            SearchBar.UpdateLayout();
            TxtSearch.Focus();
            TxtSearch.SelectAll();
        }

        private void CloseSearch()
        {
            ResetSearch();
            TxtMessage.Focus();
        }

        private void ResetSearch()
        {
            SearchBar.Visibility = Visibility.Collapsed;
            TxtSearch.Clear();
            UnmarkRow();
            _matches.Clear();
            _match = -1;
            LblSearchCount.Text = "";
        }

        private void FindMatches()
        {
            _matches.Clear();
            string query = TxtSearch.Text.Trim();
            if (query.Length == 0) return;

            var compare = CultureInfo.InvariantCulture.CompareInfo;
            _matches.AddRange(_history.Where(entry => SearchableText(entry.Message) is { } text
                && compare.IndexOf(text, query, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0));
        }

        private static string? SearchableText(ChatMessage? message)
        {
            if (message == null || message.Deleted) return null;
            if (!string.IsNullOrEmpty(message.FileName)) return message.FileName;
            return message.ImageBytes == null && message.VideoBytes == null && message.AudioBytes == null ? message.Text : null;
        }

        private void StepSearch(int direction)
        {
            var current = _match >= 0 && _match < _matches.Count ? _matches[_match] : null;
            FindMatches();
            int index = current == null ? -1 : _matches.IndexOf(current);
            if (_matches.Count > 0)
                _match = index < 0 ? _matches.Count - 1 : (index + direction + _matches.Count) % _matches.Count;
            ShowMatch();
        }

        private void ShowMatch()
        {
            UnmarkRow();
            if (_matches.Count == 0)
            {
                _match = -1;
                LblSearchCount.Text = TxtSearch.Text.Trim().Length == 0 ? "" : "0/0";
                return;
            }

            LblSearchCount.Text = $"{_matches.Count - _match}/{_matches.Count}";
            int index = _history.IndexOf(_matches[_match]);
            if (index < 0) return;

            _chatAtEnd = false;
            RenderBackTo(Math.Max(0, index - SearchContext));
            if (PanelMessages.Children[index - _firstShown] is not DockPanel row) return;

            row.Background = Paint("Brush.AccentSoft");
            _markedRow = row;
            CenterInChat(row);
        }

        private void CenterInChat(FrameworkElement row)
        {
            ScrollChat.UpdateLayout();
            double top = row.TranslatePoint(new Point(0, 0), ScrollChat).Y;
            double margin = Math.Max(0, (ScrollChat.ViewportHeight - row.ActualHeight) / 2);
            ScrollChat.ScrollToVerticalOffset(ScrollChat.VerticalOffset + top - margin);
            ScrollChat.UpdateLayout();
            _chatAtEnd = ScrollChat.VerticalOffset >= ScrollChat.ScrollableHeight - 4;
            BtnChatLatest.Visibility = _chatAtEnd ? Visibility.Collapsed : Visibility.Visible;
        }

        private void UnmarkRow()
        {
            if (_markedRow != null) _markedRow.Background = null;
            _markedRow = null;
        }
    }
}
