using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Cindra.Core;

namespace Cindra.Media
{
    public class ScreenReceiverService : IDisposable
    {
        private sealed class StripAssembly
        {
            public byte[][] Chunks = Array.Empty<byte[]>();
            public int DataChunks;
            public int Received;
            public int Length;
            public long CreatedTick;
        }

        private sealed record CompletedStrip(ushort FrameId, int Width, int Height, int Strip, int StripsInFrame, byte[] Jpeg);

        private sealed record VideoFrame(ushort FrameId, int Width, int Height, bool IsKey, int Time, byte[] Data);

        private sealed class VideoAssembly
        {
            public byte[][] Chunks = Array.Empty<byte[]>();
            public int DataChunks;
            public int Received;
            public int Length;
            public long CreatedTick;
        }

        private const int MissingFrameMs = 350;
        private const int ReorderMs = 25;
        private const int ResendEveryMs = 70;
        private const int KeyRequestMs = 500;

        private sealed class StreamState
        {
            public readonly Dictionary<(ushort Frame, byte Strip), StripAssembly> Pending = new();
            public readonly Dictionary<byte, (ushort Frame, long Tick)> Completed = new();
            public readonly Queue<CompletedStrip> Ready = new();

            public bool HasSequence;
            public ushort HighestSequence;
            public int Expected;
            public int Received;
            public long TransitSum;
            public int TransitMin;
            public readonly Queue<int> TransitHistory = new();

            public readonly Dictionary<ushort, VideoAssembly> Assembling = new();
            public readonly Dictionary<ushort, VideoFrame> Complete = new();
            public readonly Queue<VideoFrame> ToDecode = new();
            public ushort NextFrame;
            public bool NeedKey = true;
            public long BlockedSince;
            public long LastDelivered;
            public long LastKeyRequest = Environment.TickCount64;
            public long LastResendRequest;

            public H264Decoder? Decoder;
            public byte[]? Canvas;
            public int Width;
            public int Height;
            public ushort FrameId;
            public int FrameTime;
            public int StripsApplied;
            public bool Dirty;
            public long AppliedTick;
        }

        private readonly ConcurrentDictionary<byte, StreamState> _streams = new();
        private readonly AutoResetEvent _decodeSignal = new(false);
        private readonly CancellationTokenSource _cts = new();

        public event Action<byte, byte[], int, int>? OnFrameReady;
        public int FrameTime { get; private set; }
        public event Action<byte>? OnKeyFrameNeeded;
        public event Action<byte, ushort, ushort[]>? OnResendNeeded;
        private readonly ConcurrentQueue<StreamState> _retired = new();
        public event Action<byte, int, int>? OnFeedback;

        public ScreenReceiverService()
        {
            Task.Factory.StartNew(() => DecodeWorkerLoop(_cts.Token), TaskCreationOptions.LongRunning);
        }

        private const int StoppedStreamGraceMs = 1000;
        private readonly ConcurrentDictionary<byte, long> _stoppedUntil = new();

        public void RemoveStream(byte senderId)
        {
            _stoppedUntil[senderId] = Environment.TickCount64 + StoppedStreamGraceMs;
            if (_streams.TryRemove(senderId, out var state)) _retired.Enqueue(state);
        }

        public bool IsStreamStopped(byte senderId) =>
            _stoppedUntil.TryGetValue(senderId, out long until) && Environment.TickCount64 < until;

        public void ClearAll()
        {
            foreach (var key in _streams.Keys)
                if (_streams.TryRemove(key, out var state)) _retired.Enqueue(state);
            _stoppedUntil.Clear();
        }

        private static bool IsNewer(ushort candidate, ushort reference) => (short)(candidate - reference) > 0;

        public void ProcessChunk(byte[] packet)
        {
            if (packet.Length <= ScreenPacket.HeaderSize) return;

            byte senderId = packet[1];
            ushort sequence = BitConverter.ToUInt16(packet, 2);
            ushort frameId = BitConverter.ToUInt16(packet, 4);
            int timestamp = BitConverter.ToInt32(packet, 6);
            int width = BitConverter.ToUInt16(packet, 10);
            int height = BitConverter.ToUInt16(packet, 12);
            byte strip = packet[14];
            int chunk = packet[15];
            int dataChunks = packet[16];
            int stripsInFrame = packet[17];
            int length = BitConverter.ToInt32(packet, 18);

            if (width < 2 || height < 2 || width > ScreenPacket.MaxDimension || height > ScreenPacket.MaxDimension) return;
            if (strip >= ScreenPacket.StripCount(height)) return;
            if (dataChunks <= 0 || dataChunks > ScreenPacket.MaxDataChunks) return;
            if (length <= (dataChunks - 1) * ScreenPacket.MaxPayload || length > dataChunks * ScreenPacket.MaxPayload) return;
            int total = dataChunks + ScreenPacket.ParityCount(dataChunks);
            if (chunk >= total) return;
            if (packet.Length - ScreenPacket.HeaderSize != ScreenPacket.PayloadLength(length, dataChunks, chunk)) return;
            if (IsStreamStopped(senderId)) return;

            var state = _streams.GetOrAdd(senderId, _ => new StreamState());
            long now = Environment.TickCount64;

            lock (state)
            {
                Measure(state, sequence, unchecked(Environment.TickCount - timestamp));

                if (state.Completed.TryGetValue(strip, out var done) && now - done.Tick < 2000 && !IsNewer(frameId, done.Frame))
                    return;

                var key = (frameId, strip);
                if (!state.Pending.TryGetValue(key, out var assembly))
                {
                    if (state.Pending.Count > 128) DropStale(state, now);
                    assembly = new StripAssembly
                    {
                        Chunks = new byte[total][],
                        DataChunks = dataChunks,
                        Length = length,
                        CreatedTick = now
                    };
                    state.Pending[key] = assembly;
                }

                if (assembly.DataChunks != dataChunks || assembly.Length != length || assembly.Chunks[chunk] != null)
                    return;

                var payload = new byte[packet.Length - ScreenPacket.HeaderSize];
                Buffer.BlockCopy(packet, ScreenPacket.HeaderSize, payload, 0, payload.Length);
                assembly.Chunks[chunk] = payload;
                if (chunk < dataChunks) assembly.Received++;

                Recover(assembly, chunk < dataChunks ? chunk / ScreenPacket.GroupSize : chunk - dataChunks);
                if (assembly.Received < dataChunks) return;

                var jpeg = new byte[length];
                for (int i = 0; i < dataChunks; i++)
                    Buffer.BlockCopy(assembly.Chunks[i], 0, jpeg, i * ScreenPacket.MaxPayload, assembly.Chunks[i].Length);

                state.Pending.Remove(key);
                state.Completed[strip] = (frameId, now);
                state.Ready.Enqueue(new CompletedStrip(frameId, width, height, strip, stripsInFrame, jpeg));
                while (state.Ready.Count > 128) state.Ready.Dequeue();
            }

            _decodeSignal.Set();
        }

        public void ProcessVideo(byte[] packet)
        {
            if (packet.Length <= VideoPacket.HeaderSize) return;

            byte senderId = packet[1];
            ushort sequence = BitConverter.ToUInt16(packet, 2);
            ushort frameId = BitConverter.ToUInt16(packet, 4);
            int timestamp = BitConverter.ToInt32(packet, 6);
            int width = BitConverter.ToUInt16(packet, 10);
            int height = BitConverter.ToUInt16(packet, 12);
            bool isKey = packet[14] == 1;
            int chunk = BitConverter.ToUInt16(packet, 16);
            int dataChunks = BitConverter.ToUInt16(packet, 18);
            int length = BitConverter.ToInt32(packet, 20);

            if (width < 2 || height < 2 || width > ScreenPacket.MaxDimension || height > ScreenPacket.MaxDimension) return;
            if (((width | height) & 1) != 0) return;
            if (dataChunks <= 0 || dataChunks > VideoPacket.MaxDataChunks) return;
            if (length <= (dataChunks - 1) * VideoPacket.MaxPayload || length > dataChunks * VideoPacket.MaxPayload) return;
            int groups = VideoPacket.GroupCount(dataChunks);
            if (chunk >= dataChunks + groups) return;
            if (packet.Length - VideoPacket.HeaderSize != VideoPacket.PayloadLength(length, dataChunks, chunk)) return;
            if (IsStreamStopped(senderId)) return;

            var state = _streams.GetOrAdd(senderId, _ => new StreamState());
            long now = Environment.TickCount64;

            lock (state)
            {
                Measure(state, sequence, unchecked(Environment.TickCount - timestamp));

                bool old = !state.NeedKey && !IsNewer(frameId, unchecked((ushort)(state.NextFrame - 1)));
                if (old && !(isKey && now - state.LastDelivered > 1000)) return;
                if (state.Complete.ContainsKey(frameId)) return;

                if (!state.Assembling.TryGetValue(frameId, out var assembly))
                {
                    if (state.Assembling.Count > 64) DropStaleVideo(state, now);
                    assembly = new VideoAssembly
                    {
                        Chunks = new byte[dataChunks + groups][],
                        DataChunks = dataChunks,
                        Length = length,
                        CreatedTick = now
                    };
                    state.Assembling[frameId] = assembly;
                }

                if (assembly.DataChunks != dataChunks || assembly.Length != length || assembly.Chunks[chunk] != null)
                    return;

                var payload = new byte[packet.Length - VideoPacket.HeaderSize];
                Buffer.BlockCopy(packet, VideoPacket.HeaderSize, payload, 0, payload.Length);
                assembly.Chunks[chunk] = payload;
                if (chunk < dataChunks) assembly.Received++;

                RecoverVideo(assembly, chunk < dataChunks ? chunk % groups : chunk - dataChunks);
                if (assembly.Received < dataChunks) return;

                var data = new byte[length];
                for (int i = 0; i < dataChunks; i++)
                    Buffer.BlockCopy(assembly.Chunks[i], 0, data, i * VideoPacket.MaxPayload, assembly.Chunks[i].Length);

                state.Assembling.Remove(frameId);
                int captureTime = BitConverter.ToInt32(packet, 24);
                state.Complete[frameId] = new VideoFrame(frameId, width, height, isKey, captureTime, data);
                Deliver(state, now);
            }

            _decodeSignal.Set();
        }

        private static void RecoverVideo(VideoAssembly assembly, int group)
        {
            byte[]? parity = assembly.Chunks[assembly.DataChunks + group];
            if (parity == null) return;

            int groups = VideoPacket.GroupCount(assembly.DataChunks);
            int missing = -1;
            for (int i = group; i < assembly.DataChunks; i += groups)
            {
                if (assembly.Chunks[i] != null) continue;
                if (missing >= 0) return;
                missing = i;
            }
            if (missing < 0) return;

            var restored = (byte[])parity.Clone();
            for (int i = group; i < assembly.DataChunks; i += groups)
            {
                if (i != missing)
                    ScreenPacket.Xor(restored, 0, assembly.Chunks[i], 0, assembly.Chunks[i].Length);
            }

            Array.Resize(ref restored, VideoPacket.PayloadLength(assembly.Length, assembly.DataChunks, missing));
            assembly.Chunks[missing] = restored;
            assembly.Received++;
        }

        private static void Deliver(StreamState state, long now)
        {
            while (true)
            {
                if (!state.NeedKey && state.Complete.Remove(state.NextFrame, out var next))
                {
                    Queue(state, next, now);
                    continue;
                }

                VideoFrame? key = null;
                foreach (var frame in state.Complete.Values)
                {
                    if (frame.IsKey && (key == null || IsNewer(frame.FrameId, key.FrameId))) key = frame;
                }
                if (key == null) break;

                foreach (var id in state.Complete.Keys.Where(id => !IsNewer(id, key.FrameId)).ToList())
                    state.Complete.Remove(id);
                Queue(state, key, now);
            }

            if (state.Complete.Count == 0) state.BlockedSince = 0;
            else if (state.BlockedSince == 0) state.BlockedSince = now;
        }

        private static void Queue(StreamState state, VideoFrame frame, long now)
        {
            state.ToDecode.Enqueue(frame);
            state.NextFrame = unchecked((ushort)(frame.FrameId + 1));
            state.NeedKey = false;
            state.BlockedSince = 0;
            state.LastDelivered = now;
        }

        private static void WaitForKey(StreamState state)
        {
            state.NeedKey = true;
            state.ToDecode.Clear();
            state.BlockedSince = 0;
            state.LastKeyRequest = 0;
        }

        private static void DropStaleVideo(StreamState state, long now)
        {
            foreach (var id in state.Assembling.Where(kv => now - kv.Value.CreatedTick > 1000).Select(kv => kv.Key).ToList())
                state.Assembling.Remove(id);
            if (state.Assembling.Count > 64) state.Assembling.Clear();
            if (state.Complete.Count > 90) state.Complete.Clear();
        }

        private static List<(ushort Frame, ushort[] Chunks)>? Missing(StreamState state, long now)
        {
            if (state.NeedKey || now - state.LastResendRequest < ResendEveryMs) return null;

            bool blocked = state.BlockedSince != 0 && now - state.BlockedSince >= ReorderMs;
            bool stuck = state.Assembling.TryGetValue(state.NextFrame, out var current) && now - current.CreatedTick >= ReorderMs * 2;
            if (!blocked && !stuck) return null;

            var missing = new List<(ushort, ushort[])>();
            for (int offset = 0; offset < 8 && missing.Count < 4; offset++)
            {
                ushort frame = unchecked((ushort)(state.NextFrame + offset));
                if (state.Complete.ContainsKey(frame)) continue;

                if (state.Assembling.TryGetValue(frame, out var assembly))
                {
                    var chunks = Enumerable.Range(0, assembly.DataChunks).Where(i => assembly.Chunks[i] == null).Select(i => (ushort)i);
                    missing.Add((frame, chunks.ToArray()));
                }
                else if (state.Complete.Keys.Any(id => IsNewer(id, frame)))
                {
                    missing.Add((frame, Array.Empty<ushort>()));
                }
            }
            if (missing.Count == 0) return null;

            state.LastResendRequest = now;
            return missing;
        }

        private void DecodeVideo(byte senderId, StreamState state)
        {
            List<(ushort Frame, ushort[] Chunks)>? missing;
            lock (state) missing = Missing(state, Environment.TickCount64);
            if (missing != null)
            {
                foreach (var (frame, chunks) in missing)
                {
                    try { OnResendNeeded?.Invoke(senderId, frame, chunks); }
                    catch (Exception ex) { Trace.TraceWarning($"[ScreenReceiver] Resend request failed: {ex.Message}"); }
                }
            }

            bool askForKey = false;
            while (true)
            {
                VideoFrame? frame;
                bool present;
                long now = Environment.TickCount64;
                lock (state)
                {
                    if (state.BlockedSince != 0 && now - state.BlockedSince > MissingFrameMs && !state.NeedKey) WaitForKey(state);
                    if (state.ToDecode.Count > 45) WaitForKey(state);

                    if (state.NeedKey && (state.Assembling.Count > 0 || state.Complete.Count > 0 || state.LastDelivered > 0)
                        && now - state.LastKeyRequest >= KeyRequestMs)
                    {
                        state.LastKeyRequest = now;
                        DropStaleVideo(state, now);
                        askForKey = true;
                    }

                    if (!state.ToDecode.TryDequeue(out frame)) break;
                    present = state.ToDecode.Count < 3;
                }

                try
                {
                    state.Decoder ??= new H264Decoder();
                    if (state.Canvas == null || state.Width != frame.Width || state.Height != frame.Height)
                        Resize(state, frame.Width, frame.Height);

                    state.FrameTime = frame.Time;
                    if (state.Decoder.Decode(frame.Data, frame.Data.Length, present ? state.Canvas : null, state.Width, state.Height))
                        Present(senderId, state);
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning($"[ScreenReceiver] Video decode failed: {ex.Message}");
                    state.Decoder?.Dispose();
                    state.Decoder = null;
                    lock (state) WaitForKey(state);
                    break;
                }
            }

            if (askForKey)
            {
                try { OnKeyFrameNeeded?.Invoke(senderId); }
                catch (Exception ex) { Trace.TraceWarning($"[ScreenReceiver] Key frame request failed: {ex.Message}"); }
            }
        }

        private static void Recover(StripAssembly assembly, int group)
        {
            byte[]? parity = assembly.Chunks[assembly.DataChunks + group];
            if (parity == null) return;

            int first = group * ScreenPacket.GroupSize;
            int last = Math.Min(first + ScreenPacket.GroupSize, assembly.DataChunks);
            int missing = -1;
            for (int i = first; i < last; i++)
            {
                if (assembly.Chunks[i] != null) continue;
                if (missing >= 0) return;
                missing = i;
            }
            if (missing < 0) return;

            var restored = (byte[])parity.Clone();
            for (int i = first; i < last; i++)
            {
                if (i != missing)
                    ScreenPacket.Xor(restored, 0, assembly.Chunks[i], 0, assembly.Chunks[i].Length);
            }

            Array.Resize(ref restored, ScreenPacket.PayloadLength(assembly.Length, assembly.DataChunks, missing));
            assembly.Chunks[missing] = restored;
            assembly.Received++;
        }

        private static void DropStale(StreamState state, long now)
        {
            foreach (var key in state.Pending.Where(kv => now - kv.Value.CreatedTick > 1000).Select(kv => kv.Key).ToList())
                state.Pending.Remove(key);
            if (state.Pending.Count > 128) state.Pending.Clear();
        }

        private static void Measure(StreamState state, ushort sequence, int transit)
        {
            if (!state.HasSequence)
            {
                state.HasSequence = true;
                state.HighestSequence = sequence;
                state.Expected++;
            }
            else
            {
                int advance = (short)(sequence - state.HighestSequence);
                if (advance > 0)
                {
                    state.Expected += advance < 5000 ? advance : 1;
                    state.HighestSequence = sequence;
                }
                else if (advance < -5000)
                {
                    state.HighestSequence = sequence;
                    state.Expected++;
                }
            }

            if (state.Received == 0 || unchecked(transit - state.TransitMin) < 0) state.TransitMin = transit;
            state.Received++;
            state.TransitSum += transit;
        }

        private void ReportFeedback()
        {
            foreach (var kv in _streams)
            {
                var state = kv.Value;
                int loss, delay;
                lock (state)
                {
                    DropStale(state, Environment.TickCount64);
                    if (state.Received == 0) continue;

                    state.TransitHistory.Enqueue(state.TransitMin);
                    while (state.TransitHistory.Count > 30) state.TransitHistory.Dequeue();

                    int baseline = state.TransitHistory.Min();
                    delay = (int)Math.Clamp(state.TransitSum / state.Received - baseline, 0, ushort.MaxValue);
                    loss = state.Expected > state.Received ? (state.Expected - state.Received) * 1000 / state.Expected : 0;

                    state.Expected = 0;
                    state.Received = 0;
                    state.TransitSum = 0;
                }

                try { OnFeedback?.Invoke(kv.Key, loss, delay); }
                catch (Exception ex) { Trace.TraceWarning($"[ScreenReceiver] Feedback failed: {ex.Message}"); }
            }
        }

        private void DecodeWorkerLoop(CancellationToken ct)
        {
            long lastFeedback = Environment.TickCount64;

            while (!ct.IsCancellationRequested)
            {
                _decodeSignal.WaitOne(15);
                if (ct.IsCancellationRequested) break;

                foreach (var kv in _streams)
                {
                    var state = kv.Value;
                    while (true)
                    {
                        CompletedStrip? strip;
                        lock (state)
                        {
                            if (!state.Ready.TryDequeue(out strip)) break;
                        }
                        Apply(kv.Key, state, strip);
                    }

                    DecodeVideo(kv.Key, state);

                    if (state.Dirty && Environment.TickCount64 - state.AppliedTick > 100)
                        Present(kv.Key, state);
                }

                while (_retired.TryDequeue(out var removed))
                {
                    removed.Decoder?.Dispose();
                    removed.Decoder = null;
                }

                if (Environment.TickCount64 - lastFeedback >= 1000)
                {
                    lastFeedback = Environment.TickCount64;
                    ReportFeedback();
                }
            }

            foreach (var state in _streams.Values.Concat(_retired)) state.Decoder?.Dispose();
        }

        private void Apply(byte senderId, StreamState state, CompletedStrip strip)
        {
            try
            {
                if (state.Canvas == null || state.Width != strip.Width || state.Height != strip.Height)
                    Resize(state, strip.Width, strip.Height);

                if (state.Dirty && state.FrameId != strip.FrameId)
                    Present(senderId, state);
                if (state.FrameId != strip.FrameId)
                {
                    state.FrameId = strip.FrameId;
                    state.StripsApplied = 0;
                }

                using var ms = new MemoryStream(strip.Jpeg, writable: false);
                using var bmp = new Bitmap(ms);

                int y = strip.Strip * ScreenPacket.StripHeight;
                if (bmp.Width != state.Width || bmp.Height != Math.Min(ScreenPacket.StripHeight, state.Height - y)) return;

                var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                try
                {
                    Marshal.Copy(data.Scan0, state.Canvas!, y * state.Width * 4, bmp.Width * bmp.Height * 4);
                }
                finally
                {
                    bmp.UnlockBits(data);
                }

                state.Dirty = true;
                state.FrameTime = FrameQueue.ClockMs;
                state.AppliedTick = Environment.TickCount64;
                if (++state.StripsApplied >= strip.StripsInFrame)
                    Present(senderId, state);
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"[ScreenReceiver] Frame decode failed: {ex.Message}");
            }
        }

        private static void Resize(StreamState state, int width, int height)
        {
            var canvas = new byte[width * height * 4];
            if (state.Canvas != null)
            {
                for (int y = 0; y < height; y++)
                {
                    int srcRow = y * state.Height / height * state.Width * 4;
                    for (int x = 0; x < width; x++)
                        Buffer.BlockCopy(state.Canvas, srcRow + x * state.Width / width * 4, canvas, (y * width + x) * 4, 4);
                }
            }
            state.Canvas = canvas;
            state.Width = width;
            state.Height = height;
        }

        private void Present(byte senderId, StreamState state)
        {
            state.Dirty = false;
            if (state.Canvas == null) return;

            FrameTime = state.FrameTime;
            try { OnFrameReady?.Invoke(senderId, state.Canvas, state.Width, state.Height); }
            catch (Exception ex) { Trace.TraceWarning($"[ScreenReceiver] Frame display failed: {ex.Message}"); }
        }

        public void Dispose()
        {
            _cts.Cancel();
            _decodeSignal.Set();
        }
    }
}
