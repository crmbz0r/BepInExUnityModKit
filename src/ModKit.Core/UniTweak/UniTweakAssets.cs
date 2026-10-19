using System.Text.RegularExpressions;
using ModKit.Core.Dumper;
using ModKit.Core.UnityExplorer;

namespace ModKit.Core.UniTweak;

/// <summary>The three builds published by crmbz0r/UniTweak.</summary>
public enum UniTweakVariant
{
    Il2Cpp,      // UniTweak-x.y.z-IL2CPP.zip       (BepInEx 6 IL2CPP, net6.0)
    MonoNet35,   // UniTweak-x.y.z-Mono-net35.zip   (old Unity 5.x, single UnityEngine.dll, Mono 2.0 / .NET 3.5)
    MonoNet472   // UniTweak-x.y.z-Mono-net472.zip  (Unity 2017+, split UnityEngine.*Module.dll)
}

public sealed record UniTweakRecommendation(UniTweakVariant? Variant, string Reason, bool Uncertain, List<string> Warnings)
{
    public bool HasChoice => Variant != null;
}

/// <summary>
/// Maps a game to the UniTweak build. Source: UniTweak README and docs/BUILDING.md (net472 when UnityEngine.CoreModule.dll exists,
/// else net35; IL2CPP needs BepInEx 6 be.7xx or newer; Mono needs BepInEx 5 on x64).
/// </summary>
public static class UniTweakAssets
{
    /// <summary>First BepInEx 6 bleeding-edge build UniTweak is documented for ("6.0.0-be.7xx or newer").</summary>
    public const int MinIl2CppBuild = 700;

    /// <summary>Maps a release asset name to a variant, tolerant against '.', '-', '_' and case. Version numbers in the name are ignored.</summary>
    public static UniTweakVariant? Classify(string assetName)
    {
        var n = Regex.Replace(assetName.ToLowerInvariant(), "[^a-z0-9]", "");
        if (!n.StartsWith("unitweak")) return null;
        if (n.Contains("il2cpp")) return UniTweakVariant.Il2Cpp;
        if (n.Contains("net472")) return UniTweakVariant.MonoNet472;
        if (n.Contains("net35")) return UniTweakVariant.MonoNet35;
        return null;
    }

    public static ReleaseAsset? FindAsset(IEnumerable<ReleaseAsset> assets, UniTweakVariant v) =>
        assets.FirstOrDefault(a => Classify(a.Name) == v);

    public static string Describe(UniTweakVariant v) => v switch
    {
        UniTweakVariant.Il2Cpp => "IL2CPP games, BepInEx 6 (be.700+)",
        UniTweakVariant.MonoNet35 => "Mono games on old Unity 5.x (.NET 3.5), BepInEx 5",
        UniTweakVariant.MonoNet472 => "Mono games on Unity 2017+ (.NET 4.x), BepInEx 5",
        _ => v.ToString()
    };

    /// <summary>True when the Mono game ships UnityEngine.CoreModule.dll (Unity 2017+), null when there is no Managed folder to look at.</summary>
    public static bool? HasCoreModule(string gameFolder)
    {
        var data = GameInspector.FindDataFolder(gameFolder);
        var managed = data == null ? null : PathCI.Resolve(data, "Managed");
        if (managed == null || !Directory.Exists(managed)) return null;
        return PathCI.FileExists(managed, "UnityEngine.CoreModule.dll");
    }

    public static UniTweakRecommendation Recommend(GameInfo game, LoaderProbe p)
    {
        var warn = new List<string>();
        if (!p.Installed)
            return new(null, "BepInEx is not installed. Install BepInEx first.", true, warn);
        var build = p.BeBuild is { } b ? $"be.{b}" : p.PreRelease is { } pr ? $"6.0.0-pre.{pr}" : "build number not detected";

        switch (game.Backend)
        {
            case ScriptingBackend.IL2CPP:
            {
                if (p.Flavor == LoaderFlavor.BepInEx5)
                    return new(null, "BepInEx 5 cannot load IL2CPP games. Install BepInEx 6 (Unity.IL2CPP).", true, warn);
                if (p.Flavor is LoaderFlavor.Bie6UnityMono or LoaderFlavor.Bie6OldMono)
                    warn.Add($"The installed BepInEx ({p.Flavor}) does not match the game backend (IL2CPP). Install the matching BepInEx first.");
                bool known = p.BeBuild >= MinIl2CppBuild;
                if (!known)
                    warn.Add($"UniTweak documents BepInEx 6 be.{MinIl2CppBuild} or newer for IL2CPP; the installed build ({build}) could not be confirmed to be in that range.");
                return new(UniTweakVariant.Il2Cpp, $"IL2CPP game with BepInEx 6 ({build}) -> the IL2CPP build.", warn.Count > 0, warn);
            }
            case ScriptingBackend.Mono:
            {
                if (p.Flavor is LoaderFlavor.Bie6UnityIl2Cpp or LoaderFlavor.Bie6OldIl2Cpp)
                    warn.Add($"The installed BepInEx ({p.Flavor}) does not match the game backend (Mono). Install the matching BepInEx first.");
                else if (p.Flavor != LoaderFlavor.BepInEx5)
                    warn.Add($"UniTweak documents BepInEx 5 for Mono games; the installed loader is BepInEx 6 ({build}), which is untested.");
                if (game.Architecture == Architecture.X86)
                    warn.Add("This game is 32-bit (x86). UniTweak documents Mono support for x64 only.");
                var core = HasCoreModule(game.GameFolder);
                if (core == null)
                    return new(null, "No Managed folder found, so the Unity generation could not be determined. Pick a Mono build manually.", true, warn);
                var v = core.Value ? UniTweakVariant.MonoNet472 : UniTweakVariant.MonoNet35;
                var why = core.Value
                    ? "UnityEngine.CoreModule.dll found (Unity 2017+) -> the Mono net472 build."
                    : "No UnityEngine.CoreModule.dll, a single UnityEngine.dll (old Unity 5.x) -> the Mono net35 build. A net472 plugin fails to load there with a TypeLoadException.";
                return new(v, why, warn.Count > 0, warn);
            }
            default:
                return new(null, "The scripting backend could not be determined. Pick a build manually.", true, warn);
        }
    }
}
