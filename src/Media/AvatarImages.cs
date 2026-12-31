using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Cindra.Core;

namespace Cindra.Media
{
    public static class AvatarImages
    {
        public const int Side = 96;
        private const long MaxFileBytes = 20 * 1024 * 1024;

        private static readonly Color[] Palette =
        {
            Color.FromRgb(158, 42, 43), Color.FromRgb(180, 83, 9), Color.FromRgb(77, 124, 15), Color.FromRgb(15, 118, 110),
            Color.FromRgb(3, 105, 161), Color.FromRgb(67, 56, 202), Color.FromRgb(126, 34, 206), Color.FromRgb(157, 23, 77)
        };

        public static byte[] FromFile(string path)
        {
            if (new FileInfo(path).Length > MaxFileBytes) throw new InvalidDataException("image file is too large");
            byte[] bytes = File.ReadAllBytes(path);
            if (!ChatMediaHelper.IsSafeImageSize(bytes)) throw new InvalidDataException("image dimensions are too large");

            using var input = new MemoryStream(bytes);
            var frame = BitmapFrame.Create(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            BitmapSource image = Upright(frame);

            int side = Math.Min(image.PixelWidth, image.PixelHeight);
            var square = new CroppedBitmap(image,
                new Int32Rect((image.PixelWidth - side) / 2, (image.PixelHeight - side) / 2, side, side));

            var scaled = new DrawingGroup();
            RenderOptions.SetBitmapScalingMode(scaled, BitmapScalingMode.HighQuality);
            scaled.Children.Add(new ImageDrawing(square, new Rect(0, 0, Side, Side)));

            var visual = new DrawingVisual();
            using (var context = visual.RenderOpen()) context.DrawDrawing(scaled);
            var target = new RenderTargetBitmap(Side, Side, 96, 96, PixelFormats.Pbgra32);
            target.Render(visual);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(target));
            var output = new MemoryStream();
            encoder.Save(output);
            return output.ToArray();
        }

        private static BitmapSource Upright(BitmapFrame frame)
        {
            object? orientation = null;
            try
            {
                if (frame.Metadata is BitmapMetadata metadata) orientation = metadata.GetQuery("/app1/ifd/{ushort=274}");
            }
            catch (Exception ex) when (ex is NotSupportedException or ArgumentException or InvalidOperationException)
            {
            }

            double angle = orientation switch { (ushort)3 => 180, (ushort)6 => 90, (ushort)8 => 270, _ => 0 };
            return angle == 0 ? frame : new TransformedBitmap(frame, new RotateTransform(angle));
        }

        public static ImageSource? Decode(byte[] png)
        {
            if (!BinaryProtocol.IsAvatarImage(png)) return null;
            try
            {
                using var stream = new MemoryStream(png);
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();
                return image;
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"[AvatarImages] Invalid picture: {ex.Message}");
                return null;
            }
        }

        public static ImageSource Default(string name)
        {
            uint hash = 2166136261;
            foreach (char c in name) hash = (hash ^ c) * 16777619;

            string initial = name.Length > 0 ? StringInfo.GetNextTextElement(name).ToUpper() : "?";
            var text = new FormattedText(initial, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
                50, Brushes.White, 1.0);

            var drawing = new DrawingGroup();
            drawing.Children.Add(new GeometryDrawing(new SolidColorBrush(Palette[hash % (uint)Palette.Length]), null,
                new RectangleGeometry(new Rect(0, 0, Side, Side))));

            Geometry letter = text.BuildGeometry(new Point()).Clone();
            Rect bounds = letter.Bounds;
            if (!bounds.IsEmpty)
            {
                letter.Transform = new TranslateTransform((Side - bounds.Width) / 2 - bounds.X, (Side - bounds.Height) / 2 - bounds.Y);
                drawing.Children.Add(new GeometryDrawing(Brushes.White, null, letter));
            }

            var image = new DrawingImage(drawing);
            image.Freeze();
            return image;
        }
    }
}
