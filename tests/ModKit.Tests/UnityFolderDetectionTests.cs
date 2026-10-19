using ModKit.Core;
using ModKit.Core.Library;
using Xunit;

namespace ModKit.Tests;

/// <summary>Regression tests for games that were downloaded by hand (no UnityPlayer.dll, launcher exe next to the real game exe).</summary>
public sealed class UnityFolderDetectionTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "modkit_ufd_" + Guid.NewGuid().ToString("N"));
    public UnityFolderDetectionTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    string P(params string[] parts) => Path.Combine(new[] { _root }.Concat(parts).ToArray());
    static void Touch(string path) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, "x"); }

    /// <summary>GameA.exe (launcher) + GameAx64.exe + GameAx64_Data/Managed/Assembly-CSharp.dll, no UnityPlayer.dll.</summary>
    string MakeGameA(string dir)
    {
        Touch(Path.Combine(dir, "GameA.exe"));
        Touch(Path.Combine(dir, "GameAx64.exe"));
        Touch(Path.Combine(dir, "GameAx64_Data", "Managed", "Assembly-CSharp.dll"));
        Touch(Path.Combine(dir, "GameAx64_Data", "Managed", "UnityEngine.dll"));
        Touch(Path.Combine(dir, "GameAx64_Data", "resources.assets"));
        return dir;
    }

    /// <summary>GameB-like: launcher + x64 and x86 exes, two data folders, lower-case names (case-insensitivity).</summary>
    string MakeGameB(string dir)
    {
        Touch(Path.Combine(dir, "GameB.exe"));
        Touch(Path.Combine(dir, "GameBx64.exe"));
        Touch(Path.Combine(dir, "GameBx86.exe"));
        Touch(Path.Combine(dir, "gamebx64_data", "managed", "assembly-csharp.dll"));
        Touch(Path.Combine(dir, "gamebx64_data", "level0"));
        Touch(Path.Combine(dir, "GameBx86_Data", "mainData"));   // no marker -> ignored
        return dir;
    }

    [Fact]
    public void GameALikeFolderIsUnityAndPrefersX64Exe()
    {
        var dir = MakeGameA(P("Collection", "GameA"));
        var c = UnityFolderDetector.Check(dir);
        Assert.True(c.IsUnity, c.Reason);
        Assert.Equal("GameAx64_Data", Path.GetFileName(c.DataFolder));
        Assert.Contains("Managed/Assembly-CSharp.dll", c.Markers);
        Assert.True(UnityGameDetector.IsUnityGame(dir));
        Assert.Equal("GameAx64.exe", Path.GetFileName(UnityGameDetector.FindMainExe(dir)));
    }

    [Fact]
    public void GameALikeFolderMatchesGameInspector()
    {
        var dir = MakeGameA(P("GameA"));
        var info = GameInspector.Inspect(dir);
        Assert.Equal(ScriptingBackend.Mono, info.Backend);
        Assert.Equal("GameAx64_Data", Path.GetFileName(info.DataFolder));
        Assert.Equal("GameAx64.exe", Path.GetFileName(info.ExePath));
    }

    [Fact]
    public void GameBLikeFolderIsDetectedCaseInsensitively()
    {
        var dir = MakeGameB(P("GameB"));
        var c = UnityFolderDetector.Check(dir);
        Assert.True(c.IsUnity, c.Reason);
        Assert.Equal("gamebx64_data", Path.GetFileName(c.DataFolder));
        Assert.Equal("GameBx64.exe", Path.GetFileName(c.ExePath));
        Assert.Contains("level0", c.Markers);
        Assert.Equal(ScriptingBackend.Mono, GameInspector.Inspect(dir).Backend);
    }

    [Fact]
    public void FallsBackToFirstExeWhenNoNameMatches()
    {
        var dir = P("odd");
        Touch(Path.Combine(dir, "Zeta.exe"));
        Touch(Path.Combine(dir, "Alpha.exe"));
        Touch(Path.Combine(dir, "Something_Data", "globalgamemanagers"));
        Assert.Equal("Alpha.exe", Path.GetFileName(UnityGameDetector.FindMainExe(dir)));
    }

    [Fact]
    public void UnityGameWithoutExeIsAcceptedButHasNoLaunchTarget()
    {
        var dir = P("noexe");
        Touch(Path.Combine(dir, "Game_Data", "data.unity3d"));
        Assert.True(UnityGameDetector.IsUnityGame(dir));
        Assert.Null(UnityGameDetector.FindMainExe(dir));
    }

    [Fact]
    public void Il2CppMarkerNeedsGameAssemblyAndMetadata()
    {
        var dir = P("il2cpp");
        Touch(Path.Combine(dir, "Game.exe"));
        Touch(Path.Combine(dir, "Game_Data", "il2cpp_data", "Metadata", "global-metadata.dat"));
        Assert.False(UnityGameDetector.IsUnityGame(dir));            // metadata alone is not enough
        Touch(Path.Combine(dir, "gameassembly.dll"));                // case-insensitive
        Assert.True(UnityGameDetector.IsUnityGame(dir));
        Assert.Equal(ScriptingBackend.IL2CPP, GameInspector.Inspect(dir).Backend);
    }

    [Fact]
    public void PlainFolderIsRejectedWithReason()
    {
        var dir = P("plain"); Directory.CreateDirectory(dir);
        Touch(Path.Combine(dir, "readme.txt"));
        var c = UnityFolderDetector.Check(dir);
        Assert.False(c.IsUnity);
        Assert.Equal("no *_Data folder and no .exe", c.Reason);
    }

    [Fact]
    public void FolderWithOnlyExeIsRejectedWithReason()
    {
        var dir = P("onlyexe");
        Touch(Path.Combine(dir, "Tool.exe"));
        var c = UnityFolderDetector.Check(dir);
        Assert.False(c.IsUnity);
        Assert.Equal("no *_Data folder (1 .exe found)", c.Reason);
        Assert.Null(UnityGameDetector.FindMainExe(dir));
    }

    [Fact]
    public async Task CustomRootScanLogsAcceptedAndRejectedWithReasonsAndUsesFolderNames()
    {
        var collection = P("Collection");
        MakeGameA(Path.Combine(collection, "GameA"));
        MakeGameB(Path.Combine(collection, "GameB"));
        Directory.CreateDirectory(Path.Combine(collection, "Empty"));
        Touch(Path.Combine(collection, "OnlyExe", "setup.exe"));

        var logs = new List<string>();
        var games = await GameScanner.ScanAsync(new ScanOptions
        {
            IncludeSteam = false, IncludeEpic = false, IncludeGog = false, CustomRoots = new() { collection }
        }, null, l => { lock (logs) logs.Add(l); }, default);

        Assert.Equal(new[] { "GameA", "GameB" }, games.Select(g => g.Name).ToArray());   // folder names
        Assert.All(games, g => Assert.Equal(ScriptingBackend.Mono, g.Backend));
        Assert.Equal("GameAx64.exe", Path.GetFileName(games.Single(g => g.Name == "GameA").ExePath));
        Assert.Equal("GameBx64.exe", Path.GetFileName(games.Single(g => g.Name == "GameB").ExePath));

        Assert.Contains(logs, l => l.StartsWith("Custom folder accepted:") && l.Contains("GameAx64_Data has Managed/Assembly-CSharp.dll"));
        Assert.Contains(logs, l => l.StartsWith("Custom folder rejected:") && l.Contains("Empty") && l.Contains("no *_Data folder and no .exe"));
        Assert.Contains(logs, l => l.StartsWith("Custom folder rejected:") && l.Contains("OnlyExe") && l.Contains("no *_Data folder (1 .exe found)"));
        Assert.Contains(logs, l => l.StartsWith("Custom folder rejected:") && l.EndsWith("no *_Data folder and no .exe") && l.Contains("Collection -"));
    }

    [Fact]
    public void RegistryIsReadThroughAbstraction()
    {
        var steam = P("Steam"); Directory.CreateDirectory(steam);
        var gogGame = P("GOG Games", "Witcher");
        var reg = new FakeRegistry();
        reg.Values[(RegistryRoot.CurrentUser, "Software\\Valve\\Steam", "SteamPath")] = steam;
        reg.SubKeys[(RegistryRoot.LocalMachine, "SOFTWARE\\WOW6432Node\\GOG.com\\Games")] = new[] { "1207" };
        reg.Values[(RegistryRoot.LocalMachine, "SOFTWARE\\WOW6432Node\\GOG.com\\Games\\1207", "path")] = gogGame;
        reg.Values[(RegistryRoot.LocalMachine, "SOFTWARE\\WOW6432Node\\GOG.com\\Games\\1207", "gameName")] = "The Witcher";

        Assert.Contains(SteamLocator.GetSteamRoots(reg), r => r == steam);
        var g = GogLocator.FindGames(reg).Single();
        Assert.Equal("The Witcher", g.Name);
        Assert.Equal("1207", g.AppId);
        Assert.Empty(GogLocator.FindGames(null));
    }

    sealed class FakeRegistry : IRegistryReader
    {
        public Dictionary<(RegistryRoot, string, string), string> Values { get; } = new();
        public Dictionary<(RegistryRoot, string), string[]> SubKeys { get; } = new();
        public string? GetString(RegistryRoot root, string keyPath, string valueName) => Values.GetValueOrDefault((root, keyPath, valueName));
        public IReadOnlyList<string> GetSubKeyNames(RegistryRoot root, string keyPath) => SubKeys.GetValueOrDefault((root, keyPath)) ?? Array.Empty<string>();
    }
}
