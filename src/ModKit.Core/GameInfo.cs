namespace ModKit.Core;

public enum ScriptingBackend { Unknown, Mono, IL2CPP }
public enum Architecture { Unknown, X86, X64, Arm64 }

/// <summary>Result of inspecting a Unity game folder.</summary>
public sealed class GameInfo
{
    public string GameFolder { get; init; } = "";
    public string? ExePath { get; set; }
    public string? DataFolder { get; set; }
    public ScriptingBackend Backend { get; set; }
    public string? UnityVersion { get; set; }
    public string? UnityVersionSource { get; set; }
    public Architecture Architecture { get; set; }
    public BepInExInfo BepInEx { get; set; } = new();
    public List<string> Notes { get; } = new();
}

public sealed class BepInExInfo
{
    public bool Installed { get; set; }
    /// <summary>5 or 6 (0 if unknown).</summary>
    public int Major { get; set; }
    public string? Version { get; set; }
    /// <summary>"Mono", "IL2CPP" or null (BepInEx 5 is always Mono).</summary>
    public string? Flavor { get; set; }
    public bool HasDoorstop { get; set; }
    public bool HasInteropAssemblies { get; set; }
    public override string ToString() => !Installed ? "Not installed"
        : $"BepInEx {Version ?? Major.ToString()}{(Flavor != null ? $" ({Flavor})" : "")}{(HasDoorstop ? "" : " - doorstop missing!")}";
}
