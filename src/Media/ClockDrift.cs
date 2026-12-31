using System;

namespace Cindra.Media
{
    internal sealed class ClockDrift
    {
        private const double MinimumSeconds = 30;
        private const double UpdateSeconds = 5;
        private const double Smallest = 10e-6;
        private const double Largest = 1e-3;
        private const long Jump = 3000;

        private long _start = -1;
        private long _offset;
        private double _count, _sumX, _sumY, _sumXX, _sumXY;
        private double _nextUpdate = MinimumSeconds;
        private long _last;

        public double Ratio { get; private set; }

        public void Restart()
        {
            _start = -1;
            _count = _sumX = _sumY = _sumXX = _sumXY = 0;
            _nextUpdate = MinimumSeconds;
        }

        public void Observe(long captured, long surplus)
        {
            if (_start >= 0 && Math.Abs(surplus - _last) > Jump) Restart();
            _last = surplus;

            if (_start < 0)
            {
                _start = captured;
                _offset = surplus;
            }

            double x = (captured - _start) / (double)AudioCodec.CaptureRate;
            double y = surplus - _offset;
            _count++;
            _sumX += x;
            _sumY += y;
            _sumXX += x * x;
            _sumXY += x * y;

            if (x < _nextUpdate) return;
            _nextUpdate = x + UpdateSeconds;

            double spread = _count * _sumXX - _sumX * _sumX;
            if (spread <= 0) return;

            double ratio = (_count * _sumXY - _sumX * _sumY) / spread / AudioCodec.CaptureRate;
            Ratio = Math.Abs(ratio) < Smallest ? 0 : Math.Clamp(ratio, -Largest, Largest);
        }
    }
}