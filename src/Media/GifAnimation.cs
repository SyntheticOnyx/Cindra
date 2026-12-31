using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Cindra.Media
{
    public sealed class GifAnimation
    {
        private const long MaxBytes = 256L * 1024 * 1024;

        public IReadOnlyList<BitmapSource> Frames { get; }
        public IReadOnlyList<TimeSpan> Delays { get; }

        private GifAnimation(IReadOnlyList<BitmapSource> frames, IReadOnlyList<TimeSpan> delays)
        {
            Frames = frames;
            Delays = delays;
        }

        public DispatcherTimer CreateTimer(Image target)
        {
            int index = 0;
            var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = Delays[0] };
            timer.Tick += (_, _) =>
            {
                index = (index + 1) % Frames.Count;
                target.Source = Frames[index];
                timer.Interval = Delays[index];
            };
            return timer;
        }

        public static Task<GifAnimation?> LoadAsync(byte[] gifBytes)
        {
            var result = new TaskCompletionSource<GifAnimation?>(TaskCreationOptions.RunContinuationsAsynchronously);

            var composer = new Thread(() =>
            {
                try
                {
                    result.SetResult(Compose(gifBytes));
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning($"[GifAnimation] Composition failed: {ex.Message}");
                    result.SetResult(null);
                }
                finally
                {
                    Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
            })
            { IsBackground = true };
            composer.SetApartmentState(ApartmentState.STA);
            composer.Start();

            return result.Task;
        }

        private static GifAnimation? Compose(byte[] gifBytes)
        {
            using var stream = new MemoryStream(gifBytes);
            var decoder = new GifBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            int count = decoder.Frames.Count;
            if (count <= 1) return null;

            int width = Query(decoder.Metadata, "/logscrdesc/Width", decoder.Frames[0].PixelWidth);
            int height = Query(decoder.Metadata, "/logscrdesc/Height", decoder.Frames[0].PixelHeight);
            double scale = Math.Min(1.0, Math.Sqrt(MaxBytes / (width * (double)height * 4 * count)));

            var canvas = new byte[width * height * 4];
            var frames = new List<BitmapSource>(count);
            var delays = new List<TimeSpan>(count);

            foreach (var frame in decoder.Frames)
            {
                var metadata = frame.Metadata as BitmapMetadata;
                int left = Query(metadata, "/imgdesc/Left", 0);
                int top = Query(metadata, "/imgdesc/Top", 0);
                int disposal = Query(metadata, "/grctlext/Disposal", 0);
                int delay = Query(metadata, "/grctlext/Delay", 0);

                var bgra = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
                int frameStride = bgra.PixelWidth * 4;
                var pixels = new byte[frameStride * bgra.PixelHeight];
                bgra.CopyPixels(pixels, frameStride, 0);

                byte[]? previous = disposal == 3 ? (byte[])canvas.Clone() : null;

                int columns = Math.Min(bgra.PixelWidth, width - left);
                int rows = Math.Min(bgra.PixelHeight, height - top);
                for (int y = 0; y < rows; y++)
                {
                    for (int x = 0; x < columns; x++)
                    {
                        int from = y * frameStride + x * 4;
                        if (pixels[from + 3] == 0) continue;
                        Buffer.BlockCopy(pixels, from, canvas, ((top + y) * width + left + x) * 4, 4);
                    }
                }

                frames.Add(Snapshot(canvas, width, height, scale));
                delays.Add(TimeSpan.FromMilliseconds(delay < 2 ? 100 : delay * 10));

                if (previous != null) canvas = previous;
                else if (disposal == 2 && columns > 0)
                {
                    for (int y = 0; y < rows; y++)
                        Array.Clear(canvas, ((top + y) * width + left) * 4, columns * 4);
                }
            }

            return new GifAnimation(frames, delays);
        }

        private static BitmapSource Snapshot(byte[] canvas, int width, int height, double scale)
        {
            BitmapSource image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, canvas, width * 4);
            if (scale < 1.0)
            {
                var small = new TransformedBitmap(image, new ScaleTransform(scale, scale));
                var pixels = new byte[small.PixelWidth * small.PixelHeight * 4];
                small.CopyPixels(pixels, small.PixelWidth * 4, 0);
                image = BitmapSource.Create(small.PixelWidth, small.PixelHeight, 96, 96, PixelFormats.Bgra32, null, pixels, small.PixelWidth * 4);
            }
            image.Freeze();
            return image;
        }

        private static int Query(object? metadata, string query, int fallback) =>
            metadata is BitmapMetadata data && data.ContainsQuery(query) ? Convert.ToInt32(data.GetQuery(query)) : fallback;
    }
}
