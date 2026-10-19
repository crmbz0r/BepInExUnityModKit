using System.Buffers.Binary;
using System.IO.Compression;
using ModKit.Core;
using ModKit.Core.Dumper;
using Xunit;

namespace ModKit.Tests;

/// <summary>"Generate dump.cs" logic, tested with temp folders and fake downloader/process runner.</summary>
public sealed class DumperTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "modkit_dumper_" + Guid.NewGuid().ToString("N"));
    public DumperTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    string P(params string[] parts) => Path.Combine(new[] { _root }.Concat(parts).ToArray());
    static void Touch(string path, string content = "x") { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, content); }

    static byte[] Header(uint magic, int version)
    {
        var b = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(b, magic);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(4), version);
        return b;
    }

    string MakeIl2CppGame(string name, int metadataVersion = 31, bool lowerCase = false)
    {
        var dir = P("games", name);
        Touch(Path.Combine(dir, name + ".exe"));
        Touch(Path.Combine(dir, lowerCase ? "gameassembly.dll" : "GameAssembly.dll"));
        var md = lowerCase
            ? Path.Combine(dir, name.ToLowerInvariant() + "_data", "il2cpp_data", "metadata", "Global-Metadata.DAT")
            : Path.Combine(dir, name + "_Data", "il2cpp_data", "Metadata", "global-metadata.dat");
        Directory.CreateDirectory(Path.GetDirectoryName(md)!);
        File.WriteAllBytes(md, Header(MetadataHeader.Magic, metadataVersion).Concat(new byte[64]).ToArray());
        return dir;
    }

    // ---------------- Precheck ----------------

    [Fact]
    public void Precheck_Il2CppGame_Ok()
    {
        var r = Il2CppPrecheck.Check(MakeIl2CppGame("Game"));
        Assert.True(r.Ok, r.Message);
        Assert.EndsWith("GameAssembly.dll", r.GameAssemblyPath);
        Assert.EndsWith("global-metadata.dat", r.MetadataPath);
    }

    [Fact]
    public void Precheck_IsCaseInsensitive()
    {
        var r = Il2CppPrecheck.Check(MakeIl2CppGame("Lower", lowerCase: true));
        Assert.True(r.Ok, r.Message);
        Assert.NotNull(r.MetadataPath);
    }

    [Fact]
    public void Precheck_MonoGame_ExplainsNoDump()
    {
        var dir = P("games", "MonoGame");
        Touch(Path.Combine(dir, "MonoGame.exe"));
        Touch(Path.Combine(dir, "MonoGame_Data", "Managed", "Assembly-CSharp.dll"));
        var r = Il2CppPrecheck.Check(dir);
        Assert.False(r.Ok);
        Assert.True(r.LooksLikeMono);
        Assert.Contains("Mono games have no dump.cs", r.Message);
    }

    [Fact]
    public void Precheck_MissingMetadata_And_MissingFolder()
    {
        var dir = P("games", "NoMeta");
        Touch(Path.Combine(dir, "GameAssembly.dll"));
        Directory.CreateDirectory(Path.Combine(dir, "NoMeta_Data"));
        var r = Il2CppPrecheck.Check(dir);
        Assert.False(r.Ok);
        Assert.Contains("global-metadata.dat is missing", r.Message);
        Assert.False(Il2CppPrecheck.Check(P("does-not-exist")).Ok);
        Assert.False(Il2CppPrecheck.Check(null).Ok);
    }

    // ---------------- Metadata header + experimental threshold ----------------

    [Fact]
    public void MetadataHeader_ReadsVersionFromFake8ByteHeader()
    {
        var f = P("md.dat");
        File.WriteAllBytes(f, Header(0xFAB11BAF, 39));
        var r = MetadataHeader.Read(f);
        Assert.True(r.ValidMagic);
        Assert.Equal(39, r.Version);
    }

    [Fact]
    public void MetadataHeader_RejectsWrongMagicAndShortFile()
    {
        Assert.False(MetadataHeader.Parse(Header(0x12345678, 29)).ValidMagic);
        Assert.Contains("encrypted", MetadataHeader.Parse(Header(0x12345678, 29)).Error);
        Assert.False(MetadataHeader.Parse(new byte[] { 0xAF, 0x1B, 0xB1, 0xFA }).ValidMagic);
    }

    [Theory]
    [InlineData(29, "2021.3.5f1", false)]
    [InlineData(31, "2022.3.10f1", false)]
    [InlineData(34, null, false)]
    [InlineData(35, "2023.2.0f1", true)]
    [InlineData(39, null, true)]
    [InlineData(31, "6000.0.23f1", true)]
    [InlineData(null, "6000.1.0f1", true)]
    [InlineData(null, "6001.0.0a1", true)]
    [InlineData(null, null, false)]
    [InlineData(24, "garbage", false)]
    public void ExperimentalThreshold(int? md, string? unity, bool expected) =>
        Assert.Equal(expected, ExperimentalCheck.IsExperimental(md, unity));

    // ---------------- Output paths ----------------

    [Theory]
    [InlineData("My Game: Remastered?", "My Game_ Remastered_")]
    [InlineData("a/b\\c|d*e", "a_b_c_d_e")]
    [InlineData("  trailing dots... ", "trailing dots")]
    [InlineData("CON", "_CON")]
    [InlineData("nul.txt", "_nul.txt")]
    [InlineData("", "Unknown")]
    [InlineData("???", "Unknown")]
    [InlineData(null, "Unknown")]
    public void Sanitize_FolderNames(string? input, string expected) => Assert.Equal(expected, DumpPaths.Sanitize(input));

    [Fact]
    public void Sanitize_LimitsLength() => Assert.True(DumpPaths.Sanitize(new string('a', 300)).Length <= 80);

    [Fact]
    public void BuildOutputDir_LayoutAndUniqueness()
    {
        var dumps = P("Dumps");
        var t = new DateTime(2026, 10, 14, 9, 5, 0);
        var a = DumpPaths.BuildOutputDir(dumps, "Cool: Game", "6000.0.23f1", t);
        Assert.Equal(Path.Combine(dumps, "Cool_ Game", "6000.0.23f1_20261014-0905"), a);
        Directory.CreateDirectory(a);
        var b = DumpPaths.BuildOutputDir(dumps, "Cool: Game", "6000.0.23f1", t);
        Assert.Equal(a + "_2", b);
        Assert.EndsWith("UnknownUnity_20261014-0905", DumpPaths.BuildOutputDir(dumps, "X", null, t));
    }

    [Fact]
    public void ListDumps_NewestFirst_WithSize()
    {
        var dumps = P("Dumps");
        Touch(Path.Combine(dumps, "Game", "2022.3.1f1_20250101-1200", "dump.cs"), "abc");
        Touch(Path.Combine(dumps, "Game", "2022.3.1f1_20260301-0800", "dump.cs"), "abcdef");
        Touch(Path.Combine(dumps, "Game", "2022.3.1f1_20260301-0800", "DummyDll", "A.dll"), "1234");
        var list = DumpPaths.ListDumps(dumps, "game");   // case-insensitive game folder lookup
        Assert.Equal(2, list.Count);
        Assert.Equal(new DateTime(2026, 3, 1, 8, 0, 0), list[0].Created);
        Assert.Equal(10, list[0].SizeBytes);
        Assert.NotNull(list[0].DumpCsPath);
        Assert.Empty(DumpPaths.ListDumps(dumps, "Other"));
    }

    [Fact]
    public void IsSameOrInside_DetectsGameFolder()
    {
        Assert.True(DumpPaths.IsSameOrInside(P("Game", "Dumps", "x"), P("game")));
        Assert.False(DumpPaths.IsSameOrInside(P("GameOther"), P("Game")));
    }

    // ---------------- Command line + config ----------------

    [Fact]
    public void Command_ArgumentOrderAndWorkingDir()
    {
        var exe = P("Tools", "Il2CppDumper", "Il2CppDumper.exe");
        var spec = DumperCommand.Build(exe, P("My Game", "GameAssembly.dll"), P("My Game", "m.dat"), P("Dumps", "out") + Path.DirectorySeparatorChar);
        Assert.Equal(exe, spec.FileName);
        Assert.Equal(new[] { P("My Game", "GameAssembly.dll"), P("My Game", "m.dat"), P("Dumps", "out") }, spec.Arguments);
        Assert.Equal(P("Tools", "Il2CppDumper"), spec.WorkingDirectory);
        Assert.Contains($"\"{P("My Game", "GameAssembly.dll")}\"", DumperCommand.ToDisplayString(spec));
        Assert.Throws<ArgumentException>(() => DumperCommand.Build("Il2CppDumper.exe", "a", "b", "c"));
    }

    [Fact]
    public void Config_DisablesRequireAnyKey_KeepsOtherOptions()
    {
        var dir = P("tool");
        Touch(Path.Combine(dir, "config.json"), "{\n  \"DumpMethod\": true,\n  \"RequireAnyKey\": true,\n  \"ForceVersion\": 16\n}");
        Assert.True(DumperConfig.EnsureNonInteractive(dir));
        Assert.False(DumperConfig.ReadRequireAnyKey(dir));
        var text = File.ReadAllText(Path.Combine(dir, "config.json"));
        Assert.Contains("\"DumpMethod\": true", text);
        Assert.Contains("\"ForceVersion\": 16", text);
        Assert.False(DumperConfig.EnsureNonInteractive(dir));   // already non-interactive -> unchanged
    }

    [Fact]
    public void Config_CreatedWhenMissing()
    {
        var dir = P("tool2");
        Directory.CreateDirectory(dir);
        Assert.True(DumperConfig.EnsureNonInteractive(dir));
        Assert.False(DumperConfig.ReadRequireAnyKey(dir));
    }

    // ---------------- Asset matching ----------------

    [Fact]
    public void AssetPattern_CaseInsensitiveWildcards()
    {
        const string pat = DumperSource.DefaultAssetPattern;
        Assert.True(AssetMatcher.Matches("Il2CppDumper-win-x64-net8-v39.1.zip", pat));
        Assert.True(AssetMatcher.Matches("IL2CPPDUMPER-WIN-X64-NET8-V39.ZIP", pat));
        Assert.False(AssetMatcher.Matches("Il2CppDumper-linux-x64-net8-v39.1.zip", pat));
        Assert.False(AssetMatcher.Matches("Il2CppDumper-win-x64-net8-v39.1.zip.sha256", pat));
        Assert.True(AssetMatcher.Matches("Il2CppDumper-net6-win-v6.7.46.zip", "Il2CppDumper-net?-win-v*.zip"));
    }

    [Fact]
    public void AssetPattern_PicksHighestNetVersion()
    {
        var names = new[]
        {
            "Il2CppDumper-win-x64-net6-v39.1.zip", "Il2CppDumper-win-x64-net10-v39.1.zip",
            "Il2CppDumper-win-x64-net8-v39.1.zip", "source.zip"
        };
        Assert.Equal("Il2CppDumper-win-x64-net10-v39.1.zip", AssetMatcher.PickBest(names, DumperSource.DefaultAssetPattern));
        Assert.Equal("a-net8-1.zip", AssetMatcher.PickBest(new[] { "a-net8-1.zip", "a-net8-2.zip" }, "a-net*.zip")); // tie -> first
        Assert.Null(AssetMatcher.PickBest(new[] { "x.zip" }, DumperSource.DefaultAssetPattern));
    }

    // ---------------- Runtime check ----------------

    [Fact]
    public void Runtime_FrameworkDependent_FromRuntimeConfig()
    {
        var dir = P("fd");
        Touch(Path.Combine(dir, "Il2CppDumper.exe"));
        Touch(Path.Combine(dir, "Il2CppDumper.runtimeconfig.json"),
            "{ \"runtimeOptions\": { \"tfm\": \"net8.0\", \"framework\": { \"name\": \"Microsoft.NETCore.App\", \"version\": \"8.0.0\" } } }");
        var info = DumperRuntime.Analyze(Path.Combine(dir, "Il2CppDumper.exe"));
        Assert.Equal(DumperRuntimeKind.FrameworkDependent, info.Kind);
        Assert.Equal("Microsoft.NETCore.App", info.FrameworkName);
        Assert.Equal("8.0.0", info.FrameworkVersion);
    }

    [Fact]
    public void Runtime_SelfContained_ByHostFiles_Or_IncludedFrameworks()
    {
        var a = P("sc1");
        Touch(Path.Combine(a, "Il2CppDumper.exe"));
        Touch(Path.Combine(a, "HostFxr.dll"));
        Assert.Equal(DumperRuntimeKind.SelfContained, DumperRuntime.Analyze(Path.Combine(a, "Il2CppDumper.exe")).Kind);

        var b = P("sc2");
        Touch(Path.Combine(b, "Il2CppDumper.exe"));
        Touch(Path.Combine(b, "il2cppdumper.RuntimeConfig.json"),
            "{ \"runtimeOptions\": { \"includedFrameworks\": [ { \"name\": \"Microsoft.NETCore.App\", \"version\": \"8.0.10\" } ] } }");
        Assert.Equal(DumperRuntimeKind.SelfContained, DumperRuntime.Analyze(Path.Combine(b, "Il2CppDumper.exe")).Kind);

        var c = P("unknown");
        Touch(Path.Combine(c, "Il2CppDumper.exe"));
        Assert.Equal(DumperRuntimeKind.Unknown, DumperRuntime.Analyze(Path.Combine(c, "Il2CppDumper.exe")).Kind);
    }

    [Fact]
    public void Runtime_ProbeSharedFolders_And_RollForward()
    {
        var dotnet = P("dotnet");
        Directory.CreateDirectory(Path.Combine(dotnet, "shared", "Microsoft.NETCore.App", "8.0.10"));
        Directory.CreateDirectory(Path.Combine(dotnet, "shared", "Microsoft.WindowsDesktop.App", "9.0.1"));
        var installed = DumperRuntime.FromSharedFolders(new[] { dotnet, P("missing") });
        Assert.True(DumperRuntime.Satisfies(installed, "Microsoft.NETCore.App", "8.0.0", null));
        Assert.False(DumperRuntime.Satisfies(installed, "Microsoft.NETCore.App", "9.0.0", null));

        var only9 = new[] { new InstalledRuntime("Microsoft.NETCore.App", "9.0.0") };
        Assert.False(DumperRuntime.Satisfies(only9, "Microsoft.NETCore.App", "8.0.0", null));      // default Minor: no major roll-forward
        Assert.True(DumperRuntime.Satisfies(only9, "Microsoft.NETCore.App", "8.0.0", "LatestMajor"));

        var parsed = DumperRuntime.ParseListRuntimes(
            "Microsoft.AspNetCore.App 8.0.10 [C:\\Program Files\\dotnet\\shared\\Microsoft.AspNetCore.App]\r\n"
            + "Microsoft.NETCore.App 8.0.10 [C:\\Program Files\\dotnet\\shared\\Microsoft.NETCore.App]\r\n");
        Assert.Equal(2, parsed.Count);
        Assert.True(DumperRuntime.Satisfies(parsed, "Microsoft.NETCore.App", "8.0.0", null));

        var roots = DumperRuntime.CandidateRoots(n => n == "ProgramFiles" ? P("PF") : null);
        Assert.Equal(new[] { Path.Combine(P("PF"), "dotnet") }, roots);
    }

    [Fact]
    public async Task Runtime_IsAvailable_FallsBackToListRuntimes()
    {
        var info = new DumperRuntimeInfo(DumperRuntimeKind.FrameworkDependent, "Microsoft.NETCore.App", "8.0.0", null, "");
        var runner = new FakeRunner { Lines = new[] { "Microsoft.NETCore.App 8.0.5 [/usr/share/dotnet/shared/Microsoft.NETCore.App]" } };
        Assert.True(await DumperRuntime.IsRuntimeAvailableAsync(info, new[] { P("none") }, runner, default));
        Assert.Equal("dotnet", runner.Spec!.FileName);
        Assert.Equal(new[] { "--list-runtimes" }, runner.Spec.Arguments);

        runner.Lines = new[] { "Microsoft.NETCore.App 6.0.30 [x]" };
        Assert.False(await DumperRuntime.IsRuntimeAvailableAsync(info, new[] { P("none") }, runner, default));
        runner.Behaviour = _ => new ProcessOutcome(null, false, false, "dotnet not found");
        Assert.False(await DumperRuntime.IsRuntimeAvailableAsync(info, new[] { P("none") }, runner, default));
        Assert.Contains("dotnet.microsoft.com/download/dotnet/8.0", DumperRuntime.MissingRuntimeHint(info));
        var sc = info with { Kind = DumperRuntimeKind.SelfContained };
        Assert.True(await DumperRuntime.IsRuntimeAvailableAsync(sc, Array.Empty<string>(), null, default));
    }

    // ---------------- Tool manager with fake downloader ----------------

    sealed class FakeDownloader : IDumperDownloader
    {
        public string? Json;
        public byte[] Zip = Array.Empty<byte>();
        public int Downloads;
        public Task<string?> GetStringAsync(string url, CancellationToken ct) => Task.FromResult(Json);
        public Task DownloadFileAsync(string url, string dest, IProgress<double>? progress, CancellationToken ct)
        {
            Downloads++;
            File.WriteAllBytes(dest, Zip);
            return Task.CompletedTask;
        }
    }

    static byte[] MakeZip(params (string Name, string Content)[] entries)
    {
        using var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true))
            foreach (var (n, c) in entries)
                using (var w = new StreamWriter(z.CreateEntry(n).Open())) w.Write(c);
        return ms.ToArray();
    }

    const string ReleaseJson = """
    { "tag_name": "v39.1", "name": "Unity 6000 fixes", "published_at": "2026-10-07T07:38:45Z",
      "assets": [
        { "name": "Il2CppDumper-win-x64-net6-v39.1.zip", "size": 100, "browser_download_url": "https://example.invalid/net6.zip" },
        { "name": "Il2CppDumper-win-x64-net8-v39.1.zip", "size": 200, "browser_download_url": "https://example.invalid/net8.zip" } ] }
    """;

    [Fact]
    public async Task ToolManager_CheckInstallAndUpdateState()
    {
        var fake = new FakeDownloader
        {
            Json = ReleaseJson,
            Zip = MakeZip(("Il2CppDumper/Il2CppDumper.exe", "MZ"), ("Il2CppDumper/config.json", "{ \"RequireAnyKey\": true }"))
        };
        var mgr = new DumperToolManager(P("Tools"), fake);
        Assert.Null(mgr.InstalledExePath());

        var check = await mgr.CheckLatestAsync(DumperSource.Default, default);
        Assert.True(check.UpdateAvailable);
        Assert.Equal("Il2CppDumper-win-x64-net8-v39.1.zip", check.Asset!.Name);

        var state = await mgr.InstallReleaseAsync(DumperSource.Default, check.Release!, check.Asset, null, _ => { }, default);
        Assert.Equal("v39.1", state.Tag);
        var exe = mgr.InstalledExePath();
        Assert.NotNull(exe);
        Assert.Equal(Path.Combine(mgr.ToolDir, "Il2CppDumper", "Il2CppDumper.exe"), exe);   // exe found in zip subfolder
        Assert.False(DumperConfig.ReadRequireAnyKey(Path.GetDirectoryName(exe)!));
        Assert.Equal("v39.1", mgr.LoadState()!.Tag);
        Assert.False((await mgr.CheckLatestAsync(DumperSource.Default, default)).UpdateAvailable);
        // No leftover staging/backup folders
        Assert.Equal(new[] { "Il2CppDumper" }, Directory.GetDirectories(P("Tools")).Select(Path.GetFileName));
        // Reinstall swaps cleanly
        await mgr.InstallReleaseAsync(DumperSource.Default, check.Release!, check.Asset, null, _ => { }, default);
        Assert.Single(Directory.GetDirectories(P("Tools")));
    }

    [Fact]
    public async Task ToolManager_BadZip_KeepsOldInstall_And_ForeignFolderIsKept()
    {
        var tools = P("Tools");
        // A folder ModKit did not create must never be deleted.
        Touch(Path.Combine(tools, "Il2CppDumper", "user-file.txt"));
        var fake = new FakeDownloader { Json = ReleaseJson, Zip = MakeZip(("readme.txt", "no exe here")) };
        var mgr = new DumperToolManager(tools, fake);
        var check = await mgr.CheckLatestAsync(DumperSource.Default, default);
        await Assert.ThrowsAsync<InvalidDataException>(() => mgr.InstallReleaseAsync(DumperSource.Default, check.Release!, check.Asset!, null, _ => { }, default));
        Assert.True(File.Exists(Path.Combine(tools, "Il2CppDumper", "user-file.txt")));   // untouched on failure

        fake.Zip = MakeZip(("Il2CppDumper.exe", "MZ"), ("config.json", "{}"));
        await mgr.InstallReleaseAsync(DumperSource.Default, check.Release!, check.Asset!, null, _ => { }, default);
        var backup = Directory.GetDirectories(tools, "Il2CppDumper.user-backup-*").Single();
        Assert.True(File.Exists(Path.Combine(backup, "user-file.txt")));                  // moved aside, not deleted
        Assert.NotNull(mgr.InstalledExePath());
    }

    [Fact]
    public async Task ToolManager_NoMatchingAsset_And_NoRelease_GiveClearMessages()
    {
        var fake = new FakeDownloader { Json = ReleaseJson };
        var mgr = new DumperToolManager(P("Tools"), fake);
        var r = await mgr.CheckLatestAsync(new DumperSource("c01ns", "Il2CppDumper", "*linux*.zip"), default);
        Assert.Null(r.Asset);
        Assert.Contains("Dumper source", r.Message);
        fake.Json = null;
        Assert.Contains("No published release", (await mgr.CheckLatestAsync(DumperSource.Default, default)).Message);
        Assert.NotNull(new DumperSource("", "x", "y").Validate());
    }

    [Fact]
    public void ToolManager_LocalZipCopy()
    {
        var zip = P("Il2CppDumper-win-x64-net8-v39.zip");
        File.WriteAllBytes(zip, MakeZip(("bin/Il2CppDumper.exe", "MZ")));
        var mgr = new DumperToolManager(P("Tools"), new FakeDownloader());
        var s = mgr.InstallLocal(zip, _ => { });
        Assert.True(s.IsLocalCopy);
        Assert.Equal("v39", s.Tag);
        Assert.NotNull(mgr.InstalledExePath());
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(mgr.InstalledExePath()!)!, "config.json")));
    }

    // ---------------- Full pipeline with fake process runner ----------------

    sealed class FakeRunner : IProcessRunner
    {
        public ProcessSpec? Spec;
        public Func<ProcessSpec, ProcessOutcome> Behaviour = s => new ProcessOutcome(0, false, false, null);
        public string[] Lines = Array.Empty<string>();
        public Task<ProcessOutcome> RunAsync(ProcessSpec spec, Action<string> onLine, TimeSpan timeout, CancellationToken ct)
        {
            Spec = spec;
            foreach (var l in Lines) onLine(l);
            return Task.FromResult(Behaviour(spec));
        }
    }

    (string exe, string dumps) ToolAndDumps()
    {
        var exe = P("Tools", "Il2CppDumper", "Il2CppDumper.exe");
        Touch(exe, "MZ");
        Touch(Path.Combine(Path.GetDirectoryName(exe)!, "config.json"), "{ \"RequireAnyKey\": true }");
        return (exe, P("Data", "Dumps"));
    }

    [Fact]
    public async Task Pipeline_Success_WritesOnlyIntoDumpsFolder()
    {
        var game = MakeIl2CppGame("Game", 39);
        var before = Directory.GetFiles(game, "*", SearchOption.AllDirectories).Length;
        var (exe, dumps) = ToolAndDumps();
        var runner = new FakeRunner
        {
            Lines = new[] { "Initializing metadata...", "Metadata Version: 39", "Done!" },
            Behaviour = s => { File.WriteAllText(Path.Combine(s.Arguments[2], "dump.cs"), "// Namespace: \npublic class A {}"); Directory.CreateDirectory(Path.Combine(s.Arguments[2], "DummyDll")); return new(0, false, false, null); }
        };
        var gen = new DumpGenerator(runner, () => new DateTime(2026, 10, 14, 12, 0, 0));
        var log = new List<string>();
        var r = await gen.RunAsync(new DumpRequest(game, "Game", "6000.0.23f1", dumps, exe, "c01ns/Il2CppDumper v39.1", TimeSpan.FromMinutes(1)), log.Add, default);

        Assert.True(r.Success, r.Message);
        Assert.False(r.Incomplete);
        Assert.Equal(39, r.MetadataVersion);
        Assert.Equal(Path.Combine(dumps, "Game", "6000.0.23f1_20261014-1200"), r.OutputDir);
        Assert.True(File.Exists(r.DumpCsPath));
        Assert.True(File.Exists(Path.Combine(r.OutputDir!, DumpGenerator.LogFileName)));
        Assert.Equal(Path.GetDirectoryName(exe), runner.Spec!.WorkingDirectory);
        Assert.False(DumperConfig.ReadRequireAnyKey(Path.GetDirectoryName(exe)!));
        Assert.Contains(log, l => l.Contains("(experimental)"));
        Assert.Equal(before, Directory.GetFiles(game, "*", SearchOption.AllDirectories).Length);   // game folder untouched
    }

    [Fact]
    public async Task Pipeline_NoDump_ReportsMetadataAndDumperSource()
    {
        var game = MakeIl2CppGame("Game", 39);
        var (exe, dumps) = ToolAndDumps();
        var runner = new FakeRunner
        {
            Lines = new[] { "Metadata Version: 39", "System.NotSupportedException: ERROR: Metadata file supplied is not a supported version[39]." },
            Behaviour = _ => new(0, false, false, null)
        };
        var r = await new DumpGenerator(runner).RunAsync(new DumpRequest(game, "Game", "6000.0.23f1", dumps, exe, "c01ns/Il2CppDumper v39.1", TimeSpan.FromMinutes(1)), _ => { }, default);
        Assert.False(r.Success);
        Assert.Contains("Metadata version: 39", r.Message);
        Assert.Contains("c01ns/Il2CppDumper v39.1", r.Message);
        Assert.Contains("another dumper source", r.Message);
        Assert.Contains("Unsupported metadata version", r.Message);
        Assert.False(Directory.Exists(Path.Combine(dumps, "Game")) && Directory.EnumerateFileSystemEntries(Path.Combine(dumps, "Game")).Any());   // empty output removed
    }

    [Fact]
    public async Task Pipeline_IncompleteAndTimeoutAndPrecheck()
    {
        var game = MakeIl2CppGame("Game", 29);
        var (exe, dumps) = ToolAndDumps();
        var runner = new FakeRunner
        {
            Lines = new[] { "Done!", "ERROR: Some errors in generating dummy dll" },
            Behaviour = s => { File.WriteAllText(Path.Combine(s.Arguments[2], "dump.cs"), "x"); return new(0, false, false, null); }
        };
        var req = new DumpRequest(game, "Game", "2021.3.1f1", dumps, exe, "c01ns/Il2CppDumper v39.1", TimeSpan.FromMinutes(1));
        var r = await new DumpGenerator(runner).RunAsync(req, _ => { }, default);
        Assert.True(r.Success);
        Assert.True(r.Incomplete);
        Assert.Contains("Metadata version: 29", r.Message);

        runner.Lines = Array.Empty<string>();
        runner.Behaviour = _ => new(null, true, false, null);
        var t = await new DumpGenerator(runner).RunAsync(req, _ => { }, default);
        Assert.True(t.TimedOut);
        Assert.False(t.Success);

        var mono = P("games", "Mono");
        Touch(Path.Combine(mono, "Mono_Data", "Managed", "Assembly-CSharp.dll"));
        var m = await new DumpGenerator(runner).RunAsync(req with { GameFolder = mono }, _ => { }, default);
        Assert.False(m.Success);
        Assert.Contains("Mono", m.Message);
    }

    [Fact]
    public async Task Pipeline_EncryptedMetadata_FailsEarly()
    {
        var game = MakeIl2CppGame("Enc");
        File.WriteAllBytes(Path.Combine(game, "Enc_Data", "il2cpp_data", "Metadata", "global-metadata.dat"), Header(0xDEADBEEF, 1));
        var (exe, dumps) = ToolAndDumps();
        var runner = new FakeRunner();
        var r = await new DumpGenerator(runner).RunAsync(new DumpRequest(game, "Enc", null, dumps, exe, "x", TimeSpan.FromMinutes(1)), _ => { }, default);
        Assert.False(r.Success);
        Assert.Contains("encrypted", r.Message);
        Assert.Null(runner.Spec);   // dumper never started
    }

    [Fact]
    public void Settings_DumperSourceRoundTrip()
    {
        var f = P("s.json");
        var s = new AppSettings();
        Assert.Equal(DumperSource.Default, s.GetDumperSource());
        s.SetDumperSource(new DumperSource("Perfare", "Il2CppDumper", "Il2CppDumper-net6-win-v*.zip"));
        s.Save(f);
        var l = AppSettings.Load(f);
        Assert.Equal("Perfare", l.GetDumperSource().Owner);
        Assert.Equal("Il2CppDumper-net6-win-v*.zip", l.DumperAssetPattern);
        l.DumperRepoOwner = " ";
        Assert.Equal(DumperSource.DefaultOwner, l.GetDumperSource().Owner);   // empty -> default
    }

    [Fact]
    public void Analyze_RealDumperOutput_ExitCodeZeroButNoDump()
    {
        // Output captured from the real c01ns Il2CppDumper v39.1 (run via dotnet on Linux with a fake GameAssembly.dll).
        var lines = new[]
        {
            "Initializing metadata...", "Metadata Version: 39", "Initializing il2cpp file...",
            "System.NotSupportedException: ERROR: il2cpp file not supported.",
            "   at Il2CppDumper.Program.Init(String il2cppPath, String metadataPath, Metadata& metadata, Il2Cpp& il2Cpp) in Program.cs:line 133"
        };
        var outDir = P("out"); Directory.CreateDirectory(outDir);
        var r = DumpGenerator.Analyze(outDir, new ProcessOutcome(0, false, false, null), lines, 39, "6000.0.23f1", "c01ns/Il2CppDumper v39.1", TimeSpan.FromMinutes(1));
        Assert.False(r.Success);
        Assert.Contains("not recognised as an IL2CPP binary", r.Message);
        Assert.Contains("Exit code: 0", r.Message);
    }

    [Fact]
    public void ReleaseJson_Parses()
    {
        var r = GitHubReleases.Parse(ReleaseJson);
        Assert.Equal("v39.1", r.Tag);
        Assert.Equal(2, r.Assets.Count);
        Assert.Equal("https://api.github.com/repos/c01ns/Il2CppDumper/releases/latest", GitHubReleases.LatestReleaseApiUrl(DumperSource.Default));
    }
}
