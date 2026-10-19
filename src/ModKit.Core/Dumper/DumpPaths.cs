using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ModKit.Core.Dumper;

public sealed record DumpEntry(string Folder, string? DumpCsPath, DateTime Created, long SizeBytes, string Label);

/// <summary>Output folder layout: &lt;data&gt;/Dumps/&lt;GameName&gt;/&lt;UnityVersion&gt;_&lt;yyyyMMdd-HHmm&gt;/</summary>
public static class DumpPaths
{
    public const string DumpsFolderName = "Dumps";
    public const string TimestampFormat = "yyyyMMdd-HHmm";
    const int MaxNameLength = 80;

    // Windows-invalid file name characters (explicit, because Path.GetInvalidFileNameChars differs on Linux).
    static readonly char[] Invalid = "<>:\"/\\|?*".ToCharArray();
    static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    public static string DumpsRoot(string dataRoot) => Path.Combine(dataRoot, DumpsFolderName);

    /// <summary>Makes a single safe folder-name segment (works on Windows and Linux).</summary>
    public static string Sanitize(string? name, string fallback = "Unknown")
    {
        var sb = new StringBuilder();
        foreach (var c in name ?? "")
            sb.Append(c < 32 || Array.IndexOf(Invalid, c) >= 0 ? '_' : c);
        var s = Regex.Replace(sb.ToString(), "_{2,}", "_").Trim().TrimEnd('.', ' ').Trim();
        if (s.Length > MaxNameLength) s = s[..MaxNameLength].TrimEnd('.', ' ');
        if (s.Length == 0 || s.All(ch => ch == '_' || ch == '.')) return fallback;
        var stem = s.Split('.')[0];
        if (Reserved.Contains(stem)) s = "_" + s;
        return s;
    }

    /// <summary>Builds (but does not create) a unique output folder for a new dump.</summary>
    public static string BuildOutputDir(string dumpsRoot, string? gameName, string? unityVersion, DateTime localTime)
    {
        var baseName = $"{Sanitize(unityVersion, "UnknownUnity")}_{localTime.ToString(TimestampFormat, CultureInfo.InvariantCulture)}";
        var gameDir = Path.Combine(dumpsRoot, Sanitize(gameName));
        var candidate = Path.Combine(gameDir, baseName);
        for (int i = 2; Directory.Exists(candidate) || File.Exists(candidate); i++)
            candidate = Path.Combine(gameDir, $"{baseName}_{i}");
        return candidate;
    }

    /// <summary>True if <paramref name="path"/> is <paramref name="folder"/> or inside it (case-insensitive).</summary>
    public static bool IsSameOrInside(string path, string folder)
    {
        var p = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var f = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        return p.Equals(f, StringComparison.OrdinalIgnoreCase)
            || p.StartsWith(f + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || p.StartsWith(f + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Existing dumps of one game, newest first.</summary>
    public static List<DumpEntry> ListDumps(string dumpsRoot, string? gameName)
    {
        var result = new List<DumpEntry>();
        var gameDir = PathCI.Resolve(dumpsRoot, Sanitize(gameName));
        if (gameDir == null || !Directory.Exists(gameDir)) return result;
        foreach (var dir in Directory.EnumerateDirectories(gameDir))
        {
            var name = Path.GetFileName(dir);
            var created = ParseTimestamp(name) ?? Directory.GetLastWriteTime(dir);
            result.Add(new DumpEntry(dir, PathCI.Resolve(dir, "dump.cs"), created, FolderSize(dir), name));
        }
        return result.OrderByDescending(e => e.Created).ThenByDescending(e => e.Label, StringComparer.OrdinalIgnoreCase).ToList();
    }

    static DateTime? ParseTimestamp(string folderName)
    {
        var m = Regex.Match(folderName, @"_(\d{8}-\d{4})(?:_\d+)?$");
        return m.Success && DateTime.TryParseExact(m.Groups[1].Value, TimestampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;
    }

    public static long FolderSize(string dir)
    {
        try { return new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    public static string FormatSize(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.0} MB",
        >= 1L << 10 => $"{bytes / 1024.0:0} KB",
        _ => $"{bytes} B"
    };
}

/// <summary>Picks the ModKit data folder: next to the exe if writable, otherwise the fallback (e.g. %AppData%).</summary>
public static class ModKitPaths
{
    public static string ResolveDataRoot(string preferred, string fallback)
    {
        try
        {
            Directory.CreateDirectory(preferred);
            var probe = Path.Combine(preferred, ".modkit-write-test-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return preferred;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Directory.CreateDirectory(fallback);
            return fallback;
        }
    }

    public static string DefaultDataRoot() => ResolveDataRoot(
        AppContext.BaseDirectory,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BepInExUnityModKit"));
}
