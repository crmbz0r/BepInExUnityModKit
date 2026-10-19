using System.Text;

namespace ModKit.Core.Dumper;

public sealed record DumpRequest(
    string GameFolder, string? GameName, string? UnityVersion, string DumpsRoot,
    string DumperExe, string DumperDisplay, TimeSpan Timeout);

public sealed record DumpResult(
    bool Success, bool Incomplete, bool TimedOut, bool Cancelled,
    string? OutputDir, string? DumpCsPath, int? MetadataVersion, string Message);

/// <summary>
/// The whole "Generate dump.cs" pipeline without UI: precheck, metadata version, output folder,
/// non-interactive config, run the dumper, analyse the result.
/// </summary>
public sealed class DumpGenerator
{
    public const string LogFileName = "modkit-dumper.log";
    readonly IProcessRunner _runner;
    readonly Func<DateTime> _now;

    public DumpGenerator(IProcessRunner runner, Func<DateTime>? now = null)
    {
        _runner = runner;
        _now = now ?? (() => DateTime.Now);
    }

    public async Task<DumpResult> RunAsync(DumpRequest req, Action<string> log, CancellationToken ct)
    {
        var pre = Il2CppPrecheck.Check(req.GameFolder);
        if (!pre.Ok) return Fail(pre.Message);

        var md = MetadataHeader.Read(pre.MetadataPath!);
        if (!md.ValidMagic)
            return Fail($"{md.Error}\n\nIl2CppDumper only accepts plain metadata (it detects the file by this magic). "
                        + "Protected games need the metadata to be decrypted first (out of scope for ModKit).");
        log($"Metadata version: {md.Version}" + (ExperimentalCheck.IsExperimental(md.Version, req.UnityVersion) ? "  (experimental)" : ""));

        if (!File.Exists(req.DumperExe)) return Fail($"Il2CppDumper.exe not found: {req.DumperExe}", md.Version);

        var outDir = DumpPaths.BuildOutputDir(req.DumpsRoot, req.GameName ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(pre.GameFolder)), req.UnityVersion, _now());
        if (DumpPaths.IsSameOrInside(outDir, pre.GameFolder))
            return Fail("The dumps folder is inside the game folder. ModKit never writes into game folders - move ModKit somewhere else.", md.Version);
        Directory.CreateDirectory(outDir);   // must exist, otherwise the dumper writes next to itself

        var toolDir = Path.GetDirectoryName(req.DumperExe)!;
        if (DumperConfig.EnsureNonInteractive(toolDir)) log("config.json: RequireAnyKey set to false (no key prompt).");

        var spec = DumperCommand.Build(req.DumperExe, pre.GameAssemblyPath!, pre.MetadataPath!, outDir);
        log("> " + DumperCommand.ToDisplayString(spec));
        var lines = new List<string>();
        var outcome = await _runner.RunAsync(spec, l => { lock (lines) lines.Add(l); log(l); }, req.Timeout, ct);

        List<string> snapshot;
        lock (lines) snapshot = lines.ToList();
        var result = Analyze(outDir, outcome, snapshot, md.Version, req.UnityVersion, req.DumperDisplay, req.Timeout);
        Finish(outDir, result, snapshot, spec);
        return result;
    }

    /// <summary>Pure result analysis (unit-tested): dump.cs present? exit code? errors in the log?</summary>
    public static DumpResult Analyze(string outDir, ProcessOutcome o, IReadOnlyList<string> log, int? metadataVersion,
        string? unityVersion, string dumperDisplay, TimeSpan timeout)
    {
        var dumpCs = PathCI.Resolve(outDir, "dump.cs");
        bool hasDump = dumpCs != null && new FileInfo(dumpCs).Length > 0;
        var errors = log.Where(IsErrorLine).ToList();
        string Context() => $"Metadata version: {metadataVersion?.ToString() ?? "?"}"
                            + (ExperimentalCheck.IsExperimental(metadataVersion, unityVersion) ? " (experimental)" : "")
                            + $" | Unity: {unityVersion ?? "?"} | Dumper: {dumperDisplay}";

        if (o.Cancelled) return new(false, false, false, true, outDir, null, metadataVersion, "Dump cancelled.");
        if (o.StartError != null)
            return new(false, false, false, false, outDir, null, metadataVersion, $"Il2CppDumper could not be started: {o.StartError}\n\n{Context()}");
        if (o.TimedOut)
            return new(false, false, true, false, outDir, hasDump ? dumpCs : null, metadataVersion,
                $"Il2CppDumper did not finish within {timeout.TotalMinutes:0} minutes and was stopped.\n\n{Context()}\n\n"
                + "It may be waiting for input (manual mode) or stuck on unsupported/protected data. Try another dumper source.");

        if (!hasDump)
        {
            var sb = new StringBuilder("Il2CppDumper did not produce dump.cs.\n\n");
            sb.AppendLine(Context());
            sb.AppendLine($"Exit code: {o.ExitCode?.ToString() ?? "?"}");
            if (errors.Count > 0) sb.AppendLine($"First error: {errors[0].Trim()}");
            sb.AppendLine();
            sb.AppendLine("Likely causes:");
            foreach (var c in LikelyCauses(log, metadataVersion)) sb.AppendLine("- " + c);
            sb.AppendLine();
            sb.Append("Try another dumper source via 'Dumper source...' (e.g. a different fork, or Perfare/Il2CppDumper for Unity 2022 and older).");
            return new(false, false, false, false, outDir, null, metadataVersion, sb.ToString());
        }

        if (o.ExitCode != 0 || errors.Count > 0)
            return new(true, true, false, false, outDir, dumpCs, metadataVersion,
                $"dump.cs was created, but the dumper reported problems - the dump may be incomplete.\n\n{Context()}\n"
                + $"Exit code: {o.ExitCode}" + (errors.Count > 0 ? $"\nFirst error: {errors[0].Trim()}" : "")
                + "\n\nIf types or members are missing, try another dumper source.");

        return new(true, false, false, false, outDir, dumpCs, metadataVersion, $"dump.cs created in {outDir}");
    }

    public static bool IsErrorLine(string line) =>
        line.Contains("ERROR", StringComparison.Ordinal) || line.Contains("Exception", StringComparison.Ordinal)
        || line.TrimStart().StartsWith("at ", StringComparison.Ordinal) && line.Contains('(');

    public static List<string> LikelyCauses(IReadOnlyList<string> log, int? metadataVersion)
    {
        var all = string.Join("\n", log);
        var causes = new List<string>();
        if (all.Contains("il2cpp file not supported", StringComparison.OrdinalIgnoreCase))
            causes.Add("GameAssembly.dll was not recognised as an IL2CPP binary (packed/protected executable, or the wrong file).");
        if (all.Contains("not supported", StringComparison.OrdinalIgnoreCase) || metadataVersion >= ExperimentalCheck.MetadataVersionThreshold)
            causes.Add($"Unsupported metadata version ({metadataVersion?.ToString() ?? "?"}) for this dumper build.");
        if (all.Contains("not valid metadata", StringComparison.OrdinalIgnoreCase) || all.Contains("encrypted", StringComparison.OrdinalIgnoreCase))
            causes.Add("Encrypted or obfuscated global-metadata.dat (protected game).");
        if (all.Contains("auto mode", StringComparison.OrdinalIgnoreCase))
            causes.Add("The dumper could not locate CodeRegistration/MetadataRegistration automatically (protected or unusual GameAssembly.dll).");
        if (causes.Count == 0)
            causes.Add("Unsupported metadata/Unity version, or encrypted metadata / a GameAssembly.dll protected by a packer or anti-cheat.");
        return causes;
    }

    static void Finish(string outDir, DumpResult r, List<string> lines, ProcessSpec spec)
    {
        try
        {
            bool empty = Directory.Exists(outDir) && !Directory.EnumerateFileSystemEntries(outDir).Any();
            if (!r.Success && empty) { Directory.Delete(outDir); return; }   // folder was created by us moments ago
            if (Directory.Exists(outDir))
                File.WriteAllLines(Path.Combine(outDir, LogFileName), new[] { "> " + DumperCommand.ToDisplayString(spec) }.Concat(lines));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    static DumpResult Fail(string message, int? md = null) => new(false, false, false, false, null, null, md, message);
}
