using static Cindra.Core.Localizer;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Cindra
{
    public partial class MainWindow
    {
        private string GetUserDisplayName(byte id)
        {
            if (_client != null && id == _client.ClientId) return $"{_client.Username} ({T("user.you")})";
            if (_client != null && _client.ConnectedUsers.TryGetValue(id, out var name)) return name;
            return T("user.unknown", id);
        }
        private void RefreshMembersList()
        {
            if (_client == null) return;
            LstMembers.ItemsSource = _client.ConnectedUsers.Select(kv => new MemberItem
            {
                Id = kv.Key,
                Name = kv.Key == _client.ClientId ? $"{kv.Value} ({T("user.you")})" : kv.Value,
                IsMuted = _audioService.MutedUsers.Contains(kv.Key),
                IsChatMuted = _chatMutedUsers.Contains(kv.Key),
                IsStreamHidden = _hiddenStreams.Contains(kv.Key)
            }).ToList();
            UpdateVoiceIndicators();
            UpdateWatchers();
            UpdateLinkIndicators();
        }

        private void LstMembers_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            if (LstMembers.SelectedItem is not MemberItem member || _client == null || member.Id == _client.ClientId)
            {
                LstMembers.SelectedItem = null;
                e.Handled = true;
                return;
            }

            if (_client.ConnectedUsers.TryGetValue(member.Id, out var name))
                PrepareMemberVolume(member.Id, name);
            PrepareHideStreamItem(member.Id);

            bool isHost = _client.ClientId == 1;
            MenuHostSeparator.Visibility = isHost ? Visibility.Visible : Visibility.Collapsed;
            MenuKickItem.Visibility = isHost ? Visibility.Visible : Visibility.Collapsed;
            MenuBanItem.Visibility = isHost ? Visibility.Visible : Visibility.Collapsed;
        }

        private void LstMembers_LostFocus(object sender, RoutedEventArgs e)
        {
            if (!MembersContextMenu.IsOpen)
                LstMembers.SelectedItem = null;
        }

        private void LstMembers_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!MembersContextMenu.IsOpen && Mouse.RightButton != MouseButtonState.Pressed)
                LstMembers.SelectedItem = null;
        }

        private void MembersContextMenu_Closed(object sender, RoutedEventArgs e)
        {
            SaveCurrentConfig();
            LstMembers.SelectedItem = null;
        }

        private void MenuMuteUser_Click(object sender, RoutedEventArgs e)
        {
            if (LstMembers.SelectedItem is not MemberItem member || _client == null || member.Id == _client.ClientId) return;
            if (!_audioService.MutedUsers.Add(member.Id))
                _audioService.MutedUsers.Remove(member.Id);
            RefreshMembersList();
        }

        private void MenuMuteChat_Click(object sender, RoutedEventArgs e)
        {
            if (LstMembers.SelectedItem is not MemberItem member || _client == null || member.Id == _client.ClientId) return;
            if (!_chatMutedUsers.Add(member.Id))
                _chatMutedUsers.Remove(member.Id);
            UpdateTypingText();
            RefreshMembersList();
        }

        private async void MenuKickUser_Click(object sender, RoutedEventArgs e)
        {
            if (LstMembers.SelectedItem is not MemberItem member || _client == null || member.Id == _client.ClientId) return;
            await _client.KickUserAsync(member.Id);
        }

        private async void MenuBanUser_Click(object sender, RoutedEventArgs e)
        {
            if (LstMembers.SelectedItem is not MemberItem member || _client == null || member.Id == _client.ClientId) return;
            await _client.BanUserAsync(member.Id);
        }
    }
}
