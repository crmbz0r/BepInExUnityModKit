namespace ModKit.Core;

/// <summary>
/// Case-insensitive path helpers so detection behaves like Windows on every OS
/// (Linux file systems are case-sensitive, e.g. "managed/assembly-csharp.dll").
/// </summary>
public static class PathCI
{
    public static readonly EnumerationOptions Options = new()
    {
        MatchCasing = MatchCasing.CaseInsensitive,
        IgnoreInaccessible = true,
        RecurseSubdirectories = false,
        AttributesToSkip = 0
    };

    /// <summary>Same as <see cref="Options"/> but recursive.</summary>
    public static readonly EnumerationOptions RecursiveOptions = new()
    {
        MatchCasing = MatchCasing.CaseInsensitive,
        IgnoreInaccessible = true,
        RecurseSubdirectories = true,
        AttributesToSkip = 0
    };

    /// <summary>Resolves baseDir + parts segment by segment, ignoring case. Returns the real path or null.</summary>
    public static string? Resolve(string baseDir, params string[] parts)
    {
        try
        {
            if (!Directory.Exists(baseDir)) return null;
            var current = baseDir;
            for (int i = 0; i < parts.Length; i++)
            {
                var exact = Path.Combine(current, parts[i]);
                bool last = i == parts.Length - 1;
                if (last ? File.Exists(exact) || Directory.Exists(exact) : Directory.Exists(exact)) { current = exact; continue; }
                var match = Directory.EnumerateFileSystemEntries(current, parts[i], Options)
                    .FirstOrDefault(e => string.Equals(Path.GetFileName(e), parts[i], StringComparison.OrdinalIgnoreCase)
                                         && (last || Directory.Exists(e)));
                if (match == null) return null;
                current = match;
            }
            return current;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    public static bool FileExists(string baseDir, params string[] parts) => Resolve(baseDir, parts) is { } p && File.Exists(p);
    public static bool DirectoryExists(string baseDir, params string[] parts) => Resolve(baseDir, parts) is { } p && Directory.Exists(p);
}
