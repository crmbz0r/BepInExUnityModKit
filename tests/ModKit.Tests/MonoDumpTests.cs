using Mono.Cecil;
using Mono.Cecil.Cil;
using ModKit.Core;
using ModKit.Core.Dump;
using ModKit.Core.Dumper;
using ModKit.Core.MonoDump;
using Xunit;
using MethodAttributes = Mono.Cecil.MethodAttributes;
using TypeAttributes = Mono.Cecil.TypeAttributes;
using FieldAttributes = Mono.Cecil.FieldAttributes;
using ParameterAttributes = Mono.Cecil.ParameterAttributes;
using PropertyAttributes = Mono.Cecil.PropertyAttributes;

namespace ModKit.Tests;

/// <summary>Mono dump.cs generator: builds a tiny game assembly with Cecil, dumps it and parses it with the real DumpParser.</summary>
public sealed class MonoDumpTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "modkit_mono_" + Guid.NewGuid().ToString("N"));
    public MonoDumpTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }
    string P(params string[] parts) => Path.Combine(new[] { _root }.Concat(parts).ToArray());

    // ======================= Test assembly =======================

    static MethodDefinition Method(ModuleDefinition mod, string name, MethodAttributes attrs, TypeReference ret, params (string Name, TypeReference Type)[] ps)
    {
        var m = new MethodDefinition(name, attrs, ret);
        foreach (var (n, t) in ps) m.Parameters.Add(new ParameterDefinition(n, ParameterAttributes.None, t));
        if (!attrs.HasFlag(MethodAttributes.Abstract)) m.Body.GetILProcessor().Emit(OpCodes.Ret);
        return m;
    }

    const MethodAttributes Pub = MethodAttributes.Public | MethodAttributes.HideBySig;
    const MethodAttributes Accessor = Pub | MethodAttributes.SpecialName;

    /// <summary>Writes Assembly-CSharp.dll covering classes, struct, enum, interface, generics, nesting, consts, properties, indexer, ref/out/params.</summary>
    static void BuildGameAssembly(string path)
    {
        var asm = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("Assembly-CSharp", new Version(1, 0)), "Assembly-CSharp.dll", ModuleKind.Dll);
        var mod = asm.MainModule;
        var ts = mod.TypeSystem;
        var valueType = mod.ImportReference(typeof(ValueType));
        var enumType = mod.ImportReference(typeof(Enum));

        // interface IDamageable { void Damage(int amount); }
        var iface = new TypeDefinition("Game", "IDamageable", TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
        iface.Methods.Add(Method(mod, "Damage", Pub | MethodAttributes.Abstract | MethodAttributes.Virtual | MethodAttributes.NewSlot, ts.Void, ("amount", ts.Int32)));
        mod.Types.Add(iface);

        // public abstract class Base { public abstract void Tick(float dt); protected virtual void OnSpawn() { } }
        var bas = new TypeDefinition("Game", "Base", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Class, ts.Object);
        bas.Methods.Add(Method(mod, "Tick", Pub | MethodAttributes.Abstract | MethodAttributes.Virtual | MethodAttributes.NewSlot, ts.Void, ("dt", ts.Single)));
        bas.Methods.Add(Method(mod, "OnSpawn", MethodAttributes.Family | MethodAttributes.HideBySig | MethodAttributes.Virtual | MethodAttributes.NewSlot, ts.Void));
        mod.Types.Add(bas);

        // public enum State { Idle = 0, Run = 1 }
        var state = new TypeDefinition("Game", "State", TypeAttributes.Public | TypeAttributes.Sealed, enumType);
        state.Fields.Add(new FieldDefinition("value__", FieldAttributes.Public | FieldAttributes.SpecialName | FieldAttributes.RTSpecialName, ts.Int32));
        foreach (var (n, v) in new[] { ("Idle", 0), ("Run", 1) })
            state.Fields.Add(new FieldDefinition(n, FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal | FieldAttributes.HasDefault, state) { Constant = v });
        mod.Types.Add(state);

        // public sealed class Player : Base, IDamageable
        var player = new TypeDefinition("Game", "Player", TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.Class, bas);
        player.Interfaces.Add(new InterfaceImplementation(iface));
        player.Fields.Add(new FieldDefinition("health", FieldAttributes.Public, ts.Int32));
        player.Fields.Add(new FieldDefinition("speed", FieldAttributes.Private, ts.Single));
        player.Fields.Add(new FieldDefinition("Instance", FieldAttributes.Public | FieldAttributes.Static, player));
        player.Fields.Add(new FieldDefinition("MaxHp", FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal | FieldAttributes.HasDefault, ts.Int32) { Constant = 100 });
        player.Fields.Add(new FieldDefinition("Tag", FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal | FieldAttributes.HasDefault, ts.String) { Constant = "a;b \"q\"\n" });
        player.Fields.Add(new FieldDefinition("list", FieldAttributes.Private | FieldAttributes.InitOnly, mod.ImportReference(typeof(List<int>))));
        player.Fields.Add(new FieldDefinition("current", FieldAttributes.Public, state));

        // Level { get; set; }, IsDead { get; }, Secret { private set; }, this[int i] { get; }
        var getLevel = Method(mod, "get_Level", Accessor, ts.Int32);
        var setLevel = Method(mod, "set_Level", Accessor, ts.Void, ("value", ts.Int32));
        var getDead = Method(mod, "get_IsDead", Accessor, ts.Boolean);
        var setSecret = Method(mod, "set_Secret", MethodAttributes.Private | MethodAttributes.HideBySig | MethodAttributes.SpecialName, ts.Void, ("value", ts.String));
        var getItem = Method(mod, "get_Item", Accessor, ts.Int32, ("i", ts.Int32));
        foreach (var m in new[] { getLevel, setLevel, getDead, setSecret, getItem }) player.Methods.Add(m);
        player.Properties.Add(new PropertyDefinition("Level", PropertyAttributes.None, ts.Int32) { GetMethod = getLevel, SetMethod = setLevel });
        player.Properties.Add(new PropertyDefinition("IsDead", PropertyAttributes.None, ts.Boolean) { GetMethod = getDead });
        player.Properties.Add(new PropertyDefinition("Secret", PropertyAttributes.None, ts.String) { SetMethod = setSecret });
        player.Properties.Add(new PropertyDefinition("Item", PropertyAttributes.None, ts.Int32) { GetMethod = getItem });

        player.Methods.Add(Method(mod, ".ctor", Pub | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName, ts.Void));
        player.Methods.Add(Method(mod, ".cctor", MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName, ts.Void));
        player.Methods.Add(Method(mod, "Tick", Pub | MethodAttributes.Virtual, ts.Void, ("dt", ts.Single)));   // override
        player.Methods.Add(Method(mod, "Damage", Pub | MethodAttributes.Virtual | MethodAttributes.NewSlot | MethodAttributes.Final, ts.Void, ("amount", ts.Int32)));
        player.Methods.Add(Method(mod, "Damage", Pub, ts.Void, ("amount", ts.Int32), ("source", ts.String)));   // overload

        var tryGet = Method(mod, "TryGet", Pub, ts.Boolean, ("key", ts.Int32));
        tryGet.Parameters.Add(new ParameterDefinition("value", ParameterAttributes.Out, new ByReferenceType(ts.String)));
        player.Methods.Add(tryGet);
        var swap = Method(mod, "Swap", Pub | MethodAttributes.Static, ts.Void);
        swap.Parameters.Add(new ParameterDefinition("a", ParameterAttributes.None, new ByReferenceType(ts.Int32)));
        swap.Parameters.Add(new ParameterDefinition("b", ParameterAttributes.None, new ByReferenceType(ts.Int32)));
        player.Methods.Add(swap);
        var log = Method(mod, "Log", Pub, ts.Void);
        var argsP = new ParameterDefinition("args", ParameterAttributes.None, new ArrayType(ts.Object));
        argsP.CustomAttributes.Add(new CustomAttribute(mod.ImportReference(typeof(ParamArrayAttribute).GetConstructor(Type.EmptyTypes))));
        log.Parameters.Add(argsP);
        player.Methods.Add(log);
        var spawn = Method(mod, "Spawn", Pub, ts.Void);
        spawn.Parameters.Add(new ParameterDefinition("count", ParameterAttributes.Optional | ParameterAttributes.HasDefault, ts.Int32) { Constant = 3 });
        player.Methods.Add(spawn);
        var get = new MethodDefinition("Get", Pub, ts.Void);
        var gT = new GenericParameter("T", get);
        get.GenericParameters.Add(gT);
        get.ReturnType = gT;
        get.Parameters.Add(new ParameterDefinition("id", ParameterAttributes.None, ts.Int32));
        get.Body.GetILProcessor().Emit(OpCodes.Ret);
        player.Methods.Add(get);
        player.Methods.Add(Method(mod, "Hidden", MethodAttributes.Private | MethodAttributes.HideBySig, ts.Void, ("a", ts.Int32)));

        // nested: public class Player.Stats { public int str; }
        var stats = new TypeDefinition("", "Stats", TypeAttributes.NestedPublic | TypeAttributes.Class, ts.Object);
        stats.Fields.Add(new FieldDefinition("str", FieldAttributes.Public, ts.Int32));
        player.NestedTypes.Add(stats);
        mod.Types.Add(player);

        // public class Container<T> { public T[] items; public void Add(T item) { } public class Node { public T value; } }
        var cont = new TypeDefinition("Game.Data", "Container`1", TypeAttributes.Public | TypeAttributes.Class, ts.Object);
        var cT = new GenericParameter("T", cont);
        cont.GenericParameters.Add(cT);
        cont.Fields.Add(new FieldDefinition("items", FieldAttributes.Public, new ArrayType(cT)));
        cont.Methods.Add(Method(mod, "Add", Pub, ts.Void, ("item", cT)));
        var node = new TypeDefinition("", "Node", TypeAttributes.NestedPublic | TypeAttributes.Class, ts.Object);
        var nT = new GenericParameter("T", node);
        node.GenericParameters.Add(nT);
        node.Fields.Add(new FieldDefinition("value", FieldAttributes.Public, nT));
        cont.NestedTypes.Add(node);
        mod.Types.Add(cont);

        // public struct Vec2 { public float x; public float y; }
        var vec = new TypeDefinition("Game", "Vec2", TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.SequentialLayout, valueType);
        vec.Fields.Add(new FieldDefinition("x", FieldAttributes.Public, ts.Single));
        vec.Fields.Add(new FieldDefinition("y", FieldAttributes.Public, ts.Single));
        mod.Types.Add(vec);

        // public static class Util { public static int Twice(int v) }  +  internal sealed class Secret { private int code; private int Compute() }
        var util = new TypeDefinition("Game", "Util", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.Class, ts.Object);
        util.Methods.Add(Method(mod, "Twice", Pub | MethodAttributes.Static, ts.Int32, ("v", ts.Int32)));
        mod.Types.Add(util);
        var hidden = new TypeDefinition("Game", "SecretThing", TypeAttributes.NotPublic | TypeAttributes.Sealed | TypeAttributes.Class, ts.Object);
        hidden.Fields.Add(new FieldDefinition("code", FieldAttributes.Private, ts.Int32));
        hidden.Methods.Add(Method(mod, "Compute", MethodAttributes.Private | MethodAttributes.HideBySig, ts.Int32, ("seed", ts.Int32)));
        mod.Types.Add(hidden);

        // global-namespace type
        mod.Types.Add(new TypeDefinition("", "GlobalThing", TypeAttributes.Public | TypeAttributes.Class, ts.Object));

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        asm.Write(path);
    }

    static void BuildTinyAssembly(string path, string name, string ns, string typeName)
    {
        var asm = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition(name, new Version(1, 0)), name + ".dll", ModuleKind.Dll);
        asm.MainModule.Types.Add(new TypeDefinition(ns, typeName, TypeAttributes.Public | TypeAttributes.Class, asm.MainModule.TypeSystem.Object));
        asm.Write(path);
    }

    /// <summary>MonoGame/MonoGame.exe + MonoGame_Data/Managed/{Assembly-CSharp, UnityEngine, broken firstpass}.dll</summary>
    string MakeMonoGame(bool brokenFirstpass = false)
    {
        var game = P("games", "MonoGame");
        Directory.CreateDirectory(game);
        File.WriteAllText(Path.Combine(game, "MonoGame.exe"), "MZ");
        var managed = Path.Combine(game, "MonoGame_Data", "Managed");
        BuildGameAssembly(Path.Combine(managed, "Assembly-CSharp.dll"));
        BuildTinyAssembly(Path.Combine(managed, "UnityEngine.dll"), "UnityEngine", "UnityEngine", "MonoBehaviour");
        if (brokenFirstpass) File.WriteAllBytes(Path.Combine(managed, "Assembly-CSharp-firstpass.dll"), new byte[] { 0x4D, 0x5A, 1, 2, 3, 4, 5, 6, 7, 8 });
        return game;
    }

    async Task<(DumpResult Result, DumpIndex Index, string Text)> Dump(string game, bool includeAll = false)
    {
        var gen = new MonoDumpGenerator(() => new DateTime(2026, 10, 14, 12, 30, 0));
        var r = await gen.RunAsync(new MonoDumpRequest(game, "MonoGame", "5.6.4p4", P("Data", "Dumps"), includeAll), _ => { }, null, default);
        Assert.True(r.Success, r.Message);
        return (r, DumpParser.ParseFile(r.DumpCsPath!), File.ReadAllText(r.DumpCsPath!));
    }

    static DumpType T(DumpIndex i, string fullName) => i.Types.Single(t => t.FullName == fullName);
    static DumpMember M(DumpType t, string name) => t.Members.Single(m => m.Name == name);

    // ======================= Generator + parser round trip =======================

    [Fact]
    public async Task RoundTrip_TypesKindsModifiersAndBases()
    {
        var (r, idx, text) = await Dump(MakeMonoGame());
        Assert.Equal(DumpBackend.Mono, idx.Backend);
        Assert.StartsWith("// ModKit-Backend: Mono\n", text);
        Assert.Equal(Path.Combine(P("Data", "Dumps"), "MonoGame", "5.6.4p4_20261014-1230", "dump.cs"), r.DumpCsPath);
        Assert.DoesNotContain("// RVA", text);
        Assert.DoesNotContain("UnityEngine.dll", text);           // excluded by default

        var player = T(idx, "Game.Player");
        Assert.Equal(TypeKind.Class, player.Kind);
        Assert.Equal("public sealed", player.Modifiers);
        Assert.Equal(new[] { "Base", "IDamageable" }, player.BaseTypes);
        Assert.Equal(TypeKind.Interface, T(idx, "Game.IDamageable").Kind);
        Assert.Equal(TypeKind.Struct, T(idx, "Game.Vec2").Kind);
        Assert.Empty(T(idx, "Game.Vec2").BaseTypes);              // no System.ValueType
        Assert.Equal("public static", T(idx, "Game.Util").Modifiers);
        Assert.Equal("public abstract", T(idx, "Game.Base").Modifiers);
        Assert.Equal("internal sealed", T(idx, "Game.SecretThing").Modifiers);
        Assert.Equal("", T(idx, "GlobalThing").Namespace);
        Assert.True(idx.Types.All(t => t.TypeDefIndex >= 0));
    }

    [Fact]
    public async Task RoundTrip_GenericsNestedAndEnum()
    {
        var (_, idx, _) = await Dump(MakeMonoGame());
        var cont = T(idx, "Game.Data.Container<T>");
        Assert.Equal("T[]", M(cont, "items").Type);
        Assert.Equal("T", M(cont, "Add").Parameters.Single().Type);
        Assert.Equal("T", M(T(idx, "Game.Data.Container<T>.Node"), "value").Type);  // nested in generic, no `1
        Assert.Equal("int", M(T(idx, "Game.Player.Stats"), "str").Type);              // nested flattened, outer namespace

        var state = T(idx, "Game.State");
        Assert.Equal(TypeKind.Enum, state.Kind);
        Assert.Equal("int", M(state, "value__").Type);
        Assert.Equal("0", M(state, "Idle").ConstValue);
        Assert.Equal("State", M(state, "Run").Type);
        Assert.Contains("const", M(state, "Run").Modifiers);
    }

    [Fact]
    public async Task RoundTrip_FieldsConstsAndProperties()
    {
        var (_, idx, text) = await Dump(MakeMonoGame());
        var p = T(idx, "Game.Player");
        var health = M(p, "health");
        Assert.Equal("int", health.Type);
        Assert.Null(health.Offset);                               // no offset comment for Mono
        Assert.Equal("private", M(p, "speed").Modifiers);
        Assert.Equal("public static", M(p, "Instance").Modifiers);
        Assert.Equal("100", M(p, "MaxHp").ConstValue);
        Assert.Equal("\"a;b \\\"q\\\"\\n\"", M(p, "Tag").ConstValue);   // escaped, stays on one line
        Assert.Equal("List<int>", M(p, "list").Type);
        Assert.Equal("private readonly", M(p, "list").Modifiers);

        var level = M(p, "Level");
        Assert.Equal(MemberKind.Property, level.Kind);
        Assert.True(level.HasGetter && level.HasSetter);
        var dead = M(p, "IsDead");
        Assert.True(dead.HasGetter && !dead.HasSetter);
        var secret = M(p, "Secret");
        Assert.True(!secret.HasGetter && secret.HasSetter);
        Assert.Equal("private", secret.Modifiers);
        var indexer = M(p, "this[int i]");
        Assert.Equal(MemberKind.Property, indexer.Kind);
        Assert.Equal("int", indexer.Type);
        Assert.Contains("\tpublic int this[int i] { get; }\n", text);
    }

    [Fact]
    public async Task RoundTrip_MethodsParametersAndModifiers()
    {
        var (_, idx, text) = await Dump(MakeMonoGame());
        var p = T(idx, "Game.Player");
        Assert.Contains(p.Members, m => m.Name == ".ctor" && m.Kind == MemberKind.Method);
        Assert.Equal("private static", M(p, ".cctor").Modifiers);
        Assert.Equal("public override", M(p, "Tick").Modifiers);
        Assert.Equal(2, p.Members.Count(m => m.Name == "Damage"));
        Assert.Equal("public", p.Members.First(m => m.Name == "Damage").Modifiers);    // non-virtual interface impl

        var tryGet = M(p, "TryGet");
        Assert.Equal("bool", tryGet.Type);
        Assert.Equal(new[] { ("int", "key", ""), ("string", "value", "out") }, tryGet.Parameters.Select(x => (x.Type, x.Name, x.Modifier)));
        Assert.All(M(p, "Swap").Parameters, x => Assert.Equal("ref", x.Modifier));
        Assert.True(M(p, "Swap").IsStatic);
        var args = M(p, "Log").Parameters.Single();
        Assert.Equal(("params", "object[]"), (args.Modifier, args.Type));
        Assert.Equal("3", M(p, "Spawn").Parameters.Single().Default);
        var get = M(p, "Get<T>");
        Assert.Equal("T", get.Type);
        Assert.Equal("id", get.Parameters.Single().Name);
        Assert.Equal("private", M(p, "Hidden").Modifiers);
        Assert.All(p.Members.Where(m => m.Kind == MemberKind.Method), m => Assert.Null(m.Rva));

        var tick = M(T(idx, "Game.Base"), "Tick");
        Assert.Equal("public abstract", tick.Modifiers);
        Assert.Contains("\tpublic abstract void Tick(float dt);\n", text);   // abstract ends with ';'
        Assert.Equal("protected virtual", M(T(idx, "Game.Base"), "OnSpawn").Modifiers);
        Assert.Contains("\tpublic abstract void Damage(int amount);\n", text); // interface method
    }

    [Fact]
    public async Task Output_IsDeterministic_AndSorted()
    {
        var game = MakeMonoGame();
        var (_, idx, a) = await Dump(game);
        var (_, _, b) = await Dump(game);
        Assert.Equal(a, b);
        var order = idx.Types.Select(t => (t.Namespace, t.Name)).ToList();
        Assert.Equal(order.OrderBy(x => x.Namespace, StringComparer.Ordinal).ThenBy(x => x.Name, StringComparer.Ordinal), order);
    }

    [Fact]
    public async Task IncludeAll_AddsUnityEngine_AndImagesMapToAssemblies()
    {
        var (r, idx, text) = await Dump(MakeMonoGame(), includeAll: true);
        Assert.Contains("// Image 1: UnityEngine.dll - ", text);
        Assert.Contains(idx.Types, t => t.FullName == "UnityEngine.MonoBehaviour");
        var header = DumpHeaderInfo.Read(r.DumpCsPath!);
        Assert.Equal(DumpBackend.Mono, header.Backend);
        Assert.Equal(2, header.Images.Count);
        Assert.Equal("UnityEngine.dll", header.ImageFor(T(idx, "UnityEngine.MonoBehaviour").TypeDefIndex));
        Assert.Equal("Assembly-CSharp.dll", header.ImageFor(T(idx, "Game.Player").TypeDefIndex));
        Assert.EndsWith("Assembly-CSharp.dll", header.AssemblyPathFor(T(idx, "Game.Player")));
    }

    [Fact]
    public async Task BrokenAssembly_IsLoggedAndSkipped_RunStillSucceeds()
    {
        var game = MakeMonoGame(brokenFirstpass: true);
        var log = new List<string>();
        var r = await new MonoDumpGenerator().RunAsync(new MonoDumpRequest(game, "MonoGame", null, P("Data", "Dumps"), false), log.Add, null, default);
        Assert.True(r.Success, r.Message);
        Assert.True(r.Incomplete);
        Assert.Contains("Assembly-CSharp-firstpass.dll", r.Message);
        Assert.Contains(log, l => l.StartsWith("Skipped Assembly-CSharp-firstpass.dll"));
        var idx = DumpParser.ParseFile(r.DumpCsPath!);
        Assert.Contains(idx.Types, t => t.FullName == "Game.Player");
        Assert.Contains("// Skipped: Assembly-CSharp-firstpass.dll", File.ReadAllText(r.DumpCsPath!));
    }

    [Fact]
    public async Task AllAssembliesBroken_Fails_AndLeavesNothingBehind()
    {
        var game = P("games", "Broken");
        Directory.CreateDirectory(Path.Combine(game, "Broken_Data", "Managed"));
        File.WriteAllText(Path.Combine(game, "Broken_Data", "Managed", "Assembly-CSharp.dll"), "garbage");
        var dumps = P("Data", "Dumps");
        var r = await new MonoDumpGenerator().RunAsync(new MonoDumpRequest(game, "Broken", "5.6.4", dumps, false), _ => { }, null, default);
        Assert.False(r.Success);
        Assert.Contains("No assembly could be read", r.Message);
        Assert.False(Directory.Exists(Path.Combine(dumps, "Broken")) && Directory.EnumerateFileSystemEntries(Path.Combine(dumps, "Broken")).Any());
    }

    [Fact]
    public async Task Cancellation_RemovesPartialOutput_AndGameFolderUntouched()
    {
        var game = MakeMonoGame();
        var before = Directory.GetFiles(game, "*", SearchOption.AllDirectories).OrderBy(x => x).ToList();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var dumps = P("Data", "Dumps");
        var r = await new MonoDumpGenerator().RunAsync(new MonoDumpRequest(game, "MonoGame", null, dumps, false), _ => { }, null, cts.Token);
        Assert.True(r.Cancelled);
        Assert.Empty(Directory.Exists(dumps) ? Directory.GetFiles(dumps, "*", SearchOption.AllDirectories) : Array.Empty<string>());
        await Dump(game);
        Assert.Equal(before, Directory.GetFiles(game, "*", SearchOption.AllDirectories).OrderBy(x => x).ToList());
    }

    // ======================= Precheck / backend detection / selection =======================

    [Fact]
    public void Precheck_CaseInsensitive_AndBackendDetection()
    {
        var game = P("games", "lower");
        Directory.CreateDirectory(Path.Combine(game, "lower_data", "managed"));
        File.WriteAllText(Path.Combine(game, "lower_data", "managed", "assembly-csharp.DLL"), "x");
        var r = MonoPrecheck.Check(game);
        Assert.True(r.Ok, r.Message);
        Assert.Equal(GameDumpBackend.Mono, DumpBackendDetector.Detect(game).Backend);

        var il = P("games", "Il");
        Directory.CreateDirectory(Path.Combine(il, "Il_Data", "il2cpp_data", "Metadata"));
        File.WriteAllText(Path.Combine(il, "GameAssembly.dll"), "x");
        File.WriteAllBytes(Path.Combine(il, "Il_Data", "il2cpp_data", "Metadata", "global-metadata.dat"), new byte[] { 0xAF, 0x1B, 0xB1, 0xFA, 29, 0, 0, 0 });
        Assert.Equal(GameDumpBackend.Il2Cpp, DumpBackendDetector.Detect(il).Backend);

        var none = P("games", "None");
        Directory.CreateDirectory(none);
        var d = DumpBackendDetector.Detect(none);
        Assert.Equal(GameDumpBackend.None, d.Backend);
        Assert.Contains("Neither an IL2CPP game", d.Message);
        Assert.False(MonoPrecheck.Check(none).Ok);
    }

    [Theory]
    [InlineData("Assembly-CSharp.dll", false)]
    [InlineData("Assembly-CSharp-firstpass.dll", false)]
    [InlineData("Assembly-UnityScript.dll", false)]
    [InlineData("GameLogic.dll", false)]
    [InlineData("SystemManager.dll", false)]
    [InlineData("UnityEngine.dll", true)]
    [InlineData("UnityEngine.UI.dll", true)]
    [InlineData("Unity.TextMeshPro.dll", true)]
    [InlineData("mscorlib.dll", true)]
    [InlineData("System.dll", true)]
    [InlineData("System.Core.dll", true)]
    [InlineData("Mono.Security.dll", true)]
    [InlineData("netstandard.dll", true)]
    [InlineData("Boo.Lang.dll", true)]
    public void AssemblySelection_FrameworkFilter(string file, bool framework) =>
        Assert.Equal(framework, MonoAssemblySelector.IsFrameworkAssembly(file));

    // ======================= Parser marker =======================

    [Fact]
    public void Parser_BackendMarker_DefaultsAndPosition()
    {
        Assert.Equal(DumpBackend.Il2Cpp, DumpParser.ParseFile(Path.Combine(AppContext.BaseDirectory, "TestData", "sample_dump.cs.txt")).Backend);
        Assert.Equal(DumpBackend.Mono, DumpParser.ParseText("// ModKit-Backend: Mono\n// Namespace: \npublic class A // TypeDefIndex: 0\n{\n}\n").Backend);
        Assert.Equal(DumpBackend.Il2Cpp, DumpParser.ParseText("// ModKit-Backend: Il2Cpp\npublic class A\n{\n}\n").Backend);
        Assert.Equal(DumpBackend.Unknown, DumpParser.ParseText("// ModKit-Backend: Wasm\npublic class A\n{\n}\n").Backend);
        // A marker after the first type is ignored
        Assert.Equal(DumpBackend.Il2Cpp, DumpParser.ParseText("public class A\n{\n}\n// ModKit-Backend: Mono\npublic class B\n{\n}\n").Backend);
    }

    // ======================= Snippets per backend =======================

    static DumpIndex MonoIndex() => DumpParser.ParseText("""
        // ModKit-Backend: Mono
        // Namespace: Game
        public sealed class Player : Base // TypeDefIndex: 0
        {
        	public int health;
        	private float speed;
        	private static int count;
        	public const int MaxHp = 100;
        	public int Level { get; set; }
        	private bool Ready { get; }
        	public int this[int i] { get; }
        	public void .ctor() { }
        	public void Damage(int amount, string source) { }
        	private bool TryGet(int key, out string value) { }
        	public static Player Find(string name) { }
        	public T Get<T>(int id) { }
        }
        // Namespace: Game
        internal sealed class SecretThing // TypeDefIndex: 1
        {
        	private int code;
        	private int Compute(int seed) { }
        }
        """);

    static DumpMember MM(DumpIndex i, string type, string member) => i.Types.Single(t => t.Name == type).Members.Single(m => m.Name == member);

    [Fact]
    public void Snippets_Mono_PublicMethod_UsesNameofWithArgumentTypes()
    {
        var s = SnippetGenerator.HarmonyPatch(MM(MonoIndex(), "Player", "Damage"), true, DumpBackend.Mono);
        Assert.Contains("using HarmonyLib;", s);
        Assert.Contains("using Game;", s);
        Assert.Contains("[HarmonyPatch(typeof(Game.Player), nameof(Game.Player.Damage), new[] { typeof(int), typeof(string) })]", s);
        Assert.Contains("Game.Player __instance, int amount, string source", s);
        Assert.Contains("ref float ___speed", s);       // private field injection hint
        Assert.DoesNotContain("Il2Cpp", s);
    }

    [Fact]
    public void Snippets_Mono_NonPublicMethodAndType_UseStringsAndAccessTools()
    {
        var idx = MonoIndex();
        var s = SnippetGenerator.HarmonyPatch(MM(idx, "Player", "TryGet"), false, DumpBackend.Mono);
        Assert.Contains("[HarmonyPatch(typeof(Game.Player), \"TryGet\", new[] { typeof(int), typeof(string).MakeByRefType() })]", s);
        Assert.Contains("AccessTools.Method", s);
        Assert.Contains("ref bool __result", s);
        Assert.Contains("ref string value", s);

        var h = SnippetGenerator.HarmonyPatch(MM(idx, "SecretThing", "Compute"), true, DumpBackend.Mono);
        Assert.Contains("[HarmonyPatch]", h);
        Assert.Contains("TargetMethod() => AccessTools.Method(AccessTools.TypeByName(\"Game.SecretThing\"), \"Compute\", new[] { typeof(int) })", h);
        Assert.Contains("object __instance", h);

        var g = SnippetGenerator.HarmonyPatch(MM(idx, "Player", "Get<T>"), true, DumpBackend.Mono);
        Assert.Contains("MakeGenericMethod", g);
        Assert.Contains("\"Get\"", g);
    }

    [Fact]
    public void MemberUsage_Mono_PicksCallOrAccessByKind()
    {
        var idx = MonoIndex();
        Assert.Contains("int value = instance.health;", SnippetGenerator.MemberUsage(MM(idx, "Player", "health"), DumpBackend.Mono));
        Assert.Contains("Player result = Game.Player.Find(name);", SnippetGenerator.MemberUsage(MM(idx, "Player", "Find"), DumpBackend.Mono));
        Assert.Contains("AccessTools.Property(typeof(Game.Player), \"Ready\")", SnippetGenerator.MemberUsage(MM(idx, "Player", "Ready"), DumpBackend.Mono));
    }

    [Fact]
    public void Snippets_Mono_AccessAndCalls()
    {
        var idx = MonoIndex();
        Assert.Contains("int value = instance.health;", SnippetGenerator.FieldAccess(MM(idx, "Player", "health"), DumpBackend.Mono));
        var priv = SnippetGenerator.FieldAccess(MM(idx, "Player", "speed"), DumpBackend.Mono);
        Assert.Contains("AccessTools.FieldRefAccess<Game.Player, float>(\"speed\")", priv);
        Assert.Contains("AccessTools.Field(typeof(Game.Player), \"speed\")", priv);
        Assert.Contains("Traverse.Create(instance).Field(\"speed\")", priv);
        Assert.Contains("StaticFieldRefAccess<int>(typeof(Game.Player), \"count\")", SnippetGenerator.FieldAccess(MM(idx, "Player", "count"), DumpBackend.Mono));
        Assert.Contains("AccessTools.Property(typeof(Game.Player), \"Ready\")", SnippetGenerator.FieldAccess(MM(idx, "Player", "Ready"), DumpBackend.Mono));
        Assert.Contains("AccessTools.TypeByName(\"Game.SecretThing\")", SnippetGenerator.FieldAccess(MM(idx, "SecretThing", "code"), DumpBackend.Mono));
        Assert.Contains("Player result = Game.Player.Find(name);", SnippetGenerator.MethodCall(MM(idx, "Player", "Find"), DumpBackend.Mono));
        var call = SnippetGenerator.MethodCall(MM(idx, "Player", "TryGet"), DumpBackend.Mono);
        Assert.Contains("AccessTools.Method(typeof(Game.Player), \"TryGet\"", call);
        Assert.Contains("var result = (bool)mi.Invoke(instance, args);", call);
        Assert.Contains("MethodType.Getter", SnippetGenerator.HarmonyPatch(MM(idx, "Player", "this[int i]"), true, DumpBackend.Mono));
        Assert.Equal("Game.Player::Damage", SnippetGenerator.RawAddress(MM(idx, "Player", "Damage"), DumpBackend.Mono));
    }

    [Fact]
    public void Snippets_Il2Cpp_Unchanged()
    {
        var idx = DumpParser.ParseFile(Path.Combine(AppContext.BaseDirectory, "TestData", "sample_dump.cs.txt"));
        Assert.Equal(DumpBackend.Il2Cpp, idx.Backend);
        // Same output (or the same pre-existing exception type) with and without the explicit IL2CPP backend.
        static string Run(Func<string> f) { try { return f(); } catch (Exception ex) { return "EX:" + ex.GetType().Name; } }
        foreach (var m in idx.Types.SelectMany(t => t.Members))
        {
            Assert.Equal(Run(() => SnippetGenerator.HarmonyPatch(m, true)), Run(() => SnippetGenerator.HarmonyPatch(m, true, idx.Backend)));
            Assert.Equal(Run(() => SnippetGenerator.HarmonyPatch(m, false)), Run(() => SnippetGenerator.HarmonyPatch(m, false, idx.Backend)));
            Assert.Equal(Run(() => SnippetGenerator.FieldAccess(m)), Run(() => SnippetGenerator.FieldAccess(m, idx.Backend)));
            Assert.Equal(Run(() => SnippetGenerator.MethodCall(m)), Run(() => SnippetGenerator.MethodCall(m, idx.Backend)));
            Assert.Equal(Run(() => SnippetGenerator.RawAddress(m)), Run(() => SnippetGenerator.RawAddress(m, idx.Backend)));
        }
        var tk = idx.Types.SelectMany(t => t.Members).First(m => m.Name == "TakeDamage");
        Assert.StartsWith("// RVA: 0x1A2C00", SnippetGenerator.RawAddress(tk, DumpBackend.Il2Cpp));
        Assert.Contains("Il2CppSystem.Object", SnippetGenerator.MapType("object"));
    }

    [Fact]
    public void ReflectionName_NestedAndGeneric()
    {
        var idx = DumpParser.ParseText("// Namespace: Game\npublic class Box<T>.Node // TypeDefIndex: 0\n{\n}\n");
        Assert.Equal("Game.Box`1+Node", MonoSnippets.ReflectionName(idx.Types[0]));
        Assert.Equal("Game.Box<>.Node", MonoSnippets.TypeOf(idx.Types[0]));
        var cg = DumpParser.ParseText("// Namespace: Game\nprivate sealed class Player.<>c // TypeDefIndex: 0\n{\n\tinternal void <Start>b__0_0() { }\n}\n");
        Assert.Equal("Game.Player.<>c", MonoSnippets.TypeOf(cg.Types[0]));
        var s = SnippetGenerator.HarmonyPatch(cg.Types[0].Members[0], true, DumpBackend.Mono);
        Assert.Contains("AccessTools.TypeByName(\"Game.Player+<>c\")", s);
        Assert.Contains("\"<Start>b__0_0\"", s);
    }

    // ======================= Real-world smoke test =======================

    [Fact]
    public void RealAssembly_MonoCecil_EveryTypeParses()
    {
        // Mono.Cecil.dll is a large real assembly (generics, nested types, explicit interface impls, compiler-generated types).
        var managed = P("Managed");
        Directory.CreateDirectory(managed);
        var src = typeof(AssemblyDefinition).Assembly.Location;
        File.Copy(src, Path.Combine(managed, "Mono.Cecil.dll"));
        var sw = new StringWriter();
        var stats = MonoDumpWriter.Write(new[] { Path.Combine(managed, "Mono.Cecil.dll") }, new MonoDumpHeader("x", "y", managed), sw, _ => { }, null, default);
        Assert.Equal(0, stats.FailedTypes);
        Assert.True(stats.Types > 300, $"types: {stats.Types}");
        var idx = DumpParser.ParseText(sw.ToString());
        Assert.Equal(DumpBackend.Mono, idx.Backend);
        Assert.Equal(stats.Types, idx.Types.Count);
        Assert.Equal(stats.Members, idx.MemberCount);
        var md = idx.Types.Single(t => t.FullName == "Mono.Cecil.ModuleDefinition");
        Assert.Contains(md.Members, m => m.Name == "ReadModule" && m.IsStatic && m.Kind == MemberKind.Method);
        Assert.Contains(md.Members, m => m.Name == "Types" && m.Kind == MemberKind.Property);
    }

    // ======================= ILSpy / dnSpy =======================

    [Fact]
    public void DecompilerLocator_FindsPathAndCommonInstalls()
    {
        var env = new Dictionary<string, string?>
        {
            ["PATH"] = P("bin1") + Path.PathSeparator + P("tools"),
            ["LOCALAPPDATA"] = P("Local"),
            ["ProgramFiles"] = P("PF")
        };
        var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.Combine(P("tools"), "dnSpy.exe"),
            Path.Combine(P("Local"), "Programs", "ILSpy", "ILSpy.exe")
        };
        var found = DecompilerLocator.Find(n => env.GetValueOrDefault(n), present.Contains);
        Assert.Equal(2, found.Count);
        Assert.Equal("ILSpy", found[0].Name);                    // ILSpy preferred
        Assert.Equal("dnSpy", found[1].Name);
        var spec = DecompilerLocator.LaunchSpec(found[0], P("Managed", "Assembly-CSharp.dll"));
        Assert.Equal(new[] { P("Managed", "Assembly-CSharp.dll") }, spec.Arguments);
        Assert.Empty(DecompilerLocator.Find(_ => null, _ => true));
        Assert.Contains("does not download", DecompilerLocator.NotFoundHint);
    }
}
