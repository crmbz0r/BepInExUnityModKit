using System.IO.Compression;
using System.Text.Json;

namespace ModKit.Core;

/// <summary>Manifest of everything the ModKit wrote, so uninstall only removes our own files.</summary>
public sealed class InstallManifest
{
    public string PackageName { get; set; } = "";
    public DateTime InstalledAtUtc { get; set; }
    public List<string> Files { get; set; } = new();          // relative paths we created
    public List<string> BackedUpFiles { get; set; } = new();  // relative paths we overwrote (backup kept)
    public List<string> CreatedDirectories { get; set; } = new(); // empty standard folders we created (removed on uninstall only if still empty)
}

public static class BepInExInstaller
{
    public const string ManifestName = ".modkit_bepinex_manifest.json";
    public const string BackupFolder = ".modkit_backup";
    /// <summary>Folders BepInEx would otherwise only create on the first game launch (core ships in the zip).</summary>
    public static readonly string[] StandardFolders = { "config", "patchers", "plugins" };

    public static string ManifestPath(string game) => Path.Combine(game, ManifestName);
    public static bool HasManifest(string game) => File.Exists(ManifestPath(game));

    /// <summary>Lists the files that would be written/overwritten (for the confirmation dialog).</summary>
    public static (int total, List<string> overwrites) Preview(string zipPath, string gameFolder)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var files = zip.Entries.Where(e => !string.IsNullOrEmpty(e.Name)).ToList();
        var over = files.Select(e => SafeRelative(e.FullName)).Where(r => File.Exists(Path.Combine(gameFolder, r))).ToList();
        return (files.Count, over);
    }

    public static InstallManifest Install(string zipPath, string gameFolder, Action<string>? log = null)
    {
        var root = Path.GetFullPath(gameFolder);
        var manifest = HasManifest(root)
            ? JsonSerializer.Deserialize<InstallManifest>(File.ReadAllText(ManifestPath(root))) ?? new()
            : new InstallManifest();
        manifest.PackageName = Path.GetFileName(zipPath);
        manifest.InstalledAtUtc = DateTime.UtcNow;

        using var zip = ZipFile.OpenRead(zipPath);
        foreach (var entry in zip.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name)) continue; // directory entry
            var rel = SafeRelative(entry.FullName);
            var dest = Path.GetFullPath(Path.Combine(root, rel));
            if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Zip entry escapes target folder: {entry.FullName}");
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);

            if (File.Exists(dest) && !manifest.Files.Contains(rel, StringComparer.OrdinalIgnoreCase))
            {
                // A file we did not create: back it up so uninstall can restore it.
                var bak = Path.Combine(root, BackupFolder, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(bak)!);
                File.Copy(dest, bak, true);
                if (!manifest.BackedUpFiles.Contains(rel, StringComparer.OrdinalIgnoreCase)) manifest.BackedUpFiles.Add(rel);
                log?.Invoke($"  backup + overwrite {rel}");
            }
            else log?.Invoke($"  write {rel}");

            entry.ExtractToFile(dest, true);
            if (!manifest.Files.Contains(rel, StringComparer.OrdinalIgnoreCase)) manifest.Files.Add(rel);
        }
        CreateStandardFolders(root, manifest, log);
        File.WriteAllText(ManifestPath(root), JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
        log?.Invoke($"Installed {manifest.Files.Count} files. Manifest: {ManifestName}");
        return manifest;
    }

    /// <summary>Creates BepInEx\config, patchers and plugins when missing (case-insensitive), so plugins can be dropped in before the first launch.</summary>
    private static void CreateStandardFolders(string root, InstallManifest manifest, Action<string>? log)
    {
        var bep = PathCI.Resolve(root, "BepInEx");
        if (bep == null || !Directory.Exists(bep)) return;
        foreach (var name in StandardFolders)
        {
            var existing = PathCI.Resolve(bep, name);
            if (existing != null && Directory.Exists(existing)) continue;
            var dir = Path.Combine(bep, name);
            Directory.CreateDirectory(dir);
            var rel = Path.GetRelativePath(root, dir);
            if (!manifest.CreatedDirectories.Contains(rel, StringComparer.OrdinalIgnoreCase)) manifest.CreatedDirectories.Add(rel);
            log?.Invoke($"  create folder {rel}");
        }
    }

    /// <summary>Removes only files listed in the manifest, restores backups, prunes empty folders.</summary>
    public static int Uninstall(string gameFolder, Action<string>? log = null)
    {
        var root = Path.GetFullPath(gameFolder);
        if (!HasManifest(root)) throw new InvalidOperationException("No ModKit install manifest found. Only installs made by this tool can be uninstalled.");
        var manifest = JsonSerializer.Deserialize<InstallManifest>(File.ReadAllText(ManifestPath(root))) ?? new();
        int removed = 0;
        var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rel in manifest.Files)
        {
            var p = Path.Combine(root, rel);
            if (File.Exists(p)) { File.Delete(p); removed++; log?.Invoke($"  delete {rel}"); }
            var d = Path.GetDirectoryName(p);
            while (d != null && d.Length > root.Length) { dirs.Add(d); d = Path.GetDirectoryName(d); }
        }
        foreach (var rel in manifest.CreatedDirectories)
        {
            for (var d = Path.GetDirectoryName(Path.Combine(root, rel)); d != null && d.Length > root.Length; d = Path.GetDirectoryName(d)) dirs.Add(d);
            dirs.Add(Path.Combine(root, rel));
        }
        foreach (var rel in manifest.BackedUpFiles)
        {
            var bak = Path.Combine(root, BackupFolder, rel);
            if (File.Exists(bak)) { File.Copy(bak, Path.Combine(root, rel), true); log?.Invoke($"  restore {rel}"); }
        }
        // Delete empty dirs deepest-first (folders with user files like plugins/config stay)
        foreach (var d in dirs.OrderByDescending(x => x.Length))
            if (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d);
        var backupRoot = Path.Combine(root, BackupFolder);
        if (Directory.Exists(backupRoot)) Directory.Delete(backupRoot, true);
        File.Delete(ManifestPath(root));
        log?.Invoke($"Removed {removed} files.");
        return removed;
    }

    private static string SafeRelative(string entry) => entry.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
}
