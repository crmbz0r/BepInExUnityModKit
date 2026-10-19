namespace ModKit.Core.UnityExplorer;

/// <summary>A UnityExplorer copy found in BepInEx\plugins (manual install or ModKit install).</summary>
public sealed record DetectedUnityExplorer(string FolderRelative, List<DllVersionInfo> Explorer, List<DllVersionInfo> UniverseLib)
{
    /// <summary>UnityExplorer product version (e.g. "4.13.6"), null if unreadable.</summary>
    public string? Version => Explorer.Select(e => e.BestVersion).FirstOrDefault(v => v != null);

    public string Describe()
    {
        static string Part(string name, List<DllVersionInfo> l) =>
            string.Join(", ", l.Select(d => $"{name} {d.BestVersion ?? "(no version info)"} ({d.FileName})"));
        var parts = new[] { Part("UnityExplorer", Explorer), Part("UniverseLib", UniverseLib) }.Where(p => p.Length > 0);
        return string.Join(", ", parts);
    }
}

/// <summary>Finds UnityExplorer*.dll / UniverseLib*.dll under BepInEx\plugins and reads their versions from the files.</summary>
public static class UnityExplorerDetector
{
    /// <param name="exclude">Game-relative '/' paths to ignore (e.g. the files of the ModKit manifest).</param>
    public static List<DetectedUnityExplorer> Find(string game, IEnumerable<string>? exclude = null)
    {
        var plugins = PathCI.Resolve(game, "BepInEx", "plugins");
        if (plugins == null || !Directory.Exists(plugins)) return new();
        var skip = new HashSet<string>(exclude ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        var hits = new List<(string Dir, string File)>();
        try
        {
            foreach (var f in Directory.EnumerateFiles(plugins, "*.dll", PathCI.RecursiveOptions))
            {
                var name = Path.GetFileName(f);
                if (!name.StartsWith("UnityExplorer", StringComparison.OrdinalIgnoreCase) && !name.StartsWith("UniverseLib", StringComparison.OrdinalIgnoreCase)) continue;
                if (skip.Contains(Path.GetRelativePath(game, f).Replace('\\', '/'))) continue;
                hits.Add((Path.GetDirectoryName(f)!, f));
            }
        }
        catch (IOException) { } catch (UnauthorizedAccessException) { }

        return hits.GroupBy(h => h.Dir, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var infos = g.Select(h => AssemblyVersionReader.Read(h.File) ?? new DllVersionInfo(h.File, null, null, null, null, null)).ToList();
                return new DetectedUnityExplorer(
                    Path.GetRelativePath(game, g.Key),
                    infos.Where(i => i.FileName.StartsWith("UnityExplorer", StringComparison.OrdinalIgnoreCase)).OrderBy(i => i.FileName).ToList(),
                    infos.Where(i => i.FileName.StartsWith("UniverseLib", StringComparison.OrdinalIgnoreCase)).OrderBy(i => i.FileName).ToList());
            })
            .Where(d => d.Explorer.Count > 0)   // UniverseLib alone is a dependency of other plugins too
            .OrderBy(d => d.FolderRelative, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
