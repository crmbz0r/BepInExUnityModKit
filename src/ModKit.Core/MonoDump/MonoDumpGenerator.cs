using System.Text;
using ModKit.Core.Dumper;

namespace ModKit.Core.MonoDump;

/// <param name="Assemblies">Explicit DLL file names from the Managed folder (UI selection). Null = default selection
/// (game assemblies, or all of them when IncludeAllAssemblies is true).</param>
public sealed record MonoDumpRequest(string GameFolder, string? GameName, string? UnityVersion, string DumpsRoot, bool IncludeAllAssemblies,
    IReadOnlyList<string>? Assemblies = null);

/// <summary>
/// "Generate dump.cs" for Mono games: reads &lt;Name&gt;_Data/Managed with Mono.Cecil (no external tool, no download)
/// and writes Dumps/&lt;Game&gt;/&lt;Unity&gt;_&lt;yyyyMMdd-HHmm&gt;/dump.cs. Never writes into the game folder.
/// </summary>
public sealed class MonoDumpGenerator
{
    readonly Func<DateTime> _now;
    public MonoDumpGenerator(Func<DateTime>? now = null) => _now = now ?? (() => DateTime.Now);

    public Task<DumpResult> RunAsync(MonoDumpRequest req, Action<string> log, IProgress<double>? progress, CancellationToken ct) =>
        Task.Run(() => Run(req, log, progress, ct), CancellationToken.None);

    DumpResult Run(MonoDumpRequest req, Action<string> log, IProgress<double>? progress, CancellationToken ct)
    {
        var pre = MonoPrecheck.Check(req.GameFolder);
        if (!pre.Ok) return Fail(pre.Message);

        var assemblies = req.Assemblies != null
            ? MonoAssemblySelector.Resolve(pre.ManagedDir!, req.Assemblies)
            : MonoAssemblySelector.Select(pre.ManagedDir!, req.IncludeAllAssemblies);
        if (assemblies.Count == 0)
            return Fail(req.Assemblies != null
                ? "No assemblies selected. Tick at least one DLL in the Managed list."
                : "No game assemblies found in the Managed folder. Select the Unity/BCL assemblies you need from the list.");
        var mode = req.Assemblies != null ? "selected" : req.IncludeAllAssemblies ? "all" : "game only";
        log($"Mono assemblies ({assemblies.Count}, {mode}): {string.Join(", ", assemblies.Select(Path.GetFileName))}");

        var gameName = req.GameName ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(pre.GameFolder));
        var outDir = DumpPaths.BuildOutputDir(req.DumpsRoot, gameName, req.UnityVersion, _now());
        if (DumpPaths.IsSameOrInside(outDir, pre.GameFolder))
            return Fail("The dumps folder is inside the game folder. ModKit never writes into game folders - move ModKit somewhere else.");
        Directory.CreateDirectory(outDir);
        var tmp = Path.Combine(outDir, "dump.cs.tmp");
        var final = Path.Combine(outDir, "dump.cs");
        var logLines = new List<string>();
        void Log(string l) { lock (logLines) logLines.Add(l); log(l); }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        MonoDumpStats stats;
        try
        {
            using (var w = new StreamWriter(tmp, false, new UTF8Encoding(false), 1 << 16))
                stats = MonoDumpWriter.Write(assemblies, new MonoDumpHeader(gameName, req.UnityVersion, pre.ManagedDir!), w, Log, progress, ct);
        }
        catch (OperationCanceledException)
        {
            Cleanup(outDir, tmp);
            return new(false, false, false, true, outDir, null, null, "Dump cancelled.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Cleanup(outDir, tmp);
            return Fail("Could not write dump.cs: " + ex.Message);
        }

        if (stats.DumpedAssemblies.Count == 0)
        {
            Cleanup(outDir, tmp);
            return Fail("No assembly could be read (all were skipped):\n" + string.Join("\n", stats.SkippedAssemblies.Select(s => $"- {s.File}: {s.Reason}"))
                        + "\n\nThe assemblies may be obfuscated/encrypted. Try opening Assembly-CSharp.dll in dnSpy/ILSpy.");
        }
        File.Move(tmp, final);
        var summary = $"{stats.Types:N0} types, {stats.Members:N0} members from {stats.DumpedAssemblies.Count} assemblies in {sw.Elapsed.TotalSeconds:F1}s";
        Log("Done: " + summary);
        try { File.WriteAllLines(Path.Combine(outDir, DumpGenerator.LogFileName), logLines); } catch (IOException) { }

        bool incomplete = stats.SkippedAssemblies.Count > 0 || stats.FailedTypes > 0;
        var msg = incomplete
            ? $"dump.cs created ({summary}), but some parts were skipped:\n"
              + string.Join("\n", stats.SkippedAssemblies.Select(s => $"- {s.File}: {s.Reason}"))
              + (stats.FailedTypes > 0 ? $"\n- {stats.FailedTypes} type(s) could not be read (see log)" : "")
            : $"dump.cs created in {outDir} ({summary})";
        return new(true, incomplete, false, false, outDir, final, null, msg);
    }

    /// <summary>Removes only what this run created (temp file and the then-empty output folder).</summary>
    static void Cleanup(string outDir, string tmp)
    {
        try
        {
            if (File.Exists(tmp)) File.Delete(tmp);
            if (Directory.Exists(outDir) && !Directory.EnumerateFileSystemEntries(outDir).Any()) Directory.Delete(outDir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    static DumpResult Fail(string message) => new(false, false, false, false, null, null, null, message);
}
