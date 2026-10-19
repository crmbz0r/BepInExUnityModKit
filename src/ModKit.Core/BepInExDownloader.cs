using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ModKit.Core;

public sealed record BepInExPackage(string FileName, string Url, string Version, string Source);

/// <summary>
/// Finds the right BepInEx download.
/// Mono  -> BepInEx 5.4.x stable from GitHub releases.
/// IL2CPP -> latest BepInEx 6 bleeding-edge build from builds.bepinex.dev.
/// Matching is done with loose, case-insensitive patterns so small naming changes don't break it.
/// </summary>
public sealed partial class BepInExDownloader
{
    public const string BleedingEdgeIndex = "https://builds.bepinex.dev/projects/bepinex_be";
    public const string GitHubReleasesApi = "https://api.github.com/repos/BepInEx/BepInEx/releases?per_page=30";
    public const string GitHubLatestPage = "https://github.com/BepInEx/BepInEx/releases/latest";
    // Last-resort fallback (verified Oct 2026)
    public const string FallbackStableVersion = "5.4.23.5";

    private readonly HttpClient _http;
    public BepInExDownloader(HttpClient? http = null)
    {
        _http = http ?? new HttpClient();
        if (!_http.DefaultRequestHeaders.UserAgent.Any())
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("BepInEx-Unity-ModKit/1.0");
    }

    public static string ArchToken(Architecture a) => a == Architecture.X86 ? "x86" : "x64";

    public async Task<BepInExPackage> ResolveAsync(ScriptingBackend backend, Architecture arch, Action<string>? log = null, CancellationToken ct = default)
    {
        if (backend == ScriptingBackend.IL2CPP) return await ResolveBleedingEdgeAsync(arch, log, ct);
        return await ResolveStable5Async(arch, log, ct);
    }

    // ---------- BepInEx 6 bleeding edge ----------
    public async Task<BepInExPackage> ResolveBleedingEdgeAsync(Architecture arch, Action<string>? log, CancellationToken ct)
    {
        log?.Invoke($"Querying {BleedingEdgeIndex} ...");
        var html = await _http.GetStringAsync(BleedingEdgeIndex, ct);
        var pkg = PickBleedingEdge(html, arch) ?? throw new InvalidOperationException("No matching IL2CPP build found on builds.bepinex.dev.");
        return pkg;
    }

    /// <summary>Parses the builds page and returns the newest IL2CPP win build for the architecture.</summary>
    public static BepInExPackage? PickBleedingEdge(string html, Architecture arch)
    {
        string a = ArchToken(arch);
        var best = HrefRegex().Matches(html)
            .Select(m => WebUtility.HtmlDecode(m.Groups["u"].Value))
            .Where(u => u.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            .Select(u => (url: u, file: Uri.UnescapeDataString(u.Split('/').Last())))
            .Where(x => Regex.IsMatch(x.file, @"il2cpp", RegexOptions.IgnoreCase)
                     && Regex.IsMatch(x.file, @"win", RegexOptions.IgnoreCase)
                     && Regex.IsMatch(x.file, $@"[-_.]{a}[-_.]", RegexOptions.IgnoreCase))
            .Select(x => (x.url, x.file, build: BuildNumber(x.file)))
            .OrderByDescending(x => x.build)
            .FirstOrDefault();
        if (best.url == null) return null;
        var url = best.url.StartsWith("http") ? best.url : "https://builds.bepinex.dev" + (best.url.StartsWith('/') ? "" : "/") + best.url;
        var ver = Regex.Match(best.file, @"\d+\.\d+\.\d+[-\w.+]*?(?=\.zip$)").Value;
        return new BepInExPackage(best.file, url, ver, "builds.bepinex.dev");
    }

    private static int BuildNumber(string file)
    {
        var m = Regex.Match(file, @"be\.(\d+)", RegexOptions.IgnoreCase);
        return m.Success ? int.Parse(m.Groups[1].Value) : 0;
    }

    [GeneratedRegex("href=\"(?<u>[^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex HrefRegex();

    // ---------- BepInEx 5 stable ----------
    public async Task<BepInExPackage> ResolveStable5Async(Architecture arch, Action<string>? log, CancellationToken ct)
    {
        try
        {
            log?.Invoke("Querying GitHub releases API ...");
            var json = await _http.GetStringAsync(GitHubReleasesApi, ct);
            var pkg = PickStableFromApiJson(json, arch);
            if (pkg != null) return pkg;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            log?.Invoke($"GitHub API unavailable ({ex.Message}), trying release page ...");
        }
        try
        {
            // The /latest URL redirects to /releases/tag/vX; the assets list is served from /expanded_assets/vX
            using var resp = await _http.GetAsync(GitHubLatestPage, ct);
            var tag = resp.RequestMessage?.RequestUri?.Segments.Last();
            if (tag != null && tag.StartsWith("v5", StringComparison.OrdinalIgnoreCase))
            {
                var html = await _http.GetStringAsync($"https://github.com/BepInEx/BepInEx/releases/expanded_assets/{tag}", ct);
                var pkg = PickStableFromHtml(html, arch, tag.TrimStart('v'));
                if (pkg != null) return pkg;
            }
        }
        catch (HttpRequestException ex) { log?.Invoke($"Release page unavailable ({ex.Message}), using built-in fallback."); }

        var v = FallbackStableVersion;
        var f = $"BepInEx_win_{ArchToken(arch)}_{v}.zip";
        return new BepInExPackage(f, $"https://github.com/BepInEx/BepInEx/releases/download/v{v}/{f}", v, "built-in fallback");
    }

    private static bool IsWinAsset(string name, Architecture arch) =>
        name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
        && Regex.IsMatch(name, @"win", RegexOptions.IgnoreCase)
        && Regex.IsMatch(name, $@"[-_.]{ArchToken(arch)}[-_.]", RegexOptions.IgnoreCase)
        && !Regex.IsMatch(name, @"patcher|unix|linux|macos|il2cpp", RegexOptions.IgnoreCase);

    public static BepInExPackage? PickStableFromApiJson(string json, Architecture arch)
    {
        using var doc = JsonDocument.Parse(json);
        foreach (var rel in doc.RootElement.EnumerateArray())
        {
            if (rel.TryGetProperty("prerelease", out var pre) && pre.GetBoolean()) continue;
            var tag = rel.GetProperty("tag_name").GetString() ?? "";
            if (!tag.TrimStart('v').StartsWith("5.4")) continue;
            foreach (var asset in rel.GetProperty("assets").EnumerateArray())
            {
                var name = asset.GetProperty("name").GetString() ?? "";
                if (IsWinAsset(name, arch))
                    return new BepInExPackage(name, asset.GetProperty("browser_download_url").GetString()!, tag.TrimStart('v'), "GitHub releases");
            }
        }
        return null;
    }

    public static BepInExPackage? PickStableFromHtml(string html, Architecture arch, string version)
    {
        foreach (Match m in HrefRegex().Matches(html))
        {
            var u = WebUtility.HtmlDecode(m.Groups["u"].Value);
            var name = u.Split('/').Last();
            if (u.Contains("/releases/download/") && IsWinAsset(name, arch))
                return new BepInExPackage(name, u.StartsWith("http") ? u : "https://github.com" + u, version, "GitHub release page");
        }
        return null;
    }

    public async Task DownloadAsync(string url, string destFile, IProgress<double>? progress, CancellationToken ct)
    {
        using var resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        long? total = resp.Content.Headers.ContentLength;
        await using var src = await resp.Content.ReadAsStreamAsync(ct);
        await using var dst = File.Create(destFile);
        var buf = new byte[81920];
        long read = 0; int n;
        while ((n = await src.ReadAsync(buf, ct)) > 0)
        {
            await dst.WriteAsync(buf.AsMemory(0, n), ct);
            read += n;
            if (total > 0) progress?.Report((double)read / total.Value);
        }
    }
}
