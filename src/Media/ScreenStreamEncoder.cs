using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using Cindra.Core;

namespace Cindra.Media
{
    internal sealed class StreamCounters
    {
        public ushort FrameId;
        public ushort Sequence;
    }

    internal sealed class ScreenStreamEncoder : IScreenEncoder
    {
        private const int RefreshMs = 6000;
        private const int RepeatMs = 300;

        private struct Strip
        {
            public ulong Hash;
            public long SentTick;
            public bool Sent;
            public bool RepeatPending;
        }

        private static readonly ImageCodecInfo JpegCodec =
            ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);

        private readonly StreamRateController _rate;
        private readonly StreamCounters _counters;
        private readonly byte _senderId;
        private readonly Action<byte[]> _send;

        private readonly MemoryStream _jpeg = new(65536);
        private readonly EncoderParameters _encoderParams = new(1);
        private Strip[] _strips = Array.Empty<Strip>();
        private int _width;
        private int _height;
        private long _lastFrameTick;
        private IntPtr _scaled;
        private int _scaledBytes;

        private readonly AutoResetEvent _signal = new(false);
        private readonly Thread _sender;
        private List<byte[]>? _outbox;
        private volatile bool _sending;
        private volatile bool _stopped;

        public ScreenStreamEncoder(StreamRateController rate, StreamCounters counters, byte senderId, Action<byte[]> send)
        {
            _rate = rate;
            _counters = counters;
            _senderId = senderId;
            _send = send;
            _sender = new Thread(SendLoop) { IsBackground = true, Name = "ScreenSender" };
            _sender.Start();
        }

        public void Submit(IntPtr pixels, int width, int height, long presetQuality, int presetFps,
                           int? captureTime = null)
        {
            if (_sending || _stopped) return;

            long now = Environment.TickCount64;
            _rate.Tune(now);
            if (now - _lastFrameTick < 1000 / Math.Max(1, presetFps) - 2) return;

            double scale = _rate.Scale;
            if (scale < 1.0)
            {
                int w = (int)(width * scale) & ~1;
                int h = (int)(height * scale) & ~1;
                pixels = Downscale(pixels, width, height, w, h);
                width = w;
                height = h;
            }

            if (_rate.ConsumeRefresh() || width != _width || height != _height)
            {
                _width = width;
                _height = height;
                _strips = new Strip[ScreenPacket.StripCount(height)];
            }

            var hashes = new ulong[_strips.Length];
            var selected = new List<int>();
            bool contentChanged = false;
            int oldest = -1;

            for (int i = 0; i < _strips.Length; i++)
            {
                int y = i * ScreenPacket.StripHeight;
                int rows = Math.Min(ScreenPacket.StripHeight, height - y);
                hashes[i] = Hash(pixels + y * width * 4, rows * width * 4);

                ref Strip strip = ref _strips[i];
                if (!strip.Sent || hashes[i] != strip.Hash)
                {
                    selected.Add(i);
                    contentChanged = true;
                }
                else if (strip.RepeatPending && now - strip.SentTick >= RepeatMs)
                {
                    selected.Add(i);
                }
                else if (now - strip.SentTick >= RefreshMs && (oldest < 0 || strip.SentTick < _strips[oldest].SentTick))
                {
                    oldest = i;
                }
            }

            if (oldest >= 0) selected.Add(oldest);
            if (selected.Count == 0) return;

            _lastFrameTick = now;
            _counters.FrameId++;

            var packets = new List<byte[]>();
            long quality = _rate.Quality(presetQuality);
            foreach (int i in selected)
            {
                int y = i * ScreenPacket.StripHeight;
                int rows = Math.Min(ScreenPacket.StripHeight, height - y);
                int length = Encode(pixels + y * width * 4, width, rows, quality);
                if (length == 0) continue;

                ScreenPacket.Packetize(packets, _senderId, _counters.FrameId, width, height, i, _jpeg.GetBuffer(), length);

                ref Strip strip = ref _strips[i];
                strip.RepeatPending = !strip.Sent || hashes[i] != strip.Hash;
                strip.Hash = hashes[i];
                strip.Sent = true;
                strip.SentTick = now;
            }

            if (packets.Count == 0) return;

            int stripsInFrame = packets.Select(p => p[14]).Distinct().Count();
            int bytes = 0;
            foreach (var packet in packets)
            {
                packet[17] = (byte)stripsInFrame;
                bytes += packet.Length + 28;
            }

            _rate.OnFrame(bytes, contentChanged);
            _outbox = packets;
            _sending = true;
            _signal.Set();
        }

        private int Encode(IntPtr pixels, int width, int rows, long quality)
        {
            using var bmp = new Bitmap(width, rows, width * 4, PixelFormat.Format32bppRgb, pixels);
            while (true)
            {
                _encoderParams.Param[0]?.Dispose();
                _encoderParams.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
                _jpeg.Position = 0;
                _jpeg.SetLength(0);
                bmp.Save(_jpeg, JpegCodec, _encoderParams);

                if (_jpeg.Length <= ScreenPacket.MaxStripBytes) return (int)_jpeg.Length;
                if (quality <= 10) return 0;
                quality = Math.Max(10, quality - 15);
            }
        }

        private void SendLoop()
        {
            long frequency = Stopwatch.Frequency;
            long next = 0;

            while (true)
            {
                _signal.WaitOne();
                if (_stopped) return;

                foreach (var packet in _outbox!)
                {
                    long now = Stopwatch.GetTimestamp();
                    next = Math.Max(next, now - frequency * 4 / 1000);
                    while (next - now > frequency / 1000 && !_stopped)
                    {
                        Thread.Sleep(1);
                        now = Stopwatch.GetTimestamp();
                    }
                    if (_stopped) return;

                    ScreenPacket.Stamp(packet, _counters.Sequence++, Environment.TickCount);
                    try { _send(packet); }
                    catch (Exception ex) { Trace.TraceWarning($"[ScreenSender] Send failed: {ex.Message}"); }

                    next += (long)((packet.Length + 28) * 8.0 / _rate.BitsPerSecond * frequency);
                }

                _sending = false;
            }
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

        private unsafe IntPtr Downscale(IntPtr source, int srcW, int srcH, int dstW, int dstH)
        {
            int needed = dstW * dstH * 4;
            if (needed != _scaledBytes)
            {
                if (_scaled != IntPtr.Zero) Marshal.FreeHGlobal(_scaled);
                _scaled = Marshal.AllocHGlobal(needed);
                _scaledBytes = needed;
            }

            uint* src = (uint*)source;
            uint* dst = (uint*)_scaled;
            for (int y = 0; y < dstH; y++)
            {
                uint* row = src + (long)(y * srcH / dstH) * srcW;
                for (int x = 0; x < dstW; x++)
                    *dst++ = row[x * srcW / dstW];
            }
            return _scaled;
        }

        public void Dispose()
        {
            if (_stopped) return;
            _stopped = true;
            _signal.Set();
            _sender.Join(1000);
            _jpeg.Dispose();
            _encoderParams.Dispose();
            if (_scaled != IntPtr.Zero) Marshal.FreeHGlobal(_scaled);
            _scaled = IntPtr.Zero;
        }
    }
}
