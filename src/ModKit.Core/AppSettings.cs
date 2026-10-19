using System.Text.Json;

namespace ModKit.Core;

/// <summary>Settings stored as JSON next to the exe (falls back to %AppData% if not writable).</summary>
public sealed class AppSettings
{
    public string? LastGameFolder { get; set; }
    public List<string> RecentDumps { get; set; } = new();
    public string? LastOutputFolder { get; set; }
    public string? Author { get; set; }
    /// <summary>RGB wave strip in the custom title bar: on = shown and animated, off = hidden (UI only).</summary>
    public bool AnimatedTitleBar { get; set; } = true;

    /// <summary>The Help overview is opened once on the first start; this remembers that it was shown.</summary>
    public bool WelcomeShown { get; set; }

    // ---- Options window ----
    /// <summary>Hue (0-360) of the accent color used by buttons, selections and the tab underline. <see cref="AccentPalette.DefaultHue"/> = the shipped blue.</summary>
    public double AccentHue { get; set; } = AccentPalette.DefaultHue;
    /// <summary>Ask GitHub for a newer ModKit release when the app starts (off by default: no network call without opt-in).</summary>
    public bool CheckForUpdatesOnStartup { get; set; }

    // ---- "Generate dump.cs": Il2CppDumper download source (editable here or in the "Dumper source" dialog) ----
    public string DumperRepoOwner { get; set; } = Dumper.DumperSource.DefaultOwner;
    public string DumperRepoName { get; set; } = Dumper.DumperSource.DefaultRepo;
    public string DumperAssetPattern { get; set; } = Dumper.DumperSource.DefaultAssetPattern;
    /// <summary>The dumper process is killed after this many minutes.</summary>
    public int DumperTimeoutMinutes { get; set; } = 20;

    public Dumper.DumperSource GetDumperSource() => new(
        string.IsNullOrWhiteSpace(DumperRepoOwner) ? Dumper.DumperSource.DefaultOwner : DumperRepoOwner.Trim(),
        string.IsNullOrWhiteSpace(DumperRepoName) ? Dumper.DumperSource.DefaultRepo : DumperRepoName.Trim(),
        string.IsNullOrWhiteSpace(DumperAssetPattern) ? Dumper.DumperSource.DefaultAssetPattern : DumperAssetPattern.Trim());

    public void SetDumperSource(Dumper.DumperSource s)
    {
        DumperRepoOwner = s.Owner; DumperRepoName = s.Repo; DumperAssetPattern = s.AssetPattern;
    }

    // ---- dump.cs Browser ----
    /// <summary>Hide closures, iterators, state machines etc. in the tree and search (view only).</summary>
    public bool HideCompilerGeneratedTypes { get; set; } = true;

    // ---- UnityExplorer installer (GitHub source, editable here) ----
    public string UnityExplorerRepoOwner { get; set; } = UnityExplorer.UnityExplorerSource.DefaultOwner;
    public string UnityExplorerRepoName { get; set; } = UnityExplorer.UnityExplorerSource.DefaultRepo;
    /// <summary>Wildcard for the release assets that are listed (BepInEx builds only by default).</summary>
    public string UnityExplorerAssetPattern { get; set; } = UnityExplorer.UnityExplorerSource.DefaultAssetPattern;

    public Dumper.DumperSource GetUnityExplorerSource() => new(
        string.IsNullOrWhiteSpace(UnityExplorerRepoOwner) ? UnityExplorer.UnityExplorerSource.DefaultOwner : UnityExplorerRepoOwner.Trim(),
        string.IsNullOrWhiteSpace(UnityExplorerRepoName) ? UnityExplorer.UnityExplorerSource.DefaultRepo : UnityExplorerRepoName.Trim(),
        string.IsNullOrWhiteSpace(UnityExplorerAssetPattern) ? UnityExplorer.UnityExplorerSource.DefaultAssetPattern : UnityExplorerAssetPattern.Trim());

    // ---- UniTweak installer (GitHub source, editable here) ----
    public string UniTweakRepoOwner { get; set; } = UniTweak.UniTweakSource.DefaultOwner;
    public string UniTweakRepoName { get; set; } = UniTweak.UniTweakSource.DefaultRepo;
    /// <summary>Wildcard for the release assets that are listed.</summary>
    public string UniTweakAssetPattern { get; set; } = UniTweak.UniTweakSource.DefaultAssetPattern;

    public Dumper.DumperSource GetUniTweakSource() => new(
        string.IsNullOrWhiteSpace(UniTweakRepoOwner) ? UniTweak.UniTweakSource.DefaultOwner : UniTweakRepoOwner.Trim(),
        string.IsNullOrWhiteSpace(UniTweakRepoName) ? UniTweak.UniTweakSource.DefaultRepo : UniTweakRepoName.Trim(),
        string.IsNullOrWhiteSpace(UniTweakAssetPattern) ? UniTweak.UniTweakSource.DefaultAssetPattern : UniTweakAssetPattern.Trim());

    public const string FileName = "ModKit.settings.json";
    static readonly JsonSerializerOptions Opts = new() { WriteIndented = true };

    public static string DefaultPath => Path.Combine(AppContext.BaseDirectory, FileName);

    /// <summary>The settings file that is actually used (the %AppData% fallback if the exe folder has none).</summary>
    public static string ActivePath => !File.Exists(DefaultPath) && File.Exists(FallbackPath) ? FallbackPath : DefaultPath;
    static string FallbackPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BepInExUnityModKit", FileName);

    public static AppSettings Load(string? path = null)
    {
        foreach (var p in path != null ? new[] { path } : new[] { DefaultPath, FallbackPath })
        {
            try { if (File.Exists(p)) return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(p)) ?? new(); }
            catch { /* corrupt file: start fresh */ }
        }
        return new AppSettings();
    }

    public void Save(string? path = null)
    {
        var json = JsonSerializer.Serialize(this, Opts);
        try { File.WriteAllText(path ?? DefaultPath, json); }
        catch (Exception ex) when (path == null && ex is UnauthorizedAccessException or IOException)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FallbackPath)!);
            File.WriteAllText(FallbackPath, json);
        }
    }

    public void AddRecentDump(string file)
    {
        RecentDumps.RemoveAll(f => string.Equals(f, file, StringComparison.OrdinalIgnoreCase));
        RecentDumps.Insert(0, file);
        if (RecentDumps.Count > 10) RecentDumps.RemoveRange(10, RecentDumps.Count - 10);
    }
}
