using ModKit.Core.Dumper;
using ModKit.Core.UnityExplorer;

namespace ModKit.Core;

/// <summary>Where ModKit itself is published.</summary>
public static class AppInfo
{
    public const string RepoOwner = "crmbz0r";
    public const string RepoName = "BepInExUnityModKit";
    public static string RepoUrl => $"https://github.com/{RepoOwner}/{RepoName}";
    public static string ReleasesUrl => RepoUrl + "/releases";
    public static DumperSource Source { get; } = new(RepoOwner, RepoName, "*.exe");
}

public enum UpdateStatus { UpToDate, UpdateAvailable, NoReleases }

public sealed record AppUpdateResult(UpdateStatus Status, string CurrentVersion, string? LatestTag, string ReleaseUrl, DateTimeOffset? PublishedAt);

/// <summary>Asks GitHub (/releases/latest) whether a newer ModKit release exists. Only reads; nothing is downloaded or installed.</summary>
public static class UpdateChecker
{
    public static async Task<AppUpdateResult> CheckAsync(IDumperDownloader http, string currentVersion, DumperSource? source = null, CancellationToken ct = default)
    {
        var src = source ?? AppInfo.Source;
        var json = await http.GetStringAsync(GitHubReleases.LatestReleaseApiUrl(src), ct);
        // 404 = the repository or its first release does not exist (yet).
        if (json == null) return new(UpdateStatus.NoReleases, currentVersion, null, src.RepoUrl + "/releases", null);
        var rel = GitHubReleases.Parse(json);
        var url = string.IsNullOrWhiteSpace(rel.HtmlUrl) ? src.RepoUrl + "/releases" : rel.HtmlUrl!;
        var status = UnityExplorerReleases.IsUpdateAvailable(currentVersion, rel.Tag) ? UpdateStatus.UpdateAvailable : UpdateStatus.UpToDate;
        return new(status, currentVersion, rel.Tag, url, rel.PublishedAt);
    }
}
