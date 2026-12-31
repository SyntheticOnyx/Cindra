using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Cindra.Core;
using static Cindra.Core.Localizer;

namespace Cindra
{
    public partial class MainWindow
    {
        private readonly HotkeyMonitor _hotkeys = new();
        private DispatcherTimer? _voiceTimer;
        private Button? _capturing;
        private int _pendingModifier;
        private byte _volumeMemberId;
        private string _volumeMemberName = "";

        private void StartVoiceControls()
        {
            _hotkeys.Talk = _config.TalkKey;
            _hotkeys.MuteMic = _config.MuteMicKey;
            _hotkeys.MuteAudio = _config.MuteAudioKey;
            _hotkeys.PauseStream = _config.PauseStreamKey;
            _hotkeys.PauseStreamPressed += key => Dispatcher.BeginInvoke(() => PauseByHotkey(key));
            _hotkeys.TalkChanged += _audioService.SetTalkKey;
            _hotkeys.MuteMicPressed += key => Dispatcher.BeginInvoke(() => ToggleByHotkey(BtnMuteMic, key));
            _hotkeys.MuteAudioPressed += key => Dispatcher.BeginInvoke(() => ToggleByHotkey(BtnMuteAudio, key));
            Deactivated += (_, _) => EndCapture();

            _voiceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _voiceTimer.Tick += (_, _) =>
            {
                UpdateVoiceStatus();
                UpdateVoiceIndicators();
                RefreshLinkIndicators();
                UpdateUploadProgress();
                WatchAudioDevices();
            };
            _voiceTimer.Start();

            RefreshHotkeyButtons();
            UpdateVoiceStatus();
        }

        private void ToggleByHotkey(ToggleButton button, Hotkey key)
        {
            if (key.TypesText && AppInFocus && Keyboard.FocusedElement is TextBoxBase or PasswordBox) return;

            button.IsChecked = button.IsChecked != true;
            _notifier?.Play(button.IsChecked == true ? NotificationSound.Leave : NotificationSound.Join, SldNotifyVol.Value);
        }

        private void PauseByHotkey(Hotkey key)
        {
            if (!_screenCapture.IsCapturing) return;
            if (key.TypesText && AppInFocus && Keyboard.FocusedElement is TextBoxBase or PasswordBox) return;

            SetStreamPaused(!_screenCapture.Paused);
            _notifier?.Play(_screenCapture.Paused ? NotificationSound.Leave : NotificationSound.Join, SldNotifyVol.Value);
        }

        private void UpdateVoiceStatus()
        {
            if (!_audioService.PushToTalk)
            {
                LblPttStatus.Visibility = Visibility.Collapsed;
                return;
            }

            var key = _config.TalkKey;
            LblPttStatus.Visibility = Visibility.Visible;
            LblPttStatus.Text = key == null ? T("ptt.noKey") : T("ptt.status", key);
            LblPttStatus.Foreground = new SolidColorBrush(
                key == null ? Color.FromRgb(248, 113, 113)
                : _audioService.TalkGateOpen ? Color.FromRgb(34, 197, 94)
                : Color.FromRgb(113, 113, 122));
        }

        private void ChkPushToTalk_Changed(object sender, RoutedEventArgs e)
        {
            _audioService.PushToTalk = ChkPushToTalk.IsChecked == true;
            UpdateVoiceStatus();
            if (IsLoaded) SaveCurrentConfig();
        }

        private void RefreshHotkeyButtons()
        {
            foreach (var (button, clear, key) in new[]
            {
                (BtnKeyTalk, BtnClearTalk, _config.TalkKey),
                (BtnKeyMic, BtnClearMic, _config.MuteMicKey),
                (BtnKeyAudio, BtnClearAudio, _config.MuteAudioKey),
                (BtnKeyPause, BtnClearPause, _config.PauseStreamKey)
            })
            {
                button.Content = button == _capturing ? T("hotkey.press") : key?.ToString() ?? T("hotkey.none");
                clear.IsEnabled = key != null;
            }
        }

        private void BtnHotkey_Click(object sender, RoutedEventArgs e)
        {
            _capturing = (Button)sender;
            _pendingModifier = 0;
            _hotkeys.Paused = true;
            RefreshHotkeyButtons();
        }

        private void BtnClearHotkey_Click(object sender, RoutedEventArgs e)
        {
            EndCapture();
            SetHotkey(sender == BtnClearTalk ? BtnKeyTalk : sender == BtnClearMic ? BtnKeyMic : sender == BtnClearAudio ? BtnKeyAudio : BtnKeyPause, null);
        }

        private void SetHotkey(Button target, Hotkey? key)
        {
            if (target == BtnKeyTalk || key?.Same(_config.TalkKey) == true) _config.TalkKey = target == BtnKeyTalk ? key : null;
            if (target == BtnKeyMic || key?.Same(_config.MuteMicKey) == true) _config.MuteMicKey = target == BtnKeyMic ? key : null;
            if (target == BtnKeyAudio || key?.Same(_config.MuteAudioKey) == true) _config.MuteAudioKey = target == BtnKeyAudio ? key : null;

            if (target == BtnKeyPause || key?.Same(_config.PauseStreamKey) == true) _config.PauseStreamKey = target == BtnKeyPause ? key : null;

            _hotkeys.Talk = _config.TalkKey;
            _hotkeys.MuteMic = _config.MuteMicKey;
            _hotkeys.MuteAudio = _config.MuteAudioKey;
            _hotkeys.PauseStream = _config.PauseStreamKey;
            RefreshHotkeyButtons();
            UpdateVoiceStatus();
            SaveCurrentConfig();
        }

        private void FinishCapture(int key, HotkeyModifiers modifiers)
        {
            var target = _capturing;
            EndCapture();
            if (target != null)
                SetHotkey(target, new Hotkey { Key = key, Modifiers = modifiers & ~Hotkey.ModifierOf(key) });
        }

        private void EndCapture()
        {
            if (_capturing == null) return;
            _capturing = null;
            _hotkeys.Paused = false;
            RefreshHotkeyButtons();
        }

        private static HotkeyModifiers CurrentModifiers()
        {
            var held = Keyboard.Modifiers;
            var result = HotkeyModifiers.None;
            if (held.HasFlag(ModifierKeys.Control)) result |= HotkeyModifiers.Ctrl;
            if (held.HasFlag(ModifierKeys.Alt)) result |= HotkeyModifiers.Alt;
            if (held.HasFlag(ModifierKeys.Shift)) result |= HotkeyModifiers.Shift;
            if (held.HasFlag(ModifierKeys.Windows)) result |= HotkeyModifiers.Win;
            return result;
        }

        private static int VirtualKey(KeyEventArgs e) => KeyInterop.VirtualKeyFromKey(e.Key switch
        {
            Key.System => e.SystemKey,
            Key.ImeProcessed => e.ImeProcessedKey,
            Key.DeadCharProcessed => e.DeadCharProcessedKey,
            _ => e.Key
        });

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            if (_capturing == null)
            {
                OpenSearchByShortcut(e);
                base.OnPreviewKeyDown(e);
                return;
            }

            e.Handled = true;
            int key = VirtualKey(e);
            if (key == 0x1B) EndCapture();
            else if (Hotkey.IsModifierKey(key)) _pendingModifier = key;
            else if (key != 0) FinishCapture(key, CurrentModifiers());
        }

        protected override void OnPreviewKeyUp(KeyEventArgs e)
        {
            if (_capturing != null && _pendingModifier != 0 && VirtualKey(e) == _pendingModifier)
            {
                e.Handled = true;
                FinishCapture(_pendingModifier, CurrentModifiers());
                return;
            }
            base.OnPreviewKeyUp(e);
        }

        protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
        {
            if (_capturing != null)
            {
                int button = e.ChangedButton switch
                {
                    MouseButton.Middle => 0x04,
                    MouseButton.XButton1 => 0x05,
                    MouseButton.XButton2 => 0x06,
                    _ => 0
                };
                if (button != 0)
                {
                    e.Handled = true;
                    FinishCapture(button, CurrentModifiers());
                    return;
                }
                EndCapture();
            }
            base.OnPreviewMouseDown(e);
        }

        private void PrepareMemberVolume(byte id, string name)
        {
            _volumeMemberId = id;
            _volumeMemberName = name;
            SldMemberVolume.Value = _audioService.GetVoiceUserVolume(id);
            LblMemberVolume.Text = T("members.volume", SldMemberVolume.Value);
        }

        private void SldMemberVolume_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (LblMemberVolume == null) return;
            LblMemberVolume.Text = T("members.volume", e.NewValue);
            if (_client == null || Math.Abs(e.NewValue - _audioService.GetVoiceUserVolume(_volumeMemberId)) < 0.001) return;

            _audioService.SetVoiceUserVolume(_volumeMemberId, (float)e.NewValue);

            if (Math.Abs(e.NewValue - 1) < 0.005) _config.VoiceVolumes.Remove(_volumeMemberName);
            else _config.VoiceVolumes[_volumeMemberName] = Math.Round(e.NewValue, 2);
        }
    }
}
