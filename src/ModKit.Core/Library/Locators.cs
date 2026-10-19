using System.Text.Json;

namespace ModKit.Core.Library;

/// <summary>Steam: registry -> Steam root -> libraryfolders.vdf -> appmanifest_*.acf.</summary>
public static class SteamLocator
{
    // Registry key paths (registry syntax, not file paths)
    const string SteamUserKey = "Software\\Valve\\Steam";
    const string SteamMachineKey32 = "SOFTWARE\\WOW6432Node\\Valve\\Steam";
    const string SteamMachineKey = "SOFTWARE\\Valve\\Steam";

    /// <param name="registry">Registry access (null on non-Windows or in tests).</param>
    public static List<string> GetSteamRoots(IRegistryReader? registry = null)
    {
        var roots = new List<string>();
        if (registry != null)
        {
            AddReg(roots, registry, RegistryRoot.CurrentUser, SteamUserKey, "SteamPath");
            AddReg(roots, registry, RegistryRoot.LocalMachine, SteamMachineKey32, "InstallPath");
            AddReg(roots, registry, RegistryRoot.LocalMachine, SteamMachineKey, "InstallPath");
        }
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (!string.IsNullOrEmpty(pf86)) roots.Add(Path.Combine(pf86, "Steam"));
        return roots.Where(Directory.Exists).Select(Norm).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void AddReg(List<string> list, IRegistryReader reg, RegistryRoot root, string key, string value)
    {
        try
        {
            // Steam stores forward slashes (c:/program files (x86)/steam); normalize to the OS separator.
            if (reg.GetString(root, key, value) is { Length: > 0 } s)
                list.Add(s.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar));
        }
        catch { /* no permission / not present */ }
    }

    /// <summary>All library folders listed in steamapps/libraryfolders.vdf (new and old format), plus the root itself.</summary>
    public static List<string> FindLibraries(string steamRoot)
    {
        var libs = new List<string> { steamRoot };
        var vdf = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdf)) libs.AddRange(ParseLibraryFolders(File.ReadAllText(vdf)));
        return libs.Select(Norm).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static List<string> ParseLibraryFolders(string vdfText)
    {
        var result = new List<string>();
        var root = VdfParser.Parse(vdfText);
        var lf = root.Child("libraryfolders") ?? root.Child("LibraryFolders");
        if (lf == null) return result;
        foreach (var (key, child) in lf.Children)            // new format: "0" { "path" "..." }
            if (child["path"] is { Length: > 0 } p) result.Add(p);
        foreach (var (key, val) in lf.Values)                // old format: "1" "D:\\SteamLibrary"
            if (int.TryParse(key, out _) && val.Length > 0) result.Add(val);
        return result;
    }

    /// <summary>Reads name/appid/installdir from an appmanifest_*.acf.</summary>
    public static (string? appId, string? name, string? installDir) ParseAppManifest(string acfText)
    {
        var st = VdfParser.Parse(acfText).Child("AppState");
        return st == null ? (null, null, null) : (st["appid"], st["name"], st["installdir"]);
    }

    /// <summary>Games in one library: from manifests first, then any remaining folder in steamapps/common.</summary>
    public static List<GameCandidate> FindGames(string library, Action<string>? log = null)
    {
        var list = new List<GameCandidate>();
        var steamapps = Path.Combine(library, "steamapps");
        var common = Path.Combine(steamapps, "common");
        if (!Directory.Exists(steamapps)) { log?.Invoke($"Steam library not reachable (offline drive?): {library}"); return list; }
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var acf in Directory.EnumerateFiles(steamapps, "appmanifest_*.acf"))
            {
                try
                {
                    var (id, name, dir) = ParseAppManifest(File.ReadAllText(acf));
                    if (string.IsNullOrEmpty(dir)) continue;
                    var path = Path.Combine(common, dir);
                    if (Directory.Exists(path) && seen.Add(Norm(path))) list.Add(new GameCandidate(name ?? dir, path, GameSource.Steam, id));
                }
                catch (Exception ex) { log?.Invoke($"Could not read {Path.GetFileName(acf)}: {ex.Message}"); }
            }
            if (Directory.Exists(common))
                foreach (var d in Directory.EnumerateDirectories(common))
                    if (seen.Add(Norm(d))) list.Add(new GameCandidate(Path.GetFileName(d), d, GameSource.Steam));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log?.Invoke($"Steam library error {library}: {ex.Message}"); }
        return list;
    }

    internal static string Norm(string p)
    {
        try { return Path.GetFullPath(p).TrimEnd('\\', '/'); } catch { return p; }
    }
}

/// <summary>Epic Games Launcher: JSON manifests (*.item).</summary>
public static class EpicLocator
{
    public static string DefaultManifestDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic", "EpicGamesLauncher", "Data", "Manifests");

    public static List<GameCandidate> FindGames(string manifestDir, Action<string>? log = null)
    {
        var list = new List<GameCandidate>();
        if (!Directory.Exists(manifestDir)) return list;
        try
        {
            foreach (var f in Directory.EnumerateFiles(manifestDir, "*.item"))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(f));
                    var r = doc.RootElement;
                    string? Get(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                    var loc = Get("InstallLocation");
                    if (string.IsNullOrEmpty(loc)) continue;
                    list.Add(new GameCandidate(Get("DisplayName") ?? Path.GetFileName(loc), loc, GameSource.Epic, Get("AppName")));
                }
                catch (Exception ex) { log?.Invoke($"Could not read Epic manifest {Path.GetFileName(f)}: {ex.Message}"); }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log?.Invoke("Epic manifests not readable: " + ex.Message); }
        return list;
    }
}

/// <summary>GOG: HKLM\SOFTWARE\WOW6432Node\GOG.com\Games\&lt;id&gt; (path + gameName), read via IRegistryReader.</summary>
public static class GogLocator
{
    static readonly string[] GamesKeys = { "SOFTWARE\\WOW6432Node\\GOG.com\\Games", "SOFTWARE\\GOG.com\\Games" };

    public static List<GameCandidate> FindGames(IRegistryReader? registry, Action<string>? log = null)
    {
        var list = new List<GameCandidate>();
        if (registry == null) return list;
        foreach (var keyPath in GamesKeys)
        {
            try
            {
                foreach (var id in registry.GetSubKeyNames(RegistryRoot.LocalMachine, keyPath))
                {
                    var sub = keyPath + "\\" + id;
                    var path = registry.GetString(RegistryRoot.LocalMachine, sub, "path") ?? registry.GetString(RegistryRoot.LocalMachine, sub, "PATH");
                    if (string.IsNullOrEmpty(path)) continue;
                    var name = registry.GetString(RegistryRoot.LocalMachine, sub, "gameName")
                               ?? Path.GetFileName(path.TrimEnd('\\', '/'));
                    list.Add(new GameCandidate(name, path, GameSource.GOG, id));
                }
            }
            catch (Exception ex) { log?.Invoke("GOG registry not readable: " + ex.Message); }
        }
        return list;
    }
}

/// <summary>User-defined roots: the root itself plus its direct subfolders.</summary>
public static class CustomRootLocator
{
    public static List<GameCandidate> FindGames(string root, Action<string>? log = null)
    {
        var list = new List<GameCandidate>();
        try
        {
            if (!Directory.Exists(root)) { log?.Invoke($"Custom folder not reachable (offline drive?): {root}"); return list; }
            list.Add(new GameCandidate(Path.GetFileName(root.TrimEnd('\\', '/')), root, GameSource.Custom));
            foreach (var d in Directory.EnumerateDirectories(root))
                list.Add(new GameCandidate(Path.GetFileName(d), d, GameSource.Custom));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log?.Invoke($"Cannot read {root}: {ex.Message}"); }
        return list;
    }
}
