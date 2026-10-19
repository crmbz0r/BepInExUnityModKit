using System.Text.RegularExpressions;

namespace ModKit.Core.Library;

public enum BepInExStatusKind { NotInstalled, UpToDate, Outdated, Mismatch, Unknown }

/// <summary>Version comparison and status evaluation for library rows.</summary>
public static partial class BepInExStatus
{
    [GeneratedRegex(@"be\.(\d+)", RegexOptions.IgnoreCase)] private static partial Regex BeRegex();
    [GeneratedRegex(@"^\D*(\d+(?:\.\d+){1,3})")] private static partial Regex NumRegex();

    /// <summary>"6.0.0-be.788+5b766a3b7f6c..." -> "6.0.0-be.788+5b766a3".</summary>
    public static string Short(string? v)
    {
        if (string.IsNullOrEmpty(v)) return "?";
        int plus = v.IndexOf('+');
        return plus >= 0 && v.Length > plus + 8 ? v[..(plus + 8)] : v;
    }

    public static int? BuildNumber(string? v) { var m = BeRegex().Match(v ?? ""); return m.Success ? int.Parse(m.Groups[1].Value) : null; }
    public static Version? NumericVersion(string? v) { var m = NumRegex().Match(v ?? ""); return m.Success && Version.TryParse(m.Groups[1].Value, out var r) ? r : null; }

    /// <summary>True if installed is older than latest, null if it cannot be compared.</summary>
    public static bool? IsOutdated(string? installed, string? latest)
    {
        if (string.IsNullOrEmpty(installed) || string.IsNullOrEmpty(latest)) return null;
        var vi = NumericVersion(installed); var vl = NumericVersion(latest);
        if (vi == null || vl == null) return null;
        if (vi.Major != vl.Major) return vi < vl;
        int c = Normalize(vi).CompareTo(Normalize(vl));
        if (c != 0) return c < 0;
        var bi = BuildNumber(installed); var bl = BuildNumber(latest);
        if (bi != null && bl != null) return bi < bl;
        if (bi != null && bl == null) return false; // be build vs same-numbered stable: treat as current
        return false;
    }

    private static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));

    public static (BepInExStatusKind kind, string text) Evaluate(GameEntry g, string? latestStable5, string? latestBleedingEdge)
    {
        if (!g.BepInExInstalled) return (BepInExStatusKind.NotInstalled, "Not installed");
        var ver = Short(g.BepInExVersion);
        bool isIl2CppBep = g.BepInExFlavor == "IL2CPP";
        if (g.Backend == ScriptingBackend.IL2CPP && !isIl2CppBep)
            return (BepInExStatusKind.Mismatch, $"Mismatch: {ver} ({g.BepInExFlavor ?? "Mono"}) on IL2CPP game");
        if (g.Backend == ScriptingBackend.Mono && isIl2CppBep)
            return (BepInExStatusKind.Mismatch, $"Mismatch: {ver} (IL2CPP) on Mono game");

        string? latest = g.Backend == ScriptingBackend.IL2CPP ? latestBleedingEdge
                       : g.BepInExMajor == 5 ? latestStable5 : null; // BepInEx 6 Mono: no recommended "latest"
        var suffix = g.HasDoorstop ? "" : " (doorstop missing)";
        return IsOutdated(g.BepInExVersion, latest) switch
        {
            true => (BepInExStatusKind.Outdated, $"Outdated: {ver} -> {Short(latest)}{suffix}"),
            false => (BepInExStatusKind.UpToDate, ver + suffix),
            null => (BepInExStatusKind.Unknown, ver + (latest == null ? " (latest unknown)" : "") + suffix)
        };
    }
}
