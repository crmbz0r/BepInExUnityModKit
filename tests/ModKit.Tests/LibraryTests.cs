using System.Text;
using ModKit.Core;
using ModKit.Core.Library;
using Xunit;

namespace ModKit.Tests;

/// <summary>Game Library: VDF/ACF parsing, store discovery and Unity detection on fake folders.</summary>
public sealed class LibraryTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "modkit_lib_" + Guid.NewGuid().ToString("N"));
    public LibraryTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    string P(params string[] parts) => Path.Combine(new[] { _root }.Concat(parts).ToArray());
    static void Touch(string path, string content = "x") { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, content); }
    static string VdfEscape(string p) => p.Replace("\\", "\\\\");

    /// <summary>Creates a minimal fake Unity game (Mono or IL2CPP).</summary>
    static void FakeUnityGame(string dir, string exe, bool il2cpp = false)
    {
        Touch(Path.Combine(dir, exe + ".exe"));
        Touch(Path.Combine(dir, "UnityPlayer.dll"));
        Touch(Path.Combine(dir, "UnityCrashHandler64.exe"));
        if (il2cpp)
        {
            Touch(Path.Combine(dir, "GameAssembly.dll"));
            Touch(Path.Combine(dir, exe + "_Data", "il2cpp_data", "Metadata", "global-metadata.dat"));
        }
        else Touch(Path.Combine(dir, exe + "_Data", "Managed", "Assembly-CSharp.dll"));
        var ggm = new byte[64]; Encoding.ASCII.GetBytes("2021.3.33f1\0").CopyTo(ggm, 0x14);
        File.WriteAllBytes(Path.Combine(dir, exe + "_Data", "globalgamemanagers"), ggm);
    }

    // ---------------- VDF / ACF ----------------

    [Fact]
    public void ParsesNewLibraryFoldersFormat()
    {
        const string vdf = """
            "libraryfolders"
            {
                "0"
                {
                    "path"		"C:\\Program Files (x86)\\Steam"
                    "label"		""
                    "apps"
                    {
                        "228980"		"501219066"
                    }
                }
                "1"
                {
                    "path"		"D:\\SteamLibrary"
                }
            }
            """;
        var libs = SteamLocator.ParseLibraryFolders(vdf);
        Assert.Equal(new[] { @"C:\Program Files (x86)\Steam", @"D:\SteamLibrary" }, libs);
    }

    [Fact]
    public void ParsesOldLibraryFoldersFormat()
    {
        const string vdf = "\"LibraryFolders\"\n{\n\t\"TimeNextStatsReport\"\t\"1234\"\n\t\"ContentStatsID\"\t\"-55\"\n\t\"1\"\t\"E:\\\\Games\\\\Steam\"\n}\n";
        Assert.Equal(new[] { @"E:\Games\Steam" }, SteamLocator.ParseLibraryFolders(vdf));
    }

    [Fact]
    public void VdfHandlesCommentsEscapesAndUnquotedTokens()
    {
        var n = VdfParser.Parse("// comment\n\"Root\" { key \"a \\\"quoted\\\" value\" \"sub\" { \"x\" \"1\" } [$WIN32] }");
        var root = n.Child("root")!;               // keys are case-insensitive
        Assert.Equal("a \"quoted\" value", root["KEY"]);
        Assert.Equal("1", root.Child("sub")!["x"]);
    }

    [Fact]
    public void VdfToleratesBrokenInput()
    {
        var n = VdfParser.Parse("\"a\" { \"b\" \"c\" } } } \"unterminated");
        Assert.Equal("c", n.Child("a")!["b"]);
    }

    [Fact]
    public void ParsesAppManifest()
    {
        const string acf = """
            "AppState"
            {
                "appid"		"1234560"
                "Universe"		"1"
                "name"		"Some Unity Game: Deluxe"
                "StateFlags"		"4"
                "installdir"		"Some Unity Game"
                "UserConfig" { "language" "english" }
            }
            """;
        var (id, name, dir) = SteamLocator.ParseAppManifest(acf);
        Assert.Equal("1234560", id);
        Assert.Equal("Some Unity Game: Deluxe", name);
        Assert.Equal("Some Unity Game", dir);
    }

    [Fact]
    public void FindsSteamGamesAcrossLibraries()
    {
        var steam = P("Steam");
        var lib2 = P("Lib2");
        Touch(Path.Combine(steam, "steamapps", "libraryfolders.vdf"),
            $"\"libraryfolders\" {{ \"0\" {{ \"path\" \"{VdfEscape(steam)}\" }} \"1\" {{ \"path\" \"{VdfEscape(lib2)}\" }} \"2\" {{ \"path\" \"{VdfEscape(P("OfflineDrive"))}\" }} }}");
        Touch(Path.Combine(lib2, "steamapps", "appmanifest_42.acf"), "\"AppState\" { \"appid\" \"42\" \"name\" \"Nice Name\" \"installdir\" \"NiceDir\" }");
        FakeUnityGame(Path.Combine(lib2, "steamapps", "common", "NiceDir"), "Nice");
        Directory.CreateDirectory(Path.Combine(steam, "steamapps", "common", "NoManifestGame"));

        var libs = SteamLocator.FindLibraries(steam);
        Assert.Equal(3, libs.Count);
        var logs = new List<string>();
        var games = libs.SelectMany(l => SteamLocator.FindGames(l, logs.Add)).ToList();
        var nice = games.Single(g => g.AppId == "42");
        Assert.Equal("Nice Name", nice.Name);
        Assert.Contains(games, g => g.Name == "NoManifestGame" && g.AppId == null);
        Assert.Contains(logs, l => l.Contains("offline"));
    }

    // ---------------- Unity detection ----------------

    [Fact]
    public void DetectsUnityGameViaDataMarkersOnly()
    {
        var ok = P("ok"); FakeUnityGame(ok, "Game");
        Assert.True(UnityGameDetector.IsUnityGame(ok));
        Assert.EndsWith("Game.exe", UnityGameDetector.FindMainExe(ok));

        // UnityPlayer.dll is no longer required
        var noPlayer = P("noplayer"); FakeUnityGame(noPlayer, "Game"); File.Delete(Path.Combine(noPlayer, "UnityPlayer.dll"));
        Assert.True(UnityGameDetector.IsUnityGame(noPlayer));

        // *_Data without any Unity marker is rejected
        var noMarkers = P("nomarkers");
        Touch(Path.Combine(noMarkers, "Game.exe")); Touch(Path.Combine(noMarkers, "UnityPlayer.dll"));
        Directory.CreateDirectory(Path.Combine(noMarkers, "Other_Data"));
        var c = UnityFolderDetector.Check(noMarkers);
        Assert.False(c.IsUnity);
        Assert.Contains("no Unity marker", c.Reason);

        var onlyCrash = P("crash");
        Touch(Path.Combine(onlyCrash, "UnityCrashHandler64.exe"));
        Directory.CreateDirectory(Path.Combine(onlyCrash, "UnityCrashHandler64_Data"));
        Assert.False(UnityGameDetector.IsUnityGame(onlyCrash));

        Assert.False(UnityGameDetector.IsUnityGame(P("does-not-exist")));
        Assert.Contains("does not exist", UnityFolderDetector.Check(P("does-not-exist")).Reason);
    }

    [Fact]
    public void CustomRootIsScannedOneLevelDeepAndAsGameItself()
    {
        var root = P("Collection");
        FakeUnityGame(root, "RootGame");                         // the root itself is a game
        FakeUnityGame(Path.Combine(root, "Koikatsu"), "Koikatu"); // level 1
        FakeUnityGame(Path.Combine(root, "Sub", "Deep"), "Deep"); // level 2 -> must NOT be found
        var c = CustomRootLocator.FindGames(root);
        var unity = c.Where(x => UnityGameDetector.IsUnityGame(x.Path)).Select(x => x.Name).ToList();
        Assert.Contains("Collection", unity);
        Assert.Contains("Koikatsu", unity);
        Assert.DoesNotContain("Deep", unity);
    }

    [Fact]
    public void EpicManifestsAreParsed()
    {
        var dir = P("Manifests");
        Touch(Path.Combine(dir, "A.item"), """{ "DisplayName": "Epic Game", "InstallLocation": "C:\\Epic\\Game", "AppName": "abc" }""");
        Touch(Path.Combine(dir, "Broken.item"), "{ not json");
        var logs = new List<string>();
        var g = EpicLocator.FindGames(dir, logs.Add).Single();
        Assert.Equal("Epic Game", g.Name);
        Assert.Equal(@"C:\Epic\Game", g.Path);
        Assert.Single(logs);
    }

    [Fact]
    public async Task FullScanDeduplicatesAndDetects()
    {
        var steam = P("Steam");
        Touch(Path.Combine(steam, "steamapps", "appmanifest_7.acf"), "\"AppState\" { \"appid\" \"7\" \"name\" \"Store Name\" \"installdir\" \"G1\" }");
        var g1 = Path.Combine(steam, "steamapps", "common", "G1");
        FakeUnityGame(g1, "G1", il2cpp: true);
        Touch(Path.Combine(g1, "BepInEx", "core", "BepInEx.Core.dll"));
        Touch(Path.Combine(g1, "BepInEx", "core", "BepInEx.Unity.IL2CPP.dll"));
        Touch(Path.Combine(g1, "BepInEx", "plugins", "A", "a.dll"));
        Touch(Path.Combine(g1, "BepInEx", "plugins", "b.dll"));
        var custom = P("Custom");
        FakeUnityGame(Path.Combine(custom, "MonoGame"), "MonoGame");
        Directory.CreateDirectory(Path.Combine(custom, "NotAGame"));

        var o = new ScanOptions
        {
            SteamRootsOverride = new() { steam }, IncludeEpic = false, IncludeGog = false,
            CustomRoots = new() { custom, Path.Combine(steam, "steamapps", "common") }, // G1 found twice
            ManualFolders = new() { P("missing") }
        };
        var reports = new List<ScanProgress>();
        var games = await GameScanner.ScanAsync(o, new SyncProgress<ScanProgress>(reports.Add), null, default);

        Assert.Equal(2, games.Count);
        var il = games.Single(g => g.Backend == ScriptingBackend.IL2CPP);
        Assert.Equal("Store Name", il.Name);            // Steam name wins over custom folder name
        Assert.Equal(GameSource.Steam, il.Source);
        Assert.Equal("2021.3.33f1", il.UnityVersion);
        Assert.True(il.BepInExInstalled);
        Assert.Equal("IL2CPP", il.BepInExFlavor);
        Assert.Equal(2, il.PluginCount);
        var mono = games.Single(g => g.Backend == ScriptingBackend.Mono);
        Assert.Equal("MonoGame", mono.Name);
        Assert.False(mono.BepInExInstalled);
        Assert.Contains(reports, r => r.Phase == "Detecting" && r.Done == 2);
    }

    // ---------------- Status / versions / store ----------------

    [Theory]
    [InlineData("5.4.23.2", "5.4.23.5", true)]
    [InlineData("5.4.23.5", "5.4.23.5", false)]
    [InlineData("5.4.22.0", "5.4.23.5", true)]
    [InlineData("6.0.0-be.697+5362580", "6.0.0-be.788+5b766a3", true)]
    [InlineData("6.0.0-be.788+5b766a3b7f6c164d4798924a93f3acf4db769d06", "6.0.0-be.788+5b766a3", false)]
    [InlineData("6.0.0-pre.1", "6.0.0-be.788+5b766a3", false)]
    [InlineData("garbage", "5.4.23.5", null)]
    public void ComparesVersions(string installed, string latest, bool? expected) =>
        Assert.Equal(expected, BepInExStatus.IsOutdated(installed, latest));

    [Fact]
    public void EvaluatesStatus()
    {
        GameEntry G(ScriptingBackend b, bool inst = true, int major = 5, string? flavor = "Mono", string? ver = "5.4.21.0") =>
            new() { Backend = b, BepInExInstalled = inst, BepInExMajor = major, BepInExFlavor = flavor, BepInExVersion = ver, HasDoorstop = true };
        const string l5 = "5.4.23.5", lbe = "6.0.0-be.788+5b766a3";
        Assert.Equal(BepInExStatusKind.NotInstalled, BepInExStatus.Evaluate(G(ScriptingBackend.Mono, inst: false), l5, lbe).kind);
        Assert.Equal(BepInExStatusKind.Outdated, BepInExStatus.Evaluate(G(ScriptingBackend.Mono), l5, lbe).kind);
        Assert.Equal(BepInExStatusKind.UpToDate, BepInExStatus.Evaluate(G(ScriptingBackend.Mono, ver: l5), l5, lbe).kind);
        Assert.Equal(BepInExStatusKind.Mismatch, BepInExStatus.Evaluate(G(ScriptingBackend.IL2CPP), l5, lbe).kind);
        Assert.Equal(BepInExStatusKind.Mismatch, BepInExStatus.Evaluate(G(ScriptingBackend.Mono, major: 6, flavor: "IL2CPP", ver: lbe), l5, lbe).kind);
        Assert.Equal(BepInExStatusKind.UpToDate, BepInExStatus.Evaluate(G(ScriptingBackend.IL2CPP, major: 6, flavor: "IL2CPP", ver: lbe + "b7f6c164d"), l5, lbe).kind);
        var offline = BepInExStatus.Evaluate(G(ScriptingBackend.Mono), null, null);
        Assert.Equal(BepInExStatusKind.Unknown, offline.kind);
        Assert.Contains("latest unknown", offline.text);
        Assert.Equal("6.0.0-be.788+5b766a3", BepInExStatus.Short("6.0.0-be.788+5b766a3b7f6c164d"));
    }

    [Fact]
    public void StoreRoundTrip()
    {
        var s = new GameLibraryStore { CustomRoots = { @"Z:\Collection" }, HiddenPaths = { @"C:\X" }, LatestStable5 = "5.4.23.5" };
        s.Games.Add(new GameEntry { Name = "A", Path = @"C:\A", Backend = ScriptingBackend.IL2CPP, Source = GameSource.Epic });
        var f = P("lib.json"); s.Save(f);
        Assert.Contains("\"IL2CPP\"", File.ReadAllText(f));    // enums stored as strings
        var l = GameLibraryStore.Load(f);
        Assert.Equal(ScriptingBackend.IL2CPP, l.Games.Single().Backend);
        Assert.True(l.IsHidden(@"c:\x"));
        Assert.Equal(@"Z:\Collection", l.CustomRoots.Single());
        File.WriteAllText(f, "{ corrupt");
        Assert.Empty(GameLibraryStore.Load(f).Games);
    }

    sealed class SyncProgress<T>(Action<T> a) : IProgress<T> { public void Report(T v) { lock (this) a(v); } }
}
