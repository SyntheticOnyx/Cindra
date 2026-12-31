using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace Cindra.Core
{
    public static class UpdateCheck
    {
        public static async Task<string?> FindNewerAsync(string address, string current)
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 1024 * 1024 };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Cindra");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

            using var release = JsonDocument.Parse(await client.GetStringAsync(address));
            string tag = release.RootElement.GetProperty("tag_name").GetString() ?? "";
            return Newer(tag, current);
        }

        private static string? Newer(string tag, string current)
        {
            string found = tag.TrimStart('v', 'V');
            return System.Version.TryParse(found, out var latest)
                && System.Version.TryParse(current.Split('-')[0], out var installed)
                && latest > installed ? found : null;
        }
    }
}
