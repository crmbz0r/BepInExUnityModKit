using ModKit.Core.Dumper;
using ModKit.Core.UnityExplorer;

namespace ModKit.Core.UniTweak;

/// <summary>Defaults for the UniTweak GitHub source (overridable in ModKit.settings.json).</summary>
public static class UniTweakSource
{
    public const string DefaultOwner = "crmbz0r";
    public const string DefaultRepo = "UniTweak";
    /// <summary>Release zips are named UniTweak-&lt;version&gt;-IL2CPP|Mono-net35|Mono-net472.zip.</summary>
    public const string DefaultAssetPattern = "UniTweak-*.zip";
    public static DumperSource Default { get; } = new(DefaultOwner, DefaultRepo, DefaultAssetPattern);

    /// <summary>Config file written on first run (docs/CONFIG.md: BepInEx\config\com.crmbz0r.unitweak.cfg).</summary>
    public const string ConfigFileName = "com.crmbz0r.unitweak.cfg";
    /// <summary>Overlay.ToggleKey default (docs/CONFIG.md).</summary>
    public const string DefaultToggleKey = "F9";
    /// <summary>Pick.PickKey default (docs/CONFIG.md).</summary>
    public const string DefaultPickKey = "F10";

    public const string PluginFolderName = "UniTweak";
    public const string ManifestFileName = "UniTweak.manifest.json";
    public const string BackupFolderName = "UniTweak.backup";

    /// <summary>Folder, manifest and backup names for <see cref="UnityExplorerInstaller"/>. Both plugins live in BepInEx\plugins without colliding.</summary>
    public static PluginPackage Package { get; } = new("UniTweak", PluginFolderName, ManifestFileName, BackupFolderName);
}
