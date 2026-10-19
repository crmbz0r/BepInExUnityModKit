using System.Reflection;

namespace ModKit.App.Services;

/// <summary>The running version, taken from the csproj &lt;Version&gt; (without the "+commit" suffix .NET appends).</summary>
public static class AppVersion
{
    public static string Current { get; } = Read();

    static string Read()
    {
        var asm = typeof(AppVersion).Assembly;
        var v = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? asm.GetName().Version?.ToString() ?? "0.0.0";
        var plus = v.IndexOf('+');
        return plus > 0 ? v[..plus] : v;
    }
}
