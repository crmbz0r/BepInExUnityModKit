using System.Diagnostics;
using System.Text;

namespace ModKit.Core.Dumper;

public sealed record ProcessSpec(string FileName, IReadOnlyList<string> Arguments, string WorkingDirectory);
public sealed record ProcessOutcome(int? ExitCode, bool TimedOut, bool Cancelled, string? StartError);

/// <summary>Process execution behind an interface so the dump pipeline can be tested with a fake.</summary>
public interface IProcessRunner
{
    Task<ProcessOutcome> RunAsync(ProcessSpec spec, Action<string> onOutputLine, TimeSpan timeout, CancellationToken ct);
}

/// <summary>
/// Runs a console tool without a window, streams stdout/stderr line by line, closes stdin right away
/// (so "press any key"/ReadLine prompts fail fast instead of hanging) and kills the process tree on timeout/cancel.
/// </summary>
public sealed class SystemProcessRunner : IProcessRunner
{
    public async Task<ProcessOutcome> RunAsync(ProcessSpec spec, Action<string> onOutputLine, TimeSpan timeout, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(spec.FileName)
        {
            WorkingDirectory = spec.WorkingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var a in spec.Arguments) psi.ArgumentList.Add(a);

        using var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        proc.OutputDataReceived += (_, e) => { if (e.Data != null) onOutputLine(e.Data); };
        proc.ErrorDataReceived += (_, e) => { if (e.Data != null) onOutputLine("[stderr] " + e.Data); };
        try { if (!proc.Start()) return new(null, false, false, "Process could not be started."); }
        catch (Exception ex) { return new(null, false, false, ex.Message); }

        try { proc.StandardInput.Close(); } catch (IOException) { }
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        using var timeoutCts = new CancellationTokenSource(timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        try
        {
            await proc.WaitForExitAsync(linked.Token);
            proc.WaitForExit(); // flush remaining async output events
            return new(proc.ExitCode, false, false, null);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { }
            try { proc.WaitForExit(5000); } catch (InvalidOperationException) { }
            return new(null, TimedOut: !ct.IsCancellationRequested, Cancelled: ct.IsCancellationRequested, null);
        }
    }
}
