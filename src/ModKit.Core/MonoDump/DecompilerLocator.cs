using ModKit.Core.Dumper;

namespace ModKit.Core.MonoDump;

public sealed record DecompilerInfo(string Name, string ExePath);

/// <summary>Finds an installed ILSpy or dnSpy/dnSpyEx (PATH + common install folders). Never downloads anything.</summary>
public static class DecompilerLocator
{
    public static List<string> Candidates(Func<string, string?> env)
    {
        var list = new List<string>();
        void Add(string? root, params string[] rel) { if (!string.IsNullOrWhiteSpace(root)) list.Add(Path.Combine(new[] { root }.Concat(rel).ToArray())); }

        foreach (var dir in (env("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            Add(dir, "ILSpy.exe");
            Add(dir, "dnSpy.exe");
        }
        foreach (var pf in new[] { env("ProgramW6432"), env("ProgramFiles"), env("ProgramFiles(x86)") })
        {
            Add(pf, "ILSpy", "ILSpy.exe");
            Add(pf, "dnSpy", "dnSpy.exe");
            Add(pf, "dnSpyEx", "dnSpy.exe");
        }
        var local = env("LOCALAPPDATA");
        Add(local, "Programs", "ILSpy", "ILSpy.exe");          // ILSpy per-user installer / winget
        Add(local, "Microsoft", "WindowsApps", "ILSpy.exe");   // Microsoft Store app alias
        var home = env("USERPROFILE");
        Add(home, "scoop", "apps", "ilspy", "current", "ILSpy.exe");
        Add(home, "scoop", "apps", "dnspyex", "current", "dnSpy.exe");
        Add(home, "scoop", "apps", "dnspy", "current", "dnSpy.exe");
        var pd = env("ProgramData");
        Add(pd, "chocolatey", "lib", "ilspy", "tools", "ILSpy.exe");
        Add(pd, "chocolatey", "bin", "ILSpy.exe");
        Add(pd, "chocolatey", "bin", "dnSpy.exe");
        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>All installed decompilers, ILSpy entries first.</summary>
    public static List<DecompilerInfo> Find(Func<string, string?> env, Func<string, bool> fileExists) =>
        Candidates(env).Where(fileExists)
            .Select(p => new DecompilerInfo(Path.GetFileNameWithoutExtension(p).StartsWith("ILSpy", StringComparison.OrdinalIgnoreCase) ? "ILSpy" : "dnSpy", p))
            .OrderBy(d => d.Name == "ILSpy" ? 0 : 1)
            .ToList();

    public static ProcessSpec LaunchSpec(DecompilerInfo d, string assemblyPath) =>
        new(d.ExePath, new[] { assemblyPath }, Path.GetDirectoryName(d.ExePath) ?? Path.GetTempPath());

    public const string NotFoundHint =
        "No ILSpy or dnSpy installation was found (PATH, Program Files, %LOCALAPPDATA%\\Programs, Microsoft Store, Scoop, Chocolatey).\n\n"
        + "Install one of them yourself (ModKit does not download it):\n"
        + "- ILSpy: https://github.com/icsharpcode/ILSpy/releases (or: winget install icsharpcode.ILSpy)\n"
        + "- dnSpyEx: https://github.com/dnSpyEx/dnSpy/releases\n\n"
        + "Tip: add its folder to PATH if it is installed somewhere else.";
}
