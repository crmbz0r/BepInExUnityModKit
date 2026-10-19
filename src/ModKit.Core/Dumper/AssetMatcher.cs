using System.Text.RegularExpressions;

namespace ModKit.Core.Dumper;

/// <summary>Case-insensitive '*'/'?' wildcard matching for release asset names.</summary>
public static class AssetMatcher
{
    public static Regex ToRegex(string pattern) =>
        new("^" + Regex.Escape(pattern.Trim()).Replace(@"\*", ".*").Replace(@"\?", ".") + "$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool Matches(string name, string pattern) => ToRegex(pattern).IsMatch(name);

    /// <summary>"…-net8-…" -> 8.0, "net6.0" -> 6.0, "net10" -> 10.0, none -> 0.</summary>
    public static Version NetVersion(string name)
    {
        var m = Regex.Match(name, @"net(\d+)(?:\.(\d+))?", RegexOptions.IgnoreCase);
        return m.Success ? new Version(int.Parse(m.Groups[1].Value), m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 0) : new Version(0, 0);
    }

    /// <summary>First matching name; if several match, the highest "netX" wins (stable order otherwise).</summary>
    public static string? PickBest(IEnumerable<string> names, string pattern)
    {
        var rx = ToRegex(pattern);
        return names.Where(n => rx.IsMatch(n)).OrderByDescending(NetVersion).FirstOrDefault();
    }

    public static ReleaseAsset? PickBest(IEnumerable<ReleaseAsset> assets, string pattern)
    {
        var list = assets.ToList();
        var name = PickBest(list.Select(a => a.Name), pattern);
        return name == null ? null : list.First(a => a.Name == name);
    }
}
