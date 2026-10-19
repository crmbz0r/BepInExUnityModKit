using Microsoft.Win32;
using ModKit.Core.Library;

namespace ModKit.App.Services;

/// <summary>Real registry access for ModKit.Core's IRegistryReader (the Core library has no Windows APIs).</summary>
public sealed class WindowsRegistryReader : IRegistryReader
{
    private static RegistryKey Hive(RegistryRoot r) => r == RegistryRoot.CurrentUser ? Registry.CurrentUser : Registry.LocalMachine;

    public string? GetString(RegistryRoot root, string keyPath, string valueName)
    {
        try
        {
            using var k = Hive(root).OpenSubKey(keyPath);
            return k?.GetValue(valueName) as string;
        }
        catch { return null; } // missing key / no permission
    }

    public IReadOnlyList<string> GetSubKeyNames(RegistryRoot root, string keyPath)
    {
        try
        {
            using var k = Hive(root).OpenSubKey(keyPath);
            return k?.GetSubKeyNames() ?? Array.Empty<string>();
        }
        catch { return Array.Empty<string>(); }
    }
}
