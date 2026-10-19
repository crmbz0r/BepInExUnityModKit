using System.Reflection;
using ModKit.Core;
using ModKit.Core.UnityExplorer;
using Xunit;

namespace ModKit.Tests;

public sealed class VersionAndReferenceTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "modkit_vr_" + Guid.NewGuid().ToString("N"));
    public VersionAndReferenceTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    // A real managed DLL with known attributes: the test assembly itself.
    static readonly Assembly Self = typeof(VersionAndReferenceTests).Assembly;
    static string SelfInfo => Self.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
    static string SelfFile => Self.GetCustomAttribute<AssemblyFileVersionAttribute>()!.Version;

    string Put(string rel, string? copyFrom = null)
    {
        var p = Path.Combine(new[] { _root }.Concat(rel.Split('/')).ToArray());
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        if (copyFrom != null) File.Copy(copyFrom, p, true); else File.WriteAllText(p, "not a pe file");
        return p;
    }

    [Fact]
    public void Reader_ReadsMetadataVersions()
    {
        var v = AssemblyVersionReader.Read(Put("a/Lib.dll", Self.Location))!;
        Assert.Equal(Self.GetName().Name, v.AssemblyName);
        Assert.Equal(Self.GetName().Version, v.AssemblyVersion);
        Assert.Equal(SelfFile, v.FileVersion);
        Assert.Equal(SelfInfo, v.ProductVersion);
        var plus = SelfInfo.IndexOf('+');
        Assert.Equal(plus > 0 ? SelfInfo[..plus] : SelfInfo, v.BestVersion);
        Assert.Null(AssemblyVersionReader.Read(Put("a/Broken.dll")));
        Assert.Null(AssemblyVersionReader.Read(Path.Combine(_root, "missing.dll")));
        Assert.Equal("4.13.6", new DllVersionInfo("x", null, null, "4.13.6.0", "4.13.6+abc123", null).BestVersion);
        Assert.Equal("4.13.6.0", new DllVersionInfo("x", null, null, "4.13.6.0", null, null).BestVersion);
    }

    [Fact]
    public void Detector_FindsManualInstall_WithVersionsFromFiles()
    {
        Put("Game/BepInEx/plugins/sinai-dev-UnityExplorer/UnityExplorer.BIE5.Mono.dll", Self.Location);
        Put("Game/BepInEx/plugins/sinai-dev-UnityExplorer/UniverseLib.Mono.dll", Self.Location);
        Put("Game/BepInEx/plugins/OtherMod/UniverseLib.Mono.dll", Self.Location);    // UniverseLib alone is not UnityExplorer
        var game = Path.Combine(_root, "Game");
        var found = UnityExplorerDetector.Find(game);
        var d = Assert.Single(found);
        Assert.Equal(Path.Combine("BepInEx", "plugins", "sinai-dev-UnityExplorer"), d.FolderRelative);
        Assert.Equal(new AssemblyVersionReaderProbe().Best, d.Version);
        Assert.Single(d.UniverseLib);
        Assert.Contains("UnityExplorer " + d.Version + " (UnityExplorer.BIE5.Mono.dll)", d.Describe());

        // Files from the ModKit manifest are excluded
        Assert.Empty(UnityExplorerDetector.Find(game, new[] { "BepInEx/plugins/sinai-dev-UnityExplorer/UnityExplorer.BIE5.Mono.dll" }));

        // A second copy elsewhere is reported separately; unreadable DLLs still count but without a version
        Put("Game/BepInEx/plugins/UE-old/UnityExplorer.BIE5.Mono.dll");
        found = UnityExplorerDetector.Find(game);
        Assert.Equal(2, found.Count);
        Assert.Null(found.Single(f => f.FolderRelative.EndsWith("UE-old")).Version);
        Assert.Contains("(no version info)", found.Single(f => f.FolderRelative.EndsWith("UE-old")).Describe());
        Assert.Empty(UnityExplorerDetector.Find(Path.Combine(_root, "NoGame")));
    }

    sealed class AssemblyVersionReaderProbe
    {
        public string Best { get; } = AssemblyVersionReader.Read(Self.Location)!.BestVersion!;
    }

    [Theory]
    [InlineData("4.13.6", "v4.13.6", false)]
    [InlineData("4.13.6.0", "v4.13.6", false)]
    [InlineData("4.13.5", "v4.13.6", true)]
    [InlineData("4.13.6", "v4.14.0", true)]
    public void UpdateCheck_FileVersionsVsTags(string installed, string latest, bool expected) =>
        Assert.Equal(expected, UnityExplorerReleases.IsUpdateAvailable(installed, latest));

    // ======================= Scaffolder references =======================

    [Fact]
    public void Mono_ListsAllDlls_DefaultsFirst_FrameworkFlagged()
    {
        foreach (var f in new[] { "BepInEx/core/BepInEx.dll", "BepInEx/core/0Harmony.dll", "BepInEx/core/Mono.Cecil.dll",
                     "Game_Data/Managed/UnityEngine.dll", "Game_Data/Managed/UnityEngine.CoreModule.dll", "Game_Data/Managed/Assembly-CSharp.dll",
                     "Game_Data/Managed/UnityEngine.UI.dll", "Game_Data/Managed/mscorlib.dll", "Game_Data/Managed/System.Core.dll",
                     "BepInEx/plugins/ConfigManager/ConfigurationManager.dll" })
            Put("MonoGame/" + f);
        Put("MonoGame/Game.exe");
        var game = Path.Combine(_root, "MonoGame");
        var list = PluginScaffolder.ListAvailableReferences(game, ScriptingBackend.Mono);

        Assert.Equal(new[] { "BepInEx", "0Harmony", "UnityEngine", "UnityEngine.CoreModule", "Assembly-CSharp" }, list.Where(c => c.IsDefault).Select(c => c.Name));
        Assert.True(list.Take(5).All(c => c.IsDefault && c.Found));
        Assert.Equal(new[] { "Mono.Cecil", "mscorlib", "System.Core", "UnityEngine.UI", "ConfigurationManager" }, list.Skip(5).Select(c => c.Name));
        Assert.Equal(10, list.Count);                                                       // no duplicates of the defaults
        Assert.True(list.Single(c => c.Name == "mscorlib").IsFramework);
        Assert.False(list.Single(c => c.Name == "Mono.Cecil").IsFramework);                 // only Managed counts as framework
        Assert.Equal(PluginScaffolder.GroupPlugins, list.Single(c => c.Name == "ConfigurationManager").Group);
        Assert.Equal(@"BepInEx\plugins\ConfigManager\ConfigurationManager.dll", list.Single(c => c.Name == "ConfigurationManager").RelativePath);
        Assert.Equal(PluginScaffolder.GroupManaged, list.Single(c => c.Name == "UnityEngine").Group);
    }

    [Fact]
    public void Il2Cpp_ListsInteropAndKeepsMissingDefaults()
    {
        Put("CppGame/BepInEx/core/BepInEx.Core.dll");
        Put("CppGame/BepInEx/interop/Il2CppSystem.dll");
        Put("CppGame/BepInEx/interop/Assembly-CSharp.dll");
        var list = PluginScaffolder.ListAvailableReferences(Path.Combine(_root, "CppGame"), ScriptingBackend.IL2CPP);
        Assert.Equal(8, list.Count(c => c.IsDefault));
        Assert.False(list.Single(c => c.Name == "0Harmony").Found);                         // missing default stays listed
        Assert.True(list.Single(c => c.Name == "Assembly-CSharp").IsDefault);
        var extra = Assert.Single(list, c => !c.IsDefault);
        Assert.Equal(("Il2CppSystem", PluginScaffolder.GroupInterop), (extra.Name, extra.Group));
    }

    [Fact]
    public void Generate_UsesSelectedReferences_AndSkipsDuplicateNames()
    {
        var o = new ScaffoldOptions
        {
            GameFolder = @"C:\Games\X", OutputFolder = Path.Combine(_root, "out"), PluginName = "RefMod", Backend = ScriptingBackend.Mono,
            References = new()
            {
                new("BepInEx", @"BepInEx\core\BepInEx.dll", true, true),
                new("0Harmony", @"BepInEx\core\0Harmony.dll", true, true),
                new("UnityEngine.UI", @"X_Data\Managed\UnityEngine.UI.dll", false, true),
                new("ConfigurationManager", @"BepInEx\plugins\CM\ConfigurationManager.dll", false, true),
                new("0Harmony", @"BepInEx\plugins\Old\0Harmony.dll", false, true),
            }
        };
        var csproj = File.ReadAllText(PluginScaffolder.Generate(o).Single(f => f.EndsWith(".csproj")));
        Assert.Contains(@"<Reference Include=""UnityEngine.UI""><HintPath>$(GameDir)\X_Data\Managed\UnityEngine.UI.dll</HintPath>", csproj);
        Assert.Contains(@"<HintPath>$(GameDir)\BepInEx\plugins\CM\ConfigurationManager.dll</HintPath>", csproj);
        Assert.DoesNotContain("Assembly-CSharp", csproj);                                   // unchecked default is not written
        Assert.Contains(@"skipped duplicate assembly name 0Harmony: $(GameDir)\BepInEx\plugins\Old\0Harmony.dll", csproj);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(csproj, @"<Reference Include=""0Harmony"""));
    }
}
