using System;

namespace Cindra.Media
{
    public sealed class NoiseSuppressor : IVoiceFilter
    {
        private const int SampleRate = 16000;
        private const int Hop = 160;
        private const int Window = Hop * 2;
        private const int FftSize = 512;
        private const int Bins = FftSize / 2 + 1;

        private const float MinGain = 0.12f;
        private const float NoiseBias = 1.8f;
        private const int SubWindows = 8;
        private const int FramesPerSubWindow = 20;

        public TimeSpan Latency => TimeSpan.FromSeconds(Window / (double)SampleRate);

        private static readonly float[] Shape = BuildWindow();

        private readonly float[] _input = new float[Window];
        private readonly float[] _overlap = new float[Window];
        private readonly float[] _ready = new float[Hop];
        private int _position;

        private readonly float[] _real = new float[FftSize];
        private readonly float[] _imaginary = new float[FftSize];
        private readonly float[] _smoothed = new float[Bins];
        private readonly float[] _currentMinimum = new float[Bins];
        private readonly float[][] _minima = new float[SubWindows][];
        private readonly float[] _previousClean = new float[Bins];
        private readonly float[] _gain = new float[Bins];
        private int _frames, _subWindow;
        private bool _started;

        private float _x1, _x2, _y1, _y2;

        public NoiseSuppressor()
        {
            for (int i = 0; i < SubWindows; i++)
            {
                _minima[i] = new float[Bins];
                Array.Fill(_minima[i], float.MaxValue);
            }
            Array.Fill(_currentMinimum, float.MaxValue);
        }

        public void Process(byte[] pcm16, int count)
        {
            for (int i = 0; i + 1 < count; i += 2)
            {
                float sample = HighPass(BitConverter.ToInt16(pcm16, i));
                float output = _ready[_position];
                _input[Hop + _position] = sample;
                if (++_position == Hop)
                {
                    ProcessFrame();
                    _position = 0;
                }

                short value = (short)Math.Clamp(output, short.MinValue, short.MaxValue);
                pcm16[i] = (byte)value;
                pcm16[i + 1] = (byte)(value >> 8);
            }
        }

        private float HighPass(float x)
        {
            const float b0 = 0.972613f, b1 = -1.945226f, b2 = 0.972613f;
            const float a1 = -1.944477f, a2 = 0.945976f;

            float y = b0 * x + b1 * _x1 + b2 * _x2 - a1 * _y1 - a2 * _y2;
            _x2 = _x1; _x1 = x;
            _y2 = _y1; _y1 = y;
            return y;
        }

        private void ProcessFrame()
        {
            float energy = 0;
            for (int i = 0; i < Window; i++)
            {
                _real[i] = _input[i] * Shape[i];
                energy += _real[i] * _real[i];
            }
            Array.Clear(_real, Window, FftSize - Window);
            Array.Clear(_imaginary);
            Transform(_real, _imaginary, inverse: false);

            bool informative = energy > Window;

            for (int k = 0; k < Bins; k++)
            {
                float power = _real[k] * _real[k] + _imaginary[k] * _imaginary[k];
                if (informative)
                {
                    _smoothed[k] = _started ? 0.8f * _smoothed[k] + 0.2f * power : power;
                    _currentMinimum[k] = Math.Min(_currentMinimum[k], _smoothed[k]);
                }

                float minimum = _currentMinimum[k];
                for (int w = 0; w < SubWindows; w++)
                    minimum = Math.Min(minimum, _minima[w][k]);

                if (minimum == float.MaxValue)
                {
                    _gain[k] = 1;
                    continue;
                }

                float noise = minimum * NoiseBias + 1e-3f;
                float posterior = power / noise;
                float prior = 0.97f * (_previousClean[k] / noise) + 0.03f * Math.Max(posterior - 1, 0);
                _gain[k] = Math.Max(MinGain, prior / (1 + prior));
                _previousClean[k] = _gain[k] * _gain[k] * power;
            }

            if (informative)
            {
                _started = true;
                if (++_frames == FramesPerSubWindow)
                {
                    _currentMinimum.CopyTo(_minima[_subWindow], 0);
                    Array.Copy(_smoothed, _currentMinimum, Bins);
                    _subWindow = (_subWindow + 1) % SubWindows;
                    _frames = 0;
                }
            }

            float previous = _gain[0];
            for (int k = 0; k < Bins; k++)
            {
                float next = k + 1 < Bins ? _gain[k + 1] : _gain[k];
                float gain = 0.25f * previous + 0.5f * _gain[k] + 0.25f * next;
                previous = _gain[k];

                _real[k] *= gain;
                _imaginary[k] *= gain;
                if (k > 0 && k < Bins - 1)
                {
                    _real[FftSize - k] *= gain;
                    _imaginary[FftSize - k] *= gain;
                }
            }

            Transform(_real, _imaginary, inverse: true);

            for (int i = 0; i < Window; i++)
                _overlap[i] += _real[i] * Shape[i];

            Array.Copy(_overlap, _ready, Hop);
            Array.Copy(_overlap, Hop, _overlap, 0, Window - Hop);
            Array.Clear(_overlap, Window - Hop, Hop);
            Array.Copy(_input, Hop, _input, 0, Window - Hop);
        }

        private static float[] BuildWindow()
        {
            var window = new float[Window];
            for (int i = 0; i < Window; i++)
                window[i] = (float)Math.Sin(Math.PI * i / Window);
            return window;
        }

        private static void Transform(float[] real, float[] imaginary, bool inverse)
        {
            int n = real.Length;
            for (int i = 1, j = 0; i < n; i++)
            {
                int bit = n >> 1;
                for (; (j & bit) != 0; bit >>= 1) j ^= bit;
                j |= bit;
                if (i < j)
                {
                    (real[i], real[j]) = (real[j], real[i]);
                    (imaginary[i], imaginary[j]) = (imaginary[j], imaginary[i]);
                }
            }

            for (int length = 2; length <= n; length <<= 1)
            {
                double angle = 2 * Math.PI / length * (inverse ? 1 : -1);
                float stepReal = (float)Math.Cos(angle), stepImaginary = (float)Math.Sin(angle);
                for (int start = 0; start < n; start += length)
                {
                    float wr = 1, wi = 0;
                    for (int k = 0; k < length / 2; k++)
                    {
                        int a = start + k, b = a + length / 2;
                        float tr = real[b] * wr - imaginary[b] * wi;
                        float ti = real[b] * wi + imaginary[b] * wr;
                        real[b] = real[a] - tr; imaginary[b] = imaginary[a] - ti;
                        real[a] += tr; imaginary[a] += ti;
                        (wr, wi) = (wr * stepReal - wi * stepImaginary, wr * stepImaginary + wi * stepReal);
                    }
                }
            }

            if (!inverse) return;
            for (int i = 0; i < n; i++)
            {
                real[i] /= n;
                imaginary[i] /= n;
            }
        }
    }
}
