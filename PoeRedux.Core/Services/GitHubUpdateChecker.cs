using System.Text.Json;
using System.Text.Json.Serialization;
using System.Reflection;

namespace PoeRedux.Services;

public static partial class GitHubUpdateChecker
{
    private const string GitHubApiUrl = "https://api.github.com/repos/{0}/{1}/releases/latest";

    /// <summary>The project whose releases this app offers and installs. A copy of the app with other changes must name its own.</summary>
    public const string Owner = "runninghorseq", Repository = "FugaPoeRedux";

    // The program is about 23 MB.
    private const long MaxSize = 200 * 1024 * 1024;

    internal static HttpClient Http => _httpClient;

    private static readonly HttpClient _httpClient = new()
    {
        DefaultRequestHeaders = 
        {
            // With the version: the update server takes a bare "PoeRedux" for 1.2.5, and gives that no file (SU-10).
            { "User-Agent", "PoeRedux/" + GetCurrentVersion().TrimStart('v') }
        }
    };

    public record UpdateInfo(bool IsUpdateAvailable, string? LatestVersion, string? CurrentVersion, string? DownloadUrl, UpdateFile? File = null, Phrase? Notes = null);

    [JsonSerializable(typeof(GitHubRelease))]
    private sealed partial class ReleaseJson : JsonSerializerContext;

    private class GitHubRelease
    {
        [JsonPropertyName("tag_name")]
        public string TagName { get; set; } = string.Empty;

        [JsonPropertyName("html_url")]
        public string HtmlUrl { get; set; } = string.Empty;

        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("prerelease")]
        public bool PreRelease { get; set; }

        [JsonPropertyName("body")]
        public string? Body { get; set; }

        [JsonPropertyName("assets")]
        public List<GitHubAsset>? Assets { get; set; }
    }

    private sealed class GitHubAsset
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("size")]
        public long Size { get; set; }

        [JsonPropertyName("digest")]
        public string? Digest { get; set; }

        [JsonPropertyName("browser_download_url")]
        public string? Url { get; set; }
    }

    /// <summary>
    /// The update server of the project, which keeps its releases in Cloudflare R2. Its /v1/releases/latest answers in the
    /// shape of GitHub's, and it computes the SHA-256 of each file itself. The source is in update-server/.
    /// </summary>
    public const string UpdateServer = "https://poeredux.fungamingvn.shop";

    /// <summary>
    /// Asks the update server and GitHub for the newest release. A release is published in each by hand, so one of them can be
    /// behind: the newer answer counts, and the server's when both are the same. Null when neither gives one that can be read.
    /// </summary>
    /// <param name="owner">GitHub repository owner</param>
    /// <param name="repo">GitHub repository name</param>
    public static Task<UpdateInfo?> CheckForUpdatesAsync(string owner, string repo) =>
        CheckForUpdatesAsync(_httpClient, owner, repo, GetCurrentVersion());

    /// <param name="patience">How long the second answer may take once the first is there.</param>
    internal static async Task<UpdateInfo?> CheckForUpdatesAsync(HttpClient http, string owner, string repo, string currentVersion, TimeSpan? patience = null)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var server = AskAsync(http, $"{UpdateServer}/v1/releases/latest", currentVersion, ServerDownloads, stop.Token);
        var gitHub = AskAsync(http, string.Format(GitHubApiUrl, owner, repo), currentVersion, GitHubDownloads(owner, repo), stop.Token);
        // One that is down must not hold back the answer of the other for long.
        if (await await Task.WhenAny(server, gitHub) is not null)
            stop.CancelAfter(patience ?? TimeSpan.FromSeconds(5));
        return Newest(await server, await gitHub);
    }

    private static UpdateInfo? Newest(UpdateInfo? server, UpdateInfo? gitHub)
    {
        if (server is null || gitHub is null)
            return server ?? gitHub;
        var order = ParseVersion(server.LatestVersion!).CompareTo(ParseVersion(gitHub.LatestVersion!));
        if (order != 0)
            return order > 0 ? server : gitHub;
        if (server.File is null)
            return gitHub;
        // Both have the file that one build made. If they differ, nobody knows which is right: only the page is offered (SU-2).
        return gitHub.File is { } other && (other.Size, other.Sha256) != (server.File.Size, server.File.Sha256) ? gitHub with { File = null } : server;
    }

    /// <summary>Where the update server serves the files of its releases.</summary>
    internal const string ServerDownloads = $"{UpdateServer}/download/";

    /// <summary>Where GitHub serves the files of the releases of a project.</summary>
    internal static string GitHubDownloads(string owner, string repo) => $"https://github.com/{owner}/{repo}/releases/download/";

    private static async Task<UpdateInfo?> AskAsync(HttpClient http, string url, string currentVersion, string downloads, CancellationToken stop)
    {
        try
        {
            using var response = await http.GetAsync(url, stop);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            return Read(await response.Content.ReadAsStringAsync(stop), currentVersion, downloads);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>What GitHub's answer means for a program of version <paramref name="currentVersion"/>, or null when it cannot be read.</summary>
    internal static UpdateInfo? Read(string json, string currentVersion, string owner, string repo) =>
        Read(json, currentVersion, GitHubDownloads(owner, repo));

    /// <summary>
    /// What an answer in GitHub's shape means for a program of version <paramref name="currentVersion"/>, or null when it
    /// cannot be read. Its file is offered only from <paramref name="downloads"/>, the place of the source that answered.
    /// </summary>
    internal static UpdateInfo? Read(string json, string currentVersion, string downloads)
    {
        try
        {
            var release = JsonSerializer.Deserialize(json, ReleaseJson.Default.GitHubRelease);

            if (release == null || release.PreRelease)
            {
                return null;
            }

            var latestVersion = ParseVersion(release.TagName);
            var current = ParseVersion(currentVersion);

            if (latestVersion > current)
            {
                return new UpdateInfo(
                    IsUpdateAvailable: true,
                    LatestVersion: release.TagName,
                    CurrentVersion: currentVersion,
                    DownloadUrl: release.HtmlUrl,
                    File: FileOf(release, downloads),
                    Notes: ReleaseNotes.Of(release.Body) is { } notes ? Phrase.Raw(notes) : null
                );
            }

            return new UpdateInfo(
                IsUpdateAvailable: false,
                LatestVersion: release.TagName,
                CurrentVersion: currentVersion,
                DownloadUrl: null
            );
        }
        catch
        {
            return null;
        }
    }

    // The program of the release, or null when it is not exactly as scripts/build-release.sh makes it, from the source that
    // answered: then only the page is offered.
    private static UpdateFile? FileOf(GitHubRelease release, string downloads)
    {
        const string sha256 = "sha256:";
        var name = $"PoeRedux-{release.TagName}-win-x64.exe";
        if (release.Assets?.Find(a => a.Name == name) is not { Url: { } url, Digest: { } digest, Size: > 0 and <= MaxSize } asset
            || url != $"{downloads}{release.TagName}/{name}"
            || !digest.StartsWith(sha256, StringComparison.Ordinal))
            return null;
        var hash = digest[sha256.Length..].ToUpperInvariant();
        return hash.Length == 64 && hash.All(char.IsAsciiHexDigit) ? new UpdateFile(url, asset.Size, hash) : null;
    }

    /// <summary>The app's version, such as "v1.2.4".</summary>
    public static string GetCurrentVersion()
    {
        // The app's version, not this library's: the library is built without one.
        var assembly = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
        var version = assembly.GetName().Version;
        return version != null ? $"v{version.Major}.{version.Minor}.{version.Build}" : "v1.0.0";
    }

    private static Version ParseVersion(string versionString)
    {
        var cleanVersion = versionString.TrimStart('v', 'V');
        
        if (Version.TryParse(cleanVersion, out var version))
        {
            return version;
        }

        return new Version(0, 0, 0);
    }
}
