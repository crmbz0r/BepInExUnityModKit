using ModKit.Core;
using ModKit.Core.Dump;
using Xunit;

namespace ModKit.Tests;

public class GeneratorTests
{
    static DumpType Pc() => DumpParser.ParseFile(Path.Combine(AppContext.BaseDirectory, "TestData", "sample_dump.cs.txt"))
        .Types.Single(t => t.Name == "PlayerController");
    static DumpMember M(string n) => Pc().Members.First(m => m.Name == n);

    [Fact]
    public void PrefixHasInstanceParamsAndResult()
    {
        var s = SnippetGenerator.HarmonyPatch(M("TryGetItem"), prefix: true);
        Assert.Contains("[HarmonyPatch(typeof(Game.Player.PlayerController), nameof(Game.Player.PlayerController.TryGetItem), new[] { typeof(string), typeof(int), typeof(Dictionary<string, int>) }, new[] { ArgumentType.Normal, ArgumentType.Out, ArgumentType.Ref })]", s);
        Assert.Contains("Prefix(Game.Player.PlayerController __instance, string id, ref int count, ref Dictionary<string, int> cache, ref bool __result)", s);
        Assert.Contains("return true", s);
    }

    [Fact]
    public void StaticPostfixHasNoInstance()
    {
        var s = SnippetGenerator.HarmonyPatch(M("FindPlayer"), prefix: false);
        Assert.DoesNotContain("__instance", s);
        Assert.Contains("Postfix(string name, ref Game.Player.PlayerController __result)", s.Replace("ref PlayerController", "ref Game.Player.PlayerController"));
    }

    [Fact]
    public void ConstructorAndPropertyTargets()
    {
        Assert.Contains("MethodType.Constructor, new System.Type[0]", SnippetGenerator.HarmonyPatch(M(".ctor"), true));
        Assert.Contains("MethodType.Getter", SnippetGenerator.HarmonyPatch(M("IsDead"), false));
        Assert.Contains("ref bool __result", SnippetGenerator.HarmonyPatch(M("IsDead"), false));
    }

    [Fact]
    public void MemberUsage_PicksCallForMethods_AndAccessForFieldsAndProperties()
    {
        Assert.Equal(SnippetGenerator.MethodCall(M("TakeDamage")), SnippetGenerator.MemberUsage(M("TakeDamage")));
        Assert.Equal(SnippetGenerator.FieldAccess(M("health")), SnippetGenerator.MemberUsage(M("health")));
        Assert.Equal(SnippetGenerator.FieldAccess(M("IsDead")), SnippetGenerator.MemberUsage(M("IsDead")));
        Assert.Contains("instance.TakeDamage(amount, type);", SnippetGenerator.MemberUsage(M("TakeDamage")));
        Assert.Contains("instance.health", SnippetGenerator.MemberUsage(M("health")));
    }

    [Fact]
    public void FieldAccessAndMethodCall_FallBackToEachOther_SoTwoButtonsWouldCopyTheSame()
    {
        // Documents why the dump.cs Browser has a single usage button: for any member both generators yield the same text
        // (on IL2CPP, FieldAccess used to produce a bogus "instance.Method = value;" for methods).
        foreach (var name in new[] { "TakeDamage", "FindPlayer", "health", "Instance", "IsDead" })
            Assert.Equal(SnippetGenerator.FieldAccess(M(name)), SnippetGenerator.MethodCall(M(name)));
        Assert.DoesNotContain("instance.TakeDamage = value", SnippetGenerator.FieldAccess(M("TakeDamage")));
    }

    [Fact]
    public void UsageLabel_FollowsTheSelectedMember()
    {
        Assert.Equal("Method call", SnippetGenerator.UsageLabel(M("TakeDamage")));
        Assert.Equal("Field/Prop access", SnippetGenerator.UsageLabel(M("health")));
        Assert.Equal("Field/Prop access", SnippetGenerator.UsageLabel(M("IsDead")));
        Assert.Equal("Access / call", SnippetGenerator.UsageLabel(null));
    }

    [Fact]
    public void FieldAndCallSnippets()
    {
        Assert.Contains("instance.health", SnippetGenerator.FieldAccess(M("health")));
        Assert.Contains("Game.Player.PlayerController.Instance", SnippetGenerator.FieldAccess(M("Instance")));
        Assert.Contains("instance.TakeDamage(amount, type);", SnippetGenerator.MethodCall(M("TakeDamage")));
        Assert.Contains("PlayerController result = Game.Player.PlayerController.FindPlayer(name);", SnippetGenerator.MethodCall(M("FindPlayer")));
        Assert.StartsWith("// RVA: 0x1A2C00", SnippetGenerator.RawAddress(M("TakeDamage")));
    }

    [Fact]
    public void GenericOwnerUsesOpenTypeof()
    {
        var reg = DumpParser.ParseFile(Path.Combine(AppContext.BaseDirectory, "TestData", "sample_dump.cs.txt")).Types.Single(t => t.Name.StartsWith("Registry"));
        Assert.Equal("Game.Data.Registry<,>", SnippetGenerator.TypeOfName(reg));
    }

    [Fact]
    public void ScaffolderGeneratesProjects()
    {
        var dir = Path.Combine(Path.GetTempPath(), "modkit_scaffold_" + Guid.NewGuid().ToString("N"));
        foreach (var backend in new[] { ScriptingBackend.IL2CPP, ScriptingBackend.Mono })
        {
            var o = new ScaffoldOptions { GameFolder = @"C:\Games\Test", OutputFolder = Path.Combine(dir, backend.ToString()), PluginName = "My Cool Mod", Backend = backend, Author = "Alex" };
            o.Guid = PluginScaffolder.SuggestGuid(o.Author, o.PluginName);
            var files = PluginScaffolder.Generate(o);
            Assert.Equal("com.alex.mycoolmod", o.Guid);
            var csproj = File.ReadAllText(files.Single(f => f.EndsWith(".csproj")));
            var plugin = File.ReadAllText(files.Single(f => f.EndsWith("Plugin.cs")));
            var ps1 = File.ReadAllText(files.Single(f => f.EndsWith(".ps1")));
            var projectTxt = File.ReadAllText(files.Single(f => f.EndsWith("project.txt")));
            Assert.Equal("MyCoolMod\n1.0.0\nC:\\Games\\Test\n", projectTxt);
            Assert.Contains("[BepInPlugin(PluginGuid, PluginInfo.Name, PluginInfo.Version)]", plugin);
            Assert.Contains("public const string PluginGuid = \"com.alex.mycoolmod\";", plugin);
            // Generic parts: no game path or plugin name baked into the csproj build setup or the script
            Assert.Contains("GENERIC BUILD SETUP", csproj);
            Assert.Contains("project.txt", csproj);
            Assert.DoesNotContain(@"C:\Games\Test", csproj);
            Assert.DoesNotContain("<AssemblyName>", csproj);
            Assert.Contains("-match \"project\\.txt\"", ps1);
            Assert.DoesNotContain("MyCoolMod", ps1);
            Assert.Contains(files, f => f.EndsWith(".gitignore"));
            if (backend == ScriptingBackend.IL2CPP)
            {
                Assert.Contains("<TargetFramework>net6.0</TargetFramework>", csproj);
                Assert.Contains("BepInEx.Unity.IL2CPP.dll", csproj);
                Assert.Contains(": BasePlugin", plugin);
                Assert.Contains("public override void Load()", plugin);
            }
            else
            {
                Assert.Contains("<TargetFramework>net472</TargetFramework>", csproj);
                Assert.Contains(@"BepInEx\core\BepInEx.dll", csproj);
                Assert.Contains(": BaseUnityPlugin", plugin);
                Assert.Contains("private void Awake()", plugin);
            }
        }
        Directory.Delete(dir, true);
    }
}
