namespace ModKit.Core.Library;

public enum GameSource { Steam, Epic, GOG, Custom, Manual }

/// <summary>A folder found by a source, before Unity detection.</summary>
public sealed record GameCandidate(string Name, string Path, GameSource Source, string? AppId = null);

/// <summary>One detected Unity game (serialized into the library cache).</summary>
public sealed class GameEntry
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public GameSource Source { get; set; }
    public string? AppId { get; set; }
    public string? ExePath { get; set; }
    public ScriptingBackend Backend { get; set; }
    public string? UnityVersion { get; set; }
    public Architecture Architecture { get; set; }
    public bool BepInExInstalled { get; set; }
    public int BepInExMajor { get; set; }
    public string? BepInExVersion { get; set; }
    public string? BepInExFlavor { get; set; }
    public bool HasDoorstop { get; set; }
    public bool InstalledByModKit { get; set; }
    public int PluginCount { get; set; }
    public DateTime ScannedAtUtc { get; set; }
    public string? Error { get; set; }

    public BepInExInfo ToBepInExInfo() => new()
    {
        Installed = BepInExInstalled, Major = BepInExMajor, Version = BepInExVersion,
        Flavor = BepInExFlavor, HasDoorstop = HasDoorstop
    };
}
