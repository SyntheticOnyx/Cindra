using System;
using System.Runtime.InteropServices;

namespace Cindra.Media
{
    public sealed class EchoCanceller
    {
        private const int Block = 64;
        private const int Size = Block * 2;
        private const int Bins = Block + 1;
        private const int Partitions = 96;
        private const int Weights = Partitions * Bins;

        private const float StepSize = 1f;
        private const float Regularization = 0.1f;
        private const int ConstrainedPerBlock = 2;
        private const int CompareBlocks = 8;
        private const int WinsToAdopt = 2;
        private const float ResidualWeight = 0.15f;
        private const float MinimumGain = 0.05f;
        private const float AudibleEnergy = 0.005f;
        private const int LossesToForget = 12;

        private const int Capacity = 8192;
        private const int MaximumLag = 1600;
        private const int KeptLag = 640;

        private static readonly float[] Cosine = new float[Size / 2];
        private static readonly float[] Sine = new float[Size / 2];
        private static readonly int[] Reversed = new int[Size];

        private readonly object _queueLock = new();
        private readonly float[] _queue = new float[Capacity];
        private int _queueStart;
        private int _queued;
        private readonly Resampler _down = new();
        private readonly ClockDrift _drift = new();
        private double _fraction;
        private long _rendered;
        private long _captured;

        private readonly float[] _spectraRe = new float[Weights];
        private readonly float[] _spectraIm = new float[Weights];
        private readonly float[] _activeRe = new float[Weights];
        private readonly float[] _activeIm = new float[Weights];
        private readonly float[] _trialRe = new float[Weights];
        private readonly float[] _trialIm = new float[Weights];
        private readonly float[] _power = new float[Bins];
        private readonly float[] _re = new float[Size];
        private readonly float[] _im = new float[Size];
        private readonly float[] _previous = new float[Block];
        private readonly float[] _reference = new float[Block];
        private readonly float[] _microphone = new float[Block];
        private readonly float[] _activeEcho = new float[Block];
        private readonly float[] _trialEcho = new float[Block];
        private readonly float[] _trialError = new float[Block];

        private int _newest;
        private int _constraint;
        private int _compared;
        private int _wins;
        private int _losses;
        private float _referenceEnergy;
        private float _microphoneEnergy;
        private float _activeEnergy;
        private float _trialEnergy;
        private float _echoHold;
        private float _gain = 1f;

        static EchoCanceller()
        {
            for (int i = 0; i < Size / 2; i++)
            {
                Cosine[i] = (float)Math.Cos(2 * Math.PI * i / Size);
                Sine[i] = (float)Math.Sin(2 * Math.PI * i / Size);
            }

            int bits = (int)Math.Round(Math.Log2(Size));
            for (int i = 0; i < Size; i++)
            {
                int reversed = 0;
                for (int b = 0; b < bits; b++) reversed |= ((i >> b) & 1) << (bits - 1 - b);
                Reversed[i] = reversed;
            }
        }

        public void Render(ReadOnlySpan<byte> stereo48k)
        {
            var source = MemoryMarshal.Cast<byte, short>(stereo48k);
            var mono = new short[source.Length / 2 / Resampler.Ratio];
            lock (_queueLock)
            {
                _down.DownStereo(source, mono);
                foreach (short sample in mono)
                {
                    if (_queued == Capacity) Drop(1);
                    _queue[(_queueStart + _queued) % Capacity] = sample / 32768f;
                    _queued++;
                }
                _rendered += mono.Length;
            }
        }

        public void Skip(int samples)
        {
            lock (_queueLock)
            {
                Drop(Math.Min(samples, _queued));
                _drift.Restart();
            }
        }

        public void Process(byte[] pcm16, int count)
        {
            var samples = MemoryMarshal.Cast<byte, short>(pcm16.AsSpan(0, count));
            for (int offset = 0; offset + Block <= samples.Length; offset += Block)
                ProcessBlock(samples.Slice(offset, Block));
        }

        private void Drop(int samples)
        {
            _queueStart = (_queueStart + samples) % Capacity;
            _queued -= samples;
        }

        private void TakeReference()
        {
            lock (_queueLock)
            {
                _captured += Block;
                _drift.Observe(_captured, _rendered - _captured);
                if (_queued > MaximumLag)
                {
                    Drop(_queued - KeptLag);
                    _drift.Restart();
                }

                double step = 1 + _drift.Ratio;
                for (int i = 0; i < Block; i++)
                {
                    if (_queued <= 0)
                    {
                        _reference[i] = 0f;
                        continue;
                    }

                    _reference[i] = step == 1 ? _queue[_queueStart] : Interpolate(_fraction);
                    _fraction += step;
                    int whole = (int)_fraction;
                    _fraction -= whole;
                    Drop(Math.Min(whole, _queued));
                }
            }
        }

        private float Interpolate(double fraction)
        {
            float t = (float)fraction;
            float before = _queue[(_queueStart + Capacity - 1) % Capacity];
            float here = _queue[_queueStart];
            float next = _queued > 1 ? _queue[(_queueStart + 1) % Capacity] : here;
            float after = _queued > 2 ? _queue[(_queueStart + 2) % Capacity] : next;
            return here + 0.5f * t * (next - before
                + t * (2 * before - 5 * here + 4 * next - after
                + t * (3 * (here - next) + after - before)));
        }

        private void ProcessBlock(Span<short> samples)
        {
            TakeReference();
            for (int i = 0; i < Block; i++) _microphone[i] = samples[i] / 32768f;

            AddSpectrum();
            Estimate(_activeRe, _activeIm, _activeEcho);
            Estimate(_trialRe, _trialIm, _trialEcho);
            for (int i = 0; i < Block; i++) _trialError[i] = _microphone[i] - _trialEcho[i];

            Adapt();
            Compare();
            Write(samples);
        }

        private void AddSpectrum()
        {
            _newest = (_newest + Partitions - 1) % Partitions;
            for (int i = 0; i < Block; i++)
            {
                _re[i] = _previous[i];
                _re[i + Block] = _reference[i];
                _previous[i] = _reference[i];
            }
            Array.Clear(_im);
            Transform(_re, _im, false);

            int start = _newest * Bins;
            for (int k = 0; k < Bins; k++)
            {
                _spectraRe[start + k] = _re[k];
                _spectraIm[start + k] = _im[k];
            }

            Array.Clear(_power);
            for (int p = 0; p < Partitions; p++)
            {
                int at = p * Bins;
                for (int k = 0; k < Bins; k++)
                    _power[k] += _spectraRe[at + k] * _spectraRe[at + k] + _spectraIm[at + k] * _spectraIm[at + k];
            }
        }

        private void Estimate(float[] weightRe, float[] weightIm, float[] echo)
        {
            Array.Clear(_re);
            Array.Clear(_im);
            for (int p = 0; p < Partitions; p++)
            {
                int w = p * Bins;
                int x = (_newest + p) % Partitions * Bins;
                for (int k = 0; k < Bins; k++)
                {
                    _re[k] += weightRe[w + k] * _spectraRe[x + k] - weightIm[w + k] * _spectraIm[x + k];
                    _im[k] += weightRe[w + k] * _spectraIm[x + k] + weightIm[w + k] * _spectraRe[x + k];
                }
            }
            Invert();
            for (int i = 0; i < Block; i++) echo[i] = _re[Block + i];
        }

        private void Invert()
        {
            for (int k = Bins; k < Size; k++)
            {
                _re[k] = _re[Size - k];
                _im[k] = -_im[Size - k];
            }
            Transform(_re, _im, true);
        }

        private void Adapt()
        {
            Array.Clear(_re);
            Array.Clear(_im);
            for (int i = 0; i < Block; i++) _re[Block + i] = _trialError[i];
            Transform(_re, _im, false);

            Span<float> errorRe = stackalloc float[Bins];
            Span<float> errorIm = stackalloc float[Bins];
            for (int k = 0; k < Bins; k++)
            {
                float step = StepSize / (_power[k] + Regularization);
                errorRe[k] = _re[k] * step;
                errorIm[k] = _im[k] * step;
            }

            for (int p = 0; p < Partitions; p++)
            {
                int w = p * Bins;
                int x = (_newest + p) % Partitions * Bins;
                for (int k = 0; k < Bins; k++)
                {
                    _trialRe[w + k] += _spectraRe[x + k] * errorRe[k] + _spectraIm[x + k] * errorIm[k];
                    _trialIm[w + k] += _spectraRe[x + k] * errorIm[k] - _spectraIm[x + k] * errorRe[k];
                }
            }

            for (int i = 0; i < ConstrainedPerBlock; i++)
            {
                Constrain(_constraint);
                _constraint = (_constraint + 1) % Partitions;
            }
        }

        private void Constrain(int partition)
        {
            int at = partition * Bins;
            for (int k = 0; k < Bins; k++)
            {
                _re[k] = _trialRe[at + k];
                _im[k] = _trialIm[at + k];
            }
            Invert();
            Array.Clear(_re, Block, Block);
            Array.Clear(_im);
            Transform(_re, _im, false);
            for (int k = 0; k < Bins; k++)
            {
                _trialRe[at + k] = _re[k];
                _trialIm[at + k] = _im[k];
            }
        }

        private void Compare()
        {
            for (int i = 0; i < Block; i++)
            {
                float active = _microphone[i] - _activeEcho[i];
                _referenceEnergy += _reference[i] * _reference[i];
                _microphoneEnergy += _microphone[i] * _microphone[i];
                _activeEnergy += active * active;
                _trialEnergy += _trialError[i] * _trialError[i];
            }
            if (++_compared < CompareBlocks) return;

            if (_referenceEnergy > 1e-4f)
            {
                bool better = _trialEnergy < 0.8f * _activeEnergy && _trialEnergy < _microphoneEnergy;
                _wins = better ? _wins + 1 : 0;
                if (_wins >= WinsToAdopt)
                {
                    _trialRe.CopyTo(_activeRe, 0);
                    _trialIm.CopyTo(_activeIm, 0);
                    _wins = 0;
                }
                else if (_trialEnergy > 4f * MathF.Max(_activeEnergy, _microphoneEnergy) + AudibleEnergy)
                {
                    _activeRe.CopyTo(_trialRe, 0);
                    _activeIm.CopyTo(_trialIm, 0);
                }

                bool addsNoise = _activeEnergy > 2f * _microphoneEnergy + AudibleEnergy;
                _losses = addsNoise ? _losses + 1 : 0;
                if (_losses >= LossesToForget)
                {
                    Array.Clear(_activeRe);
                    Array.Clear(_activeIm);
                    _losses = 0;
                }
            }

            _compared = 0;
            _referenceEnergy = _microphoneEnergy = _activeEnergy = _trialEnergy = 0;
        }

        private void Write(Span<short> samples)
        {
            float echo = 0, clean = 0, raw = 0;
            for (int i = 0; i < Block; i++)
            {
                float error = _microphone[i] - _activeEcho[i];
                echo += _activeEcho[i] * _activeEcho[i];
                clean += error * error;
                raw += _microphone[i] * _microphone[i];
            }

            bool harmful = clean > raw;
            _echoHold = Math.Max(echo, _echoHold * 0.8f);
            float ratio = clean / (clean + ResidualWeight * _echoHold + 1e-12f);
            float target = _echoHold < 1e-9f ? 1f : Math.Max(MinimumGain, ratio * ratio);
            float next = _gain + (target - _gain) * (target > _gain ? 0.6f : 0.3f);
            if (next > 0.999f) next = 1f;

            for (int i = 0; i < Block; i++)
            {
                float value = harmful ? _microphone[i] : _microphone[i] - _activeEcho[i];
                float gain = _gain + (next - _gain) * (i + 1) / Block;
                samples[i] = (short)Math.Clamp(MathF.Round(value * gain * 32768f), short.MinValue, short.MaxValue);
            }
            _gain = next;
        }

        private static void Transform(float[] re, float[] im, bool inverse)
        {
            for (int i = 0; i < Size; i++)
            {
                int j = Reversed[i];
                if (j <= i) continue;
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }

            for (int length = 2; length <= Size; length <<= 1)
            {
                int half = length >> 1;
                int stride = Size / length;
                for (int start = 0; start < Size; start += length)
                {
                    for (int k = 0; k < half; k++)
                    {
                        float c = Cosine[k * stride];
                        float s = inverse ? Sine[k * stride] : -Sine[k * stride];
                        int a = start + k, b = a + half;
                        float tr = re[b] * c - im[b] * s;
                        float ti = re[b] * s + im[b] * c;
                        re[b] = re[a] - tr;
                        im[b] = im[a] - ti;
                        re[a] += tr;
                        im[a] += ti;
                    }
                }
            }

            if (!inverse) return;
            for (int i = 0; i < Size; i++)
            {
                re[i] /= Size;
                im[i] /= Size;
            }
        }
    }
}
