using Cindra.Media;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace Cindra
{
    public partial class MainWindow
    {
        private DispatcherTimer? _lightboxTimer;
        private DispatcherTimer? _lightboxGifTimer;
        private Task<GifAnimation?>? _lightboxGif;
        private bool _isLightboxPlaying;
        private bool _isLightboxDragging;

        private void OpenLightboxVideo(string videoPath, double initialVolume)
        {
            ImgExpandedView.Visibility = Visibility.Collapsed;
            VidExpandedView.Visibility = Visibility.Visible;
            LightboxVideoControls.Visibility = Visibility.Visible;

            SldLightboxVolume.Value = initialVolume;
            VidExpandedView.Volume = initialVolume;
            VidExpandedView.Source = new Uri(videoPath);

            ImageLightboxOverlay.Visibility = Visibility.Visible;
            VidExpandedView.Play();
            _isLightboxPlaying = true;
            BtnLightboxPlayPause.Content = PauseGlyph;

            _lightboxTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            _lightboxTimer.Tick -= LightboxTimer_Tick;
            _lightboxTimer.Tick += LightboxTimer_Tick;
            _lightboxTimer.Start();
        }

        private void LightboxTimer_Tick(object? sender, EventArgs e)
        {
            if (!_isLightboxDragging && VidExpandedView.NaturalDuration.HasTimeSpan)
            {
                SldLightboxTimeline.Maximum = VidExpandedView.NaturalDuration.TimeSpan.TotalSeconds;
                SldLightboxTimeline.Value = VidExpandedView.Position.TotalSeconds;
                LblLightboxTime.Text = $"{VidExpandedView.Position:m\\:ss}";
            }
        }

        private void VidExpandedView_MediaOpened(object sender, RoutedEventArgs e)
        {
            if (VidExpandedView.NaturalDuration.HasTimeSpan)
                SldLightboxTimeline.Maximum = VidExpandedView.NaturalDuration.TimeSpan.TotalSeconds;
        }

        private void VidExpandedView_MediaEnded(object sender, RoutedEventArgs e)
        {
            VidExpandedView.Stop();
            VidExpandedView.Position = TimeSpan.Zero;
            _isLightboxPlaying = false;
            BtnLightboxPlayPause.Content = PlayGlyph;
            SldLightboxTimeline.Value = 0;
            LblLightboxTime.Text = "0:00";
        }

        private void LightboxControls_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => e.Handled = true;

        private void BtnLightboxPlayPause_Click(object sender, RoutedEventArgs e)
        {
            if (_isLightboxPlaying)
            {
                VidExpandedView.Pause();
                _isLightboxPlaying = false;
                BtnLightboxPlayPause.Content = PlayGlyph;
            }
            else
            {
                VidExpandedView.Play();
                _isLightboxPlaying = true;
                BtnLightboxPlayPause.Content = PauseGlyph;
            }
        }

        private void BtnLightboxStop_Click(object sender, RoutedEventArgs e) => VidExpandedView_MediaEnded(sender, e);

        private void SldLightboxTimeline_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e) => _isLightboxDragging = true;

        private void SldLightboxTimeline_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            VidExpandedView.Position = TimeSpan.FromSeconds(SldLightboxTimeline.Value);
            LblLightboxTime.Text = $"{VidExpandedView.Position:m\\:ss}";
            _isLightboxDragging = false;
        }

        private async void PlayLightboxGif(Task<GifAnimation?> animation)
        {
            _lightboxGifTimer?.Stop();
            _lightboxGif = animation;

            var gif = await animation.ConfigureAwait(false);
            if (gif == null) return;

            _ = Dispatcher.BeginInvoke(() =>
            {
                if (_lightboxGif != animation) return;

                ImgExpandedView.Source = gif.Frames[0];
                _lightboxGifTimer = gif.CreateTimer(ImgExpandedView);
                _lightboxGifTimer.Start();
            });
        }

        private void BtnCloseLightbox_Click(object sender, RoutedEventArgs e) => CloseLightbox();

        private void ImageLightboxOverlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => CloseLightbox();

        private void CloseLightbox()
        {
            _lightboxGifTimer?.Stop();
            _lightboxGifTimer = null;
            _lightboxGif = null;
            _lightboxTimer?.Stop();
            ImgExpandedView.ContextMenu = null;
            _isLightboxPlaying = false;
            LightboxVideoControls.Visibility = Visibility.Collapsed;

            VidExpandedView.Stop();
            VidExpandedView.Close();
            VidExpandedView.Source = null;
            VidExpandedView.Visibility = Visibility.Collapsed;

            ImgExpandedView.Source = null;
            ImgExpandedView.Visibility = Visibility.Collapsed;

            ImageLightboxOverlay.Visibility = Visibility.Collapsed;
        }

        private double _lightboxSavedVol = 1.0;

        private void BtnLightboxMute_Click(object sender, RoutedEventArgs e)
        {
            if (SldLightboxVolume.Value > 0.01)
            {
                _lightboxSavedVol = SldLightboxVolume.Value;
                SldLightboxVolume.Value = 0;
            }
            else
            {
                SldLightboxVolume.Value = _lightboxSavedVol > 0.05 ? _lightboxSavedVol : 1.0;
            }
        }

        private void SldLightboxTimeline_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_isLightboxDragging || Mouse.LeftButton == MouseButtonState.Pressed)
            {
                VidExpandedView.Position = TimeSpan.FromSeconds(e.NewValue);
                LblLightboxTime.Text = $"{VidExpandedView.Position:m\\:ss}";
            }
        }

        private void SldLightboxVolume_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (VidExpandedView != null) VidExpandedView.Volume = e.NewValue;
            if (BtnLightboxMute != null) BtnLightboxMute.Content = e.NewValue <= 0.01 ? "\uE74F" : "\uE767";
        }
    }
}
