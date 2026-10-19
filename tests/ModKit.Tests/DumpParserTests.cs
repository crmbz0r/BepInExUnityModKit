using ModKit.Core;
using ModKit.Core.Dump;
using Xunit;

namespace ModKit.Tests;

public class DumpParserTests
{
    static DumpIndex Load() => DumpParser.ParseFile(Path.Combine(AppContext.BaseDirectory, "TestData", "sample_dump.cs.txt"));
    static DumpType T(DumpIndex i, string full) => i.Types.Single(t => t.FullName == full);

    [Fact]
    public void ParsesAllTypesWithKinds()
    {
        var i = Load();
        Assert.Equal(7, i.Types.Count);
        Assert.Equal(TypeKind.Class, T(i, "Game.Player.PlayerController").Kind);
        Assert.Equal(TypeKind.Enum, T(i, "Game.Player.DamageType").Kind);
        Assert.Equal(TypeKind.Interface, T(i, "Game.Player.IDamageable").Kind);
        Assert.Equal(TypeKind.Struct, T(i, "Game.Data.ItemStack").Kind);
        Assert.Equal("GlobalThing", T(i, "GlobalThing").FullName);
    }

    [Fact]
    public void ParsesBaseTypesAndTypeDefIndex()
    {
        var pc = T(Load(), "Game.Player.PlayerController");
        Assert.Equal(new[] { "MonoBehaviour", "IDamageable" }, pc.BaseTypes);
        Assert.Equal(1501, pc.TypeDefIndex);
        var reg = T(Load(), "Game.Data.Registry<TKey, TValue>");
        Assert.Equal("Object", reg.BaseTypes.Single());
    }

    [Fact]
    public void ParsesFields()
    {
        var pc = T(Load(), "Game.Player.PlayerController");
        var health = pc.Members.Single(m => m.Name == "health");
        Assert.Equal(MemberKind.Field, health.Kind);
        Assert.Equal("float", health.Type);
        Assert.Equal("0x18", health.Offset);
        var inst = pc.Members.Single(m => m.Name == "Instance");
        Assert.True(inst.IsStatic);
        var c = pc.Members.Single(m => m.Name == "MaxLevel");
        Assert.Equal("99", c.ConstValue);
        Assert.Equal("Dictionary<string, int>", pc.Members.Single(m => m.Name == "inventory").Type);
    }

    [Fact]
    public void ParsesProperties()
    {
        var pc = T(Load(), "Game.Player.PlayerController");
        var h = pc.Members.Single(m => m.Name == "Health");
        Assert.Equal(MemberKind.Property, h.Kind);
        Assert.True(h.HasGetter && h.HasSetter);
        var d = pc.Members.Single(m => m.Name == "IsDead");
        Assert.True(d.HasGetter); Assert.False(d.HasSetter);
        Assert.Contains(pc.Members, m => m.Kind == MemberKind.Property && m.Name.StartsWith("this["));
    }

    [Fact]
    public void ParsesMethodsWithRvaAndParameters()
    {
        var pc = T(Load(), "Game.Player.PlayerController");
        var td = pc.Members.Single(m => m.Name == "TakeDamage");
        Assert.Equal(MemberKind.Method, td.Kind);
        Assert.Equal("void", td.Type);
        Assert.Equal("public virtual", td.Modifiers);
        Assert.Equal("0x1A2C00", td.Rva);
        Assert.Equal("0x1A1C00", td.FileOffset);
        Assert.Equal("0x1801A2C00", td.Va);
        Assert.Equal("5", td.Slot);
        Assert.Equal(2, td.Parameters.Count);
        Assert.Equal("DamageType", td.Parameters[1].Type);
        Assert.Equal("0", td.Parameters[1].Default);

        var tg = pc.Members.Single(m => m.Name == "TryGetItem");
        Assert.Equal("out", tg.Parameters[1].Modifier);
        Assert.Equal("ref", tg.Parameters[2].Modifier);
        Assert.Equal("Dictionary<string, int>", tg.Parameters[2].Type);

        var fp = pc.Members.Single(m => m.Name == "FindPlayer");
        Assert.True(fp.IsStatic);
        Assert.Equal("PlayerController", fp.Type);
    }

    [Fact]
    public void SkipsGenericInstBlockComments()
    {
        var pc = T(Load(), "Game.Player.PlayerController");
        Assert.Single(pc.Members, m => m.Name.StartsWith("GetComponentInChildren"));
        Assert.Equal(4 + 3 + 5, pc.Members.Count); // 4 fields, 3 properties, 5 methods
    }

    [Fact]
    public void ParsesNestedCompilerGeneratedType()
    {
        var i = Load();
        var c = i.Types.Single(t => t.Name == "PlayerController.<>c");
        Assert.Equal("<>9", c.Members.Single().Name);
    }

    [Fact]
    public void ParsesInterfaceMethodWithoutAddress()
    {
        var m = T(Load(), "Game.Player.IDamageable").Members.Single();
        Assert.Equal("-1", m.Rva);
    }

    [Fact]
    public void ReportsProgressAndCountsLines()
    {
        var reports = new List<double>();
        var p = new SyncProgress(reports.Add);
        var i = DumpParser.ParseFile(Path.Combine(AppContext.BaseDirectory, "TestData", "sample_dump.cs.txt"), p);
        Assert.Equal(1.0, reports.Last());
        Assert.True(i.LineCount > 50);
    }

    [Fact]
    public void LargeSyntheticDumpParsesQuickly()
    {
        var sb = new System.Text.StringBuilder();
        for (int c = 0; c < 20000; c++)
        {
            sb.AppendLine($"// Namespace: Ns{c % 50}\npublic class C{c} : Base // TypeDefIndex: {c}\n{{\n\t// Fields\n\tprivate int f; // 0x10\n\n\t// Methods\n\n\t// RVA: 0x{c:X} Offset: 0x{c:X} VA: 0x{c:X}\n\tpublic void M(int a, string b) {{ }}\n}}\n");
        }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var idx = DumpParser.ParseText(sb.ToString());
        Assert.Equal(20000, idx.Types.Count);
        Assert.Equal(40000, idx.MemberCount);
        Assert.True(sw.ElapsedMilliseconds < 5000, $"took {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void SearchFindsClassesMethodsFieldsAndRegex()
    {
        var i = Load();
        var all = DumpSearch.Search(i, "player", new SearchOptions());
        Assert.Contains(all, h => h.Member == null && h.Type.Name == "PlayerController");
        Assert.Contains(all, h => h.Member?.Name == "FindPlayer");
        var onlyMethods = DumpSearch.Search(i, "health", new SearchOptions { Classes = false, Methods = true, Fields = false });
        Assert.Empty(onlyMethods);
        var rx = DumpSearch.Search(i, "^Try.*Item$", new SearchOptions { UseRegex = true });
        Assert.Single(rx);
    }

    sealed class SyncProgress(Action<double> a) : IProgress<double> { public void Report(double v) => a(v); }
}
