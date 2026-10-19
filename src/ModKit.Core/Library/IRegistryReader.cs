namespace ModKit.Core.Library;

public enum RegistryRoot { CurrentUser, LocalMachine }

/// <summary>
/// Minimal registry abstraction so ModKit.Core stays free of Windows APIs.
/// The WPF app supplies a real implementation; tests supply a fake; null = no registry.
/// </summary>
public interface IRegistryReader
{
    string? GetString(RegistryRoot root, string keyPath, string valueName);
    IReadOnlyList<string> GetSubKeyNames(RegistryRoot root, string keyPath);
}
