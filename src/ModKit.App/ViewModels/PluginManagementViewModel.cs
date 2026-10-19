using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModKit.App.Services;
using ModKit.Core;
using ModKit.Core.Plugins;

namespace ModKit.App.ViewModels;

/// <summary>
/// Plugin Management tab: the games that have BepInEx (taken from the Game Library's scan results) on the left, the plugins and
/// patchers of the selected game on the right. All file work lives in ModKit.Core.Plugins (PluginManager, PluginProfiles).
/// </summary>
public sealed partial class PluginManagementViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly PluginProfileStore _profileStore = PluginProfileStore.Load();
    private int _loadVersion;

    public PluginManagementViewModel(MainViewModel main)
    {
        _main = main;
        // A separate CollectionViewSource: GetDefaultView(Rows) would return the Game Library's own view and share its filter.
        GamesView = new CollectionViewSource { Source = main.Library.Rows }.View;
        GamesView.Filter = o => o is GameRowViewModel r && r.HasBepInEx && !r.IsHidden;
        GamesView.SortDescriptions.Add(new SortDescription(nameof(GameRowViewModel.Name), ListSortDirection.Ascending));
        GamesView.CollectionChanged += (_, _) => OnPropertyChanged(nameof(ShowNoGamesHint));
    }

    public ICollectionView GamesView { get; }
    public ObservableCollection<PluginItem> Plugins { get; } = new();
    /// <summary>Saved plugin sets of the selected game.</summary>
    public ObservableCollection<PluginProfile> Profiles { get; } = new();

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasGame)), NotifyPropertyChangedFor(nameof(ShowSelectGameHint))]
    [NotifyCanExecuteChangedFor(nameof(AddPluginCommand), nameof(RefreshCommand), nameof(OpenPluginsFolderCommand), nameof(SaveProfileCommand))]
    private GameRowViewModel? selectedGame;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ToggleText))]
    [NotifyCanExecuteChangedFor(nameof(ToggleEnabledCommand), nameof(DeleteCommand), nameof(ShowInFolderCommand), nameof(OpenConfigCommand))]
    private PluginItem? selectedPlugin;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyProfileCommand), nameof(DeleteProfileCommand))]
    private PluginProfile? selectedProfile;

    [ObservableProperty] private string summary = "";
    [ObservableProperty] private string status = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddPluginCommand), nameof(RefreshCommand), nameof(ToggleEnabledCommand), nameof(DeleteCommand), nameof(ShowInFolderCommand),
        nameof(OpenPluginsFolderCommand), nameof(OpenConfigCommand), nameof(SaveProfileCommand), nameof(ApplyProfileCommand), nameof(DeleteProfileCommand))]
    private bool isBusy;

    public bool HasGame => SelectedGame != null;
    public bool ShowSelectGameHint => SelectedGame == null;
    public bool ShowNoGamesHint => !GamesView.Cast<object>().Any();
    public string ToggleText => SelectedPlugin?.State == PluginState.Enabled ? "Disable" : "Enable";

    private string? Game => SelectedGame?.Path;
    private bool CanAct() => Game != null && !IsBusy;
    private bool CanActOnPlugin() => CanAct() && SelectedPlugin != null;
    private bool CanSaveProfile() => CanAct() && Plugins.Count > 0;
    private bool CanUseProfile() => CanAct() && SelectedProfile != null;

    partial void OnSelectedGameChanged(GameRowViewModel? value) => _ = LoadPluginsAsync();

    /// <summary>Called when the tab is opened: the Library may have been rescanned, or files changed outside ModKit.</summary>
    public void OnTabShown()
    {
        GamesView.Refresh();
        OnPropertyChanged(nameof(ShowNoGamesHint));
        if (SelectedGame != null && !GamesView.Cast<GameRowViewModel>().Contains(SelectedGame)) SelectedGame = null;
        else _ = LoadPluginsAsync();
    }

    // ======================= loading =======================

    private async Task LoadPluginsAsync()
    {
        var game = SelectedGame;
        var version = ++_loadVersion;
        var keep = SelectedPlugin?.Key;
        Plugins.Clear();
        SelectedPlugin = null;
        LoadProfiles(game);
        SaveProfileCommand.NotifyCanExecuteChanged();
        if (game == null) { Summary = ""; return; }

        IsBusy = true;
        try
        {
            var items = await Task.Run(() => PluginManager.Scan(game.Path));
            if (version != _loadVersion) return;   // another game was selected meanwhile
            foreach (var i in items) Plugins.Add(i);
            SelectedPlugin = keep == null ? null : Plugins.FirstOrDefault(p => string.Equals(p.Key, keep, StringComparison.OrdinalIgnoreCase));
            var e = game.Entry;
            int disabled = items.Count(i => i.State != PluginState.Enabled);
            Summary = $"{game.Name}  -  BepInEx {e.BepInExVersion?.Split('+')[0] ?? "?"} ({e.Backend})  -  {items.Count(i => i.Kind == PluginKind.Plugin)} plugin item(s), "
                      + $"{items.Count(i => i.Kind == PluginKind.Patcher)} patcher(s)" + (disabled > 0 ? $", {disabled} disabled" : "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Summary = "";
            Status = "Could not read the plugin folders: " + ex.Message;
        }
        finally { if (version == _loadVersion) { IsBusy = false; SaveProfileCommand.NotifyCanExecuteChanged(); } }
    }

    /// <summary>Re-lists the selected game and updates its plugin count in the Game Library.</summary>
    private async Task ReloadAfterChange()
    {
        var game = Game;
        await LoadPluginsAsync();
        if (game != null) await _main.Library.RefreshGameAsync(game);
    }

    private void LoadProfiles(GameRowViewModel? game, string? select = null)
    {
        var keep = select ?? SelectedProfile?.Name;
        Profiles.Clear();
        if (game != null) foreach (var p in _profileStore.Get(game.Path)) Profiles.Add(p);
        SelectedProfile = keep == null ? null : Profiles.FirstOrDefault(p => string.Equals(p.Name, keep, StringComparison.OrdinalIgnoreCase));
    }

    // ======================= add =======================

    [RelayCommand(CanExecute = nameof(CanAct))]
    private Task Refresh() => ReloadAfterChange();

    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task AddPlugin()
    {
        var files = Dialogs.PickFiles("Select plugin DLL(s) or zip(s) to add", "Plugins (*.dll;*.zip)|*.dll;*.zip|All files (*.*)|*.*");
        if (files != null) await AddPaths(files);
    }

    /// <summary>Adds dropped (or picked) .dll files, plugin folders and .zip archives to BepInEx after one confirmation.</summary>
    public async Task AddPaths(IEnumerable<string> paths)
    {
        var game = Game;
        if (game == null) { Dialogs.Info("Select a game on the left first.", "Plugin Management"); return; }
        if (IsBusy) return;

        var plans = new List<AddPlan>();
        try
        {
            var problems = new List<string>();
            foreach (var p in paths)
            {
                try { plans.Add(await Task.Run(() => PluginManager.PlanAdd(game, p))); }   // a zip is extracted here, so not on the UI thread
                catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or FileNotFoundException or IOException or UnauthorizedAccessException)
                { problems.Add($"{Path.GetFileName(p.TrimEnd('\\', '/'))}: {ex.Message}"); }
            }
            if (plans.Count == 0)
            {
                Dialogs.Error(string.Join("\n", problems), "Nothing to add");
                return;
            }

            var lines = plans.Select(pl => "  " + pl.Name + (pl.IsZip || pl.Targets.Count > 1 || pl.Targets[0] != PluginManagerPath(pl) ? "  ->  " + string.Join(", ", pl.Targets.Select(t => t.Replace("BepInEx/", ""))) : "")
                                           + $"   ({pl.FileCount} file(s))"
                                           + (pl.WillReplace ? $"   <- REPLACES {pl.ReplaceCount} existing file(s)" : ""));
            var msg = $"Copy {plans.Count} item(s) into\n{Path.Combine(game, "BepInEx")}\n\n{string.Join("\n", lines)}";
            if (plans.Any(p => p.Files.Any(f => f.KeepExisting))) msg += "\n\nConfig files that already exist are kept as they are.";
            if (problems.Count > 0) msg += "\n\nSkipped:\n  " + string.Join("\n  ", problems);
            if (!Dialogs.Confirm(msg, "Add to " + SelectedGame!.Name)) return;

            IsBusy = true;
            try
            {
                foreach (var pl in plans)
                {
                    await Task.Run(() => PluginManager.Add(pl, overwrite: pl.WillReplace));
                    Status = $"Added {pl.Name}.";
                }
                if (plans.Count > 1) Status = $"Added {plans.Count} items.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Status = "Add failed.";
                Dialogs.Error(ex.Message + "\n\nIs the game running? Close it and try again.", "Add plugin");
            }
            finally { IsBusy = false; }
            await ReloadAfterChange();
        }
        finally { foreach (var pl in plans) pl.Dispose(); }   // deletes the extracted temp folders of zips
    }

    /// <summary>The path a loose .dll or folder gets directly (so the confirmation only spells out the target when it differs from the name).</summary>
    private static string PluginManagerPath(AddPlan pl) => "BepInEx/plugins/" + pl.Name;

    // ======================= enable / disable / delete =======================

    [RelayCommand(CanExecute = nameof(CanActOnPlugin))]
    private async Task ToggleEnabled()
    {
        var item = SelectedPlugin!;
        bool enable = item.State != PluginState.Enabled;
        IsBusy = true;
        ToggleResult result;
        try { result = await Task.Run(() => PluginManager.SetEnabled(item, enable)); }
        finally { IsBusy = false; }

        Status = $"{(enable ? "Enabled" : "Disabled")} {item.Name} ({result.Renamed} file(s) renamed).";
        if (result.Failed.Count > 0)
        {
            Status += $" {result.Failed.Count} failed.";
            Dialogs.Error("Some files could not be renamed:\n  " + string.Join("\n  ", result.Failed)
                          + "\n\nIf the game is running it keeps the DLLs locked. Close it and try again.", enable ? "Enable plugin" : "Disable plugin");
        }
        await ReloadAfterChange();
    }

    [RelayCommand(CanExecute = nameof(CanActOnPlugin))]
    private async Task Delete()
    {
        var game = Game!;
        var item = SelectedPlugin!;
        var what = item.IsFolder ? $"the folder '{item.Name}' with all {item.DllCount} DLL(s) and every other file in it" : $"'{item.Name}'";
        var msg = $"Move {what} to the Recycle Bin?\n\n{item.FullPath}";
        if (item.ManagedBy != null) msg += $"\n\nModKit installed this ({item.ManagedBy}). That is fine: ModKit's uninstall skips files that are already gone.";
        if (!Dialogs.Confirm(msg, "Delete plugin")) return;

        IsBusy = true;
        try
        {
            await Task.Run(() => PluginManager.Delete(game, item, RecycleBin.Delete));
            Status = $"Moved {item.Name} to the Recycle Bin.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException or InvalidOperationException)
        {
            Status = "Delete failed.";
            Dialogs.Error(ex.Message + "\n\nIf the game is running it keeps the DLLs locked. Close it and try again.", "Delete plugin");
        }
        finally { IsBusy = false; }
        await ReloadAfterChange();
    }

    // ======================= folders and config =======================

    [RelayCommand(CanExecute = nameof(CanActOnPlugin))]
    private void ShowInFolder()
    {
        var item = SelectedPlugin!;
        Dialogs.OpenPath(item.IsFolder ? item.FullPath : Path.GetDirectoryName(item.FullPath)!);
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void OpenPluginsFolder()
    {
        var dir = PathCI.Resolve(Game!, "BepInEx", "plugins");
        if (dir == null || !Directory.Exists(dir)) { Dialogs.Info("BepInEx\\plugins does not exist yet. Adding a plugin creates it.", "Plugin Management"); return; }
        Dialogs.OpenPath(dir);
    }

    /// <summary>Opens the plugin's settings file (BepInEx\config\&lt;GUID&gt;.cfg). It exists only after the game has run with the plugin once.</summary>
    [RelayCommand(CanExecute = nameof(CanActOnPlugin))]
    private void OpenConfig()
    {
        var item = SelectedPlugin!;
        var files = PluginManager.FindConfigFiles(Game!, item);
        if (files.Count == 1) { Dialogs.OpenInEditor(files[0]); Status = $"Opened {Path.GetFileName(files[0])}."; return; }
        var configDir = PathCI.Resolve(Game!, "BepInEx", "config");
        if (files.Count > 1 && configDir != null) { Dialogs.OpenPath(configDir); Status = $"{item.Name} has {files.Count} config files; opened the config folder."; return; }

        var expected = item.BepInPlugins.Select(p => p.Guid).Where(g => g.Length > 0).Select(g => g + ".cfg").ToList();
        Dialogs.Info(expected.Count == 0
            ? $"'{item.Name}' does not identify itself as a BepInEx plugin, so ModKit cannot tell which config file belongs to it."
            : $"'{item.Name}' has no config file yet.\n\nBepInEx creates it the first time the game runs with the plugin:\nBepInEx\\config\\{string.Join(" or ", expected)}\n\nStart the game once, close it, and try again.",
            "Plugin config");
    }

    // ======================= profiles =======================

    private void SaveProfiles()
    {
        try { _profileStore.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Dialogs.Error("Could not save the profiles: " + ex.Message, "Profiles"); }
    }

    /// <summary>Remembers which plugins are on and off right now under a name.</summary>
    [RelayCommand(CanExecute = nameof(CanSaveProfile))]
    private void SaveProfile()
    {
        var game = Game!;
        var typed = Dialogs.Prompt("Save profile", "Name for this set of enabled plugins (an existing name is replaced):",
            SelectedProfile?.Name ?? "");
        if (typed == null) return;
        var name = PluginProfiles.CleanName(typed);
        if (name == null) { Dialogs.Error($"Enter a name of 1 to {PluginProfiles.MaxNameLength} characters.", "Save profile"); return; }
        if (_profileStore.Get(game).Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
            && !Dialogs.Confirm($"A profile named '{name}' already exists for this game. Replace it with the current state?", "Replace profile")) return;

        var profile = PluginProfiles.Capture(name, Plugins);
        _profileStore.Upsert(game, profile);
        SaveProfiles();
        LoadProfiles(SelectedGame, name);
        Status = $"Saved profile '{name}' ({profile.Enabled.Count} on, {profile.Disabled.Count} off).";
    }

    /// <summary>Switches plugins on/off so the game matches the selected profile. Plugins added after the profile was saved are left alone.</summary>
    [RelayCommand(CanExecute = nameof(CanUseProfile))]
    private async Task ApplyProfile()
    {
        var profile = SelectedProfile!;
        var plan = PluginProfiles.Plan(profile, Plugins);
        if (!plan.HasChanges)
        {
            Dialogs.Info($"The plugins already match the profile '{profile.Name}'." + Extra(plan), "Apply profile");
            return;
        }
        var msg = $"Apply profile '{profile.Name}'?\n"
                  + (plan.ToEnable.Count > 0 ? $"\nSwitch ON ({plan.ToEnable.Count}):\n  " + string.Join("\n  ", plan.ToEnable.Take(12).Select(i => i.Name)) + (plan.ToEnable.Count > 12 ? "\n  ..." : "") : "")
                  + (plan.ToDisable.Count > 0 ? $"\n\nSwitch OFF ({plan.ToDisable.Count}):\n  " + string.Join("\n  ", plan.ToDisable.Take(12).Select(i => i.Name)) + (plan.ToDisable.Count > 12 ? "\n  ..." : "") : "")
                  + Extra(plan) + "\n\nClose the game first. Plugins are only renamed (.dll <-> .dll.disabled).";
        if (!Dialogs.Confirm(msg, "Apply profile")) return;

        IsBusy = true;
        var failed = new List<string>();
        int changed = 0;
        try
        {
            await Task.Run(() =>
            {
                foreach (var (item, enable) in plan.ToEnable.Select(i => (i, true)).Concat(plan.ToDisable.Select(i => (i, false))))
                {
                    var r = PluginManager.SetEnabled(item, enable);
                    changed += r.Renamed > 0 ? 1 : 0;
                    failed.AddRange(r.Failed);
                }
            });
        }
        finally { IsBusy = false; }

        Status = $"Applied profile '{profile.Name}': {changed} plugin(s) switched" + (failed.Count > 0 ? $", {failed.Count} file(s) failed." : ".");
        if (failed.Count > 0)
            Dialogs.Error("Some files could not be renamed:\n  " + string.Join("\n  ", failed.Take(10)) + "\n\nIf the game is running it keeps the DLLs locked. Close it and try again.", "Apply profile");
        await ReloadAfterChange();
    }

    private static string Extra(ProfilePlan plan) =>
        (plan.NotInProfile.Count > 0 ? $"\n\nNot in the profile, left as they are: {string.Join(", ", plan.NotInProfile.Take(8))}{(plan.NotInProfile.Count > 8 ? ", ..." : "")}" : "")
        + (plan.Missing.Count > 0 ? $"\n\nIn the profile but no longer installed: {string.Join(", ", plan.Missing.Take(8))}{(plan.Missing.Count > 8 ? ", ..." : "")}" : "");

    [RelayCommand(CanExecute = nameof(CanUseProfile))]
    private void DeleteProfile()
    {
        var profile = SelectedProfile!;
        if (!Dialogs.Confirm($"Delete the profile '{profile.Name}'?\n\nYour plugins are not changed.", "Delete profile")) return;
        _profileStore.Remove(Game!, profile.Name);
        SaveProfiles();
        LoadProfiles(SelectedGame, select: "");
        Status = $"Deleted profile '{profile.Name}'.";
    }
}
