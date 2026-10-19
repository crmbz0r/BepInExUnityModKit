using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ModKit.Core.Dumper;

/// <summary>Stored as modkit-dumper.json inside Tools/Il2CppDumper (marks the folder as ModKit-managed).</summary>
public sealed class DumperInstallState
{
    public string Tag { get; set; } = "";
    public string? Owner { get; set; }
    public string? Repo { get; set; }
    public string? AssetName { get; set; }
    public string ExeRelativePath { get; set; } = "Il2CppDumper.exe";
    public DateTime InstalledUtc { get; set; }
    public bool IsLocalCopy { get; set; }
    public string? LocalSourcePath { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string Display => IsLocalCopy
        ? $"local copy {Tag} ({Path.GetFileName(LocalSourcePath ?? "")})"
        : $"{Owner}/{Repo} {Tag}";
}

public sealed record UpdateCheckResult(ReleaseInfo? Release, ReleaseAsset? Asset, bool UpdateAvailable, string Message);

/// <summary>
/// Manages the downloaded dumper in &lt;data&gt;/Tools/Il2CppDumper. Installs always go to a staging folder first and are
/// swapped in only after extraction succeeded and Il2CppDumper.exe was found. Never deletes folders it did not create.
/// </summary>
public sealed class DumperToolManager
{
    public const string StateFileName = "modkit-dumper.json";
    public const string ExeName = "Il2CppDumper.exe";
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    readonly IDumperDownloader _downloader;
    public string ToolsRoot { get; }
    public string ToolDir => Path.Combine(ToolsRoot, "Il2CppDumper");

    public DumperToolManager(string toolsRoot, IDumperDownloader downloader)
    {
        ToolsRoot = toolsRoot;
        _downloader = downloader;
    }

    public DumperInstallState? LoadState()
    {
        var p = PathCI.Resolve(ToolDir, StateFileName);
        if (p == null) return null;
        try { return JsonSerializer.Deserialize<DumperInstallState>(File.ReadAllText(p)); }
        catch (Exception ex) when (ex is JsonException or IOException) { return null; }
    }

    /// <summary>Full path of the installed Il2CppDumper.exe, or null if not installed/broken.</summary>
    public string? InstalledExePath()
    {
        var s = LoadState();
        if (s == null) return null;
        var parts = s.ExeRelativePath.Split('/', '\\', StringSplitOptions.RemoveEmptyEntries);
        var p = PathCI.Resolve(ToolDir, parts);
        return p != null && File.Exists(p) ? p : null;
    }

    public async Task<UpdateCheckResult> CheckLatestAsync(DumperSource source, CancellationToken ct)
    {
        if (source.Validate() is { } bad) return new(null, null, false, bad);
        var json = await _downloader.GetStringAsync(GitHubReleases.LatestReleaseApiUrl(source), ct);
        if (json == null)
            return new(null, null, false, $"No published release found for {source.Display} (repository missing, private, or without releases). "
                                        + "Change it in 'Dumper source...' or use 'Use local copy...'.");
        var rel = GitHubReleases.Parse(json);
        var asset = AssetMatcher.PickBest(rel.Assets, source.AssetPattern);
        if (asset == null)
            return new(rel, null, false, $"Release {rel.Tag} of {source.Display} has no asset matching \"{source.AssetPattern}\".\n"
                                       + $"Assets: {(rel.Assets.Count == 0 ? "(none)" : string.Join(", ", rel.Assets.Select(a => a.Name)))}\n\n"
                                       + "Adjust the asset-name pattern in 'Dumper source...' or use 'Use local copy...'.");
        var state = LoadState();
        bool newer = state == null || state.IsLocalCopy || !source.SameRepo(state.Owner, state.Repo)
                     || !string.Equals(state.Tag, rel.Tag, StringComparison.OrdinalIgnoreCase) || InstalledExePath() == null;
        var msg = newer
            ? $"{(state == null ? "Available" : "Update available")}: {source.Display} {rel.Tag} ({asset.Name}, {DumpPaths.FormatSize(asset.Size)})."
            : $"Up to date: {source.Display} {rel.Tag}.";
        return new(rel, asset, newer, msg);
    }

    public async Task<DumperInstallState> InstallReleaseAsync(DumperSource source, ReleaseInfo release, ReleaseAsset asset,
        IProgress<double>? progress, Action<string> log, CancellationToken ct)
    {
        var staging = NewStaging();
        try
        {
            var zip = Path.Combine(staging, "download.zip");
            log($"Downloading {asset.Name} ({DumpPaths.FormatSize(asset.Size)}) ...");
            await _downloader.DownloadFileAsync(asset.DownloadUrl, zip, progress, ct);
            var extract = Path.Combine(staging, "extract");
            log("Extracting to a temporary folder ...");
            ZipFile.ExtractToDirectory(zip, extract);   // throws on entries escaping the folder ("zip slip")
            return Commit(staging, extract, new DumperInstallState
            {
                Tag = release.Tag, Owner = source.Owner, Repo = source.Repo, AssetName = asset.Name, InstalledUtc = DateTime.UtcNow
            }, log);
        }
        finally { TryDeleteOwn(staging); }
    }

    /// <summary>Offline install from a zip, an extracted folder or Il2CppDumper.exe (its folder is copied).</summary>
    public DumperInstallState InstallLocal(string path, Action<string> log)
    {
        var staging = NewStaging();
        try
        {
            var extract = Path.Combine(staging, "extract");
            if (File.Exists(path) && path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                log($"Extracting local zip {Path.GetFileName(path)} ...");
                ZipFile.ExtractToDirectory(path, extract);
            }
            else
            {
                var dir = Directory.Exists(path) ? path : Path.GetDirectoryName(Path.GetFullPath(path))!;
                if (DumpPaths.IsSameOrInside(dir, ToolsRoot)) throw new InvalidOperationException("Pick a copy outside the ModKit Tools folder.");
                log($"Copying local folder {dir} ...");
                CopyDirectory(dir, extract);
            }
            var tag = Regex.Match(Path.GetFileName(path), @"v\d+(?:\.\d+)*", RegexOptions.IgnoreCase) is { Success: true } m ? m.Value : "local";
            return Commit(staging, extract, new DumperInstallState
            {
                Tag = tag, IsLocalCopy = true, LocalSourcePath = path, InstalledUtc = DateTime.UtcNow
            }, log);
        }
        finally { TryDeleteOwn(staging); }
    }

    /// <summary>Finds Il2CppDumper.exe (case-insensitive, may sit in a subfolder); prefers the shallowest one.</summary>
    public static string? FindExe(string root)
    {
        try
        {
            return Directory.EnumerateFiles(root, "*.exe", new EnumerationOptions { RecurseSubdirectories = true, MatchCasing = MatchCasing.CaseInsensitive, IgnoreInaccessible = true })
                .Where(f => string.Equals(Path.GetFileName(f), ExeName, StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f.Count(c => c == Path.DirectorySeparatorChar)).ThenBy(f => f.Length).FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    DumperInstallState Commit(string staging, string extract, DumperInstallState state, Action<string> log)
    {
        var exe = FindExe(extract) ?? throw new InvalidDataException($"{ExeName} was not found in the archive/folder. Is this really an Il2CppDumper release?");
        state.ExeRelativePath = Path.GetRelativePath(extract, exe);
        DumperConfig.EnsureNonInteractive(Path.GetDirectoryName(exe)!);
        File.WriteAllText(Path.Combine(extract, StateFileName), JsonSerializer.Serialize(state, Json));

        string? ownBackup = null, foreignBackup = null;
        if (Directory.Exists(ToolDir))
        {
            if (PathCI.FileExists(ToolDir, StateFileName))
            {
                // Our own previous install: park it, delete it only after the swap worked.
                ownBackup = Path.Combine(ToolsRoot, ".old-" + Guid.NewGuid().ToString("N"));
                Directory.Move(ToolDir, ownBackup);
            }
            else
            {
                // Folder was not created by ModKit: never delete it, just move it aside.
                var keep = Path.Combine(ToolsRoot, $"Il2CppDumper.user-backup-{DateTime.Now:yyyyMMdd-HHmmss}");
                Directory.Move(ToolDir, keep);
                foreignBackup = keep;
                log($"Existing Tools\\Il2CppDumper folder was not created by ModKit - kept as {keep}");
            }
        }
        try
        {
            Directory.Move(extract, ToolDir);
        }
        catch
        {
            // Roll back so the previous version keeps working.
            var previous = ownBackup ?? foreignBackup;
            if (previous != null && Directory.Exists(previous) && !Directory.Exists(ToolDir)) Directory.Move(previous, ToolDir);
            throw;
        }
        if (ownBackup != null) TryDeleteOwn(ownBackup);
        log($"Installed {state.Display} -> {Path.Combine(ToolDir, state.ExeRelativePath)}");
        return state;
    }

    string NewStaging()
    {
        Directory.CreateDirectory(ToolsRoot);
        var s = Path.Combine(ToolsRoot, ".staging-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(s);
        return s;
    }

    /// <summary>Deletes only folders ModKit created itself (staging/backup names with our prefixes inside ToolsRoot).</summary>
    void TryDeleteOwn(string dir)
    {
        try
        {
            var name = Path.GetFileName(dir);
            if ((name.StartsWith(".staging-") || name.StartsWith(".old-")) && DumpPaths.IsSameOrInside(dir, ToolsRoot) && Directory.Exists(dir))
                Directory.Delete(dir, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    static void CopyDirectory(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.EnumerateFiles(src)) File.Copy(f, Path.Combine(dst, Path.GetFileName(f)));
        foreach (var d in Directory.EnumerateDirectories(src)) CopyDirectory(d, Path.Combine(dst, Path.GetFileName(d)));
    }
}
