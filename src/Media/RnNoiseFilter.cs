using RNNoise.NET;
using System;

namespace Cindra.Media
{
    public sealed class RnNoiseFilter : IVoiceFilter
    {
        private const int Frame = 160;
        private const int Ratio = Resampler.Ratio;
        private const int Taps = Resampler.Taps;
        private const int History = Taps / Ratio - 1;

        private static readonly float[] Kernel = Resampler.Kernel;

        private readonly IntPtr _state;
        private readonly float[] _input = new float[History + Frame];
        private readonly float[] _wide = new float[Native.FRAME_SIZE];
        private readonly float[] _clean = new float[Taps - 1 + Native.FRAME_SIZE];
        private readonly float[] _output = new float[Frame];
        private int _position;

        public TimeSpan Latency => TimeSpan.FromMilliseconds(22);

        public RnNoiseFilter()
        {
            _state = Native.rnnoise_create(IntPtr.Zero);
            if (_state == IntPtr.Zero) throw new DllNotFoundException("rnnoise_create failed");
        }

        ~RnNoiseFilter()
        {
            if (_state != IntPtr.Zero) Native.rnnoise_destroy(_state);
        }

        public void Process(byte[] pcm16, int count)
        {
            for (int i = 0; i + 1 < count; i += 2)
            {
                float output = _output[_position];
                _input[History + _position] = BitConverter.ToInt16(pcm16, i);
                if (++_position == Frame)
                {
                    ProcessFrame();
                    _position = 0;
                }

                short value = (short)Math.Clamp(output, short.MinValue, short.MaxValue);
                pcm16[i] = (byte)value;
                pcm16[i + 1] = (byte)(value >> 8);
            }
        }

        private unsafe void ProcessFrame()
        {
            for (int n = 0; n < Frame; n++)
            {
                for (int phase = 0; phase < Ratio; phase++)
                {
                    float sum = 0;
                    for (int k = 0; k <= History; k++)
                        sum += Kernel[k * Ratio + phase] * _input[History + n - k];
                    _wide[n * Ratio + phase] = sum * Ratio;
                }
            }
            Array.Copy(_input, Frame, _input, 0, History);

            fixed (float* wide = _wide)
            fixed (float* clean = &_clean[Taps - 1])
                Native.rnnoise_process_frame(_state, clean, wide);
            GC.KeepAlive(this);

            for (int n = 0; n < Frame; n++)
            {
                float sum = 0;
                for (int k = 0; k < Taps; k++)
                    sum += Kernel[k] * _clean[Taps - 1 + n * Ratio - k];
                _output[n] = sum;
            }
            Array.Copy(_clean, Native.FRAME_SIZE, _clean, 0, Taps - 1);
        }
    }
}
