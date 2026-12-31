using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Cindra
{
    public sealed class SpeakerOverlay : Window
    {
        private const int ExtendedStyle = -20;
        private const long Transparent = 0x20;
        private const long ToolWindow = 0x80;
        private const long NoActivate = 0x08000000;
        private const double EdgeGap = 12;

        private readonly StackPanel _rows = new();
        private string _shown = "";

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        private static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);

        public SpeakerOverlay()
        {
            Title = "Cindra overlay";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            SizeToContent = SizeToContent.WidthAndHeight;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            Focusable = false;
            IsHitTestVisible = false;
            FontFamily = (FontFamily)Application.Current.FindResource("Font.Text");
            Left = SystemParameters.WorkArea.Left + EdgeGap;
            Top = SystemParameters.WorkArea.Top + EdgeGap;
            Content = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xD0, 0x18, 0x18, 0x1B)),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10, 4, 12, 4),
                Child = _rows
            };
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            var handle = new WindowInteropHelper(this).Handle;
            long style = GetWindowLongPtr(handle, ExtendedStyle).ToInt64();
            SetWindowLongPtr(handle, ExtendedStyle, new IntPtr(style | Transparent | ToolWindow | NoActivate));
        }

        public void Update(IReadOnlyList<string> names)
        {
            if (names.Count == 0)
            {
                if (IsVisible) Hide();
                return;
            }

            string key = string.Join("\n", names);
            if (key != _shown)
            {
                _shown = key;
                _rows.Children.Clear();
                foreach (var name in names) _rows.Children.Add(Row(name));
            }

            if (!IsVisible) Show();
        }

        private static UIElement Row(string name)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Height = 22 };
            row.Children.Add(new Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = new SolidColorBrush(Color.FromRgb(34, 197, 94)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            });
            row.Children.Add(new TextBlock
            {
                Text = name,
                FontSize = 12,
                Foreground = Brushes.White,
                VerticalAlignment = VerticalAlignment.Center,
                MaxWidth = 180,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            return row;
        }
    }
}
