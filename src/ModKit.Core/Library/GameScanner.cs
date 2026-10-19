namespace ModKit.Core.Library;

public sealed class ScanOptions
{
    public bool IncludeSteam { get; set; } = true;
    public bool IncludeEpic { get; set; } = true;
    public bool IncludeGog { get; set; } = true;
    public List<string> CustomRoots { get; set; } = new();
    public List<string> ManualFolders { get; set; } = new();
    /// <summary>Overrides for tests (null = auto-detect from registry / default paths).</summary>
    public List<string>? SteamRootsOverride { get; set; }
    public string? EpicManifestDirOverride { get; set; }
    /// <summary>Registry access for Steam/GOG discovery (supplied by the Windows app; null = skip registry).</summary>
    public IRegistryReader? Registry { get; set; }
    public int MaxParallelism { get; set; } = 4;
}

public sealed record ScanProgress(string Phase, int Done, int Total);

/// <summary>Collects candidates from all sources, keeps Unity games and runs the existing GameInspector on each.</summary>
public static class GameScanner
{
    public static List<GameCandidate> CollectCandidates(ScanOptions o, Action<string>? log, CancellationToken ct)
    {
        var all = new List<GameCandidate>();
        if (o.IncludeSteam)
        {
            var roots = o.SteamRootsOverride ?? SteamLocator.GetSteamRoots(o.Registry);
            if (roots.Count == 0) log?.Invoke("Steam: not found.");
            foreach (var root in roots)
                foreach (var lib in SafeLibraries(root, log))
                {
                    ct.ThrowIfCancellationRequested();
                    var games = SteamLocator.FindGames(lib, log);
                    log?.Invoke($"Steam library {lib}: {games.Count} folder(s)");
                    all.AddRange(games);
                }
        }
        if (o.IncludeEpic)
        {
            var epic = EpicLocator.FindGames(o.EpicManifestDirOverride ?? EpicLocator.DefaultManifestDir, log);
            log?.Invoke($"Epic: {epic.Count} installed game(s)");
            all.AddRange(epic);
        }
        if (o.IncludeGog)
        {
            var gog = GogLocator.FindGames(o.Registry, log);
            log?.Invoke($"GOG: {gog.Count} installed game(s)");
            all.AddRange(gog);
        }
        foreach (var root in o.CustomRoots)
        {
            ct.ThrowIfCancellationRequested();
            all.AddRange(CustomRootLocator.FindGames(root, log));
        }
        foreach (var m in o.ManualFolders)
            all.Add(new GameCandidate(Path.GetFileName(m.TrimEnd('\\', '/')), m, GameSource.Manual));
        return all;
    }

    private static List<string> SafeLibraries(string root, Action<string>? log)
    {
        try { return SteamLocator.FindLibraries(root); }
        catch (Exception ex) { log?.Invoke($"Steam libraryfolders.vdf unreadable: {ex.Message}"); return new() { root }; }
    }

    /// <summary>Removes duplicates (same folder from several sources). Store sources win over Custom/Manual for the name.</summary>
    public static List<GameCandidate> Deduplicate(IEnumerable<GameCandidate> candidates) =>
        candidates.GroupBy(c => SteamLocator.Norm(c.Path), StringComparer.OrdinalIgnoreCase)
                  .Select(g => g.OrderBy(c => c.Source).First() with { Path = g.Key })
                  .ToList();

    public static async Task<List<GameEntry>> ScanAsync(ScanOptions o, IProgress<ScanProgress>? progress, Action<string>? log, CancellationToken ct)
    {
        progress?.Report(new ScanProgress("Collecting folders", 0, 0));
        var candidates = await Task.Run(() => Deduplicate(CollectCandidates(o, log, ct)), ct);

        progress?.Report(new ScanProgress("Checking for Unity", 0, candidates.Count));
        var unity = await Task.Run(() => FilterUnityGames(candidates, log, ct), ct);
        log?.Invoke($"{candidates.Count} folder(s) checked, {unity.Count} Unity game(s) found.");

        var results = new GameEntry[unity.Count];
        int done = 0;
        await Task.Run(() => Parallel.For(0, unity.Count,
            new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, o.MaxParallelism), CancellationToken = ct },
            i =>
            {
                results[i] = Detect(unity[i]);
                progress?.Report(new ScanProgress("Detecting", Interlocked.Increment(ref done), unity.Count));
            }), ct);
        return results.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Keeps Unity games (shared UnityFolderDetector). Custom/manual folders are logged as
    /// accepted or rejected with the concrete reason; store folders are not logged (too noisy).
    /// </summary>
    public static List<GameCandidate> FilterUnityGames(IEnumerable<GameCandidate> candidates, Action<string>? log, CancellationToken ct = default)
    {
        var result = new List<GameCandidate>();
        foreach (var c in candidates)
        {
            ct.ThrowIfCancellationRequested();
            var check = UnityFolderDetector.Check(c.Path);
            if (c.Source is GameSource.Custom or GameSource.Manual)
                log?.Invoke($"{c.Source} folder {(check.IsUnity ? "accepted" : "rejected")}: {c.Path} - {check.Reason}");
            if (check.IsUnity) result.Add(c);
        }
        return result;
    }

    /// <summary>Builds a GameEntry using the existing GameInspector (backend, Unity version, arch, BepInEx).</summary>
    public static GameEntry Detect(GameCandidate c)
    {
        var e = new GameEntry { Name = c.Name, Path = c.Path, Source = c.Source, AppId = c.AppId, ScannedAtUtc = DateTime.UtcNow };
        try
        {
            var info = GameInspector.Inspect(c.Path);
            e.ExePath = UnityGameDetector.FindMainExe(c.Path) ?? info.ExePath;
            e.Backend = info.Backend;
            e.UnityVersion = info.UnityVersion;
            e.Architecture = info.Architecture;
            e.BepInExInstalled = info.BepInEx.Installed;
            e.BepInExMajor = info.BepInEx.Major;
            e.BepInExVersion = info.BepInEx.Version;
            e.BepInExFlavor = info.BepInEx.Flavor;
            e.HasDoorstop = info.BepInEx.HasDoorstop;
            e.InstalledByModKit = BepInExInstaller.HasManifest(c.Path);
            e.PluginCount = UnityGameDetector.CountPlugins(c.Path);
        }
        catch (Exception ex) { e.Error = ex.Message; }
        return e;
    }
}
