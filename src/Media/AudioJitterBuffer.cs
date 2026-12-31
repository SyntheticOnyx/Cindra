using System;
using System.Collections.Generic;
using System.Linq;

namespace Cindra.Media
{
    public sealed class AudioJitterBuffer
    {
        public static readonly byte[] Lost = Array.Empty<byte>();

        private const int StartFrames = 6;
        private const int MaxFrames = 12;
        private const int StartTimeoutMs = 120;
        private const int IdleTimeoutMs = 100;

        private readonly SortedDictionary<long, byte[]> _frames = new();
        private bool _hasHighest;
        private long _highest;
        private long _next;
        private bool _playing;
        private long _fillingSince;
        private long _emptySince = -1;

        public int Count => _frames.Count;

        public bool IsWaiting => _playing && _frames.Count > 0 && !_frames.ContainsKey(_next);

        public void Add(ushort? sequence, byte[] frame, long now)
        {
            long key;
            if (!_hasHighest)
            {
                key = sequence ?? 0;
                _hasHighest = true;
                _highest = key;
            }
            else
            {
                key = sequence is ushort s ? _highest + (short)(s - (ushort)_highest) : _highest + 1;
                if (Math.Abs(key - _highest) > 250)
                {
                    Clear();
                    _hasHighest = true;
                    _highest = key;
                }
            }

            if (_playing && key < _next) return;

            if (!_playing && _frames.Count == 0) _fillingSince = now;
            _frames[key] = frame;
            _highest = Math.Max(_highest, key);

            if (_frames.Count > MaxFrames)
            {
                while (_frames.Count > StartFrames) _frames.Remove(_frames.Keys.First());
                _next = _frames.Keys.First();
            }
        }

        public byte[]? Take(long now, bool urgent)
        {
            if (_frames.Count == 0)
            {
                if (_emptySince < 0) _emptySince = now;
                else if (now - _emptySince > IdleTimeoutMs) _playing = false;
                return null;
            }
            _emptySince = -1;

            if (!_playing)
            {
                if (_frames.Count < StartFrames && now - _fillingSince < StartTimeoutMs) return null;
                _playing = true;
                _next = _frames.Keys.First();
            }

            if (_frames.Remove(_next, out var frame))
            {
                _next++;
                return frame;
            }

            if (!urgent) return null;

            long first = _frames.Keys.First();
            if (first - _next > 3 || first < _next)
            {
                _frames.Remove(first, out frame);
                _next = first + 1;
                return frame;
            }

            _next++;
            return Lost;
        }

        public void Clear()
        {
            _frames.Clear();
            _hasHighest = false;
            _playing = false;
            _emptySince = -1;
        }
    }
}
