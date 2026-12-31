using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Cindra.Core;
using Cindra.Media;
using static Cindra.Core.Localizer;

namespace Cindra
{
    public partial class MainWindow
    {
        private const int MaxCachedPreviews = 100;
        private readonly Dictionary<string, Task<LinkPreview?>> _previews = new();

        private void OpenLink(string address)
        {
            try
            {
                Process.Start(new ProcessStartInfo(address) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                ShowError(T("error.link", ex.Message));
            }
        }

        private void BtnSupport_Click(object sender, RoutedEventArgs e) => OpenLink(AppInfo.SupportUrl);

        private async Task LoadLinkPreviewCardAsync(Uri link, Decorator slot)
        {
            string address = link.AbsoluteUri;
            if (!_previews.TryGetValue(address, out var request))
            {
                if (_previews.Count >= MaxCachedPreviews) _previews.Clear();
                _previews[address] = request = ChatMediaHelper.FetchLinkPreviewAsync(address);
            }

            var preview = await request;
            if (preview != null) slot.Child = BuildPreviewCard(address, preview);
        }

        private Border BuildPreviewCard(string address, LinkPreview preview)
        {
            var content = new StackPanel();
            content.Children.Add(PreviewText(preview.Site, 11, Color.FromRgb(161, 161, 170)));

            if (preview.Title.Length > 0)
            {
                var title = PreviewText(preview.Title, 13, Color.FromRgb(252, 165, 165));
                title.FontWeight = FontWeights.SemiBold;
                title.Margin = new Thickness(0, 3, 0, 0);
                content.Children.Add(title);
            }

            if (preview.Description.Length > 0)
            {
                var description = PreviewText(preview.Description, 11.5, Color.FromRgb(212, 212, 216));
                description.Margin = new Thickness(0, 4, 0, 0);
                description.LineHeight = 16;
                description.MaxHeight = 64;
                description.TextTrimming = TextTrimming.CharacterEllipsis;
                content.Children.Add(description);
            }

            if (preview.Image != null && TryDecodePreview(preview.Image) is { } picture)
            {
                content.Children.Add(new Image
                {
                    Source = picture,
                    MaxWidth = 280,
                    MaxHeight = 170,
                    Stretch = Stretch.Uniform,
                    StretchDirection = StretchDirection.DownOnly,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(0, 8, 0, 0)
                });
            }

            var card = new Border
            {
                Background = Paint("Brush.Field"),
                BorderBrush = Paint("Brush.Accent"),
                BorderThickness = new Thickness(3, 0, 0, 0),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 8, 10, 10),
                Margin = new Thickness(0, 6, 0, 0),
                MaxWidth = 306,
                HorizontalAlignment = HorizontalAlignment.Left,
                Cursor = Cursors.Hand,
                ToolTip = address,
                Child = content
            };
            card.MouseLeftButtonUp += (_, _) => OpenLink(address);
            return card;
        }

        private static TextBlock PreviewText(string text, double size, Color color) => new()
        {
            Text = text,
            FontSize = size,
            Foreground = new SolidColorBrush(color),
            TextWrapping = TextWrapping.Wrap
        };

        private static BitmapImage? TryDecodePreview(byte[] bytes)
        {
            try
            {
                if (!ChatMediaHelper.IsSafeImageSize(bytes)) return null;

                int width;
                using (var probe = new MemoryStream(bytes, writable: false))
                    width = BitmapDecoder.Create(probe, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0].PixelWidth;

                using var stream = new MemoryStream(bytes, writable: false);
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                if (width > 560) image.DecodePixelWidth = 560;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();
                return image;
            }
            catch (Exception ex)
            {
                Trace.TraceInformation($"[LinkPreview] Image not shown: {ex.Message}");
                return null;
            }
        }
    }
}
