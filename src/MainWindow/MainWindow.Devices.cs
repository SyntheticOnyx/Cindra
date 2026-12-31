using Cindra.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Cindra
{
    public partial class MainWindow
    {
        private string? _preferredInput, _preferredOutput;
        private bool _reloadingDevices;
        private int _deviceCheckTicks;

        private void WatchAudioDevices()
        {
            if (++_deviceCheckTicks < 20) return;
            _deviceCheckTicks = 0;

            var inputs = AudioService.GetInputDevices();
            var outputs = AudioService.GetOutputDevices();
            bool changed = !SameDevices(CmbInputDevice, inputs) || !SameDevices(CmbOutputDevice, outputs);
            bool lost = _audioService.ConsumeInputLost();
            if (!changed && !lost) return;

            if (changed)
            {
                _reloadingDevices = true;
                SelectDevice(CmbInputDevice, inputs, _preferredInput);
                SelectDevice(CmbOutputDevice, outputs, _preferredOutput);
                _reloadingDevices = false;
            }

            if (_client != null && _client.IsConnected) StartSelectedAudioDevices();
            else if (_audioService.TestingMic) OpenTestDevices();
        }

        private static bool SameDevices(ComboBox combo, List<AudioDeviceInfo> devices) =>
            combo.Items.Cast<AudioDeviceInfo>().Select(d => d.Name).SequenceEqual(devices.Select(d => d.Name));

        private static void SelectDevice(ComboBox combo, List<AudioDeviceInfo> devices, string? preferred)
        {
            combo.ItemsSource = devices;
            int index = devices.FindIndex(d => d.Name == preferred);
            combo.SelectedIndex = devices.Count == 0 ? -1 : Math.Max(0, index);
        }

        private void StartSelectedAudioDevices()
        {
            int inId = (CmbInputDevice.SelectedItem as AudioDeviceInfo)?.DeviceId ?? 0;
            int outId = (CmbOutputDevice.SelectedItem as AudioDeviceInfo)?.DeviceId ?? 0;
            _audioService.StartAudio(inId, outId);
            if (!_audioService.HasInput) AddSystemText("Could not open the microphone. Others cannot hear you.");
            if (!_audioService.HasOutput) AddSystemText("Could not open the audio output. You cannot hear the room.");
        }

        private void AudioDevice_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_reloadingDevices) return;

            _preferredInput = (CmbInputDevice.SelectedItem as AudioDeviceInfo)?.Name;
            _preferredOutput = (CmbOutputDevice.SelectedItem as AudioDeviceInfo)?.Name;

            if (_client != null && _client.IsConnected)
                StartSelectedAudioDevices();
            else if (_audioService.TestingMic)
                OpenTestDevices();
        }

        private void AudioDevice_MouseWheel(object sender, MouseWheelEventArgs e)
        {
            var combo = (ComboBox)sender;
            if (combo.IsDropDownOpen) return;
            e.Handled = true;
            ((UIElement)combo.Parent).RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
            {
                RoutedEvent = UIElement.MouseWheelEvent
            });
        }

        private void BtnMuteMic_Changed(object sender, RoutedEventArgs e)
        {
            _audioService.IsMicMuted = BtnMuteMic.IsChecked == true;
            if (IsLoaded) SaveCurrentConfig();
        }

        private void ChkEcho_Changed(object sender, RoutedEventArgs e)
        {
            _audioService.EchoCancellation = ChkEcho.IsChecked == true;
            if (IsLoaded) SaveCurrentConfig();
        }

        private void ChkNoiseFilter_Changed(object sender, RoutedEventArgs e)
        {
            _audioService.NoiseSuppression = ChkNoiseFilter.IsChecked == true;
            if (IsLoaded) SaveCurrentConfig();
        }

        private void BtnMuteAudio_Changed(object sender, RoutedEventArgs e)
        {
            _audioService.IsOutputMuted = BtnMuteAudio.IsChecked == true;
            if (IsLoaded) SaveCurrentConfig();
        }

        private void SldVoiceVol_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_audioService != null) _audioService.VoiceVolume = (float)e.NewValue;
        }

        private void SldStreamVol_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            _systemAudioCapture.Gain = (float)e.NewValue;
        }
    }
}
