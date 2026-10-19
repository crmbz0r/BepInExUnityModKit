using CommunityToolkit.Mvvm.ComponentModel;
using ModKit.Core;
using ModKit.Core.Library;

namespace ModKit.App.ViewModels;

/// <summary>
/// One DataGrid row. Wraps a GameEntry (the cached data) and adds display-only values.
/// DataGrid columns bind to these properties; calling Refresh() raises PropertyChanged
/// for all of them so the row redraws after an install/rescan.
/// </summary>
public sealed partial class GameRowViewModel : ObservableObject
{
    public GameRowViewModel(GameEntry entry) => Entry = entry;

    public GameEntry Entry { get; private set; }

    [ObservableProperty] private BepInExStatusKind statusKind;
    [ObservableProperty] private string statusText = "";
    [ObservableProperty] private bool isHidden;

    public string Name => Entry.Name;
    public string Path => Entry.Path;
    public string Backend => Entry.Backend.ToString();
    public string UnityVersion => Entry.UnityVersion ?? "?";
    public string Arch => Entry.Architecture.ToString().ToLowerInvariant();
    public int PluginCount => Entry.PluginCount;
    public bool HasBepInEx => Entry.BepInExInstalled;
    public string Source => Entry.Source.ToString();
    public bool IsOutdated => StatusKind == BepInExStatusKind.Outdated;
    public string ToolTip => Entry.Error != null ? "Detection error: " + Entry.Error
        : $"{Entry.ExePath}\nBepInEx: {Entry.BepInExVersion ?? "-"}{(Entry.InstalledByModKit ? "  [installed by ModKit]" : "")}";

    public void Update(GameEntry entry, string? latest5, string? latestBe)
    {
        Entry = entry;
        UpdateStatus(latest5, latestBe);
        OnPropertyChanged(string.Empty); // empty name = "all properties changed"
    }

    public void UpdateStatus(string? latest5, string? latestBe)
    {
        (StatusKind, StatusText) = BepInExStatus.Evaluate(Entry, latest5, latestBe);
        if (Entry.Error != null) StatusText += "  (error)";
        OnPropertyChanged(nameof(IsOutdated));
    }
}
