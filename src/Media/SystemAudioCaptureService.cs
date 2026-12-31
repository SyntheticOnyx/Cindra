using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Cindra.Core;

namespace Cindra.Media
{
    public class SystemAudioCaptureService : IDisposable
    {
        private CancellationTokenSource? _cts;
        private Task? _captureTask;
        private ushort _sequence;

        public volatile bool IsCapturing;
        public volatile float Gain = 1f;
        public byte SenderId { get; set; } = 1;
        private volatile bool _muted;
        public bool Muted { get => _muted; set => _muted = value; }
        public string LastStatus { get; private set; } = "Idle";

        public event Action<byte[]>? OnStreamAudioPacketReady;
        public event Action<string>? OnCaptureFailed;

        private AudioCodec.State _left, _right;

        public const int HeaderSize = 8;

        public static readonly uint LocalOrigin = ComputeLocalOrigin();
        private const int QuietPeak = 8;
        private const int QuietHangoverChunks = 25;

        private const uint StreamFlags =
            0x00020000u |
            0x00040000u |
            0x80000000u |
            0x08000000u;
        private const long BufferDuration = 2_000_000;

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("ole32.dll")]
        private static extern int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);

        [DllImport("ole32.dll")]
        private static extern void CoUninitialize();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateEvent(IntPtr lpEventAttributes, bool bManualReset, bool bInitialState, string? lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("mmdevapi.dll", ExactSpelling = true, PreserveSig = false)]
        private static extern void ActivateAudioInterfaceAsync(
            [In, MarshalAs(UnmanagedType.LPWStr)] string deviceInterfacePath,
            [In] ref Guid riid,
            [In] IntPtr activationParams,
            [In] IActivateAudioInterfaceCompletionHandler completionHandler,
            [Out] out IActivateAudioInterfaceAsyncOperation activationOperation);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string className, string? windowName);

        public static uint GetProcessIdFromWindow(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return 0;

            IntPtr appWindow = FindWindowEx(hWnd, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null);
            if (appWindow != IntPtr.Zero) hWnd = appWindow;

            GetWindowThreadProcessId(hWnd, out uint pid);
            return pid;
        }

        public static uint GetWindowAudioProcess(IntPtr hWnd)
        {
            uint pid = GetProcessIdFromWindow(hWnd);
            if (pid == 0) return 0;

            try
            {
                using var process = Process.GetProcessById((int)pid);
                return process.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase) ? 0 : pid;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return 0;
            }
        }

        public void Start(uint targetProcessId = 0)
        {
            if (IsCapturing) return;
            IsCapturing = true;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _captureTask = Task.Factory.StartNew(() => CaptureLoop(targetProcessId, token), TaskCreationOptions.LongRunning);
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

        private void CaptureLoop(uint targetProcessId, CancellationToken ct)
        {
            CoInitializeEx(IntPtr.Zero, 0);
            IAudioClient? audioClient = null;
            IAudioCaptureClient? captureClient = null;
            IntPtr hEvent = IntPtr.Zero;
            IntPtr formatPtr = IntPtr.Zero;

            try
            {
                bool wholeSystem = targetProcessId == 0;
                audioClient = ActivateProcessLoopbackClient(
                    wholeSystem ? (uint)Environment.ProcessId : targetProcessId,
                    excludeProcess: wholeSystem);
                if (audioClient == null) throw new InvalidOperationException("process loopback is not available");

                const int rate = AudioCodec.PlayRate;
                const short channels = 2;
                const short blockAlign = channels * 2;
                const int chunkBytes = AudioCodec.StereoFrameBytes;
                _left = _right = default;

                var format = new WaveFormatEx
                {
                    wFormatTag = 1,
                    nChannels = channels,
                    nSamplesPerSec = rate,
                    wBitsPerSample = 16,
                    nBlockAlign = blockAlign,
                    nAvgBytesPerSec = rate * blockAlign,
                    cbSize = 0
                };
                formatPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WaveFormatEx>());
                Marshal.StructureToPtr(format, formatPtr, false);

                Marshal.ThrowExceptionForHR(audioClient.Initialize(0, StreamFlags, BufferDuration, 0, formatPtr, IntPtr.Zero));

                hEvent = CreateEvent(IntPtr.Zero, false, false, null);
                if (hEvent == IntPtr.Zero) throw new InvalidOperationException("CreateEvent failed");
                Marshal.ThrowExceptionForHR(audioClient.SetEventHandle(hEvent));

                Guid iidCapture = new("C8ADBD64-E71E-48a0-A4DE-185C395CD317");
                Marshal.ThrowExceptionForHR(audioClient.GetService(ref iidCapture, out IntPtr capturePtr));
                captureClient = (IAudioCaptureClient)Marshal.GetObjectForIUnknown(capturePtr);
                Marshal.Release(capturePtr);

                Marshal.ThrowExceptionForHR(audioClient.Start());
                LastStatus = wholeSystem ? "System audio (without Cindra)" : $"Application audio (PID {targetProcessId})";

                var chunk = new byte[chunkBytes];
                var raw = new byte[chunkBytes * 4];
                int filled = 0;
                int quietChunks = QuietHangoverChunks;

                while (!ct.IsCancellationRequested && IsCapturing)
                {
                    WaitForSingleObject(hEvent, 20);
                    if (ct.IsCancellationRequested || !IsCapturing) break;

                    Marshal.ThrowExceptionForHR(captureClient.GetNextPacketSize(out uint packetFrames));

                    while (packetFrames > 0 && !ct.IsCancellationRequested)
                    {
                        Marshal.ThrowExceptionForHR(captureClient.GetBuffer(out IntPtr data, out uint frames, out uint flags, out _, out _));

                        int bytes = (int)frames * blockAlign;
                        if (raw.Length < bytes) raw = new byte[bytes];
                        if ((flags & 0x2) != 0 || data == IntPtr.Zero) Array.Clear(raw, 0, bytes);
                        else Marshal.Copy(data, raw, 0, bytes);
                        captureClient.ReleaseBuffer(frames);

                        for (int offset = 0; offset < bytes;)
                        {
                            int copy = Math.Min(chunkBytes - filled, bytes - offset);
                            Buffer.BlockCopy(raw, offset, chunk, filled, copy);
                            filled += copy;
                            offset += copy;
                            if (filled < chunkBytes) continue;

                            filled = 0;
                            quietChunks = IsQuiet(chunk) ? quietChunks + 1 : 0;
                            float gain = Gain;
                            if (quietChunks <= QuietHangoverChunks && gain > 0.01f)
                            {
                                ApplyGain(chunk, gain);
                                Emit(chunk);
                            }
                        }

                        Marshal.ThrowExceptionForHR(captureClient.GetNextPacketSize(out packetFrames));
                    }
                }

                audioClient.Stop();
            }
            catch (Exception ex)
            {
                LastStatus = $"Audio capture failed: {ex.Message}";
                Trace.TraceWarning($"[SystemAudio] {LastStatus}");
                if (!ct.IsCancellationRequested) OnCaptureFailed?.Invoke(ex.Message);
            }
            finally
            {
                if (formatPtr != IntPtr.Zero) Marshal.FreeHGlobal(formatPtr);
                if (hEvent != IntPtr.Zero) CloseHandle(hEvent);
                if (captureClient != null) Marshal.ReleaseComObject(captureClient);
                if (audioClient != null) Marshal.ReleaseComObject(audioClient);
                CoUninitialize();
            }
        }

        private static uint ComputeLocalOrigin()
        {
            string machine = Environment.MachineName;
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
                machine += key?.GetValue("MachineGuid") as string;
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"[SystemAudio] MachineGuid unavailable: {ex.Message}");
            }
            return BitConverter.ToUInt32(SHA256.HashData(Encoding.UTF8.GetBytes(machine)), 0);
        }

        private static bool IsQuiet(byte[] pcm16)
        {
            for (int i = 0; i < pcm16.Length; i += 2)
            {
                if (Math.Abs((int)BitConverter.ToInt16(pcm16, i)) > QuietPeak) return false;
            }
            return true;
        }

        private static void ApplyGain(byte[] pcm16, float gain)
        {
            if (Math.Abs(gain - 1f) < 0.01f) return;

            for (int i = 0; i + 1 < pcm16.Length; i += 2)
            {
                short sample = (short)(pcm16[i] | (pcm16[i + 1] << 8));
                int scaled = Math.Clamp((int)(sample * gain), short.MinValue, short.MaxValue);
                pcm16[i] = (byte)scaled;
                pcm16[i + 1] = (byte)(scaled >> 8);
            }
        }

        internal void Emit(byte[] chunk)
        {
            var frame = new byte[AudioCodec.StreamFrameBytes];
            AudioCodec.EncodeStream(MemoryMarshal.Cast<byte, short>(chunk), frame, ref _left, ref _right);

            var packet = new byte[HeaderSize + frame.Length];
            packet[0] = (byte)PacketType.StreamAdpcm;
            packet[1] = SenderId;
            BitConverter.GetBytes(_sequence++).CopyTo(packet, 2);
            BitConverter.GetBytes(LocalOrigin).CopyTo(packet, 4);
            frame.CopyTo(packet, HeaderSize);
            if (!_muted) OnStreamAudioPacketReady?.Invoke(packet);
        }

        private static IAudioClient? ActivateProcessLoopbackClient(uint processId, bool excludeProcess)
        {
            IntPtr paramsPtr = IntPtr.Zero;
            IntPtr propVariantPtr = IntPtr.Zero;
            try
            {
                var loopbackParams = new AudioClientActivationParams
                {
                    ActivationType = 1,
                    ProcessLoopbackParams = new AudioClientProcessLoopbackParams
                    {
                        TargetProcessId = processId,
                        ProcessLoopbackMode = excludeProcess ? 1 : 0
                    }
                };

                int paramsSize = Marshal.SizeOf<AudioClientActivationParams>();
                paramsPtr = Marshal.AllocCoTaskMem(paramsSize);
                Marshal.StructureToPtr(loopbackParams, paramsPtr, false);

                propVariantPtr = Marshal.AllocCoTaskMem(24);
                for (int i = 0; i < 24; i++) Marshal.WriteByte(propVariantPtr, i, 0);
                Marshal.WriteInt16(propVariantPtr, 0, 65);
                Marshal.WriteInt32(propVariantPtr, 8, paramsSize);
                Marshal.WriteIntPtr(propVariantPtr, 16, paramsPtr);

                var handler = new ActivationHandler();
                Guid iidAudioClient = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
                ActivateAudioInterfaceAsync(
                    "VAD\\Process_Loopback",
                    ref iidAudioClient,
                    propVariantPtr,
                    handler,
                    out _);

                if (!handler.CompletedEvent.Wait(2000)) return null;
                return handler.ActivatedClient;
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"[SystemAudio] Activation failed: {ex.Message}");
                return null;
            }
            finally
            {
                if (propVariantPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(propVariantPtr);
                if (paramsPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(paramsPtr);
            }
        }

        public void Dispose() => Stop();

        private sealed class ActivationHandler : IActivateAudioInterfaceCompletionHandler
        {
            public readonly ManualResetEventSlim CompletedEvent = new(false);
            public IAudioClient? ActivatedClient { get; private set; }

            public void ActivateCompleted(IActivateAudioInterfaceAsyncOperation activateOperation)
            {
                try
                {
                    activateOperation.GetActivateResult(out int hr, out object? activatedInterface);
                    if (hr >= 0 && activatedInterface is IAudioClient client)
                        ActivatedClient = client;
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning($"[SystemAudio] Activation callback failed: {ex.Message}");
                }
                finally
                {
                    CompletedEvent.Set();
                }
            }
        }

        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        private struct WaveFormatEx { public short wFormatTag; public short nChannels; public int nSamplesPerSec; public int nAvgBytesPerSec; public short nBlockAlign; public short wBitsPerSample; public short cbSize; }

        [StructLayout(LayoutKind.Sequential)]
        private struct AudioClientProcessLoopbackParams { public uint TargetProcessId; public int ProcessLoopbackMode; }

        [StructLayout(LayoutKind.Sequential)]
        private struct AudioClientActivationParams { public int ActivationType; public AudioClientProcessLoopbackParams ProcessLoopbackParams; }

        [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioClient
        {
            [PreserveSig] int Initialize(int shareMode, uint streamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr pFormat, IntPtr audioSessionGuid);
            [PreserveSig] int GetBufferSize(out uint pNumBufferFrames);
            [PreserveSig] int GetStreamLatency(out long phnsLatency);
            [PreserveSig] int GetCurrentPadding(out uint pNumPaddingFrames);
            [PreserveSig] int IsFormatSupported(int shareMode, IntPtr pFormat, out IntPtr ppClosestMatch);
            [PreserveSig] int GetMixFormat(out IntPtr ppDeviceFormat);
            [PreserveSig] int GetDevicePeriod(out long phnsDefaultDevicePeriod, out long phnsMinimumDevicePeriod);
            [PreserveSig] int Start();
            [PreserveSig] int Stop();
            [PreserveSig] int Reset();
            [PreserveSig] int SetEventHandle(IntPtr eventHandle);
            [PreserveSig] int GetService(ref Guid riid, out IntPtr ppv);
        }

        [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioCaptureClient
        {
            [PreserveSig] int GetBuffer(out IntPtr ppData, out uint pNumFramesToRead, out uint pdwFlags, out ulong pu64DevicePosition, out ulong pu64QPCPosition);
            [PreserveSig] int ReleaseBuffer(uint numFramesRead);
            [PreserveSig] int GetNextPacketSize(out uint pNumFramesInNextPacket);
        }

        [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IActivateAudioInterfaceCompletionHandler
        {
            void ActivateCompleted(IActivateAudioInterfaceAsyncOperation activateOperation);
        }

        [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IActivateAudioInterfaceAsyncOperation
        {
            void GetActivateResult(out int activateResult, [MarshalAs(UnmanagedType.IUnknown)] out object? activatedInterface);
        }
    }
}
