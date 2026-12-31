using Cindra.Core;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Threading;

namespace Cindra
{
    public partial class MainWindow
    {
        private bool _chatHidden;
        private bool _membersHidden;
        private bool _chatExpanded;

        private bool _fittingDock;

        private void RoomDock_SizeChanged(object sender, SizeChangedEventArgs e) => FitDockLater();

        private void FitDockLater() => Dispatcher.BeginInvoke(FitDock, DispatcherPriority.Loaded);

        private void FitDock()
        {
            if (_fittingDock || RoomDock.ActualWidth <= 0) return;
            _fittingDock = true;

            var buttons = new (ButtonBase Button, double Width, int Level)[]
            {
                (BtnTogglePreview, 84, 1), (BtnStreamSettings, 112, 1), (BtnPauseStream, 84, 2), (BtnShareScreen, 84, 2),
                (BtnMuteMic, 84, 2), (BtnMuteAudio, 84, 2), (BtnDisconnect, 84, 2)
            };

            for (int level = 0; level <= 2; level++)
            {
                foreach (var (button, width, from) in buttons) SetCompact(button, level >= from, width);
                RoomDock.UpdateLayout();

                double needed = DockButtons.Margin.Left + DockButtons.Margin.Right
                    + DockButtons.Children.OfType<FrameworkElement>().Sum(child => child.DesiredSize.Width);
                double room = ((Grid)DockButtons.Parent).ColumnDefinitions[1].ActualWidth + 0.5;
                if (needed <= room) break;
            }

            _fittingDock = false;
        }

        private void SetCompact(ButtonBase button, bool compact, double width)
        {
            button.Uid = compact ? "Compact" : string.Empty;
            button.MinWidth = compact ? 48 : width;
            if (compact) button.SetBinding(ToolTipProperty, new Binding(nameof(ContentControl.Content)) { Source = button });
            else button.ClearValue(ToolTipProperty);
        }

        private void BtnExpandChat_Click(object sender, RoutedEventArgs e)
        {
            _chatExpanded = !_chatExpanded;
            BtnExpandChat.Content = _chatExpanded ? "\uE73F" : "\uE740";
            BtnExpandChat.SetBinding(ToolTipProperty, Localizer.BindingFor(_chatExpanded ? "chat.restore" : "chat.expand"));
            UpdateSidePanels();
        }

        private void BtnToggleChat_Click(object sender, RoutedEventArgs e)
        {
            _chatHidden = !_chatHidden;
            UpdateSidePanels();
        }

        private void BtnToggleMembers_Click(object sender, RoutedEventArgs e)
        {
            _membersHidden = !_membersHidden;
            UpdateSidePanels();
        }

        private void UpdateSidePanels()
        {
            bool streaming = _screenTiles.Count > 0;
            if (!streaming) _chatHidden = false;

            MembersPanel.Visibility = _membersHidden ? Visibility.Collapsed : Visibility.Visible;
            BtnShowMembers.Visibility = _membersHidden ? Visibility.Visible : Visibility.Collapsed;
            MembersColumn.Width = _membersHidden ? GridLength.Auto : new GridLength(200);

            bool wasHidden = ChatPanel.Visibility != Visibility.Visible;
            ChatPanel.Visibility = _chatHidden ? Visibility.Collapsed : Visibility.Visible;
            BtnShowChat.Visibility = _chatHidden ? Visibility.Visible : Visibility.Collapsed;
            BtnHideChat.Visibility = streaming && !_chatExpanded ? Visibility.Visible : Visibility.Collapsed;
            ChatColumn.Width = _chatHidden ? GridLength.Auto : new GridLength(1.35, GridUnitType.Star);

            StagePanel.Visibility = _chatExpanded ? Visibility.Collapsed : Visibility.Visible;
            Grid.SetColumn(ChatPanel, _chatExpanded ? 1 : 2);
            Grid.SetColumnSpan(ChatPanel, _chatExpanded ? 2 : 1);

            if (wasHidden && !_chatHidden) ScrollChat.ScrollToEnd();
            if (!_chatHidden) ClearUnread();
        }

        private int _unread;

        private void CountUnread()
        {
            if (!_chatHidden) return;
            _unread++;
            ShowUnread();
        }

        private void ClearUnread()
        {
            _unread = 0;
            ShowUnread();
        }

        private void ShowUnread()
        {
            LblUnread.Text = _unread > 99 ? "99+" : _unread.ToString();
            UnreadBadge.Visibility = _unread > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void RefreshStageLayout()
        {
            try
            {
                GridScreens.Children.Clear();
                GridThumbnails.Children.Clear();
                EmptyStagePlaceholder.Visibility = _screenTiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                UpdateSidePanels();

                if (_screenTiles.Count == 0)
                {
                    ThumbnailsRow.Height = new GridLength(0);
                    return;
                }

                if (_spotlightSenderId.HasValue && _screenTiles.TryGetValue(_spotlightSenderId.Value, out var pinned))
                {
                    GridScreens.Rows = 1;
                    GridScreens.Columns = 1;
                    pinned.NameLabel.Text = $"📌 {GetUserDisplayName(pinned.SenderId)}";
                    pinned.Container.BorderBrush = Paint("Brush.AccentHover");
                    GridScreens.Children.Add(pinned.Container);

                    var others = _screenTiles.Values.Where(t => t.SenderId != pinned.SenderId).ToList();
                    if (others.Count > 0)
                    {
                        ThumbnailsRow.Height = new GridLength(1, GridUnitType.Star);
                        GridThumbnails.Columns = others.Count;
                        foreach (var other in others)
                        {
                            other.NameLabel.Text = GetUserDisplayName(other.SenderId);
                            other.Container.BorderBrush = Paint("Brush.StrokeStrong");
                            GridThumbnails.Children.Add(other.Container);
                        }
                    }
                    else
                    {
                        ThumbnailsRow.Height = new GridLength(0);
                    }
                    return;
                }

                ThumbnailsRow.Height = new GridLength(0);
                int count = _screenTiles.Count;
                GridScreens.Columns = count == 1 ? 1 : 2;
                GridScreens.Rows = (int)Math.Ceiling(count / (double)GridScreens.Columns);

                foreach (var tile in _screenTiles.Values)
                {
                    tile.NameLabel.Text = GetUserDisplayName(tile.SenderId);
                    tile.Container.BorderBrush = Paint("Brush.Stroke");
                    GridScreens.Children.Add(tile.Container);
                }
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"[MainWindow] Stage layout failed: {ex.Message}");
            }
        }
    }
}
