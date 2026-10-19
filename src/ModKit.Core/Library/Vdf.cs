using System.Text;

namespace ModKit.Core.Library;

/// <summary>
/// A node of Valve's KeyValues text format (used by libraryfolders.vdf and appmanifest_*.acf).
/// Keys are case-insensitive. Values are either strings or child nodes.
/// </summary>
public sealed class VdfNode
{
    public Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, VdfNode> Children { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Keys in file order (values and children).</summary>
    public List<string> Keys { get; } = new();

    public string? this[string key] => Values.TryGetValue(key, out var v) ? v : null;
    public VdfNode? Child(string key) => Children.TryGetValue(key, out var c) ? c : null;
}

/// <summary>Small tolerant tokenizer/parser for VDF/ACF text.</summary>
public static class VdfParser
{
    public static VdfNode ParseFile(string path) => Parse(File.ReadAllText(path));

    public static VdfNode Parse(string text)
    {
        var root = new VdfNode();
        var stack = new Stack<VdfNode>();
        stack.Push(root);
        string? pendingKey = null;
        foreach (var (tok, isBrace) in Tokenize(text))
        {
            if (isBrace && tok == "{")
            {
                var child = new VdfNode();
                var key = pendingKey ?? "";
                stack.Peek().Children[key] = child;
                stack.Peek().Keys.Add(key);
                stack.Push(child);
                pendingKey = null;
            }
            else if (isBrace && tok == "}")
            {
                if (stack.Count > 1) stack.Pop();   // tolerate stray closing braces
                pendingKey = null;
            }
            else if (pendingKey == null) pendingKey = tok;
            else
            {
                stack.Peek().Values[pendingKey] = tok;
                stack.Peek().Keys.Add(pendingKey);
                pendingKey = null;
            }
        }
        return root;
    }

    private static IEnumerable<(string tok, bool isBrace)> Tokenize(string s)
    {
        int i = 0;
        while (i < s.Length)
        {
            char c = s[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '/' && i + 1 < s.Length && s[i + 1] == '/')
            {
                while (i < s.Length && s[i] != '\n') i++;
                continue;
            }
            if (c is '{' or '}') { yield return (c.ToString(), true); i++; continue; }
            if (c == '"')
            {
                var sb = new StringBuilder();
                i++;
                while (i < s.Length && s[i] != '"')
                {
                    if (s[i] == '\\' && i + 1 < s.Length)
                    {
                        char n = s[i + 1];
                        sb.Append(n switch { 'n' => '\n', 't' => '\t', '\\' => '\\', '"' => '"', _ => n });
                        i += 2;
                    }
                    else sb.Append(s[i++]);
                }
                i++; // closing quote
                yield return (sb.ToString(), false);
                continue;
            }
            // Unquoted token (also skips conditionals like [$WIN32] as plain tokens)
            int start = i;
            while (i < s.Length && !char.IsWhiteSpace(s[i]) && s[i] is not ('{' or '}' or '"')) i++;
            var t = s[start..i];
            if (t.StartsWith('[') && t.EndsWith(']')) continue; // ignore platform conditionals
            yield return (t, false);
        }
    }
}
