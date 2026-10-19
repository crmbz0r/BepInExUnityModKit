using System.Text;
using System.Text.RegularExpressions;

namespace ModKit.Core.Dump;

/// <summary>
/// Streaming, line-based parser for dump.cs produced by Il2CppDumper.
/// Never loads the whole file in memory as a string; reports progress by bytes read.
/// </summary>
public static partial class DumpParser
{
    static readonly HashSet<string> ModifierWords = new()
    {
        "public","private","protected","internal","static","sealed","abstract","virtual","override",
        "readonly","const","extern","unsafe","new","volatile","async","partial","ref"
    };

    /// <summary>Header line written by ModKit's Mono dump generator.</summary>
    public const string BackendMarker = "// ModKit-Backend:";

    [GeneratedRegex(@"^(?<mods>(?:(?:public|private|protected|internal|static|sealed|abstract|readonly|unsafe|partial|new|ref)\s+)*)(?<kind>class|struct|enum|interface)\s+(?<name>[^:]+?)(?:\s*:\s*(?<bases>.+?))?\s*(?://\s*TypeDefIndex:\s*(?<idx>-?\d+))?\s*$")]
    private static partial Regex TypeRegex();

    [GeneratedRegex(@"^//\s*RVA:\s*(?<rva>0x[0-9A-Fa-f]+|-1)(?:\s+Offset:\s*(?<off>0x[0-9A-Fa-f]+|-1))?(?:\s+VA:\s*(?<va>0x[0-9A-Fa-f]+|-1))?(?:\s+Slot:\s*(?<slot>\d+))?")]
    private static partial Regex RvaRegex();

    [GeneratedRegex(@"^(?<pre>.+?)\s+(?<name>[^\s(]+)\((?<params>.*)\)\s*(?:\{\s*\}|;)?\s*$")]
    private static partial Regex MethodRegex();

    [GeneratedRegex(@"^(?<pre>.+?)\s+(?<name>this\[.*\]|[^\s{]+)\s*\{(?<acc>[^}]*)\}\s*$")]
    private static partial Regex PropertyRegex();

    [GeneratedRegex(@"^(?<pre>.+?)\s+(?<name>[^\s=;]+)(?:\s*=\s*(?<val>.+?))?;\s*(?://\s*(?<off>0x[0-9A-Fa-f]+))?\s*$")]
    private static partial Regex FieldRegex();

    [GeneratedRegex(@"^//\s*Image\s+\d+:\s*(?<img>\S+)")]
    private static partial Regex ImageRegex();

    public static DumpIndex ParseFile(string path, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
        var idx = Parse(fs, progress, ct);
        idx.SourcePath = path;
        return idx;
    }

    public static DumpIndex ParseText(string text) =>
        Parse(new MemoryStream(Encoding.UTF8.GetBytes(text)), null, default);

    public static DumpIndex Parse(Stream stream, IProgress<double>? progress, CancellationToken ct)
    {
        var index = new DumpIndex();
        using var reader = new StreamReader(stream, Encoding.UTF8, true, 1 << 16);
        long length = stream.CanSeek ? stream.Length : 0;

        string ns = "";
        DumpType? current = null;
        int depth = 0;                 // brace depth relative to the type body
        bool inBlockComment = false;
        string? pendingRva = null;
        Match? pendingRvaMatch = null;
        int lineNo = 0;
        double lastReport = 0;
        var images = new List<string>();
        string? line;

        while ((line = reader.ReadLine()) != null)
        {
            lineNo++;
            if ((lineNo & 0x3FFF) == 0)
            {
                ct.ThrowIfCancellationRequested();
                if (length > 0 && progress != null)
                {
                    double p = (double)stream.Position / length;
                    if (p - lastReport > 0.005) { progress.Report(p); lastReport = p; }
                }
            }

            var t = line.Trim();
            if (t.Length == 0) continue;

            // Skip /* GenericInstMethod ... */ blocks
            if (inBlockComment) { if (t.Contains("*/")) inBlockComment = false; continue; }
            if (t.StartsWith("/*")) { if (!t.Contains("*/")) inBlockComment = true; continue; }

            if (current == null)
            {
                if (index.Types.Count == 0 && t.StartsWith(BackendMarker, StringComparison.Ordinal))
                {
                    // ModKit header (only honoured before the first type), e.g. "// ModKit-Backend: Mono"
                    var v = t[BackendMarker.Length..].Trim();
                    index.Backend = v.Equals("Mono", StringComparison.OrdinalIgnoreCase) ? DumpBackend.Mono
                                  : v.Equals("Il2Cpp", StringComparison.OrdinalIgnoreCase) ? DumpBackend.Il2Cpp
                                  : DumpBackend.Unknown;
                    continue;
                }
                if (t.StartsWith("// Namespace:")) { ns = t["// Namespace:".Length..].Trim(); continue; }
                if (t.StartsWith("// Image")) { var im = ImageRegex().Match(t); if (im.Success) images.Add(im.Groups["img"].Value); continue; }
                if (t.StartsWith("//") || t.StartsWith("[")) continue; // comments, attributes
                var m = TypeRegex().Match(t);
                if (m.Success)
                {
                    current = new DumpType
                    {
                        Namespace = ns,
                        Name = m.Groups["name"].Value.Trim(),
                        Kind = Enum.Parse<TypeKind>(m.Groups["kind"].Value, true),
                        Modifiers = m.Groups["mods"].Value.Trim(),
                        BaseTypes = m.Groups["bases"].Success ? SplitTopLevel(m.Groups["bases"].Value, ',') : new(),
                        TypeDefIndex = m.Groups["idx"].Success ? int.Parse(m.Groups["idx"].Value) : -1,
                        Line = lineNo
                    };
                    index.Types.Add(current);
                    depth = 0;
                }
                continue;
            }

            // Inside a type
            if (t == "{") { depth++; continue; }
            if (t == "}")
            {
                depth--;
                if (depth <= 0) { current = null; pendingRva = null; }
                continue;
            }
            if (t.StartsWith("//"))
            {
                var rm = RvaRegex().Match(t);
                if (rm.Success) { pendingRva = t; pendingRvaMatch = rm; }
                continue;
            }
            if (t.StartsWith("[")) continue; // attribute line

            var member = ParseMember(t, current, lineNo, pendingRva, pendingRvaMatch);
            if (member != null) current.Members.Add(member);
            if (member?.Kind == MemberKind.Method) { pendingRva = null; pendingRvaMatch = null; }
        }
        index.LineCount = lineNo;
        progress?.Report(1.0);
        return index;
    }

    public static DumpMember? ParseMember(string t, DumpType owner, int lineNo, string? rvaLine = null, Match? rva = null)
    {
        // Methods: "... Name(params) { }"
        if (t.Contains('(') && (t.EndsWith("{ }") || t.EndsWith("{}") || t.EndsWith(");")))
        {
            var m = MethodRegex().Match(t);
            if (m.Success)
            {
                var (mods, type) = SplitModifiers(m.Groups["pre"].Value);
                string Grp(string g) => rva != null && rva.Groups[g].Success ? rva.Groups[g].Value : null!;
                return new DumpMember
                {
                    Owner = owner, Kind = MemberKind.Method, Name = m.Groups["name"].Value, Type = type, Modifiers = mods,
                    Parameters = ParseParameters(m.Groups["params"].Value),
                    Rva = Grp("rva"), FileOffset = Grp("off"), Va = Grp("va"), Slot = Grp("slot"),
                    RawAddressLine = rvaLine, RawLine = t, Line = lineNo
                };
            }
        }
        // Properties: "... Name { get; set; }"
        if (t.EndsWith("}") && t.Contains('{'))
        {
            var m = PropertyRegex().Match(t);
            if (m.Success)
            {
                var (mods, type) = SplitModifiers(m.Groups["pre"].Value);
                var acc = m.Groups["acc"].Value;
                return new DumpMember
                {
                    Owner = owner, Kind = MemberKind.Property, Name = m.Groups["name"].Value, Type = type, Modifiers = mods,
                    HasGetter = acc.Contains("get"), HasSetter = acc.Contains("set"), RawLine = t, Line = lineNo
                };
            }
        }
        // Fields: "... name; // 0x10" or "const T NAME = value;"
        if (t.Contains(';'))
        {
            var m = FieldRegex().Match(t);
            if (m.Success)
            {
                var (mods, type) = SplitModifiers(m.Groups["pre"].Value);
                if (type.Length == 0) return null;
                return new DumpMember
                {
                    Owner = owner, Kind = MemberKind.Field, Name = m.Groups["name"].Value, Type = type, Modifiers = mods,
                    ConstValue = m.Groups["val"].Success ? m.Groups["val"].Value : null,
                    Offset = m.Groups["off"].Success ? m.Groups["off"].Value : null,
                    RawAddressLine = t, RawLine = t, Line = lineNo
                };
            }
        }
        return null;
    }

    /// <summary>Separates leading modifier keywords from the type ("public static readonly int" -> mods, "int").</summary>
    public static (string mods, string type) SplitModifiers(string pre)
    {
        var parts = pre.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int i = 0;
        // "ref" is a modifier only when followed by more tokens (ref return types)
        while (i < parts.Length - 1 && ModifierWords.Contains(parts[i])) i++;
        return (string.Join(' ', parts[..i]), string.Join(' ', parts[i..]));
    }

    public static List<DumpParameter> ParseParameters(string s)
    {
        var list = new List<DumpParameter>();
        if (string.IsNullOrWhiteSpace(s)) return list;
        foreach (var raw in SplitTopLevel(s, ','))
        {
            var p = raw.Trim();
            string? def = null;
            int eq = IndexOfTopLevel(p, '=');
            if (eq >= 0) { def = p[(eq + 1)..].Trim(); p = p[..eq].Trim(); }
            string modifier = "";
            foreach (var mw in new[] { "ref ", "out ", "in ", "params ", "this " })
                if (p.StartsWith(mw)) { modifier = mw.Trim(); p = p[mw.Length..].Trim(); break; }
            int sp = p.LastIndexOf(' ');
            if (sp < 0) list.Add(new DumpParameter(p, $"arg{list.Count}", modifier, def));
            else list.Add(new DumpParameter(p[..sp].Trim(), p[(sp + 1)..].Trim(), modifier, def));
        }
        return list;
    }

    /// <summary>Splits on a separator while ignoring separators inside &lt;&gt;, (), [].</summary>
    public static List<string> SplitTopLevel(string s, char sep)
    {
        var res = new List<string>();
        int level = 0, start = 0;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c is '<' or '(' or '[') level++;
            else if (c is '>' or ')' or ']') level--;
            else if (c == sep && level == 0) { res.Add(s[start..i].Trim()); start = i + 1; }
        }
        var last = s[start..].Trim();
        if (last.Length > 0) res.Add(last);
        return res;
    }

    private static int IndexOfTopLevel(string s, char ch)
    {
        int level = 0;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c is '<' or '(' or '[') level++;
            else if (c is '>' or ')' or ']') level--;
            else if (c == ch && level == 0) return i;
        }
        return -1;
    }
}
