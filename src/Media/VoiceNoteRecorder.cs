using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Cindra.Media
{
    public partial class AudioService
    {
        public sealed class VoiceNoteRecorder : IDisposable
        {
            public static readonly TimeSpan MaxDuration = TimeSpan.FromMinutes(5);
            private const int BytesPerSecond = SampleRate * Channels * (BitsPerSample / 8);
            private const int HeaderBytes = 44;
            private const int ChunkBytes = BytesPerSecond / 20;
            private const int ChunkCount = 6;
            private const int HeaderDone = 1;
            private const int CallbackEvent = 0x00050000;

            private readonly WaveHdr[] _headers = GC.AllocateArray<WaveHdr>(ChunkCount, pinned: true);
            private readonly MemoryStream _pcm = new();
            private readonly AutoResetEvent _bufferDone = new(false);
            private IntPtr _device;
            private Thread? _reader;
            private volatile bool _stopping;
            private int _recordedBytes;
            private volatile int _peak;
            private readonly Stopwatch _clock = new();
            private long _delayTicks;
            private IVoiceFilter? _filter;

            public TimeSpan Delay => TimeSpan.FromTicks(Interlocked.Read(ref _delayTicks))
                + (_filter?.Latency ?? TimeSpan.Zero);

            public TimeSpan Duration => TimeSpan.FromSeconds(Volatile.Read(ref _recordedBytes) / (double)BytesPerSecond);
            public float Level => _peak / 32768f;
            public bool IsFull => Duration >= MaxDuration;

            public bool Start(int deviceId, bool noiseSuppression = false)
            {
                _filter = noiseSuppression ? VoiceFilter.Create() : null;
                var format = new WaveFormat
                {
                    wFormatTag = 1,
                    nChannels = Channels,
                    nSamplesPerSec = SampleRate,
                    wBitsPerSample = BitsPerSample,
                    nBlockAlign = Channels * (BitsPerSample / 8),
                    nAvgBytesPerSec = BytesPerSecond
                };

                if (waveInOpen(out _device, deviceId, ref format, _bufferDone.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, CallbackEvent) != 0)
                {
                    _device = IntPtr.Zero;
                    return false;
                }

                int size = Marshal.SizeOf<WaveHdr>();
                for (int i = 0; i < ChunkCount; i++)
                {
                    _headers[i] = new WaveHdr { lpData = Marshal.AllocHGlobal(ChunkBytes), dwBufferLength = ChunkBytes };
                    waveInPrepareHeader(_device, ref _headers[i], size);
                    waveInAddBuffer(_device, ref _headers[i], size);
                }

                if (waveInStart(_device) != 0)
                {
                    Close();
                    return false;
                }

                _clock.Start();
                _reader = new Thread(ReadLoop) { IsBackground = true, Name = "Voice note" };
                _reader.Start();
                return true;
            }

            private void ReadLoop()
            {
                var chunk = new byte[ChunkBytes];
                int next = 0;
                while (!_stopping)
                {
                    _bufferDone.WaitOne(100);
                    while (!_stopping && (Volatile.Read(ref _headers[next].dwFlags) & HeaderDone) != 0)
                    {
                        Take(next, chunk);
                        waveInAddBuffer(_device, ref _headers[next], Marshal.SizeOf<WaveHdr>());
                        next = (next + 1) % ChunkCount;
                    }
                }

                waveInReset(_device);
                for (int i = 0; i < ChunkCount; i++, next = (next + 1) % ChunkCount)
                {
                    if ((_headers[next].dwFlags & HeaderDone) != 0) Take(next, chunk);
                }
            }

            private void Take(int index, byte[] chunk)
            {
                int count = Math.Min(_headers[index].dwBytesRecorded, ChunkBytes);
                count = (int)Math.Min(count, (long)(MaxDuration.TotalSeconds * BytesPerSecond) - _pcm.Length);
                if (count <= 0) return;

                if (_pcm.Length == 0)
                {
                    long delay = _clock.Elapsed.Ticks - TimeSpan.TicksPerSecond * count / BytesPerSecond;
                    Interlocked.Exchange(ref _delayTicks, Math.Clamp(delay, 0, TimeSpan.TicksPerSecond));
                }

                Marshal.Copy(_headers[index].lpData, chunk, 0, count);
                _filter?.Process(chunk, count);
                _pcm.Write(chunk, 0, count);
                Volatile.Write(ref _recordedBytes, (int)_pcm.Length);

                int peak = 0;
                for (int i = 0; i + 1 < count; i += 2)
                    peak = Math.Max(peak, Math.Abs((int)BitConverter.ToInt16(chunk, i)));
                _peak = peak;
            }

            public byte[]? Stop()
            {
                if (_device == IntPtr.Zero) return null;
                Close();
                return _pcm.Length > 0 ? ToWav(_pcm) : null;
            }

            private void Close()
            {
                if (_device == IntPtr.Zero) return;
                _stopping = true;
                _bufferDone.Set();
                _reader?.Join();
                waveInReset(_device);

                int size = Marshal.SizeOf<WaveHdr>();
                for (int i = 0; i < ChunkCount; i++)
                {
                    if (_headers[i].lpData == IntPtr.Zero) continue;
                    waveInUnprepareHeader(_device, ref _headers[i], size);
                    Marshal.FreeHGlobal(_headers[i].lpData);
                    _headers[i].lpData = IntPtr.Zero;
                }
                waveInClose(_device);
                _device = IntPtr.Zero;
            }

            public void Dispose()
            {
                Close();
                _bufferDone.Dispose();
            }

            private static byte[] ToWav(MemoryStream pcm)
            {
                var file = new MemoryStream(HeaderBytes + (int)pcm.Length);
                file.Write(Header((int)pcm.Length));
                pcm.WriteTo(file);
                return file.ToArray();
            }

            private static byte[] Header(int dataLength)
            {
                var file = new MemoryStream(HeaderBytes);
                var writer = new BinaryWriter(file, Encoding.ASCII);
                writer.Write("RIFF"u8);
                writer.Write(HeaderBytes - 8 + dataLength);
                writer.Write("WAVEfmt "u8);
                writer.Write(16);
                writer.Write((short)1);
                writer.Write((short)Channels);
                writer.Write(SampleRate);
                writer.Write(BytesPerSecond);
                writer.Write((short)(Channels * (BitsPerSample / 8)));
                writer.Write((short)BitsPerSample);
                writer.Write("data"u8);
                writer.Write(dataLength);
                return file.ToArray();
            }

            public static TimeSpan? ReadDuration(byte[] wav)
            {
                if (wav.Length < HeaderBytes || !wav.AsSpan(0, HeaderBytes).SequenceEqual(Header(wav.Length - HeaderBytes)))
                    return null;

                return TimeSpan.FromSeconds((wav.Length - HeaderBytes) / (double)BytesPerSecond);
            }
        }

        [DllImport("winmm.dll")] private static extern int waveInOpen(out IntPtr hwi, int uDeviceID, ref WaveFormat lpFormat, IntPtr hEvent, IntPtr dwInstance, int dwFlags);
    }
}
