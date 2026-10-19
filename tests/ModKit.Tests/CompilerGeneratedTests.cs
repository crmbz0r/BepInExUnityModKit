using ModKit.Core;
using ModKit.Core.Dump;
using Xunit;

namespace ModKit.Tests;

public class CompilerGeneratedTests
{
    [Theory]
    [InlineData("<>c")]
    [InlineData("PlayerController.<>c")]
    [InlineData("<Start>d__5")]
    [InlineData("PlayerController.<Start>d__5")]
    [InlineData("<PrivateImplementationDetails>")]
    [InlineData("<PrivateImplementationDetails>.__StaticArrayInitTypeSize=16")]   // nested in a hidden type
    [InlineData("<>c__DisplayClass5_0")]
    [InlineData("Player.c__DisplayClass12")]
    [InlineData("Enemy.c__AnonStorey3")]
    [InlineData("Enemy.c__Iterator0")]
    [InlineData("Spawner.LoadRoutined__7")]
    [InlineData("Spawner.d__12")]
    [InlineData("Outer.<>c.Deeper")]
    [InlineData("<Module>")]
    [InlineData("Weird>Name")]
    public void Positive(string name) => Assert.True(CompilerGeneratedTypes.IsCompilerGenerated(name));

    [Theory]
    [InlineData("PlayerController")]
    [InlineData("List<T>")]
    [InlineData("Dictionary<TKey, TValue>")]
    [InlineData("Container<T>.Node")]
    [InlineData("Outer.Inner")]
    [InlineData("DisplayClass")]
    [InlineData("IteratorHelper")]
    [InlineData("Load__Data")]
    [InlineData("d__")]
    [InlineData("Build2d")]
    [InlineData("")]
    [InlineData(null)]
    public void Negative(string? name) => Assert.False(CompilerGeneratedTypes.IsCompilerGenerated(name));

    static DumpIndex Index() => DumpParser.ParseText("""
        // Namespace: Game
        public class Player // TypeDefIndex: 0
        {
        	public int health; // 0x10
        	public void Start() { }
        }
        // Namespace: Game
        private sealed class Player.<>c // TypeDefIndex: 1
        {
        	internal void <Start>b__0_0() { }
        }
        // Namespace: Game
        private sealed class Player.<Start>d__5 // TypeDefIndex: 2
        {
        	private int <>1__state; // 0x10
        }
        // Namespace: Game
        public class Box<T> // TypeDefIndex: 3
        {
        	public T health; // 0x10
        }
        // Namespace: 
        internal sealed class <PrivateImplementationDetails> // TypeDefIndex: 4
        {
        }
        // Namespace: 
        private struct <PrivateImplementationDetails>.__StaticArrayInitTypeSize=16 // TypeDefIndex: 5
        {
        }
        // Namespace: Hidden
        private sealed class <>c // TypeDefIndex: 6
        {
        }
        """);

    [Fact]
    public void Tree_HidesGenerated_CountsAndKeepsIndex()
    {
        var idx = Index();
        var (groups, hidden) = DumpViewFilter.BuildTree(idx.Types, CompilerGeneratedTypes.IsCompilerGenerated);
        Assert.Equal(5, hidden);
        Assert.Equal(new[] { "Game" }, groups.Select(g => g.Name));               // "" and "Hidden" only had generated types
        Assert.Equal(new[] { "Box<T>", "Player" }, groups[0].Types.Select(t => t.Name));
        Assert.Equal(7, idx.Types.Count);                                         // index untouched

        var (all, none) = DumpViewFilter.BuildTree(idx.Types, null);
        Assert.Equal(0, none);
        Assert.Equal(7, all.Sum(g => g.Types.Count));
        Assert.Equal(new[] { "", "Game", "Hidden" }, all.Select(g => g.Name));
    }

    [Fact]
    public void Search_RespectsTypeFilter()
    {
        var idx = Index();
        var show = new SearchOptions();
        var hide = new SearchOptions { TypeFilter = t => !CompilerGeneratedTypes.IsCompilerGenerated(t) };
        Assert.Equal(3, DumpSearch.Search(idx, "Start", show).Count);    // Player.Start, <Start>b__0_0, type <Start>d__5
        Assert.Single(DumpSearch.Search(idx, "Start", hide));
        Assert.Equal(2, DumpSearch.Search(idx, "health", hide).Count);   // Player.health + Box<T>.health
        Assert.Empty(DumpSearch.Search(idx, "StaticArrayInit", hide));
    }
}
