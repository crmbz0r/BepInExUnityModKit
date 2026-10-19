using System.Diagnostics;
using System.IO;

namespace ModKit.App.Services;

/// <summary>Finds Visual Studio (via vswhere) and VS Code.</summary>
public static class EditorLocator
{
    public static string? FindVisualStudio()
    {
        var vswhere = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Microsoft Visual Studio", "Installer", "vswhere.exe");
        if (!File.Exists(vswhere)) return null;
        try
        {
            var psi = new ProcessStartInfo(vswhere, "-latest -prerelease -property productPath")
            { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
            using var p = Process.Start(psi)!;
            var path = p.StandardOutput.ReadLine()?.Trim();
            p.WaitForExit(5000);
            return !string.IsNullOrEmpty(path) && File.Exists(path) ? path : null;
        }
        catch { return null; }
    }

    public static string? FindVsCode()
    {
        var candidates = new List<string>
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Microsoft VS Code", "Code.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft VS Code", "Code.exe"),
        };
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            // PATH usually contains "...\Microsoft VS Code\bin" with code.cmd; Code.exe sits one level up.
            try
            {
                if (File.Exists(Path.Combine(dir, "code.cmd")))
                    candidates.Add(Path.GetFullPath(Path.Combine(dir, "..", "Code.exe")));
            }
            catch { }
        }
        return candidates.FirstOrDefault(File.Exists);
    }
}
