using static Cindra.Core.Localizer;
using Cindra.Media;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Cindra
{
    public partial class MainWindow
    {
        private void BtnTogglePreview_Changed(object sender, RoutedEventArgs e)
        {
            _hideLocalPreview = BtnTogglePreview.IsChecked == true;
            UpdatePreviewButtonText();
            FitDockLater();

            if (_client != null && _hideLocalPreview)
                RemoveScreenTile(_client.ClientId);
        }

        private void UpdatePreviewButtonText()
        {
            BtnTogglePreview.Content = T(_hideLocalPreview ? "preview.show" : "preview.hide");
        }

        private void UpdateScreenTile(byte senderId, byte[] sourceArray, int width, int height, int captureTime)
        {
            int byteCount = width * height * 4;
            if (sourceArray == null || byteCount <= 0 || sourceArray.Length < byteCount) return;

            var queue = _frameQueues.GetOrAdd(senderId, _ => new FrameQueue());
            queue.Push(sourceArray, width, height, captureTime);

            if (!(_screenTiles.TryGetValue(senderId, out var tile) && IsSelfDriven(tile, queue)))
                StartPresenting();
        }

        private static bool IsSelfDriven(ScreenTile tile, FrameQueue queue) => tile.Surface is { Active: true } surface && surface.Queue == queue;

        private void StartPresenting()
        {
            if (Interlocked.Exchange(ref _presenting, 1) == 0)
                Dispatcher.BeginInvoke(() => CompositionTarget.Rendering += PresentFrames);
        }

        private void PresentFrames(object? sender, EventArgs e)
        {
            var time = ((RenderingEventArgs)e).RenderingTime;
            if (time == _presentedAt) return;
            double tick = Math.Clamp((time - _presentedAt).TotalMilliseconds, 4, 20);
            _presentedAt = time;

            bool presented = false, needed = false;
            foreach (var (senderId, queue) in _frameQueues)
            {
                if (_screenTiles.TryGetValue(senderId, out var own) && IsSelfDriven(own, queue)) continue;
                needed = true;

                if (queue.TryTake(time.TotalMilliseconds, tick, out var frame))
                {
                    try
                    {
                        ShowFrame(senderId, frame.Pixels, frame.Width, frame.Height);
                        if (_screenTiles.TryGetValue(senderId, out var shown))
                            queue.DisplayWidth = (int)(shown.ImageControl.ActualWidth * VisualTreeHelper.GetDpi(shown.ImageControl).DpiScaleX);                        presented = true;
                    }
                    catch (Exception ex)
                    {
                        Trace.TraceWarning($"[MainWindow] Screen tile update failed: {ex.Message}");
                    }
                    finally
                    {
                        queue.Return(frame.Pixels);
                    }
                }
                else if (_screenTiles.TryGetValue(senderId, out var idle) && idle.Bitmap != null)
                {
                    idle.Bitmap.Lock();
                    idle.Bitmap.AddDirtyRect(new Int32Rect(0, 0, 1, 1));
                    idle.Bitmap.Unlock();
                }
            }

            if (!presented && (_screenTiles.IsEmpty || !needed))
            {
                CompositionTarget.Rendering -= PresentFrames;
                Interlocked.Exchange(ref _presenting, 0);
            }
        }

        private void ShowFrame(byte senderId, byte[] pixels, int width, int height)
        {
            bool isLocal = _client != null && senderId == _client.ClientId;
            if (isLocal && (!_screenCapture.IsCapturing || _hideLocalPreview)) return;
            if (!isLocal && (_client == null || !_client.ConnectedUsers.ContainsKey(senderId))) return;
            if (!isLocal && (_screenReceiver.IsStreamStopped(senderId) || _hiddenStreams.Contains(senderId))) return;

            bool isNewTile = false;
            var activeTile = _screenTiles.GetOrAdd(senderId, id =>
            {
                isNewTile = true;
                return CreateScreenTile(id);
            });

            if (isNewTile)
            {
                RefreshStageLayout();
                if (!isLocal) NotifyStreamStarted(senderId);
            }

            DrawBitmap(activeTile, pixels, width, height);
            AttachSurface(senderId, activeTile, width, height);
        }

        private static void DrawBitmap(ScreenTile tile, byte[] pixels, int width, int height)
        {
            if (tile.Bitmap == null || tile.Bitmap.PixelWidth != width || tile.Bitmap.PixelHeight != height)
            {
                tile.Bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
                tile.ImageControl.Source = tile.Bitmap;
            }

            tile.Bitmap.Lock();
            try
            {
                Marshal.Copy(pixels, 0, tile.Bitmap.BackBuffer, width * height * 4);
                tile.Bitmap.AddDirtyRect(new Int32Rect(0, 0, width, height));
            }
            finally
            {
                tile.Bitmap.Unlock();
            }
        }

        private bool VideoCovered => ImageLightboxOverlay.Visibility == Visibility.Visible || StreamSettingsOverlay.Visibility == Visibility.Visible
            || UserSettingsOverlay.Visibility == Visibility.Visible || _openDialogs > 0;

        private void AttachSurface(byte senderId, ScreenTile tile, int width, int height)
        {
            if (_nativeVideoFailed || !_frameQueues.TryGetValue(senderId, out var queue)) return;
            if (tile.Surface?.Queue == queue)
            {
                if (!VideoCovered || tile.Pip != null) ShowSurface(tile);
                return;
            }

            DetachSurface(tile);
            if (VideoCovered && tile.Pip == null) return;
            var backdrop = tile.Pip?.Background == Brushes.Black ? Colors.Black : ((SolidColorBrush)Paint("Brush.Surface")).Color;
            var surface = new VideoSurface(queue, width, height, backdrop);
            surface.Failed += () =>
            {
                _nativeVideoFailed = true;
                foreach (var each in _screenTiles.Values) DetachSurface(each);
                StartPresenting();
            };
            tile.Surface = surface;
            tile.VideoArea.Children.Add(surface);
            ShowSurface(tile);
        }

        private static void ShowSurface(ScreenTile tile)
        {
            if (tile.Surface == null || tile.Surface.Active) return;
            tile.ImageControl.Visibility = Visibility.Hidden;
            tile.Surface.Active = true;
        }

        private static void DetachSurface(ScreenTile tile)
        {
            if (tile.Surface is not { } surface) return;
            surface.Active = false;
            tile.Surface = null;
            tile.ImageControl.Visibility = Visibility.Visible;
            tile.VideoArea.Children.Remove(surface);
            surface.Dispose();
        }

        private void UpdateVideoSurfaces()
        {
            bool covered = VideoCovered;
            foreach (var tile in _screenTiles.Values)
            {
                if (tile.Surface is not { } surface) continue;
                if (!covered || tile.Pip != null)
                {
                    ShowSurface(tile);
                }
                else if (surface.Active)
                {
                    surface.Active = false;
                    if (surface.TryGetLast(out var pixels, out int width, out int height)) DrawBitmap(tile, pixels, width, height);
                    tile.ImageControl.Visibility = Visibility.Visible;
                }
            }
            if (covered && !_screenTiles.IsEmpty) StartPresenting();
        }

        private ScreenTile CreateScreenTile(byte senderId)
        {
            var img = new Image { Stretch = Stretch.Uniform };
            var label = new TextBlock
            {
                Text = GetUserDisplayName(senderId),
                Foreground = Brushes.White,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold
            };

            var badge = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(215, 9, 9, 11)),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8, 3, 8, 3),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 4, 6, 4),
                Child = label
            };

            var videoArea = new Grid { Margin = new Thickness(3, 3, 3, 0) };
            videoArea.Children.Add(img);

            var innerGrid = new Grid();
            innerGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            innerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            innerGrid.Children.Add(videoArea);

            var tile = new ScreenTile { SenderId = senderId, ImageControl = img, NameLabel = label, VideoArea = videoArea, Home = innerGrid };

            var footer = new Grid();
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            label.TextTrimming = TextTrimming.CharacterEllipsis;
            footer.Children.Add(badge);
            Grid.SetRow(footer, 1);
            innerGrid.Children.Add(footer);

            if (_client == null || senderId != _client.ClientId)
            {
                var pip = CreatePipButton(open: true);
                pip.Click += (_, eArgs) =>
                {
                    eArgs.Handled = true;
                    if (tile.Pip == null) OpenPip(tile);
                    else tile.Pip.Close();
                };
                var full = CreateFullscreenButton(enter: true);
                full.Click += (_, eArgs) =>
                {
                    eArgs.Handled = true;
                    OpenFullscreen(tile);
                };
                var controls = CreateStreamControls(tile, innerGrid, pip, full, CreateHideButton(senderId));
                Grid.SetColumn(controls, 1);
                footer.Children.Add(controls);
            }

            var container = new Border
            {
                Background = Paint("Brush.Surface"),
                BorderBrush = Paint("Brush.Stroke"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Margin = new Thickness(4),
                Cursor = Cursors.Hand,
                Child = innerGrid
            };

            container.MouseLeftButtonDown += (_, _) =>
            {
                _spotlightSenderId = _spotlightSenderId == senderId ? null : senderId;
                RefreshStageLayout();
            };

            tile.Container = container;
            return tile;
        }

        private void RemoveScreenTile(byte senderId)
        {
            _screenReceiver.RemoveStream(senderId);
            _frameQueues.TryRemove(senderId, out _);

            Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    if (_screenTiles.TryRemove(senderId, out var tile))
                    {
                        tile.Pip?.Close();
                        DetachSurface(tile);
                        GridScreens.Children.Remove(tile.Container);
                        GridThumbnails.Children.Remove(tile.Container);
                        if (_spotlightSenderId == senderId) _spotlightSenderId = null;
                        RefreshStageLayout();
                    }
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning($"[MainWindow] Screen tile removal failed: {ex.Message}");
                }
            });
        }
    }
}
