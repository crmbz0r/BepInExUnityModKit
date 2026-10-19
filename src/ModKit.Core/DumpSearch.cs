using System.Text.RegularExpressions;
using ModKit.Core.Dump;

namespace ModKit.Core;

public sealed record SearchHit(DumpType Type, DumpMember? Member)
{
    public string Display => Member == null
        ? $"[{Type.Kind}] {Type.FullName}"
        : $"[{Member.Kind}] {Type.FullName} :: {Member.Signature}";
}

public sealed class SearchOptions
{
    public bool Classes { get; set; } = true;
    public bool Methods { get; set; } = true;
    public bool Fields { get; set; } = true;  // fields + properties
    public bool UseRegex { get; set; }
    public int MaxResults { get; set; } = 5000;
    /// <summary>Optional: types (and their members) for which this returns false are skipped (e.g. hidden compiler-generated types).</summary>
    public Func<DumpType, bool>? TypeFilter { get; set; }
}

public static class DumpSearch
{
    public static List<SearchHit> Search(DumpIndex index, string query, SearchOptions o, CancellationToken ct = default)
    {
        var hits = new List<SearchHit>();
        if (string.IsNullOrWhiteSpace(query)) return hits;
        Func<string, bool> match;
        if (o.UseRegex)
        {
            var rx = new Regex(query, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
            match = s => rx.IsMatch(s);
        }
        else match = s => s.Contains(query, StringComparison.OrdinalIgnoreCase);

        int n = 0;
        foreach (var t in index.Types)
        {
            if ((++n & 1023) == 0) ct.ThrowIfCancellationRequested();
            if (o.TypeFilter != null && !o.TypeFilter(t)) continue;
            if (o.Classes && match(t.FullName)) { hits.Add(new(t, null)); if (hits.Count >= o.MaxResults) break; }
            foreach (var m in t.Members)
            {
                bool want = m.Kind == MemberKind.Method ? o.Methods : o.Fields;
                if (want && match(m.Name)) { hits.Add(new(t, m)); if (hits.Count >= o.MaxResults) return hits; }
            }
        }
        return hits;
    }
}
