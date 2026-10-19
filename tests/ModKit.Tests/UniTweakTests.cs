using System.IO.Compression;
using ModKit.Core;
using ModKit.Core.Dumper;
using ModKit.Core.UniTweak;
using ModKit.Core.UnityExplorer;
using Xunit;

namespace ModKit.Tests;

public sealed class UniTweakTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "modkit_ut_" + Guid.NewGuid().ToString("N"));
    public UniTweakTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }
    string P(params string[] p) => Path.Combine(new[] { _root }.Concat(p).ToArray());

    // ======================= Asset names =======================

    [Theory]
    [InlineData("UniTweak-1.0.0-IL2CPP.zip", UniTweakVariant.Il2Cpp)]
    [InlineData("UniTweak-1.0.0-Mono-net35.zip", UniTweakVariant.MonoNet35)]
    [InlineData("UniTweak-1.0.0-Mono-net472.zip", UniTweakVariant.MonoNet472)]
    [InlineData("UniTweak-2.3.1-il2cpp.ZIP", UniTweakVariant.Il2Cpp)]
    [InlineData("UniTweak_1.0.0_Mono_net472.zip", UniTweakVariant.MonoNet472)]
    public void Classify_KnownVariants(string name, UniTweakVariant expected) => Assert.Equal(expected, UniTweakAssets.Classify(name));

    [Theory]
    [InlineData("UnityExplorer.BepInEx5.Mono.zip")]
    [InlineData("UniTweak-1.0.0-source.zip")]
    [InlineData("Source code (zip)")]
    public void Classify_OtherAssets_IsNull(string name) => Assert.Null(UniTweakAssets.Classify(name));

    [Fact]
    public void FilterAssets_DefaultPattern_KeepsOnlyUniTweakZips()
    {
        var assets = new[]
        {
            new ReleaseAsset("UniTweak-1.0.0-IL2CPP.zip", "u1", 1),
            new ReleaseAsset("UniTweak-1.0.0-Mono-net35.zip", "u2", 1),
            new ReleaseAsset("checksums.txt", "u3", 1),
        };
        var kept = UnityExplorerReleases.FilterAssets(assets, UniTweakSource.DefaultAssetPattern);
        Assert.Equal(2, kept.Count);
        Assert.Equal("u2", UniTweakAssets.FindAsset(kept, UniTweakVariant.MonoNet35)!.DownloadUrl);
    }

    // ======================= Recommendation =======================

    GameInfo MonoGame(bool coreModule, Architecture arch = Architecture.X64, bool managed = true)
    {
        var game = P("Game" + Guid.NewGuid().ToString("N")[..6]);
        var managedDir = Path.Combine(game, "Game_Data", "Managed");
        Directory.CreateDirectory(game);
        if (managed)
        {
            Directory.CreateDirectory(managedDir);
            File.WriteAllText(Path.Combine(managedDir, "Assembly-CSharp.dll"), "x");
            File.WriteAllText(Path.Combine(managedDir, coreModule ? "UnityEngine.CoreModule.dll" : "UnityEngine.dll"), "x");
        }
        return new GameInfo { GameFolder = game, Backend = ScriptingBackend.Mono, Architecture = arch };
    }

    static LoaderProbe Loader(LoaderFlavor f, int? be = null, int? pre = null) => new(f, null, be, pre, false, false, false);

    [Fact]
    public void Recommend_Mono_ModernUnity_PicksNet472()
    {
        var r = UniTweakAssets.Recommend(MonoGame(coreModule: true), Loader(LoaderFlavor.BepInEx5));
        Assert.Equal(UniTweakVariant.MonoNet472, r.Variant);
        Assert.False(r.Uncertain);
        Assert.Empty(r.Warnings);
    }

    [Fact]
    public void Recommend_Mono_OldUnity_PicksNet35()
    {
        var r = UniTweakAssets.Recommend(MonoGame(coreModule: false), Loader(LoaderFlavor.BepInEx5));
        Assert.Equal(UniTweakVariant.MonoNet35, r.Variant);
        Assert.Contains("TypeLoadException", r.Reason);
    }

    [Fact]
    public void Recommend_Mono_WithoutManagedFolder_HasNoChoice()
    {
        var r = UniTweakAssets.Recommend(MonoGame(coreModule: true, managed: false), Loader(LoaderFlavor.BepInEx5));
        Assert.Null(r.Variant);
        Assert.True(r.Uncertain);
    }

    [Fact]
    public void Recommend_Mono_X86_AndBepInEx6_Warn()
    {
        var x86 = UniTweakAssets.Recommend(MonoGame(true, Architecture.X86), Loader(LoaderFlavor.BepInEx5));
        Assert.Equal(UniTweakVariant.MonoNet472, x86.Variant);
        Assert.Contains(x86.Warnings, w => w.Contains("32-bit"));
        Assert.True(x86.Uncertain);

        var bie6 = UniTweakAssets.Recommend(MonoGame(true), Loader(LoaderFlavor.Bie6UnityMono, be: 700));
        Assert.Contains(bie6.Warnings, w => w.Contains("BepInEx 5"));
    }

    [Fact]
    public void Recommend_Mono_WithIl2CppLoader_WarnsAboutMismatch()
    {
        var r = UniTweakAssets.Recommend(MonoGame(true), Loader(LoaderFlavor.Bie6UnityIl2Cpp, be: 750));
        Assert.Contains(r.Warnings, w => w.Contains("does not match"));
    }

    GameInfo Il2CppGame() => new() { GameFolder = P("IlGame"), Backend = ScriptingBackend.IL2CPP, Architecture = Architecture.X64 };

    [Fact]
    public void Recommend_Il2Cpp_RecentBuild_IsCertain()
    {
        var r = UniTweakAssets.Recommend(Il2CppGame(), Loader(LoaderFlavor.Bie6UnityIl2Cpp, be: 755));
        Assert.Equal(UniTweakVariant.Il2Cpp, r.Variant);
        Assert.False(r.Uncertain);
        Assert.Empty(r.Warnings);
    }

    [Theory]
    [InlineData(600, null)]
    [InlineData(null, 2)]
    [InlineData(null, null)]
    public void Recommend_Il2Cpp_OldOrUnknownBuild_Warns(int? be, int? pre)
    {
        var r = UniTweakAssets.Recommend(Il2CppGame(), Loader(LoaderFlavor.Bie6UnityIl2Cpp, be, pre));
        Assert.Equal(UniTweakVariant.Il2Cpp, r.Variant);
        Assert.True(r.Uncertain);
        Assert.Contains(r.Warnings, w => w.Contains("be.700"));
    }

    [Fact]
    public void Recommend_Il2Cpp_WithBepInEx5_HasNoChoice()
    {
        var r = UniTweakAssets.Recommend(Il2CppGame(), Loader(LoaderFlavor.BepInEx5));
        Assert.Null(r.Variant);
    }

    [Fact]
    public void Recommend_WithoutBepInEx_OrUnknownBackend_HasNoChoice()
    {
        Assert.Null(UniTweakAssets.Recommend(Il2CppGame(), Loader(LoaderFlavor.None)).Variant);
        var unknown = new GameInfo { GameFolder = P("U"), Backend = ScriptingBackend.Unknown };
        Assert.Null(UniTweakAssets.Recommend(unknown, Loader(LoaderFlavor.BepInEx5)).Variant);
    }

    // ======================= Install / manifest / uninstall =======================

    string MakeZip(string name, params string[] entries)
    {
        var zip = P(name);
        using var z = ZipFile.Open(zip, ZipArchiveMode.Create);
        foreach (var e in entries)
            using (var w = new StreamWriter(z.CreateEntry(e).Open())) w.Write("new:" + e);
        return zip;
    }

    string MakeGame()
    {
        var game = P("Game");
        Directory.CreateDirectory(Path.Combine(game, "BepInEx", "core"));
        Directory.CreateDirectory(Path.Combine(game, "BepInEx", "plugins", "MyMod"));
        File.WriteAllText(Path.Combine(game, "BepInEx", "plugins", "MyMod", "MyMod.dll"), "user");
        return game;
    }

    static List<string> Snapshot(string dir) => Directory.GetFileSystemEntries(dir, "*", SearchOption.AllDirectories)
        .Select(f => Path.GetRelativePath(dir, f) + (File.Exists(f) ? "=" + File.ReadAllText(f) : "/")).OrderBy(x => x).ToList();

    static UnityExplorerInstaller Installer() => new(package: UniTweakSource.Package);

    [Fact]
    public void InstallAndUninstall_RealReleaseLayout_RemovesExactlyItsFiles()
    {
        var game = MakeGame();
        var before = Snapshot(game);
        var zip = MakeZip("ut.zip", "UniTweak/UniTweak.dll", "UniTweak/INSTALL.txt", "UniTweak/LICENSE");   // layout of the real release zips
        var inst = Installer();
        using (var plan = inst.Plan(zip, game))
        {
            Assert.Equal(new[]
            {
                "BepInEx/plugins/UniTweak/INSTALL.txt", "BepInEx/plugins/UniTweak/LICENSE", "BepInEx/plugins/UniTweak/UniTweak.dll"
            }, plan.Files.Select(f => f.RelativeTarget).OrderBy(x => x, StringComparer.Ordinal));
            Assert.Empty(plan.ForeignOverwrites);
            var m = inst.Install(plan, game, "v1.0.0", "UniTweak-1.0.0-Mono-net472.zip", "crmbz0r/UniTweak");
            Assert.Equal("UniTweak", m.Package);
            Assert.Equal(3, m.Files.Count);
        }
        Assert.True(File.Exists(Path.Combine(game, "BepInEx", "ModKit", UniTweakSource.ManifestFileName)));
        Assert.False(File.Exists(Path.Combine(game, "BepInEx", "ModKit", UnityExplorerInstaller.ManifestFileName)));   // UnityExplorer's record untouched
        Assert.Equal("new:UniTweak/UniTweak.dll", File.ReadAllText(Path.Combine(game, "BepInEx", "plugins", "UniTweak", "UniTweak.dll")));

        // The config file BepInEx writes at runtime is not ours and must survive.
        Directory.CreateDirectory(Path.Combine(game, "BepInEx", "config"));
        File.WriteAllText(Path.Combine(game, "BepInEx", "config", UniTweakSource.ConfigFileName), "cfg");
        Assert.Equal(3, inst.Uninstall(game));
        Assert.Equal("cfg", File.ReadAllText(Path.Combine(game, "BepInEx", "config", UniTweakSource.ConfigFileName)));
        File.Delete(Path.Combine(game, "BepInEx", "config", UniTweakSource.ConfigFileName));
        Directory.Delete(Path.Combine(game, "BepInEx", "config"));
        Assert.Equal(before, Snapshot(game));
        Assert.Equal(-1, inst.Uninstall(game));
    }

    [Fact]
    public void Install_BacksUpManualCopy_AndRestoresItOnUninstall()
    {
        var game = MakeGame();
        var dir = Path.Combine(game, "BepInEx", "plugins", "UniTweak");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "UniTweak.dll"), "manual");
        var before = Snapshot(game);
        var inst = Installer();
        using (var plan = inst.Plan(MakeZip("ut.zip", "UniTweak/UniTweak.dll"), game))
        {
            Assert.Single(plan.ForeignOverwrites);
            inst.Install(plan, game, "v1.0.0", "a.zip", "r");
        }
        Assert.Equal("new:UniTweak/UniTweak.dll", File.ReadAllText(Path.Combine(dir, "UniTweak.dll")));
        inst.Uninstall(game);
        Assert.Equal(before, Snapshot(game));
        Assert.Equal("manual", File.ReadAllText(Path.Combine(dir, "UniTweak.dll")));
    }

    [Fact]
    public void UniTweakAndUnityExplorer_HaveIndependentManifests()
    {
        var game = MakeGame();
        var ue = new UnityExplorerInstaller();
        var ut = Installer();
        using (var plan = ue.Plan(MakeZip("ue.zip", "plugins/sinai-dev-UnityExplorer/UnityExplorer.BIE5.Mono.dll"), game)) ue.Install(plan, game, "v4.13.6", "a", "r");
        using (var plan = ut.Plan(MakeZip("ut.zip", "UniTweak/UniTweak.dll"), game)) ut.Install(plan, game, "v1.0.0", "b", "r");

        Assert.Equal("v4.13.6", ue.ReadManifest(game)!.Tag);
        Assert.Equal("v1.0.0", ut.ReadManifest(game)!.Tag);
        Assert.Equal(1, ut.Uninstall(game));
        Assert.Equal("v4.13.6", ue.ReadManifest(game)!.Tag);
        Assert.True(File.Exists(Path.Combine(game, "BepInEx", "plugins", "sinai-dev-UnityExplorer", "UnityExplorer.BIE5.Mono.dll")));
        Assert.Equal(1, ue.Uninstall(game));
    }

    [Fact]
    public void Plan_RejectsZipWithoutDll_WithPackageName()
    {
        var game = MakeGame();
        var ex = Assert.Throws<InvalidDataException>(() => Installer().Plan(MakeZip("nodll.zip", "UniTweak/INSTALL.txt"), game).Dispose());
        Assert.Contains("UniTweak", ex.Message);
    }

    // ======================= Detector / settings =======================

    [Fact]
    public void Detector_FindsManualCopy_AndHonorsExclude()
    {
        var game = MakeGame();
        var dir = Path.Combine(game, "BepInEx", "plugins", "SomeFolder");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "UniTweak.dll"), "not a real assembly");
        var found = UniTweakDetector.Find(game).Single();
        Assert.Equal(Path.Combine("BepInEx", "plugins", "SomeFolder"), found.FolderRelative);
        Assert.Contains("UniTweak", found.Describe());
        Assert.Empty(UniTweakDetector.Find(game, new[] { "BepInEx/plugins/SomeFolder/UniTweak.dll" }));
        Assert.Empty(UniTweakDetector.Find(P("NoBepInEx")));
    }

    [Fact]
    public void Settings_DefaultsAndBlankFallback()
    {
        var s = new AppSettings();
        Assert.Equal(new DumperSource("crmbz0r", "UniTweak", "UniTweak-*.zip"), s.GetUniTweakSource());
        s.UniTweakRepoOwner = " "; s.UniTweakRepoName = ""; s.UniTweakAssetPattern = " ";
        Assert.Equal(UniTweakSource.Default, s.GetUniTweakSource());
        s.UniTweakRepoOwner = " fork "; s.UniTweakRepoName = "UniTweak2";
        Assert.Equal("fork/UniTweak2", s.GetUniTweakSource().Display);
    }
}
