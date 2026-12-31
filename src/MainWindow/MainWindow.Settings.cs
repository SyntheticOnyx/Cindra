using System.Windows.Controls;
using System;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using static Cindra.Core.Localizer;
using Cindra.Core;

namespace Cindra
{
    public partial class MainWindow
    {
        private DesktopNotifier? _notifier;

        private bool AppInFocus => Application.Current?.Windows.OfType<Window>().Any(w => w.IsActive) ?? IsActive;

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            _notifier = new DesktopNotifier(new WindowInteropHelper(this).Handle);
            _notifier.Clicked += () =>
            {
                RestoreWindow();
                _notifier.Clear();
            };
            _notifier.MenuRequested += ShowTrayMenu;
            Activated += (_, _) => _notifier.Clear();
            RestorePlacement();
        }

        private void LoadUserSettings()
        {
            ChkNotifyMessages.IsChecked = _config.NotifyMessages;
            ChkNotifyStreams.IsChecked = _config.NotifyStreams;
            ChkFlashTaskbar.IsChecked = _config.FlashTaskbar;
            ChkSoundMessages.IsChecked = _config.SoundMessages;
            ChkSoundMembers.IsChecked = _config.SoundMembers;
            ChkSoundFocused.IsChecked = _config.SoundWhenFocused;
            SldNotifyVol.Value = _config.NotificationVolume;
            ChkPushToTalk.IsChecked = _config.PushToTalk;
            ChkStreamerMode.IsChecked = _config.StreamerMode;
            ChkMinimizeToTray.IsChecked = _config.MinimizeToTray;
            ChkCheckUpdates.IsChecked = _config.CheckForUpdates;
            ChkShareHistory.IsChecked = _config.ShareHistory;
            ChkOverlay.IsChecked = _config.SpeakerOverlay;
            SldMicThreshold.Value = ToMeterPosition(_config.MicThreshold);
            _audioService.VoiceThreshold = _config.MicThreshold;
            UpdateMicTestButton();
        }

        private void StoreUserSettings()
        {
            _config.NotifyMessages = ChkNotifyMessages.IsChecked == true;
            _config.NotifyStreams = ChkNotifyStreams.IsChecked == true;
            _config.FlashTaskbar = ChkFlashTaskbar.IsChecked == true;
            _config.SoundMessages = ChkSoundMessages.IsChecked == true;
            _config.SoundMembers = ChkSoundMembers.IsChecked == true;
            _config.SoundWhenFocused = ChkSoundFocused.IsChecked == true;
            _config.NotificationVolume = SldNotifyVol.Value;
            _config.PushToTalk = ChkPushToTalk.IsChecked == true;
            _config.StreamerMode = ChkStreamerMode.IsChecked == true;
            _config.MinimizeToTray = ChkMinimizeToTray.IsChecked == true;
            _config.CheckForUpdates = ChkCheckUpdates.IsChecked == true;
            _config.ShareHistory = ChkShareHistory.IsChecked == true;
            _config.MicThreshold = _audioService.VoiceThreshold;
            _config.SpeakerOverlay = ChkOverlay.IsChecked == true;
        }

        private void ChkShareHistory_Changed(object sender, RoutedEventArgs e) =>
            _server?.SetShareHistory(ChkShareHistory.IsChecked == true);

        private void ChkStreamerMode_Changed(object sender, RoutedEventArgs e)
        {
            bool on = ChkStreamerMode.IsChecked == true;
            if (_config.StreamerMode == on) return;
            _config.StreamerMode = on;
            _config.Save();
            _notifier?.Clear();
            UpdateLobbyTexts();
            RefreshSystemNotices();
        }

        private void ShowNotification(string title, string text, string privateText)
        {
            if (_config.StreamerMode) _notifier?.Show("Cindra", privateText);
            else _notifier?.Show(title, text);
        }

        private void BtnSettings_Click(object sender, RoutedEventArgs e)
        {
            NavProfile.IsChecked = true;
            ShowSettingsPage();
            UserSettingsOverlay.Visibility = Visibility.Visible;
        }

        private void SettingsNav_Checked(object sender, RoutedEventArgs e) => ShowSettingsPage();

        private void ShowSettingsPage()
        {
            var pages = new (RadioButton Tab, FrameworkElement Page)[]
            {
                (NavProfile, PageProfile),
                (NavAudio, PageAudio),
                (NavShortcuts, PageShortcuts),
                (NavNotifications, PageNotifications),
                (NavAbout, PanelCredits)
            };

            foreach (var (tab, page) in pages)
            {
                page.Visibility = tab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
                if (tab.IsChecked == true) LblSettingsTitle.Text = tab.Content as string;
            }

            ScrollSettings.Visibility = NavAbout.IsChecked == true ? Visibility.Hidden : Visibility.Visible;
            ScrollSettings.ScrollToTop();
            if (NavAudio.IsChecked != true) StopMicTest();
        }
        private void BtnCloseSettings_Click(object sender, RoutedEventArgs e) => CloseUserSettings();

        private void UserSettingsBackground_MouseDown(object sender, MouseButtonEventArgs e) => CloseUserSettings();

        private void CloseUserSettings()
        {
            EndCapture();
            StopMicTest();
            UserSettingsOverlay.Visibility = Visibility.Collapsed;
            SaveCurrentConfig();
        }

        private void BtnTestNotification_Click(object sender, RoutedEventArgs e)
        {
            _notifier?.Play(NotificationSound.Message, SldNotifyVol.Value);
            if (ChkNotifyMessages.IsChecked == true)
                _notifier?.Show("Cindra", T("notify.test"));
        }

        private void NotifyChatMessage(ChatMessage message)
        {
            bool inFocus = AppInFocus;
            bool mentioned = MentionsMe(message);
            if (ChkSoundMessages.IsChecked == true && (mentioned || !inFocus || ChkSoundFocused.IsChecked == true))
                _notifier?.PlayIncoming(NotificationSound.Message, SldNotifyVol.Value);
            if (inFocus) return;

            if (ChkFlashTaskbar.IsChecked == true) _notifier?.Flash();
            if (ChkNotifyMessages.IsChecked != true) return;
            if (mentioned) ShowNotification(T("notify.mention", message.Sender), DescribeMessage(message), T("notify.privateMention"));
            else ShowNotification(message.Sender, DescribeMessage(message), T("notify.private"));
        }

        private string DescribeMessage(ChatMessage message)
        {
            if (message.AudioBytes != null) return T("notify.voice");
            if (message.ImageBytes != null) return T("notify.image");
            if (message.VideoBytes != null) return T("notify.video");
            if (!string.IsNullOrEmpty(message.FileName)) return T("notify.file", message.FileName);
            return message.Text;
        }

        private void NotifyMemberChange(string notice)
        {
            bool joined = notice.EndsWith(" joined the room.");
            bool left = notice.EndsWith(" left the room.") || notice.Contains(" was kicked by Host.") || notice.Contains(" was banned by Host.");
            if (!joined && !left) return;
            if (_client != null && notice.StartsWith(_client.Username + " ")) return;

            if (ChkSoundMembers.IsChecked == true && (!AppInFocus || ChkSoundFocused.IsChecked == true))
                _notifier?.PlayIncoming(joined ? NotificationSound.Join : NotificationSound.Leave, SldNotifyVol.Value);
        }

        private void NotifyStreamStarted(byte senderId)
        {
            if (AppInFocus || ChkNotifyStreams.IsChecked != true) return;
            string name = GetUserDisplayName(senderId);
            _notifier?.PlayIncoming(NotificationSound.Stream, SldNotifyVol.Value);
            ShowNotification("Cindra", T("notify.streamStarted", name), T("notify.privateStream"));
        }
    }
}
