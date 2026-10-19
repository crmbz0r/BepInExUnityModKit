using System.Text.Json;
using System.Text.Json.Nodes;

namespace ModKit.Core.Dumper;

/// <summary>
/// Command line for Il2CppDumper (Perfare and c01ns fork share it):
///   Il2CppDumper.exe &lt;executable-file&gt; &lt;global-metadata&gt; &lt;output-directory&gt;
/// The tool classifies arguments itself (metadata by its magic, output dir by Directory.Exists),
/// so the output directory must already exist - otherwise it silently writes next to the dumper.
/// </summary>
public static class DumperCommand
{
    public static ProcessSpec Build(string dumperExe, string gameAssembly, string metadata, string outputDir)
    {
        if (!Path.IsPathRooted(dumperExe) || !Path.IsPathRooted(gameAssembly) || !Path.IsPathRooted(metadata) || !Path.IsPathRooted(outputDir))
            throw new ArgumentException("All dumper paths must be absolute.");
        var output = Path.TrimEndingDirectorySeparator(outputDir);
        return new ProcessSpec(dumperExe, new[] { gameAssembly, metadata, output }, Path.GetDirectoryName(dumperExe)!);
    }

    /// <summary>Human-readable command line for the log (the real call uses ArgumentList, no manual quoting).</summary>
    public static string ToDisplayString(ProcessSpec spec) =>
        string.Join(" ", new[] { spec.FileName }.Concat(spec.Arguments).Select(a => a.Contains(' ') ? $"\"{a}\"" : a));
}

/// <summary>Edits the dumper's config.json (only inside the ModKit-managed tool folder).</summary>
public static class DumperConfig
{
    public const string FileName = "config.json";

    /// <summary>
    /// Sets "RequireAnyKey": false so the dumper does not wait for a key press at the end
    /// (Console.ReadKey would throw/hang with redirected input). Other options are preserved.
    /// Creates a minimal config if it is missing (the dumper crashes without one). Returns true if the file changed.
    /// </summary>
    public static bool EnsureNonInteractive(string toolExeDir)
    {
        var path = PathCI.Resolve(toolExeDir, FileName) ?? Path.Combine(toolExeDir, FileName);
        JsonObject obj;
        if (File.Exists(path))
        {
            try { obj = JsonNode.Parse(File.ReadAllText(path), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject ?? new JsonObject(); }
            catch (JsonException) { obj = new JsonObject(); }
        }
        else obj = new JsonObject();

        if (obj.TryGetPropertyValue("RequireAnyKey", out var v) && v is JsonValue jv && jv.TryGetValue<bool>(out var b) && !b) return false;
        obj["RequireAnyKey"] = false;
        File.WriteAllText(path, obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return true;
    }

    public static bool? ReadRequireAnyKey(string toolExeDir)
    {
        var path = PathCI.Resolve(toolExeDir, FileName);
        if (path == null) return null;
        try { return JsonNode.Parse(File.ReadAllText(path))?["RequireAnyKey"]?.GetValue<bool>(); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException) { return null; }
    }
}
