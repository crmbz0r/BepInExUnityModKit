using System.IO.Compression;
using System.Text.Json;

namespace ModKit.Core.UnityExplorer;

/// <summary>Install record stored in BepInEx\ModKit (never in the game root). Paths are relative to the game folder, '/'-separated.</summary>
public sealed class UeManifest
{
    public string Package { get; set; } = "UnityExplorer";
    public string Tag { get; set; } = "";
    public string AssetName { get; set; } = "";
    public string Repository { get; set; } = "";
    public string Layout { get; set; } = "";
    public DateTime InstalledAtUtc { get; set; }
    public List<string> Files { get; set; } = new();
    /// <summary>Files that existed before and were overwritten; the original is kept in the backup folder and restored on uninstall.</summary>
    public List<string> BackedUpFiles { get; set; } = new();
    /// <summary>Directories created by this install (removed on uninstall only if empty).</summary>
    public List<string> CreatedDirectories { get; set; } = new();
}

/// <summary>Identity of a BepInEx plugin package installed by <see cref="UnityExplorerInstaller"/> (names of its folder, manifest and backup).</summary>
public sealed record PluginPackage(string Name, string PluginFolder, string ManifestFileName, string BackupFolderName)
{
    public static PluginPackage UnityExplorer { get; } = new("UnityExplorer", UnityExplorerInstaller.PluginFolderName,
        UnityExplorerInstaller.ManifestFileName, UnityExplorerInstaller.BackupFolderName);
}

public sealed record PlannedFile(string SourcePath, string RelativeTarget, bool Exists, bool OwnedByModKit);

/// <summary>Extracted zip + target mapping. Dispose deletes the temp folder.</summary>
public sealed class InstallPlan : IDisposable
{
    public required string TempDir { get; init; }
    public required string Layout { get; init; }
    public required List<PlannedFile> Files { get; init; }
    public IEnumerable<PlannedFile> ForeignOverwrites => Files.Where(f => f.Exists && !f.OwnedByModKit);
    public void Dispose() { try { if (Directory.Exists(TempDir)) Directory.Delete(TempDir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
}

/// <summary>
/// Installs a BepInEx plugin zip (UnityExplorer by default, see <see cref="PluginPackage"/>) into &lt;game&gt;\BepInEx. Only the zip's
/// files are written; anything overwritten is backed up first. Uninstall removes exactly the files listed in the manifest and restores backups.
/// </summary>
public sealed class UnityExplorerInstaller
{
    public const string ModKitFolder = "ModKit";
    public const string ManifestFileName = "UnityExplorer.manifest.json";
    public const string BackupFolderName = "UnityExplorer.backup";
    /// <summary>Folder the release zips use (README: "Take the plugins/sinai-dev-UnityExplorer folder").</summary>
    public const string PluginFolderName = "sinai-dev-UnityExplorer";
    static readonly string[] BepInExRoots = { "plugins", "patchers", "config" };
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    readonly IFileSystem _fs;
    readonly PluginPackage _pkg;
    public UnityExplorerInstaller(IFileSystem? fs = null, PluginPackage? package = null)
    {
        _fs = fs ?? PhysicalFileSystem.Instance;
        _pkg = package ?? PluginPackage.UnityExplorer;
    }

    /// <summary>Manifest location of this installer's package.</summary>
    public string ManifestFile(string game) => Path.Combine(BepInExDir(game), ModKitFolder, _pkg.ManifestFileName);

    /// <summary>The game's BepInEx folder (existing casing preserved).</summary>
    public static string BepInExDir(string game) => PathCI.Resolve(game, "BepInEx") ?? Path.Combine(game, "BepInEx");
    public static string ManifestPath(string game) => Path.Combine(BepInExDir(game), ModKitFolder, ManifestFileName);
    public static string ConfigDir(string game) => Path.Combine(BepInExDir(game), "config");
    public static string PluginDir(string game) => Path.Combine(BepInExDir(game), "plugins", PluginFolderName);

    static string ToFull(string game, string rel) => Path.Combine(new[] { game }.Concat(rel.Split('/')).ToArray());
    static string ToRel(string game, string full) => Path.GetRelativePath(game, full).Replace('\\', '/');

    public UeManifest? ReadManifest(string game)
    {
        var p = ManifestFile(game);
        if (!_fs.FileExists(p)) return null;
        try { return JsonSerializer.Deserialize<UeManifest>(_fs.ReadAllText(p)); }
        catch (JsonException) { return null; }
    }

    // ======================= Plan =======================

    /// <summary>Extracts the zip to a temp folder and maps every file into BepInEx (throws for unexpected layouts).</summary>
    public InstallPlan Plan(string zipPath, string game)
    {
        var temp = Path.Combine(Path.GetTempPath(), "ModKit_" + _pkg.Name + "_" + Guid.NewGuid().ToString("N"));
        try
        {
            try { ZipFile.ExtractToDirectory(zipPath, temp); }
            catch (Exception ex) when (ex is IOException and not FileNotFoundException and not DirectoryNotFoundException)
            {
                // .NET refuses entries that would escape the folder ("../"), and corrupt archives end up here too.
                throw new InvalidDataException("The zip is corrupt or contains unsafe paths: " + ex.Message, ex);
            }
            var rels = Directory.EnumerateFiles(temp, "*", SearchOption.AllDirectories)
                .Select(f => (Full: f, Segs: Path.GetRelativePath(temp, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)))
                .OrderBy(x => string.Join("/", x.Segs), StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (rels.Count == 0) throw new InvalidDataException("The zip is empty.");
            if (!rels.Any(r => r.Segs[^1].EndsWith(".dll", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException($"The zip contains no .dll, so it is not a {_pkg.Name} plugin build.");

            // Strip wrapper folders like "UnityExplorer.BepInEx5.Mono/..." until a known root (or loose files) appears.
            int skip = 0;
            while (rels.All(r => r.Segs.Length > skip + 1)
                   && rels.Select(r => r.Segs[skip]).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1
                   && !IsKnownRoot(rels[0].Segs[skip]) && !rels[0].Segs[skip].Equals("BepInEx", StringComparison.OrdinalIgnoreCase))
                skip++;

            var manifest = ReadManifest(game);
            var owned = new HashSet<string>(manifest?.Files ?? new(), StringComparer.OrdinalIgnoreCase);
            var bep = BepInExDir(game);
            var bepName = Path.GetFileName(bep);
            var layouts = new SortedSet<string>(StringComparer.Ordinal);
            var files = new List<PlannedFile>();
            foreach (var (full, allSegs) in rels)
            {
                var segs = allSegs.Skip(skip).ToArray();
                string[] target;
                if (segs[0].Equals("BepInEx", StringComparison.OrdinalIgnoreCase) && segs.Length > 2 && IsKnownRoot(segs[1]))
                {
                    target = new[] { bepName }.Concat(segs.Skip(1)).ToArray();
                    layouts.Add("BepInEx/" + segs[1].ToLowerInvariant() + "/...");
                }
                else if (IsKnownRoot(segs[0]) && segs.Length > 1)
                {
                    target = new[] { bepName }.Concat(segs).ToArray();
                    layouts.Add(segs[0].ToLowerInvariant() + "/... (relative to BepInEx)");
                }
                else if (segs.Length == 1)
                {
                    target = new[] { bepName, "plugins", _pkg.PluginFolder, segs[0] };
                    layouts.Add("loose files -> BepInEx/plugins/" + _pkg.PluginFolder);
                }
                else if (!segs[0].Equals("BepInEx", StringComparison.OrdinalIgnoreCase))
                {
                    target = new[] { bepName, "plugins" }.Concat(segs).ToArray();
                    layouts.Add(segs[0] + "/... -> BepInEx/plugins");
                }
                else throw new InvalidDataException($"Unexpected zip entry '{string.Join("/", allSegs)}': only BepInEx/plugins, patchers and config are allowed.");

                var dest = Path.GetFullPath(Path.Combine(new[] { game }.Concat(target).ToArray()));
                var root = Path.GetFullPath(bep).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Zip entry '{string.Join("/", allSegs)}' would be written outside BepInEx.");
                var rel = ToRel(game, dest);
                files.Add(new PlannedFile(full, rel, _fs.FileExists(dest), owned.Contains(rel)));
            }
            return new InstallPlan { TempDir = temp, Layout = string.Join(", ", layouts), Files = files };
        }
        catch
        {
            try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { /* best effort */ }
            throw;
        }
    }

    static bool IsKnownRoot(string s) => BepInExRoots.Contains(s, StringComparer.OrdinalIgnoreCase);

    // ======================= Install / Uninstall =======================

    public UeManifest Install(InstallPlan plan, string game, string tag, string assetName, string repository, Action<string>? log = null)
    {
        var bep = BepInExDir(game);
        if (!_fs.DirectoryExists(bep)) throw new InvalidOperationException("BepInEx folder not found. Install BepInEx first.");
        if (ReadManifest(game) is { } old)
        {
            log?.Invoke($"Removing previous ModKit install of {_pkg.Name} {old.Tag} ...");
            Uninstall(game, log);
        }

        var m = new UeManifest { Package = _pkg.Name, Tag = tag, AssetName = assetName, Repository = repository, Layout = plan.Layout, InstalledAtUtc = DateTime.UtcNow };
        var modkit = Path.Combine(bep, ModKitFolder);
        var backupRoot = Path.Combine(modkit, _pkg.BackupFolderName);
        try
        {
            EnsureDir(game, modkit, m);
            foreach (var f in plan.Files)
            {
                var dest = ToFull(game, f.RelativeTarget);
                EnsureDir(game, Path.GetDirectoryName(dest)!, m);
                if (_fs.FileExists(dest))
                {
                    var backup = Path.Combine(new[] { backupRoot }.Concat(f.RelativeTarget.Split('/')).ToArray());
                    EnsureDir(game, Path.GetDirectoryName(backup)!, m);
                    _fs.CopyFile(dest, backup, true);
                    m.BackedUpFiles.Add(f.RelativeTarget);
                    log?.Invoke($"Backed up existing {f.RelativeTarget}");
                }
                _fs.CopyFile(f.SourcePath, dest, true);
                m.Files.Add(f.RelativeTarget);
                log?.Invoke($"Installed {f.RelativeTarget}");
            }
        }
        finally
        {
            // Written even after a partial failure so Uninstall can clean up what was copied.
            _fs.WriteAllText(ManifestFile(game), JsonSerializer.Serialize(m, Json));
        }
        log?.Invoke($"Manifest written: {ToRel(game, ManifestFile(game))} ({m.Files.Count} files, {tag})");
        return m;
    }

    /// <summary>Removes exactly the manifest's files, restores backups, removes created folders if empty. Returns removed file count, -1 without manifest.</summary>
    public int Uninstall(string game, Action<string>? log = null)
    {
        var m = ReadManifest(game);
        if (m == null) { log?.Invoke($"No ModKit {_pkg.Name} install record found; nothing removed."); return -1; }
        int removed = 0;
        foreach (var rel in m.Files)
        {
            var full = ToFull(game, rel);
            if (_fs.FileExists(full)) { _fs.DeleteFile(full); removed++; log?.Invoke($"Removed {rel}"); }
            // The Plugin Management tab disables a plugin by renaming it; that renamed copy is still our file.
            foreach (var disabled in DisabledCopies(full))
                if (_fs.FileExists(disabled)) { _fs.DeleteFile(disabled); removed++; log?.Invoke($"Removed {ToRel(game, disabled)}"); }
        }
        var backupRoot = Path.Combine(BepInExDir(game), ModKitFolder, _pkg.BackupFolderName);
        foreach (var rel in m.BackedUpFiles)
        {
            var backup = Path.Combine(new[] { backupRoot }.Concat(rel.Split('/')).ToArray());
            if (_fs.FileExists(backup)) { _fs.MoveFile(backup, ToFull(game, rel)); log?.Invoke($"Restored original {rel}"); }
        }
        _fs.DeleteFile(ManifestFile(game));
        foreach (var dir in m.CreatedDirectories.OrderByDescending(d => d.Count(c => c == '/')).ThenByDescending(d => d.Length))
            if (_fs.DeleteDirectoryIfEmpty(ToFull(game, dir))) log?.Invoke($"Removed empty folder {dir}");
        log?.Invoke($"{_pkg.Name} {m.Tag} uninstalled ({removed} files removed).");
        return removed;
    }

    static IEnumerable<string> DisabledCopies(string full)
    {
        yield return full + ".disabled";
        if (full.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) yield return full[..^2] + "l_";   // x.dl_
    }

    /// <summary>Creates missing directories top-down and records each one it created.</summary>
    void EnsureDir(string game, string dir, UeManifest m)
    {
        var missing = new Stack<string>();
        for (var d = dir; !string.IsNullOrEmpty(d) && !_fs.DirectoryExists(d); d = Path.GetDirectoryName(d)) missing.Push(d);
        while (missing.Count > 0)
        {
            var d = missing.Pop();
            _fs.CreateDirectory(d);
            var rel = ToRel(game, d);
            if (!m.CreatedDirectories.Contains(rel, StringComparer.OrdinalIgnoreCase)) m.CreatedDirectories.Add(rel);
        }
    }
}
