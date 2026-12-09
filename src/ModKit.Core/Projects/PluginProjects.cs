using System.Text.Json;
using System.Text.RegularExpressions;

namespace ModKit.Core.Projects;

/// <summary>A plugin project folder as read from disk (project.txt + csproj). Built fresh on every refresh.</summary>
public sealed record PluginProjectInfo(
    string Folder,
    string Name,
    string Version,
    string? GameFolder,
    ScriptingBackend Backend,
    DateTime? LastModifiedUtc,
    DateTime? LastBuildUtc,
    bool Exists,
    bool HasBuildScript)
{
    public string GameName => string.IsNullOrEmpty(GameFolder) ? "" : Path.GetFileName(GameFolder.TrimEnd('\\', '/'));
    public bool GameFolderExists => !string.IsNullOrEmpty(GameFolder) && Directory.Exists(GameFolder);

    public string Status => !Exists ? "Folder missing"
        : string.IsNullOrEmpty(GameFolder) ? "No game folder"
        : !GameFolderExists ? "Game folder missing"
        : LastBuildUtc == null ? "Not built"
        : LastModifiedUtc > LastBuildUtc ? "Changed since build"
        : "Built";
}

/// <summary>Reads plugin project folders: the 3-line project.txt (name, version, game folder) plus the csproj.</summary>
public static class PluginProjectReader
{
    public const string ProjectFile = "project.txt";
    public const string GamePathFile = "gamepath.txt";
    public const string BuildScript = "build-and-deploy.ps1";

    static readonly string[] SourceExtensions = { ".cs", ".csproj", ".txt", ".ps1", ".json", ".xml" };

    /// <summary>True when the folder holds a project.txt and a .csproj (the layout the Plugin Creator writes).</summary>
    public static bool IsProjectFolder(string folder) =>
        Directory.Exists(folder) && PathCI.FileExists(folder, ProjectFile)
        && Directory.EnumerateFiles(folder, "*.csproj", PathCI.Options).Any();

    public static PluginProjectInfo Read(string folder)
    {
        folder = Normalize(folder);
        var fallbackName = Path.GetFileName(folder);
        if (!Directory.Exists(folder))
            return new(folder, fallbackName, "", null, ScriptingBackend.Unknown, null, null, false, false);

        string name = "", version = "", game = "";
        var projectTxt = PathCI.Resolve(folder, ProjectFile);
        if (projectTxt != null && File.Exists(projectTxt))
        {
            var lines = SafeReadLines(projectTxt);
            name = lines.ElementAtOrDefault(0)?.Trim() ?? "";
            version = lines.ElementAtOrDefault(1)?.Trim() ?? "";
            game = lines.ElementAtOrDefault(2)?.Trim() ?? "";
        }
        if (game.Length == 0) game = FindGamePathFile(folder) ?? "";
        var csproj = Directory.EnumerateFiles(folder, "*.csproj", PathCI.Options).OrderBy(f => f.Length).FirstOrDefault();
        if (name.Length == 0) name = csproj != null ? Path.GetFileNameWithoutExtension(csproj) : fallbackName;

        return new(folder, name, version, game.Length > 0 ? game.TrimEnd('\\', '/') : null,
            csproj != null ? BackendFromCsproj(csproj) : ScriptingBackend.Unknown,
            LastSourceChange(folder), LastBuild(folder, name), true, PathCI.FileExists(folder, BuildScript));
    }

    /// <summary>First line of the nearest gamepath.txt in a parent folder (same rule as the csproj build setup).</summary>
    public static string? FindGamePathFile(string folder)
    {
        for (var dir = new DirectoryInfo(folder); dir != null; dir = dir.Parent)
        {
            var f = PathCI.Resolve(dir.FullName, GamePathFile);
            if (f != null && File.Exists(f)) return SafeReadLines(f).FirstOrDefault()?.Trim();
        }
        return null;
    }

    /// <summary>net472/net35/... means Mono (BepInEx 5), net6+ means IL2CPP (BepInEx 6).</summary>
    public static ScriptingBackend BackendFromCsproj(string csproj)
    {
        string text;
        try { text = File.ReadAllText(csproj); } catch { return ScriptingBackend.Unknown; }
        if (text.Contains("BepInEx.Unity.IL2CPP", StringComparison.OrdinalIgnoreCase)) return ScriptingBackend.IL2CPP;
        var m = Regex.Match(text, @"<TargetFrameworks?>\s*([^<;]+)", RegexOptions.IgnoreCase);
        if (!m.Success) return ScriptingBackend.Unknown;
        var tfm = m.Groups[1].Value.Trim().ToLowerInvariant();
        if (Regex.IsMatch(tfm, @"^net\d{2,3}$") || tfm.StartsWith("netstandard")) return ScriptingBackend.Mono;
        if (Regex.IsMatch(tfm, @"^net\d+\.\d")) return ScriptingBackend.IL2CPP;
        return ScriptingBackend.Unknown;
    }

    /// <summary>Newest write time of the project's own files, skipping bin, obj, dist and dot folders.</summary>
    public static DateTime? LastSourceChange(string folder)
    {
        DateTime? newest = null;
        foreach (var f in EnumerateSources(folder, 0))
        {
            var t = File.GetLastWriteTimeUtc(f);
            if (newest == null || t > newest) newest = t;
        }
        return newest;
    }

    /// <summary>Write time of the newest built &lt;name&gt;.dll under bin.</summary>
    public static DateTime? LastBuild(string folder, string assemblyName)
    {
        var bin = PathCI.Resolve(folder, "bin");
        if (bin == null || !Directory.Exists(bin)) return null;
        try
        {
            return Directory.EnumerateFiles(bin, assemblyName + ".dll", PathCI.RecursiveOptions)
                .Select(File.GetLastWriteTimeUtc).DefaultIfEmpty().Max() is var t && t != default ? t : null;
        }
        catch { return null; }
    }

    /// <summary>Project folders in root itself, its subfolders and their subfolders (2 levels; bin/obj skipped).</summary>
    public static List<string> FindProjects(string root, int depth = 2)
    {
        var found = new List<string>();
        if (!Directory.Exists(root)) return found;
        void Walk(string dir, int level)
        {
            if (IsProjectFolder(dir)) { found.Add(Normalize(dir)); return; }   // projects don't nest
            if (level >= depth) return;
            IEnumerable<string> subs;
            try { subs = Directory.EnumerateDirectories(dir).ToList(); } catch { return; }
            foreach (var s in subs) if (!IsSkipped(Path.GetFileName(s))) Walk(s, level + 1);
        }
        Walk(root, 0);
        return found;
    }

    public static string Normalize(string folder) =>
        Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    static bool IsSkipped(string name) =>
        name.StartsWith('.') || name.Equals("bin", StringComparison.OrdinalIgnoreCase)
        || name.Equals("obj", StringComparison.OrdinalIgnoreCase) || name.Equals("dist", StringComparison.OrdinalIgnoreCase);

    static IEnumerable<string> EnumerateSources(string dir, int level)
    {
        IEnumerable<string> files, dirs;
        try { files = Directory.EnumerateFiles(dir).ToList(); dirs = Directory.EnumerateDirectories(dir).ToList(); }
        catch { yield break; }
        foreach (var f in files)
            if (SourceExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)
                && !Path.GetFileName(f).EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase))   // PluginInfo.g.cs is rewritten by every build
                yield return f;
        if (level >= 4) yield break;
        foreach (var d in dirs)
            if (!IsSkipped(Path.GetFileName(d)))
                foreach (var f in EnumerateSources(d, level + 1)) yield return f;
    }

    static string[] SafeReadLines(string file)
    {
        try { return File.ReadAllLines(file); } catch { return Array.Empty<string>(); }
    }
}

/// <summary>One remembered project folder.</summary>
public sealed class PluginProjectEntry
{
    public string Folder { get; set; } = "";
    public DateTime AddedUtc { get; set; }
}

/// <summary>The Plugin Creator's project list, persisted as ModKit.projects.json (same location rule as the settings).</summary>
public sealed class PluginProjectStore
{
    public const string FileName = "ModKit.projects.json";
    static readonly JsonSerializerOptions Opts = new() { WriteIndented = true };

    public List<PluginProjectEntry> Projects { get; set; } = new();

    public static string DefaultPath => Path.Combine(AppContext.BaseDirectory, FileName);
    static string FallbackPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BepInExUnityModKit", FileName);

    /// <summary>True when no store file exists yet (first start of this feature).</summary>
    public static bool Exists(string? path = null) =>
        path != null ? File.Exists(path) : File.Exists(DefaultPath) || File.Exists(FallbackPath);

    public bool Contains(string folder) =>
        Projects.Any(p => string.Equals(p.Folder, PluginProjectReader.Normalize(folder), StringComparison.OrdinalIgnoreCase));

    /// <summary>Adds the folder if it is not listed yet. Returns true when it was added.</summary>
    public bool Add(string folder, DateTime? nowUtc = null)
    {
        if (Contains(folder)) return false;
        Projects.Add(new PluginProjectEntry { Folder = PluginProjectReader.Normalize(folder), AddedUtc = nowUtc ?? DateTime.UtcNow });
        return true;
    }

    /// <summary>Removes the folder from the list only; nothing on disk is touched.</summary>
    public bool Remove(string folder) =>
        Projects.RemoveAll(p => string.Equals(p.Folder, PluginProjectReader.Normalize(folder), StringComparison.OrdinalIgnoreCase)) > 0;

    /// <summary>Reads every listed project, newest change first (missing folders last).</summary>
    public List<PluginProjectInfo> ReadAll() =>
        Projects.Select(p => PluginProjectReader.Read(p.Folder))
            .OrderByDescending(i => i.Exists)
            .ThenByDescending(i => i.LastModifiedUtc ?? DateTime.MinValue)
            .ToList();

    public static PluginProjectStore Load(string? path = null)
    {
        foreach (var p in path != null ? new[] { path } : new[] { DefaultPath, FallbackPath })
        {
            try { if (File.Exists(p)) return JsonSerializer.Deserialize<PluginProjectStore>(File.ReadAllText(p), Opts) ?? new(); }
            catch { /* corrupt file: start fresh */ }
        }
        return new PluginProjectStore();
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
}
