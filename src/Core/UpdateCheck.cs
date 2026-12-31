using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace Cindra.Core
{
    public sealed record NewRelease(string Version, string? Download, string? Sha256, long Size);

    public static class UpdateCheck
    {
        public static async Task<NewRelease?> FindNewerAsync(string address, string current)
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 1024 * 1024 };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Cindra");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

            using var release = JsonDocument.Parse(await client.GetStringAsync(address));
            string tag = release.RootElement.GetProperty("tag_name").GetString() ?? "";
            string? version = Newer(tag, current);
            return version == null ? null : Describe(release.RootElement, version);
        }

        private static NewRelease Describe(JsonElement release, string version)
        {
            string wanted = $"Cindra-{version}-Windows.zip";
            if (release.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    if (Text(asset, "name") != wanted) continue;
                    string? digest = Text(asset, "digest");
                    long size = asset.TryGetProperty("size", out var bytes) && bytes.TryGetInt64(out var value) ? value : 0;
                    return new NewRelease(version, Text(asset, "browser_download_url"),
                        digest != null && digest.StartsWith("sha256:") ? digest["sha256:".Length..] : null, size);
                }
            }
            return new NewRelease(version, null, null, 0);
        }

        private static string? Text(JsonElement item, string name) =>
            item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        private static string? Newer(string tag, string current)
        {
            string found = tag.TrimStart('v', 'V');
            return System.Version.TryParse(found, out var latest)
                && System.Version.TryParse(current.Split('-')[0], out var installed)
                && latest > installed ? found : null;
        }
    }
}
