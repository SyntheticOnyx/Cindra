using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace Cindra.Media
{
    public sealed record LinkPreview(string Site, string Title, string Description, byte[]? Image);

    public static class ChatMediaHelper
    {
        private static readonly HttpClient _http = new(new SocketsHttpHandler { UseProxy = false, ConnectCallback = ConnectPublicAsync })
        { Timeout = TimeSpan.FromSeconds(5), MaxResponseContentBufferSize = 5 * 1024 * 1024 };
        private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

        private static async ValueTask<Stream> ConnectPublicAsync(SocketsHttpConnectionContext context, CancellationToken ct)
        {
            var addresses = (await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct).ConfigureAwait(false))
                .Where(IsPublicAddress).ToArray();
            if (addresses.Length == 0) throw new HttpRequestException("Link preview blocked: local network address.");

            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, ct).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        public static bool IsPublicAddress(IPAddress address)
        {
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            if (IPAddress.IsLoopback(address)) return false;

            byte[] b = address.GetAddressBytes();
            bool global = address.AddressFamily == AddressFamily.InterNetwork
                ? !(b[0] is 0 or 10 or 127 or 25 or 26
                    || (b[0] == 100 && b[1] is >= 64 and <= 127) || (b[0] == 169 && b[1] == 254)
                    || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168)
                    || (b[0] == 192 && b[1] == 0 && b[2] == 0) || (b[0] == 198 && b[1] is 18 or 19) || b[0] >= 224)
                : (b[0] & 0xE0) == 0x20 && !(b[0] == 0x20 && b[1] == 0x02);

            return global && !NetworkInterface.GetAllNetworkInterfaces()
                .SelectMany(adapter => adapter.GetIPProperties().UnicastAddresses)
                .Any(own => own.Address.Equals(address));
        }

        private const long MaxImagePixels = 50_000_000;
        private const long MaxAnimationPixels = 600_000_000;

        public static bool IsSafeImageSize(byte[] bytes)
        {
            using var ms = new MemoryStream(bytes, writable: false);
            var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            long screen = IsGif(bytes) && bytes.Length >= 10 ? (long)(bytes[6] | bytes[7] << 8) * (bytes[8] | bytes[9] << 8) : 0;

            long total = 0;
            foreach (var frame in decoder.Frames)
            {
                long pixels = Math.Max(screen, (long)frame.PixelWidth * frame.PixelHeight);
                if (pixels > MaxImagePixels) return false;
                total += pixels;
            }
            return total <= MaxAnimationPixels;
        }

        public static bool IsGif(byte[] bytes)
        {
            return bytes.Length > 6 && bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46;
        }

        public static Image CreateAnimatedGifControl(byte[] gifBytes, out Task<GifAnimation?> animation, double maxW = 260, double maxH = 200)
        {
            var decoder = new GifBitmapDecoder(new MemoryStream(gifBytes), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var firstFrame = decoder.Frames[0];
            firstFrame.Freeze();

            var img = new Image
            {
                MaxWidth = maxW,
                MaxHeight = maxH,
                Source = firstFrame
            };

            animation = GifAnimation.LoadAsync(gifBytes);
            StartWhenReady(img, animation);
            return img;
        }

        private static async void StartWhenReady(Image img, Task<GifAnimation?> animation)
        {
            var gif = await animation.ConfigureAwait(false);
            if (gif == null) return;

            _ = img.Dispatcher.BeginInvoke(() =>
            {
                img.Source = gif.Frames[0];
                var timer = gif.CreateTimer(img);

                img.Loaded += (_, _) => timer.Start();
                img.Unloaded += (_, _) => timer.Stop();
                if (img.IsLoaded) timer.Start();
            });
        }
        public static string? ExtractFirstUrl(string text)
        {
            var match = Regex.Match(text, @"https?://[^\s]+", RegexOptions.IgnoreCase, RegexTimeout);
            return match.Success ? match.Value : null;
        }

        private const string PreviewAgent = "Mozilla/5.0 (compatible; Cindra link preview)";
        private const int MaxDescription = 300;

        public static async Task<LinkPreview?> FetchLinkPreviewAsync(string url)
        {
            try
            {
                using var response = await GetAsync(new Uri(url)).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) return null;

                var address = response.RequestMessage?.RequestUri ?? new Uri(url);
                string host = address.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? address.Host[4..] : address.Host;
                string type = response.Content.Headers.ContentType?.MediaType ?? string.Empty;

                if (type.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                    return new LinkPreview(host, string.Empty, string.Empty, await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false));
                if (!type.Contains("html", StringComparison.OrdinalIgnoreCase)) return null;

                string html = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                var meta = ReadMeta(html);

                string title = Clean(Pick(meta, "og:title", "twitter:title") ?? ExtractTag(html, "title"), 200);
                if (title.Length == 0) return null;

                string description = Clean(Pick(meta, "og:description", "twitter:description", "description"), MaxDescription);
                string site = Clean(Pick(meta, "og:site_name"), 60);

                byte[]? image = null;
                string? source = Pick(meta, "og:image", "og:image:url", "twitter:image");
                if (source != null && Uri.TryCreate(address, System.Net.WebUtility.HtmlDecode(source), out var picture)
                    && picture.Scheme is "http" or "https")
                    image = await TryDownloadAsync(picture).ConfigureAwait(false);

                return new LinkPreview(site.Length > 0 ? site : host, title, description, image);
            }
            catch (Exception ex)
            {
                Trace.TraceInformation($"[ChatMediaHelper] Link preview unavailable: {ex.Message}");
                return null;
            }
        }

        private static async Task<HttpResponseMessage> GetAsync(Uri address)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.UserAgent.ParseAdd(PreviewAgent);
            return await _http.SendAsync(request).ConfigureAwait(false);
        }

        private static async Task<byte[]?> TryDownloadAsync(Uri address)
        {
            try
            {
                using var response = await GetAsync(address).ConfigureAwait(false);
                return response.IsSuccessStatusCode ? await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false) : null;
            }
            catch (Exception ex)
            {
                Trace.TraceInformation($"[ChatMediaHelper] Preview image unavailable: {ex.Message}");
                return null;
            }
        }

        private static Dictionary<string, string> ReadMeta(string html)
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match tag in Regex.Matches(html, @"<meta\s(?:[^>""']|""[^""]*""|'[^']*')*>", RegexOptions.IgnoreCase, RegexTimeout))
            {
                string? name = null, content = null;
                foreach (Match attribute in Regex.Matches(tag.Value, @"([\w:-]+)\s*=\s*(?:""([^""]*)""|'([^']*)')", RegexOptions.None, RegexTimeout))
                {
                    string key = attribute.Groups[1].Value.ToLowerInvariant();
                    string value = attribute.Groups[2].Success ? attribute.Groups[2].Value : attribute.Groups[3].Value;
                    if (key is "property" or "name") name = value;
                    else if (key == "content") content = value;
                }
                if (name != null && !string.IsNullOrWhiteSpace(content)) values.TryAdd(name, content);
            }
            return values;
        }

        private static string? Pick(Dictionary<string, string> meta, params string[] names)
        {
            foreach (var name in names)
                if (meta.TryGetValue(name, out var value)) return value;
            return null;
        }

        private static string Clean(string? raw, int max)
        {
            if (raw == null) return string.Empty;
            string text = Regex.Replace(System.Net.WebUtility.HtmlDecode(raw), @"\s+", " ", RegexOptions.None, RegexTimeout).Trim();
            return text.Length > max ? text[..(max - 3)] + "..." : text;
        }

        private static string? ExtractTag(string html, string tag)
        {
            var m = Regex.Match(html, $@"<{tag}[^>]*>(.*?)</{tag}>", RegexOptions.IgnoreCase | RegexOptions.Singleline, RegexTimeout);
            return m.Success ? m.Groups[1].Value : null;
        }
    }
}
