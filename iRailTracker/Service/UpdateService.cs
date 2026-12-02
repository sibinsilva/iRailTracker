using System.Net.Http.Headers;
using System.Text.Json;

namespace iRailTracker.Service
{
    /// <summary>A newer release published on GitHub.</summary>
    public sealed record UpdateInfo(Version Version, string Tag, string Url, string Notes);

    /// <summary>
    /// Looks for a newer GitHub release of the app. The app is distributed outside the Play Store, so this is
    /// the "is there a newer version" check; installing is left to the user via the release page.
    /// </summary>
    public class UpdateService
    {
        public const string LatestReleaseUrl = "https://api.github.com/repos/sibinsilva/iRailTracker/releases/latest";

        private static readonly HttpClient SharedClient = CreateClient();

        private readonly HttpClient _client;

        public UpdateService() : this(SharedClient) { }

        public UpdateService(HttpClient client)
        {
            _client = client;
        }

        private static HttpClient CreateClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            // GitHub's API rejects requests without a User-Agent.
            client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("iRailTracker", "1.0"));
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            return client;
        }

        /// <summary>Parses tags such as "v2.1.0", "2.1" or "release-2.1.3" into a <see cref="Version"/>.</summary>
        public static Version? ParseVersion(string? tag)
        {
            if (string.IsNullOrWhiteSpace(tag))
                return null;

            var match = System.Text.RegularExpressions.Regex.Match(tag, @"\d+(\.\d+){0,3}");
            if (!match.Success || !Version.TryParse(match.Value, out var version))
                return null;

            // "2.1" and "2.1.0" are the same release.
            return version.Build < 0
                ? new Version(version.Major, version.Minor, 0)
                : version;
        }

        /// <summary>
        /// Returns the latest release if it is newer than <paramref name="current"/>; otherwise <c>null</c>
        /// (up to date, no releases yet, or offline).
        /// </summary>
        public async Task<UpdateInfo?> CheckAsync(Version current, CancellationToken cancellationToken = default)
        {
            try
            {
                using var response = await _client.GetAsync(LatestReleaseUrl, cancellationToken);

                // 404 simply means the repository has no published release yet.
                if (!response.IsSuccessStatusCode)
                    return null;

                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
                var root = document.RootElement;

                if (root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True)
                    return null;
                if (root.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True)
                    return null;

                var tag = root.TryGetProperty("tag_name", out var tagElement) ? tagElement.GetString() : null;
                var latest = ParseVersion(tag);
                if (latest is null)
                    return null;

                var installed = new Version(current.Major, Math.Max(current.Minor, 0), Math.Max(current.Build, 0));
                if (latest <= installed)
                    return null;

                var url = root.TryGetProperty("html_url", out var urlElement) ? urlElement.GetString() : null;
                var notes = root.TryGetProperty("body", out var bodyElement) ? bodyElement.GetString() : null;

                return new UpdateInfo(latest, tag!, url ?? "https://github.com/sibinsilva/iRailTracker/releases", notes ?? string.Empty);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
            {
                System.Diagnostics.Debug.WriteLine($"Update check failed: {ex.Message}");
                return null;
            }
        }
    }
}
