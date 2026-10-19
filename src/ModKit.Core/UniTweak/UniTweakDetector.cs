namespace ModKit.Core.UniTweak;

/// <summary>A UniTweak.dll found in BepInEx\plugins (manual install or ModKit install).</summary>
public sealed record DetectedUniTweak(string FolderRelative, DllVersionInfo Dll)
{
    public string? Version => Dll.BestVersion;
    public string Describe() => $"UniTweak {Version ?? "(no version info)"} ({Dll.FileName})";
}

/// <summary>Finds UniTweak*.dll under BepInEx\plugins and reads its version from the file.</summary>
public static class UniTweakDetector
{
    /// <param name="exclude">Game-relative '/' paths to ignore (e.g. the files of the ModKit manifest).</param>
    public static List<DetectedUniTweak> Find(string game, IEnumerable<string>? exclude = null)
    {
        var plugins = PathCI.Resolve(game, "BepInEx", "plugins");
        if (plugins == null || !Directory.Exists(plugins)) return new();
        var skip = new HashSet<string>(exclude ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        var result = new List<DetectedUniTweak>();
        try
        {
            foreach (var f in Directory.EnumerateFiles(plugins, "UniTweak*.dll", PathCI.RecursiveOptions))
            {
                if (skip.Contains(Path.GetRelativePath(game, f).Replace('\\', '/'))) continue;
                var info = AssemblyVersionReader.Read(f) ?? new DllVersionInfo(f, null, null, null, null, null);
                result.Add(new DetectedUniTweak(Path.GetRelativePath(game, Path.GetDirectoryName(f)!), info));
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return result.OrderBy(d => d.FolderRelative, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
