using System;

namespace Cindra.Media
{
    public sealed class Resampler
    {
        public const int Ratio = 3;
        public const int Taps = 96;
        private const int History = Taps / Ratio - 1;

        public static readonly float[] Kernel = BuildKernel();

        private readonly float[] _low = new float[History];
        private readonly float[] _high = new float[Taps - 1];

        public void Up(ReadOnlySpan<short> source, Span<short> target)
        {
            var input = new float[History + source.Length];
            _low.CopyTo(input, 0);
            for (int i = 0; i < source.Length; i++) input[History + i] = source[i];

            for (int n = 0; n < source.Length; n++)
            {
                for (int phase = 0; phase < Ratio; phase++)
                {
                    float sum = 0;
                    for (int k = 0; k <= History; k++)
                        sum += Kernel[k * Ratio + phase] * input[History + n - k];
                    target[n * Ratio + phase] = ToSample(sum * Ratio);
                }
            }
            Array.Copy(input, source.Length, _low, 0, History);
        }

        public void DownStereo(ReadOnlySpan<short> source, Span<short> target)
        {
            int frames = source.Length / 2;
            var input = new float[Taps - 1 + frames];
            _high.CopyTo(input, 0);
            for (int i = 0; i < frames; i++) input[Taps - 1 + i] = (source[i * 2] + source[i * 2 + 1]) / 2f;

            for (int n = 0; n < frames / Ratio; n++)
            {
                float sum = 0;
                for (int k = 0; k < Taps; k++)
                    sum += Kernel[k] * input[Taps - 1 + n * Ratio - k];
                target[n] = ToSample(sum);
            }
            Array.Copy(input, frames, _high, 0, Taps - 1);
        }

        private static short ToSample(float value) => (short)Math.Clamp(value, short.MinValue, short.MaxValue);

        private static float[] BuildKernel()
        {
            const double cutoff = 7600.0 / 48000.0;
            var kernel = new float[Taps];
            double total = 0;
            for (int i = 0; i < Taps; i++)
            {
                double x = i - (Taps - 1) / 2.0;
                double sinc = Math.Sin(2 * Math.PI * cutoff * x) / (Math.PI * x);
                double window = 0.42 - 0.5 * Math.Cos(2 * Math.PI * i / (Taps - 1)) + 0.08 * Math.Cos(4 * Math.PI * i / (Taps - 1));
                kernel[i] = (float)(sinc * window);
                total += kernel[i];
            }
            for (int i = 0; i < Taps; i++) kernel[i] /= (float)total;
            return kernel;
        }
    }
}
