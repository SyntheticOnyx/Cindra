using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Input;

namespace Cindra.Core
{
    [Flags]
    public enum HotkeyModifiers { None = 0, Ctrl = 1, Alt = 2, Shift = 4, Win = 8 }

    public sealed class Hotkey
    {
        public int Key { get; set; }
        public HotkeyModifiers Modifiers { get; set; }

        public bool Same(Hotkey? other) => other != null && other.Key == Key && other.Modifiers == Modifiers;

        public static bool IsModifierKey(int key) => ModifierOf(key) != HotkeyModifiers.None;

        public static HotkeyModifiers ModifierOf(int key) => key switch
        {
            0x10 or 0xA0 or 0xA1 => HotkeyModifiers.Shift,
            0x11 or 0xA2 or 0xA3 => HotkeyModifiers.Ctrl,
            0x12 or 0xA4 or 0xA5 => HotkeyModifiers.Alt,
            0x5B or 0x5C => HotkeyModifiers.Win,
            _ => HotkeyModifiers.None
        };

        public bool TypesText => (Modifiers & ~HotkeyModifiers.Shift) == 0
            && (Key is 0x20 or (>= 0x30 and <= 0x5A) or (>= 0x60 and <= 0x6F) or (>= 0xBA and <= 0xE2));

        public override string ToString()
        {
            string text = "";
            if (Modifiers.HasFlag(HotkeyModifiers.Ctrl)) text += "Ctrl + ";
            if (Modifiers.HasFlag(HotkeyModifiers.Alt)) text += "Alt + ";
            if (Modifiers.HasFlag(HotkeyModifiers.Shift)) text += "Shift + ";
            if (Modifiers.HasFlag(HotkeyModifiers.Win)) text += "Win + ";
            return text + KeyName(Key);
        }

        private static string KeyName(int key) => key switch
        {
            0x04 => Localizer.T("hotkey.mouseMiddle"),
            0x05 => Localizer.T("hotkey.mouse4"),
            0x06 => Localizer.T("hotkey.mouse5"),
            0x08 => "Backspace",
            0x09 => "Tab",
            0x0D => "Enter",
            0x14 => "Caps Lock",
            0x20 => Localizer.T("hotkey.space"),
            0x21 => "Page Up",
            0x22 => "Page Down",
            0xA0 => Localizer.T("hotkey.left", "Shift"),
            0xA1 => Localizer.T("hotkey.right", "Shift"),
            0xA2 => Localizer.T("hotkey.left", "Ctrl"),
            0xA3 => Localizer.T("hotkey.right", "Ctrl"),
            0xA4 => Localizer.T("hotkey.left", "Alt"),
            0xA5 => Localizer.T("hotkey.right", "Alt"),
            0x5B => Localizer.T("hotkey.left", "Win"),
            0x5C => Localizer.T("hotkey.right", "Win"),
            (>= 0x30 and <= 0x39) or (>= 0x41 and <= 0x5A) => ((char)key).ToString(),
            >= 0x60 and <= 0x69 => $"Num {key - 0x60}",
            (>= 0xBA and <= 0xC2) or (>= 0xDB and <= 0xE2) when (MapVirtualKey((uint)key, 2) & 0xFFFF) > 32
                => char.ToUpper((char)(MapVirtualKey((uint)key, 2) & 0xFFFF)).ToString(),
            _ => KeyInterop.KeyFromVirtualKey(key).ToString()
        };

        [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint code, uint mapType);
    }

    public sealed class HotkeyMonitor : IDisposable
    {
        private const int PollMs = 10;

        private sealed class Watch
        {
            public Hotkey? Bound;
            public bool Down;
        }

        private volatile Hotkey? _talk, _muteMic, _muteAudio, _pauseStream;
        private volatile bool _paused, _disposed;
        private readonly Thread _thread;

        public Hotkey? Talk { get => _talk; set => _talk = value; }
        public Hotkey? MuteMic { get => _muteMic; set => _muteMic = value; }
        public Hotkey? MuteAudio { get => _muteAudio; set => _muteAudio = value; }
        public Hotkey? PauseStream { get => _pauseStream; set => _pauseStream = value; }
        public bool Paused { get => _paused; set => _paused = value; }

        public Func<int, bool> IsKeyDown { get; set; } = key => (GetAsyncKeyState(key) & 0x8000) != 0;

        public event Action<bool>? TalkChanged;
        public event Action<Hotkey>? MuteMicPressed;
        public event Action<Hotkey>? MuteAudioPressed;
        public event Action<Hotkey>? PauseStreamPressed;

        public HotkeyMonitor()
        {
            _thread = new Thread(Loop) { IsBackground = true, Name = "Hotkeys", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
        }

        private void Loop()
        {
            var talk = new Watch();
            var mic = new Watch();
            var audio = new Watch();
            var pause = new Watch();
            bool talking = false;

            while (!_disposed)
            {
                Thread.Sleep(PollMs);
                try
                {
                    var talkKey = _paused ? null : _talk;
                    bool down = talkKey != null && IsDown(talkKey, exact: false);
                    if (down != talking) TalkChanged?.Invoke(talking = down);

                    Check(mic, _paused ? null : _muteMic, MuteMicPressed);
                    Check(audio, _paused ? null : _muteAudio, MuteAudioPressed);
                    Check(pause, _paused ? null : _pauseStream, PauseStreamPressed);
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning($"[Hotkeys] {ex.Message}");
                }
            }
        }

        private void Check(Watch watch, Hotkey? key, Action<Hotkey>? pressed)
        {
            bool down = key != null && IsDown(key, exact: true);
            bool changed = !ReferenceEquals(watch.Bound, key);
            bool fire = down && !watch.Down && !changed;
            watch.Bound = key;
            watch.Down = down;
            if (fire) pressed?.Invoke(key!);
        }

        private bool IsDown(Hotkey key, bool exact)
        {
            if (!IsKeyDown(key.Key)) return false;

            var held = HotkeyModifiers.None;
            if (IsKeyDown(0x11)) held |= HotkeyModifiers.Ctrl;
            if (IsKeyDown(0x12)) held |= HotkeyModifiers.Alt;
            if (IsKeyDown(0x10)) held |= HotkeyModifiers.Shift;
            if (IsKeyDown(0x5B) || IsKeyDown(0x5C)) held |= HotkeyModifiers.Win;

            if ((held & key.Modifiers) != key.Modifiers) return false;
            if (!exact) return true;

            var extra = held & ~key.Modifiers & ~Hotkey.ModifierOf(key.Key) & ~HotkeyModifiers.Shift;
            return extra == HotkeyModifiers.None;
        }

        public void Dispose()
        {
            _disposed = true;
            _thread.Join(200);
        }

        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    }
}
