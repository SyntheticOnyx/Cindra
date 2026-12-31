using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace Cindra.Media
{
    public static class PastedGif
    {
        private const int MaxBytes = 32 * 1024 * 1024;
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = MaxBytes };

        public static (byte[]? Bytes, Uri? Address) Find(IDataObject? data)
        {
            try
            {
                return data == null ? (null, null) : FindCore(data);
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"[PastedGif] Unreadable data: {ex.Message}");
                return (null, null);
            }
        }

        private static (byte[]? Bytes, Uri? Address) FindCore(IDataObject data)
        {

            if (data.GetDataPresent("GIF") && data.GetData("GIF") is MemoryStream gif && ChatMediaHelper.IsGif(gif.ToArray()))
                return (gif.ToArray(), null);

            if (data.GetData(DataFormats.Html) is not string html) return (null, null);

            var match = Regex.Match(html, @"<img\b[^>]*?\bsrc\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
            if (!match.Success) return (null, null);
            string source = System.Net.WebUtility.HtmlDecode(match.Groups[1].Value);

            const string embedded = "data:image/gif;base64,";
            if (source.StartsWith(embedded, StringComparison.OrdinalIgnoreCase))
            {
                var bytes = new byte[source.Length];
                return Convert.TryFromBase64String(source[embedded.Length..], bytes, out int length) && length <= MaxBytes
                    ? (bytes[..length], null)
                    : (null, null);
            }

            if (Uri.TryCreate(source, UriKind.Absolute, out var uri) && (uri.Scheme == "http" || uri.Scheme == "https")
                && uri.AbsolutePath.EndsWith(".gif", StringComparison.OrdinalIgnoreCase))
                return (null, uri);

            return (null, null);
        }

        public static async Task<byte[]?> DownloadAsync(Uri address)
        {
            try
            {
                byte[] bytes = await Http.GetByteArrayAsync(address).ConfigureAwait(false);
                return ChatMediaHelper.IsGif(bytes) ? bytes : null;
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"[PastedGif] Download failed: {ex.Message}");
                return null;
            }
        }
    }
}
