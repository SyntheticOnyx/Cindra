using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Cindra.Core
{
    public enum NotificationSound { Message, Join, Leave, Stream, Alert }

    public sealed class DesktopNotifier : IDisposable
    {
        private const int CallbackMessage = 0x8000 + 41;
        private const int LeftButtonUp = 0x202, BalloonClicked = 0x405;
        private const int Add = 0, Modify = 1, Delete = 2;
        private const int RightButtonUp = 0x205;
        private readonly int _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        private bool _resident;
        private const long OnScreenMs = 5000;

        private readonly IntPtr _window;
        private readonly HwndSource? _source;
        private IntPtr _icon;
        private bool _shown;
        private (string Title, string Text) _last;
        private (string Title, string Text) _next;
        private long _lastTick = long.MinValue / 2;
        private readonly DispatcherTimer _wait = new();
        private const int IncomingSoundGapMs = 1500;

        private SoundPlayer? _player;
        private long _lastIncoming = long.MinValue / 2;
        private readonly Dictionary<(NotificationSound, int), byte[]> _waves = new();

        public event Action? Clicked;
        public event Action? MenuRequested;

        public DesktopNotifier(IntPtr window)
        {
            _window = window;
            _source = HwndSource.FromHwnd(window);
            _source?.AddHook(WindowHook);
            _wait.Tick += (_, _) =>
            {
                _wait.Stop();
                Present(_next);
            };
        }

        public void Show(string title, string text)
        {
            var notice = (title, text);
            long remaining = OnScreenMs - (Environment.TickCount64 - _lastTick);
            if (remaining <= 0)
            {
                Present(notice);
                return;
            }

            _wait.Stop();
            if (notice == _last) return;
            _next = notice;
            _wait.Interval = TimeSpan.FromMilliseconds(remaining);
            _wait.Start();
        }

        private void Present((string Title, string Text) notice)
        {
            if (!_resident) Remove();

            var data = CreateIconData();
            data.uFlags |= 0x10;
            data.szInfoTitle = Trim(notice.Title, 63);
            data.szInfo = Trim(notice.Text, 255);
            data.dwInfoFlags = 0x10 | 0x80;

            _shown |= Shell_NotifyIcon(_shown ? Modify : Add, ref data);
            _last = notice;
            _lastTick = Environment.TickCount64;
        }

        private NotifyIconData CreateIconData()
        {
            if (_icon == IntPtr.Zero) _icon = LoadAppIcon();
            var data = CreateData();
            data.uFlags = 0x01 | 0x02 | 0x04;
            data.uCallbackMessage = CallbackMessage;
            data.hIcon = _icon;
            data.szTip = "Cindra";
            return data;
        }

        private void AddIcon()
        {
            var data = CreateIconData();
            _shown = Shell_NotifyIcon(Add, ref data);
        }

        public bool SetResident(bool resident)
        {
            if (!resident)
            {
                if (!_resident) return true;
                _resident = false;
                Remove();
                return true;
            }

            if (!_shown) AddIcon();
            _resident = _shown;
            return _resident;
        }

        public void Clear()
        {
            _wait.Stop();
            _lastTick = long.MinValue / 2;
            if (!_resident)
            {
                Remove();
                return;
            }

            var data = CreateData();
            data.uFlags = 0x10;
            if (_shown) Shell_NotifyIcon(Modify, ref data);
        }

        private void Remove()
        {
            if (!_shown) return;
            var data = CreateData();
            Shell_NotifyIcon(Delete, ref data);
            _shown = false;
        }

        public void Flash()
        {
            var info = new FlashInfo
            {
                cbSize = Marshal.SizeOf<FlashInfo>(),
                hWnd = _window,
                dwFlags = 2 | 12,
                uCount = uint.MaxValue
            };
            FlashWindowEx(ref info);
        }

        public void PlayIncoming(NotificationSound sound, double volume)
        {
            long now = Environment.TickCount64;
            if (now - _lastIncoming < IncomingSoundGapMs) return;
            _lastIncoming = now;
            Play(sound, volume);
        }

        public void Play(NotificationSound sound, double volume)
        {
            int level = (int)Math.Round(Math.Clamp(volume, 0, 1) * 20);
            if (level == 0) return;

            try
            {
                if (!_waves.TryGetValue((sound, level), out var wave))
                    _waves[(sound, level)] = wave = CreateWave(sound, level / 20.0);
                _player?.Dispose();
                _player = new SoundPlayer(new MemoryStream(wave, writable: false));
                _player.Play();
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"[Notifier] Sound failed: {ex.Message}");
            }
        }

        private static byte[] CreateWave(NotificationSound sound, double volume)
        {
            double[] notes = sound switch
            {
                NotificationSound.Message => new[] { 880.0, 1174.7 },
                NotificationSound.Join => new[] { 523.3, 784.0 },
                NotificationSound.Leave => new[] { 784.0, 523.3 },
                NotificationSound.Alert => new[] { 622.3, 622.3 },
                _ => new[] { 659.3, 880.0, 1318.5 }
            };
            const int rate = 44100;
            int noteSamples = rate * 90 / 1000, tail = rate * 140 / 1000;
            var samples = new double[noteSamples * notes.Length + tail];
            for (int n = 0; n < notes.Length; n++)
            {
                for (int i = 0; i < noteSamples + tail && n * noteSamples + i < samples.Length; i++)
                {
                    double t = i / (double)rate;
                    double envelope = Math.Min(1, t / 0.006) * Math.Exp(-t * 22);
                    samples[n * noteSamples + i] += Math.Sin(2 * Math.PI * notes[n] * t) * envelope;
                }
            }

            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            int bytes = samples.Length * 2;
            writer.Write("RIFF"u8);
            writer.Write(36 + bytes);
            writer.Write("WAVEfmt "u8);
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(rate);
            writer.Write(rate * 2);
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write("data"u8);
            writer.Write(bytes);
            foreach (double sample in samples)
                writer.Write((short)(Math.Clamp(sample * 0.45 * volume, -1, 1) * short.MaxValue));
            writer.Flush();
            return stream.ToArray();
        }

        private IntPtr WindowHook(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message == CallbackMessage)
            {
                int what = (int)(lParam.ToInt64() & 0xFFFF);
                if (what == LeftButtonUp || what == BalloonClicked)
                {
                    handled = true;
                    Clicked?.Invoke();
                }
                else if (what == RightButtonUp)
                {
                    handled = true;
                    MenuRequested?.Invoke();
                }
            }
            else if (message == _taskbarCreated && _resident)
            {
                _shown = false;
                AddIcon();
            }
            return IntPtr.Zero;
        }

        private NotifyIconData CreateData() => new()
        {
            cbSize = Marshal.SizeOf<NotifyIconData>(),
            hWnd = _window,
            uID = 1,
            szTip = "",
            szInfo = "",
            szInfoTitle = ""
        };

        private static IntPtr LoadAppIcon()
        {
            var small = new IntPtr[1];
            if (Environment.ProcessPath is { } path && ExtractIconEx(path, 0, null, small, 1) > 0 && small[0] != IntPtr.Zero)
                return small[0];
            return LoadIcon(IntPtr.Zero, (IntPtr)32512);
        }

        private static string Trim(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";

        public void Dispose()
        {
            _resident = false;
            Clear();
            _source?.RemoveHook(WindowHook);
            _player?.Dispose();
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct NotifyIconData
        {
            public int cbSize;
            public IntPtr hWnd;
            public int uID, uFlags, uCallbackMessage;
            public IntPtr hIcon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
            public int dwState, dwStateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
            public int uVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
            public int dwInfoFlags;
            public Guid guidItem;
            public IntPtr hBalloonIcon;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FlashInfo
        {
            public int cbSize;
            public IntPtr hWnd;
            public uint dwFlags, uCount, dwTimeout;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern bool Shell_NotifyIcon(int message, ref NotifyIconData data);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern uint ExtractIconEx(string file, int index, IntPtr[]? large, IntPtr[] small, uint count);

        [DllImport("user32.dll")]
        private static extern IntPtr LoadIcon(IntPtr instance, IntPtr name);

        [DllImport("user32.dll")]
        private static extern bool FlashWindowEx(ref FlashInfo info);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int RegisterWindowMessage(string name);
    }
}
