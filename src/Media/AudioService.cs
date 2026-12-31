using Microsoft.VisualBasic;
using Cindra.Core;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Cindra.Media
{
    public class AudioDeviceInfo
    {
        public int DeviceId { get; set; }
        public string Name { get; set; } = string.Empty;
        public override string ToString() => Name;
    }

    public partial class AudioService : IDisposable
    {
        public ConcurrentByteSet MutedStreamUsers { get; } = new();
        public byte SenderId { get; set; } = 1;
        public ConcurrentByteSet MutedUsers { get; } = new();

        private const int SampleRate = AudioCodec.CaptureRate;
        private const int BitsPerSample = 16;
        private const int Channels = 1;
        private const int BufferSize = AudioCodec.CaptureFrameBytes;
        private const int PlayBytes = AudioCodec.StereoFrameBytes;
        private const int BufferCount = 4;
        private const byte OwnVoiceSender = 0;
        private const PacketType MicTestSource = default;

        private const int OutBufferCount = 4;
        private const int TargetInFlight = 3;

        private sealed class Source
        {
            public readonly AudioJitterBuffer Buffer = new();
            private readonly PacketType _type;
            private readonly Resampler? _resampler;

            public Source(PacketType type)
            {
                _type = type;
                if (type != PacketType.StreamAdpcm) _resampler = new Resampler();
            }

            public short[] Decode(byte[] frame)
            {
                var pcm = new short[AudioCodec.PlaySamples * (_resampler == null ? 2 : 1)];
                if (_type == PacketType.StreamAdpcm)
                {
                    if (frame.Length == AudioCodec.StreamFrameBytes) AudioCodec.DecodeStream(frame, pcm);
                }
                else if (_type == PacketType.VoiceAdpcm)
                {
                    var voice = new short[AudioCodec.CaptureSamples];
                    if (frame.Length == AudioCodec.VoiceFrameBytes) AudioCodec.DecodeVoice(frame, voice);
                    _resampler!.Up(voice, pcm);
                }
                else if (frame.Length == AudioCodec.CaptureFrameBytes)
                {
                    _resampler!.Up(MemoryMarshal.Cast<byte, short>(frame), pcm);
                }
                return pcm;
            }
        }
        private sealed class PlaybackChannel
        {
            public IntPtr Handle = IntPtr.Zero;
            public readonly WaveHdr[] Headers = GC.AllocateArray<WaveHdr>(OutBufferCount, pinned: true);
            public readonly GCHandle[] Handles = new GCHandle[OutBufferCount];
            public readonly byte[][] Buffers = new byte[OutBufferCount][];
            public readonly Dictionary<(PacketType Type, byte Sender), Source> Senders = new();
            public readonly PeakLimiter Limiter = new();

            public void ClearSenders()
            {
                lock (Senders) Senders.Clear();
            }

            public PlaybackChannel()
            {
                for (int i = 0; i < OutBufferCount; i++)
                {
                    Buffers[i] = new byte[PlayBytes];
                    Handles[i] = GCHandle.Alloc(Buffers[i], GCHandleType.Pinned);
                }
            }

            public void FreeHandles()
            {
                for (int i = 0; i < OutBufferCount; i++)
                {
                    if (Handles[i].IsAllocated)
                        Handles[i].Free();
                }
            }
        }

        private IntPtr _hWaveIn = IntPtr.Zero;
        private WaveInProc? _waveInCallback;
        private readonly WaveHdr[] _inHeaders = GC.AllocateArray<WaveHdr>(BufferCount, pinned: true);
        private readonly GCHandle[] _inHandles = new GCHandle[BufferCount];
        private volatile bool _isRecording;
        private int _inSession;
        private int _generation;
        private volatile bool _inputLost;

        public bool ConsumeInputLost()
        {
            if (!_inputLost) return false;
            _inputLost = false;
            return true;
        }
        private readonly object _lifecycleLock = new();
        private readonly object _requeueLock = new();

        private PlaybackChannel? _output;
        private CancellationTokenSource? _outPumpCts;
        private readonly object _audioLock = new();

        public bool IsMicMuted { get; set; }
        public bool IsOutputMuted { get; set; }
        public bool IsRecordingNote { get; set; }
        public float VoiceVolume { get; set; } = 1.0f;
        private readonly ConcurrentDictionary<byte, float> _streamVolumes = new();
        public float GetStreamUserVolume(byte senderId) => _streamVolumes.TryGetValue(senderId, out float volume) ? volume : 1f;
        public void SetStreamUserVolume(byte senderId, float volume) => _streamVolumes[senderId] = Math.Clamp(volume, 0f, 2f);
        public float MicGain { get; set; } = 1.0f;

        private readonly ConcurrentDictionary<byte, float> _voiceVolumes = new();
        public float GetVoiceUserVolume(byte senderId) => _voiceVolumes.TryGetValue(senderId, out float volume) ? volume : 1f;
        public void SetVoiceUserVolume(byte senderId, float volume) => _voiceVolumes[senderId] = Math.Clamp(volume, 0f, 2f);

        private const int TalkReleaseMs = 200;
        private volatile bool _talkKeyDown;
        private long _talkReleasedTick = long.MinValue / 2;
        public bool PushToTalk { get; set; }

        public void SetTalkKey(bool down)
        {
            if (!down && _talkKeyDown) Interlocked.Exchange(ref _talkReleasedTick, Environment.TickCount64);
            _talkKeyDown = down;
        }

        public bool TalkGateOpen => !PushToTalk || _talkKeyDown
            || Environment.TickCount64 - Interlocked.Read(ref _talkReleasedTick) < TalkReleaseMs;

        private volatile IVoiceFilter? _suppressor;
        public bool NoiseSuppression
        {
            get => _suppressor != null;
            set { if (value != NoiseSuppression) _suppressor = value ? VoiceFilter.Create() : null; }
        }

        public event Action<byte[]>? OnVoicePacketCaptured;

        private static readonly byte[] SilentPlayback = new byte[PlayBytes];
        private volatile EchoCanceller? _echo;

        public bool EchoCancellation
        {
            get => _echo != null;
            set
            {
                if (value == (_echo != null)) return;
                _echo = value ? new EchoCanceller() : null;
            }
        }
        public int VoiceThreshold { get; set; } = SilenceRms;

        private volatile bool _testingMic;
        private volatile int _testLevel;
        public int TestLevel => _testLevel;

        public bool TestingMic
        {
            get => _testingMic;
            set
            {
                if (_testingMic == value) return;
                _testingMic = value;
                _testLevel = 0;
                var output = _output;
                if (output == null) return;
                lock (output.Senders) output.Senders.Remove((MicTestSource, OwnVoiceSender));
            }
        }

        private AudioCodec.State _voiceState;
        private ushort _voiceSequence;

        public event Action<byte>? OnLocalStreamIgnored;
        private readonly ConcurrentByteSet _localStreams = new();
        public static List<AudioDeviceInfo> GetInputDevices()
        {
            var list = new List<AudioDeviceInfo>();
            uint count = waveInGetNumDevs();
            for (int i = 0; i < count; i++)
            {
                if (waveInGetDevCaps((IntPtr)i, out var caps, (uint)Marshal.SizeOf<WaveInCaps>()) == 0)
                {
                    list.Add(new AudioDeviceInfo { DeviceId = i, Name = caps.szPname });
                }
            }
            return list;
        }

        public static List<AudioDeviceInfo> GetOutputDevices()
        {
            var list = new List<AudioDeviceInfo>();
            uint count = waveOutGetNumDevs();
            for (int i = 0; i < count; i++)
            {
                if (waveOutGetDevCaps((IntPtr)i, out var caps, (uint)Marshal.SizeOf<WaveOutCaps>()) == 0)
                {
                    list.Add(new AudioDeviceInfo { DeviceId = i, Name = caps.szPname });
                }
            }
            return list;
        }

        public bool HasInput => _isRecording;
        public bool HasOutput => _output != null;

        public void StartAudio(int inputDeviceId = 0, int outputDeviceId = 0)
        {
            lock (_lifecycleLock)
            {
                _generation++;
                StopAudioCore();
                StartAudioCore(inputDeviceId, outputDeviceId);
            }
        }

        private void StartAudioCore(int inputDeviceId, int outputDeviceId)
        {
            lock (_audioLock)
            {
                _localStreams.Clear();
                if (_echo != null) _echo = new EchoCanceller();

                var format = new WaveFormat
                {
                    wFormatTag = 1,
                    nChannels = Channels,
                    nSamplesPerSec = SampleRate,
                    wBitsPerSample = BitsPerSample,
                    nBlockAlign = (short)(Channels * (BitsPerSample / 8)),
                    nAvgBytesPerSec = SampleRate * Channels * (BitsPerSample / 8),
                    cbSize = 0
                };

                var playFormat = new WaveFormat
                {
                    wFormatTag = 1,
                    nChannels = 2,
                    nSamplesPerSec = AudioCodec.PlayRate,
                    wBitsPerSample = BitsPerSample,
                    nBlockAlign = 4,
                    nAvgBytesPerSec = AudioCodec.PlayRate * 4,
                    cbSize = 0
                };

                var output = new PlaybackChannel();
                if (waveOutOpen(out output.Handle, outputDeviceId, ref playFormat, IntPtr.Zero, IntPtr.Zero, 0) == 0)
                {
                    _output = output;
                    _outPumpCts = new CancellationTokenSource();
                    var ct = _outPumpCts.Token;
                    Task.Factory.StartNew(() => OutputPumpLoop(ct), TaskCreationOptions.LongRunning);
                }
                else
                {
                    output.FreeHandles();
                }
                _waveInCallback ??= WaveInCallback;
                _inputLost = false;
                if (waveInOpen(out _hWaveIn, inputDeviceId, ref format, _waveInCallback, IntPtr.Zero, 0x00030000) == 0)
                {
                    Interlocked.Increment(ref _inSession);
                    _isRecording = true;
                    for (int i = 0; i < BufferCount; i++)
                    {
                        byte[] buffer = new byte[BufferSize];
                        _inHandles[i] = GCHandle.Alloc(buffer, GCHandleType.Pinned);
                        _inHeaders[i] = new WaveHdr
                        {
                            lpData = _inHandles[i].AddrOfPinnedObject(),
                            dwBufferLength = BufferSize,
                            dwUser = (IntPtr)i
                        };
                        waveInPrepareHeader(_hWaveIn, ref _inHeaders[i], Marshal.SizeOf<WaveHdr>());
                        waveInAddBuffer(_hWaveIn, ref _inHeaders[i], Marshal.SizeOf<WaveHdr>());
                    }
                    waveInStart(_hWaveIn);
                }
            }
        }
        private const int SilenceRms = 150;
        private const int SilenceHangoverMs = 400;
        private long _lastSoundTick = long.MinValue / 2;
        private byte[]? _preRoll;

        internal static int Loudness(ReadOnlySpan<byte> pcm16)
        {
            long sum = 0;
            int samples = pcm16.Length / 2;
            for (int i = 0; i < samples; i++)
            {
                int sample = BitConverter.ToInt16(pcm16.Slice(i * 2, 2));
                sum += (long)sample * sample;
            }
            return samples == 0 ? 0 : (int)Math.Sqrt(sum / samples);
        }

        private void SendVoice(byte[] pcm)
        {
            bool silent = Loudness(pcm) < VoiceThreshold;
            long now = Environment.TickCount64;
            if (!silent) _lastSoundTick = now;

            if (now - _lastSoundTick >= SilenceHangoverMs)
            {
                _preRoll = pcm;
                return;
            }

            if (_preRoll != null)
            {
                Publish(_preRoll, silent: true);
                _preRoll = null;
            }
            Publish(pcm, silent);
        }

        private void Publish(byte[] pcm, bool silent)
        {
            if (pcm.Length != AudioCodec.CaptureFrameBytes) return;

            byte[] packet = new byte[AudioCodec.VoiceHeaderSize + AudioCodec.VoiceFrameBytes];
            packet[0] = (byte)PacketType.VoiceAdpcm;
            packet[1] = SenderId;
            BitConverter.GetBytes(_voiceSequence++).CopyTo(packet, 2);
            packet[4] = silent ? AudioCodec.SilentFlag : (byte)0;
            AudioCodec.EncodeVoice(MemoryMarshal.Cast<byte, short>(pcm), packet.AsSpan(AudioCodec.VoiceHeaderSize), ref _voiceState);
            OnVoicePacketCaptured?.Invoke(packet);
        }

        internal void ProcessCapture(byte[] pcm)
        {
            bool testing = _testingMic;
            var echo = _echo;
            if (testing) echo?.Skip(pcm.Length / 2);
            else echo?.Process(pcm, pcm.Length);

            if (!testing && (IsMicMuted || IsRecordingNote || !TalkGateOpen))
            {
                _preRoll = null;
                return;
            }

            _suppressor?.Process(pcm, pcm.Length);
            ApplyPcmGain(pcm, MicGain);

            if (!testing)
            {
                SendVoice(pcm);
                return;
            }

            _preRoll = null;
            _testLevel = Loudness(pcm);
            var output = _output;
            if (output != null && pcm.Length == AudioCodec.CaptureFrameBytes)
                Queue(output, MicTestSource, OwnVoiceSender, null, pcm);
        }

        private static void Queue(PlaybackChannel channel, PacketType type, byte sender, ushort? sequence, byte[] frame)
        {
            lock (channel.Senders)
            {
                if (!channel.Senders.TryGetValue((type, sender), out var source))
                    channel.Senders[(type, sender)] = source = new Source(type);
                source.Buffer.Add(sequence, frame, Environment.TickCount64);
            }
        }

        private void WaveInCallback(IntPtr hwi, uint uMsg, IntPtr dwInstance, ref WaveHdr wavhdr, IntPtr dwParam2)
        {
            if (uMsg != 0x3C0 || !_isRecording) return;

            int index = (int)wavhdr.dwUser;
            int session = Volatile.Read(ref _inSession);
            try
            {
                if (wavhdr.dwBytesRecorded > 0)
                {
                    byte[] pcm = new byte[wavhdr.dwBytesRecorded];
                    Marshal.Copy(wavhdr.lpData, pcm, 0, pcm.Length);
                    ProcessCapture(pcm);
                }
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"[AudioService] Microphone capture failed: {ex.Message}");
            }

            ThreadPool.QueueUserWorkItem(_ => RequeueInputBuffer(session, index));
        }

        private void RequeueInputBuffer(int session, int index)
        {
            lock (_requeueLock)
            {
                if (_isRecording && session == _inSession && _hWaveIn != IntPtr.Zero
                    && waveInAddBuffer(_hWaveIn, ref _inHeaders[index], Marshal.SizeOf<WaveHdr>()) != 0)
                    _inputLost = true;
            }
        }

        public void PlayIncomingAudio(byte[] packet)
        {
            if (IsOutputMuted || packet.Length <= 2) return;

            var type = (PacketType)packet[0];
            byte senderId = packet[1];

            bool voice = type == PacketType.VoiceAdpcm;
            bool stream = type == PacketType.StreamAdpcm;
            float volume;

            if (voice)
            {
                if (MutedUsers.Contains(senderId)) return;
                volume = VoiceVolume * GetVoiceUserVolume(senderId);
            }
            else if (stream)
            {
                if (MutedStreamUsers.Contains(senderId)) return;
                volume = GetStreamUserVolume(senderId);
            }
            else
            {
                return;
            }

            int offset = stream ? SystemAudioCaptureService.HeaderSize : AudioCodec.VoiceHeaderSize;
            if (packet.Length <= offset) return;

            if (stream && BitConverter.ToUInt32(packet, 4) == SystemAudioCaptureService.LocalOrigin)
            {
                if (_localStreams.Add(senderId)) OnLocalStreamIgnored?.Invoke(senderId);
                return;
            }

            ushort sequence = BitConverter.ToUInt16(packet, 2);
            if (packet.Length - offset != (stream ? AudioCodec.StreamFrameBytes : AudioCodec.VoiceFrameBytes)) return;

            var channel = _output;
            if (channel == null || volume <= 0.01f) return;

            Queue(channel, type, senderId, sequence, packet.AsSpan(offset).ToArray());
        }
        private void OutputPumpLoop(CancellationToken ct)
        {
            int sizeHdr = Marshal.SizeOf<WaveHdr>();
            while (!ct.IsCancellationRequested)
            {
                bool submittedAny = false;
                lock (_audioLock)
                {
                    if (_output == null) break;
                    submittedAny = PumpChannel(_output, sizeHdr);
                }

                if (!submittedAny)
                    Thread.Sleep(2);
            }
        }

        private bool PumpChannel(PlaybackChannel ch, int sizeHdr)
        {
            if (ch.Handle == IntPtr.Zero) return false;

            int inFlight = 0;
            for (int i = 0; i < OutBufferCount; i++)
            {
                if ((ch.Headers[i].dwFlags & 2) != 0)
                {
                    if ((ch.Headers[i].dwFlags & 1) != 0)
                    {
                        waveOutUnprepareHeader(ch.Handle, ref ch.Headers[i], sizeHdr);
                        ch.Headers[i].dwFlags = 0;
                    }
                    else
                    {
                        inFlight++;
                    }
                }
            }

            bool submitted = false;
            for (int i = 0; i < OutBufferCount && inFlight < TargetInFlight; i++)
            {
                if ((ch.Headers[i].dwFlags & 2) != 0) continue;

                var pcm = MixNextFrame(ch, urgent: inFlight <= 1);
                var echo = _echo;
                if (pcm == null && echo != null && inFlight <= 1) pcm = SilentPlayback;
                if (pcm == null) break;
                echo?.Render(pcm);

                Buffer.BlockCopy(pcm, 0, ch.Buffers[i], 0, PlayBytes);
                ch.Headers[i] = new WaveHdr
                {
                    lpData = ch.Handles[i].AddrOfPinnedObject(),
                    dwBufferLength = PlayBytes
                };
                waveOutPrepareHeader(ch.Handle, ref ch.Headers[i], sizeHdr);
                waveOutWrite(ch.Handle, ref ch.Headers[i], sizeHdr);
                submitted = true;
                inFlight++;
            }

            return submitted;
        }

        private byte[]? MixNextFrame(PlaybackChannel ch, bool urgent)
        {
            long now = Environment.TickCount64;
            int[]? mix = null;
            lock (ch.Senders)
            {
                if (!urgent)
                {
                    foreach (var source in ch.Senders.Values)
                        if (source.Buffer.IsWaiting) return null;
                }

                foreach (var (key, source) in ch.Senders)
                {
                    var frame = source.Buffer.Take(now, urgent);
                    if (frame == null) continue;

                    var pcm = source.Decode(frame);
                    float volume = key.Type == PacketType.StreamAdpcm
                        ? GetStreamUserVolume(key.Sender)
                        : VoiceVolume * GetVoiceUserVolume(key.Sender);
                    mix ??= new int[PlayBytes / 2];
                    bool stereo = pcm.Length == mix.Length;
                    for (int i = 0; i < mix.Length; i++)
                        mix[i] += (int)(pcm[stereo ? i : i / 2] * volume);
                }
            }
            return mix == null ? null : ch.Limiter.Process(mix);
        }
        private static void ApplyPcmGain(byte[] pcm16, float gain)
        {
            if (Math.Abs(gain - 1.0f) < 0.01f) return;

            for (int i = 0; i < pcm16.Length - 1; i += 2)
            {
                short sample = BitConverter.ToInt16(pcm16, i);
                int scaled = (int)(sample * gain);
                if (scaled > short.MaxValue) scaled = short.MaxValue;
                else if (scaled < short.MinValue) scaled = short.MinValue;
                BitConverter.GetBytes((short)scaled).CopyTo(pcm16, i);
            }
        }

        public void StopAudio()
        {
            lock (_lifecycleLock)
            {
                StopAudioCore();
            }
        }

        public Task StopAudioAsync()
        {
            int generation = Volatile.Read(ref _generation);
            return Task.Run(() =>
            {
                lock (_lifecycleLock)
                {
                    if (generation == _generation)
                        StopAudioCore();
                }
            });
        }

        private void StopAudioCore()
        {
            lock (_requeueLock)
            {
                _isRecording = false;
            }
            _outPumpCts?.Cancel();

            IntPtr hIn;
            PlaybackChannel? output;

            lock (_audioLock)
            {
                hIn = _hWaveIn;
                _hWaveIn = IntPtr.Zero;

                output = _output;
                _output = null;
            }
            if (hIn != IntPtr.Zero)
            {
                waveInStop(hIn);
                waveInReset(hIn);
                for (int i = 0; i < BufferCount; i++)
                {
                    if (_inHandles[i].IsAllocated)
                    {
                        waveInUnprepareHeader(hIn, ref _inHeaders[i], Marshal.SizeOf<WaveHdr>());
                        _inHandles[i].Free();
                    }
                }
                waveInClose(hIn);
            }

            ClosePlaybackChannel(output);
        }

        public void FlushStreamAudio(byte senderId)
        {
            var output = _output;
            if (output == null) return;

            lock (output.Senders)
            {
                foreach (var source in output.Senders.Keys.Where(k => k.Type == PacketType.StreamAdpcm && k.Sender == senderId).ToList())
                    output.Senders.Remove(source);
            }
        }
        private static void ClosePlaybackChannel(PlaybackChannel? ch)
        {
            if (ch == null || ch.Handle == IntPtr.Zero) return;
            ch.ClearSenders();
            waveOutReset(ch.Handle);
            int sizeHdr = Marshal.SizeOf<WaveHdr>();
            for (int i = 0; i < OutBufferCount; i++)
            {
                if ((ch.Headers[i].dwFlags & 2) != 0)
                    waveOutUnprepareHeader(ch.Handle, ref ch.Headers[i], sizeHdr);
            }
            waveOutClose(ch.Handle);
            ch.Handle = IntPtr.Zero;
            ch.FreeHandles();
        }

        public void Dispose() => StopAudio();

        private delegate void WaveInProc(IntPtr hwi, uint uMsg, IntPtr dwInstance, ref WaveHdr wavhdr, IntPtr dwParam2);

        [StructLayout(LayoutKind.Sequential)]
        private struct WaveFormat { public short wFormatTag; public short nChannels; public int nSamplesPerSec; public int nAvgBytesPerSec; public short nBlockAlign; public short wBitsPerSample; public short cbSize; }

        [StructLayout(LayoutKind.Sequential)]
        private struct WaveHdr { public IntPtr lpData; public int dwBufferLength; public int dwBytesRecorded; public IntPtr dwUser; public int dwFlags; public int dwLoops; public IntPtr lpNext; public IntPtr reserved; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct WaveInCaps { public ushort wMid; public ushort wPid; public uint vDriverVersion; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szPname; public uint dwFormats; public ushort wChannels; public ushort wReserved1; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct WaveOutCaps { public ushort wMid; public ushort wPid; public uint vDriverVersion; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szPname; public uint dwFormats; public ushort wChannels; public ushort wReserved1; public uint dwSupport; }

        [DllImport("winmm.dll")] private static extern uint waveInGetNumDevs();
        [DllImport("winmm.dll", CharSet = CharSet.Auto)] private static extern uint waveInGetDevCaps(IntPtr hwi, out WaveInCaps pwic, uint cbwic);
        [DllImport("winmm.dll")] private static extern int waveInOpen(out IntPtr hwi, int uDeviceID, ref WaveFormat lpFormat, WaveInProc dwCallback, IntPtr dwInstance, int dwFlags);
        [DllImport("winmm.dll")] private static extern int waveInPrepareHeader(IntPtr hwi, ref WaveHdr lpWaveInHdr, int uSize);
        [DllImport("winmm.dll")] private static extern int waveInAddBuffer(IntPtr hwi, ref WaveHdr lpWaveInHdr, int uSize);
        [DllImport("winmm.dll")] private static extern int waveInStart(IntPtr hwi);
        [DllImport("winmm.dll")] private static extern int waveInStop(IntPtr hwi);
        [DllImport("winmm.dll")] private static extern int waveInReset(IntPtr hwi);
        [DllImport("winmm.dll")] private static extern int waveInUnprepareHeader(IntPtr hwi, ref WaveHdr lpWaveInHdr, int uSize);
        [DllImport("winmm.dll")] private static extern int waveInClose(IntPtr hwi);
        [DllImport("winmm.dll")] private static extern uint waveOutGetNumDevs();
        [DllImport("winmm.dll", CharSet = CharSet.Auto)] private static extern uint waveOutGetDevCaps(IntPtr hwo, out WaveOutCaps pwoc, uint cbwoc);
        [DllImport("winmm.dll")] private static extern int waveOutOpen(out IntPtr hwo, int uDeviceID, ref WaveFormat lpFormat, IntPtr dwCallback, IntPtr dwInstance, int dwFlags);
        [DllImport("winmm.dll")] private static extern int waveOutPrepareHeader(IntPtr hwo, ref WaveHdr lpWaveOutHdr, int uSize);
        [DllImport("winmm.dll")] private static extern int waveOutWrite(IntPtr hwo, ref WaveHdr lpWaveOutHdr, int uSize);
        [DllImport("winmm.dll")] private static extern int waveOutReset(IntPtr hwo);
        [DllImport("winmm.dll")] private static extern int waveOutClose(IntPtr hwo);
        [DllImport("winmm.dll")] private static extern int waveOutUnprepareHeader(IntPtr hwo, ref WaveHdr lpWaveOutHdr, int uSize);
    }
}
