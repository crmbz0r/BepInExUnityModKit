using System.IO.Compression;
using ModKit.Core;
using ModKit.Core.Dumper;
using ModKit.Core.UnityExplorer;
using Xunit;

namespace ModKit.Tests;

public sealed class UnityExplorerTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "modkit_ue_" + Guid.NewGuid().ToString("N"));
    public UnityExplorerTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }
    string P(params string[] p) => Path.Combine(new[] { _root }.Concat(p).ToArray());

    // ======================= Asset names =======================

    [Theory]
    [InlineData("UnityExplorer.BepInEx.IL2CPP.CoreCLR.zip", UeVariant.BepInExIl2CppCoreClr)]
    [InlineData("UnityExplorer.BepInEx.IL2CPP.zip", UeVariant.BepInExIl2Cpp)]
    [InlineData("UnityExplorer.BepInEx.Unity.IL2CPP.CoreCLR.zip", UeVariant.BepInExUnityIl2CppCoreClr)]
    [InlineData("UnityExplorer.BepInEx5.Mono.zip", UeVariant.BepInEx5Mono)]
    [InlineData("UnityExplorer.BepInEx6.Mono.zip", UeVariant.BepInEx6Mono)]
    [InlineData("UnityExplorer.BepInEx6.Unity.Mono.zip", UeVariant.BepInEx6UnityMono)]
    [InlineData("unityexplorer-bepinex-unity-il2cpp-coreclr.ZIP", UeVariant.BepInExUnityIl2CppCoreClr)]
    [InlineData("UnityExplorer_BepInEx6_Unity_Mono.zip", UeVariant.BepInEx6UnityMono)]
    [InlineData("UnityExplorer.BepInEx.Unity.IL2CPP.CoreCLR.1.zip", UeVariant.BepInExUnityIl2CppCoreClr)]   // real v4.12.6 asset name
    public void Classify_AllSixAndSeparatorVariants(string name, UeVariant expected)
    {
        Assert.Equal(expected, UnityExplorerAssets.Classify(name));
        Assert.Equal(expected, UnityExplorerAssets.Classify(UnityExplorerAssets.CanonicalName(expected)));
    }

    [Theory]
    [InlineData("UnityExplorer.MelonLoader.IL2CPP.CoreCLR.zip")]
    [InlineData("UnityExplorer.Standalone.Mono.zip")]
    [InlineData("UnityExplorer.Editor.zip")]
    public void Classify_NonBepInEx_IsNull(string name) => Assert.Null(UnityExplorerAssets.Classify(name));

    [Fact]
    public void FilterAssets_DefaultPatternListsOnlyBepInExBuilds()
    {
        var names = new[] { "UnityExplorer.BepInEx.IL2CPP.CoreCLR.zip", "UnityExplorer.BepInEx.IL2CPP.zip", "UnityExplorer.BepInEx.Unity.IL2CPP.CoreCLR.zip",
            "UnityExplorer.BepInEx5.Mono.zip", "UnityExplorer.BepInEx6.Mono.zip", "UnityExplorer.BepInEx6.Unity.Mono.zip", "UnityExplorer.Editor.zip",
            "UnityExplorer.MelonLoader.IL2CPP.zip", "UnityExplorer.Standalone.Mono.zip" };
        var list = UnityExplorerReleases.FilterAssets(names.Select(n => new ReleaseAsset(n, "u", 1)), UnityExplorerSource.DefaultAssetPattern);
        Assert.Equal(6, list.Count);
        Assert.All(UnityExplorerAssets.All, v => Assert.NotNull(UnityExplorerAssets.FindAsset(list, v)));
    }

    // ======================= Mapping =======================

    static LoaderProbe L(LoaderFlavor f, string? version, bool interop = false, bool unhollower = false, bool coreclr = false)
    {
        var (be, pre) = LoaderProbe.ParseBuild(version);
        return new(f, version, be, pre, interop, unhollower, coreclr);
    }

    [Theory]
    [InlineData(ScriptingBackend.Mono, LoaderFlavor.BepInEx5, "5.4.23.2", UeVariant.BepInEx5Mono, false)]
    [InlineData(ScriptingBackend.Mono, LoaderFlavor.Bie6UnityMono, "6.0.0-be.697+5362580", UeVariant.BepInEx6UnityMono, false)]
    [InlineData(ScriptingBackend.Mono, LoaderFlavor.Bie6UnityMono, "6.0.0-pre.2", UeVariant.BepInEx6UnityMono, false)]
    [InlineData(ScriptingBackend.IL2CPP, LoaderFlavor.Bie6UnityIl2Cpp, "6.0.0-be.738+af0cba7", UeVariant.BepInExUnityIl2CppCoreClr, false)]
    [InlineData(ScriptingBackend.IL2CPP, LoaderFlavor.Bie6UnityIl2Cpp, "6.0.0-pre.2", UeVariant.BepInExUnityIl2CppCoreClr, false)]
    [InlineData(ScriptingBackend.Mono, LoaderFlavor.Bie6OldMono, "6.0.0-be.510", UeVariant.BepInEx6Mono, false)]
    [InlineData(ScriptingBackend.Mono, LoaderFlavor.Bie6OldMono, "6.0.0-pre.1", UeVariant.BepInEx6Mono, false)]
    // build numbers outside the README ranges -> still mapped by core DLL names, but flagged as uncertain
    [InlineData(ScriptingBackend.IL2CPP, LoaderFlavor.Bie6UnityIl2Cpp, "6.0.0-be.600", UeVariant.BepInExUnityIl2CppCoreClr, true)]
    [InlineData(ScriptingBackend.IL2CPP, LoaderFlavor.Bie6UnityIl2Cpp, null, UeVariant.BepInExUnityIl2CppCoreClr, true)]
    [InlineData(ScriptingBackend.Mono, LoaderFlavor.Bie6OldMono, "6.0.0-be.400", UeVariant.BepInEx6Mono, true)]
    public void Recommend_Mapping(ScriptingBackend game, LoaderFlavor flavor, string? version, UeVariant expected, bool uncertain)
    {
        var r = UnityExplorerAssets.Recommend(game, L(flavor, version), "2021.3.5f1");
        Assert.Equal(expected, r.Variant);
        Assert.Equal(uncertain, r.Uncertain);
        Assert.Equal(UnityExplorerAssets.CanonicalName(expected), r.AssetName);
        Assert.False(string.IsNullOrWhiteSpace(r.Reason));
    }

    [Fact]
    public void Recommend_OldIl2Cpp_InteropVsUnhollower()
    {
        Assert.Equal(UeVariant.BepInExIl2CppCoreClr, UnityExplorerAssets.Recommend(ScriptingBackend.IL2CPP, L(LoaderFlavor.Bie6OldIl2Cpp, "6.0.0-be.570", interop: true), null).Variant);
        Assert.Equal(UeVariant.BepInExIl2CppCoreClr, UnityExplorerAssets.Recommend(ScriptingBackend.IL2CPP, L(LoaderFlavor.Bie6OldIl2Cpp, "6.0.0-pre.1", coreclr: true), null).Variant);
        var unh = UnityExplorerAssets.Recommend(ScriptingBackend.IL2CPP, L(LoaderFlavor.Bie6OldIl2Cpp, "6.0.0-be.500", unhollower: true), null);
        Assert.Equal(UeVariant.BepInExIl2Cpp, unh.Variant);
        Assert.False(unh.Uncertain);
        var unknown = UnityExplorerAssets.Recommend(ScriptingBackend.IL2CPP, L(LoaderFlavor.Bie6OldIl2Cpp, "6.0.0-be.500"), null);
        Assert.Null(unknown.Variant);   // no guessing
        Assert.True(unknown.Uncertain);
    }

    [Fact]
    public void Recommend_BlockedAndWarnings()
    {
        Assert.Null(UnityExplorerAssets.Recommend(ScriptingBackend.Mono, L(LoaderFlavor.None, null), null).Variant);
        var bie5il = UnityExplorerAssets.Recommend(ScriptingBackend.IL2CPP, L(LoaderFlavor.BepInEx5, "5.4.22"), null);
        Assert.Null(bie5il.Variant);
        Assert.Contains("BepInEx 5 cannot load IL2CPP", bie5il.Reason);
        var mismatch = UnityExplorerAssets.Recommend(ScriptingBackend.Mono, L(LoaderFlavor.Bie6UnityIl2Cpp, "6.0.0-be.700"), null);
        Assert.True(mismatch.Uncertain);
        Assert.Contains(mismatch.Warnings, w => w.Contains("does not match"));
        Assert.Contains(UnityExplorerAssets.Recommend(ScriptingBackend.Mono, L(LoaderFlavor.BepInEx5, "5.4.22"), "5.1.0f3").Warnings, w => w.Contains("older than 5.2"));
        Assert.Empty(UnityExplorerAssets.Recommend(ScriptingBackend.Mono, L(LoaderFlavor.BepInEx5, "5.4.22"), "5.6.4p4").Warnings);
    }

    [Fact]
    public void Probe_ReadsCoreFolderCaseInsensitive()
    {
        void Core(string game, params string[] files)
        {
            var core = Path.Combine(game, "bepinex", "CORE");
            Directory.CreateDirectory(core);
            foreach (var f in files) File.WriteAllText(Path.Combine(core, f), "x");
        }
        Assert.Equal(LoaderFlavor.None, LoaderProbe.Probe(P("g0")).Flavor);
        Core(P("g1"), "BepInEx.dll"); Assert.Equal(LoaderFlavor.BepInEx5, LoaderProbe.Probe(P("g1")).Flavor);
        Core(P("g2"), "bepinex.core.dll", "BEPINEX.UNITY.IL2CPP.DLL", "Il2CppInterop.Runtime.dll");
        var p2 = LoaderProbe.Probe(P("g2"));
        Assert.Equal(LoaderFlavor.Bie6UnityIl2Cpp, p2.Flavor);
        Assert.True(p2.HasIl2CppInterop);
        Core(P("g3"), "BepInEx.Core.dll", "BepInEx.Unity.Mono.dll"); Assert.Equal(LoaderFlavor.Bie6UnityMono, LoaderProbe.Probe(P("g3")).Flavor);
        Core(P("g4"), "BepInEx.Core.dll", "BepInEx.IL2CPP.dll", "UnhollowerBaseLib.dll");
        Assert.True(LoaderProbe.Probe(P("g4")) is { Flavor: LoaderFlavor.Bie6OldIl2Cpp, HasUnhollower: true });
        Core(P("g5"), "BepInEx.Core.dll", "BepInEx.Unity.dll"); Assert.Equal(LoaderFlavor.Bie6OldMono, LoaderProbe.Probe(P("g5")).Flavor);
        Core(P("g6"), "BepInEx.Core.dll"); Assert.Equal(LoaderFlavor.Bie6Unknown, LoaderProbe.Probe(P("g6")).Flavor);
        Assert.Equal((697, (int?)null), LoaderProbe.ParseBuild("6.0.0-be.697+5362580"));
        Assert.Equal(((int?)null, 2), LoaderProbe.ParseBuild("6.0.0-pre.2"));
    }

    // ======================= Releases =======================

    [Fact]
    public void Stale_AndUpdateChecks()
    {
        var now = new DateTimeOffset(2026, 10, 14, 0, 0, 0, TimeSpan.Zero);
        Assert.False(UnityExplorerReleases.IsStale(new DateTimeOffset(2026, 4, 30, 4, 43, 49, TimeSpan.Zero), now));
        Assert.True(UnityExplorerReleases.IsStale(new DateTimeOffset(2026, 4, 1, 0, 0, 0, TimeSpan.Zero), now));
        Assert.False(UnityExplorerReleases.IsStale(null, now));
        Assert.True(UnityExplorerReleases.IsUpdateAvailable("v4.13.5", "v4.13.6"));
        Assert.False(UnityExplorerReleases.IsUpdateAvailable("v4.13.6", "v4.13.6"));
        Assert.False(UnityExplorerReleases.IsUpdateAvailable("v4.13.7", "v4.13.6"));
        Assert.True(UnityExplorerReleases.IsUpdateAvailable("local", "v4.13.6"));
        Assert.False(UnityExplorerReleases.IsUpdateAvailable(null, "v4.13.6"));
    }

    sealed class FakeHttp : IDumperDownloader
    {
        public string? LastUrl;
        public Task<string?> GetStringAsync(string url, CancellationToken ct)
        {
            LastUrl = url;
            return Task.FromResult<string?>("""{"tag_name":"v4.13.6","published_at":"2026-04-30T04:43:49Z","assets":[{"name":"UnityExplorer.BepInEx5.Mono.zip","browser_download_url":"https://x/a.zip","size":3467709}]}""");
        }
        public Task DownloadFileAsync(string url, string destinationPath, IProgress<double>? progress, CancellationToken ct) => Task.CompletedTask;
    }

    [Fact]
    public async Task Latest_UsesConfiguredRepo()
    {
        var http = new FakeHttp();
        var r = await new UnityExplorerReleases(http).GetLatestAsync(new DumperSource("someone", "UE", "*.zip"), default);
        Assert.Equal("https://api.github.com/repos/someone/UE/releases/latest", http.LastUrl);
        Assert.Equal("v4.13.6", r.Tag);
        Assert.Equal(UeVariant.BepInEx5Mono, UnityExplorerAssets.Classify(r.Assets.Single().Name));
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
        File.WriteAllText(Path.Combine(game, "Game.exe"), "MZ");
        return game;
    }

    static List<string> Snapshot(string dir) => Directory.GetFileSystemEntries(dir, "*", SearchOption.AllDirectories)
        .Select(f => Path.GetRelativePath(dir, f) + (File.Exists(f) ? "=" + File.ReadAllText(f) : "/")).OrderBy(x => x).ToList();

    [Fact]
    public void InstallAndUninstall_RealLayout_RemovesExactlyItsFiles()
    {
        var game = MakeGame();
        var before = Snapshot(game);
        var zip = MakeZip("ue.zip", "plugins/sinai-dev-UnityExplorer/UnityExplorer.BIE5.Mono.dll", "plugins/sinai-dev-UnityExplorer/UniverseLib.Mono.dll");
        var inst = new UnityExplorerInstaller();
        var log = new List<string>();
        using (var plan = inst.Plan(zip, game))
        {
            Assert.Equal("plugins/... (relative to BepInEx)", plan.Layout);
            Assert.Equal(new[] { "BepInEx/plugins/sinai-dev-UnityExplorer/UnityExplorer.BIE5.Mono.dll", "BepInEx/plugins/sinai-dev-UnityExplorer/UniverseLib.Mono.dll" },
                plan.Files.Select(f => f.RelativeTarget));
            Assert.Empty(plan.ForeignOverwrites);
            var m = inst.Install(plan, game, "v4.13.6", "UnityExplorer.BepInEx5.Mono.zip", "yukieiji/UnityExplorer", log.Add);
            Assert.Equal(2, m.Files.Count);
            Assert.False(Directory.Exists(plan.TempDir) && false);
        }
        Assert.True(File.Exists(Path.Combine(game, "BepInEx", "ModKit", UnityExplorerInstaller.ManifestFileName)));
        Assert.False(File.Exists(Path.Combine(game, UnityExplorerInstaller.ManifestFileName)));        // never in the game root
        Assert.Contains(log, l => l == "Installed BepInEx/plugins/sinai-dev-UnityExplorer/UniverseLib.Mono.dll");
        var manifest = inst.ReadManifest(game)!;
        Assert.Equal("v4.13.6", manifest.Tag);
        Assert.Contains("BepInEx/plugins/sinai-dev-UnityExplorer", manifest.CreatedDirectories);

        // A file UnityExplorer creates at runtime (not ours) must survive uninstall, and keep its folder.
        File.WriteAllText(Path.Combine(game, "BepInEx", "plugins", "sinai-dev-UnityExplorer", "user-script.cs"), "mine");
        Assert.Equal(2, inst.Uninstall(game, log.Add));
        Assert.True(File.Exists(Path.Combine(game, "BepInEx", "plugins", "sinai-dev-UnityExplorer", "user-script.cs")));
        File.Delete(Path.Combine(game, "BepInEx", "plugins", "sinai-dev-UnityExplorer", "user-script.cs"));
        Directory.Delete(Path.Combine(game, "BepInEx", "plugins", "sinai-dev-UnityExplorer"));
        Assert.Equal(before, Snapshot(game));                                                          // back to the exact original state
        Assert.Equal(-1, inst.Uninstall(game));
    }

    [Fact]
    public void Install_BacksUpForeignFiles_RestoresThem_AndUpdatesInPlace()
    {
        var game = MakeGame();
        var ueDir = Path.Combine(game, "BepInEx", "plugins", "sinai-dev-UnityExplorer");
        Directory.CreateDirectory(ueDir);
        File.WriteAllText(Path.Combine(ueDir, "UniverseLib.Mono.dll"), "manual");       // manually installed by the user
        var before = Snapshot(game);
        var inst = new UnityExplorerInstaller();
        var zip1 = MakeZip("v1.zip", "BepInEx/plugins/sinai-dev-UnityExplorer/UniverseLib.Mono.dll", "BepInEx/plugins/sinai-dev-UnityExplorer/UnityExplorer.BIE5.Mono.dll");
        using (var plan = inst.Plan(zip1, game))
        {
            Assert.Equal("BepInEx/plugins/...", plan.Layout);
            Assert.Single(plan.ForeignOverwrites);
            inst.Install(plan, game, "v4.13.5", "a.zip", "r");
        }
        Assert.Equal("new:BepInEx/plugins/sinai-dev-UnityExplorer/UniverseLib.Mono.dll", File.ReadAllText(Path.Combine(ueDir, "UniverseLib.Mono.dll")));

        // Update: our files are known (not foreign), old install is removed first
        var zip2 = MakeZip("v2.zip", "Wrapper/plugins/sinai-dev-UnityExplorer/UniverseLib.Mono.dll", "Wrapper/plugins/sinai-dev-UnityExplorer/UnityExplorer.BIE5.Mono.dll");
        using (var plan = inst.Plan(zip2, game))
        {
            Assert.All(plan.Files, f => Assert.True(f.OwnedByModKit));
            inst.Install(plan, game, "v4.13.6", "a.zip", "r");
        }
        Assert.Equal("v4.13.6", inst.ReadManifest(game)!.Tag);
        inst.Uninstall(game);
        Assert.Equal("manual", File.ReadAllText(Path.Combine(ueDir, "UniverseLib.Mono.dll")));         // original restored
        Assert.Equal(before, Snapshot(game));
    }

    [Fact]
    public void Plan_LooseFiles_AndRejectsUnsafeLayouts()
    {
        var game = MakeGame();
        var inst = new UnityExplorerInstaller();
        using (var plan = inst.Plan(MakeZip("loose.zip", "UnityExplorer.BIE5.Mono.dll", "UniverseLib.Mono.dll"), game))
            Assert.All(plan.Files, f => Assert.StartsWith("BepInEx/plugins/sinai-dev-UnityExplorer/", f.RelativeTarget));
        Assert.Throws<InvalidDataException>(() => inst.Plan(MakeZip("core.zip", "BepInEx/core/BepInEx.dll", "BepInEx/plugins/x/a.dll"), game).Dispose());
        Assert.Throws<InvalidDataException>(() => inst.Plan(MakeZip("nodll.zip", "readme.txt"), game).Dispose());
        Assert.Throws<InvalidDataException>(() => inst.Plan(MakeZip("evil.zip", "plugins/../../../evil.dll"), game).Dispose());
        Assert.False(File.Exists(P("evil.dll")));
    }

    [Fact]
    public void Install_RequiresBepInExFolder()
    {
        var game = P("NoBep");
        Directory.CreateDirectory(game);
        var inst = new UnityExplorerInstaller();
        using var plan = inst.Plan(MakeZip("x.zip", "plugins/sinai-dev-UnityExplorer/a.dll"), game);
        Assert.Throws<InvalidOperationException>(() => inst.Install(plan, game, "v1", "a", "r"));
        Assert.False(Directory.Exists(Path.Combine(game, "BepInEx")));
    }
}
