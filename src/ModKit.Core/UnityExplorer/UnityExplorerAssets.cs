using System.Text.RegularExpressions;
using ModKit.Core.Dumper;

namespace ModKit.Core.UnityExplorer;

/// <summary>The six BepInEx builds published by yukieiji/UnityExplorer.</summary>
public enum UeVariant
{
    BepInEx5Mono,             // UnityExplorer.BepInEx5.Mono.zip
    BepInEx6Mono,             // UnityExplorer.BepInEx6.Mono.zip             (BepInEx 6 be.472-577 / 6.0.0-pre.1, Mono)
    BepInEx6UnityMono,        // UnityExplorer.BepInEx6.Unity.Mono.zip       (BepInEx 6 be.647+ / 6.0.0-pre.2+, Mono)
    BepInExIl2Cpp,            // UnityExplorer.BepInEx.IL2CPP.zip            (be.472-577 / pre.1, Il2CppAssemblyUnhollower)
    BepInExIl2CppCoreClr,     // UnityExplorer.BepInEx.IL2CPP.CoreCLR.zip    (be.472-577 / pre.1, Il2CppInterop, .NET 6)
    BepInExUnityIl2CppCoreClr // UnityExplorer.BepInEx.Unity.IL2CPP.CoreCLR.zip (be.647+ / pre.2+, Il2CppInterop, .NET 6)
}

/// <summary>BepInEx flavor as seen in BepInEx\core (file names differ between build ranges).</summary>
public enum LoaderFlavor
{
    None,
    BepInEx5,            // core\BepInEx.dll
    Bie6UnityMono,       // core\BepInEx.Core.dll + BepInEx.Unity.Mono.dll   (renamed builds)
    Bie6UnityIl2Cpp,     // core\BepInEx.Core.dll + BepInEx.Unity.IL2CPP.dll (renamed builds)
    Bie6OldMono,         // core\BepInEx.Core.dll + BepInEx.Unity.dll        (be.423-577 naming)
    Bie6OldIl2Cpp,       // core\BepInEx.Core.dll + BepInEx.IL2CPP.dll       (be.423-577 naming)
    Bie6Unknown          // core\BepInEx.Core.dll only
}

public sealed record LoaderProbe(LoaderFlavor Flavor, string? Version, int? BeBuild, int? PreRelease,
    bool HasIl2CppInterop, bool HasUnhollower, bool HasCoreClr)
{
    public bool Installed => Flavor != LoaderFlavor.None;

    public static LoaderProbe Probe(string gameFolder)
    {
        var core = PathCI.Resolve(gameFolder, "BepInEx", "core");
        if (core == null || !Directory.Exists(core)) return new(LoaderFlavor.None, null, null, null, false, false, false);
        bool Has(string f) => PathCI.FileExists(core, f);
        var flavor = !Has("BepInEx.Core.dll") ? (Has("BepInEx.dll") ? LoaderFlavor.BepInEx5 : LoaderFlavor.None)
            : Has("BepInEx.Unity.IL2CPP.dll") ? LoaderFlavor.Bie6UnityIl2Cpp
            : Has("BepInEx.Unity.Mono.dll") ? LoaderFlavor.Bie6UnityMono
            : Has("BepInEx.IL2CPP.dll") ? LoaderFlavor.Bie6OldIl2Cpp
            : Has("BepInEx.Unity.dll") ? LoaderFlavor.Bie6OldMono
            : LoaderFlavor.Bie6Unknown;
        var version = flavor == LoaderFlavor.None ? null : GameInspector.DetectBepInEx(gameFolder).Version;
        var (be, pre) = ParseBuild(version);
        bool coreClr = PathCI.FileExists(gameFolder, "dotnet", "coreclr.dll");
        return new(flavor, version, be, pre, Has("Il2CppInterop.Runtime.dll"), Has("UnhollowerBaseLib.dll"), coreClr);
    }

    /// <summary>"6.0.0-be.697+5362580" -> (697, null); "6.0.0-pre.2" -> (null, 2).</summary>
    public static (int? Build, int? Pre) ParseBuild(string? version)
    {
        if (string.IsNullOrWhiteSpace(version)) return (null, null);
        var be = Regex.Match(version, @"\bbe\.(\d+)", RegexOptions.IgnoreCase);
        var pre = Regex.Match(version, @"\bpre\.(\d+)", RegexOptions.IgnoreCase);
        return (be.Success ? int.Parse(be.Groups[1].Value) : null, pre.Success ? int.Parse(pre.Groups[1].Value) : null);
    }
}

public sealed record AssetRecommendation(UeVariant? Variant, string Reason, bool Uncertain, List<string> Warnings)
{
    public string? AssetName => Variant is { } v ? UnityExplorerAssets.CanonicalName(v) : null;
}

/// <summary>
/// Asset names and the mapping game/loader -> asset. Source: yukieiji/UnityExplorer README "BepInEx" table and
/// src/UnityExplorer.csproj (which BepInEx core DLLs each configuration is compiled against).
/// </summary>
public static class UnityExplorerAssets
{
    static readonly Dictionary<UeVariant, string> Canonical = new()
    {
        [UeVariant.BepInEx5Mono] = "UnityExplorer.BepInEx5.Mono.zip",
        [UeVariant.BepInEx6Mono] = "UnityExplorer.BepInEx6.Mono.zip",
        [UeVariant.BepInEx6UnityMono] = "UnityExplorer.BepInEx6.Unity.Mono.zip",
        [UeVariant.BepInExIl2Cpp] = "UnityExplorer.BepInEx.IL2CPP.zip",
        [UeVariant.BepInExIl2CppCoreClr] = "UnityExplorer.BepInEx.IL2CPP.CoreCLR.zip",
        [UeVariant.BepInExUnityIl2CppCoreClr] = "UnityExplorer.BepInEx.Unity.IL2CPP.CoreCLR.zip",
    };
    static readonly Dictionary<string, UeVariant> ByKey = Canonical.ToDictionary(kv => Key(kv.Value), kv => kv.Key);

    public static string CanonicalName(UeVariant v) => Canonical[v];
    public static IReadOnlyCollection<UeVariant> All => Canonical.Keys;

    /// <summary>Case-insensitive key without separators: "UnityExplorer.BepInEx.Unity.IL2CPP.CoreCLR.zip" -> "bepinexunityil2cppcoreclr".</summary>
    static string Key(string name)
    {
        var n = name.Trim().ToLowerInvariant();
        if (n.EndsWith(".zip")) n = n[..^4];
        n = Regex.Replace(n, "[^a-z0-9]", "");
        if (n.StartsWith("unityexplorer")) n = n["unityexplorer".Length..];
        return n;
    }

    /// <summary>Maps a release asset name to a variant, tolerant against '.', '-', '_', ' ' and a trailing copy number (".1").</summary>
    public static UeVariant? Classify(string assetName)
    {
        var k = Key(assetName);
        if (ByKey.TryGetValue(k, out var v)) return v;
        var trimmed = k.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
        return trimmed != k && ByKey.TryGetValue(trimmed, out v) ? v : null;
    }

    public static ReleaseAsset? FindAsset(IEnumerable<ReleaseAsset> assets, UeVariant v) =>
        assets.FirstOrDefault(a => Classify(a.Name) == v);

    public static string Describe(UeVariant v) => v switch
    {
        UeVariant.BepInEx5Mono => "BepInEx 5.x, Mono games",
        UeVariant.BepInEx6Mono => "BepInEx 6 be.472-577 / 6.0.0-pre.1, Mono",
        UeVariant.BepInEx6UnityMono => "BepInEx 6 be.647+ / 6.0.0-pre.2+, Unity.Mono",
        UeVariant.BepInExIl2Cpp => "BepInEx 6 be.472-577 / pre.1, IL2CPP via Il2CppAssemblyUnhollower",
        UeVariant.BepInExIl2CppCoreClr => "BepInEx 6 be.472-577 / pre.1, IL2CPP via Il2CppInterop (CoreCLR/.NET 6)",
        UeVariant.BepInExUnityIl2CppCoreClr => "BepInEx 6 be.647+ / 6.0.0-pre.2+, Unity.IL2CPP via Il2CppInterop (CoreCLR/.NET 6)",
        _ => v.ToString()
    };

    /// <summary>Picks the asset for the installed loader. Uncertain = outside the build ranges documented in the README.</summary>
    public static AssetRecommendation Recommend(ScriptingBackend gameBackend, LoaderProbe p, string? unityVersion)
    {
        var warn = new List<string>();
        if (TryUnity(unityVersion, out var major, out var minor) && (major < 5 || major == 5 && minor < 2))
            warn.Add($"Unity {unityVersion} is older than 5.2, the oldest version the UnityExplorer README lists as supported.");
        var build = p.BeBuild is { } b ? $"be.{b}" : p.PreRelease is { } pr ? $"6.0.0-pre.{pr}" : "build number not detected";
        bool newRange = p.BeBuild >= 647 || p.PreRelease >= 2;
        bool oldRange = p.BeBuild is >= 472 and <= 577 || p.PreRelease == 1;

        bool loaderIl2Cpp = p.Flavor is LoaderFlavor.Bie6UnityIl2Cpp or LoaderFlavor.Bie6OldIl2Cpp;
        bool loaderMono = p.Flavor is LoaderFlavor.BepInEx5 or LoaderFlavor.Bie6UnityMono or LoaderFlavor.Bie6OldMono;
        if (gameBackend == ScriptingBackend.IL2CPP && loaderMono || gameBackend == ScriptingBackend.Mono && loaderIl2Cpp)
            warn.Add($"The installed BepInEx ({p.Flavor}) does not match the game backend ({gameBackend}). Install the matching BepInEx first.");

        AssetRecommendation Pick(UeVariant v, string reason, bool uncertain) => new(v, reason, uncertain || warn.Any(w => w.Contains("does not match")), warn);

        switch (p.Flavor)
        {
            case LoaderFlavor.None:
                return new(null, "BepInEx is not installed. Install BepInEx first.", true, warn);
            case LoaderFlavor.BepInEx5:
                if (gameBackend == ScriptingBackend.IL2CPP)
                    return new(null, "BepInEx 5 cannot load IL2CPP games, and UnityExplorer has no BepInEx 5 IL2CPP build. Install BepInEx 6 (Unity.IL2CPP).", true, warn);
                return Pick(UeVariant.BepInEx5Mono, $"BepInEx 5 ({p.Version ?? "5.x"}) on a Mono game -> the BepInEx5.Mono build.", false);
            case LoaderFlavor.Bie6UnityMono:
                return Pick(UeVariant.BepInEx6UnityMono,
                    $"BepInEx 6 Unity.Mono ({build}) -> README: \"BIE 6.X be.647+ or 6.0-pre.2+\" Mono build." + RangeNote(newRange, "be.647+ / pre.2+"), !newRange);
            case LoaderFlavor.Bie6UnityIl2Cpp:
                return Pick(UeVariant.BepInExUnityIl2CppCoreClr,
                    $"BepInEx 6 Unity.IL2CPP ({build}) -> README: \"BIE 6.X be.647+ or 6.0-pre.2+\" IL2CPP (Il2CppInterop) build." + RangeNote(newRange, "be.647+ / pre.2+"), !newRange);
            case LoaderFlavor.Bie6OldMono:
                return Pick(UeVariant.BepInEx6Mono,
                    $"Older BepInEx 6 Mono naming (BepInEx.Unity.dll, {build}) -> README: \"be.472 to be.577 or 6.0-pre.1\" Mono build." + RangeNote(oldRange, "be.472-577 / pre.1"), !oldRange);
            case LoaderFlavor.Bie6OldIl2Cpp:
                if (p.HasIl2CppInterop || p.HasCoreClr)
                    return Pick(UeVariant.BepInExIl2CppCoreClr,
                        $"Older BepInEx 6 IL2CPP naming (BepInEx.IL2CPP.dll, {build}) with Il2CppInterop/CoreCLR -> the IL2CPP.CoreCLR build." + RangeNote(oldRange, "be.472-577 / pre.1"), !oldRange);
                if (p.HasUnhollower)
                    return Pick(UeVariant.BepInExIl2Cpp,
                        $"Older BepInEx 6 IL2CPP naming (BepInEx.IL2CPP.dll, {build}) with Il2CppAssemblyUnhollower -> the IL2CPP (Unhollower) build." + RangeNote(oldRange, "be.472-577 / pre.1"), !oldRange);
                return new(null, $"Older BepInEx 6 IL2CPP build ({build}), but neither Il2CppInterop.Runtime.dll nor UnhollowerBaseLib.dll was found in BepInEx\\core. "
                                 + "Pick IL2CPP.CoreCLR (Il2CppInterop) or IL2CPP (Unhollower) manually.", true, warn);
            default:
                return new(null, $"BepInEx 6 ({build}) was found, but its flavor (Mono/IL2CPP) could not be determined from BepInEx\\core. Pick an asset manually.", true, warn);
        }
    }

    static string RangeNote(bool inRange, string range) =>
        inRange ? "" : $" UNCERTAIN: the README only documents this asset for {range}; your build could not be confirmed in that range.";

    static bool TryUnity(string? v, out int major, out int minor)
    {
        major = minor = 0;
        var m = v == null ? Match.Empty : Regex.Match(v, @"^(\d+)\.(\d+)");
        if (!m.Success) return false;
        major = int.Parse(m.Groups[1].Value); minor = int.Parse(m.Groups[2].Value);
        return true;
    }
}
