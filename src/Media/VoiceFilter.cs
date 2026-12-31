using System;
using System.Diagnostics;
using System.IO;

namespace Cindra.Media
{
    public interface IVoiceFilter
    {
        TimeSpan Latency { get; }

        void Process(byte[] pcm16, int count);
    }

    public static class VoiceFilter
    {
        public static IVoiceFilter Create()
        {
            try
            {
                return new RnNoiseFilter();
            }
            catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException or FileNotFoundException)
            {
                Trace.TraceWarning($"[VoiceFilter] RNNoise unavailable, using the built-in filter: {ex.Message}");
                return new NoiseSuppressor();
            }
        }
    }
}
