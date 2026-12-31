using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Cindra.Core;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace Cindra.Media
{
    public enum CaptureSourceType
    {
        Monitor,
        AllScreens,
        Window
    }

    public partial class CaptureSourceItem
    {
        public CaptureSourceType Type { get; set; }
        public uint MonitorIndex { get; set; }
        public IntPtr MonitorHandle { get; set; }
        public IntPtr WindowHandle { get; set; }
        public string ProcessName { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public Rectangle Bounds { get; set; }
        public override string ToString() => Title;
    }

    public class ScreenCaptureService : IDisposable
    {
        private CancellationTokenSource? _cts;
        private Task? _captureTask;
        private readonly StreamCounters _counters = new();

        public StreamRateController Rate { get; } = new();

        public bool IsCapturing { get; private set; }

        private volatile bool _paused;
        private IntPtr _pauseCard;
        private (int Width, int Height) _pauseCardSize;

        public bool Paused { get => _paused; set => _paused = value; }
        public int TargetWidth { get; set; } = 1280;
        public int TargetHeight { get; set; } = 720;
        public long JpegQuality { get; set; } = 45L;
        public int TargetFps { get; set; } = 60;
        public byte SenderId { get; set; } = 1;

        public CaptureSourceType SourceType { get; set; } = CaptureSourceType.Monitor;
        public uint MonitorIndex { get; set; } = 0;
        public IntPtr TargetMonitorHandle { get; set; } = IntPtr.Zero;
        public IntPtr TargetWindowHandle { get; set; } = IntPtr.Zero;

        public event Action<byte[]>? OnPacketReadyFast;
        public event Action<byte[], int, int>? OnRawFrameReady;
        public int FrameTime { get; private set; }
        public event Action? OnCaptureStopped;

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);
        private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RectStruct lprcMonitor, IntPtr dwData);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern int GetWindowTextLength(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

        [DllImport("winmm.dll")]
        private static extern uint timeBeginPeriod(uint uPeriod);

        [DllImport("winmm.dll")]
        private static extern uint timeEndPeriod(uint uPeriod);

        [StructLayout(LayoutKind.Sequential)]
        private struct RectStruct { public int Left, Top, Right, Bottom; }

        public static List<CaptureSourceItem> GetAvailableScreens()
        {
            var list = new List<CaptureSourceItem>();
            uint index = 0;
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr hdc, ref RectStruct rect, IntPtr data) =>
            {
                int w = rect.Right - rect.Left;
                int h = rect.Bottom - rect.Top;
                string label = Localizer.T("source.screen", index + 1, w, h);
                list.Add(new CaptureSourceItem
                {
                    Type = CaptureSourceType.Monitor,
                    MonitorIndex = index,
                    MonitorHandle = hMon,
                    Bounds = new Rectangle(rect.Left, rect.Top, w, h),
                    Title = label
                });
                index++;
                return true;
            }, IntPtr.Zero);

            if (list.Count == 0)
            {
                list.Add(new CaptureSourceItem
                {
                    Type = CaptureSourceType.Monitor,
                    MonitorIndex = 0,
                    Title = Localizer.T("source.screenNoSize", 1)
                });
            }

            if (list.Count > 1)
            {
                int totalW = GetSystemMetrics(78);
                int totalH = GetSystemMetrics(79);
                list.Add(new CaptureSourceItem
                {
                    Type = CaptureSourceType.AllScreens,
                    MonitorIndex = 0,
                    Bounds = new Rectangle(GetSystemMetrics(76), GetSystemMetrics(77), totalW, totalH),
                    Title = Localizer.T("source.allScreens", totalW, totalH)
                });
            }

            return list;
        }
        public static List<CaptureSourceItem> GetOpenWindows() => EnumerateWindows(fullscreen: false);

        public static List<CaptureSourceItem> GetOpenApps()
        {
            var apps = EnumerateWindows(fullscreen: true);
            foreach (var app in apps) app.DisplayName = app.ProcessName;
            return apps.OrderBy(a => a.ProcessName).ToList();
        }

        private static List<CaptureSourceItem> EnumerateWindows(bool fullscreen)
        {
            var list = new List<CaptureSourceItem>();
            uint currentPid = (uint)Environment.ProcessId;

            EnumWindows((hWnd, _) =>
            {
                if (!IsShareable(hWnd) || IsFullscreen(hWnd) != fullscreen) return true;
                if (fullscreen && IsOverlay(hWnd)) return true;

                int len = GetWindowTextLength(hWnd);
                if (len == 0 && !fullscreen) return true;

                GetWindowThreadProcessId(hWnd, out uint pid);
                if (pid == currentPid) return true;

                var sb = new StringBuilder(len + 1);
                GetWindowText(hWnd, sb, sb.Capacity);
                string title = sb.ToString().Trim();
                if (title == "Program Manager" || (title.Length == 0 && !fullscreen)) return true;

                string procName = "App";
                try
                {
                    using var process = Process.GetProcessById((int)pid);
                    procName = process.ProcessName;
                }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }

                if (title.Length == 0)
                {
                    if (procName == "explorer") return true;
                    title = procName;
                }

                list.Add(new CaptureSourceItem
                {
                    Type = CaptureSourceType.Window,
                    WindowHandle = hWnd,
                    ProcessName = procName,
                    Title = $"{title}  [{procName}]",
                    DisplayName = title
                });
                return true;
            }, IntPtr.Zero);

            return list;
        }

        private static bool IsShareable(IntPtr hWnd)
        {
            if (!IsWindowVisible(hWnd)) return false;
            if (DwmGetWindowAttribute(hWnd, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return false;

            long style = GetWindowLongPtr(hWnd, -20).ToInt64();
            return (style & 0x80) == 0 || (style & 0x40000) != 0;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WindowPlacement
        {
            public int Length, Flags, ShowCommand, MinX, MinY, MaxX, MaxY;
            public RectStruct NormalPosition;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo { public int Size; public RectStruct Monitor, Work; public int Flags; }

        [DllImport("user32.dll")]
        private static extern bool GetWindowPlacement(IntPtr hWnd, ref WindowPlacement placement);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromRect(ref RectStruct rect, int flags);

        [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

        public static bool IsFullscreen(IntPtr hWnd)
        {
            const long WsCaption = 0x00C00000;
            if ((GetWindowLongPtr(hWnd, -16).ToInt64() & WsCaption) == WsCaption) return false;

            bool minimized = IsIconic(hWnd);
            RectStruct window;
            if (minimized)
            {
                var placement = new WindowPlacement { Length = Marshal.SizeOf<WindowPlacement>() };
                if (!GetWindowPlacement(hWnd, ref placement)) return false;
                window = placement.NormalPosition;
            }
            else if (!GetWindowRect(hWnd, out window)) return false;

            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(MonitorFromRect(ref window, 2), ref info)) return false;
            var screen = info.Monitor;

            return minimized
                ? window.Right - window.Left >= screen.Right - screen.Left && window.Bottom - window.Top >= screen.Bottom - screen.Top
                : window.Left <= screen.Left && window.Top <= screen.Top && window.Right >= screen.Right && window.Bottom >= screen.Bottom;
        }

        private static bool IsOverlay(IntPtr hWnd)
        {
            long style = GetWindowLongPtr(hWnd, -20).ToInt64();
            return (style & 0x08000000) != 0 || (style & 0x80020) == 0x80020;
        }

        private volatile VideoStreamEncoder? _video;

        public void Resend(ushort frameId, ushort[] chunks) => _video?.Resend(frameId, chunks);

        public void Start()
        {
            if (IsCapturing) return;
            IsCapturing = true;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            byte sender = SenderId;
            Rate.Reset();
            _captureTask = Task.Factory.StartNew(() =>
            {
                Action<byte[]> send = packet => OnPacketReadyFast?.Invoke(packet);
                SetBackgroundThrottling(allowed: false);
                using IScreenEncoder encoder = VideoStreamEncoder.IsSupported
                    ? new VideoStreamEncoder(Rate, _counters, sender, send)
                    : new ScreenStreamEncoder(Rate, _counters, sender, send);
                _video = encoder as VideoStreamEncoder;
                try
                {
                    if (SourceType == CaptureSourceType.AllScreens)
                        CaptureLoopAllScreensGdi(token, encoder);
                    else if (SourceType == CaptureSourceType.Window && TargetWindowHandle != IntPtr.Zero)
                        CaptureLoopWgcWindow(token, encoder);
                    else
                        CaptureLoopDxgi(token, encoder);
                }
                catch (Exception ex)
                {
                    Trace.TraceError($"[ScreenCapture] Capture failed: {ex}");
                }
                finally
                {
                    encoder.Dispose();
                    ReleasePauseCard();
                    SetBackgroundThrottling(allowed: true);
                    if (!token.IsCancellationRequested)
                    {
                        IsCapturing = false;
                        OnCaptureStopped?.Invoke();
                    }
                }
            }, TaskCreationOptions.LongRunning);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PowerThrottling { public uint Version, ControlMask, StateMask; }

        [DllImport("kernel32.dll")]
        private static extern bool SetProcessInformation(IntPtr process, int informationClass, ref PowerThrottling information, int size);

        private static void SetBackgroundThrottling(bool allowed)
        {
            var state = new PowerThrottling { Version = 1, ControlMask = allowed ? 0u : 5u, StateMask = 0 };
            SetProcessInformation(Process.GetCurrentProcess().Handle, 4, ref state, Marshal.SizeOf<PowerThrottling>());
        }

        public void Stop()
        {
            IsCapturing = false;
            _cts?.Cancel();
        }

        public async Task StopAsync()
        {
            IsCapturing = false;
            _cts?.Cancel();
            if (_captureTask != null)
            {
                try { await _captureTask; } catch { }
                _captureTask = null;
            }
        }

        [DllImport("d3d11.dll", EntryPoint = "CreateDirect3D11DeviceFromDXGIDevice", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
        private static extern uint CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

        [ComImport]
        [Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IGraphicsCaptureItemInterop
        {
            IntPtr CreateForWindow([In] IntPtr window, [In] ref Guid iid);
            IntPtr CreateForMonitor([In] IntPtr monitor, [In] ref Guid iid);
        }

        [ComImport]
        [Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDirect3DDxgiInterfaceAccess
        {
            IntPtr GetInterface([In] ref Guid iid);
        }

        private static GraphicsCaptureItem? CreateCaptureItemForWindow(IntPtr hWnd)
        {
            try
            {
                var factory = GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>();
                Guid itemGuid = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
                IntPtr itemPtr = factory.CreateForWindow(hWnd, ref itemGuid);
                if (itemPtr == IntPtr.Zero) return null;
                var item = MarshalInterface<GraphicsCaptureItem>.FromAbi(itemPtr);
                Marshal.Release(itemPtr);
                return item;
            }
            catch
            {
                return null;
            }
        }

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RectStruct lpRect);

        [DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);
        private void CaptureLoopWgcWindow(CancellationToken ct, IScreenEncoder encoder)
        {
            IntPtr device = IntPtr.Zero;
            IntPtr context = IntPtr.Zero;
            IntPtr stagingTex = IntPtr.Zero;
            Direct3D11CaptureFramePool? framePool = null;
            GraphicsCaptureSession? session = null;
            IDirect3DDevice? winrtDevice = null;
            Windows.Foundation.TypedEventHandler<Direct3D11CaptureFramePool, object>? onFrameArrived = null;
            using var frameArrivedEvent = new AutoResetEvent(false);

            var fallbackWatch = Stopwatch.StartNew();

            timeBeginPeriod(1);

            try
            {
                var item = CreateCaptureItemForWindow(TargetWindowHandle);
                if (item == null) return;

                int hr = D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7,
                    out device, out _, out context);
                if (hr < 0) return;

                Guid iidDxgiDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
                Marshal.QueryInterface(device, ref iidDxgiDevice, out IntPtr dxgiDevice);
                CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice, out IntPtr inspectableDevice);
                Marshal.Release(dxgiDevice);

                winrtDevice = MarshalInterface<IDirect3DDevice>.FromAbi(inspectableDevice);
                Marshal.Release(inspectableDevice);

                int srcW = item.Size.Width > 16 ? item.Size.Width : 1280;
                int srcH = item.Size.Height > 16 ? item.Size.Height : 720;
                var initSize = new Windows.Graphics.SizeInt32 { Width = srcW, Height = srcH };

                framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
                    winrtDevice,
                    DirectXPixelFormat.B8G8R8A8UIntNormalized,
                    3,
                    initSize);

                onFrameArrived = (_, _) =>
                {
                    try { frameArrivedEvent.Set(); }
                    catch (ObjectDisposedException) { }
                };
                framePool.FrameArrived += onFrameArrived;

                session = framePool.CreateCaptureSession(item);
                AllowFullFrameRate(session);
                session.StartCapture();

                var texDesc = new D3D11Texture2DDesc
                {
                    Width = srcW,
                    Height = srcH,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = 87,
                    SampleDesc = new DxgiSampleDesc { Count = 1, Quality = 0 },
                    Usage = 3,
                    BindFlags = 0,
                    CPUAccessFlags = 0x20000,
                    MiscFlags = 0
                };
                if (CreateTexture2D(device, ref texDesc, IntPtr.Zero, out stagingTex) < 0) return;

                int scaledSize = TargetWidth * TargetHeight * 4;
                IntPtr scaledPtr = AllocZeroed(scaledSize);
                int curW = TargetWidth, curH = TargetHeight;
                byte[]? localPreviewBuffer = null;
                Guid iidTex2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
                bool receivedAnyWgcFrame = false;
                bool hasPixels = false;
                double nextWanted = 0;
                try
                {
                    while (!ct.IsCancellationRequested && IsCapturing)
                    {
                        if (!IsWindow(TargetWindowHandle)) break;

                        if (curW != TargetWidth || curH != TargetHeight)
                        {
                            Marshal.FreeHGlobal(scaledPtr);
                            curW = TargetWidth;
                            curH = TargetHeight;
                            scaledSize = curW * curH * 4;
                            scaledPtr = AllocZeroed(scaledSize);
                            hasPixels = false;
                        }

                        frameArrivedEvent.WaitOne(StillFrameWaitMs);

                        var frame = framePool.TryGetNextFrame();
                        if (frame != null)
                        {
                            while (true)
                            {
                                var newer = framePool.TryGetNextFrame();
                                if (newer == null) break;
                                frame.Dispose();
                                frame = newer;
                            }
                        }

                        if (frame == null)
                        {
                            if (!receivedAnyWgcFrame)
                            {
                                if (!IsIconic(TargetWindowHandle) && fallbackWatch.ElapsedMilliseconds > 800)
                                    CaptureSingleFrameViaPrintWindow(TargetWindowHandle, scaledPtr, curW, curH);

                                EmitFrameFromPtr(encoder, scaledPtr, curW, curH, ref localPreviewBuffer);
                            }
                            else if (hasPixels)
                            {
                                Submit(encoder, scaledPtr, curW, curH);
                            }
                            continue;
                        }

                        int surfW = frame.Surface.Description.Width;
                        int surfH = frame.Surface.Description.Height;
                        int contentW = frame.ContentSize.Width;
                        int contentH = frame.ContentSize.Height;

                        if (contentW > 16 && contentH > 16 && (contentW != srcW || contentH != srcH))
                        {
                            srcW = contentW;
                            srcH = contentH;
                            framePool.Recreate(
                                winrtDevice,
                                DirectXPixelFormat.B8G8R8A8UIntNormalized,
                                3,
                                new Windows.Graphics.SizeInt32 { Width = srcW, Height = srcH });
                        }

                        if (surfW > 16 && surfH > 16 && (surfW != texDesc.Width || surfH != texDesc.Height))
                        {
                            if (stagingTex != IntPtr.Zero) Marshal.Release(stagingTex);
                            stagingTex = IntPtr.Zero;
                            texDesc.Width = surfW;
                            texDesc.Height = surfH;
                            if (CreateTexture2D(device, ref texDesc, IntPtr.Zero, out stagingTex) < 0)
                            {
                                frame.Dispose();
                                break;
                            }
                        }

                        double presented = frame.SystemRelativeTime.TotalMilliseconds;
                        if (hasPixels && !IsDue(presented, ref nextWanted))
                        {
                            frame.Dispose();
                            continue;
                        }
                        int capturedAt = unchecked((int)(long)presented);

                        using (frame)
                        {
                            receivedAnyWgcFrame = true;
                            var access = frame.Surface.As<IDirect3DDxgiInterfaceAccess>();
                            IntPtr frameTex = access.GetInterface(ref iidTex2D);
                            try
                            {
                                CopyResource(context, stagingTex, frameTex);
                            }
                            finally
                            {
                                Marshal.Release(frameTex);
                            }
                        }

                        if (Map(context, stagingTex, 0, 1, 0, out D3D11MappedSubresource mapped) == 0)
                        {
                            try
                            {
                                int copyW = Math.Min(texDesc.Width, contentW > 16 ? contentW : texDesc.Width);
                                int copyH = Math.Min(texDesc.Height, contentH > 16 ? contentH : texDesc.Height);
                                FastNearestScale(mapped.pData, copyW, copyH, (int)mapped.RowPitch, scaledPtr, curW, curH);
                                hasPixels = true;
                            }
                            finally
                            {
                                Unmap(context, stagingTex, 0);
                            }
                        }

                        EmitFrameFromPtr(encoder, scaledPtr, curW, curH, ref localPreviewBuffer, capturedAt);
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(scaledPtr);
                }
            }
            catch (Exception ex)
            {
                Trace.TraceError($"[ScreenCapture] Window capture failed: {ex}");
            }
            finally
            {
                timeEndPeriod(1);
                try { if (framePool != null && onFrameArrived != null) framePool.FrameArrived -= onFrameArrived; } catch { }
                try { session?.Dispose(); } catch { }
                try { framePool?.Dispose(); } catch { }
                try { winrtDevice?.Dispose(); } catch { }
                if (stagingTex != IntPtr.Zero) Marshal.Release(stagingTex);
                if (context != IntPtr.Zero) Marshal.Release(context);
                if (device != IntPtr.Zero) Marshal.Release(device);
            }
        }
        private static void AllowFullFrameRate(GraphicsCaptureSession session)
        {
            Guid session5 = new("67C0EA62-1F85-5061-925A-239BE0AC09CB");
            IntPtr instance = ((WinRT.IWinRTObject)session).NativeObject.ThisPtr;
            if (Marshal.QueryInterface(instance, in session5, out IntPtr extended) < 0) return;
            try
            {
                unsafe
                {
                    ((delegate* unmanaged<IntPtr, long, int>)(*(IntPtr**)extended)[7])(extended, TimeSpan.TicksPerMillisecond);
                }
            }
            finally
            {
                Marshal.Release(extended);
            }
        }

        private const int StillFrameWaitMs = 40;

        private bool IsDue(double presentedMs, ref double nextWanted)
        {
            double interval = 1000.0 / Math.Max(1, TargetFps);
            double late = presentedMs - nextWanted;
            if (late < -interval / 4) return false;
            nextWanted = (late > interval ? presentedMs : nextWanted + late * 0.1) + interval;
            return true;
        }

        private void EmitFrameFromPtr(IScreenEncoder encoder, IntPtr scaledPtr, int curW, int curH, ref byte[]? localPreviewBuffer, int? capturedAt = null)
        {
            FrameTime = capturedAt ?? FrameQueue.ClockMs;
            if (OnRawFrameReady != null)
            {
                int bytesNeeded = curW * curH * 4;
                if (localPreviewBuffer == null || localPreviewBuffer.Length != bytesNeeded)
                    localPreviewBuffer = new byte[bytesNeeded];

                Marshal.Copy(scaledPtr, localPreviewBuffer, 0, bytesNeeded);
                Preview(localPreviewBuffer, curW, curH);
            }

            Submit(encoder, scaledPtr, curW, curH, FrameTime);
        }

        private void Submit(IScreenEncoder encoder, IntPtr pixels, int width, int height, int? captureTime = null)
        {
            if (OnPacketReadyFast == null) return;
            if (_paused) pixels = PauseCard(width, height);
            encoder.Submit(pixels, width, height, JpegQuality, TargetFps, captureTime);
        }

        private void Preview(byte[] buffer, int width, int height)
        {
            if (_paused) Marshal.Copy(PauseCard(width, height), buffer, 0, width * height * 4);
            OnRawFrameReady?.Invoke(buffer, width, height);
        }

        private IntPtr PauseCard(int width, int height)
        {
            if (_pauseCardSize == (width, height)) return _pauseCard;

            var pixels = new int[width * height];
            Array.Fill(pixels, unchecked((int)0xFF111114));
            int barHeight = height / 5, barWidth = Math.Max(1, barHeight / 3), gap = barWidth;
            int left = (width - barWidth * 2 - gap) / 2, top = (height - barHeight) / 2;
            for (int y = top; y < top + barHeight; y++)
            {
                pixels.AsSpan(y * width + left, barWidth).Fill(unchecked((int)0xFFA1A1AA));
                pixels.AsSpan(y * width + left + barWidth + gap, barWidth).Fill(unchecked((int)0xFFA1A1AA));
            }

            ReleasePauseCard();
            _pauseCard = Marshal.AllocHGlobal(pixels.Length * 4);
            Marshal.Copy(pixels, 0, _pauseCard, pixels.Length);
            _pauseCardSize = (width, height);
            return _pauseCard;
        }

        private void ReleasePauseCard()
        {
            if (_pauseCard != IntPtr.Zero) Marshal.FreeHGlobal(_pauseCard);
            _pauseCard = IntPtr.Zero;
            _pauseCardSize = default;
        }

        private static void CaptureSingleFrameViaPrintWindow(IntPtr hWnd, IntPtr dstScaledPtr, int dstW, int dstH)
        {
            if (!GetWindowRect(hWnd, out RectStruct rect)) return;
            int w = rect.Right - rect.Left;
            int h = rect.Bottom - rect.Top;
            if (w <= 16 || h <= 16) return;

            using var winBmp = new Bitmap(w, h, PixelFormat.Format32bppRgb);
            using (var g = Graphics.FromImage(winBmp))
            {
                IntPtr hdc = g.GetHdc();
                try { PrintWindow(hWnd, hdc, 2); }
                finally { g.ReleaseHdc(hdc); }
            }

            using var scaledBmp = new Bitmap(dstW, dstH, PixelFormat.Format32bppRgb);
            using (var gs = Graphics.FromImage(scaledBmp))
            {
                gs.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                gs.DrawImage(winBmp, 0, 0, dstW, dstH);
            }

            var bd = scaledBmp.LockBits(new Rectangle(0, 0, dstW, dstH), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            try { CopyMemory(dstScaledPtr, bd.Scan0, (UIntPtr)(dstW * dstH * 4)); }
            finally { scaledBmp.UnlockBits(bd); }
        }

        private IntPtr FindDxgiOutputByMonitorHandle(IntPtr adapter, IntPtr targetHMonitor, uint fallbackIndex)
        {
            if (targetHMonitor != IntPtr.Zero)
            {
                for (uint i = 0; ; i++)
                {
                    if (EnumOutputs(adapter, i, out IntPtr candidate) < 0)
                        break;

                    GetDxgiOutputDesc(candidate, out DxgiOutputDesc desc);
                    if (desc.Monitor == targetHMonitor)
                        return candidate;

                    Marshal.Release(candidate);
                }
            }

            if (EnumOutputs(adapter, fallbackIndex, out IntPtr output) < 0)
                EnumOutputs(adapter, 0, out output);

            return output;
        }

        private void CaptureLoopAllScreensGdi(CancellationToken ct, IScreenEncoder encoder)
        {
            var sw = new Stopwatch();

            int virtX = GetSystemMetrics(76);
            int virtY = GetSystemMetrics(77);
            int virtW = Math.Max(1, GetSystemMetrics(78));
            int virtH = Math.Max(1, GetSystemMetrics(79));

            int curW = TargetWidth, curH = TargetHeight;
            var fullBmp = new Bitmap(virtW, virtH, PixelFormat.Format32bppRgb);
            var scaledBmp = new Bitmap(curW, curH, PixelFormat.Format32bppRgb);
            byte[]? localPreviewBuffer = null;

            timeBeginPeriod(1);
            try
            {
                while (!ct.IsCancellationRequested && IsCapturing)
                {
                    sw.Restart();

                    if (curW != TargetWidth || curH != TargetHeight)
                    {
                        scaledBmp.Dispose();
                        curW = TargetWidth;
                        curH = TargetHeight;
                        scaledBmp = new Bitmap(curW, curH, PixelFormat.Format32bppRgb);
                    }

                    try
                    {
                        using var gFull = Graphics.FromImage(fullBmp);
                        gFull.CopyFromScreen(virtX, virtY, 0, 0, new Size(virtW, virtH), CopyPixelOperation.SourceCopy);
                    }
                    catch (Exception ex)
                    {
                        Trace.TraceWarning($"[ScreenCapture] CopyFromScreen failed: {ex.Message}");
                        ct.WaitHandle.WaitOne(500);
                        continue;
                    }

                    using (var gScaled = Graphics.FromImage(scaledBmp))
                    {
                        gScaled.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                        gScaled.DrawImage(fullBmp, 0, 0, curW, curH);
                    }

                    FrameTime = FrameQueue.ClockMs;
                    if (OnRawFrameReady != null)
                    {
                        int bytesNeeded = curW * curH * 4;
                        if (localPreviewBuffer == null || localPreviewBuffer.Length != bytesNeeded)
                            localPreviewBuffer = new byte[bytesNeeded];

                        var bd = scaledBmp.LockBits(new Rectangle(0, 0, curW, curH), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                        try { Marshal.Copy(bd.Scan0, localPreviewBuffer, 0, bytesNeeded); }
                        finally { scaledBmp.UnlockBits(bd); }

                        Preview(localPreviewBuffer, curW, curH);
                    }

                    var pixels = scaledBmp.LockBits(new Rectangle(0, 0, curW, curH), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                    try { Submit(encoder, pixels.Scan0, curW, curH, FrameTime); }
                    finally { scaledBmp.UnlockBits(pixels); }

                    WaitNextFramePaced(sw, TargetFps);
                }
            }
            catch (Exception ex)
            {
                Trace.TraceError($"[ScreenCapture] All-screens capture failed: {ex}");
            }
            finally
            {
                timeEndPeriod(1);
                fullBmp.Dispose();
                scaledBmp.Dispose();
            }
        }
        private void CaptureLoopDxgi(CancellationToken ct, IScreenEncoder encoder)
        {
            bool everCaptured = false;
            int failures = 0;

            while (!ct.IsCancellationRequested && IsCapturing)
            {
                if (RunDxgiSession(ct, encoder))
                    everCaptured = true;
                else if (!everCaptured && ++failures >= 10)
                    break;

                ct.WaitHandle.WaitOne(500);
            }
        }

        private bool RunDxgiSession(CancellationToken ct, IScreenEncoder encoder)
        {
            bool started = false;
            IntPtr device = IntPtr.Zero;
            IntPtr context = IntPtr.Zero;
            IntPtr duplication = IntPtr.Zero;
            IntPtr stagingTex = IntPtr.Zero;

            timeBeginPeriod(1);

            try
            {
                int hr = D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 0, IntPtr.Zero, 0, 7,
                    out device, out _, out context);
                if (hr < 0) return false;

                IntPtr dxgiDevice = IntPtr.Zero;
                IntPtr adapter = IntPtr.Zero;
                IntPtr output = IntPtr.Zero;
                IntPtr output1 = IntPtr.Zero;
                try
                {
                    Guid iidDxgiDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
                    if (Marshal.QueryInterface(device, ref iidDxgiDevice, out dxgiDevice) < 0) return false;
                    if (GetParent(dxgiDevice, new Guid("2411e7e1-12ac-4ccf-bd14-9798e8534dc0"), out adapter) < 0) return false;

                    output = FindDxgiOutputByMonitorHandle(adapter, TargetMonitorHandle, MonitorIndex);
                    if (output == IntPtr.Zero) return false;

                    Guid iidOutput1 = new("00cddea8-939b-4b83-a340-a685226666cc");
                    if (Marshal.QueryInterface(output, ref iidOutput1, out output1) < 0) return false;

                    hr = DuplicateOutput(output1, device, out duplication);
                    if (hr < 0) return false;
                }
                finally
                {
                    if (output1 != IntPtr.Zero) Marshal.Release(output1);
                    if (output != IntPtr.Zero) Marshal.Release(output);
                    if (adapter != IntPtr.Zero) Marshal.Release(adapter);
                    if (dxgiDevice != IntPtr.Zero) Marshal.Release(dxgiDevice);
                }

                GetOutputDesc(duplication, out DxgiOutduplDesc duplDesc);
                int srcW = duplDesc.ModeDesc.Width;
                int srcH = duplDesc.ModeDesc.Height;

                var texDesc = new D3D11Texture2DDesc
                {
                    Width = srcW,
                    Height = srcH,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = 87,
                    SampleDesc = new DxgiSampleDesc { Count = 1, Quality = 0 },
                    Usage = 3,
                    BindFlags = 0,
                    CPUAccessFlags = 0x20000,
                    MiscFlags = 0
                };
                if (CreateTexture2D(device, ref texDesc, IntPtr.Zero, out stagingTex) < 0) return false;
                started = true;

                int scaledSize = TargetWidth * TargetHeight * 4;
                IntPtr scaledPtr = AllocZeroed(scaledSize);
                int curW = TargetWidth, curH = TargetHeight;
                byte[]? localPreviewBuffer = null;
                bool hasPixels = false;
                double nextWanted = 0;

                try
                {
                    while (!ct.IsCancellationRequested && IsCapturing)
                    {
                        if (curW != TargetWidth || curH != TargetHeight)
                        {
                            hasPixels = false;
                            Marshal.FreeHGlobal(scaledPtr);
                            curW = TargetWidth;
                            curH = TargetHeight;
                            scaledSize = curW * curH * 4;
                            scaledPtr = AllocZeroed(scaledSize);
                        }

                        int acqHr = AcquireNextFrame(duplication, StillFrameWaitMs, out DxgiOutduplFrameInfo info, out IntPtr desktopResource);
                        if (acqHr != 0)
                        {
                            if (acqHr != unchecked((int)0x887A0027)) break;
                            if (hasPixels) Submit(encoder, scaledPtr, curW, curH);
                            continue;
                        }

                        if (hasPixels && (info.LastPresentTime == 0 || !IsDue(info.LastPresentTime * 1000.0 / Stopwatch.Frequency, ref nextWanted)))
                        {
                            Marshal.Release(desktopResource);
                            ReleaseFrame(duplication);
                            continue;
                        }

                        try
                        {
                            Guid iidTex2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
                            Marshal.QueryInterface(desktopResource, ref iidTex2D, out IntPtr frameTex);
                            CopyResource(context, stagingTex, frameTex);
                            Marshal.Release(frameTex);

                            if (Map(context, stagingTex, 0, 1, 0, out D3D11MappedSubresource mapped) == 0)
                            {
                                try
                                {
                                    FastNearestScale(mapped.pData, srcW, srcH, (int)mapped.RowPitch, scaledPtr, curW, curH);
                                    hasPixels = true;
                                }
                                finally
                                {
                                    Unmap(context, stagingTex, 0);
                                }
                            }
                        }
                        finally
                        {
                            Marshal.Release(desktopResource);
                            ReleaseFrame(duplication);
                        }

                        FrameTime = info.LastPresentTime != 0
                            ? unchecked((int)(info.LastPresentTime * 1000 / Stopwatch.Frequency))
                            : FrameQueue.ClockMs;

                        if (OnRawFrameReady != null)
                        {
                            int bytesNeeded = curW * curH * 4;
                            if (localPreviewBuffer == null || localPreviewBuffer.Length != bytesNeeded)
                                localPreviewBuffer = new byte[bytesNeeded];

                            Marshal.Copy(scaledPtr, localPreviewBuffer, 0, bytesNeeded);
                            Preview(localPreviewBuffer, curW, curH);
                        }

                        if (hasPixels) Submit(encoder, scaledPtr, curW, curH, FrameTime);
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(scaledPtr);
                }
            }
            catch (Exception ex)
            {
                Trace.TraceError($"[ScreenCapture] Monitor capture failed: {ex}");
            }
            finally
            {
                timeEndPeriod(1);
                if (stagingTex != IntPtr.Zero) Marshal.Release(stagingTex);
                if (duplication != IntPtr.Zero) Marshal.Release(duplication);
                if (context != IntPtr.Zero) Marshal.Release(context);
                if (device != IntPtr.Zero) Marshal.Release(device);
            }
            return started;
        }

        private static IntPtr AllocZeroed(int size)
        {
            IntPtr ptr = Marshal.AllocHGlobal(size);
            Marshal.Copy(new byte[size], 0, ptr, size);
            return ptr;
        }


        private static void WaitNextFramePaced(Stopwatch sw, int targetFps)
        {
            double targetMs = 1000.0 / Math.Max(1, targetFps);
            while (true)
            {
                double remaining = targetMs - sw.Elapsed.TotalMilliseconds;
                if (remaining <= 0) break;
                if (remaining > 2.5)
                    Thread.Sleep((int)(remaining - 1.5));
                else
                    Thread.SpinWait(200);
            }
        }

        [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory", SetLastError = false)]
        private static extern void CopyMemory(IntPtr dest, IntPtr src, UIntPtr count);

        private static int[]? _srcRowCache;
        private static int[]? _dstRowCache;

        private static void FastNearestScale(IntPtr src, int srcW, int srcH, int srcPitch, IntPtr dst, int dstW, int dstH)
        {
            if (srcW == dstW && srcH == dstH)
            {
                UIntPtr rowBytes = (UIntPtr)(dstW * 4);
                for (int y = 0; y < dstH; y++)
                {
                    CopyMemory(dst + (y * dstW * 4), src + (y * srcPitch), rowBytes);
                }
                return;
            }

            if (_srcRowCache == null || _srcRowCache.Length < srcW) _srcRowCache = new int[srcW];
            if (_dstRowCache == null || _dstRowCache.Length < dstW) _dstRowCache = new int[dstW];

            int lastSy = -1;
            for (int y = 0; y < dstH; y++)
            {
                int sy = (y * srcH) / dstH;
                if (sy != lastSy)
                {
                    Marshal.Copy(src + (sy * srcPitch), _srcRowCache, 0, srcW);
                    lastSy = sy;
                }

                for (int x = 0; x < dstW; x++)
                {
                    int sx = (x * srcW) / dstW;
                    _dstRowCache[x] = _srcRowCache[sx];
                }
                Marshal.Copy(_dstRowCache, 0, dst + (y * dstW * 4), dstW);
            }
        }

        public void Dispose() => Stop();

        [DllImport("d3d11.dll")]
        private static extern int D3D11CreateDevice(IntPtr pAdapter, int driverType, IntPtr software, uint flags,
    IntPtr pFeatureLevels, uint featureLevels, uint sdkVersion, out IntPtr ppDevice, out int pFeatureLevel, out IntPtr ppImmediateContext);

        private static int GetParent(IntPtr obj, Guid riid, out IntPtr parent)
        {
            IntPtr vtable = Marshal.ReadIntPtr(obj);
            var fn = Marshal.GetDelegateForFunctionPointer<GetParentDelegate>(Marshal.ReadIntPtr(vtable, 6 * IntPtr.Size));
            return fn(obj, ref riid, out parent);
        }

        private static int EnumOutputs(IntPtr adapter, uint index, out IntPtr output)
        {
            IntPtr vtable = Marshal.ReadIntPtr(adapter);
            var fn = Marshal.GetDelegateForFunctionPointer<EnumOutputsDelegate>(Marshal.ReadIntPtr(vtable, 7 * IntPtr.Size));
            return fn(adapter, index, out output);
        }

        private static void GetDxgiOutputDesc(IntPtr output, out DxgiOutputDesc desc)
        {
            IntPtr vtable = Marshal.ReadIntPtr(output);
            var fn = Marshal.GetDelegateForFunctionPointer<GetDxgiOutputDescDelegate>(Marshal.ReadIntPtr(vtable, 7 * IntPtr.Size));
            fn(output, out desc);
        }

        private static int DuplicateOutput(IntPtr output1, IntPtr device, out IntPtr duplication)
        {
            IntPtr vtable = Marshal.ReadIntPtr(output1);
            var fn = Marshal.GetDelegateForFunctionPointer<DuplicateOutputDelegate>(Marshal.ReadIntPtr(vtable, 22 * IntPtr.Size));
            return fn(output1, device, out duplication);
        }

        private static void GetOutputDesc(IntPtr duplication, out DxgiOutduplDesc desc)
        {
            IntPtr vtable = Marshal.ReadIntPtr(duplication);
            var fn = Marshal.GetDelegateForFunctionPointer<GetDescDelegate>(Marshal.ReadIntPtr(vtable, 7 * IntPtr.Size));
            fn(duplication, out desc);
        }

        private static int AcquireNextFrame(IntPtr duplication, uint timeoutMs, out DxgiOutduplFrameInfo info, out IntPtr resource)
        {
            IntPtr vtable = Marshal.ReadIntPtr(duplication);
            var fn = Marshal.GetDelegateForFunctionPointer<AcquireNextFrameDelegate>(Marshal.ReadIntPtr(vtable, 8 * IntPtr.Size));
            return fn(duplication, timeoutMs, out info, out resource);
        }

        private static int ReleaseFrame(IntPtr duplication)
        {
            IntPtr vtable = Marshal.ReadIntPtr(duplication);
            var fn = Marshal.GetDelegateForFunctionPointer<ReleaseFrameDelegate>(Marshal.ReadIntPtr(vtable, 14 * IntPtr.Size));
            return fn(duplication);
        }

        private static int CreateTexture2D(IntPtr device, ref D3D11Texture2DDesc desc, IntPtr initialData, out IntPtr tex)
        {
            IntPtr vtable = Marshal.ReadIntPtr(device);
            var fn = Marshal.GetDelegateForFunctionPointer<CreateTexture2DDelegate>(Marshal.ReadIntPtr(vtable, 5 * IntPtr.Size));
            return fn(device, ref desc, initialData, out tex);
        }

        private static void CopyResource(IntPtr context, IntPtr dst, IntPtr src)
        {
            IntPtr vtable = Marshal.ReadIntPtr(context);
            var fn = Marshal.GetDelegateForFunctionPointer<CopyResourceDelegate>(Marshal.ReadIntPtr(vtable, 47 * IntPtr.Size));
            fn(context, dst, src);
        }

        private static int Map(IntPtr context, IntPtr resource, uint subresource, int mapType, uint mapFlags, out D3D11MappedSubresource mapped)
        {
            IntPtr vtable = Marshal.ReadIntPtr(context);
            var fn = Marshal.GetDelegateForFunctionPointer<MapDelegate>(Marshal.ReadIntPtr(vtable, 14 * IntPtr.Size));
            return fn(context, resource, subresource, mapType, mapFlags, out mapped);
        }

        private static void Unmap(IntPtr context, IntPtr resource, uint subresource)
        {
            IntPtr vtable = Marshal.ReadIntPtr(context);
            var fn = Marshal.GetDelegateForFunctionPointer<UnmapDelegate>(Marshal.ReadIntPtr(vtable, 15 * IntPtr.Size));
            fn(context, resource, subresource);
        }

        private delegate int GetParentDelegate(IntPtr obj, ref Guid riid, out IntPtr parent);
        private delegate int EnumOutputsDelegate(IntPtr adapter, uint index, out IntPtr output);
        private delegate void GetDxgiOutputDescDelegate(IntPtr output, out DxgiOutputDesc desc);
        private delegate int DuplicateOutputDelegate(IntPtr output1, IntPtr device, out IntPtr duplication);
        private delegate void GetDescDelegate(IntPtr duplication, out DxgiOutduplDesc desc);
        private delegate int AcquireNextFrameDelegate(IntPtr duplication, uint timeoutMs, out DxgiOutduplFrameInfo info, out IntPtr resource);
        private delegate int ReleaseFrameDelegate(IntPtr duplication);
        private delegate int CreateTexture2DDelegate(IntPtr device, ref D3D11Texture2DDesc desc, IntPtr initialData, out IntPtr tex);
        private delegate void CopyResourceDelegate(IntPtr context, IntPtr dst, IntPtr src);
        private delegate int MapDelegate(IntPtr context, IntPtr resource, uint subresource, int mapType, uint mapFlags, out D3D11MappedSubresource mapped);
        private delegate void UnmapDelegate(IntPtr context, IntPtr resource, uint subresource);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DxgiOutputDesc
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string DeviceName;
            public RectStruct DesktopCoordinates;
            [MarshalAs(UnmanagedType.Bool)]
            public bool AttachedToDesktop;
            public int Rotation;
            public IntPtr Monitor;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DxgiRational { public uint Numerator; public uint Denominator; }

        [StructLayout(LayoutKind.Sequential)]
        private struct DxgiModeDesc { public int Width; public int Height; public DxgiRational RefreshRate; public int Format; public int ScanlineOrdering; public int Scaling; }

        [StructLayout(LayoutKind.Sequential)]
        private struct DxgiOutduplDesc { public DxgiModeDesc ModeDesc; public int Rotation; [MarshalAs(UnmanagedType.Bool)] public bool DesktopImageInSystemMemory; }

        [StructLayout(LayoutKind.Sequential)]
        private struct DxgiOutduplFrameInfo { public long LastPresentTime; public long LastMouseUpdateTime; public uint AccumulatedFrames; [MarshalAs(UnmanagedType.Bool)] public bool RectsCoalesced; [MarshalAs(UnmanagedType.Bool)] public bool ProtectedContentMaskedOut; public long PointerPosition; public uint TotalMetadataBufferSize; public uint PointerShapeBufferSize; }

        [StructLayout(LayoutKind.Sequential)]
        private struct DxgiSampleDesc { public uint Count; public uint Quality; }

        [StructLayout(LayoutKind.Sequential)]
        private struct D3D11Texture2DDesc { public int Width; public int Height; public uint MipLevels; public uint ArraySize; public int Format; public DxgiSampleDesc SampleDesc; public int Usage; public uint BindFlags; public uint CPUAccessFlags; public uint MiscFlags; }

        [StructLayout(LayoutKind.Sequential)]
        private struct D3D11MappedSubresource { public IntPtr pData; public uint RowPitch; public uint DepthPitch; }
    }
}

