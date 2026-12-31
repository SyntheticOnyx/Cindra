using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Cindra.Media
{
    internal static unsafe class MediaFoundation
    {
        public const int NeedMoreInput = unchecked((int)0xC00D6D72);
        public const int StreamChange = unchecked((int)0xC00D6D61);

        public static readonly Guid H264EncoderClsid = new("6ca50344-051a-4ded-9779-a43305165e35");
        public static readonly Guid H264DecoderClsid = new("62ce7e72-4c71-4d20-b15d-452831a87d9d");
        public static readonly Guid TransformIid = new("bf94c121-5b05-4e6f-8000-ba598961414d");
        public static readonly Guid CodecApiIid = new("901db4c7-31ce-41a2-85dc-8fa0bf41b8da");

        public static readonly Guid MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
        public static readonly Guid Subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
        public static readonly Guid Video = new("73646976-0000-0010-8000-00aa00389b71");
        public static readonly Guid Nv12 = new("3231564e-0000-0010-8000-00aa00389b71");
        public static readonly Guid H264 = new("34363248-0000-0010-8000-00aa00389b71");
        public static readonly Guid FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d");
        public static readonly Guid FrameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
        public static readonly Guid AverageBitrate = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
        public static readonly Guid InterlaceMode = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
        public static readonly Guid Profile = new("ad76a80b-2d5c-4e0b-b375-64e520137036");
        public static readonly Guid DefaultStride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
        public static readonly Guid SequenceHeader = new("3c036de7-3ad0-4c9e-9216-ee6d6ac21cb3");
        public static readonly Guid CleanPoint = new("9cdf01d8-a0f0-43ba-b077-eaa06cbd728a");
        public static readonly Guid LowLatency = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");

        public static readonly Guid RateControlMode = new("1c0608e9-370c-4710-8a58-cb6181c42423");
        public static readonly Guid MeanBitrate = new("f7222374-2144-4815-b550-a37f8e12ee52");
        public static readonly Guid MaxBitrate = new("9651eae4-39b9-4ebf-85ef-d7f444ec7465");
        public static readonly Guid GopSize = new("95f31b26-95a4-41aa-9303-246a7fc6eef1");
        public static readonly Guid ForceKeyFrame = new("398c1b98-8353-475a-9ef2-8f265d260345");
        public static readonly Guid BPictureCount = new("8d390aac-dc5c-4200-b57f-814d04babab2");
        public static readonly Guid QualityVsSpeed = new("98332df8-03cd-476b-89fa-3f9e442dec9f");
        public static readonly Guid CabacEnable = new("ee6cad62-d305-4248-a50e-e1b255f7caf8");

        [StructLayout(LayoutKind.Sequential)]
        public struct OutputStreamInfo { public uint Flags, Size, Alignment; }

        [StructLayout(LayoutKind.Sequential)]
        public struct OutputDataBuffer { public uint StreamId; public IntPtr Sample; public uint Status; public IntPtr Events; }

        [DllImport("mfplat.dll")] private static extern int MFStartup(uint version, uint flags);
        [DllImport("mfplat.dll")] private static extern int MFCreateMediaType(out IntPtr type);
        [DllImport("mfplat.dll")] private static extern int MFCreateSample(out IntPtr sample);
        [DllImport("mfplat.dll")] private static extern int MFCreateMemoryBuffer(uint size, out IntPtr buffer);
        [DllImport("ole32.dll")] private static extern int CoCreateInstance(in Guid clsid, IntPtr outer, uint context, in Guid iid, out IntPtr instance);
        [DllImport("ole32.dll")] private static extern int CoInitializeEx(IntPtr reserved, uint model);

        public static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);

        private static void* Slot(IntPtr instance, int index) => (*(void***)instance)[index];

        public static IntPtr CreateTransform(Guid clsid)
        {
            CoInitializeEx(IntPtr.Zero, 0);
            Check(MFStartup(0x00020070, 0));
            Check(CoCreateInstance(clsid, IntPtr.Zero, 1, TransformIid, out IntPtr transform));
            return transform;
        }

        public static void Release(ref IntPtr instance)
        {
            if (instance != IntPtr.Zero) Marshal.Release(instance);
            instance = IntPtr.Zero;
        }

        public static void SetUInt32(IntPtr attributes, Guid key, uint value) =>
            Check(((delegate* unmanaged<IntPtr, Guid*, uint, int>)Slot(attributes, 21))(attributes, &key, value));

        public static void SetUInt64(IntPtr attributes, Guid key, ulong value) =>
            Check(((delegate* unmanaged<IntPtr, Guid*, ulong, int>)Slot(attributes, 22))(attributes, &key, value));

        public static void SetGuid(IntPtr attributes, Guid key, Guid value) =>
            Check(((delegate* unmanaged<IntPtr, Guid*, Guid*, int>)Slot(attributes, 24))(attributes, &key, &value));

        public static bool TryGetUInt32(IntPtr attributes, Guid key, out uint value)
        {
            uint result = 0;
            int hr = ((delegate* unmanaged<IntPtr, Guid*, uint*, int>)Slot(attributes, 7))(attributes, &key, &result);
            value = result;
            return hr >= 0;
        }

        public static ulong GetUInt64(IntPtr attributes, Guid key)
        {
            ulong value = 0;
            Check(((delegate* unmanaged<IntPtr, Guid*, ulong*, int>)Slot(attributes, 8))(attributes, &key, &value));
            return value;
        }

        public static Guid GetGuid(IntPtr attributes, Guid key)
        {
            Guid value = default;
            Check(((delegate* unmanaged<IntPtr, Guid*, Guid*, int>)Slot(attributes, 10))(attributes, &key, &value));
            return value;
        }

        public static byte[]? TryGetBlob(IntPtr attributes, Guid key)
        {
            uint size = 0;
            if (((delegate* unmanaged<IntPtr, Guid*, uint*, int>)Slot(attributes, 14))(attributes, &key, &size) < 0 || size == 0)
                return null;
            var blob = new byte[size];
            fixed (byte* p = blob)
                Check(((delegate* unmanaged<IntPtr, Guid*, byte*, uint, uint*, int>)Slot(attributes, 15))(attributes, &key, p, size, &size));
            return blob;
        }

        public static IntPtr CreateVideoType(Guid subtype, int width, int height, int fps)
        {
            Check(MFCreateMediaType(out IntPtr type));
            SetGuid(type, MajorType, Video);
            SetGuid(type, Subtype, subtype);
            SetUInt64(type, FrameSize, ((ulong)(uint)width << 32) | (uint)height);
            SetUInt64(type, FrameRate, ((ulong)(uint)fps << 32) | 1);
            SetUInt32(type, InterlaceMode, 2);
            return type;
        }

        public static IntPtr CreateSample(int size, out IntPtr buffer)
        {
            Check(MFCreateMemoryBuffer((uint)size, out buffer));
            Check(MFCreateSample(out IntPtr sample));
            Check(((delegate* unmanaged<IntPtr, IntPtr, int>)Slot(sample, 42))(sample, buffer));
            return sample;
        }

        public static void SetTiming(IntPtr sample, long time, long duration)
        {
            Check(((delegate* unmanaged<IntPtr, long, int>)Slot(sample, 36))(sample, time));
            Check(((delegate* unmanaged<IntPtr, long, int>)Slot(sample, 38))(sample, duration));
        }

        public static byte* Lock(IntPtr buffer, out int length)
        {
            byte* data = null;
            uint max = 0, current = 0;
            Check(((delegate* unmanaged<IntPtr, byte**, uint*, uint*, int>)Slot(buffer, 3))(buffer, &data, &max, &current));
            length = (int)current;
            return data;
        }

        public static void Unlock(IntPtr buffer) => Check(((delegate* unmanaged<IntPtr, int>)Slot(buffer, 4))(buffer));

        public static void SetLength(IntPtr buffer, int length) =>
            Check(((delegate* unmanaged<IntPtr, uint, int>)Slot(buffer, 6))(buffer, (uint)length));

        public static OutputStreamInfo GetOutputStreamInfo(IntPtr transform)
        {
            OutputStreamInfo info = default;
            Check(((delegate* unmanaged<IntPtr, uint, OutputStreamInfo*, int>)Slot(transform, 7))(transform, 0, &info));
            return info;
        }

        public static IntPtr GetAttributes(IntPtr transform)
        {
            IntPtr attributes = IntPtr.Zero;
            return ((delegate* unmanaged<IntPtr, IntPtr*, int>)Slot(transform, 8))(transform, &attributes) >= 0
                ? attributes : IntPtr.Zero;
        }

        public static IntPtr TryGetOutputAvailableType(IntPtr transform, int index)
        {
            IntPtr type = IntPtr.Zero;
            int hr = ((delegate* unmanaged<IntPtr, uint, uint, IntPtr*, int>)Slot(transform, 14))(transform, 0, (uint)index, &type);
            return hr >= 0 ? type : IntPtr.Zero;
        }

        public static void SetInputType(IntPtr transform, IntPtr type) =>
            Check(((delegate* unmanaged<IntPtr, uint, IntPtr, uint, int>)Slot(transform, 15))(transform, 0, type, 0));

        public static void SetOutputType(IntPtr transform, IntPtr type) =>
            Check(((delegate* unmanaged<IntPtr, uint, IntPtr, uint, int>)Slot(transform, 16))(transform, 0, type, 0));

        public static IntPtr GetOutputCurrentType(IntPtr transform)
        {
            IntPtr type = IntPtr.Zero;
            Check(((delegate* unmanaged<IntPtr, uint, IntPtr*, int>)Slot(transform, 18))(transform, 0, &type));
            return type;
        }

        public static void Message(IntPtr transform, uint message) =>
            Check(((delegate* unmanaged<IntPtr, uint, IntPtr, int>)Slot(transform, 23))(transform, message, IntPtr.Zero));

        public static int ProcessInput(IntPtr transform, IntPtr sample) =>
            ((delegate* unmanaged<IntPtr, uint, IntPtr, uint, int>)Slot(transform, 24))(transform, 0, sample, 0);

        public static int ProcessOutput(IntPtr transform, IntPtr sample)
        {
            var output = new OutputDataBuffer { Sample = sample };
            uint status = 0;
            int hr = ((delegate* unmanaged<IntPtr, uint, uint, OutputDataBuffer*, uint*, int>)Slot(transform, 25))(transform, 0, 1, &output, &status);
            if (output.Events != IntPtr.Zero) Marshal.Release(output.Events);
            return hr;
        }

        public static bool SetCodecValue(IntPtr codecApi, Guid key, uint value, bool boolean = false)
        {
            if (codecApi == IntPtr.Zero) return false;
            byte* variant = stackalloc byte[24];
            new Span<byte>(variant, 24).Clear();
            *(ushort*)variant = boolean ? (ushort)11 : (ushort)19;
            if (boolean) *(short*)(variant + 8) = value != 0 ? (short)-1 : (short)0;
            else *(uint*)(variant + 8) = value;
            return ((delegate* unmanaged<IntPtr, Guid*, byte*, int>)Slot(codecApi, 9))(codecApi, &key, variant) >= 0;
        }
    }

    internal sealed unsafe class H264Encoder : IDisposable
    {
        private IntPtr _transform;
        private IntPtr _codecApi;
        private IntPtr _input, _inputBuffer;
        private IntPtr _output, _outputBuffer;
        private byte[]? _sequenceHeader;
        private readonly int _fps;
        private long _clock;
        private int _bitrate;

        private readonly int _base;

        public int Width { get; }
        public int Height { get; }

        public H264Encoder(int width, int height, int fps, int bitsPerSecond)
        {
            Width = width;
            Height = height;
            _fps = fps;
            _bitrate = bitsPerSecond;
            _base = Math.Clamp(bitsPerSecond, 1_000_000, 20_000_000);
            try
            {
                _transform = MediaFoundation.CreateTransform(MediaFoundation.H264EncoderClsid);

                Guid iid = MediaFoundation.CodecApiIid;
                if (Marshal.QueryInterface(_transform, in iid, out _codecApi) < 0) _codecApi = IntPtr.Zero;
                MediaFoundation.SetCodecValue(_codecApi, MediaFoundation.LowLatency, 1, boolean: true);
                MediaFoundation.SetCodecValue(_codecApi, MediaFoundation.RateControlMode, 1);
                MediaFoundation.SetCodecValue(_codecApi, MediaFoundation.MeanBitrate, (uint)_base);
                MediaFoundation.SetCodecValue(_codecApi, MediaFoundation.MaxBitrate, (uint)_base * 3 / 2);
                MediaFoundation.SetCodecValue(_codecApi, MediaFoundation.BPictureCount, 0);
                MediaFoundation.SetCodecValue(_codecApi, MediaFoundation.CabacEnable, 1, boolean: true);
                MediaFoundation.SetCodecValue(_codecApi, MediaFoundation.GopSize, (uint)(fps * 3600));
                MediaFoundation.SetCodecValue(_codecApi, MediaFoundation.QualityVsSpeed, 33);

                IntPtr type = MediaFoundation.CreateVideoType(MediaFoundation.H264, width, height, fps);
                try
                {
                    MediaFoundation.SetUInt32(type, MediaFoundation.AverageBitrate, (uint)_base);
                    MediaFoundation.SetUInt32(type, MediaFoundation.Profile, 77);
                    MediaFoundation.SetOutputType(_transform, type);
                }
                finally { MediaFoundation.Release(ref type); }

                type = MediaFoundation.CreateVideoType(MediaFoundation.Nv12, width, height, fps);
                try { MediaFoundation.SetInputType(_transform, type); }
                finally { MediaFoundation.Release(ref type); }

                type = MediaFoundation.GetOutputCurrentType(_transform);
                try { _sequenceHeader = MediaFoundation.TryGetBlob(type, MediaFoundation.SequenceHeader); }
                finally { MediaFoundation.Release(ref type); }

                MediaFoundation.Message(_transform, 0x10000000);
                MediaFoundation.Message(_transform, 0x10000003);

                _input = MediaFoundation.CreateSample(width * height * 3 / 2, out _inputBuffer);
                int outputSize = (int)Math.Max(MediaFoundation.GetOutputStreamInfo(_transform).Size, (uint)(width * height * 2));
                _output = MediaFoundation.CreateSample(outputSize, out _outputBuffer);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void SetBitrate(int bitsPerSecond) => _bitrate = bitsPerSecond;

        public void RequestKeyFrame() => MediaFoundation.SetCodecValue(_codecApi, MediaFoundation.ForceKeyFrame, 1);

        public byte[]? Encode(IntPtr bgrx, int sourceWidth, int sourceHeight, out bool keyFrame, double frameMs = 0)
        {
            keyFrame = false;

            byte* nv12 = MediaFoundation.Lock(_inputBuffer, out _);
            try { PixelConvert.BgrxToNv12((byte*)bgrx, sourceWidth, sourceHeight, nv12, Width, Height); }
            finally { MediaFoundation.Unlock(_inputBuffer); }
            MediaFoundation.SetLength(_inputBuffer, Width * Height * 3 / 2);

            if (frameMs <= 0) frameMs = 1000.0 / _fps;
            long duration = Math.Max(1, (long)(frameMs * 10_000 * _bitrate / _base));
            MediaFoundation.SetTiming(_input, _clock, duration);
            _clock += duration;
            MediaFoundation.Check(MediaFoundation.ProcessInput(_transform, _input));

            MediaFoundation.SetLength(_outputBuffer, 0);
            int hr = MediaFoundation.ProcessOutput(_transform, _output);
            if (hr == MediaFoundation.NeedMoreInput) return null;
            MediaFoundation.Check(hr);

            keyFrame = MediaFoundation.TryGetUInt32(_output, MediaFoundation.CleanPoint, out uint clean) && clean != 0;

            byte* data = MediaFoundation.Lock(_outputBuffer, out int length);
            try
            {
                var encoded = new ReadOnlySpan<byte>(data, length);
                if (keyFrame && _sequenceHeader != null && !StartsWithParameterSet(encoded))
                {
                    var full = new byte[_sequenceHeader.Length + length];
                    _sequenceHeader.CopyTo(full, 0);
                    encoded.CopyTo(full.AsSpan(_sequenceHeader.Length));
                    return full;
                }
                return encoded.ToArray();
            }
            finally { MediaFoundation.Unlock(_outputBuffer); }
        }

        private static bool StartsWithParameterSet(ReadOnlySpan<byte> data)
        {
            for (int i = 0; i + 3 < Math.Min(data.Length, 64); i++)
            {
                if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1)
                {
                    int nal = data[i + 3] & 0x1F;
                    if (nal == 7) return true;
                    if (nal == 5 || nal == 1) return false;
                }
            }
            return false;
        }

        public void Dispose()
        {
            MediaFoundation.Release(ref _input);
            MediaFoundation.Release(ref _inputBuffer);
            MediaFoundation.Release(ref _output);
            MediaFoundation.Release(ref _outputBuffer);
            MediaFoundation.Release(ref _codecApi);
            MediaFoundation.Release(ref _transform);
        }
    }

    internal sealed unsafe class H264Decoder : IDisposable
    {
        private IntPtr _transform;
        private IntPtr _input, _inputBuffer;
        private int _inputCapacity;
        private IntPtr _output, _outputBuffer;
        private int _planeStride;
        private int _planeHeight;
        private long _frame;

        public H264Decoder()
        {
            try
            {
                _transform = MediaFoundation.CreateTransform(MediaFoundation.H264DecoderClsid);

                IntPtr attributes = MediaFoundation.GetAttributes(_transform);
                if (attributes != IntPtr.Zero)
                {
                    MediaFoundation.SetUInt32(attributes, MediaFoundation.LowLatency, 1);
                    MediaFoundation.Release(ref attributes);
                }

                IntPtr type = MediaFoundation.CreateVideoType(MediaFoundation.H264, 1280, 720, 60);
                try { MediaFoundation.SetInputType(_transform, type); }
                finally { MediaFoundation.Release(ref type); }

                SelectOutputType();
                MediaFoundation.Message(_transform, 0x10000000);
                MediaFoundation.Message(_transform, 0x10000003);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private void SelectOutputType()
        {
            for (int i = 0; ; i++)
            {
                IntPtr type = MediaFoundation.TryGetOutputAvailableType(_transform, i);
                if (type == IntPtr.Zero) throw new InvalidOperationException("H.264 decoder offers no NV12 output");
                try
                {
                    if (MediaFoundation.GetGuid(type, MediaFoundation.Subtype) != MediaFoundation.Nv12) continue;
                    MediaFoundation.SetOutputType(_transform, type);

                    ulong size = MediaFoundation.GetUInt64(type, MediaFoundation.FrameSize);
                    _planeHeight = (int)(uint)size;
                    _planeStride = MediaFoundation.TryGetUInt32(type, MediaFoundation.DefaultStride, out uint stride)
                        ? (int)stride : (int)(size >> 32);
                }
                finally { MediaFoundation.Release(ref type); }
                break;
            }

            MediaFoundation.Release(ref _output);
            MediaFoundation.Release(ref _outputBuffer);
            int outputSize = (int)Math.Max(MediaFoundation.GetOutputStreamInfo(_transform).Size, (uint)(_planeStride * _planeHeight * 3 / 2));
            _output = MediaFoundation.CreateSample(outputSize, out _outputBuffer);
        }

        public bool Decode(byte[] data, int length, byte[]? bgrx, int width, int height)
        {
            if (length > _inputCapacity)
            {
                MediaFoundation.Release(ref _input);
                MediaFoundation.Release(ref _inputBuffer);
                _inputCapacity = Math.Max(length * 2, 256 * 1024);
                _input = MediaFoundation.CreateSample(_inputCapacity, out _inputBuffer);
            }

            byte* target = MediaFoundation.Lock(_inputBuffer, out _);
            try { Marshal.Copy(data, 0, (IntPtr)target, length); }
            finally { MediaFoundation.Unlock(_inputBuffer); }
            MediaFoundation.SetLength(_inputBuffer, length);
            MediaFoundation.SetTiming(_input, _frame++ * 166_666, 166_666);

            bool produced = false;
            int hr = MediaFoundation.ProcessInput(_transform, _input);
            if (hr < 0)
            {
                produced = Drain(bgrx, width, height);
                hr = MediaFoundation.ProcessInput(_transform, _input);
                MediaFoundation.Check(hr);
            }
            return Drain(bgrx, width, height) || produced;
        }

        private bool Drain(byte[]? bgrx, int width, int height)
        {
            bool produced = false;
            for (int attempt = 0; attempt < 8; attempt++)
            {
                MediaFoundation.SetLength(_outputBuffer, 0);
                int hr = MediaFoundation.ProcessOutput(_transform, _output);
                if (hr == MediaFoundation.NeedMoreInput) break;
                if (hr == MediaFoundation.StreamChange)
                {
                    SelectOutputType();
                    continue;
                }
                MediaFoundation.Check(hr);

                byte* source = MediaFoundation.Lock(_outputBuffer, out _);
                try
                {
                    if (bgrx != null && ((width | height) & 1) == 0 && width <= _planeStride && height <= _planeHeight
                        && bgrx.Length >= width * height * 4)
                    {
                        fixed (byte* destination = bgrx)
                            PixelConvert.Nv12ToBgrx(source, _planeStride, _planeHeight, destination, width, height);
                        produced = true;
                    }
                }
                finally { MediaFoundation.Unlock(_outputBuffer); }
            }
            return produced;
        }

        public void Dispose()
        {
            MediaFoundation.Release(ref _input);
            MediaFoundation.Release(ref _inputBuffer);
            MediaFoundation.Release(ref _output);
            MediaFoundation.Release(ref _outputBuffer);
            MediaFoundation.Release(ref _transform);
        }
    }

    internal static unsafe class PixelConvert
    {
        private static readonly ParallelOptions Workers = new() { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 6) };

        public static void BgrxToNv12(byte* source, int sourceWidth, int sourceHeight, byte* target, int width, int height)
        {
            var columns = new int[width];
            for (int x = 0; x < width; x++) columns[x] = (int)((long)x * sourceWidth / width);

            IntPtr src = (IntPtr)source, dst = (IntPtr)target;
            Parallel.For(0, height / 2, Workers, row =>
            {
                uint* first = (uint*)src + (long)(row * 2) * sourceHeight / height * sourceWidth;
                uint* second = (uint*)src + (long)(row * 2 + 1) * sourceHeight / height * sourceWidth;
                byte* y0 = (byte*)dst + row * 2 * width;
                byte* y1 = y0 + width;
                byte* uv = (byte*)dst + width * height + row * width;

                for (int x = 0; x < width; x += 2)
                {
                    uint a = first[columns[x]], b = first[columns[x + 1]];
                    uint c = second[columns[x]], d = second[columns[x + 1]];
                    y0[x] = Luma(a);
                    y0[x + 1] = Luma(b);
                    y1[x] = Luma(c);
                    y1[x + 1] = Luma(d);

                    int blue = (int)((a & 255) + (b & 255) + (c & 255) + (d & 255) + 2) >> 2;
                    int green = (int)(((a >> 8) & 255) + ((b >> 8) & 255) + ((c >> 8) & 255) + ((d >> 8) & 255) + 2) >> 2;
                    int red = (int)(((a >> 16) & 255) + ((b >> 16) & 255) + ((c >> 16) & 255) + ((d >> 16) & 255) + 2) >> 2;
                    uv[x] = (byte)(((-38 * red - 74 * green + 112 * blue + 128) >> 8) + 128);
                    uv[x + 1] = (byte)(((112 * red - 94 * green - 18 * blue + 128) >> 8) + 128);
                }
            });
        }

        public static void Downscale(byte[] source, int sourceWidth, int sourceHeight,
                                     byte[] target, int width, int height)
        {
            var columns = new int[width];
            var weights = new uint[width];
            for (int x = 0; x < width; x++) (columns[x], weights[x]) = Sample(x, width, sourceWidth);

            Parallel.For(0, height, Workers, y =>
            {
                var (row, rowWeight) = Sample(y, height, sourceHeight);
                fixed (byte* src = source, dst = target)
                {
                    uint* top = (uint*)src + (long)row * sourceWidth;
                    uint* bottom = top + sourceWidth;
                    uint* output = (uint*)dst + (long)y * width;
                    for (int x = 0; x < width; x++)
                    {
                        int left = columns[x];
                        uint w = weights[x];
                        output[x] = Mix(Mix(top[left], top[left + 1], w), Mix(bottom[left], bottom[left + 1], w), rowWeight);
                    }
                }
            });
        }

        private static (int Index, uint Weight) Sample(int i, int length, int sourceLength)
        {
            double at = Math.Max(0, (i + 0.5) * sourceLength / length - 0.5);
            int index = Math.Min((int)at, sourceLength - 2);
            return (index, (uint)Math.Min(256, (at - index) * 256));
        }

        private static uint Mix(uint a, uint b, uint weight)
        {
            uint rb = ((a & 0x00FF00FF) * (256 - weight) + (b & 0x00FF00FF) * weight) >> 8;
            uint g = ((a & 0x0000FF00) * (256 - weight) + (b & 0x0000FF00) * weight) >> 8;
            return (rb & 0x00FF00FF) | (g & 0x0000FF00);
        }

        private static byte Luma(uint pixel) =>
            (byte)(((66 * (int)((pixel >> 16) & 255) + 129 * (int)((pixel >> 8) & 255) + 25 * (int)(pixel & 255) + 128) >> 8) + 16);

        public static void Nv12ToBgrx(byte* source, int stride, int planeHeight, byte* target, int width, int height)
        {
            IntPtr src = (IntPtr)source, dst = (IntPtr)target;
            Parallel.For(0, height / 2, Workers, row =>
            {
                byte* uv = (byte*)src + (long)stride * planeHeight + (long)row * stride;
                for (int line = row * 2; line < row * 2 + 2; line++)
                {
                    byte* y = (byte*)src + (long)line * stride;
                    uint* output = (uint*)dst + (long)line * width;
                    for (int x = 0; x < width; x += 2)
                    {
                        int u = uv[x] - 128, v = uv[x + 1] - 128;
                        int red = 409 * v + 128;
                        int green = -100 * u - 208 * v + 128;
                        int blue = 516 * u + 128;
                        int left = 298 * (y[x] - 16), right = 298 * (y[x + 1] - 16);
                        output[x] = Pack(left + red, left + green, left + blue);
                        output[x + 1] = Pack(right + red, right + green, right + blue);
                    }
                }
            });
        }

        private static uint Pack(int red, int green, int blue) =>
            0xFF000000u | (Clip(red >> 8) << 16) | (Clip(green >> 8) << 8) | Clip(blue >> 8);

        private static uint Clip(int value) => (uint)(value < 0 ? 0 : value > 255 ? 255 : value);
    }
}
