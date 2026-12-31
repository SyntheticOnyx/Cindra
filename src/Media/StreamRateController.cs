using System;

namespace Cindra.Media
{
    public sealed class StreamRateController
    {
        private const double VoiceBitsPerSecond = 100_000;
        private const double StreamAudioBitsPerSecond = 420_000;
        private const double MinBitsPerSecond = 500_000;
        private const double UnlimitedBitsPerSecond = 200_000_000;
        private const double StartBitsPerSecond = 3_000_000;
        private const int SilenceTimeoutMs = 6000;
        private const long MinQuality = 25;

        private readonly object _lock = new();
        private int _limitMbps = 10;
        private int _viewers = 1;
        private bool _withAudio;
        private double _estimate = double.MaxValue;

        private int _worstLoss;
        private int _worstQueueMs;
        private bool _hasReport;
        private bool _everReported;
        private long _lastReportTick;

        private long _lastTuneTick;
        private long _holdUntil;
        private double _ceiling = double.MaxValue;
        private long _ceilingUntil;
        private long _bytesSinceTune;
        private long _changedBytes;
        private int _changedFrames;
        private long _qualityDrop;

        public double Scale { get; private set; } = 1.0;

        private volatile bool _refreshRequested;

        public void RequestRefresh() => _refreshRequested = true;

        public bool ConsumeRefresh()
        {
            if (!_refreshRequested) return false;
            _refreshRequested = false;
            return true;
        }

        public int LimitMbps
        {
            get { lock (_lock) return _limitMbps; }
            set { lock (_lock) _limitMbps = Math.Max(0, value); }
        }

        public int Viewers
        {
            get { lock (_lock) return _viewers; }
            set { lock (_lock) _viewers = Math.Max(1, value); }
        }

        public bool WithAudio
        {
            get { lock (_lock) return _withAudio; }
            set { lock (_lock) _withAudio = value; }
        }

        public double BitsPerSecond
        {
            get { lock (_lock) return Math.Max(MinBitsPerSecond, Math.Min(_estimate, Cap())); }
        }

        private double Cap() => _limitMbps <= 0
            ? UnlimitedBitsPerSecond
            : _limitMbps * 1_000_000.0 / _viewers - VoiceBitsPerSecond - (_withAudio ? StreamAudioBitsPerSecond : 0);

        public long Quality(long presetQuality)
        {
            lock (_lock)
                return Math.Max(Math.Min(presetQuality, MinQuality), presetQuality - _qualityDrop);
        }

        public void Reset()
        {
            lock (_lock)
            {
                _estimate = Math.Min(StartBitsPerSecond, Cap() * 0.5);
                _everReported = false;
                _hasReport = false;
                _worstLoss = 0;
                _worstQueueMs = 0;
                _bytesSinceTune = 0;
                _lastTuneTick = Environment.TickCount64;
                _holdUntil = 0;
                _ceiling = double.MaxValue;
                _qualityDrop = 0;
                Scale = 1.0;
                _changedBytes = 0;
                _changedFrames = 0;
            }
        }

        public void Report(int lossPermille, int queueDelayMs)
        {
            lock (_lock)
            {
                _worstLoss = Math.Max(_worstLoss, lossPermille);
                _worstQueueMs = Math.Max(_worstQueueMs, queueDelayMs);
                _hasReport = true;
                _everReported = true;
                _lastReportTick = Environment.TickCount64;
            }
        }

        public void OnFrame(int bytes, bool contentChanged)
        {
            lock (_lock)
            {
                _bytesSinceTune += bytes;
                if (contentChanged)
                {
                    _changedBytes += bytes;
                    _changedFrames++;
                }
            }
        }

        public void Tune(long now)
        {
            lock (_lock)
            {
                long elapsed = now - _lastTuneTick;
                if (elapsed < 1000) return;
                _lastTuneTick = now;

                double current = Math.Max(MinBitsPerSecond, Math.Min(_estimate, Cap()));
                double sent = _bytesSinceTune * 8000.0 / elapsed;
                _bytesSinceTune = 0;

                bool congested = false;
                int loss = 0, queueMs = 0;
                if (_hasReport)
                {
                    loss = _worstLoss;
                    queueMs = _worstQueueMs;
                    if (loss > 200 || _worstQueueMs > 150) congested = true;
                    else if (_worstQueueMs > 80) _estimate = current * 0.95;
                    else if (now >= _holdUntil)
                    {
                        if (now >= _ceilingUntil) _ceiling = double.MaxValue;
                        _estimate = current >= _ceiling
                            ? current * 1.02 + 30_000
                            : current * (loss <= 30 ? 1.15 : 1.05) + 100_000;
                    }

                    _hasReport = false;
                    _worstLoss = 0;
                    _worstQueueMs = 0;
                }
                else if (_everReported && now - _lastReportTick > SilenceTimeoutMs && sent > MinBitsPerSecond)
                {
                    congested = true;
                }

                if (congested && now >= _holdUntil)
                {
                    double delivered = sent * (1000 - loss) / 1000;
                    double basis = Math.Min(current, Math.Max(delivered, current * 0.3));
                    _estimate = Math.Max(MinBitsPerSecond, basis * (queueMs > 300 ? 0.6 : 0.85));
                    _holdUntil = now + 1500;
                    _ceiling = Math.Max(MinBitsPerSecond, basis * 0.75);
                    _ceilingUntil = now + 30_000;
                }

                TunePicture(idle: sent < current * 0.4);
            }
        }

        private void TunePicture(bool idle)
        {
            double bytesPerFrame = _changedFrames == 0 ? 0 : (double)_changedBytes / _changedFrames;
            double possibleFps = idle || bytesPerFrame == 0
                ? double.MaxValue
                : Math.Max(MinBitsPerSecond, Math.Min(_estimate, Cap())) / (bytesPerFrame * 8);
            _changedBytes = 0;
            _changedFrames = 0;

            if (possibleFps < 12)
            {
                if (_qualityDrop < 24) _qualityDrop += 8;
                else if (Scale > 0.5) Scale -= 0.25;
            }
            else if (Scale < 1.0 && possibleFps * Scale * Scale / ((Scale + 0.25) * (Scale + 0.25)) > 15)
            {
                Scale += 0.25;
            }
            else if (_qualityDrop > 0 && possibleFps > 18)
            {
                _qualityDrop -= 4;
            }
        }
    }
}
