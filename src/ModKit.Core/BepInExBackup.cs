using System.IO.Compression;

namespace ModKit.Core;

/// <summary>Outcome of a backup: the zip, how many files and bytes went in, and files that could not be read (e.g. locked by a running game).</summary>
public sealed record BackupResult(string ZipPath, int Files, long Bytes, List<string> Skipped);

/// <summary>
/// Zips a game's BepInEx state (core, plugins, patchers, config, the loader files and ModKit's own records) so it can be rolled back after
/// an update. Large regenerable folders (BepInEx\interop, cache, unity-libs) and logs are left out. Paths inside the zip are relative to the
/// game folder, so unzipping into the game folder restores everything; <see cref="Restore"/> does that with checks.
/// </summary>
public static class BepInExBackup
{
    static readonly string[] ExcludedBepInExDirs = { "cache", "interop", "unity-libs", "unstripped-corlibs" };
    static readonly string[] ExcludedBepInExFiles = { "LogOutput.log", "ErrorLog.log" };
    /// <summary>Small loader and bookkeeping files in the game folder itself.</summary>
    static readonly string[] RootFiles = { "winhttp.dll", "version.dll", "doorstop_config.ini", ".doorstop_version", BepInExInstaller.ManifestName };

    // ======================= what goes in =======================

    /// <summary>Game-relative '/' paths that a backup contains right now.</summary>
    public static List<string> ListFiles(string game)
    {
        var result = new List<string>();
        var bep = PathCI.Resolve(game, "BepInEx");
        if (bep != null && Directory.Exists(bep))
        {
            foreach (var f in Directory.EnumerateFiles(bep, "*", SearchOption.AllDirectories))
            {
                var underBep = Path.GetRelativePath(bep, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (underBep.Length > 1 && ExcludedBepInExDirs.Contains(underBep[0], StringComparer.OrdinalIgnoreCase)) continue;
                if (underBep.Length == 1 && ExcludedBepInExFiles.Contains(underBep[0], StringComparer.OrdinalIgnoreCase)) continue;
                result.Add(Rel(game, f));
            }
        }
        foreach (var name in RootFiles)
            if (PathCI.Resolve(game, name) is { } p && File.Exists(p)) result.Add(Rel(game, p));
        var old = PathCI.Resolve(game, BepInExInstaller.BackupFolder);
        if (old != null && Directory.Exists(old))
            result.AddRange(Directory.EnumerateFiles(old, "*", SearchOption.AllDirectories).Select(f => Rel(game, f)));
        return result.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
    }

    static string Rel(string game, string full) => Path.GetRelativePath(game, full).Replace('\\', '/');

    // ======================= create =======================

    public static BackupResult Create(string game, string zipPath, Action<string>? log = null, CancellationToken ct = default)
    {
        var bep = PathCI.Resolve(game, "BepInEx");
        if (bep == null || !Directory.Exists(bep)) throw new InvalidOperationException("BepInEx is not installed in this game, so there is nothing to back up.");
        var files = ListFiles(game);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(zipPath))!);
        var tmp = zipPath + ".tmp";
        int count = 0;
        long bytes = 0;
        var skipped = new List<string>();
        try
        {
            using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
            {
                foreach (var rel in files)
                {
                    ct.ThrowIfCancellationRequested();
                    var full = Path.Combine(new[] { game }.Concat(rel.Split('/')).ToArray());
                    try
                    {
                        // Open the source first so an unreadable file never leaves an empty entry behind. Share generously: a running game holds its DLLs.
                        using var src = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        var entry = zip.CreateEntry(rel, CompressionLevel.Optimal);
                        using var dst = entry.Open();
                        src.CopyTo(dst);
                        bytes += src.Length;
                        count++;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        skipped.Add(rel);
                        log?.Invoke($"Skipped {rel}: {ex.Message}");
                    }
                }
            }
            if (count == 0) throw new InvalidOperationException("No readable files to back up.");
            if (File.Exists(zipPath)) File.Delete(zipPath);
            File.Move(tmp, zipPath);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { }
            throw;
        }
        log?.Invoke($"Backed up {count} file(s) ({bytes / 1024.0 / 1024.0:0.0} MB) to {zipPath}");
        return new BackupResult(zipPath, count, bytes, skipped);
    }

    // ======================= restore =======================

    /// <summary>Entry paths a ModKit backup may contain; anything else means the zip is not one of ours.</summary>
    static bool IsAllowedEntry(string[] segs) =>
        segs.Length > 0 && (segs[0].Equals("BepInEx", StringComparison.OrdinalIgnoreCase) && segs.Length > 1
                            || segs[0].Equals(BepInExInstaller.BackupFolder, StringComparison.OrdinalIgnoreCase) && segs.Length > 1
                            || segs.Length == 1 && RootFiles.Contains(segs[0], StringComparer.OrdinalIgnoreCase));

    /// <summary>Checks that a zip is a ModKit backup (and safe to unpack); returns its file count. Throws InvalidDataException otherwise.</summary>
    public static int Validate(string zipPath)
    {
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            int n = 0;
            foreach (var e in zip.Entries)
            {
                if (string.IsNullOrEmpty(e.Name)) continue;   // folder entry
                var segs = e.FullName.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (Path.IsPathRooted(e.FullName) || segs.Contains("..") || !IsAllowedEntry(segs))
                    throw new InvalidDataException($"This is not a ModKit backup: unexpected entry '{e.FullName}'.");
                n++;
            }
            if (n == 0) throw new InvalidDataException("The backup is empty.");
            return n;
        }
        catch (InvalidDataException) { throw; }
        catch (Exception ex) when (ex is IOException) { throw new InvalidDataException("The file is not a readable zip: " + ex.Message, ex); }
    }

    /// <summary>Unpacks a backup over the game's BepInEx files (existing files are replaced, files that are not in the backup are left alone). Returns the number of files written.</summary>
    public static int Restore(string zipPath, string game, Action<string>? log = null)
    {
        Validate(zipPath);
        var root = Path.GetFullPath(game).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        int count = 0;
        using var zip = ZipFile.OpenRead(zipPath);
        foreach (var e in zip.Entries)
        {
            if (string.IsNullOrEmpty(e.Name)) continue;
            var rel = e.FullName.Replace('\\', '/');
            var dest = Path.GetFullPath(Path.Combine(new[] { game }.Concat(rel.Split('/', StringSplitOptions.RemoveEmptyEntries)).ToArray()));
            if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"Entry '{e.FullName}' would be written outside the game folder.");
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            e.ExtractToFile(dest, true);
            count++;
        }
        log?.Invoke($"Restored {count} file(s) from {Path.GetFileName(zipPath)}.");
        return count;
    }

    // ======================= where backups live =======================

    static string SafeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        return clean.Length == 0 ? "Game" : clean;
    }

    /// <summary>&lt;data&gt;\Backups\&lt;Game&gt;</summary>
    public static string BackupFolder(string dataRoot, string gameName) => Path.Combine(dataRoot, "Backups", SafeName(gameName));

    /// <summary>&lt;data&gt;\Backups\&lt;Game&gt;\&lt;yyyyMMdd-HHmmss&gt;.zip (a counter is added if that name exists).</summary>
    public static string NewBackupPath(string dataRoot, string gameName, DateTime now)
    {
        var dir = BackupFolder(dataRoot, gameName);
        var stem = now.ToString("yyyyMMdd-HHmmss");
        var path = Path.Combine(dir, stem + ".zip");
        for (int i = 2; File.Exists(path); i++) path = Path.Combine(dir, $"{stem}-{i}.zip");
        return path;
    }

    /// <summary>Existing backups of a game, newest first.</summary>
    public static List<string> ListBackups(string dataRoot, string gameName)
    {
        var dir = BackupFolder(dataRoot, gameName);
        if (!Directory.Exists(dir)) return new List<string>();
        // "<stamp>.zip" and "<stamp>-<n>.zip" (same second): newest stamp first, then the higher counter. Other names go last.
        (string Stamp, int Counter) Key(string f)
        {
            var m = System.Text.RegularExpressions.Regex.Match(Path.GetFileName(f), @"^(\d{8}-\d{6})(?:-(\d+))?\.zip$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return m.Success ? (m.Groups[1].Value, m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 1) : ("", 0);
        }
        return Directory.EnumerateFiles(dir, "*.zip").OrderByDescending(f => Key(f).Stamp, StringComparer.Ordinal).ThenByDescending(f => Key(f).Counter)
            .ThenBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
