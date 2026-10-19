using System.Text.RegularExpressions;
using ModKit.Core.Dump;

namespace ModKit.Core.MonoDump;

/// <summary>
/// Reads the comment header of a dump.cs (lines before the first type): backend marker, Managed folder and
/// "// Image N: file - startTypeDefIndex" lines. Used to map a type back to its assembly (e.g. for ILSpy/dnSpy).
/// </summary>
public sealed partial class DumpHeaderInfo
{
    public DumpBackend Backend { get; private set; } = DumpBackend.Il2Cpp;
    public string? ManagedDir { get; private set; }
    public List<(string File, int Start)> Images { get; } = new();

    [GeneratedRegex(@"^//\s*Image\s+\d+:\s*(?<img>.+?)\s+-\s+(?<start>\d+)\s*$")]
    private static partial Regex ImageLine();

    public static DumpHeaderInfo Read(string path, int maxLines = 20000)
    {
        using var r = new StreamReader(path);
        return Parse(r, maxLines);
    }

    public static DumpHeaderInfo Parse(TextReader reader, int maxLines = 20000)
    {
        var h = new DumpHeaderInfo();
        string? line;
        int n = 0;
        while ((line = reader.ReadLine()) != null && n++ < maxLines)
        {
            var t = line.Trim();
            if (t.Length == 0) continue;
            if (!t.StartsWith("//") || t.StartsWith("// Namespace:")) break;   // first type reached
            if (t.StartsWith(DumpParser.BackendMarker))
            {
                var v = t[DumpParser.BackendMarker.Length..].Trim();
                h.Backend = v.Equals("Mono", StringComparison.OrdinalIgnoreCase) ? DumpBackend.Mono
                          : v.Equals("Il2Cpp", StringComparison.OrdinalIgnoreCase) ? DumpBackend.Il2Cpp : DumpBackend.Unknown;
            }
            else if (t.StartsWith(MonoDumpWriter.ManagedMarker)) h.ManagedDir = t[MonoDumpWriter.ManagedMarker.Length..].Trim();
            else if (ImageLine().Match(t) is { Success: true } m) h.Images.Add((m.Groups["img"].Value, int.Parse(m.Groups["start"].Value)));
        }
        return h;
    }

    /// <summary>Assembly file of a type, from its TypeDefIndex and the image start indices.</summary>
    public string? ImageFor(int typeDefIndex)
    {
        if (typeDefIndex < 0) return null;
        string? best = null;
        int bestStart = -1;
        foreach (var (file, start) in Images)
            if (start <= typeDefIndex && start >= bestStart) { best = file; bestStart = start; }
        return best;
    }

    /// <summary>Full path of the type's assembly in the Managed folder (case-insensitive), or null.</summary>
    public string? AssemblyPathFor(DumpType type)
    {
        if (ManagedDir == null || ImageFor(type.TypeDefIndex) is not { } file) return null;
        var p = PathCI.Resolve(ManagedDir, file);
        return p != null && File.Exists(p) ? p : null;
    }
}
