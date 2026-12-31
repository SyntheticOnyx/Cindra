using Cindra.Media;
using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using static Cindra.Core.Localizer;

namespace Cindra
{
    public partial class MainWindow
    {
        private const double MeterFloor = 10;
        private const double MeterCeiling = 3000;
        private const double MeterFall = 4;
        private const double ThumbRadius = 6;

        private DispatcherTimer? _meterTimer;
        private bool _micTestOwnsDevices;
        private double _meterPosition;

        private static double ToMeterPosition(int loudness) => loudness <= MeterFloor
            ? 0
            : Math.Min(100, 100 * Math.Log(loudness / MeterFloor) / Math.Log(MeterCeiling / MeterFloor));

        private static int ToLoudness(double position) => position <= 0
            ? 0
            : (int)Math.Round(MeterFloor * Math.Pow(MeterCeiling / MeterFloor, position / 100));

        private void SldMicThreshold_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) =>
            _audioService.VoiceThreshold = ToLoudness(e.NewValue);

        private void BtnTestMic_Click(object sender, RoutedEventArgs e)
        {
            if (_audioService.TestingMic) StopMicTest();
            else StartMicTest();
        }

        private void StartMicTest()
        {
            if (_client == null || !_client.IsConnected)
            {
                OpenTestDevices();
                _micTestOwnsDevices = true;
            }

            if (!_audioService.HasInput)
            {
                CloseTestDevices();
                ShowError(T("settings.micFailed"));
                return;
            }

            _audioService.TestingMic = true;
            _meterPosition = 0;
            if (_meterTimer == null)
            {
                _meterTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
                _meterTimer.Tick += (_, _) => UpdateMeter();
            }
            _meterTimer.Start();
            UpdateMicTestButton();
        }

        private void StopMicTest()
        {
            if (!_audioService.TestingMic) return;

            _audioService.TestingMic = false;
            _meterTimer?.Stop();
            CloseTestDevices();
            MicMeterFill.Width = 0;
            UpdateMicTestButton();
        }

        private void OpenTestDevices() => _audioService.StartAudio(
            (CmbInputDevice.SelectedItem as AudioDeviceInfo)?.DeviceId ?? 0,
            (CmbOutputDevice.SelectedItem as AudioDeviceInfo)?.DeviceId ?? 0);

        private void CloseTestDevices()
        {
            if (_micTestOwnsDevices && (_client == null || !_client.IsConnected)) _ = _audioService.StopAudioAsync();
            _micTestOwnsDevices = false;
        }

        private void UpdateMeter()
        {
            int level = _audioService.TestLevel;
            _meterPosition = Math.Max(ToMeterPosition(level), _meterPosition - MeterFall);
            MicMeterFill.Width = _meterPosition <= 0
                ? 0
                : ThumbRadius + Math.Max(0, MicMeterTrack.ActualWidth - 2 * ThumbRadius) * _meterPosition / 100;
            MicMeterFill.Background = level >= _audioService.VoiceThreshold
                ? new SolidColorBrush(Color.FromRgb(34, 197, 94))
                : (Brush)FindResource("Brush.TextMuted");
        }

        private void UpdateMicTestButton() =>
            BtnTestMic.Content = T(_audioService.TestingMic ? "settings.micStop" : "settings.micTest");
    }
}
