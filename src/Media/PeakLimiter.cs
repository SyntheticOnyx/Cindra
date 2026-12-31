using System;

namespace Cindra.Media
{
    public sealed class PeakLimiter
    {
        public const int Ceiling = short.MaxValue * 8 / 10;
        private const float AttackStep = 1f / 32;
        private const float ReleaseStep = 1f / 3200;

        private float _gain = 1f;

        public byte[] Process(int[] samples)
        {
            var needed = new float[samples.Length];
            float next = 1f;
            for (int i = samples.Length - 1; i >= 0; i--)
            {
                int magnitude = Math.Abs(samples[i]);
                float limit = magnitude > Ceiling ? (float)Ceiling / magnitude : 1f;
                next = Math.Min(limit, next + AttackStep);
                needed[i] = next;
            }

            var output = new byte[samples.Length * 2];
            for (int i = 0; i < samples.Length; i++)
            {
                _gain = Math.Min(needed[i], _gain + ReleaseStep);
                int value = Math.Clamp((int)(samples[i] * _gain), -Ceiling, Ceiling);
                output[i * 2] = (byte)value;
                output[i * 2 + 1] = (byte)(value >> 8);
            }
            return output;
        }
    }
}
