using ModKit.Core.Dumper;

namespace ModKit.Core.MonoDump;

public sealed record MonoPrecheckResult(bool Ok, string Message, string GameFolder, string? DataFolder, string? ManagedDir, string? AssemblyCSharpPath);

/// <summary>Mono game check: &lt;Name&gt;_Data/Managed/Assembly-CSharp.dll exists (case-insensitive).</summary>
public static class MonoPrecheck
{
    public static MonoPrecheckResult Check(string? gameFolder)
    {
        var folder = gameFolder?.Trim() ?? "";
        if (folder.Length == 0 || !Directory.Exists(folder))
            return new(false, "Game folder not found. Select the folder that contains the game's .exe.", folder, null, null, null);

        // Prefer the data folder chosen by the shared detector (matches the game exe), then any other *_Data folder.
        var candidates = new List<string>();
        if (GameInspector.FindDataFolder(folder) is { } preferred) candidates.Add(preferred);
        try
        {
            candidates.AddRange(Directory.EnumerateDirectories(folder, "*_Data", PathCI.Options)
                .Where(d => Path.GetFileName(d).EndsWith("_Data", StringComparison.OrdinalIgnoreCase))
                .OrderBy(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        foreach (var data in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var managed = PathCI.Resolve(data, "Managed");
            var asm = managed == null ? null : PathCI.Resolve(managed, "Assembly-CSharp.dll");
            if (asm != null && File.Exists(asm))
                return new(true, $"Mono game detected ({Path.GetFileName(data)}{Path.DirectorySeparatorChar}Managed).", folder, data, managed, asm);
        }
        return new(false, "No <Name>_Data\\Managed\\Assembly-CSharp.dll found, so this is not a Mono game.", folder, null, null, null);
    }
}

public enum GameDumpBackend { None, Il2Cpp, Mono }

public sealed record BackendDetection(GameDumpBackend Backend, string Message, PrecheckResult Il2Cpp, MonoPrecheckResult Mono);

/// <summary>Picks the dump flow for a folder: IL2CPP -> Il2CppDumper, Mono -> Mono.Cecil.</summary>
public static class DumpBackendDetector
{
    public static BackendDetection Detect(string? gameFolder)
    {
        var il = Il2CppPrecheck.Check(gameFolder);
        var mono = MonoPrecheck.Check(gameFolder);
        if (il.Ok) return new(GameDumpBackend.Il2Cpp, il.Message, il, mono);
        if (mono.Ok) return new(GameDumpBackend.Mono, mono.Message, il, mono);
        // IL2CPP binary present but metadata missing -> the IL2CPP message is the useful one.
        var msg = il.GameAssemblyPath != null ? il.Message
            : Directory.Exists(gameFolder ?? "")
                ? "Neither an IL2CPP game (GameAssembly.dll + <Name>_Data\\il2cpp_data\\Metadata\\global-metadata.dat) "
                  + "nor a Mono game (<Name>_Data\\Managed\\Assembly-CSharp.dll) was found. Pick the folder that contains the game's .exe."
                : il.Message;
        return new(GameDumpBackend.None, msg, il, mono);
    }
}

/// <summary>Chooses which Managed/*.dll files go into a Mono dump.</summary>
public static class MonoAssemblySelector
{
    static readonly string[] AlwaysGame = { "Assembly-CSharp", "Assembly-UnityScript", "Assembly-Boo" };
    static readonly string[] FrameworkExact = { "mscorlib", "netstandard", "System", "Mono", "Accessibility", "Boo.Lang", "UnityScript.Lang", "nunit.framework" };
    static readonly string[] FrameworkPrefix = { "System.", "Mono.", "Microsoft.", "UnityEngine", "UnityEditor", "Unity.", "Boo.Lang.", "I18N", "Mono" };

    /// <summary>True for Unity/BCL/Mono assemblies that are excluded by default.</summary>
    public static bool IsFrameworkAssembly(string fileName)
    {
        var n = Path.GetFileNameWithoutExtension(fileName);
        if (AlwaysGame.Any(g => n.StartsWith(g, StringComparison.OrdinalIgnoreCase))) return false;
        if (FrameworkExact.Any(e => n.Equals(e, StringComparison.OrdinalIgnoreCase))) return true;
        return FrameworkPrefix.Any(p => n.StartsWith(p, StringComparison.OrdinalIgnoreCase) && (p.EndsWith('.') || p.Length == n.Length || !char.IsLower(n[p.Length])));
    }

    /// <summary>
    /// Resolves explicit file names (case-insensitive) inside the Managed folder. Missing files and names that
    /// point outside the folder are dropped. Sorted like Select() so the dump stays deterministic.
    /// </summary>
    public static List<string> Resolve(string managedDir, IEnumerable<string> fileNames) =>
        fileNames.Select(Path.GetFileName)
            .Where(n => !string.IsNullOrEmpty(n))
            .Select(n => PathCI.Resolve(managedDir, n!))
            .Where(p => p != null && File.Exists(p))
            .Select(p => p!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
            .ThenBy(f => Path.GetFileName(f), StringComparer.Ordinal)
            .ToList();

    /// <summary>Sorted (deterministic) list of *.dll paths in the Managed folder.</summary>
    public static List<string> Select(string managedDir, bool includeAll)
    {
        var all = Directory.EnumerateFiles(managedDir, "*.dll", PathCI.Options)
            .Where(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
            .ThenBy(f => Path.GetFileName(f), StringComparer.Ordinal)
            .ToList();
        return includeAll ? all : all.Where(f => !IsFrameworkAssembly(Path.GetFileName(f))).ToList();
    }
}
