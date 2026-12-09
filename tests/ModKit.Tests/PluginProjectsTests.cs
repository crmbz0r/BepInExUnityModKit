using ModKit.Core;
using ModKit.Core.Projects;
using Xunit;

namespace ModKit.Tests;

public sealed class PluginProjectsTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "modkit_projects_" + Guid.NewGuid().ToString("N"));

    public PluginProjectsTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    string MakeProject(string relative, string projectTxt, string tfm = "net472", bool script = true)
    {
        var dir = Path.Combine(_root, relative);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "project.txt"), projectTxt);
        File.WriteAllText(Path.Combine(dir, "Plugin.csproj"), $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>{tfm}</TargetFramework></PropertyGroup></Project>");
        File.WriteAllText(Path.Combine(dir, "Plugin.cs"), "// plugin");
        if (script) File.WriteAllText(Path.Combine(dir, "build-and-deploy.ps1"), "# script");
        return dir;
    }

    [Fact]
    public void Read_TakesNameVersionAndGameFromProjectTxt()
    {
        var game = Path.Combine(_root, "Games", "Example Game");
        Directory.CreateDirectory(game);
        var dir = MakeProject("ExampleMod", $"ExampleMod\n1.2.3\n{game}\\\n");
        var info = PluginProjectReader.Read(dir);
        Assert.True(info.Exists);
        Assert.Equal("ExampleMod", info.Name);
        Assert.Equal("1.2.3", info.Version);
        Assert.Equal(game, info.GameFolder);
        Assert.Equal("Example Game", info.GameName);
        Assert.Equal(ScriptingBackend.Mono, info.Backend);
        Assert.True(info.HasBuildScript);
        Assert.NotNull(info.LastModifiedUtc);
        Assert.Equal("Not built", info.Status);
    }

    [Fact]
    public void Read_FallsBackToGamePathTxtInAParentFolder()
    {
        File.WriteAllText(Path.Combine(_root, "gamepath.txt"), @"X:\Games\Example Game" + "\n");
        var dir = MakeProject(Path.Combine("Mods", "Other"), "Other\n0.1.0\n");
        var info = PluginProjectReader.Read(dir);
        Assert.Equal(@"X:\Games\Example Game", info.GameFolder);
        Assert.Equal("Game folder missing", info.Status);
    }

    [Fact]
    public void Read_MissingFolder_IsReportedNotThrown()
    {
        var info = PluginProjectReader.Read(Path.Combine(_root, "Gone"));
        Assert.False(info.Exists);
        Assert.Equal("Gone", info.Name);
        Assert.Equal("Folder missing", info.Status);
    }

    [Theory]
    [InlineData("net472", ScriptingBackend.Mono)]
    [InlineData("net35", ScriptingBackend.Mono)]
    [InlineData("netstandard2.0", ScriptingBackend.Mono)]
    [InlineData("net6.0", ScriptingBackend.IL2CPP)]
    public void BackendFromCsproj_UsesTheTargetFramework(string tfm, ScriptingBackend expected)
    {
        var dir = MakeProject("B_" + tfm.Replace('.', '_'), "B\n1.0.0\n", tfm);
        Assert.Equal(expected, PluginProjectReader.BackendFromCsproj(Path.Combine(dir, "Plugin.csproj")));
    }

    [Fact]
    public void Status_ComparesBuildTimeWithSourceChanges()
    {
        var dir = MakeProject("Built", "Built\n1.0.0\n" + _root + "\n");
        var dll = Path.Combine(dir, "bin", "Release", "net472", "Built.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(dll)!);
        File.WriteAllText(dll, "x");
        foreach (var f in Directory.GetFiles(dir)) File.SetLastWriteTimeUtc(f, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(dll, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal("Built", PluginProjectReader.Read(dir).Status);

        File.SetLastWriteTimeUtc(Path.Combine(dir, "Plugin.cs"), new DateTime(2026, 1, 3, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal("Changed since build", PluginProjectReader.Read(dir).Status);
    }

    [Fact]
    public void LastSourceChange_IgnoresBinObjAndGeneratedFiles()
    {
        var dir = MakeProject("Ign", "Ign\n1.0.0\n");
        var old = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        foreach (var f in Directory.GetFiles(dir)) File.SetLastWriteTimeUtc(f, old);
        Directory.CreateDirectory(Path.Combine(dir, "obj"));
        File.WriteAllText(Path.Combine(dir, "obj", "x.cs"), "new");
        File.WriteAllText(Path.Combine(dir, "PluginInfo.g.cs"), "new");
        Assert.Equal(old, PluginProjectReader.LastSourceChange(dir));
    }

    [Fact]
    public void FindProjects_SearchesTwoLevelsAndSkipsBin()
    {
        MakeProject("A", "A\n1.0.0\n");
        MakeProject(Path.Combine("Game1", "B"), "B\n1.0.0\n");
        MakeProject(Path.Combine("Game1", "Deep", "C"), "C\n1.0.0\n");   // 3 levels: not found
        MakeProject(Path.Combine("bin", "D"), "D\n1.0.0\n");
        Directory.CreateDirectory(Path.Combine(_root, "NoCsproj"));
        File.WriteAllText(Path.Combine(_root, "NoCsproj", "project.txt"), "x");

        var found = PluginProjectReader.FindProjects(_root).Select(Path.GetFileName).OrderBy(n => n).ToList();
        Assert.Equal(new[] { "A", "B" }, found);
        Assert.Single(PluginProjectReader.FindProjects(Path.Combine(_root, "A")));   // the root itself can be the project
    }

    [Fact]
    public void Store_AddRemoveIsCaseInsensitive_AndRoundTrips()
    {
        var a = MakeProject("Alpha", "Alpha\n1.0.0\n");
        var b = MakeProject("Beta", "Beta\n1.0.0\n");
        var store = new PluginProjectStore();
        Assert.True(store.Add(a));
        Assert.False(store.Add(a.ToUpperInvariant() + Path.DirectorySeparatorChar));
        Assert.True(store.Add(b));
        Assert.True(store.Add(Path.Combine(_root, "Missing")));

        File.SetLastWriteTimeUtc(Path.Combine(a, "Plugin.cs"), DateTime.UtcNow.AddMinutes(5));   // Alpha changed last
        var all = store.ReadAll();
        Assert.Equal(new[] { "Alpha", "Beta", "Missing" }, all.Select(i => i.Name));

        var file = Path.Combine(_root, "projects.json");
        store.Save(file);
        Assert.True(PluginProjectStore.Exists(file));
        var loaded = PluginProjectStore.Load(file);
        Assert.Equal(3, loaded.Projects.Count);
        Assert.True(loaded.Remove(b.ToUpperInvariant()));
        Assert.True(Directory.Exists(b));   // removing from the list never touches the folder
        Assert.Equal(2, loaded.Projects.Count);
    }

    [Fact]
    public void ScaffoldedProject_IsRecognized()
    {
        var o = new ScaffoldOptions { GameFolder = @"X:\Games\Example Game", OutputFolder = _root, PluginName = "Example Mod", Backend = ScriptingBackend.Mono, Author = "Someone" };
        o.Guid = PluginScaffolder.SuggestGuid(o.Author, o.PluginName);
        PluginScaffolder.Generate(o);
        var dir = Path.Combine(_root, "ExampleMod");
        Assert.True(PluginProjectReader.IsProjectFolder(dir));
        var info = PluginProjectReader.Read(dir);
        Assert.Equal("ExampleMod", info.Name);
        Assert.Equal("1.0.0", info.Version);
        Assert.Equal(ScriptingBackend.Mono, info.Backend);
        Assert.True(info.HasBuildScript);
    }
}
