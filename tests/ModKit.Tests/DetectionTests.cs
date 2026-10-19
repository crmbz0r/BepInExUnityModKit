using System.IO.Compression;
using System.Text;
using ModKit.Core;
using Xunit;

namespace ModKit.Tests;

/// <summary>Builds fake game folders on disk and checks detection results.</summary>
public sealed class DetectionTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "modkit_test_" + Guid.NewGuid().ToString("N"));
    public DetectionTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    string P(params string[] parts) => Path.Combine(new[] { _root }.Concat(parts).ToArray());
    void Touch(string path, byte[]? content = null) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllBytes(path, content ?? new byte[] { 0 }); }

    /// <summary>Minimal PE: MZ header, e_lfanew -> "PE\0\0" + machine.</summary>
    static byte[] FakePe(ushort machine)
    {
        var b = new byte[0x100];
        b[0] = (byte)'M'; b[1] = (byte)'Z';
        BitConverter.GetBytes(0x80).CopyTo(b, 0x3C);
        Encoding.ASCII.GetBytes("PE\0\0").CopyTo(b, 0x80);
        BitConverter.GetBytes(machine).CopyTo(b, 0x84);
        return b;
    }

    static byte[] FakeGlobalGameManagers(string version)
    {
        var b = new byte[64];
        Encoding.ASCII.GetBytes(version + "\0").CopyTo(b, 0x14);
        return b;
    }

    [Fact]
    public void DetectsIl2CppX64WithUnityVersion()
    {
        Touch(P("MyGame.exe"), FakePe(0x8664));
        Touch(P("GameAssembly.dll"));
        Touch(P("MyGame_Data", "il2cpp_data", "Metadata", "global-metadata.dat"));
        Touch(P("MyGame_Data", "globalgamemanagers"), FakeGlobalGameManagers("2022.3.21f1"));
        var info = GameInspector.Inspect(_root);
        Assert.Equal(ScriptingBackend.IL2CPP, info.Backend);
        Assert.Equal(Architecture.X64, info.Architecture);
        Assert.Equal("2022.3.21f1", info.UnityVersion);
        Assert.Equal("globalgamemanagers", info.UnityVersionSource);
        Assert.False(info.BepInEx.Installed);
    }

    [Fact]
    public void DetectsMonoX86()
    {
        Touch(P("Old.exe"), FakePe(0x014C));
        Touch(P("Old_Data", "Managed", "Assembly-CSharp.dll"));
        var info = GameInspector.Inspect(_root);
        Assert.Equal(ScriptingBackend.Mono, info.Backend);
        Assert.Equal(Architecture.X86, info.Architecture);
    }

    [Fact]
    public void ReadsVersionFromUnityFsBundle()
    {
        var b = Encoding.ASCII.GetBytes("UnityFS\0\0\0\0\u00085.x.x\02021.3.5f1\0");
        Touch(P("G.exe"), FakePe(0x8664));
        Touch(P("G_Data", "data.unity3d"), b);
        Assert.Equal("2021.3.5f1", GameInspector.Inspect(_root).UnityVersion);
    }

    [Fact]
    public void FallsBackToBinaryScanOfUnityPlayer()
    {
        var pe = FakePe(0x8664).Concat(Encoding.ASCII.GetBytes("xx6000.0.23f1\0yy6000.0.23f1\0")).ToArray();
        Touch(P("G.exe"), FakePe(0x8664));
        Touch(P("UnityPlayer.dll"), pe);
        Directory.CreateDirectory(P("G_Data"));
        var info = GameInspector.Inspect(_root);
        Assert.Equal("6000.0.23f1", info.UnityVersion);
    }

    [Fact]
    public void UnknownBackendForEmptyFolder()
    {
        var info = GameInspector.Inspect(_root);
        Assert.Equal(ScriptingBackend.Unknown, info.Backend);
        Assert.NotEmpty(info.Notes);
    }

    [Fact]
    public void MissingFolderThrows() =>
        Assert.Throws<DirectoryNotFoundException>(() => GameInspector.Inspect(P("does-not-exist")));

    [Fact]
    public void DetectsBepInEx5And6()
    {
        Touch(P("BepInEx", "core", "BepInEx.dll"));
        Touch(P("winhttp.dll"));
        var b5 = GameInspector.DetectBepInEx(_root);
        Assert.True(b5.Installed); Assert.Equal(5, b5.Major); Assert.True(b5.HasDoorstop);

        File.Delete(P("BepInEx", "core", "BepInEx.dll"));
        Touch(P("BepInEx", "core", "BepInEx.Core.dll"));
        Touch(P("BepInEx", "core", "BepInEx.Unity.IL2CPP.dll"));
        var b6 = GameInspector.DetectBepInEx(_root);
        Assert.Equal(6, b6.Major); Assert.Equal("IL2CPP", b6.Flavor);
    }

    [Fact]
    public void PeHelperRejectsGarbage()
    {
        Touch(P("x.bin"), new byte[] { 1, 2, 3 });
        Assert.Equal(Architecture.Unknown, PeHelper.GetArchitecture(P("x.bin")));
        Assert.Equal(Architecture.Arm64, PeHelper.GetArchitecture(WriteTemp(FakePe(0xAA64))));
    }

    string WriteTemp(byte[] b) { var f = P(Guid.NewGuid() + ".dll"); Touch(f, b); return f; }

    [Fact]
    public void PicksNewestBleedingEdgeBuild()
    {
        const string html = """
            <a href="/projects/bepinex_be/787/BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.787%2B7cb1246.zip">a</a>
            <a href="/projects/bepinex_be/788/BepInEx-Unity.Mono-win-x64-6.0.0-be.788%2B5b766a3.zip">b</a>
            <a href="/projects/bepinex_be/788/BepInEx-Unity.IL2CPP-win-x86-6.0.0-be.788%2B5b766a3.zip">c</a>
            <a href="/projects/bepinex_be/788/BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.788%2B5b766a3.zip">d</a>
            <a href="/projects/bepinex_be/788/BepInEx-Unity.IL2CPP-linux-x64-6.0.0-be.788%2B5b766a3.zip">e</a>
            """;
        var p = BepInExDownloader.PickBleedingEdge(html, Architecture.X64)!;
        Assert.Equal("BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.788+5b766a3.zip", p.FileName);
        Assert.StartsWith("https://builds.bepinex.dev/projects/bepinex_be/788/", p.Url);
        Assert.Equal("6.0.0-be.788+5b766a3", p.Version);
        Assert.Contains("x86", BepInExDownloader.PickBleedingEdge(html, Architecture.X86)!.FileName);
    }

    [Fact]
    public void PicksStable5FromGitHubJson()
    {
        const string json = """
            [ {"tag_name":"v6.0.0-pre.2","prerelease":true,"assets":[{"name":"BepInEx-Unity.Mono-win-x64-6.0.0-pre.2.zip","browser_download_url":"u1"}]},
              {"tag_name":"v5.4.23.5","prerelease":false,"assets":[
                 {"name":"BepInEx_Patcher_5.4.23.5.zip","browser_download_url":"p"},
                 {"name":"BepInEx_linux_x64_5.4.23.5.zip","browser_download_url":"l"},
                 {"name":"BepInEx_win_x86_5.4.23.5.zip","browser_download_url":"w86"},
                 {"name":"BepInEx_win_x64_5.4.23.5.zip","browser_download_url":"w64"}]} ]
            """;
        var p = BepInExDownloader.PickStableFromApiJson(json, Architecture.X64)!;
        Assert.Equal("w64", p.Url);
        Assert.Equal("5.4.23.5", p.Version);
        Assert.Equal("w86", BepInExDownloader.PickStableFromApiJson(json, Architecture.X86)!.Url);
    }

    [Fact]
    public void InstallAndUninstallOnlyTouchOwnFiles()
    {
        var zipPath = P("pkg.zip");
        using (var z = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            foreach (var n in new[] { "winhttp.dll", "doorstop_config.ini", "BepInEx/core/BepInEx.dll" })
                using (var w = new StreamWriter(z.CreateEntry(n).Open())) w.Write("new:" + n);
        }
        var game = P("game"); Directory.CreateDirectory(game);
        File.WriteAllText(Path.Combine(game, "doorstop_config.ini"), "user-original");
        Touch(Path.Combine(game, "user.txt"));

        var (total, over) = BepInExInstaller.Preview(zipPath, game);
        Assert.Equal(3, total); Assert.Single(over);

        BepInExInstaller.Install(zipPath, game);
        Assert.True(File.Exists(Path.Combine(game, "BepInEx", "core", "BepInEx.dll")));
        // user plugin added after install must survive uninstall
        Touch(Path.Combine(game, "BepInEx", "plugins", "Mine.dll"));

        BepInExInstaller.Uninstall(game);
        Assert.False(File.Exists(Path.Combine(game, "winhttp.dll")));
        Assert.False(Directory.Exists(Path.Combine(game, "BepInEx", "core")));
        Assert.True(File.Exists(Path.Combine(game, "BepInEx", "plugins", "Mine.dll")));
        Assert.Equal("user-original", File.ReadAllText(Path.Combine(game, "doorstop_config.ini")));
        Assert.True(File.Exists(Path.Combine(game, "user.txt")));
        Assert.False(BepInExInstaller.HasManifest(game));
    }

    string MakeBepInExZip(string name)
    {
        var zipPath = P(name);
        using var z = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        foreach (var n in new[] { "winhttp.dll", "BepInEx/core/BepInEx.dll" })
            using (var w = new StreamWriter(z.CreateEntry(n).Open())) w.Write("new:" + n);
        return zipPath;
    }

    [Fact]
    public void FreshInstall_CreatesStandardFolders_AndUninstallRemovesThemWhenEmpty()
    {
        var game = P("fresh"); Directory.CreateDirectory(game);
        var log = new List<string>();
        var m = BepInExInstaller.Install(MakeBepInExZip("fresh.zip"), game, log.Add);

        foreach (var f in new[] { "config", "patchers", "plugins" })
            Assert.True(Directory.Exists(Path.Combine(game, "BepInEx", f)), f);
        Assert.Equal(3, m.CreatedDirectories.Count);
        Assert.Contains(log, l => l.Contains("create folder"));

        BepInExInstaller.Uninstall(game);
        Assert.False(Directory.Exists(Path.Combine(game, "BepInEx")));   // everything we created is gone again
        Assert.Empty(Directory.GetFileSystemEntries(game));
    }

    [Fact]
    public void Install_KeepsExistingFolders_AndUninstallKeepsNonEmptyOnes()
    {
        var game = P("existing");
        Directory.CreateDirectory(Path.Combine(game, "bepinex", "Plugins"));       // other casing, already there
        var m = BepInExInstaller.Install(MakeBepInExZip("e.zip"), game);

        Assert.DoesNotContain(m.CreatedDirectories, d => d.EndsWith("plugins", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(2, m.CreatedDirectories.Count);                                // config + patchers only
        Touch(Path.Combine(game, "BepInEx", "config", "mod.cfg"));                  // runtime file inside a folder we created

        BepInExInstaller.Uninstall(game);
        Assert.True(File.Exists(Path.Combine(game, "BepInEx", "config", "mod.cfg")));
        Assert.True(Directory.Exists(Path.Combine(game, "bepinex", "Plugins")));   // not ours: untouched
        Assert.False(Directory.Exists(Path.Combine(game, "BepInEx", "patchers")));
    }

    [Fact]
    public void SettingsRoundTrip()
    {
        var s = new AppSettings { LastGameFolder = "C:\\G" };
        for (int i = 0; i < 15; i++) s.AddRecentDump($"f{i}.cs");
        s.AddRecentDump("f3.cs");
        var path = P("s.json"); s.Save(path);
        var l = AppSettings.Load(path);
        Assert.Equal(10, l.RecentDumps.Count);
        Assert.Equal("f3.cs", l.RecentDumps[0]);
        Assert.Equal("C:\\G", l.LastGameFolder);
    }
}
