using static Cindra.Core.Localizer;
using Cindra.Core;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;

namespace Cindra
{
    public partial class MainWindow
    {
        private const double MinWidthForVolumeSlider = 370;
        private const double PipCornerRadius = 8;

        private StackPanel CreateStreamControls(ScreenTile tile, FrameworkElement widthSource, params Button[] buttons)
        {
            byte senderId = tile.SenderId;

            var slider = new Slider
            {
                Width = 80,
                Minimum = 0,
                Maximum = 2,
                Value = _audioService.GetStreamUserVolume(senderId),
                IsMoveToPointEnabled = true,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };
            var mute = CreateTileButton();

            void Refresh()
            {
                bool muted = _audioService.MutedStreamUsers.Contains(senderId);
                double volume = _audioService.GetStreamUserVolume(senderId);
                mute.Content = muted || volume <= 0.01 ? MutedGlyph : SoundGlyph;
                mute.ToolTip = T("tile.muteTip", volume);
                slider.ToolTip = T("tile.volumeTip", volume);
                slider.Opacity = muted ? 0.4 : 1;
                if (Math.Abs(slider.Value - volume) > 0.001) slider.Value = volume;
            }

            slider.ValueChanged += (_, e) =>
            {
                if (Math.Abs(e.NewValue - _audioService.GetStreamUserVolume(senderId)) < 0.001) return;
                SetStreamVolume(senderId, e.NewValue);
                _audioService.MutedStreamUsers.Remove(senderId);
                RefreshStreamControls(tile);
            };
            mute.Click += (_, e) =>
            {
                e.Handled = true;
                if (!_audioService.MutedStreamUsers.Add(senderId))
                    _audioService.MutedStreamUsers.Remove(senderId);
                else
                    _audioService.FlushStreamAudio(senderId);
                if (_audioService.GetStreamUserVolume(senderId) <= 0.01) SetStreamVolume(senderId, 1);
                RefreshStreamControls(tile);
            };
            mute.MouseWheel += (_, e) =>
            {
                e.Handled = true;
                slider.Value += e.Delta > 0 ? 0.1 : -0.1;
            };

            var sliderHolder = new Border { Background = Brushes.Transparent, Child = slider };
            sliderHolder.MouseLeftButtonDown += (_, e) => e.Handled = true;
            widthSource.SizeChanged += (_, e) =>
                sliderHolder.Visibility = e.NewSize.Width >= MinWidthForVolumeSlider ? Visibility.Visible : Visibility.Collapsed;

            var panel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 4, 6, 4)
            };
            panel.Children.Add(sliderHolder);
            panel.Children.Add(mute);
            foreach (var button in buttons)
            {
                button.Margin = new Thickness(6, 0, 0, 0);
                panel.Children.Add(button);
            }

            tile.AudioViews.Add(Refresh);
            panel.Tag = (Action)(() => tile.AudioViews.Remove(Refresh));
            Refresh();
            return panel;
        }

        private static void RefreshStreamControls(ScreenTile tile)
        {
            foreach (var refresh in tile.AudioViews.ToList()) refresh();
        }

        private void SetStreamVolume(byte senderId, double volume)
        {
            volume = Math.Clamp(volume, 0, 2);
            _audioService.SetStreamUserVolume(senderId, (float)volume);
            if (_client != null && _client.ConnectedUsers.TryGetValue(senderId, out var name))
                _config.StreamVolumes[name] = Math.Round(volume, 2);
        }

        private void ApplySavedVolumes(IReadOnlyDictionary<byte, string> users)
        {
            foreach (var (id, name) in users)
            {
                _audioService.SetStreamUserVolume(id, _config.StreamVolumes.TryGetValue(name, out double volume) ? (float)volume : 1f);
                _audioService.SetVoiceUserVolume(id, _config.VoiceVolumes.TryGetValue(name, out double voice) ? (float)voice : 1f);
            }
        }

        private static Button CreateTileButton() => new()
        {
            Width = 32,
            Height = 28,
            Padding = new Thickness(0),
            FontFamily = IconFont,
            Background = Paint("Brush.Raised"),
            Foreground = Brushes.White,
            FontSize = 13
        };

        private Button CreatePipButton(bool open)
        {
            var button = CreateTileButton();
            var icon = new Canvas { Width = 15, Height = 12 };
            icon.Children.Add(new Rectangle { Width = 15, Height = 12, Stroke = Brushes.White, StrokeThickness = 1.3, RadiusX = 1.5, RadiusY = 1.5 });
            if (open)
            {
                var small = new Rectangle { Width = 7, Height = 5, Fill = Brushes.White };
                Canvas.SetLeft(small, 6);
                Canvas.SetTop(small, 5);
                icon.Children.Add(small);
            }
            else
            {
                icon.Children.Add(new Path { Data = Geometry.Parse("M 11,3 L 5,8 M 5,4 L 5,8 L 9,8"), Stroke = Brushes.White, StrokeThickness = 1.4 });
            }
            button.Content = icon;
            button.SetBinding(FrameworkElement.ToolTipProperty, Localizer.BindingFor(open ? "pip.open" : "pip.back"));
            return button;
        }

        private void OpenPip(ScreenTile tile)
        {
            if (tile.Pip != null) return;

            var root = CreateStreamWindowRoot();
            int open = _screenTiles.Values.Count(t => t.Pip != null);
            var area = SystemParameters.WorkArea;
            var window = new Window
            {
                Title = $"Cindra - {GetUserDisplayName(tile.SenderId)}",
                Width = 480,
                Height = 310,
                MinWidth = 260,
                MinHeight = 180,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.CanResize,
                Topmost = true,
                ShowInTaskbar = false,
                ShowActivated = false,
                Background = Paint("Brush.Window"),
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = area.Right - 496 - open * 30,
                Top = area.Bottom - 326 - open * 30,
                Content = new Border
                {
                    BorderBrush = Paint("Brush.StrokeStrong"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(PipCornerRadius),
                    Padding = new Thickness(3),
                    Background = Paint("Brush.Surface"),
                    Child = root
                }
            };
            WindowChrome.SetWindowChrome(window, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0) });
            window.SourceInitialized += (_, _) => RoundCorners(window);
            window.MouseLeftButtonDown += (_, _) =>
            {
                if (Mouse.LeftButton == MouseButtonState.Pressed) window.DragMove();
            };

            MoveStreamToWindow(tile, window, root, CreatePipButton(open: false), "pip.placeholder");
            window.Show();
            StartPresenting();
        }

        private static void RoundCorners(Window window)
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
            int round = 2;
            DwmSetWindowAttribute(new System.Windows.Interop.WindowInteropHelper(window).Handle, 33, ref round, sizeof(int));
        }

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        private void OpenFullscreen(ScreenTile tile)
        {
            tile.Pip?.Close();

            var center = PointToScreen(new Point(ActualWidth / 2, ActualHeight / 2));
            var source = PresentationSource.FromVisual(this);
            if (source?.CompositionTarget != null) center = source.CompositionTarget.TransformFromDevice.Transform(center);

            var root = CreateStreamWindowRoot();
            var window = new Window
            {
                Title = $"Cindra - {GetUserDisplayName(tile.SenderId)}",
                Width = 200,
                Height = 150,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                Background = Brushes.Black,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = center.X - 100,
                Top = center.Y - 75,
                Content = root
            };

            var bar = MoveStreamToWindow(tile, window, root, CreateFullscreenButton(enter: false), "tile.inFullscreen");
            HideBarWhenIdle(window, bar);
            window.Show();
            window.WindowState = WindowState.Maximized;
            StartPresenting();
        }

        private Grid CreateStreamWindowRoot()
        {
            var root = new Grid();
            System.Windows.Documents.TextElement.SetFontFamily(root, FontFamily);
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            return root;
        }

        private Grid MoveStreamToWindow(ScreenTile tile, Window window, Grid root, Button exit, string placeholderKey)
        {
            window.KeyDown += (_, e) => { if (e.Key == Key.Escape) window.Close(); };
            exit.Click += (_, e) => { e.Handled = true; window.Close(); };
            var controls = CreateStreamControls(tile, window, exit);

            var name = new TextBlock
            {
                Text = GetUserDisplayName(tile.SenderId),
                Foreground = Brushes.White,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(8, 0, 8, 0)
            };
            var bar = new Grid { Background = Paint("Brush.Surface") };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bar.Children.Add(name);
            Grid.SetColumn(controls, 1);
            bar.Children.Add(controls);
            Grid.SetRow(bar, 1);
            root.Children.Add(bar);

            FreezeFrame(tile);
            DetachSurface(tile);
            tile.Home.Children.Remove(tile.VideoArea);
            var placeholder = new TextBlock
            {
                Foreground = Paint("Brush.TextMuted"),
                FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            placeholder.SetBinding(TextBlock.TextProperty, Localizer.BindingFor(placeholderKey));
            tile.Home.Children.Add(placeholder);
            Grid.SetRow(tile.VideoArea, 0);
            root.Children.Add(tile.VideoArea);
            tile.Pip = window;

            window.Closed += (_, _) =>
            {
                (controls.Tag as Action)?.Invoke();
                FreezeFrame(tile);
                DetachSurface(tile);
                root.Children.Remove(tile.VideoArea);
                tile.Home.Children.Remove(placeholder);
                Grid.SetRow(tile.VideoArea, 0);
                tile.Home.Children.Add(tile.VideoArea);
                tile.Pip = null;
                StartPresenting();
            };

            return bar;
        }

        private static void HideBarWhenIdle(Window window, FrameworkElement bar)
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            GetCursorPos(out var last);
            long movedAt = Environment.TickCount64;
            timer.Tick += (_, _) =>
            {
                GetCursorPos(out var cursor);
                if (cursor.X != last.X || cursor.Y != last.Y)
                {
                    last = cursor;
                    movedAt = Environment.TickCount64;
                }
                bool show = Environment.TickCount64 - movedAt < 3000 || bar.IsMouseOver;
                bar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                window.Cursor = show ? null : Cursors.None;
            };
            window.Closed += (_, _) => timer.Stop();
            timer.Start();
        }

        private struct CursorPoint
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out CursorPoint point);

        private Button CreateFullscreenButton(bool enter)
        {
            var button = CreateTileButton();
            button.Content = enter ? "\uE740" : "\uE73F";
            button.FontFamily = new FontFamily("Segoe MDL2 Assets");
            button.SetBinding(FrameworkElement.ToolTipProperty, Localizer.BindingFor(enter ? "tile.fullscreen" : "tile.exitFullscreen"));
            return button;
        }

        private static void FreezeFrame(ScreenTile tile)
        {
            if (tile.Surface is not { Active: true } surface) return;
            surface.Active = false;
            if (surface.TryGetLast(out var pixels, out int width, out int height)) DrawBitmap(tile, pixels, width, height);
        }
    }
}
