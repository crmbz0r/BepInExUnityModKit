using ModKit.Core.UniTweak;
using ModKit.Core.UnityExplorer;

namespace ModKit.Core.Plugins;

/// <summary>
/// Lists, disables/enables, deletes and adds the plugins and patchers of a game's BepInEx install.
/// Disabling renames "x.dll" to "x.dll.disabled": BepInEx only loads *.dll, so the plugin is skipped and the rename is fully reversible.
/// </summary>
public static partial class PluginManager
{
    public const string DisabledSuffix = ".disabled";
    const string LegacyDisabledSuffix = ".dl_";

    // ======================= names =======================

    static bool EndsWithCI(string s, string suffix) => s.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);

    /// <summary>Enabled .dll, or one of the two disabled spellings (.dll.disabled, .dl_).</summary>
    public static bool IsPluginFile(string fileName) => EndsWithCI(fileName, ".dll") || IsDisabledFile(fileName);

    public static bool IsDisabledFile(string fileName) => EndsWithCI(fileName, ".dll" + DisabledSuffix) || EndsWithCI(fileName, LegacyDisabledSuffix);

    /// <summary>"a.dll.disabled" / "a.dl_" -> "a.dll"; enabled names are returned unchanged.</summary>
    public static string EnabledName(string fileName) =>
        EndsWithCI(fileName, ".dll" + DisabledSuffix) ? fileName[..^DisabledSuffix.Length] :
        EndsWithCI(fileName, LegacyDisabledSuffix) ? fileName[..^LegacyDisabledSuffix.Length] + ".dll" : fileName;

    public static string DisabledName(string fileName) => IsDisabledFile(fileName) ? fileName : fileName + DisabledSuffix;

    static string? RootDir(string game, PluginKind kind) => PathCI.Resolve(game, "BepInEx", kind == PluginKind.Plugin ? "plugins" : "patchers");

    // ======================= scan =======================

    /// <summary>All items under BepInEx\plugins and BepInEx\patchers, sorted plugins first, then by name.</summary>
    public static List<PluginItem> Scan(string game, Action<string>? log = null)
    {
        var owners = ManagedFiles(game);
        var items = new List<PluginItem>();
        foreach (var kind in new[] { PluginKind.Plugin, PluginKind.Patcher })
        {
            var root = RootDir(game, kind);
            if (root == null || !Directory.Exists(root)) continue;
            IEnumerable<string> entries;
            try { entries = Directory.EnumerateFileSystemEntries(root).ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log?.Invoke($"Cannot read {root}: {ex.Message}"); continue; }

            foreach (var entry in entries)
            {
                var name = Path.GetFileName(entry);
                if (Directory.Exists(entry))
                {
                    List<string> files;
                    try { files = Directory.EnumerateFiles(entry, "*", PathCI.RecursiveOptions).Where(f => IsPluginFile(Path.GetFileName(f))).ToList(); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log?.Invoke($"Cannot read {entry}: {ex.Message}"); continue; }
                    if (files.Count == 0) continue;   // data-only folder, nothing BepInEx would load
                    items.Add(Build(game, name, kind, true, entry, files, owners));
                }
                else if (IsPluginFile(name))
                    items.Add(Build(game, EnabledName(name), kind, false, entry, new List<string> { entry }, owners));
            }
        }
        return items.OrderBy(i => i.Kind).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    static PluginItem Build(string game, string name, PluginKind kind, bool isFolder, string path, List<string> files, Dictionary<string, string> owners)
    {
        var dlls = files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).Select(f =>
        {
            var (readable, plugins) = PluginReader.Read(f);
            long size = 0;
            try { size = new FileInfo(f).Length; } catch (IOException) { }
            return new PluginDll(Rel(game, f), f, !IsDisabledFile(Path.GetFileName(f)), size, readable, plugins,
                readable ? AssemblyVersionReader.Read(f)?.BestVersion : null);
        }).ToList();
        // Manifests list the enabled file names, so a disabled "x.dll.disabled" is looked up as "x.dll".
        var by = dlls.Select(d => owners.GetValueOrDefault(Rel(game, Path.Combine(Path.GetDirectoryName(d.FullPath)!, EnabledName(Path.GetFileName(d.FullPath))))))
                     .FirstOrDefault(o => o != null);
        return new PluginItem { Name = name, Kind = kind, IsFolder = isFolder, FullPath = path, RelativePath = Rel(game, path), Dlls = dlls, ManagedBy = by };
    }

    static string Rel(string game, string full) => Path.GetRelativePath(game, full).Replace('\\', '/');

    /// <summary>Game-relative file ("BepInEx/plugins/..."), enabled name -> installing package, from ModKit's UnityExplorer and UniTweak manifests.</summary>
    static Dictionary<string, string> ManagedFiles(string game)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pkg in new[] { PluginPackage.UnityExplorer, UniTweakSource.Package })
        {
            try
            {
                var m = new UnityExplorerInstaller(package: pkg).ReadManifest(game);
                if (m != null) foreach (var f in m.Files) map[f] = pkg.Name;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* unreadable manifest: just no "installed by" label */ }
        }
        return map;
    }

    // ======================= enable / disable =======================

    /// <summary>Renames every DLL of the item. Files whose target name already exists or that are locked (running game) are reported, not forced.</summary>
    public static ToggleResult SetEnabled(PluginItem item, bool enable)
    {
        int renamed = 0;
        var failed = new List<string>();
        foreach (var dll in item.Dlls)
        {
            if (dll.Enabled == enable) continue;
            var dir = Path.GetDirectoryName(dll.FullPath)!;
            var file = Path.GetFileName(dll.FullPath);
            var target = Path.Combine(dir, enable ? EnabledName(file) : DisabledName(file));
            if (File.Exists(target)) { failed.Add($"{Path.GetFileName(target)} already exists"); continue; }
            try { File.Move(dll.FullPath, target); renamed++; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed.Add($"{file}: {ex.Message}"); }
        }
        return new ToggleResult(renamed, failed);
    }

    // ======================= delete =======================

    /// <summary>
    /// Deletes the item's file or folder. <paramref name="deletePath"/> lets the app send it to the Recycle Bin;
    /// the default deletes permanently. Only paths under the game's BepInEx plugins/patchers folder are accepted.
    /// </summary>
    public static void Delete(string game, PluginItem item, Action<string>? deletePath = null)
    {
        if (!IsInsideManagedRoot(game, item.FullPath)) throw new InvalidOperationException("Refusing to delete a path outside BepInEx\\plugins or BepInEx\\patchers: " + item.FullPath);
        deletePath ??= p => { if (Directory.Exists(p)) Directory.Delete(p, true); else File.Delete(p); };
        deletePath(item.FullPath);
    }

    static bool IsInsideManagedRoot(string game, string path)
    {
        var full = Path.GetFullPath(path);
        foreach (var kind in new[] { PluginKind.Plugin, PluginKind.Patcher })
        {
            var root = RootDir(game, kind);
            if (root == null) continue;
            var prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && full.Length > prefix.Length) return true;
        }
        return false;
    }
}
