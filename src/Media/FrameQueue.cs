using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Cindra.Media
{
    internal sealed class FrameQueue
    {
        private const int Depth = 8;
        private const int MaxBacklog = 4;
        private const int SpareWindow = 120;
        private const int MaxGapMs = 500;

        private readonly object _lock = new();
        private readonly Queue<(byte[] Pixels, int Width, int Height, int Time)> _ready = new();
        private readonly Stack<byte[]> _free = new();

        private bool _scheduled;
        private int _lastTime;
        private double _lastDue;
        private int _shown;
        private int _minSpare = int.MaxValue;

        public volatile int DisplayWidth;

        public static int ClockMs => unchecked((int)(Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency));

        public void Push(byte[] pixels, int width, int height, int time)
        {
            int sourceWidth = width, sourceHeight = height;
            int target = DisplayWidth;
            if (target > 0 && width >= 640 && height >= 2 && target < width * 0.85)
            {
                width = Math.Max((target + 31) & ~31, width / 2);
                height = Math.Max(1, (int)((long)sourceHeight * width / sourceWidth));
            }
            int length = width * height * 4;
            byte[]? buffer = null;
            lock (_lock)
            {
                if (_ready.Count >= Depth) buffer = _ready.Dequeue().Pixels;
                else if (_free.Count > 0) buffer = _free.Pop();
            }
            if (buffer == null || buffer.Length != length) buffer = new byte[length];
            if (width == sourceWidth) Buffer.BlockCopy(pixels, 0, buffer, 0, length);
            else PixelConvert.Downscale(pixels, sourceWidth, sourceHeight, buffer, width, height);
            lock (_lock) _ready.Enqueue((buffer, width, height, time));
        }

        public void Reschedule()
        {
            lock (_lock) _scheduled = false;
        }

        public bool TryTake(double now, double tick, out (byte[] Pixels, int Width, int Height, int Time) frame)
        {
            double tolerance = tick / 2;
            lock (_lock)
            {
                if (!_ready.TryPeek(out frame)) return false;

                double due = _scheduled && Follows(_lastTime, frame.Time, out int gap) ? _lastDue + gap : now;
                if (due > now + tolerance)
                {
                    frame = default;
                    return false;
                }
                _ready.Dequeue();
                if (now > due + tolerance) due = now;
                else due += (now - due) * 0.1;

                bool skip = _ready.Count > MaxBacklog;
                _minSpare = Math.Min(_minSpare, _ready.Count);
                if (++_shown >= SpareWindow)
                {
                    skip |= _minSpare >= 2;
                    _shown = 0;
                    _minSpare = int.MaxValue;
                }
                if (skip && _ready.Count > 0)
                {
                    _free.Push(frame.Pixels);
                    frame = _ready.Dequeue();
                    due = now;
                }

                _scheduled = true;
                _lastTime = frame.Time;
                _lastDue = due;
                return true;
            }
        }

        private static bool Follows(int previous, int next, out int gap)
        {
            gap = unchecked(next - previous);
            return gap >= 0 && gap <= MaxGapMs;
        }

        public void Return(byte[] pixels)
        {
            lock (_lock)
            {
                if (_free.Count < Depth) _free.Push(pixels);
            }
        }
    }
}
