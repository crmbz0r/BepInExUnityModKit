using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace ModKit.Core.Dumper;

public sealed record ReleaseAsset(string Name, string DownloadUrl, long Size);
public sealed record ReleaseInfo(string Tag, string? Name, DateTimeOffset? PublishedAt, string? HtmlUrl, List<ReleaseAsset> Assets);

/// <summary>Network access behind an interface so the tool manager can be tested with a fake.</summary>
public interface IDumperDownloader
{
    /// <summary>GET a text resource; returns null on HTTP 404.</summary>
    Task<string?> GetStringAsync(string url, CancellationToken ct);
    Task DownloadFileAsync(string url, string destinationPath, IProgress<double>? progress, CancellationToken ct);
}

public static class GitHubReleases
{
    public static string LatestReleaseApiUrl(DumperSource s) => $"https://api.github.com/repos/{s.Owner}/{s.Repo}/releases/latest";

    public static ReleaseInfo Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        string Str(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        var assets = new List<ReleaseAsset>();
        if (r.TryGetProperty("assets", out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var a in arr.EnumerateArray())
                assets.Add(new ReleaseAsset(Str(a, "name"), Str(a, "browser_download_url"),
                    a.TryGetProperty("size", out var sz) && sz.TryGetInt64(out var l) ? l : 0));
        DateTimeOffset? published = r.TryGetProperty("published_at", out var p) && p.ValueKind == JsonValueKind.String
                                    && DateTimeOffset.TryParse(p.GetString(), out var d) ? d : null;
        var tag = Str(r, "tag_name");
        if (tag.Length == 0) throw new InvalidDataException("GitHub response has no tag_name.");
        return new ReleaseInfo(tag, Str(r, "name"), published, Str(r, "html_url"), assets);
    }
}

/// <summary>HttpClient implementation (GitHub requires a User-Agent header).</summary>
public sealed class HttpDumperDownloader : IDumperDownloader
{
    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("BepInExUnityModKit", "1.0"));
        c.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return c;
    }

    public async Task<string?> GetStringAsync(string url, CancellationToken ct)
    {
        using var resp = await Http.GetAsync(url, ct);
        if (resp.StatusCode == HttpStatusCode.NotFound) return null;
        if (resp.StatusCode == HttpStatusCode.Forbidden)
            throw new HttpRequestException("GitHub refused the request (HTTP 403, probably the API rate limit). Try again later or use 'Use local copy'.");
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync(ct);
    }

    public async Task DownloadFileAsync(string url, string destinationPath, IProgress<double>? progress, CancellationToken ct)
    {
        using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        long? total = resp.Content.Headers.ContentLength;
        await using var src = await resp.Content.ReadAsStreamAsync(ct);
        await using var dst = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write);
        var buf = new byte[81920];
        long done = 0; int n;
        while ((n = await src.ReadAsync(buf, ct)) > 0)
        {
            await dst.WriteAsync(buf.AsMemory(0, n), ct);
            done += n;
            if (total > 0) progress?.Report(done * 100.0 / total.Value);
        }
    }
}
