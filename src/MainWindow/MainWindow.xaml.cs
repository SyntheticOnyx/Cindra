using static Cindra.Core.Localizer;
using Cindra.Core;
using Cindra.Media;
using Cindra.Network;
using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;


namespace Cindra
{
    public partial class MainWindow : Window
    {
        private class ScreenTile
        {
            public byte SenderId;
            public Border Container = null!;
            public Image ImageControl = null!;
            public TextBlock NameLabel = null!;
            public WriteableBitmap? Bitmap;
            public Grid VideoArea = null!;
            public VideoSurface? Surface;
            public Grid Home = null!;
            public Window? Pip;
            public readonly List<Action> AudioViews = new();
        }

        private class MemberItem : System.ComponentModel.INotifyPropertyChanged
        {
            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
            public bool MicOn { get; private set; } = true;
            public bool Speaking { get; private set; }

            public void SetVoice(bool micOn, bool speaking)
            {
                if (micOn == MicOn && speaking == Speaking) return;
                MicOn = micOn;
                Speaking = speaking;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(string.Empty));
            }

            public string Label => ToString();
            public byte Id { get; set; }
            public string Name { get; set; } = string.Empty;
            public bool IsMuted { get; set; }
            public string? VoiceTip => IsMuted ? T("members.mutedTip") : null;
            public bool IsChatMuted { get; set; }
            public string? ChatTip => IsChatMuted ? T("members.chatMutedTip") : null;
            public bool IsStreamHidden { get; set; }
            public string? HiddenTip => IsStreamHidden ? T("members.streamHiddenTip") : null;
            public bool Watching { get; private set; }
            public string? WatchingTip => Watching ? T("members.watchingTip") : null;

            public void SetWatching(bool watching)
            {
                if (watching == Watching) return;
                Watching = watching;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(string.Empty));
            }

            public int LinkLevel { get; private set; }
            public string? LinkTip { get; private set; }

            public void SetLink(int level, string? tip)
            {
                if (level == LinkLevel && tip == LinkTip) return;
                LinkLevel = level;
                LinkTip = tip;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(string.Empty));
            }

            public override string ToString() => Name;
        }

        private RoomServer? _server;
        private RoomClient? _client;
        private readonly ScreenCaptureService _screenCapture = new();
        private readonly ScreenReceiverService _screenReceiver = new();
        private readonly AudioService _audioService = new();
        private readonly SystemAudioCaptureService _systemAudioCapture = new();
        private readonly AppConfig _config;

        private readonly ConcurrentDictionary<byte, ScreenTile> _screenTiles = new();
        private readonly ConcurrentDictionary<byte, FrameQueue> _frameQueues = new();
        private int _presenting;
        private TimeSpan _presentedAt;
        private readonly ConcurrentByteSet _chatMutedUsers = new();
        private readonly List<MediaElement> _videoPlayers = new();
        private readonly List<TextBlock> _chatTextBlocks = new();
        private byte? _spotlightSenderId;
        private double _currentChatFontSize = 13.0;
        private readonly List<(TextBlock Header, bool IsMine, string SenderName, DateTime Time)> _chatHeaders = new();
        private readonly List<(TextBlock Block, string RawEnglishText, DateTime Time)> _systemNotices = new();
        private readonly List<string> _tempFiles = new();
        private bool _hideLocalPreview;
        private bool _nativeVideoFailed;

        static MainWindow()
        {
            EventManager.RegisterClassHandler(typeof(Window), LoadedEvent, new RoutedEventHandler((sender, _) => SetTextLanguage((Window)sender)));
        }

        public MainWindow()
        {
            _config = AppConfig.Load();
            Localizer.Current.Load(Path.Combine(AppContext.BaseDirectory, "Languages"));
            Localizer.Current.Use(_config.Language);
            InitializeComponent();
            SetTextLanguage(this);
            LblAppVersion.Text = $"MrGukel • SyntheticOnyx  ·  v{AppInfo.Version}";
            CmbLanguage.ItemsSource = Localizer.Current.Languages;
            LoadDevicesAndMonitors();
            ApplySavedConfig();
            if (!_config.SafetyNoticeAccepted) ShowSafetyNotice(true);
            StartVoiceControls();
            StartEmojiInput();
            foreach (var file in Localizer.Current.BrokenFiles)
            {
                AddSystemText(BadLanguagePrefix + file);
                SetLobbyNotice(BadLanguagePrefix + file);
            }
            DeleteOrphanTempFiles();
            TxtUsername.TextChanged += (_, _) => ShowMyAvatar();
            WireMediaEvents();
            StateChanged += MainWindow_StateChanged;
            ImageLightboxOverlay.IsVisibleChanged += (_, _) => UpdateVideoSurfaces();
            StreamSettingsOverlay.IsVisibleChanged += (_, _) => UpdateVideoSurfaces();
            UserSettingsOverlay.IsVisibleChanged += (_, _) => UpdateVideoSurfaces();
            Loaded += async (_, _) => await CheckForUpdatesAsync();
            _ = Updater.RemoveOldFilesAsync(AppContext.BaseDirectory);
            if (Application.Current != null) Application.Current.SessionEnding += (_, _) => _exitConfirmed = true;
        }

        private void BtnMinimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        private void BtnMaximize_Click(object sender, RoutedEventArgs e) =>
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

        private void MainWindow_StateChanged(object? sender, EventArgs e)
        {
            TrackMinimize();
            if (WindowState == WindowState.Maximized)
            {
                MaxHeight = SystemParameters.WorkArea.Height + 14;
                MaxWidth = SystemParameters.WorkArea.Width + 14;
                RootWindowGrid.Margin = new Thickness(7);
                BtnMaximizeIcon.Content = "\uE923";
            }
            else
            {
                MaxHeight = double.PositiveInfinity;
                MaxWidth = double.PositiveInfinity;
                RootWindowGrid.Margin = new Thickness(0);
                BtnMaximizeIcon.Content = "\uE922";
            }
        }

        private void ApplySavedConfig()
        {
            TxtUsername.Text = string.IsNullOrWhiteSpace(_config.LastUsername) ? "Guest" : _config.LastUsername;
            LoadUserSettings();
            LoadMyAvatar();
            TxtIp.Text = string.IsNullOrWhiteSpace(_config.LastIp) ? "127.0.0.1" : _config.LastIp;
            _currentChatFontSize = Math.Clamp(_config.ChatFontSize, 10.0, 26.0);
            UpdateZoomLabel();

            CmbLanguage.SelectedItem = Localizer.Current.Languages.FirstOrDefault(l => l.Code == Localizer.Current.Code);
            ApplyLanguage();

            if (_config.InputDeviceIndex >= 0 && _config.InputDeviceIndex < CmbInputDevice.Items.Count)
                CmbInputDevice.SelectedIndex = _config.InputDeviceIndex;
            if (_config.OutputDeviceIndex >= 0 && _config.OutputDeviceIndex < CmbOutputDevice.Items.Count)
                CmbOutputDevice.SelectedIndex = _config.OutputDeviceIndex;
            if (_config.ResolutionIndex >= 0 && _config.ResolutionIndex < CmbModalResolution.Items.Count)
                CmbModalResolution.SelectedIndex = _config.ResolutionIndex;

            ChkStreamAudio.IsChecked = _config.ShareStreamAudio;
            foreach (ComboBoxItem item in CmbModalUpload.Items)
            {
                if (int.TryParse(item.Tag as string, out int mbps) && mbps == _config.UploadLimitMbps)
                    CmbModalUpload.SelectedItem = item;
            }

            BtnMuteMic.IsChecked = _config.MicMuted;
            BtnMuteAudio.IsChecked = _config.OutputMuted;
            ChkNoiseFilter.IsChecked = _config.NoiseSuppression;
            ChkEcho.IsChecked = _config.EchoCancellation;
            SldVoiceVol.Value = _config.VoiceVolume;
            SldStreamVol.Value = _config.ShareVolume;
        }

        private void SaveCurrentConfig()
        {
            if (_config == null) return;
            _config.LastUsername = TxtUsername.Text.Trim();
            StoreUserSettings();
            _config.LastIp = TxtIp.Text.Trim();
            _config.InputDeviceIndex = CmbInputDevice.SelectedIndex;
            _config.OutputDeviceIndex = CmbOutputDevice.SelectedIndex;
            _config.ResolutionIndex = CmbModalResolution.SelectedIndex;
            _config.UploadLimitMbps = SelectedUploadLimitMbps();
            _config.ShareStreamAudio = ChkStreamAudio.IsChecked == true;
            _config.MicMuted = BtnMuteMic.IsChecked == true;
            _config.OutputMuted = BtnMuteAudio.IsChecked == true;
            _config.VoiceVolume = SldVoiceVol.Value;
            _config.NoiseSuppression = ChkNoiseFilter.IsChecked == true;
            _config.EchoCancellation = ChkEcho.IsChecked == true;
            _config.ShareVolume = SldStreamVol.Value;
            _config.ChatFontSize = _currentChatFontSize;
            _config.Language = Localizer.Current.Code;
            _config.Save();
        }

        private void LoadDevicesAndMonitors()
        {
            CmbInputDevice.ItemsSource = AudioService.GetInputDevices();
            if (CmbInputDevice.Items.Count > 0) CmbInputDevice.SelectedIndex = 0;

            CmbOutputDevice.ItemsSource = AudioService.GetOutputDevices();
            if (CmbOutputDevice.Items.Count > 0) CmbOutputDevice.SelectedIndex = 0;
        }

        private void WireMediaEvents()
        {
            _screenCapture.OnRawFrameReady += (buffer, width, height) =>
            {
                var client = _client;
                if (client == null || _hideLocalPreview) return;
                UpdateScreenTile(client.ClientId, buffer, width, height, _screenCapture.FrameTime);
            };

            _screenCapture.OnPacketReadyFast += packet =>
            {
                var client = _client;
                if (client != null && client.IsConnected)
                    client.SendUdpFast(packet);
            };

            _screenCapture.OnCaptureStopped += () => Dispatcher.BeginInvoke(async () =>
            {
                if (_screenCapture.IsCapturing) return;

                _systemAudioCapture.Stop();
                BtnShareScreen.IsChecked = false;
                BtnStreamSettings.Visibility = Visibility.Collapsed;
                UpdateShareButtonText();
                UpdateWatchers();
                AddSystemText("Screen sharing stopped.");

                var client = _client;
                if (client != null)
                {
                    RemoveScreenTile(client.ClientId);
                    await client.NotifyScreenStoppedAsync();
                }
            });

            _systemAudioCapture.OnCaptureFailed += _ => Dispatcher.BeginInvoke(() =>
            {
                _screenCapture.Rate.WithAudio = false;
                AddSystemText("Could not capture the computer sound.");
            });

            _audioService.OnLocalStreamIgnored += _ => Dispatcher.BeginInvoke(() =>
                AddSystemText("Stream sound muted: it is being shared from this same computer."));

            _screenReceiver.OnFeedback += (sharerId, loss, queueDelay) =>
                _client?.SendStreamFeedback(sharerId, loss, queueDelay);

            _screenReceiver.OnKeyFrameNeeded += sharerId => _client?.SendKeyFrameRequest(sharerId);
            _screenReceiver.OnResendNeeded += (sharerId, frameId, chunks) => _client?.SendResendRequest(sharerId, frameId, chunks);

            _screenReceiver.OnFrameReady += (senderId, buffer, width, height) =>
            {
                UpdateScreenTile(senderId, buffer, width, height, _screenReceiver.FrameTime);
            };

            _audioService.OnVoicePacketCaptured += packet =>
            {
                var client = _client;
                if (client != null && client.IsConnected)
                {
                    client.SendUdpFast(packet);
                    NoteVoice(packet);
                }
            };

            _systemAudioCapture.OnStreamAudioPacketReady += packet =>
            {
                var client = _client;
                if (client != null && client.IsConnected)
                    client.SendUdpFast(packet);
            };
        }

        private void ShowError(string message) => AppDialog.Show(this, DialogKind.Warning, MaskAddresses(message));

        protected override void OnClosed(EventArgs e)
        {
            SaveCurrentConfig();
            _voiceTimer?.Stop();
            _hotkeys.Dispose();

            _notifier?.Dispose();
            DisconnectAll();
            _audioService.Dispose();
            _screenReceiver.Dispose();

            CloseLightbox();
            CloseVideoPlayers();
            CloseVoiceNotes();
            DeleteTempFiles();

            base.OnClosed(e);
            StartUpdate();
            Environment.Exit(0);
        }
    }
}
