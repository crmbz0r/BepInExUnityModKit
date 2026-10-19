using System.IO.Compression;
using Mono.Cecil;
using ModKit.Core;
using ModKit.Core.Plugins;
using ModKit.Core.UniTweak;
using ModKit.Core.UnityExplorer;
using Xunit;

namespace ModKit.Tests;

public sealed class PluginManagerTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "modkit_pm_" + Guid.NewGuid().ToString("N"));
    public PluginManagerTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }
    string P(params string[] p) => Path.Combine(new[] { _root }.Concat(p).ToArray());

    // ---------- fixtures ----------

    /// <summary>Writes a real managed assembly; with guid/name/version it carries a [BepInEx.BepInPlugin(guid, name, version)] class.</summary>
    static void WriteAssembly(string path, string assemblyName, (string Guid, string Name, string Version)? plugin = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var asm = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition(assemblyName, new Version(1, 2, 3, 0)), assemblyName, ModuleKind.Dll);
        var m = asm.MainModule;
        if (plugin is { } p)
        {
            var attrType = new TypeDefinition("BepInEx", "BepInPlugin", Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, m.ImportReference(typeof(Attribute)));
            var ctor = new MethodDefinition(".ctor", Mono.Cecil.MethodAttributes.Public | Mono.Cecil.MethodAttributes.SpecialName | Mono.Cecil.MethodAttributes.RTSpecialName, m.TypeSystem.Void);
            for (int i = 0; i < 3; i++) ctor.Parameters.Add(new ParameterDefinition(m.TypeSystem.String));
            ctor.Body.GetILProcessor().Emit(Mono.Cecil.Cil.OpCodes.Ret);
            attrType.Methods.Add(ctor);
            m.Types.Add(attrType);

            var plug = new TypeDefinition("MyMod", "Plugin", Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, m.TypeSystem.Object);
            var ca = new CustomAttribute(ctor);
            ca.ConstructorArguments.Add(new CustomAttributeArgument(m.TypeSystem.String, p.Guid));
            ca.ConstructorArguments.Add(new CustomAttributeArgument(m.TypeSystem.String, p.Name));
            ca.ConstructorArguments.Add(new CustomAttributeArgument(m.TypeSystem.String, p.Version));
            plug.CustomAttributes.Add(ca);
            m.Types.Add(plug);
        }
        asm.Write(path);
    }

    string MakeGame(bool bepinex = true)
    {
        var game = P("Game");
        Directory.CreateDirectory(game);
        if (bepinex) { Directory.CreateDirectory(Path.Combine(game, "BepInEx", "plugins")); Directory.CreateDirectory(Path.Combine(game, "BepInEx", "patchers")); }
        return game;
    }

    // ---------- names ----------

    [Theory]
    [InlineData("a.dll", true, false, "a.dll")]
    [InlineData("A.DLL", true, false, "A.DLL")]
    [InlineData("a.dll.disabled", true, true, "a.dll")]
    [InlineData("a.dl_", true, true, "a.dll")]
    [InlineData("a.txt", false, false, "a.txt")]
    [InlineData("a.disabled", false, false, "a.disabled")]
    public void FileNames(string name, bool plugin, bool disabled, string enabledName)
    {
        Assert.Equal(plugin, PluginManager.IsPluginFile(name));
        Assert.Equal(disabled, PluginManager.IsDisabledFile(name));
        Assert.Equal(enabledName, PluginManager.EnabledName(name));
    }

    [Fact]
    public void DisabledName_IsReversible() =>
        Assert.Equal("My.Plugin.dll", PluginManager.EnabledName(PluginManager.DisabledName("My.Plugin.dll")));

    // ---------- reader ----------

    [Fact]
    public void Reader_ReadsBepInPluginAttribute()
    {
        var f = P("p.dll");
        WriteAssembly(f, "p", ("com.me.p", "My Plugin", "2.0.1"));
        var (readable, plugins) = PluginReader.Read(f);
        Assert.True(readable);
        Assert.Equal(new BepInPluginInfo("com.me.p", "My Plugin", "2.0.1"), Assert.Single(plugins));
        File.Move(f, f + ".moved");   // the file must not stay locked after reading
    }

    [Fact]
    public void Reader_LibraryHasNoPlugin_AndGarbageIsUnreadable()
    {
        var lib = P("lib.dll");
        WriteAssembly(lib, "lib");
        Assert.Equal((true, 0), (PluginReader.Read(lib).Readable, PluginReader.Read(lib).Plugins.Count));

        var junk = P("native.dll");
        File.WriteAllText(junk, "not an assembly");
        Assert.False(PluginReader.Read(junk).Readable);
        Assert.False(PluginReader.Read(P("missing.dll")).Readable);
    }

    // ---------- scan ----------

    [Fact]
    public void Scan_ListsLooseDllsFoldersAndPatchers_WithInfo()
    {
        var game = MakeGame();
        WriteAssembly(Path.Combine(game, "BepInEx", "plugins", "Loose.dll"), "Loose", ("com.x.loose", "Loose Mod", "1.0.0"));
        WriteAssembly(Path.Combine(game, "BepInEx", "plugins", "Pack", "Main.dll"), "Main", ("com.x.pack", "Pack Mod", "3.1.0"));
        WriteAssembly(Path.Combine(game, "BepInEx", "plugins", "Pack", "Deep", "Dep.dll"), "Dep");
        File.WriteAllText(Path.Combine(game, "BepInEx", "plugins", "Pack", "readme.txt"), "x");
        Directory.CreateDirectory(Path.Combine(game, "BepInEx", "plugins", "OnlyData"));
        File.WriteAllText(Path.Combine(game, "BepInEx", "plugins", "OnlyData", "data.json"), "{}");
        File.WriteAllText(Path.Combine(game, "BepInEx", "plugins", "notes.txt"), "x");
        WriteAssembly(Path.Combine(game, "BepInEx", "patchers", "Patch.dll"), "Patch");

        var items = PluginManager.Scan(game);
        Assert.Equal(new[] { "Loose.dll", "Pack", "Patch.dll" }, items.Select(i => i.Name));   // data-only folder and .txt are not plugins

        var loose = items[0];
        Assert.Equal((PluginKind.Plugin, false, PluginState.Enabled, "Plugin"), (loose.Kind, loose.IsFolder, loose.State, loose.TypeText));
        Assert.Equal("Loose Mod", loose.PluginNames);
        Assert.Equal("1.0.0", loose.Version);
        Assert.Equal("BepInEx/plugins/Loose.dll", loose.RelativePath);

        var pack = items[1];
        Assert.True(pack.IsFolder);
        Assert.Equal(2, pack.DllCount);                     // Main.dll + Deep/Dep.dll
        Assert.Equal("Pack Mod", pack.PluginNames);
        Assert.Equal("Plugin", pack.TypeText);

        Assert.Equal((PluginKind.Patcher, "Patcher"), (items[2].Kind, items[2].TypeText));
    }

    [Fact]
    public void Scan_LibraryUnknownAndDisabled()
    {
        var game = MakeGame();
        WriteAssembly(Path.Combine(game, "BepInEx", "plugins", "Lib.dll"), "Lib");
        File.WriteAllText(Path.Combine(game, "BepInEx", "plugins", "Native.dll"), "MZ-not-managed");
        WriteAssembly(Path.Combine(game, "BepInEx", "plugins", "Off.dll.disabled"), "Off", ("com.x.off", "Off Mod", "0.1"));
        WriteAssembly(Path.Combine(game, "BepInEx", "plugins", "Old.dl_"), "Old", ("com.x.old", "Old Mod", "0.2"));

        var byName = PluginManager.Scan(game).ToDictionary(i => i.Name);
        Assert.Equal("Library", byName["Lib.dll"].TypeText);
        Assert.Equal("Unknown", byName["Native.dll"].TypeText);
        Assert.Equal(PluginState.Disabled, byName["Off.dll"].State);        // listed under its enabled name
        Assert.Equal("Off Mod", byName["Off.dll"].PluginNames);
        Assert.Equal(PluginState.Disabled, byName["Old.dll"].State);
        Assert.Equal("Library", byName["Lib.dll"].TypeText);
        Assert.Equal("1.2.3.0", new[] { byName["Lib.dll"].Version }.Single(v => v != ""));   // assembly version when there is no [BepInPlugin]
    }

    [Fact]
    public void Scan_IsCaseInsensitive_AndHandlesMissingFolders()
    {
        var game = P("G2");
        WriteAssembly(Path.Combine(game, "bepinex", "Plugins", "A.dll"), "A", ("a", "A", "1"));
        Assert.Single(PluginManager.Scan(game));
        Assert.Empty(PluginManager.Scan(P("nowhere")));
        Assert.Empty(PluginManager.Scan(MakeGame()));
    }

    [Fact]
    public void Scan_MarksItemsInstalledByModKit_EvenWhenDisabled()
    {
        var game = MakeGame();
        var inst = new UnityExplorerInstaller(package: UniTweakSource.Package);
        var zip = P("ut.zip");
        WriteAssembly(P("src", "UniTweak.dll"), "UniTweak", ("com.crmbz0r.unitweak", "UniTweak", "1.0.0"));
        using (var z = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
            z.CreateEntryFromFile(P("src", "UniTweak.dll"), "UniTweak/UniTweak.dll");
        using (var plan = inst.Plan(zip, game)) inst.Install(plan, game, "v1.0.0", "a", "r");
        WriteAssembly(Path.Combine(game, "BepInEx", "plugins", "Mine.dll"), "Mine");

        var items = PluginManager.Scan(game).ToDictionary(i => i.Name);
        Assert.Equal("UniTweak", items["UniTweak"].ManagedBy);
        Assert.Null(items["Mine.dll"].ManagedBy);

        PluginManager.SetEnabled(items["UniTweak"], false);
        Assert.Equal("UniTweak", PluginManager.Scan(game).Single(i => i.Name == "UniTweak").ManagedBy);   // still ours after the rename
    }

    // ---------- enable / disable ----------

    [Fact]
    public void SetEnabled_RenamesLooseFile_BothWays_AndKeepsContent()
    {
        var game = MakeGame();
        var dll = Path.Combine(game, "BepInEx", "plugins", "M.dll");
        WriteAssembly(dll, "M", ("m", "M", "1"));
        var bytes = File.ReadAllBytes(dll);

        var before = PluginManager.Scan(game).Single();
        var off = PluginManager.SetEnabled(before, false);
        Assert.Equal(before.Key, PluginManager.Scan(game).Single().Key);      // same identity after the rename, so the UI can keep the selection
        Assert.Equal(1, off.Renamed); Assert.Empty(off.Failed);
        Assert.False(File.Exists(dll));
        Assert.True(File.Exists(dll + ".disabled"));
        Assert.Equal(PluginState.Disabled, PluginManager.Scan(game).Single().State);

        var on = PluginManager.SetEnabled(PluginManager.Scan(game).Single(), true);
        Assert.Equal(1, on.Renamed);
        Assert.Equal(bytes, File.ReadAllBytes(dll));
        Assert.False(File.Exists(dll + ".disabled"));
    }

    [Fact]
    public void SetEnabled_Folder_RenamesEveryDll_AndLeavesOtherFiles()
    {
        var game = MakeGame();
        var dir = Path.Combine(game, "BepInEx", "plugins", "Pack");
        WriteAssembly(Path.Combine(dir, "A.dll"), "A", ("a", "A", "1"));
        WriteAssembly(Path.Combine(dir, "sub", "B.dll"), "B");
        File.WriteAllText(Path.Combine(dir, "settings.json"), "{}");

        var r = PluginManager.SetEnabled(PluginManager.Scan(game).Single(), false);
        Assert.Equal(2, r.Renamed);
        Assert.True(File.Exists(Path.Combine(dir, "A.dll.disabled")));
        Assert.True(File.Exists(Path.Combine(dir, "sub", "B.dll.disabled")));
        Assert.True(File.Exists(Path.Combine(dir, "settings.json")));
        Assert.Equal(PluginState.Disabled, PluginManager.Scan(game).Single().State);
    }

    [Fact]
    public void SetEnabled_Partial_AndNameCollisions_AreReportedNotForced()
    {
        var game = MakeGame();
        var dir = Path.Combine(game, "BepInEx", "plugins", "Pack");
        WriteAssembly(Path.Combine(dir, "A.dll"), "A");
        WriteAssembly(Path.Combine(dir, "B.dll.disabled"), "B");
        var item = PluginManager.Scan(game).Single();
        Assert.Equal(PluginState.Mixed, item.State);
        Assert.Equal("Partly disabled", item.StateText);

        // A.dll.disabled already exists -> the rename of A.dll is refused and reported
        File.WriteAllText(Path.Combine(dir, "A.dll.disabled"), "other");
        var r = PluginManager.SetEnabled(item, false);
        Assert.Equal(0, r.Renamed);
        Assert.Single(r.Failed);
        Assert.Equal("other", File.ReadAllText(Path.Combine(dir, "A.dll.disabled")));
        Assert.True(File.Exists(Path.Combine(dir, "A.dll")));
    }

    [Fact]
    public void SetEnabled_LockedFile_IsReportedNotThrown()
    {
        var game = MakeGame();
        var dll = Path.Combine(game, "BepInEx", "plugins", "Busy.dll");
        WriteAssembly(dll, "Busy");
        var item = PluginManager.Scan(game).Single();
        using var hold = new FileStream(dll, FileMode.Open, FileAccess.Read, FileShare.None);   // like a running game that loaded it
        var r = PluginManager.SetEnabled(item, false);
        Assert.Equal(0, r.Renamed);
        Assert.Single(r.Failed);
    }

    // ---------- delete ----------

    [Fact]
    public void Delete_RemovesFileOrWholeFolder_AndUsesTheGivenDeleter()
    {
        var game = MakeGame();
        WriteAssembly(Path.Combine(game, "BepInEx", "plugins", "Loose.dll"), "Loose");
        WriteAssembly(Path.Combine(game, "BepInEx", "plugins", "Pack", "A.dll"), "A");
        File.WriteAllText(Path.Combine(game, "BepInEx", "plugins", "Pack", "cfg.json"), "{}");
        var items = PluginManager.Scan(game).ToDictionary(i => i.Name);

        var seen = new List<string>();
        PluginManager.Delete(game, items["Loose.dll"], seen.Add);                 // custom deleter: nothing is removed by Core
        Assert.Equal(new[] { items["Loose.dll"].FullPath }, seen);
        Assert.True(File.Exists(items["Loose.dll"].FullPath));

        PluginManager.Delete(game, items["Loose.dll"]);
        PluginManager.Delete(game, items["Pack"]);
        Assert.Empty(PluginManager.Scan(game));
        Assert.False(Directory.Exists(Path.Combine(game, "BepInEx", "plugins", "Pack")));
        Assert.True(Directory.Exists(Path.Combine(game, "BepInEx", "plugins")));  // the plugins folder itself stays
    }

    [Fact]
    public void Delete_RefusesPathsOutsidePluginFolders()
    {
        var game = MakeGame();
        File.WriteAllText(Path.Combine(game, "Game.exe"), "x");
        var evil = new PluginItem { Name = "Game.exe", Kind = PluginKind.Plugin, IsFolder = false, FullPath = Path.Combine(game, "Game.exe"), RelativePath = "Game.exe", Dlls = new List<PluginDll>() };
        Assert.Throws<InvalidOperationException>(() => PluginManager.Delete(game, evil));
        var root = new PluginItem { Name = "plugins", Kind = PluginKind.Plugin, IsFolder = true, FullPath = Path.Combine(game, "BepInEx", "plugins"), RelativePath = "BepInEx/plugins", Dlls = new List<PluginDll>() };
        Assert.Throws<InvalidOperationException>(() => PluginManager.Delete(game, root));   // never the whole plugins folder
        Assert.True(File.Exists(Path.Combine(game, "Game.exe")));
    }

    // ---------- add ----------

    [Fact]
    public void Add_CopiesDll_CreatesPluginsFolder_AndShowsUpInScan()
    {
        var game = P("Fresh");
        Directory.CreateDirectory(Path.Combine(game, "BepInEx"));          // BepInEx without a plugins folder yet
        var src = P("incoming", "New.dll");
        WriteAssembly(src, "New", ("com.n", "New Mod", "5.0"));

        var plan = PluginManager.PlanAdd(game, src);
        Assert.False(plan.WillReplace);
        Assert.Equal("BepInEx/plugins/New.dll", plan.Targets.Single());
        PluginManager.Add(plan, overwrite: false);

        Assert.True(File.Exists(src));                                      // copied, not moved
        Assert.Equal("New Mod", PluginManager.Scan(game).Single().PluginNames);
    }

    [Fact]
    public void Add_Folder_CopiesTheWholeTree()
    {
        var game = MakeGame();
        WriteAssembly(P("incoming", "Cool", "Cool.dll"), "Cool", ("c", "Cool", "1"));
        Directory.CreateDirectory(P("incoming", "Cool", "assets"));
        File.WriteAllText(P("incoming", "Cool", "assets", "x.bin"), "1");
        var plan = PluginManager.PlanAdd(game, P("incoming", "Cool"));
        Assert.Equal(new[] { "BepInEx/plugins/Cool" }, plan.Targets);
        Assert.Equal(2, plan.FileCount);                                    // the dll and the asset file
        PluginManager.Add(plan, false);
        Assert.True(File.Exists(Path.Combine(game, "BepInEx", "plugins", "Cool", "assets", "x.bin")));
        Assert.Equal("Cool", PluginManager.Scan(game).Single().Name);
    }

    [Fact]
    public void Add_ExistingNeedsOverwrite_AndReplacesDisabledTwin()
    {
        var game = MakeGame();
        var plugins = Path.Combine(game, "BepInEx", "plugins");
        WriteAssembly(Path.Combine(plugins, "X.dll"), "X", ("x", "X old", "1"));
        WriteAssembly(P("incoming", "X.dll"), "X", ("x", "X new", "2"));

        var plan = PluginManager.PlanAdd(game, P("incoming", "X.dll"));
        Assert.True(plan.WillReplace);
        Assert.Throws<IOException>(() => PluginManager.Add(plan, overwrite: false));
        Assert.Equal("X old", PluginManager.Scan(game).Single().PluginNames);   // untouched
        PluginManager.Add(plan, overwrite: true);
        Assert.Equal("X new", PluginManager.Scan(game).Single().PluginNames);

        // a disabled copy of the same plugin counts as existing, and is replaced (not duplicated) when overwriting
        PluginManager.SetEnabled(PluginManager.Scan(game).Single(), false);
        File.Delete(Path.Combine(plugins, "X.dll"));
        File.Move(Path.Combine(plugins, "X.dll.disabled"), Path.Combine(plugins, "X.dll.disabled"));
        var plan2 = PluginManager.PlanAdd(game, P("incoming", "X.dll"));
        Assert.Single(plan2.DisabledCopies);
        Assert.Throws<IOException>(() => PluginManager.Add(plan2, false));
        PluginManager.Add(plan2, true);
        Assert.False(File.Exists(Path.Combine(plugins, "X.dll.disabled")));
        Assert.Equal(PluginState.Enabled, PluginManager.Scan(game).Single().State);
    }

    [Fact]
    public void PlanAdd_RejectsNonPlugins_AndMissingBepInEx()
    {
        var game = MakeGame();
        File.WriteAllText(P("readme.txt"), "x");
        Directory.CreateDirectory(P("emptydir"));
        Assert.Throws<InvalidDataException>(() => PluginManager.PlanAdd(game, P("readme.txt")));
        Assert.Throws<InvalidDataException>(() => PluginManager.PlanAdd(game, P("emptydir")));
        Assert.Throws<FileNotFoundException>(() => PluginManager.PlanAdd(game, P("nope.dll")));
        WriteAssembly(P("ok.dll"), "ok");
        Assert.Throws<InvalidOperationException>(() => PluginManager.PlanAdd(MakeGameWithout(), P("ok.dll")));
    }

    string MakeGameWithout() { var g = P("NoBep"); Directory.CreateDirectory(g); return g; }

    [Fact]
    public void PlanAdd_RejectsAFileThatIsAlreadyInPlace()
    {
        var game = MakeGame();
        var dll = Path.Combine(game, "BepInEx", "plugins", "In.dll");
        WriteAssembly(dll, "In");
        Assert.Throws<InvalidOperationException>(() => PluginManager.PlanAdd(game, dll));
    }

    // ---------- uninstall of ModKit packages cleans disabled copies ----------

    [Fact]
    public void UnityExplorerInstaller_Uninstall_AlsoRemovesTheDisabledCopyOfItsFiles()
    {
        var game = MakeGame();
        var zip = P("ut.zip");
        WriteAssembly(P("src", "UniTweak.dll"), "UniTweak");
        using (var z = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
            z.CreateEntryFromFile(P("src", "UniTweak.dll"), "UniTweak/UniTweak.dll");
        var inst = new UnityExplorerInstaller(package: UniTweakSource.Package);
        using (var plan = inst.Plan(zip, game)) inst.Install(plan, game, "v1", "a", "r");

        PluginManager.SetEnabled(PluginManager.Scan(game).Single(), false);     // UniTweak.dll -> UniTweak.dll.disabled
        Assert.Equal(1, inst.Uninstall(game));
        Assert.Empty(Directory.GetFiles(Path.Combine(game, "BepInEx"), "*", SearchOption.AllDirectories));   // nothing left behind
    }
}
