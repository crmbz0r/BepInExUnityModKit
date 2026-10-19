using ModKit.Core.Dumper;

namespace ModKit.Core.UnityExplorer;

/// <summary>Defaults for the UnityExplorer GitHub source (overridable in ModKit.settings.json).</summary>
public static class UnityExplorerSource
{
    public const string DefaultOwner = "yukieiji";
    public const string DefaultRepo = "UnityExplorer";
    /// <summary>Lists the BepInEx builds; MelonLoader/Standalone/Editor assets are not shown.</summary>
    public const string DefaultAssetPattern = "*BepInEx*.zip";
    public static DumperSource Default { get; } = new(DefaultOwner, DefaultRepo, DefaultAssetPattern);

    /// <summary>Config file written by UnityExplorer on first run (README: BepInEx\config\com.sinai.unityexplorer.cfg).</summary>
    public const string ConfigFileName = "com.sinai.unityexplorer.cfg";
    /// <summary>Default menu toggle key (src/Config/ConfigManager.cs: Master_Toggle = KeyCode.F7).</summary>
    public const string DefaultToggleKey = "F7";
}

/// <summary>Latest-release lookup, asset filtering, staleness and update checks.</summary>
public sealed class UnityExplorerReleases
{
    readonly IDumperDownloader _http;
    public UnityExplorerReleases(IDumperDownloader http) => _http = http;

    public async Task<ReleaseInfo> GetLatestAsync(DumperSource source, CancellationToken ct)
    {
        var json = await _http.GetStringAsync(GitHubReleases.LatestReleaseApiUrl(source), ct)
                   ?? throw new InvalidOperationException($"{source.Display} has no published release (GitHub returned 404). Check the repository in the settings.");
        return GitHubReleases.Parse(json);
    }

    public Task DownloadAsync(ReleaseAsset asset, string destinationPath, IProgress<double>? progress, CancellationToken ct) =>
        _http.DownloadFileAsync(asset.DownloadUrl, destinationPath, progress, ct);

    /// <summary>Release assets matching the configured wildcard, in release order.</summary>
    public static List<ReleaseAsset> FilterAssets(IEnumerable<ReleaseAsset> assets, string pattern) =>
        assets.Where(a => AssetMatcher.Matches(a.Name, pattern)).ToList();

    /// <summary>True when the latest release is older than <paramref name="months"/> months.</summary>
    public static bool IsStale(DateTimeOffset? publishedAt, DateTimeOffset now, int months = 6) =>
        publishedAt is { } p && p < now.AddMonths(-months);

    public const string StaleWarning = "UnityExplorer source appears unmaintained; check compatibility with your Unity version.";

    /// <summary>Compares tags like "v4.13.6"; falls back to "different tag = update" when they are not versions.</summary>
    public static bool IsUpdateAvailable(string? installedTag, string? latestTag)
    {
        if (string.IsNullOrWhiteSpace(installedTag) || string.IsNullOrWhiteSpace(latestTag)) return false;
        if (TryVersion(installedTag, out var a) && TryVersion(latestTag, out var b)) return b > a;
        return !string.Equals(installedTag.Trim(), latestTag.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    static bool TryVersion(string tag, out Version v)
    {
        var t = tag.Trim().TrimStart('v', 'V');
        int cut = t.IndexOfAny(new[] { '-', '+', ' ' });
        if (cut > 0) t = t[..cut];
        if (!Version.TryParse(t, out var parsed)) { v = null!; return false; }
        // Normalize so "4.13.6" equals the file version "4.13.6.0"
        v = new Version(parsed.Major, parsed.Minor, Math.Max(parsed.Build, 0), Math.Max(parsed.Revision, 0));
        return true;
    }
}
