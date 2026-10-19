using System.Text.RegularExpressions;
using ModKit.Core.Dump;

namespace ModKit.Core;

/// <summary>
/// Detects compiler-generated type names (closures, iterators, async state machines, anonymous storeys,
/// &lt;PrivateImplementationDetails&gt; ...). A nested type counts as generated when any part of its
/// flattened "Outer.Inner" name is generated, so children of a hidden type are hidden too.
/// Generic argument lists ("List&lt;T&gt;") are NOT treated as generated.
/// </summary>
public static partial class CompilerGeneratedTypes
{
    [GeneratedRegex(@"c__DisplayClass|c__AnonStorey|c__Iterator|d__\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex GeneratedPattern();

    public static bool IsCompilerGenerated(DumpType type) => IsCompilerGenerated(type.Name);

    /// <summary>True if the (flattened, namespace-less or full) type name looks compiler-generated.</summary>
    public static bool IsCompilerGenerated(string? typeName)
    {
        if (string.IsNullOrWhiteSpace(typeName)) return false;
        foreach (var raw in DumpParser.SplitTopLevel(typeName.Trim(), '.'))
        {
            var seg = raw.Trim();
            if (seg.Length == 0) continue;
            if (seg[0] == '<') return true;                       // <>c, <Start>d__5, <PrivateImplementationDetails>
            int lt = seg.IndexOf('<');
            if (lt > 0 && seg.EndsWith('>')) seg = seg[..lt];     // strip generic argument list: Foo<T> -> Foo
            if (seg.Contains('<') || seg.Contains('>')) return true;
            if (GeneratedPattern().IsMatch(seg)) return true;
        }
        return false;
    }
}

public sealed record NamespaceGroup(string Name, List<DumpType> Types);

/// <summary>View-only filtering for the dump.cs Browser (the index itself is never modified).</summary>
public static class DumpViewFilter
{
    /// <summary>Namespace tree (sorted, with per-namespace counts of visible types) and the number of hidden types.</summary>
    public static (List<NamespaceGroup> Groups, int Hidden) BuildTree(IEnumerable<DumpType> types, Func<DumpType, bool>? isHidden)
    {
        int hidden = 0;
        var visible = new List<DumpType>();
        foreach (var t in types)
        {
            if (isHidden != null && isHidden(t)) hidden++;
            else visible.Add(t);
        }
        var groups = visible.GroupBy(t => t.Namespace)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => new NamespaceGroup(g.Key, g.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList()))
            .ToList();
        return (groups, hidden);
    }
}
