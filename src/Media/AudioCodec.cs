using System;

namespace Cindra.Media
{
    public static class AudioCodec
    {
        public const int CaptureRate = 16000;
        public const int PlayRate = 48000;
        public const int CaptureSamples = CaptureRate / 50;
        public const int PlaySamples = PlayRate / 50;
        public const int CaptureFrameBytes = CaptureSamples * 2;
        public const int StereoFrameBytes = PlaySamples * 4;

        private const int StateBytes = 3;
        public const int VoiceFrameBytes = StateBytes + CaptureSamples / 2;
        public const int StreamFrameBytes = StateBytes * 2 + PlaySamples;
        public const int VoiceHeaderSize = 5;
        public const byte SilentFlag = 1;

        private static readonly short[] Steps =
        {
            7, 8, 9, 10, 11, 12, 13, 14, 16, 17,
            19, 21, 23, 25, 28, 31, 34, 37, 41, 45,
            50, 55, 60, 66, 73, 80, 88, 97, 107, 118,
            130, 143, 157, 173, 190, 209, 230, 253, 279, 307,
            337, 371, 408, 449, 494, 544, 598, 658, 724, 796,
            876, 963, 1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066,
            2272, 2499, 2749, 3024, 3327, 3660, 4026, 4428, 4871, 5358,
            5894, 6484, 7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899,
            15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767
        };

        private static readonly int[] IndexShift = { -1, -1, -1, -1, 2, 4, 6, 8 };

        public struct State
        {
            public int Sample;
            public int Index;
        }

        public static void EncodeVoice(ReadOnlySpan<short> pcm, Span<byte> frame, ref State state)
        {
            WriteState(frame, state);
            for (int i = 0; i < CaptureSamples / 2; i++)
            {
                int low = Encode(pcm[i * 2], ref state);
                int high = Encode(pcm[i * 2 + 1], ref state);
                frame[StateBytes + i] = (byte)(low | high << 4);
            }
        }

        public static void DecodeVoice(ReadOnlySpan<byte> frame, Span<short> pcm)
        {
            var state = ReadState(frame);
            for (int i = 0; i < CaptureSamples / 2; i++)
            {
                pcm[i * 2] = Decode(frame[StateBytes + i] & 15, ref state);
                pcm[i * 2 + 1] = Decode(frame[StateBytes + i] >> 4, ref state);
            }
        }

        public static void EncodeStream(ReadOnlySpan<short> pcm, Span<byte> frame, ref State left, ref State right)
        {
            WriteState(frame, left);
            WriteState(frame[StateBytes..], right);
            for (int i = 0; i < PlaySamples; i++)
            {
                int low = Encode(pcm[i * 2], ref left);
                int high = Encode(pcm[i * 2 + 1], ref right);
                frame[StateBytes * 2 + i] = (byte)(low | high << 4);
            }
        }

        public static void DecodeStream(ReadOnlySpan<byte> frame, Span<short> pcm)
        {
            var left = ReadState(frame);
            var right = ReadState(frame[StateBytes..]);
            for (int i = 0; i < PlaySamples; i++)
            {
                pcm[i * 2] = Decode(frame[StateBytes * 2 + i] & 15, ref left);
                pcm[i * 2 + 1] = Decode(frame[StateBytes * 2 + i] >> 4, ref right);
            }
        }

        private static void WriteState(Span<byte> target, State state)
        {
            target[0] = (byte)state.Sample;
            target[1] = (byte)(state.Sample >> 8);
            target[2] = (byte)state.Index;
        }

        private static State ReadState(ReadOnlySpan<byte> source) => new()
        {
            Sample = (short)(source[0] | source[1] << 8),
            Index = Math.Min((int)source[2], Steps.Length - 1)
        };

        private static int Encode(short sample, ref State state)
        {
            int step = Steps[state.Index];
            int difference = sample - state.Sample;
            int code = 0;
            if (difference < 0)
            {
                code = 8;
                difference = -difference;
            }
            if (difference >= step)
            {
                code |= 4;
                difference -= step;
            }
            if (difference >= step >> 1)
            {
                code |= 2;
                difference -= step >> 1;
            }
            if (difference >= step >> 2) code |= 1;

            Decode(code, ref state);
            return code;
        }

        private static short Decode(int code, ref State state)
        {
            int step = Steps[state.Index];
            int delta = step >> 3;
            if ((code & 4) != 0) delta += step;
            if ((code & 2) != 0) delta += step >> 1;
            if ((code & 1) != 0) delta += step >> 2;

            state.Sample = Math.Clamp(state.Sample + ((code & 8) != 0 ? -delta : delta), short.MinValue, short.MaxValue);
            state.Index = Math.Clamp(state.Index + IndexShift[code & 7], 0, Steps.Length - 1);
            return (short)state.Sample;
        }
    }
}