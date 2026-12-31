using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using Cindra.Core;

namespace Cindra.Media
{
    internal interface IScreenEncoder : IDisposable
    {
        void Submit(IntPtr pixels, int width, int height, long presetQuality, int presetFps, int? captureTime = null);
    }

    internal sealed class VideoStreamEncoder : IScreenEncoder
    {
        private const double VideoShare = 0.75;
        private const int MinVideoBits = 400_000;
        private const int MaxVideoBits = 20_000_000;
        private const double MaxPacingBits = 40_000_000;
        private const double PacingFactor = 3;

        private const int FullSizeBits = 1_800_000;
        private const int HdSizeBits = 1_000_000;

        private const double MotionBitsPerPixel = 0.055;
        private const double MovingAbove = 0.30;
        private const double StillBelow = 0.15;

        private static readonly Lazy<bool> Supported = new(() =>
        {
            try
            {
                using var probe = new H264Encoder(640, 360, 30, 1_000_000);
                return true;
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"[VideoSender] H.264 unavailable, using JPEG: {ex.Message}");
                return false;
            }
        });

        public static bool IsSupported => Supported.Value;

        private readonly StreamRateController _rate;
        private readonly StreamCounters _counters;
        private readonly byte _senderId;
        private readonly Action<byte[]> _send;

        private readonly AutoResetEvent _frameReady = new(false);
        private readonly AutoResetEvent _packetsReady = new(false);
        private readonly ConcurrentQueue<List<byte[]>> _outbox = new();
        private readonly Thread _encoderThread;
        private readonly Thread _senderThread;
        private volatile bool _stopped;
        private int _queuedBytes;

        private const int HistoryFrames = 64;
        private readonly Dictionary<ushort, List<byte[]>> _history = new();
        private readonly Queue<ushort> _historyOrder = new();
        private readonly ConcurrentQueue<byte[]> _resends = new();

        private struct Frame
        {
            public IntPtr Pixels;
            public int Bytes, Width, Height, Fps, Time;
        }

        private readonly object _frameLock = new();
        private Frame _pending, _working;
        private bool _hasPending;

        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private double _credit = 1;
        private double _lastSubmit;
        private double _sourceMs;

        public VideoStreamEncoder(StreamRateController rate, StreamCounters counters, byte senderId, Action<byte[]> send)
        {
            _rate = rate;
            _counters = counters;
            _senderId = senderId;
            _send = send;
            _encoderThread = new Thread(EncodeLoop) { IsBackground = true, Name = "VideoEncoder", Priority = ThreadPriority.AboveNormal };
            _senderThread = new Thread(SendLoop) { IsBackground = true, Name = "VideoSender", Priority = ThreadPriority.AboveNormal };
            _encoderThread.Start();
            _senderThread.Start();
        }

        public unsafe void Submit(IntPtr pixels, int width, int height, long presetQuality, int presetFps,
                                  int? captureTime = null)
        {
            if (_stopped) return;

            int fps = Math.Clamp(presetFps, 1, 60);
            double now = _clock.Elapsed.TotalMilliseconds;
            _credit = Math.Min(1.75, _credit + (now - _lastSubmit) * fps * 1.02 / 1000.0);
            double gap = Math.Clamp(now - _lastSubmit, 1000.0 / fps, 100);
            _sourceMs = _sourceMs == 0 ? 1000.0 / fps : _sourceMs * 0.97 + gap * 0.03;
            _lastSubmit = now;
            if (_credit < 0.75) return;

            if (Volatile.Read(ref _queuedBytes) > Math.Max(200_000, _rate.BitsPerSecond / 8 * 0.3)) return;
            _credit -= 1;

            int bytes = width * height * 4;
            lock (_frameLock)
            {
                if (_stopped) return;
                if (bytes != _pending.Bytes)
                {
                    if (_pending.Pixels != IntPtr.Zero) Marshal.FreeHGlobal(_pending.Pixels);
                    _pending.Pixels = Marshal.AllocHGlobal(bytes);
                    _pending.Bytes = bytes;
                }
                Buffer.MemoryCopy((void*)pixels, (void*)_pending.Pixels, bytes, bytes);
                _pending.Width = width;
                _pending.Height = height;
                _pending.Fps = fps;
                _pending.Time = captureTime ?? FrameQueue.ClockMs;
                _hasPending = true;
            }
            _frameReady.Set();
        }

        private void EncodeLoop()
        {
            H264Encoder? encoder = null;
            int fps = 0, limit = 0;
            ulong lastHash = 0;
            int repeats = 0;
            long lastSent = 0, lastKey = 0, lastTierChange = 0;
            var motion = new MotionMeter();
            bool moving = false;

            try
            {
                while (true)
                {
                    _frameReady.WaitOne();
                    if (_stopped) return;

                    lock (_frameLock)
                    {
                        if (!_hasPending) continue;
                        (_pending, _working) = (_working, _pending);
                        _hasPending = false;
                    }

                    try
                    {
                        long now = Environment.TickCount64;
                        _rate.Tune(now);
                        int target = (int)Math.Clamp(_rate.BitsPerSecond * VideoShare, MinVideoBits, MaxVideoBits);

                        bool refresh = _rate.ConsumeRefresh() && now - lastKey >= 500;
                        ulong hash = Hash(_working.Pixels, _working.Bytes);
                        bool changed = hash != lastHash;

                        double amount = motion.Update(_working.Pixels, _working.Width, _working.Height);
                        moving = amount > (moving ? StillBelow : MovingAbove);
                        if (changed) repeats = 0;
                        else if (!refresh && repeats >= 3 && now - lastSent < 1000) continue;
                        else repeats++;
                        lastHash = hash;

                        double sourceFps = 1000.0 / _sourceMs;
                        int wanted = HeightFor(target, moving, _working.Width, _working.Height, sourceFps);
                        if (encoder == null) limit = wanted;
                        else if (wanted < limit && now - lastTierChange > 1500)
                        {
                            if (HeightFor(target * 1.1, moving, _working.Width, _working.Height, sourceFps) < limit)
                            {
                                limit = wanted;
                                lastTierChange = now;
                            }
                        }
                        else if (wanted > limit && now - lastTierChange > 5000)
                        {
                            int sure = HeightFor(target / 1.25, moving, _working.Width, _working.Height, sourceFps);
                            if (sure > limit)
                            {
                                limit = sure;
                                lastTierChange = now;
                            }
                        }

                        int maxHeight = limit;
                        int height = Math.Min(_working.Height, maxHeight) & ~1;
                        int width = (int)((long)_working.Width * height / _working.Height) & ~1;
                        if (width < 64 || height < 64) continue;

                        if (encoder == null || encoder.Width != width || encoder.Height != height || fps != _working.Fps)
                        {
                            encoder?.Dispose();
                            encoder = null;
                            fps = _working.Fps;
                            encoder = new H264Encoder(width, height, fps, target);
                            refresh = false;
                        }
                        else
                        {
                            encoder.SetBitrate(target);
                            if (refresh) encoder.RequestKeyFrame();
                        }

                        byte[]? data = encoder.Encode(_working.Pixels, _working.Width, _working.Height, out bool keyFrame, _sourceMs);
                        if (data == null) continue;

                        var packets = VideoPacket.Packetize(_senderId, ++_counters.FrameId, width, height, keyFrame, data,
                                                            _working.Time);
                        if (packets.Count == 0) continue;
                        Remember(_counters.FrameId, packets);

                        int size = 0;
                        foreach (var packet in packets) size += packet.Length + 28;
                        Interlocked.Add(ref _queuedBytes, size);
                        _rate.OnFrame(size, changed);
                        _outbox.Enqueue(packets);
                        _packetsReady.Set();
                        lastSent = now;
                        if (keyFrame) lastKey = now;
                    }
                    catch (Exception ex)
                    {
                        Trace.TraceWarning($"[VideoSender] Encode failed: {ex.Message}");
                        encoder?.Dispose();
                        encoder = null;
                    }

                }
            }
            finally
            {
                encoder?.Dispose();
            }
        }

        private static int HeightFor(double bits, bool moving, int sourceWidth, int sourceHeight, double fps)
        {
            if (!moving) return bits >= FullSizeBits ? sourceHeight : Math.Min(sourceHeight, bits >= HdSizeBits ? 720 : 540);

            foreach (int height in new[] { sourceHeight, 900, 720 })
            {
                if (height > sourceHeight) continue;
                double width = (double)sourceWidth * height / sourceHeight;
                if (width * height * fps * MotionBitsPerPixel <= bits) return height;
            }
            return Math.Min(sourceHeight, 540);
        }

        private sealed class MotionMeter
        {
            private const int Columns = 96, Rows = 54;
            private readonly uint[] _last = new uint[Columns * Rows];
            private double _average;
            private int _updates;

            public unsafe double Update(IntPtr pixels, int width, int height)
            {
                uint* source = (uint*)pixels;
                int changed = 0, i = 0;
                for (int row = 0; row < Rows; row++)
                {
                    uint* line = source + (long)((row * 2 + 1) * height / (Rows * 2)) * width;
                    for (int column = 0; column < Columns; column++, i++)
                    {
                        uint value = line[(column * 2 + 1) * width / (Columns * 2)] & 0x00F0F0F0;
                        if (value != _last[i]) changed++;
                        _last[i] = value;
                    }
                }
                double fraction = (double)changed / _last.Length;
                _average = ++_updates <= 1 ? 0 : _updates == 2 ? fraction : _average * 0.9 + fraction * 0.1;
                return _average;
            }
        }

        private void Remember(ushort frameId, List<byte[]> packets)
        {
            lock (_history)
            {
                _history[frameId] = packets;
                _historyOrder.Enqueue(frameId);
                while (_historyOrder.Count > HistoryFrames) _history.Remove(_historyOrder.Dequeue());
            }
        }

        public void Resend(ushort frameId, ushort[] chunks)
        {
            if (_stopped || _resends.Count > 400) return;

            List<byte[]>? packets;
            lock (_history)
            {
                if (!_history.TryGetValue(frameId, out packets)) return;
            }

            if (chunks.Length == 0)
            {
                foreach (var packet in packets) _resends.Enqueue((byte[])packet.Clone());
            }
            else
            {
                foreach (ushort chunk in chunks)
                    if (chunk < packets.Count) _resends.Enqueue((byte[])packets[chunk].Clone());
            }
            _packetsReady.Set();
        }

        private void SendLoop()
        {
            long frequency = Stopwatch.Frequency;
            long next = 0;

            while (true)
            {
                _packetsReady.WaitOne();
                if (_stopped) return;

                while (!_stopped)
                {
                    while (_resends.TryDequeue(out var again))
                        if (!SendPaced(again, ref next, frequency)) return;

                    if (!_outbox.TryDequeue(out var packets)) break;

                    foreach (var packet in packets)
                    {
                        while (_resends.TryDequeue(out var again))
                            if (!SendPaced(again, ref next, frequency)) return;

                        if (!SendPaced((byte[])packet.Clone(), ref next, frequency)) return;
                        Interlocked.Add(ref _queuedBytes, -(packet.Length + 28));
                    }
                }
            }
        }

        private bool SendPaced(byte[] packet, ref long next, long frequency)
        {
            long now = Stopwatch.GetTimestamp();
            next = Math.Max(next, now - frequency * 4 / 1000);
            while (next - now > frequency / 1000 && !_stopped)
            {
                Thread.Sleep(1);
                now = Stopwatch.GetTimestamp();
            }
            if (_stopped) return false;

            ScreenPacket.Stamp(packet, _counters.Sequence++, Environment.TickCount);
            try { _send(packet); }
            catch (Exception ex) { Trace.TraceWarning($"[VideoSender] Send failed: {ex.Message}"); }

            double pace = Math.Min(_rate.BitsPerSecond * PacingFactor, MaxPacingBits);
            next += (long)((packet.Length + 28) * 8.0 / pace * frequency);
            return true;
        }
        private static unsafe ulong Hash(IntPtr data, int bytes)
        {
            ulong* p = (ulong*)data;
            ulong* end = p + bytes / 8;
            ulong hash = 14695981039346656037UL;
            while (p < end)
                hash = BitOperations.RotateLeft(hash ^ *p++, 29) * 1099511628211UL;
            return hash;
        }

        public void Dispose()
        {
            if (_stopped) return;
            _stopped = true;
            _frameReady.Set();
            _packetsReady.Set();
            bool encoderDone = _encoderThread.Join(1000);
            _senderThread.Join(1000);
            if (!encoderDone) return;
            lock (_frameLock)
            {
                if (_pending.Pixels != IntPtr.Zero) Marshal.FreeHGlobal(_pending.Pixels);
                if (_working.Pixels != IntPtr.Zero) Marshal.FreeHGlobal(_working.Pixels);
                _pending = _working = default;
            }
        }
    }
}
