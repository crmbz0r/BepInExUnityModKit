using System.Text.Json;
using System.Text.RegularExpressions;

namespace ModKit.Core.Dumper;

public enum DumperRuntimeKind { SelfContained, FrameworkDependent, Unknown }

public sealed record DumperRuntimeInfo(DumperRuntimeKind Kind, string? FrameworkName, string? FrameworkVersion, string? RollForward, string Reason)
{
    public string Display => Kind switch
    {
        DumperRuntimeKind.SelfContained => "self-contained (no .NET install needed)",
        DumperRuntimeKind.FrameworkDependent => $"needs {FrameworkName} {FrameworkVersion}",
        _ => "unknown runtime requirements"
    };
}

public sealed record InstalledRuntime(string Name, string Version);

/// <summary>Self-contained vs. framework-dependent detection and a registry-free .NET runtime probe.</summary>
public static class DumperRuntime
{
    public const string DownloadUrl = "https://dotnet.microsoft.com/download/dotnet/8.0";

    public static DumperRuntimeInfo Analyze(string exePath)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(exePath))!;
        if (PathCI.FileExists(dir, "hostfxr.dll") || PathCI.FileExists(dir, "coreclr.dll"))
            return new(DumperRuntimeKind.SelfContained, null, null, null, "hostfxr.dll/coreclr.dll found next to the exe");

        var rc = PathCI.Resolve(dir, Path.GetFileNameWithoutExtension(exePath) + ".runtimeconfig.json");
        if (rc == null || !File.Exists(rc))
            return new(DumperRuntimeKind.Unknown, null, null, null, "no *.runtimeconfig.json and no bundled runtime files");
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(rc), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (!doc.RootElement.TryGetProperty("runtimeOptions", out var ro))
                return new(DumperRuntimeKind.Unknown, null, null, null, "runtimeconfig has no runtimeOptions");
            if (ro.TryGetProperty("includedFrameworks", out _))
                return new(DumperRuntimeKind.SelfContained, null, null, null, "runtimeconfig lists includedFrameworks");
            string? roll = ro.TryGetProperty("rollForward", out var rf) ? rf.GetString() : null;
            var fws = new List<JsonElement>();
            if (ro.TryGetProperty("framework", out var fw)) fws.Add(fw);
            if (ro.TryGetProperty("frameworks", out var arr) && arr.ValueKind == JsonValueKind.Array) fws.AddRange(arr.EnumerateArray());
            var pick = fws.FirstOrDefault(f => string.Equals(f.GetProperty("name").GetString(), "Microsoft.NETCore.App", StringComparison.OrdinalIgnoreCase));
            if (pick.ValueKind == JsonValueKind.Undefined && fws.Count > 0) pick = fws[0];
            if (pick.ValueKind == JsonValueKind.Undefined)
                return new(DumperRuntimeKind.Unknown, null, null, roll, "runtimeconfig lists no framework");
            return new(DumperRuntimeKind.FrameworkDependent, pick.GetProperty("name").GetString(),
                       pick.TryGetProperty("version", out var v) ? v.GetString() : null, roll, "runtimeconfig.json requires a shared framework");
        }
        catch (Exception ex) when (ex is JsonException or IOException or KeyNotFoundException or InvalidOperationException)
        {
            return new(DumperRuntimeKind.Unknown, null, null, null, "runtimeconfig could not be read: " + ex.Message);
        }
    }

    /// <summary>Default dotnet install roots on Windows (DOTNET_ROOT first). No registry access.</summary>
    public static List<string> CandidateRoots(Func<string, string?> env)
    {
        var roots = new List<string>();
        void Add(string? p) { if (!string.IsNullOrWhiteSpace(p) && !roots.Contains(p, StringComparer.OrdinalIgnoreCase)) roots.Add(p); }
        Add(env("DOTNET_ROOT(x64)"));
        Add(env("DOTNET_ROOT"));
        foreach (var pf in new[] { env("ProgramW6432"), env("ProgramFiles") })
            if (!string.IsNullOrWhiteSpace(pf)) Add(Path.Combine(pf, "dotnet"));
        return roots;
    }

    /// <summary>Reads &lt;root&gt;/shared/&lt;FrameworkName&gt;/&lt;version&gt; folders (what hostfxr itself looks at).</summary>
    public static List<InstalledRuntime> FromSharedFolders(IEnumerable<string> roots)
    {
        var list = new List<InstalledRuntime>();
        foreach (var root in roots)
        {
            var shared = PathCI.Resolve(root, "shared");
            if (shared == null || !Directory.Exists(shared)) continue;
            try
            {
                foreach (var fw in Directory.EnumerateDirectories(shared))
                    foreach (var ver in Directory.EnumerateDirectories(fw))
                        list.Add(new InstalledRuntime(Path.GetFileName(fw), Path.GetFileName(ver)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return list;
    }

    /// <summary>Parses "dotnet --list-runtimes" lines like "Microsoft.NETCore.App 8.0.10 [C:\Program Files\dotnet\shared\...]".</summary>
    public static List<InstalledRuntime> ParseListRuntimes(string output)
    {
        var list = new List<InstalledRuntime>();
        foreach (Match m in Regex.Matches(output, @"^\s*(\S+)\s+(\d+\.\d+\.\d+\S*)\s+\[", RegexOptions.Multiline))
            list.Add(new InstalledRuntime(m.Groups[1].Value, m.Groups[2].Value));
        return list;
    }

    static Version? ParseVer(string? s)
    {
        if (s == null) return null;
        var m = Regex.Match(s, @"^(\d+)\.(\d+)(?:\.(\d+))?");
        return m.Success ? new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0) : null;
    }

    /// <summary>Roll-forward rules of the .NET host (default "Minor": same major, >= requested).</summary>
    public static bool Satisfies(IEnumerable<InstalledRuntime> installed, string frameworkName, string? requiredVersion, string? rollForward)
    {
        var req = ParseVer(requiredVersion) ?? new Version(0, 0, 0);
        var mode = (rollForward ?? "Minor").Trim();
        foreach (var r in installed)
        {
            if (!string.Equals(r.Name, frameworkName, StringComparison.OrdinalIgnoreCase)) continue;
            var v = ParseVer(r.Version);
            if (v == null || v < req) continue;
            bool ok = mode.ToLowerInvariant() switch
            {
                "major" or "latestmajor" => true,
                "latestpatch" or "disable" => v.Major == req.Major && v.Minor == req.Minor,
                _ => v.Major == req.Major
            };
            if (ok) return true;
        }
        return false;
    }

    /// <summary>
    /// True if the dumper can start: self-contained/unknown -> true; framework-dependent -> the shared framework folders
    /// under the dotnet roots are checked first, then "dotnet --list-runtimes" (if a runner is given) as a fallback.
    /// </summary>
    public static async Task<bool> IsRuntimeAvailableAsync(DumperRuntimeInfo info, IEnumerable<string> roots, IProcessRunner? runner, CancellationToken ct)
    {
        if (info.Kind != DumperRuntimeKind.FrameworkDependent || info.FrameworkName == null) return true;
        if (Satisfies(FromSharedFolders(roots), info.FrameworkName, info.FrameworkVersion, info.RollForward)) return true;
        if (runner == null) return false;
        var sb = new System.Text.StringBuilder();
        var o = await runner.RunAsync(new ProcessSpec("dotnet", new[] { "--list-runtimes" }, Path.GetTempPath()),
                                      l => { lock (sb) sb.AppendLine(l); }, TimeSpan.FromSeconds(15), ct);
        if (o.ExitCode != 0) return false;
        lock (sb) return Satisfies(ParseListRuntimes(sb.ToString()), info.FrameworkName, info.FrameworkVersion, info.RollForward);
    }

    public static string MissingRuntimeHint(DumperRuntimeInfo info) =>
        $"Il2CppDumper is framework-dependent and needs the {info.FrameworkName} {info.FrameworkVersion} runtime (x64), which was not found.\n\n"
        + $"Install the \".NET Runtime 8.0\" (x64) from:\n{DownloadUrl}\n\nThen try again. (The ModKit app itself does not need it - only the dumper does.)";
}
