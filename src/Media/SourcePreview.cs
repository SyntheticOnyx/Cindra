using Cindra.Core;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DrawingFormat = System.Drawing.Imaging.PixelFormat;

namespace Cindra.Media
{
    public partial class CaptureSourceItem : INotifyPropertyChanged
    {
        private string? _displayName;
        private ImageSource? _thumbnail, _icon;
        private string _note = string.Empty;

        public string DisplayName { get => _displayName ?? Title; set => Set(ref _displayName, value); }
        public ImageSource? Thumbnail { get => _thumbnail; set => Set(ref _thumbnail, value); }
        public ImageSource? Icon { get => _icon; set => Set(ref _icon, value); }
        public string Note { get => _note; set => Set(ref _note, value); }

        public bool IsMinimized => Type == CaptureSourceType.Window && SourcePreview.IsIconic(WindowHandle);

        public bool IsSameSource(CaptureSourceType type, IntPtr window, IntPtr monitor) =>
            Type == type && (type == CaptureSourceType.Window ? WindowHandle == window
                             : type == CaptureSourceType.Monitor ? MonitorHandle == monitor : true);

        public event PropertyChangedEventHandler? PropertyChanged;

        private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }

    internal static class SourcePreview
    {
        private const int MaxWidth = 440, MaxHeight = 248;

        public static void Load(CaptureSourceItem item, bool friendlyName)
        {
            try
            {
                if (item.Type == CaptureSourceType.Window)
                {
                    string? path = ExecutablePath(item.WindowHandle);
                    item.Icon = LoadIcon(item.WindowHandle, path);
                    if (friendlyName && path != null)
                    {
                        string? description = FileVersionInfo.GetVersionInfo(path).FileDescription;
                        if (!string.IsNullOrWhiteSpace(description))
                        {
                            string title = WindowTitle(item.WindowHandle);
                            bool shorter = title.Length > 0 && description.StartsWith(title, StringComparison.OrdinalIgnoreCase);
                            item.DisplayName = shorter ? title : description;
                        }
                    }

                    if (IsIconic(item.WindowHandle))
                    {
                        item.Note = Localizer.T("source.minimized");
                        return;
                    }
                    item.Thumbnail = CaptureWindow(item.WindowHandle);
                }
                else
                {
                    item.Thumbnail = CaptureScreen(item.Bounds);
                }
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"[SourcePreview] {item.Title}: {ex.Message}");
            }

            if (item.Thumbnail == null) item.Note = Localizer.T("source.noPreview");
        }

        private static ImageSource? CaptureScreen(Rectangle area)
        {
            if (area.Width <= 0 || area.Height <= 0) return null;
            using var bitmap = new Bitmap(area.Width, area.Height, DrawingFormat.Format32bppRgb);
            using (var g = Graphics.FromImage(bitmap))
                g.CopyFromScreen(area.Location, System.Drawing.Point.Empty, area.Size);
            return Shrink(bitmap, new Rectangle(0, 0, area.Width, area.Height));
        }

        private static ImageSource? CaptureWindow(IntPtr window)
        {
            if (IsHungAppWindow(window) || !GetWindowRect(window, out var rect)) return null;
            int width = rect.Right - rect.Left, height = rect.Bottom - rect.Top;
            if (width <= 16 || height <= 16) return null;

            using var bitmap = new Bitmap(width, height, DrawingFormat.Format32bppRgb);
            using (var g = Graphics.FromImage(bitmap))
            {
                IntPtr hdc = g.GetHdc();
                bool printed;
                try { printed = PrintWindow(window, hdc, 2); }
                finally { g.ReleaseHdc(hdc); }
                if (!printed) return null;
            }

            var visible = new Rectangle(0, 0, width, height);
            if (DwmGetWindowAttribute(window, 9, out var frame, Marshal.SizeOf<NativeRect>()) == 0)
            {
                var crop = Rectangle.Intersect(visible, Rectangle.FromLTRB(
                    frame.Left - rect.Left, frame.Top - rect.Top, frame.Right - rect.Left, frame.Bottom - rect.Top));
                if (crop.Width > 16 && crop.Height > 16) visible = crop;
            }
            return Shrink(bitmap, visible);
        }

        private static ImageSource? Shrink(Bitmap source, Rectangle area)
        {
            double scale = Math.Min(1, Math.Min((double)MaxWidth / area.Width, (double)MaxHeight / area.Height));
            int width = Math.Max(1, (int)(area.Width * scale));
            int height = Math.Max(1, (int)(area.Height * scale));

            using var small = new Bitmap(width, height, DrawingFormat.Format32bppRgb);
            using (var g = Graphics.FromImage(small))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(source, new Rectangle(0, 0, width, height), area, GraphicsUnit.Pixel);
            }

            var data = small.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, DrawingFormat.Format32bppRgb);
            try
            {
                if (IsBlack(data)) return null;
                var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null,
                    data.Scan0, data.Stride * height, data.Stride);
                image.Freeze();
                return image;
            }
            finally { small.UnlockBits(data); }
        }

        private static unsafe bool IsBlack(BitmapData data)
        {
            for (int y = 0; y < data.Height; y++)
            {
                uint* row = (uint*)((byte*)data.Scan0 + y * data.Stride);
                for (int x = 0; x < data.Width; x++)
                    if ((row[x] & 0x00FFFFFF) != 0) return false;
            }
            return true;
        }

        private static string WindowTitle(IntPtr window)
        {
            var text = new System.Text.StringBuilder(256);
            GetWindowText(window, text, text.Capacity);
            return text.ToString().Trim();
        }

        private static string? ExecutablePath(IntPtr window)
        {
            GetWindowThreadProcessId(window, out uint id);
            try
            {
                using var process = Process.GetProcessById((int)id);
                return process.MainModule?.FileName;
            }
            catch (Exception) { return null; }
        }

        private static ImageSource? LoadIcon(IntPtr window, string? path)
        {
            IntPtr handle = IntPtr.Zero;
            foreach (int size in new[] { 1, 2 })
            {
                if (SendMessageTimeout(window, 0x7F, (IntPtr)size, IntPtr.Zero, 2, 200, out handle) != IntPtr.Zero
                    && handle != IntPtr.Zero) break;
            }
            if (handle == IntPtr.Zero) handle = GetClassLongPtr(window, -14);
            if (handle != IntPtr.Zero) return FromIcon(handle);

            if (path == null) return null;
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
            return icon == null ? null : FromIcon(icon.Handle);
        }

        private static ImageSource FromIcon(IntPtr handle)
        {
            var image = Imaging.CreateBitmapSourceFromHIcon(handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);
        [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr window, IntPtr hdc, uint flags);
        [DllImport("user32.dll")] internal static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsHungAppWindow(IntPtr window);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr window, System.Text.StringBuilder text, int capacity);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
        [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
        private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam, IntPtr lParam,
                                                        uint flags, uint timeoutMs, out IntPtr result);
        [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")]
        private static extern IntPtr GetClassLongPtr(IntPtr window, int index);
        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out NativeRect value, int size);
    }
}
