using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace ModKit.Core;

/// <summary>Detects backend, Unity version, architecture and BepInEx state of a game folder.</summary>
public static partial class GameInspector
{
    // Matches Unity versions like 2021.3.5f1, 2019.4.40f1, 5.6.7f1, 6000.0.23f1
    [GeneratedRegex(@"(?<!\d)(?:20\d\d|[456]|6000)\.\d{1,2}\.\d{1,3}[abfpx]\d{1,3}(?!\d)")]
    private static partial Regex UnityVersionRegex();

    public static GameInfo Inspect(string gameFolder)
    {
        if (string.IsNullOrWhiteSpace(gameFolder) || !Directory.Exists(gameFolder))
            throw new DirectoryNotFoundException($"Folder not found: {gameFolder}");

        var info = new GameInfo { GameFolder = Path.GetFullPath(gameFolder) };
        info.DataFolder = FindDataFolder(info.GameFolder);
        info.ExePath = FindGameExe(info.GameFolder, info.DataFolder);
        if (info.DataFolder == null) info.Notes.Add("No '<Game>_Data' folder found - is this a Unity game?");

        info.Backend = DetectBackend(info.GameFolder, info.DataFolder);
        DetectUnityVersion(info);
        info.Architecture = DetectArchitecture(info);
        info.BepInEx = DetectBepInEx(info.GameFolder);
        return info;
    }

    /// <summary>Data folder chosen by the shared UnityFolderDetector, falling back to the first *_Data folder.</summary>
    public static string? FindDataFolder(string gameFolder)
    {
        if (!Directory.Exists(gameFolder)) return null;
        var check = UnityFolderDetector.Check(gameFolder);
        if (check.DataFolder != null) return check.DataFolder;
        try
        {
            return Directory.EnumerateDirectories(gameFolder, "*_Data", PathCI.Options)
                .OrderBy(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static string? FindGameExe(string gameFolder, string? dataFolder)
    {
        if (dataFolder != null)
        {
            var stem = Path.GetFileName(dataFolder)[..^5];
            var match = UnityFolderDetector.FindExes(gameFolder)
                .FirstOrDefault(e => string.Equals(Path.GetFileNameWithoutExtension(e), stem, StringComparison.OrdinalIgnoreCase));
            if (match != null) return match;
        }
        return UnityFolderDetector.FindExes(gameFolder).FirstOrDefault();
    }

    public static ScriptingBackend DetectBackend(string gameFolder, string? dataFolder)
    {
        bool gameAssembly = PathCI.FileExists(gameFolder, "GameAssembly.dll");
        bool metadata = dataFolder != null && PathCI.FileExists(dataFolder, "il2cpp_data", "Metadata", "global-metadata.dat");
        if (gameAssembly && metadata) return ScriptingBackend.IL2CPP;
        if (dataFolder != null && PathCI.FileExists(dataFolder, "Managed", "Assembly-CSharp.dll"))
            return ScriptingBackend.Mono;
        // Weaker signals
        if (gameAssembly) return ScriptingBackend.IL2CPP;
        if (dataFolder != null && PathCI.DirectoryExists(dataFolder, "Managed")) return ScriptingBackend.Mono;
        return ScriptingBackend.Unknown;
    }

    private static void DetectUnityVersion(GameInfo info)
    {
        if (info.DataFolder != null)
        {
            foreach (var name in new[] { "globalgamemanagers", "data.unity3d", "mainData" })
            {
                var file = PathCI.Resolve(info.DataFolder, name);
                var v = file != null ? ReadVersionFromHeader(file) : null;
                if (v != null) { info.UnityVersion = v; info.UnityVersionSource = name; return; }
            }
        }
        var player = PathCI.Resolve(info.GameFolder, "UnityPlayer.dll");
        var target = player != null && File.Exists(player) ? player : info.ExePath;
        if (target != null && File.Exists(target))
        {
            var v = ReadVersionFromPe(target);
            if (v != null) { info.UnityVersion = v; info.UnityVersionSource = Path.GetFileName(target); }
        }
    }

    /// <summary>Unity serialized files and UnityFS bundles store the version string near the start.</summary>
    public static string? ReadVersionFromHeader(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var fs = File.OpenRead(path);
            var buf = new byte[Math.Min(4096, fs.Length)];
            int n = fs.Read(buf, 0, buf.Length);
            var text = Encoding.ASCII.GetString(buf, 0, n);
            var m = UnityVersionRegex().Match(text);
            return m.Success ? m.Value : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static string? ReadVersionFromPe(string path)
    {
        try
        {
            // FileVersionInfo reads the PE version resource (works on Windows).
            var fvi = FileVersionInfo.GetVersionInfo(path);
            foreach (var s in new[] { fvi.ProductVersion, fvi.FileVersion })
            {
                if (string.IsNullOrEmpty(s)) continue;
                var m = UnityVersionRegex().Match(s);
                if (m.Success) return m.Value;
            }
        }
        catch { /* ignore, fall back to byte scan */ }
        return ScanFileForVersion(path);
    }

    /// <summary>Fallback: scan the binary for the most frequent Unity version string.</summary>
    public static string? ScanFileForVersion(string path)
    {
        try
        {
            var counts = new Dictionary<string, int>();
            using var fs = File.OpenRead(path);
            var buf = new byte[1 << 20];
            string carry = "";
            int n;
            while ((n = fs.Read(buf, 0, buf.Length)) > 0)
            {
                var text = carry + Encoding.Latin1.GetString(buf, 0, n);
                foreach (Match m in UnityVersionRegex().Matches(text))
                    counts[m.Value] = counts.GetValueOrDefault(m.Value) + 1;
                carry = text.Length > 32 ? text[^32..] : text;
            }
            return counts.Count == 0 ? null : counts.MaxBy(kv => kv.Value).Key;
        }
        catch { return null; }
    }

    private static Architecture DetectArchitecture(GameInfo info)
    {
        foreach (var f in new[] { info.ExePath, PathCI.Resolve(info.GameFolder, "UnityPlayer.dll"), PathCI.Resolve(info.GameFolder, "GameAssembly.dll") })
        {
            if (f == null || !File.Exists(f)) continue;
            var a = PeHelper.GetArchitecture(f);
            if (a != Architecture.Unknown) return a;
        }
        return Architecture.Unknown;
    }

    public static BepInExInfo DetectBepInEx(string gameFolder)
    {
        var r = new BepInExInfo();
        var core = PathCI.Resolve(gameFolder, "BepInEx", "core") ?? Path.Combine(gameFolder, "BepInEx", "core");
        r.HasDoorstop = PathCI.FileExists(gameFolder, "winhttp.dll") || PathCI.FileExists(gameFolder, "version.dll");
        var interop = PathCI.Resolve(gameFolder, "BepInEx", "interop");
        r.HasInteropAssemblies = interop != null && Directory.Exists(interop) &&
            Directory.EnumerateFiles(interop, "*.dll", PathCI.Options).Any();
        if (!Directory.Exists(core)) return r;

        string? mainDll = null;
        if (PathCI.FileExists(core, "BepInEx.Core.dll"))
        {
            r.Installed = true; r.Major = 6; mainDll = PathCI.Resolve(core, "BepInEx.Core.dll");
            r.Flavor = PathCI.FileExists(core, "BepInEx.Unity.IL2CPP.dll") ? "IL2CPP"
                     : PathCI.FileExists(core, "BepInEx.Unity.Mono.dll") ? "Mono" : null;
        }
        else if (PathCI.FileExists(core, "BepInEx.dll"))
        {
            r.Installed = true; r.Major = 5; r.Flavor = "Mono"; mainDll = PathCI.Resolve(core, "BepInEx.dll");
        }
        if (mainDll != null) r.Version = ReadAssemblyVersion(mainDll);
        if (r.Version != null && r.Version.StartsWith('6')) r.Major = 6;
        return r;
    }

    private static string? ReadAssemblyVersion(string dll)
    {
        try
        {
            var fvi = FileVersionInfo.GetVersionInfo(dll);
            if (!string.IsNullOrWhiteSpace(fvi.ProductVersion)) return fvi.ProductVersion;
            if (!string.IsNullOrWhiteSpace(fvi.FileVersion)) return fvi.FileVersion;
        }
        catch { }
        try { return System.Reflection.AssemblyName.GetAssemblyName(dll).Version?.ToString(); }
        catch { return null; }
    }
}
