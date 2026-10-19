namespace ModKit.Core.Plugins;

public enum PluginKind { Plugin, Patcher }

public enum PluginState { Enabled, Disabled, Mixed }

/// <summary>Name, GUID and version from a [BepInPlugin] attribute.</summary>
public sealed record BepInPluginInfo(string Guid, string Name, string Version);

/// <summary>One .dll (or disabled .dll.disabled / .dl_) inside a plugin item.</summary>
public sealed record PluginDll(string RelativePath, string FullPath, bool Enabled, long Size, bool Readable,
    IReadOnlyList<BepInPluginInfo> Plugins, string? FileVersion);

/// <summary>
/// One entry of the plugin list: a loose DLL, or a folder (with all DLLs inside it, recursively) directly under
/// BepInEx\plugins or BepInEx\patchers. Folders are one item because their DLLs belong together (plugin + libraries).
/// </summary>
public sealed class PluginItem
{
    public required string Name { get; init; }
    public required PluginKind Kind { get; init; }
    public required bool IsFolder { get; init; }
    public required string FullPath { get; init; }
    /// <summary>Game-relative path with '/' separators.</summary>
    public required string RelativePath { get; init; }
    public required IReadOnlyList<PluginDll> Dlls { get; init; }
    /// <summary>"UniTweak" / "UnityExplorer" when ModKit installed this item (its manifest lists the files), else null.</summary>
    public string? ManagedBy { get; init; }

    /// <summary>Identity that survives enabling/disabling (the path of a loose DLL changes to ".dll.disabled", its name does not).</summary>
    public string Key => $"{Kind}:{Name}";

    public int DllCount => Dlls.Count;
    public long SizeBytes => Dlls.Sum(d => d.Size);

    public PluginState State =>
        Dlls.All(d => d.Enabled) ? PluginState.Enabled :
        Dlls.All(d => !d.Enabled) ? PluginState.Disabled : PluginState.Mixed;

    public IEnumerable<BepInPluginInfo> BepInPlugins => Dlls.SelectMany(d => d.Plugins);

    /// <summary>Plugin = has a [BepInPlugin]; Library = readable assembly(ies) without one (dependency); Patcher; Unknown = unreadable (native or damaged).</summary>
    public string TypeText =>
        Kind == PluginKind.Patcher ? "Patcher" :
        BepInPlugins.Any() ? "Plugin" :
        Dlls.Any(d => d.Readable) ? "Library" : "Unknown";

    public string StateText => State switch
    {
        PluginState.Enabled => "Enabled",
        PluginState.Disabled => "Disabled",
        _ => "Partly disabled"
    };

    /// <summary>Plugin name from [BepInPlugin] (several are joined), else empty.</summary>
    public string PluginNames => string.Join(", ", BepInPlugins.Select(p => p.Name).Distinct());

    public string Version => BepInPlugins.Select(p => p.Version).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))
                             ?? Dlls.Select(d => d.FileVersion).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "";

    public string Guids => string.Join(", ", BepInPlugins.Select(p => p.Guid).Distinct());

    public string FilesText => IsFolder ? $"folder, {DllCount} DLL(s)" : "file";

    public string ToolTip =>
        $"{FullPath}\n{FilesText}" + (Guids.Length > 0 ? $"\nGUID: {Guids}" : "") + (ManagedBy != null ? $"\nInstalled by ModKit ({ManagedBy})" : "");
}

/// <summary>Result of enabling/disabling an item: files renamed and the ones that could not be (e.g. locked by a running game).</summary>
public sealed record ToggleResult(int Renamed, List<string> Failed);

/// <summary>One file an add operation copies. KeepExisting = never overwrite a file that is already there (used for config files).</summary>
public sealed record AddFile(string Source, string Target, bool Exists, bool KeepExisting);

/// <summary>
/// What adding a dropped .dll, plugin folder or .zip would do (shown in the confirmation before anything is copied).
/// For a zip, the archive was extracted to a temp folder; dispose the plan to delete it.
/// </summary>
public sealed class AddPlan : IDisposable
{
    /// <summary>What the user dropped.</summary>
    public required string Source { get; init; }
    /// <summary>Display name of what is added (file, folder or archive name).</summary>
    public required string Name { get; init; }
    public required IReadOnlyList<AddFile> Files { get; init; }
    /// <summary>Top-level items that are created or replaced, game-relative with '/' (e.g. "BepInEx/plugins/Cool").</summary>
    public required IReadOnlyList<string> Targets { get; init; }
    /// <summary>Disabled copies (x.dll.disabled / x.dl_) of DLLs that are being added; removed on add so the pair collapses into one.</summary>
    public IReadOnlyList<string> DisabledCopies { get; init; } = Array.Empty<string>();
    public string? TempDir { get; init; }

    public bool IsZip => TempDir != null;
    public int FileCount => Files.Count;
    public int DllCount => Files.Count(f => f.Target.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));
    /// <summary>Files that would overwrite existing ones (config files that are kept do not count) plus disabled copies that would be removed.</summary>
    public int ReplaceCount => Files.Count(f => f.Exists && !f.KeepExisting) + DisabledCopies.Count;
    public bool WillReplace => ReplaceCount > 0;

    public void Dispose()
    {
        if (TempDir == null) return;
        try { if (Directory.Exists(TempDir)) Directory.Delete(TempDir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
