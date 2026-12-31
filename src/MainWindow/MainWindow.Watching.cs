using Cindra.Core;
using Cindra.Network;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace Cindra
{
    public partial class MainWindow
    {
        private readonly ConcurrentByteSet _hiddenStreams = new();
        private readonly ConcurrentByteSet _hiddenViewers = new();

        private bool DropsHiddenStream(byte[] packet) => packet.Length > 1
            && (PacketType)packet[0] is PacketType.ScreenSlice or PacketType.ScreenVideo or PacketType.StreamAdpcm
            && _hiddenStreams.Contains(packet[1]);

        private void SetStreamHidden(byte sharerId, bool hidden)
        {
            var client = _client;
            if (client == null) return;
            if (hidden ? !_hiddenStreams.Add(sharerId) : !_hiddenStreams.Remove(sharerId)) return;

            client.SetStreamHidden(sharerId, hidden);
            if (hidden)
            {
                _audioService.FlushStreamAudio(sharerId);
                RemoveScreenTile(sharerId);
            }
            else
            {
                client.SendKeyFrameRequest(sharerId);
            }
            RefreshMembersList();
        }

        private void NoteStreamHidden(RoomClient client, byte[] packet)
        {
            if (packet.Length < 4 || packet[2] != client.ClientId) return;
            byte viewer = packet[1];
            bool changed = packet[3] != 0 ? _hiddenViewers.Add(viewer) : _hiddenViewers.Remove(viewer);
            if (!changed) return;

            Dispatcher.BeginInvoke(() =>
            {
                if (client != _client) return;
                UpdateStreamViewers(client);
                if (!_hiddenViewers.Contains(viewer)) _screenCapture.Rate.RequestRefresh();
                UpdateWatchers();
            });
        }

        private bool IsWatchingMe(RoomClient client, byte id) => _screenCapture.IsCapturing
            && id != client.ClientId
            && !_hiddenViewers.Contains(id);

        private void UpdateWatchers()
        {
            var client = _client;
            if (client == null || LstMembers.ItemsSource is not System.Collections.Generic.IEnumerable<MemberItem> members) return;

            foreach (var member in members)
                member.SetWatching(IsWatchingMe(client, member.Id));
        }

        private void ForgetAbsentViewers(RoomClient client)
        {
            for (int id = 0; id <= byte.MaxValue; id++)
            {
                if (client.ConnectedUsers.ContainsKey((byte)id)) continue;
                _hiddenStreams.Remove((byte)id);
                _hiddenViewers.Remove((byte)id);
            }
        }

        private void ResetWatching()
        {
            _hiddenStreams.Clear();
            _hiddenViewers.Clear();
        }

        private Button CreateHideButton(byte senderId)
        {
            var button = CreateTileButton();
            button.Content = "\uED1A";
            button.SetBinding(FrameworkElement.ToolTipProperty, Cindra.Core.Localizer.BindingFor("tile.hide"));
            button.Click += (_, e) =>
            {
                e.Handled = true;
                SetStreamHidden(senderId, true);
            };
            return button;
        }

        private void MenuHideStream_Click(object sender, RoutedEventArgs e)
        {
            if (LstMembers.SelectedItem is not MemberItem member || _client == null || member.Id == _client.ClientId) return;
            SetStreamHidden(member.Id, !_hiddenStreams.Contains(member.Id));
        }

        private void PrepareHideStreamItem(byte id)
        {
            bool hidden = _hiddenStreams.Contains(id);
            MenuHideStreamItem.SetBinding(HeaderedItemsControl.HeaderProperty,
                Cindra.Core.Localizer.BindingFor(hidden ? "members.showStream" : "members.hideStream"));
            MenuHideStreamItem.Visibility = hidden || _screenTiles.ContainsKey(id) ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
