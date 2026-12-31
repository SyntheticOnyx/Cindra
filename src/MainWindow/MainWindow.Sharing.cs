using static Cindra.Core.Localizer;
using Cindra.Media;
using Cindra.Network;
using System.Windows;
using System.Windows.Controls;

namespace Cindra
{
    public partial class MainWindow
    {
        private void UpdateShareButtonText()
        {
            bool active = BtnShareScreen.IsChecked == true;
            BtnShareScreen.Content = T(active ? "share.on" : "share.off");
            BtnPauseStream.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            if (!active) SetStreamPaused(false);
            else BtnPauseStream.Content = T(_screenCapture.Paused ? "share.resume" : "share.pause");
            FitDockLater();
        }

        private void BtnPauseStream_Click(object sender, RoutedEventArgs e) => SetStreamPaused(BtnPauseStream.IsChecked == true);

        private void SetStreamPaused(bool paused)
        {
            _screenCapture.Paused = paused;
            _systemAudioCapture.Muted = paused;
            _screenCapture.Rate.RequestRefresh();
            BtnPauseStream.IsChecked = paused;
            BtnPauseStream.Content = T(paused ? "share.resume" : "share.pause");
        }

        private async void BtnShareScreen_Click(object sender, RoutedEventArgs e)
        {
            if (_screenCapture.IsCapturing)
            {
                BtnShareScreen.IsChecked = false;
                BtnStreamSettings.Visibility = Visibility.Collapsed;
                UpdateShareButtonText();

                await _screenCapture.StopAsync();
                await _systemAudioCapture.StopAsync();
                UpdateWatchers();
                if (_client != null)
                {
                    RemoveScreenTile(_client.ClientId);
                    await _client.NotifyScreenStoppedAsync();
                }
                return;
            }

            BtnShareScreen.IsChecked = false;
            UpdateShareButtonText();

            if (_client == null || !_client.IsConnected)
            {
                AppDialog.Show(this, DialogKind.Info, T("error.joinFirst"));
                return;
            }

            OpenStreamSettingsModal(isAlreadyLive: false);
        }

        private void BtnStreamSettings_Click(object sender, RoutedEventArgs e)
        {
            if (!_screenCapture.IsCapturing) return;
            OpenStreamSettingsModal(isAlreadyLive: true);
        }

        private void OpenStreamSettingsModal(bool isAlreadyLive)
        {
            BtnConfirmStreamModal.Content = T(isAlreadyLive ? "stream.apply" : "stream.goLive");

            if (isAlreadyLive && _screenCapture.SourceType == CaptureSourceType.Window)
            {
                var tab = ScreenCaptureService.IsFullscreen(_screenCapture.TargetWindowHandle) ? TabSourceApp : TabSourceWindow;
                tab.IsChecked = true;
            }

            PopulateCaptureSourcesList();
            StreamSettingsOverlay.Visibility = Visibility.Visible;
        }

        private void StreamSourceTab_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded) return;
            PopulateCaptureSourcesList();
        }

        private void BtnRefreshSources_Click(object sender, RoutedEventArgs e) => PopulateCaptureSourcesList();

        private void PopulateCaptureSourcesList()
        {
            if (LstCaptureSources == null) return;

            List<CaptureSourceItem> items;
            if (TabSourceWindow.IsChecked == true)
                items = ScreenCaptureService.GetOpenWindows();
            else if (TabSourceApp.IsChecked == true)
                items = ScreenCaptureService.GetOpenApps();
            else
                items = ScreenCaptureService.GetAvailableScreens();

            items = items.OrderBy(item => item.IsMinimized).ToList();

            var previous = LstCaptureSources.SelectedItem as CaptureSourceItem;
            int selected = items.FindIndex(item => _screenCapture.IsCapturing
                ? item.IsSameSource(_screenCapture.SourceType, _screenCapture.TargetWindowHandle, _screenCapture.TargetMonitorHandle)
                : previous != null && item.IsSameSource(previous.Type, previous.WindowHandle, previous.MonitorHandle));

            LstCaptureSources.ItemsSource = items;
            LblNoFullscreen.Visibility = TabSourceApp.IsChecked == true && items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (items.Count > 0)
            {
                LstCaptureSources.SelectedIndex = Math.Max(0, selected);
                LstCaptureSources.ScrollIntoView(LstCaptureSources.SelectedItem);
            }
            LoadPreviews(items, TabSourceApp.IsChecked == true);
        }

        private CancellationTokenSource? _previewsCts;

        private void LoadPreviews(List<CaptureSourceItem> items, bool friendlyNames)
        {
            _previewsCts?.Cancel();
            var cts = _previewsCts = new CancellationTokenSource();
            _ = Task.Run(() =>
            {
                try
                {
                    Parallel.ForEach(items, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cts.Token },
                        item => SourcePreview.Load(item, friendlyNames));
                }
                catch (OperationCanceledException) { }
            });
        }

        private void BtnCancelStreamModal_Click(object sender, RoutedEventArgs e) =>
            StreamSettingsOverlay.Visibility = Visibility.Collapsed;

        private async void BtnConfirmStreamModal_Click(object sender, RoutedEventArgs e)
        {
            if (_client == null || !_client.IsConnected)
            {
                StreamSettingsOverlay.Visibility = Visibility.Collapsed;
                return;
            }

            if (LstCaptureSources.SelectedItem is not CaptureSourceItem selectedSource)
            {
                AppDialog.Show(this, DialogKind.Warning, T("error.selectSource"));
                return;
            }

            ApplySelectedQuality(CmbModalResolution.SelectedIndex);
            SaveCurrentConfig();
            _screenCapture.Rate.LimitMbps = _config.UploadLimitMbps;
            UpdateStreamViewers(_client);

            _screenCapture.SenderId = _client.ClientId;
            _screenCapture.SourceType = selectedSource.Type;
            _screenCapture.MonitorIndex = selectedSource.MonitorIndex;
            _screenCapture.TargetWindowHandle = selectedSource.WindowHandle;
            _screenCapture.TargetMonitorHandle = selectedSource.MonitorHandle;

            StreamSettingsOverlay.Visibility = Visibility.Collapsed;

            if (_screenCapture.IsCapturing)
            {
                await _screenCapture.StopAsync();
                await _systemAudioCapture.StopAsync();
            }

            if (_client == null || !_client.IsConnected) return;

            bool withAudio = ChkStreamAudio.IsChecked == true;

            uint audioProcess = 0;
            if (withAudio && selectedSource.Type == CaptureSourceType.Window)
            {
                audioProcess = SystemAudioCaptureService.GetWindowAudioProcess(selectedSource.WindowHandle);
                if (audioProcess == 0)
                {
                    withAudio = false;
                    AddSystemText("The sound of this window cannot be captured on its own. Sharing without sound.");
                }
            }

            _screenCapture.Rate.WithAudio = withAudio;
            _screenCapture.Start();

            if (withAudio)
            {
                _systemAudioCapture.SenderId = _client.ClientId;
                _systemAudioCapture.Start(audioProcess);
            }

            BtnShareScreen.IsChecked = true;
            BtnStreamSettings.Visibility = Visibility.Visible;
            UpdateShareButtonText();
            UpdateWatchers();
        }

        private int SelectedUploadLimitMbps() =>
            CmbModalUpload.SelectedItem is ComboBoxItem item && int.TryParse(item.Tag as string, out int mbps) ? mbps : 10;

        private void UpdateStreamViewers(RoomClient client)
        {
            _screenCapture.Rate.Viewers = client.ConnectedUsers.Keys.Count(id =>
                id != client.ClientId && id != RoomServer.HostClientId && !_hiddenViewers.Contains(id));
        }

        private void ApplySelectedQuality(int index)
        {
            switch (index)
            {
                case 0: _screenCapture.TargetWidth = 854; _screenCapture.TargetHeight = 480; _screenCapture.TargetFps = 60; _screenCapture.JpegQuality = 55L; break;
                case 1: _screenCapture.TargetWidth = 1280; _screenCapture.TargetHeight = 720; _screenCapture.TargetFps = 30; _screenCapture.JpegQuality = 55L; break;
                case 2: _screenCapture.TargetWidth = 1280; _screenCapture.TargetHeight = 720; _screenCapture.TargetFps = 60; _screenCapture.JpegQuality = 45L; break;
                case 3: _screenCapture.TargetWidth = 1600; _screenCapture.TargetHeight = 900; _screenCapture.TargetFps = 30; _screenCapture.JpegQuality = 50L; break;
                case 4: _screenCapture.TargetWidth = 1600; _screenCapture.TargetHeight = 900; _screenCapture.TargetFps = 60; _screenCapture.JpegQuality = 40L; break;
                case 5: _screenCapture.TargetWidth = 1920; _screenCapture.TargetHeight = 1080; _screenCapture.TargetFps = 30; _screenCapture.JpegQuality = 45L; break;
                case 6: _screenCapture.TargetWidth = 1920; _screenCapture.TargetHeight = 1080; _screenCapture.TargetFps = 60; _screenCapture.JpegQuality = 35L; break;
            }
        }
    }
}
