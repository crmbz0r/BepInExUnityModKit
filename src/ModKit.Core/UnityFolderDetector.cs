namespace ModKit.Core;

/// <summary>Result of checking whether a folder is a Unity game.</summary>
public sealed record UnityFolderCheck(bool IsUnity, string? DataFolder, string? ExePath, string Reason, IReadOnlyList<string> Markers);

/// <summary>
/// The single shared "is this a Unity game folder" service, used by both the Game Inspector
/// (GameInspector) and the Game Library (UnityGameDetector / GameScanner).
/// A folder is a Unity game if at least one *_Data folder contains Managed/Assembly-CSharp.dll,
/// globalgamemanagers, data.unity3d, level0 or resources.assets, or if GameAssembly.dll exists next to
/// *_Data/il2cpp_data/Metadata/global-metadata.dat. UnityPlayer.dll and matching exe names are NOT required.
/// All name checks are case-insensitive.
/// </summary>
public static class UnityFolderDetector
{
    static readonly string[][] DataMarkers =
    {
        new[] { "Managed", "Assembly-CSharp.dll" },
        new[] { "globalgamemanagers" },
        new[] { "data.unity3d" },
        new[] { "level0" },
        new[] { "resources.assets" },
    };
    static readonly string[] Il2CppMetadata = { "il2cpp_data", "Metadata", "global-metadata.dat" };

    public static UnityFolderCheck Check(string folder)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                return Reject("folder does not exist or drive is offline");

            var dataDirs = Directory.EnumerateDirectories(folder, "*_Data", PathCI.Options)
                .Where(d => Path.GetFileName(d).EndsWith("_Data", StringComparison.OrdinalIgnoreCase))
                .OrderBy(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase)
                .ToList();
            var exes = FindExes(folder);
            if (dataDirs.Count == 0)
                return Reject(exes.Count == 0 ? "no *_Data folder and no .exe" : $"no *_Data folder ({exes.Count} .exe found)");

            bool gameAssembly = PathCI.FileExists(folder, "GameAssembly.dll");
            var valid = new List<(string dir, List<string> markers)>();
            foreach (var d in dataDirs)
            {
                var markers = DataMarkers.Where(m => PathCI.FileExists(d, m)).Select(m => string.Join("/", m)).ToList();
                if (gameAssembly && PathCI.FileExists(d, Il2CppMetadata)) markers.Add("GameAssembly.dll + global-metadata.dat");
                if (markers.Count > 0) valid.Add((d, markers));
            }
            if (valid.Count == 0)
                return Reject($"{string.Join(", ", dataDirs.Select(Path.GetFileName))} contains no Unity marker " +
                              "(Managed/Assembly-CSharp.dll, globalgamemanagers, data.unity3d, level0, resources.assets, GameAssembly.dll + global-metadata.dat)");

            // Prefer the data folder whose name matches an exe (GameAx64_Data -> GameAx64.exe)
            foreach (var (dir, markers) in valid)
            {
                var stem = Path.GetFileName(dir)[..^"_Data".Length];
                var exe = exes.FirstOrDefault(e => string.Equals(Path.GetFileNameWithoutExtension(e), stem, StringComparison.OrdinalIgnoreCase));
                if (exe != null) return Accept(dir, exe, markers);
            }
            return Accept(valid[0].dir, exes.FirstOrDefault(), valid[0].markers);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Reject("cannot read folder: " + ex.Message);
        }
    }

    /// <summary>All *.exe in the folder except Unity's crash handler, sorted by name.</summary>
    public static List<string> FindExes(string folder)
    {
        try
        {
            return Directory.EnumerateFiles(folder, "*.exe", PathCI.Options)
                .Where(f => Path.GetExtension(f).Equals(".exe", StringComparison.OrdinalIgnoreCase)
                         && !Path.GetFileName(f).StartsWith("UnityCrashHandler", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new(); }
    }

    static UnityFolderCheck Reject(string reason) => new(false, null, null, reason, Array.Empty<string>());

    static UnityFolderCheck Accept(string dir, string? exe, List<string> markers) =>
        new(true, dir, exe,
            $"{Path.GetFileName(dir)} has {string.Join(", ", markers)}; launch target: {(exe != null ? Path.GetFileName(exe) : "none (no .exe)")}",
            markers);
}
