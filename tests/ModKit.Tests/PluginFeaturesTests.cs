using System.IO.Compression;
using ModKit.Core;
using ModKit.Core.Plugins;
using Xunit;

namespace ModKit.Tests;

/// <summary>Zip drops, config lookup, plugin profiles and BepInEx backups.</summary>
public sealed class PluginFeaturesTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "modkit_pf_" + Guid.NewGuid().ToString("N"));
    public PluginFeaturesTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }
    string P(params string[] p) => Path.Combine(new[] { _root }.Concat(p).ToArray());

    string MakeGame(string name = "Game")
    {
        var g = P(name);
        Directory.CreateDirectory(Path.Combine(g, "BepInEx", "plugins"));
        return g;
    }

    string MakeZip(string fileName, params string[] entries)
    {
        var zip = P(fileName);
        using var z = ZipFile.Open(zip, ZipArchiveMode.Create);
        foreach (var e in entries)
            using (var w = new StreamWriter(z.CreateEntry(e).Open())) w.Write("zip:" + e);
        return zip;
    }

    static string Text(params string[] parts) => File.ReadAllText(Path.Combine(parts));

    // ======================= zip drops =======================

    [Fact]
    public void Zip_BepInExLayout_MapsPluginsAndKeepsExistingConfig()
    {
        var game = MakeGame();
        var zip = MakeZip("cool.zip", "BepInEx/plugins/Cool/Cool.dll", "BepInEx/plugins/Cool/data/x.json", "BepInEx/config/cool.cfg");
        using var plan = PluginManager.PlanAdd(game, zip);
        Assert.True(plan.IsZip);
        Assert.Equal(new[] { "BepInEx/config/cool.cfg", "BepInEx/plugins/Cool" }, plan.Targets.OrderBy(t => t, StringComparer.Ordinal));
        Assert.Equal(3, plan.FileCount);
        Assert.Equal(1, plan.DllCount);
        Assert.False(plan.WillReplace);

        // the user's own config must survive an update of the plugin
        Directory.CreateDirectory(Path.Combine(game, "BepInEx", "config"));
        File.WriteAllText(Path.Combine(game, "BepInEx", "config", "cool.cfg"), "mine");
        using var again = PluginManager.PlanAdd(game, zip);
        Assert.False(again.WillReplace);                                   // an existing config file is kept, not replaced
        Assert.Equal(2, PluginManager.Add(again, overwrite: false));
        Assert.Equal("mine", Text(game, "BepInEx", "config", "cool.cfg"));
        Assert.Equal("zip:BepInEx/plugins/Cool/Cool.dll", Text(game, "BepInEx", "plugins", "Cool", "Cool.dll"));

        using var third = PluginManager.PlanAdd(game, zip);                // now the plugin files exist -> replacing needs consent
        Assert.True(third.WillReplace);
        Assert.Throws<IOException>(() => PluginManager.Add(third, overwrite: false));
    }

    [Fact]
    public void Zip_PluginsRootWithoutBepInEx_IsRelativeToBepInEx()
    {
        var game = MakeGame();
        using var plan = PluginManager.PlanAdd(game, MakeZip("a.zip", "plugins/A/A.dll", "patchers/P/P.dll"));
        Assert.Equal(new[] { "BepInEx/patchers/P", "BepInEx/plugins/A" }, plan.Targets.OrderBy(t => t, StringComparer.Ordinal));
        PluginManager.Add(plan, false);
        Assert.True(File.Exists(Path.Combine(game, "BepInEx", "patchers", "P", "P.dll")));
    }

    [Fact]
    public void Zip_WrapperFolders_AreStrippedOrUsedAsTheFolderName()
    {
        var game = MakeGame();
        using (var plan = PluginManager.PlanAdd(game, MakeZip("w1.zip", "Pack/BepInEx/plugins/X.dll")))
            Assert.Equal("BepInEx/plugins/X.dll", plan.Targets.Single());

        using (var plan = PluginManager.PlanAdd(game, MakeZip("w2.zip", "CoolMod-1.2/CoolMod.dll", "CoolMod-1.2/readme.txt")))
        {
            Assert.Equal("BepInEx/plugins/CoolMod-1.2", plan.Targets.Single());   // loose files keep the wrapper folder name
            Assert.Equal(2, plan.FileCount);
        }
        using (var plan = PluginManager.PlanAdd(game, MakeZip("w3.zip", "Wrap/Only.dll")))
            Assert.Equal("BepInEx/plugins/Only.dll", plan.Targets.Single());      // one lone dll: wrapper is irrelevant
    }

    [Fact]
    public void Zip_LooseFiles_GoIntoAFolderNamedAfterTheZip_AndALoneDllStaysLoose()
    {
        var game = MakeGame();
        using (var plan = PluginManager.PlanAdd(game, MakeZip("My Mods.zip", "A.dll", "B.dll", "lib/C.dll")))
        {
            Assert.Equal("BepInEx/plugins/My Mods", plan.Targets.Single());
            Assert.Equal(3, plan.DllCount);
            PluginManager.Add(plan, false);
        }
        Assert.True(File.Exists(Path.Combine(game, "BepInEx", "plugins", "My Mods", "lib", "C.dll")));
        using var lone = PluginManager.PlanAdd(game, MakeZip("Lone.zip", "Lone.dll"));
        Assert.Equal("BepInEx/plugins/Lone.dll", lone.Targets.Single());
    }

    [Fact]
    public void Zip_IgnoresJunkEntries()
    {
        var game = MakeGame();
        using var plan = PluginManager.PlanAdd(game, MakeZip("j.zip", "Lone.dll", "__MACOSX/._Lone.dll", "Thumbs.db"));
        Assert.Equal(1, plan.FileCount);
        Assert.Equal("BepInEx/plugins/Lone.dll", plan.Targets.Single());
    }

    [Fact]
    public void Zip_RefusesBepInExItselfAndFilesOutsideBepInEx()
    {
        var game = MakeGame();
        var core = Assert.Throws<InvalidDataException>(() => PluginManager.PlanAdd(game, MakeZip("c.zip", "BepInEx/core/BepInEx.dll", "BepInEx/plugins/x/a.dll")));
        Assert.Contains("BepInEx/core", core.Message.Replace('\\', '/'));
        var outside = Assert.Throws<InvalidDataException>(() => PluginManager.PlanAdd(game, MakeZip("o.zip", "winhttp.dll", "BepInEx/plugins/a.dll")));
        Assert.Contains("outside BepInEx", outside.Message);
        Assert.False(File.Exists(Path.Combine(game, "winhttp.dll")));
    }

    [Fact]
    public void Zip_RefusesNonPlugins_Empty_Corrupt_AndTraversal_AndLeavesNoTempFolders()
    {
        var game = MakeGame();
        Assert.Throws<InvalidDataException>(() => PluginManager.PlanAdd(game, MakeZip("nodll.zip", "plugins/readme.txt")));
        Assert.Throws<InvalidDataException>(() => PluginManager.PlanAdd(game, MakeZip("onlycfg.zip", "BepInEx/config/x.cfg")));
        var empty = P("empty.zip");
        using (ZipFile.Open(empty, ZipArchiveMode.Create)) { }
        Assert.Throws<InvalidDataException>(() => PluginManager.PlanAdd(game, empty));
        File.WriteAllText(P("broken.zip"), "this is not a zip");
        Assert.Throws<InvalidDataException>(() => PluginManager.PlanAdd(game, P("broken.zip")));

        var before = Directory.GetDirectories(Path.GetTempPath(), "ModKit_Plugin_*").Length;
        Assert.Throws<InvalidDataException>(() => PluginManager.PlanAdd(game, MakeZip("evil.zip", "../evil.dll", "ok.dll")));
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar))!, "evil.dll")));
        Assert.Equal(before, Directory.GetDirectories(Path.GetTempPath(), "ModKit_Plugin_*").Length);   // failed plans clean up after themselves
    }

    [Fact]
    public void Zip_PlanDispose_DeletesTheExtractedTempFolder()
    {
        var game = MakeGame();
        var plan = PluginManager.PlanAdd(game, MakeZip("t.zip", "Lone.dll"));
        var temp = plan.TempDir!;
        Assert.True(Directory.Exists(temp));
        PluginManager.Add(plan, false);
        plan.Dispose();
        Assert.False(Directory.Exists(temp));
        Assert.True(File.Exists(Path.Combine(game, "BepInEx", "plugins", "Lone.dll")));   // the copy survives
    }

    [Fact]
    public void Zip_AddingOverADisabledCopy_CollapsesThePair()
    {
        var game = MakeGame();
        var plugins = Path.Combine(game, "BepInEx", "plugins");
        File.WriteAllText(Path.Combine(plugins, "X.dll.disabled"), "old");
        using var plan = PluginManager.PlanAdd(game, MakeZip("x.zip", "X.dll"));
        Assert.Single(plan.DisabledCopies);
        Assert.True(plan.WillReplace);
        PluginManager.Add(plan, true);
        Assert.False(File.Exists(Path.Combine(plugins, "X.dll.disabled")));
        Assert.True(File.Exists(Path.Combine(plugins, "X.dll")));
    }

    [Fact]
    public void PlanAdd_UnknownFileTypes_AreRejected_WithAHelpfulMessage()
    {
        var game = MakeGame();
        File.WriteAllText(P("pack.7z"), "x");
        var ex = Assert.Throws<InvalidDataException>(() => PluginManager.PlanAdd(game, P("pack.7z")));
        Assert.Contains(".zip", ex.Message);
    }

    // ======================= config files =======================

    static PluginItem Item(string name, params (string Guid, string Name, string Version)[] plugins) => new()
    {
        Name = name, Kind = PluginKind.Plugin, IsFolder = false, FullPath = "C:\\x\\" + name, RelativePath = "BepInEx/plugins/" + name,
        Dlls = new[] { new PluginDll("BepInEx/plugins/" + name, "C:\\x\\" + name, true, 1, true, plugins.Select(p => new BepInPluginInfo(p.Guid, p.Name, p.Version)).ToList(), null) }
    };

    [Fact]
    public void FindConfigFiles_UsesThePluginGuid_CaseInsensitively()
    {
        var game = MakeGame();
        Directory.CreateDirectory(Path.Combine(game, "bepinex", "Config"));
        File.WriteAllText(Path.Combine(game, "bepinex", "Config", "com.Me.Cool.cfg"), "x");
        File.WriteAllText(Path.Combine(game, "bepinex", "Config", "other.cfg"), "x");

        var found = PluginManager.FindConfigFiles(game, Item("Cool.dll", ("com.me.cool", "Cool", "1.0")));
        Assert.Equal("com.Me.Cool.cfg", Path.GetFileName(found.Single()), ignoreCase: true);    // found despite the different casing
        Assert.Empty(PluginManager.FindConfigFiles(game, Item("NoConfig.dll", ("com.me.none", "None", "1.0"))));   // not created yet
        Assert.Empty(PluginManager.FindConfigFiles(game, Item("Lib.dll")));                                       // a library has no GUID
        Assert.Empty(PluginManager.FindConfigFiles(P("NoBepInEx"), Item("Cool.dll", ("com.me.cool", "Cool", "1.0"))));
    }

    // ======================= profiles =======================

    static PluginItem WithState(string name, PluginState state, PluginKind kind = PluginKind.Plugin)
    {
        PluginDll Dll(bool on) => new("p/" + name, "C:\\x\\" + name, on, 1, true, Array.Empty<BepInPluginInfo>(), null);
        var dlls = state switch
        {
            PluginState.Enabled => new[] { Dll(true) },
            PluginState.Disabled => new[] { Dll(false) },
            _ => new[] { Dll(true), Dll(false) }
        };
        return new PluginItem { Name = name, Kind = kind, IsFolder = state == PluginState.Mixed, FullPath = "C:\\x\\" + name, RelativePath = "p/" + name, Dlls = dlls };
    }

    [Fact]
    public void Profile_CapturesEnabledAndDisabled_AndSkipsPartlyDisabled()
    {
        var p = PluginProfiles.Capture("Vanilla+", new[] { WithState("A.dll", PluginState.Enabled), WithState("B.dll", PluginState.Disabled), WithState("C", PluginState.Mixed) });
        Assert.Equal(new[] { "Plugin:A.dll" }, p.Enabled);
        Assert.Equal(new[] { "Plugin:B.dll" }, p.Disabled);
        Assert.Equal("Vanilla+", p.Name);
    }

    [Fact]
    public void Profile_Plan_FindsWhatToSwitch_WhatIsMissing_AndWhatIsUnknown()
    {
        var saved = PluginProfiles.Capture("p", new[] { WithState("A.dll", PluginState.Enabled), WithState("B.dll", PluginState.Disabled), WithState("Gone.dll", PluginState.Enabled), WithState("Same.dll", PluginState.Enabled) });
        var now = new[]
        {
            WithState("A.dll", PluginState.Disabled),     // profile wants it on
            WithState("B.dll", PluginState.Enabled),      // profile wants it off
            WithState("Same.dll", PluginState.Enabled),   // already right
            WithState("New.dll", PluginState.Enabled),    // added after the profile was saved: left alone
        };
        var plan = PluginProfiles.Plan(saved, now);
        Assert.Equal(new[] { "A.dll" }, plan.ToEnable.Select(i => i.Name));
        Assert.Equal(new[] { "B.dll" }, plan.ToDisable.Select(i => i.Name));
        Assert.Equal(new[] { "Gone.dll" }, plan.Missing);
        Assert.Equal(new[] { "New.dll" }, plan.NotInProfile);
        Assert.Equal(1, plan.AlreadyCorrect);
        Assert.True(plan.HasChanges);
        Assert.False(PluginProfiles.Plan(saved, new[] { WithState("A.dll", PluginState.Enabled), WithState("B.dll", PluginState.Disabled), WithState("Same.dll", PluginState.Enabled) }).HasChanges);
    }

    [Fact]
    public void Profile_AppliedToARealGame_RestoresTheSavedState()
    {
        var game = MakeGame();
        var plugins = Path.Combine(game, "BepInEx", "plugins");
        foreach (var n in new[] { "A.dll", "B.dll", "C.dll" }) File.WriteAllText(Path.Combine(plugins, n), "x");
        var profile = PluginProfiles.Capture("all on", PluginManager.Scan(game));          // snapshot: everything enabled

        PluginManager.SetEnabled(PluginManager.Scan(game).Single(i => i.Name == "A.dll"), false);
        PluginManager.SetEnabled(PluginManager.Scan(game).Single(i => i.Name == "C.dll"), false);
        var plan = PluginProfiles.Plan(profile, PluginManager.Scan(game));
        Assert.Equal(2, plan.ToEnable.Count);
        foreach (var item in plan.ToEnable) Assert.Empty(PluginManager.SetEnabled(item, true).Failed);

        Assert.All(PluginManager.Scan(game), i => Assert.Equal(PluginState.Enabled, i.State));
        Assert.False(PluginProfiles.Plan(profile, PluginManager.Scan(game)).HasChanges);
    }

    [Theory]
    [InlineData("  Streamer setup ", "Streamer setup")]
    [InlineData("x", "x")]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void Profile_NamesAreTrimmed_AndEmptyOnesRejected(string? input, string? expected) => Assert.Equal(expected, PluginProfiles.CleanName(input));

    [Fact]
    public void Profile_TooLongNames_AreRejected() => Assert.Null(PluginProfiles.CleanName(new string('a', PluginProfiles.MaxNameLength + 1)));

    [Fact]
    public void ProfileStore_UpsertReplacesBySameName_RemoveDeletes_AndGamesAreSeparate()
    {
        var store = new PluginProfileStore();
        var gameA = P("GameA"); var gameB = P("GameB");
        store.Upsert(gameA, new PluginProfile { Name = "Mine", Enabled = { "Plugin:A.dll" } });
        store.Upsert(gameA, new PluginProfile { Name = "mine", Enabled = { "Plugin:B.dll" } });     // same name, other case: replaces
        store.Upsert(gameB, new PluginProfile { Name = "Other" });
        Assert.Equal("Plugin:B.dll", store.Get(gameA).Single().Enabled.Single());
        Assert.Equal("Other", store.Get(gameB).Single().Name);
        Assert.Empty(store.Get(P("GameC")));

        Assert.True(store.Remove(gameA, "MINE"));
        Assert.False(store.Remove(gameA, "Mine"));
        Assert.Empty(store.Get(gameA));
    }

    [Fact]
    public void ProfileStore_RoundTrips_NormalizesPaths_AndSurvivesCorruption()
    {
        var file = P("profiles.json");
        var store = new PluginProfileStore();
        store.Upsert(P("Game"), PluginProfiles.Capture("One", new[] { WithState("A.dll", PluginState.Enabled) }, new DateTime(2026, 10, 19, 12, 0, 0, DateTimeKind.Utc)));
        store.Upsert(P("Game"), PluginProfiles.Capture("Two", new[] { WithState("A.dll", PluginState.Disabled) }));
        store.Save(file);

        var back = PluginProfileStore.Load(file);
        Assert.Equal(new[] { "One", "Two" }, back.Get(P("Game")).Select(p => p.Name));
        Assert.Equal("Plugin:A.dll", back.Get(P("Game")).First().Enabled.Single());
        Assert.Equal(2, back.Get(P("GAME") + Path.DirectorySeparatorChar).Count);                 // other case + trailing slash: same game
        Assert.Equal(new DateTime(2026, 10, 19, 12, 0, 0, DateTimeKind.Utc), back.Get(P("Game")).First().SavedAtUtc);

        File.WriteAllText(file, "{ not json");
        Assert.Empty(PluginProfileStore.Load(file).Games);
        Assert.Empty(PluginProfileStore.Load(P("missing.json")).Games);
    }

    // ======================= backups =======================

    string MakeBackupGame()
    {
        var g = P("BackupGame");
        void F(string rel, string content = "x") { var p = Path.Combine(new[] { g }.Concat(rel.Split('/')).ToArray()); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, content); }
        F("BepInEx/core/BepInEx.dll"); F("BepInEx/plugins/Cool/Cool.dll", "plugin v1"); F("BepInEx/plugins/Lone.dll"); F("BepInEx/patchers/P.dll");
        F("BepInEx/config/cool.cfg", "setting=1"); F("BepInEx/ModKit/UniTweak.manifest.json");
        F("BepInEx/interop/Il2Cppmscorlib.dll"); F("BepInEx/cache/il2cpp.bin"); F("BepInEx/unity-libs/UnityEngine.dll");
        F("BepInEx/LogOutput.log"); F("BepInEx/ErrorLog.log");
        F("winhttp.dll"); F("doorstop_config.ini"); F(".modkit_bepinex_manifest.json"); F(".modkit_backup/doorstop_config.ini", "original");
        F("Game.exe"); F("UnityPlayer.dll"); F("Game_Data/level0");
        return g;
    }

    [Fact]
    public void Backup_ListFiles_IncludesTheStateThatMatters_AndLeavesOutBigRegenerableStuff()
    {
        var files = BepInExBackup.ListFiles(MakeBackupGame());
        Assert.Equal(new[]
        {
            ".doorstop_version".Length > 0 ? ".modkit_backup/doorstop_config.ini" : "",
            ".modkit_bepinex_manifest.json", "BepInEx/config/cool.cfg", "BepInEx/core/BepInEx.dll", "BepInEx/ModKit/UniTweak.manifest.json",
            "BepInEx/patchers/P.dll", "BepInEx/plugins/Cool/Cool.dll", "BepInEx/plugins/Lone.dll", "doorstop_config.ini", "winhttp.dll"
        }.OrderBy(x => x, StringComparer.OrdinalIgnoreCase), files);
        Assert.DoesNotContain(files, f => f.Contains("interop") || f.Contains("cache") || f.Contains("unity-libs") || f.EndsWith(".log") || f.Contains("Game"));
    }

    [Fact]
    public void Backup_CreateThenRestore_RollsBackPluginsAndConfig_ButKeepsNewerFiles()
    {
        var game = MakeBackupGame();
        var zip = P("backups", "b1.zip");
        var log = new List<string>();
        var r = BepInExBackup.Create(game, zip, log.Add);
        Assert.True(File.Exists(zip));
        Assert.False(File.Exists(zip + ".tmp"));
        Assert.Equal(10, r.Files);
        Assert.Empty(r.Skipped);
        Assert.Equal(10, BepInExBackup.Validate(zip));

        // a bad update: plugin replaced, config changed, a file removed, a new plugin added
        File.WriteAllText(Path.Combine(game, "BepInEx", "plugins", "Cool", "Cool.dll"), "plugin v2 (broken)");
        File.WriteAllText(Path.Combine(game, "BepInEx", "config", "cool.cfg"), "setting=2");
        File.Delete(Path.Combine(game, "BepInEx", "core", "BepInEx.dll"));
        File.WriteAllText(Path.Combine(game, "BepInEx", "plugins", "Newer.dll"), "new");

        Assert.Equal(10, BepInExBackup.Restore(zip, game));
        Assert.Equal("plugin v1", Text(game, "BepInEx", "plugins", "Cool", "Cool.dll"));
        Assert.Equal("setting=1", Text(game, "BepInEx", "config", "cool.cfg"));
        Assert.True(File.Exists(Path.Combine(game, "BepInEx", "core", "BepInEx.dll")));
        Assert.True(File.Exists(Path.Combine(game, "BepInEx", "plugins", "Newer.dll")));        // not in the backup: left alone
        Assert.True(File.Exists(Path.Combine(game, "BepInEx", "interop", "Il2Cppmscorlib.dll")));
    }

    [Fact]
    public void Backup_SkipsFilesThatAreLocked_InsteadOfFailing()
    {
        var game = MakeBackupGame();
        var locked = Path.Combine(game, "BepInEx", "plugins", "Lone.dll");
        using var hold = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);   // another program with exclusive access
        var r = BepInExBackup.Create(game, P("locked.zip"));
        Assert.Equal(new[] { "BepInEx/plugins/Lone.dll" }, r.Skipped);
        Assert.Equal(9, r.Files);
        Assert.Equal(9, BepInExBackup.Validate(P("locked.zip")));
    }

    [Fact]
    public void Backup_WithoutBepInEx_ThrowsAndLeavesNothingBehind()
    {
        var game = P("Plain"); Directory.CreateDirectory(game);
        File.WriteAllText(Path.Combine(game, "Game.exe"), "x");
        Assert.Throws<InvalidOperationException>(() => BepInExBackup.Create(game, P("none.zip")));
        Assert.False(File.Exists(P("none.zip"))); Assert.False(File.Exists(P("none.zip.tmp")));
    }

    [Fact]
    public void Backup_Cancelled_LeavesNoZipOrTempFile()
    {
        var game = MakeBackupGame();
        using var cts = new CancellationTokenSource(); cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => BepInExBackup.Create(game, P("c.zip"), null, cts.Token));
        Assert.False(File.Exists(P("c.zip"))); Assert.False(File.Exists(P("c.zip.tmp")));
    }

    [Fact]
    public void Backup_Validate_RefusesForeignAndUnsafeZips_AndRestoreWritesNothing()
    {
        var game = MakeBackupGame();
        foreach (var (name, entry) in new[] { ("f1.zip", "Game.exe"), ("f2.zip", "../evil.dll"), ("f3.zip", "BepInEx/../../evil.dll"), ("f4.zip", "Other/x.dll") })
        {
            var zip = MakeZip(name, "BepInEx/plugins/ok.dll", entry);
            Assert.Throws<InvalidDataException>(() => BepInExBackup.Validate(zip));
            Assert.Throws<InvalidDataException>(() => BepInExBackup.Restore(zip, game));
        }
        Assert.False(File.Exists(Path.Combine(game, "BepInEx", "plugins", "ok.dll")));            // validated before anything was written
        File.WriteAllText(P("junk.zip"), "not a zip");
        Assert.Throws<InvalidDataException>(() => BepInExBackup.Validate(P("junk.zip")));
        var empty = P("e.zip"); using (ZipFile.Open(empty, ZipArchiveMode.Create)) { }
        Assert.Throws<InvalidDataException>(() => BepInExBackup.Validate(empty));
    }

    [Fact]
    public void Backup_Paths_AreSanitized_Unique_AndListedNewestFirst()
    {
        var data = P("data");
        Assert.Equal(Path.Combine(data, "Backups", "My_ Game_"), BepInExBackup.BackupFolder(data, "My: Game?"));
        Assert.Equal(Path.Combine(data, "Backups", "Game"), BepInExBackup.BackupFolder(data, "   "));

        var t1 = new DateTime(2026, 10, 19, 18, 30, 5);
        var p1 = BepInExBackup.NewBackupPath(data, "G", t1);
        Assert.EndsWith("20261019-183005.zip", p1);
        Directory.CreateDirectory(Path.GetDirectoryName(p1)!); File.WriteAllText(p1, "x");
        var p2 = BepInExBackup.NewBackupPath(data, "G", t1);                                       // same second: counter, never overwrite
        Assert.EndsWith("20261019-183005-2.zip", p2);
        File.WriteAllText(p2, "x");
        var p3 = BepInExBackup.NewBackupPath(data, "G", t1.AddMinutes(5)); File.WriteAllText(p3, "x");

        Assert.Equal(new[] { p3, p2, p1 }, BepInExBackup.ListBackups(data, "G"));
        Assert.Empty(BepInExBackup.ListBackups(data, "Nobody"));
    }

    // ======================= first-run welcome =======================

    [Fact]
    public void Settings_WelcomeShown_DefaultsToFalse_AndIsRemembered()
    {
        Assert.False(new AppSettings().WelcomeShown);
        var file = P("settings.json");
        new AppSettings { WelcomeShown = true }.Save(file);
        Assert.True(AppSettings.Load(file).WelcomeShown);
        File.WriteAllText(file, """{"LastGameFolder":"C:\\G"}""");                                  // a settings file from before this existed
        Assert.False(AppSettings.Load(file).WelcomeShown);
    }
}
