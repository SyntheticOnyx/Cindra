using static Cindra.Core.Localizer;
using Cindra.Media;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Cindra
{
    public partial class MainWindow
    {
        private AudioService.VoiceNoteRecorder? _recorder;
        private DispatcherTimer? _recordingTimer;
        private readonly List<(MediaPlayer Player, Action Pause)> _voicePlayers = new();

        private void BtnRecord_Click(object sender, RoutedEventArgs e)
        {
            if (_recorder != null || _client == null || !_client.IsConnected) return;

            var recorder = new AudioService.VoiceNoteRecorder();
            if (!recorder.Start((CmbInputDevice.SelectedItem as AudioDeviceInfo)?.DeviceId ?? 0, _audioService.NoiseSuppression))
            {
                recorder.Dispose();
                ShowError(T(AudioService.GetInputDevices().Count == 0 ? "voice.noMic" : "voice.micError"));
                return;
            }

            PauseVoiceNotes();
            _recorder = recorder;
            _audioService.IsRecordingNote = true;

            LblRecordingTime.Text = "…";
            RecordingLevel.Value = 0;
            BtnSendRecording.IsEnabled = true;
            RecordingBar.Visibility = Visibility.Visible;

            _recordingTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _recordingTimer.Tick += (_, _) =>
            {
                if (recorder.Duration == TimeSpan.Zero)
                {
                    RecordingDot.Opacity = 0.25;
                    return;
                }
                LblRecordingTime.Text = recorder.IsFull
                    ? $"{recorder.Duration:m\\:ss} {T("voice.limit")}"
                    : $"{recorder.Duration:m\\:ss}";
                RecordingLevel.Value = recorder.IsFull ? 0 : Math.Sqrt(recorder.Level);
                RecordingDot.Opacity = recorder.IsFull || Environment.TickCount64 % 1000 < 500 ? 1.0 : 0.25;
            };
            _recordingTimer.Start();
        }

        private byte[]? EndRecording()
        {
            var recorder = _recorder;
            if (recorder == null) return null;

            _recorder = null;
            _recordingTimer?.Stop();
            _recordingTimer = null;
            _audioService.IsRecordingNote = false;
            RecordingBar.Visibility = Visibility.Collapsed;

            var duration = TimeSpan.Zero;
            byte[]? wav = recorder.Stop();
            if (wav != null) duration = AudioService.VoiceNoteRecorder.ReadDuration(wav) ?? TimeSpan.Zero;
            recorder.Dispose();

            return duration >= TimeSpan.FromSeconds(0.5) ? wav : null;
        }

        private void BtnCancelRecording_Click(object sender, RoutedEventArgs e) => EndRecording();

        private async void BtnSendRecording_Click(object sender, RoutedEventArgs e)
        {
            var client = _client;
            var recorder = _recorder;
            if (recorder == null) return;

            BtnSendRecording.IsEnabled = false;
            await Task.Delay(recorder.Delay);
            if (_recorder != recorder) return;

            byte[]? wav = EndRecording();
            if (wav != null && client != null && client.IsConnected)
                await client.SendAudioAsync(wav, TakeReply());
        }

        private void PauseVoiceNotes()
        {
            foreach (var note in _voicePlayers) note.Pause();
        }

        private void CloseVoiceNotes()
        {
            foreach (var note in _voicePlayers.ToList())
            {
                note.Pause();
                note.Player.Close();
            }
            _voicePlayers.Clear();
        }

        private bool TryAddVoiceNote(StackPanel bubbleStack, byte[] wav, DateTime timestamp)
        {
            var duration = AudioService.VoiceNoteRecorder.ReadDuration(wav);
            if (duration == null || !TryWriteTempFile(wav, ".wav", out string path)) return false;

            var player = new MediaPlayer();
            player.Open(new Uri(path));
            bool isPlaying = false;

            var btnPlayPause = new Button { Content = PlayGlyph, FontFamily = IconFont, Width = 28, Height = 28, Padding = new Thickness(0), Background = Paint("Brush.Accent"), Foreground = Brushes.White, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            var timeline = new Slider { Width = 72, Height = 18, Minimum = 0, Maximum = Math.Max(0.1, duration.Value.TotalSeconds), IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            var lblTime = new TextBlock { Text = $"{duration.Value:m\\:ss}", MinWidth = 26, Foreground = new SolidColorBrush(Color.FromRgb(161, 161, 170)), FontSize = 10, VerticalAlignment = VerticalAlignment.Center };

            bool updating = false;
            var progress = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            progress.Tick += (_, _) =>
            {
                updating = true;
                timeline.Value = player.Position.TotalSeconds;
                updating = false;
                lblTime.Text = $"{player.Position:m\\:ss}";
            };

            void Pause()
            {
                if (!isPlaying) return;
                player.Pause();
                progress.Stop();
                isPlaying = false;
                btnPlayPause.Content = PlayGlyph;
            }

            btnPlayPause.Click += (_, _) =>
            {
                if (isPlaying)
                {
                    Pause();
                    return;
                }
                PauseVoiceNotes();
                player.Play();
                progress.Start();
                isPlaying = true;
                btnPlayPause.Content = PauseGlyph;
            };

            timeline.ValueChanged += (_, args) =>
            {
                if (updating) return;
                player.Position = TimeSpan.FromSeconds(args.NewValue);
                lblTime.Text = $"{player.Position:m\\:ss}";
            };

            player.MediaEnded += (_, _) =>
            {
                Pause();
                player.Stop();
                updating = true;
                timeline.Value = 0;
                updating = false;
                lblTime.Text = $"{duration.Value:m\\:ss}";
            };

            _voicePlayers.Add((player, Pause));
            Action release = () =>
            {
                Pause();
                player.Close();
                _voicePlayers.RemoveAll(v => v.Player == player);
                ReleaseTempFile(path);
            };

            var controls = new StackPanel { Orientation = Orientation.Horizontal };
            controls.Children.Add(new TextBlock { Text = "\uE720", FontFamily = IconFont, Foreground = new SolidColorBrush(Color.FromRgb(161, 161, 170)), FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) });
            controls.Children.Add(btnPlayPause);
            controls.Children.Add(timeline);
            controls.Children.Add(lblTime);

            var dock = new Border
            {
                Background = Paint("Brush.Field"),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(6, 5, 6, 5),
                Child = controls,
                Tag = release
            };
            AttachSaveContextMenu(dock, wav, $"cindra_{timestamp:HHmmss}.wav", $"{T("filter.wav")}|*.wav|{T("filter.all")}|*.*");
            bubbleStack.Children.Add(dock);
            return true;
        }
    }
}
