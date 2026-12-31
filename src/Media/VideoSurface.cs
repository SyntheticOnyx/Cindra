using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Cindra.Media
{
    internal sealed unsafe class VideoSurface : HwndHost
    {
        private const int WsChild = 0x40000000, WsVisible = 0x10000000, WsClipSiblings = 0x04000000, SsBlackRect = 0x04;
        private const int FormatBgra = 87, UsageRenderTarget = 0x20, SwapFlipDiscard = 4, DriverHardware = 1, SdkVersion = 7;
        private const int WmPaint = 0x000F, WmEraseBackground = 0x0014;

        private readonly object _gate = new();
        private IntPtr _window;
        private Thread? _thread;
        private volatile bool _stop;
        private volatile bool _active;
        private (byte[] Pixels, int Width, int Height, int Time) _last;
        private double _aspect;
        private readonly int _backdrop;

        public FrameQueue Queue { get; }

        public event Action? Failed;

        public VideoSurface(FrameQueue queue, int width, int height, Color backdrop)
        {
            Queue = queue;
            _backdrop = backdrop.R | backdrop.G << 8 | backdrop.B << 16;
            _aspect = (double)width / height;
            HorizontalAlignment = HorizontalAlignment.Center;
            VerticalAlignment = VerticalAlignment.Center;
            SizeChanged += (_, _) => Queue.DisplayWidth = (int)(ActualWidth * VisualTreeHelper.GetDpi(this).DpiScaleX);
        }

        public bool Active
        {
            get => _active;
            set
            {
                lock (_gate)
                {
                    if (_active == value) return;
                    Queue.Reschedule();
                    _active = value;
                }
                Visibility = value ? Visibility.Visible : Visibility.Hidden;
            }
        }

        public bool TryGetLast(out byte[] pixels, out int width, out int height)
        {
            lock (_gate)
            {
                (pixels, width, height) = (_last.Pixels, _last.Width, _last.Height);
                return !_active && pixels != null;
            }
        }

        protected override Size MeasureOverride(Size available)
        {
            if (double.IsInfinity(available.Width) || double.IsInfinity(available.Height)) return default;
            double width = Math.Min(available.Width, available.Height * _aspect);
            return new Size(width, width / _aspect);
        }

        protected override HandleRef BuildWindowCore(HandleRef hwndParent)
        {
            _window = CreateWindowEx(0, "static", null, WsChild | WsVisible | WsClipSiblings | SsBlackRect, 0, 0, 1, 1,
                hwndParent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (_window == IntPtr.Zero) throw new InvalidOperationException("Could not create the video surface.");

            _stop = false;
            _thread = new Thread(PresentLoop) { IsBackground = true, Name = "VideoSurface", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
            return new HandleRef(this, _window);
        }

        protected override IntPtr WndProc(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message == WmEraseBackground)
            {
                FillBackdrop(window, wParam);
                handled = true;
                return 1;
            }
            if (message == WmPaint)
            {
                FillBackdrop(window, BeginPaint(window, out var paint));
                EndPaint(window, ref paint);
                handled = true;
                return IntPtr.Zero;
            }
            return base.WndProc(window, message, wParam, lParam, ref handled);
        }

        private void FillBackdrop(IntPtr window, IntPtr deviceContext)
        {
            if (!GetClientRect(window, out var area)) return;
            var brush = CreateSolidBrush(_backdrop);
            FillRect(deviceContext, ref area, brush);
            DeleteObject(brush);
        }

        protected override void DestroyWindowCore(HandleRef hwnd)
        {
            _stop = true;
            _thread?.Join(250);
            DestroyWindow(hwnd.Handle);
        }

        private void PresentLoop()
        {
            IntPtr swapChain = IntPtr.Zero, device = IntPtr.Zero, context = IntPtr.Zero;
            int width = 0, height = 0;
            double previous = 0;
            try
            {
                while (!_stop)
                {
                    if (DwmFlush() != 0) Thread.Sleep(8);

                    byte[]? done;
                    (byte[] Pixels, int Width, int Height, int Time) frame;
                    lock (_gate)
                    {
                        if (!_active) continue;
                        double now = Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;
                        double tick = Math.Clamp(now - previous, 4, 20);
                        previous = now;
                        if (!Queue.TryTake(now, tick, out frame)) continue;
                        done = _last.Pixels;
                        _last = frame;
                    }
                    if (done != null) Queue.Return(done);

                    if (swapChain == IntPtr.Zero)
                    {
                        CreateDevice(frame.Width, frame.Height, out swapChain, out device, out context);
                    }
                    else if (frame.Width != width || frame.Height != height)
                    {
                        Check(((delegate* unmanaged<IntPtr, uint, uint, uint, int, uint, int>)Method(swapChain, 13))(
                            swapChain, 0, (uint)frame.Width, (uint)frame.Height, 0, 0));
                    }
                    if (frame.Width != width || frame.Height != height)
                    {
                        (width, height) = (frame.Width, frame.Height);
                        double aspect = (double)width / height;
                        Dispatcher.BeginInvoke(() =>
                        {
                            if (Math.Abs(_aspect - aspect) < _aspect * 0.005) return;
                            _aspect = aspect;
                            InvalidateMeasure();
                        });
                    }

                    Guid texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
                    IntPtr backBuffer;
                    Check(((delegate* unmanaged<IntPtr, uint, Guid*, IntPtr*, int>)Method(swapChain, 9))(swapChain, 0, &texture2D, &backBuffer));
                    fixed (byte* pixels = frame.Pixels)
                    {
                        ((delegate* unmanaged<IntPtr, IntPtr, uint, IntPtr, void*, uint, uint, void>)Method(context, 48))(
                            context, backBuffer, 0, IntPtr.Zero, pixels, (uint)width * 4, 0);
                    }
                    Marshal.Release(backBuffer);
                    Check(((delegate* unmanaged<IntPtr, uint, uint, int>)Method(swapChain, 8))(swapChain, 1, 0));
                }
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"[VideoSurface] {ex.Message}");
                Dispatcher.BeginInvoke(() => Failed?.Invoke());
            }
            finally
            {
                if (context != IntPtr.Zero) Marshal.Release(context);
                if (swapChain != IntPtr.Zero) Marshal.Release(swapChain);
                if (device != IntPtr.Zero) Marshal.Release(device);
            }
        }

        private void CreateDevice(int width, int height, out IntPtr swapChain, out IntPtr device, out IntPtr context)
        {
            var description = new SwapChainDescription
            {
                Width = width,
                Height = height,
                Format = FormatBgra,
                SampleCount = 1,
                BufferUsage = UsageRenderTarget,
                BufferCount = 2,
                Window = _window,
                Windowed = 1,
                SwapEffect = SwapFlipDiscard
            };
            Check(D3D11CreateDeviceAndSwapChain(IntPtr.Zero, DriverHardware, IntPtr.Zero, 0, IntPtr.Zero, 0, SdkVersion,
                ref description, out swapChain, out device, out _, out context));
        }

        private static IntPtr Method(IntPtr instance, int index) => (*(IntPtr**)instance)[index];

        private static void Check(int result)
        {
            if (result < 0) Marshal.ThrowExceptionForHR(result);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SwapChainDescription
        {
            public int Width, Height, RefreshNumerator, RefreshDenominator, Format, ScanlineOrdering, Scaling;
            public int SampleCount, SampleQuality;
            public int BufferUsage, BufferCount;
            public IntPtr Window;
            public int Windowed, SwapEffect, Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left, Top, Right, Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PaintData
        {
            public IntPtr DeviceContext;
            public int Erase;
            public NativeRect Area;
            public int Restore, IncrementalUpdate;
            public fixed byte Reserved[32];
        }

        [DllImport("user32.dll")]
        private static extern IntPtr BeginPaint(IntPtr window, out PaintData paint);

        [DllImport("user32.dll")]
        private static extern bool EndPaint(IntPtr window, ref PaintData paint);

        [DllImport("user32.dll")]
        private static extern bool GetClientRect(IntPtr window, out NativeRect area);

        [DllImport("user32.dll")]
        private static extern int FillRect(IntPtr deviceContext, ref NativeRect area, IntPtr brush);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateSolidBrush(int color);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr handle);

        [DllImport("d3d11.dll")]
        private static extern int D3D11CreateDeviceAndSwapChain(IntPtr adapter, int driverType, IntPtr software, uint flags,
            IntPtr featureLevels, uint featureLevelCount, uint sdkVersion, ref SwapChainDescription description,
            out IntPtr swapChain, out IntPtr device, out int featureLevel, out IntPtr context);

        [DllImport("dwmapi.dll")]
        private static extern int DwmFlush();

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowEx(int exStyle, string className, string? windowName, int style,
            int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

        [DllImport("user32.dll")]
        private static extern bool DestroyWindow(IntPtr window);
    }
}
