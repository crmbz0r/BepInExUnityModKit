using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Windows;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModKit.App.Services;
using ModKit.Core;
using ModKit.Core.Dumper;
using ModKit.Core.Library;

namespace ModKit.App.ViewModels;

/// <summary>
/// ViewModel for tab 4 (Game Library). Reuses GameInspector (via GameScanner.Detect),
/// BepInExDownloader and BepInExInstaller from ModKit.Core.
/// </summary>
public sealed partial class GameLibraryViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly GameLibraryStore _store;
    private readonly BepInExDownloader _downloader = new(new HttpClient { Timeout = TimeSpan.FromSeconds(60) });
    private CancellationTokenSource? _scanCts;
    private Task? _latestTask;
    // Session caches: resolved package per backend/arch and downloaded zip per URL
    private readonly Dictionary<(ScriptingBackend, Architecture), BepInExPackage> _packages = new();
    private readonly Dictionary<string, string> _zipCache = new();

    public GameLibraryViewModel(MainViewModel main)
    {
        _main = main;
        _store = GameLibraryStore.Load();
        CustomRoots = new ObservableCollection<string>(_store.CustomRoots);
        // ICollectionView adds sorting/filtering on top of the collection without copying it.
        // The DataGrid binds to GamesView, so column-header sorting and our Filter both apply.
        GamesView = CollectionViewSource.GetDefaultView(Rows);
        GamesView.Filter = o => FilterRow((GameRowViewModel)o);
        foreach (var g in _store.Games) Rows.Add(new GameRowViewModel(g) { IsHidden = _store.IsHidden(g.Path) });
        RefreshStatuses();
        Status = _store.Games.Count == 0
            ? "No cached games yet - click 'Scan for games'."
            : $"{_store.Games.Count} cached game(s) from {_store.LastScanUtc?.ToLocalTime():g}. Click 'Rescan' to refresh.";
        _latestTask = FetchLatestVersionsAsync();
    }

    public ObservableCollection<GameRowViewModel> Rows { get; } = new();
    public ICollectionView GamesView { get; }
    public ObservableCollection<string> CustomRoots { get; }

    /// <summary>Set by the View (DataGrid.SelectedItems cannot be bound directly).</summary>
    public List<GameRowViewModel> SelectedRows { get; private set; } = new();

    [ObservableProperty] private string searchText = "";
    [ObservableProperty] private string backendFilter = "All";   // All / Mono / IL2CPP / Unknown
    [ObservableProperty] private bool showHidden;
    [ObservableProperty] private bool includeSteam = true;
    [ObservableProperty] private bool includeEpic = true;
    [ObservableProperty] private bool includeGog = true;
    [ObservableProperty] private string? selectedRoot;
    [ObservableProperty] private string status = "";
    [ObservableProperty] private string latestInfo = "Latest BepInEx: checking...";
    [ObservableProperty] private string log = "";
    [ObservableProperty] private double progress;
    [ObservableProperty] private bool progressIndeterminate;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand), nameof(InstallSelectedCommand), nameof(UninstallSelectedCommand), nameof(UpdateAllOutdatedCommand), nameof(RefreshSelectedCommand),
        nameof(BackupSelectedCommand), nameof(RestoreBackupCommand))]
    private bool isBusy;

    public string ScanButtonText => _store.LastScanUtc == null ? "Scan for games" : "Rescan";
    public int VisibleCount => GamesView.Cast<object>().Count();

    // Backend filter is bound to RadioButtons, one bool per option.
    public bool FilterAll { get => BackendFilter == "All"; set { if (value) BackendFilter = "All"; } }
    public bool FilterMono { get => BackendFilter == "Mono"; set { if (value) BackendFilter = "Mono"; } }
    public bool FilterIl2Cpp { get => BackendFilter == "IL2CPP"; set { if (value) BackendFilter = "IL2CPP"; } }
    public bool FilterUnknown { get => BackendFilter == "Unknown"; set { if (value) BackendFilter = "Unknown"; } }

    partial void OnSearchTextChanged(string value) => RefreshView();
    partial void OnShowHiddenChanged(bool value) => RefreshView();
    partial void OnBackendFilterChanged(string value)
    {
        OnPropertyChanged(nameof(FilterAll)); OnPropertyChanged(nameof(FilterMono));
        OnPropertyChanged(nameof(FilterIl2Cpp)); OnPropertyChanged(nameof(FilterUnknown));
        RefreshView();
    }

    private void RefreshView() { GamesView.Refresh(); OnPropertyChanged(nameof(VisibleCount)); }

    private bool FilterRow(GameRowViewModel r)
    {
        if (r.IsHidden && !ShowHidden) return false;
        if (BackendFilter != "All" && r.Backend != BackendFilter) return false;
        if (string.IsNullOrWhiteSpace(SearchText)) return true;
        var q = SearchText.Trim();
        return r.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || r.Path.Contains(q, StringComparison.OrdinalIgnoreCase)
            || r.StatusText.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    public void SetSelection(IEnumerable<GameRowViewModel> rows)
    {
        SelectedRows = rows.ToList();
        InstallSelectedCommand.NotifyCanExecuteChanged();
        UninstallSelectedCommand.NotifyCanExecuteChanged();
        RefreshSelectedCommand.NotifyCanExecuteChanged();
        BackupSelectedCommand.NotifyCanExecuteChanged();
        RestoreBackupCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(SelectionInfo));
    }

    public string SelectionInfo => SelectedRows.Count switch
    {
        0 => "No game selected",
        1 => SelectedRows[0].Name,
        var n => $"{n} games selected"
    };

    private void AppendLog(string line) =>
        Application.Current.Dispatcher.Invoke(() => Log += $"[{DateTime.Now:HH:mm:ss}] {line}\n");

    private void SaveStore()
    {
        _store.CustomRoots = CustomRoots.ToList();
        _store.Games = Rows.Select(r => r.Entry).ToList();
        try { _store.Save(); } catch (Exception ex) { AppendLog("Could not save library cache: " + ex.Message); }
    }

    // ---------------- Latest versions (once per session) ----------------

    private async Task FetchLatestVersionsAsync()
    {
        try
        {
            var be = await _downloader.ResolveAsync(ScriptingBackend.IL2CPP, Architecture.X64);
            var st = await _downloader.ResolveAsync(ScriptingBackend.Mono, Architecture.X64);
            _store.LatestBleedingEdge = be.Version;
            _store.LatestStable5 = st.Source == "built-in fallback" ? _store.LatestStable5 ?? st.Version : st.Version;
            _store.LatestCheckedUtc = DateTime.UtcNow;
            LatestInfo = $"Latest BepInEx: 5 = {_store.LatestStable5}, 6 BE = {BepInExStatus.Short(_store.LatestBleedingEdge)}";
            SaveStore();
        }
        catch (Exception ex)
        {
            LatestInfo = _store.LatestCheckedUtc != null
                ? $"Offline - using cached latest versions from {_store.LatestCheckedUtc?.ToLocalTime():g}"
                : "Offline - latest BepInEx versions unknown (Outdated cannot be determined).";
            AppendLog("Latest version check failed: " + ex.Message);
        }
        RefreshStatuses();
    }

    private void RefreshStatuses()
    {
        foreach (var r in Rows) r.UpdateStatus(_store.LatestStable5, _store.LatestBleedingEdge);
        RefreshView();
        UpdateAllOutdatedCommand.NotifyCanExecuteChanged();
    }

    // ---------------- Scanning ----------------

    private bool NotBusy() => !IsBusy;
    private bool HasSelection() => !IsBusy && SelectedRows.Count > 0;

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task Scan()
    {
        _scanCts = new CancellationTokenSource();
        IsBusy = true; ProgressIndeterminate = true; Progress = 0;
        AppendLog("Scanning for Unity games ...");
        try
        {
            var opts = new ScanOptions
            {
                IncludeSteam = IncludeSteam, IncludeEpic = IncludeEpic, IncludeGog = IncludeGog,
                CustomRoots = CustomRoots.ToList(), ManualFolders = _store.ManualFolders.ToList(),
                Registry = new WindowsRegistryReader()
            };
            var prog = new Progress<ScanProgress>(p =>
            {
                Status = p.Total > 0 ? $"{p.Phase} {p.Done}/{p.Total} ..." : p.Phase + " ...";
                ProgressIndeterminate = p.Phase != "Detecting";
                if (p.Total > 0) Progress = 100.0 * p.Done / p.Total;
            });
            var games = await GameScanner.ScanAsync(opts, prog, AppendLog, _scanCts.Token);
            Rows.Clear();
            foreach (var g in games) Rows.Add(new GameRowViewModel(g) { IsHidden = _store.IsHidden(g.Path) });
            _store.LastScanUtc = DateTime.UtcNow;
            SaveStore();
            RefreshStatuses();
            OnPropertyChanged(nameof(ScanButtonText));
            Status = $"{games.Count} Unity game(s) found.";
            AppendLog(Status);
        }
        catch (OperationCanceledException) { Status = "Scan cancelled (previous results kept)."; AppendLog(Status); }
        catch (Exception ex) { Status = "Scan failed."; AppendLog("ERROR: " + ex.Message); Dialogs.Error(Dialogs.Describe(ex)); }
        finally { IsBusy = false; ProgressIndeterminate = false; Progress = 0; }
    }

    [RelayCommand] private void CancelScan() => _scanCts?.Cancel();

    [RelayCommand]
    private void AddRoot()
    {
        var f = Dialogs.PickFolder("Add a folder that contains games (scanned one level deep)");
        if (f == null || CustomRoots.Contains(f, StringComparer.OrdinalIgnoreCase)) return;
        CustomRoots.Add(f);
        SaveStore();
        AppendLog($"Custom folder added: {f}  (click Rescan to include it)");
    }

    [RelayCommand]
    private void RemoveRoot()
    {
        if (SelectedRoot == null) return;
        CustomRoots.Remove(SelectedRoot);
        SaveStore();
    }

    [RelayCommand]
    private async Task AddGame()
    {
        var f = Dialogs.PickFolder("Select a single game folder");
        if (f == null) return;
        var check = UnityFolderDetector.Check(f);
        AppendLog($"Manual folder {(check.IsUnity ? "accepted" : "rejected")}: {f} - {check.Reason}");
        if (!check.IsUnity)
        {
            Dialogs.Error($"This folder is not recognized as a Unity game:\n{check.Reason}");
            return;
        }
        if (!_store.ManualFolders.Contains(f, StringComparer.OrdinalIgnoreCase)) _store.ManualFolders.Add(f);
        _store.HiddenPaths.RemoveAll(p => string.Equals(p, f, StringComparison.OrdinalIgnoreCase));
        var entry = await Task.Run(() => GameScanner.Detect(new GameCandidate(System.IO.Path.GetFileName(f), f, GameSource.Manual)));
        var existing = Rows.FirstOrDefault(r => string.Equals(r.Path, f, StringComparison.OrdinalIgnoreCase));
        if (existing != null) { existing.IsHidden = false; existing.Update(entry, _store.LatestStable5, _store.LatestBleedingEdge); }
        else Rows.Add(NewRow(entry));
        SaveStore(); RefreshView();
        AppendLog($"Added {entry.Name}");
    }

    private GameRowViewModel NewRow(GameEntry e)
    {
        var r = new GameRowViewModel(e);
        r.UpdateStatus(_store.LatestStable5, _store.LatestBleedingEdge);
        return r;
    }

    [RelayCommand]
    private void HideSelected()
    {
        foreach (var r in SelectedRows.ToList())
        {
            if (r.IsHidden)
            {   // second "hide" on a visible hidden row = unhide
                r.IsHidden = false;
                _store.HiddenPaths.RemoveAll(p => string.Equals(p, r.Path, StringComparison.OrdinalIgnoreCase));
                continue;
            }
            r.IsHidden = true;
            if (!_store.IsHidden(r.Path)) _store.HiddenPaths.Add(r.Path);
            // Manual entries are removed completely
            if (r.Entry.Source == GameSource.Manual)
            {
                _store.ManualFolders.RemoveAll(p => string.Equals(p, r.Path, StringComparison.OrdinalIgnoreCase));
                Rows.Remove(r);
            }
        }
        SaveStore(); RefreshView();
    }

    [RelayCommand]
    private void UnhideAll()
    {
        _store.HiddenPaths.Clear();
        foreach (var r in Rows) r.IsHidden = false;
        SaveStore(); RefreshView();
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task RefreshSelected() => await RefreshRows(SelectedRows.ToList());

    /// <summary>Re-detects one game after something changed in its folder (e.g. plugins added or removed in the Plugin Management tab).</summary>
    public Task RefreshGameAsync(string gamePath)
    {
        var row = Rows.FirstOrDefault(r => string.Equals(r.Path, gamePath, StringComparison.OrdinalIgnoreCase));
        return row == null ? Task.CompletedTask : RefreshRows(new List<GameRowViewModel> { row });
    }

    private async Task RefreshRows(List<GameRowViewModel> rows)
    {
        foreach (var r in rows)
        {
            var c = new GameCandidate(r.Entry.Name, r.Path, r.Entry.Source, r.Entry.AppId);
            var e = await Task.Run(() => GameScanner.Detect(c));
            r.Update(e, _store.LatestStable5, _store.LatestBleedingEdge);
        }
        SaveStore(); RefreshView();
        UpdateAllOutdatedCommand.NotifyCanExecuteChanged();
    }

    // ---------------- Install / update / uninstall ----------------

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task InstallSelected() => InstallBatch(SelectedRows.ToList(), "Install / update BepInEx");

    private bool AnyOutdated() => !IsBusy && Rows.Any(r => r.IsOutdated && !r.IsHidden);

    /// <summary>Updates outdated games in the selection (if 2+ selected) or all visible outdated games.</summary>
    [RelayCommand(CanExecute = nameof(AnyOutdated))]
    private Task UpdateAllOutdated()
    {
        var pool = SelectedRows.Count > 1 ? SelectedRows : GamesView.Cast<GameRowViewModel>().ToList();
        var rows = pool.Where(r => r.IsOutdated).ToList();
        if (rows.Count == 0) { Dialogs.Info("No outdated games in the current selection/filter."); return Task.CompletedTask; }
        return InstallBatch(rows, "Update all outdated");
    }

    private async Task<string> GetZipAsync(GameRowViewModel r)
    {
        var key = (r.Entry.Backend, r.Entry.Architecture == Architecture.X86 ? Architecture.X86 : Architecture.X64);
        if (!_packages.TryGetValue(key, out var pkg))
            _packages[key] = pkg = await _downloader.ResolveAsync(key.Item1, key.Item2, AppendLog);
        if (_zipCache.TryGetValue(pkg.Url, out var cached) && File.Exists(cached)) return cached;
        var tmp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ModKit_" + Guid.NewGuid().ToString("N") + ".zip");
        AppendLog($"Downloading {pkg.FileName} ...");
        await _downloader.DownloadAsync(pkg.Url, tmp, new Progress<double>(p => Progress = p * 100), CancellationToken.None);
        _zipCache[pkg.Url] = tmp;
        return tmp;
    }

    private async Task InstallBatch(List<GameRowViewModel> rows, string title)
    {
        var skipped = rows.Where(r => r.Entry.Backend == ScriptingBackend.Unknown).ToList();
        foreach (var s in skipped) AppendLog($"[{s.Name}] skipped: backend unknown (use the Game Inspector tab).");
        rows = rows.Except(skipped).ToList();
        if (rows.Count == 0) return;

        IsBusy = true;
        try
        {
            // 1) Resolve + download (shared per backend/arch), 2) preview, 3) ONE confirmation, 4) install.
            var plan = new List<(GameRowViewModel row, string zip, int total, int overwrites)>();
            foreach (var r in rows)
            {
                try
                {
                    var zip = await GetZipAsync(r);
                    var (total, over) = await Task.Run(() => BepInExInstaller.Preview(zip, r.Path));
                    plan.Add((r, zip, total, over.Count));
                }
                catch (Exception ex) { AppendLog($"[{r.Name}] ERROR preparing: {Dialogs.Describe(ex)}"); }
            }
            if (plan.Count == 0) { Dialogs.Error("Nothing to install (download failed?). See the log."); return; }

            var sb = new StringBuilder($"{title}: {plan.Count} game(s)\n\n");
            foreach (var p in plan.Take(15))
            {
                var pkg = _packages[(p.row.Entry.Backend, p.row.Entry.Architecture == Architecture.X86 ? Architecture.X86 : Architecture.X64)];
                sb.AppendLine($"- {p.row.Name}: {(p.row.Entry.BepInExInstalled ? BepInExStatus.Short(p.row.Entry.BepInExVersion) : "none")} -> {BepInExStatus.Short(pkg.Version)}" +
                              $"  ({p.total} files, {p.overwrites} overwritten{(p.row.StatusKind == BepInExStatusKind.Mismatch ? ", MISMATCH: old files stay" : "")})");
            }
            if (plan.Count > 15) sb.AppendLine($"... and {plan.Count - 15} more");
            sb.AppendLine("\nOverwritten files that ModKit did not install are backed up and restored on uninstall.");
            sb.AppendLine("Close the games before continuing. Nothing will be launched.");

            // Games that already have BepInEx can be backed up first (plugins, config, core); fresh installs have nothing to lose.
            bool backupFirst = false;
            if (plan.Any(p => p.row.Entry.BepInExInstalled))
            {
                int existing = plan.Count(p => p.row.Entry.BepInExInstalled);
                sb.AppendLine($"\nBack up the existing BepInEx and plugins of {existing} game(s) first? (recommended)");
                sb.AppendLine("Yes = back up, then install     No = install without a backup     Cancel = do nothing");
                var answer = Dialogs.YesNoCancel(sb.ToString(), "Confirm install");
                if (answer == MessageBoxResult.Cancel) { AppendLog("Install cancelled."); return; }
                backupFirst = answer == MessageBoxResult.Yes;
            }
            else if (!Dialogs.Confirm(sb.ToString(), "Confirm install")) { AppendLog("Install cancelled."); return; }

            int ok = 0;
            foreach (var p in plan)
            {
                try
                {
                    if (backupFirst && p.row.Entry.BepInExInstalled && !await BackupGameAsync(p.row))
                    {
                        AppendLog($"[{p.row.Name}] NOT updated: the backup failed, so nothing was changed.");
                        continue;
                    }
                    AppendLog($"[{p.row.Name}] installing ...");
                    await Task.Run(() => BepInExInstaller.Install(p.zip, p.row.Path, l => { if (!l.StartsWith("  ")) AppendLog($"[{p.row.Name}] {l}"); }));
                    ok++;
                }
                catch (Exception ex) { AppendLog($"[{p.row.Name}] ERROR: {Dialogs.Describe(ex)}"); }
            }
            AppendLog($"{title}: {ok}/{plan.Count} succeeded.");
            await RefreshRows(plan.Select(p => p.row).ToList());
        }
        catch (Exception ex) { AppendLog("ERROR: " + ex.Message); Dialogs.Error(Dialogs.Describe(ex)); }
        finally { IsBusy = false; Progress = 0; }
    }

    // ---------------- Backup / restore ----------------

    private static string Mb(long bytes) => $"{bytes / 1024.0 / 1024.0:0.0} MB";

    /// <summary>Zips one game's BepInEx state into the Backups folder. Returns false (and logs why) if it failed.</summary>
    private async Task<bool> BackupGameAsync(GameRowViewModel r)
    {
        try
        {
            var path = BepInExBackup.NewBackupPath(ModKitPaths.DefaultDataRoot(), r.Name, DateTime.Now);
            var res = await Task.Run(() => BepInExBackup.Create(r.Path, path, l => AppendLog($"[{r.Name}] {l}")));
            AppendLog($"[{r.Name}] backup saved: {path}  ({res.Files} files, {Mb(res.Bytes)}{(res.Skipped.Count > 0 ? $", {res.Skipped.Count} skipped (in use)" : "")})");
            return true;
        }
        catch (Exception ex) { AppendLog($"[{r.Name}] BACKUP ERROR: {Dialogs.Describe(ex)}"); return false; }
    }

    private bool CanRestore() => !IsBusy && SelectedRows.Count == 1;

    /// <summary>Backs up BepInEx, plugins, patchers and config of the selected games (a zip per game in the Backups folder).</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task BackupSelected()
    {
        var rows = SelectedRows.Where(r => r.Entry.BepInExInstalled).ToList();
        foreach (var r in SelectedRows.Except(rows)) AppendLog($"[{r.Name}] skipped: BepInEx is not installed, nothing to back up.");
        if (rows.Count == 0) { Dialogs.Info("None of the selected games has BepInEx installed, so there is nothing to back up."); return; }

        var folder = System.IO.Path.Combine(ModKitPaths.DefaultDataRoot(), "Backups");
        if (!Dialogs.Confirm($"Back up BepInEx, plugins, patchers and config of {rows.Count} game(s) to\n{folder}\n\n"
                             + string.Join("\n", rows.Take(15).Select(r => "- " + r.Name)) + (rows.Count > 15 ? "\n..." : "")
                             + "\n\nThe big regenerated folders (interop, cache) and the logs are not included. Nothing in the game folder is changed.", "Back up")) return;

        IsBusy = true;
        int ok = 0;
        try
        {
            foreach (var r in rows) if (await BackupGameAsync(r)) ok++;
        }
        finally { IsBusy = false; }
        Status = $"{ok}/{rows.Count} backup(s) saved.";
        AppendLog(Status);
        Dialogs.Info($"{ok} of {rows.Count} backup(s) saved to\n{folder}\n\nUse \"Restore...\" to roll a game back.", "Back up");
    }

    /// <summary>Unpacks a backup zip over the selected game's BepInEx files.</summary>
    [RelayCommand(CanExecute = nameof(CanRestore))]
    private async Task RestoreBackup()
    {
        var r = SelectedRows[0];
        var dataRoot = ModKitPaths.DefaultDataRoot();
        var zip = Dialogs.PickFile($"Select a backup of {r.Name} to restore", "ModKit backups (*.zip)|*.zip", BepInExBackup.BackupFolder(dataRoot, r.Name));
        if (zip == null) return;

        int count;
        try { count = await Task.Run(() => BepInExBackup.Validate(zip)); }
        catch (Exception ex) when (ex is InvalidDataException or IOException) { Dialogs.Error(ex.Message, "Restore"); return; }

        if (!Dialogs.Confirm($"Restore {count} file(s) from\n{zip}\n\ninto {r.Name}?\n\nFiles with the same name are replaced by the backed-up versions. Files that are not in the backup are left alone."
                             + "\nClose the game first.", "Restore backup")) return;
        IsBusy = true;
        try
        {
            var n = await Task.Run(() => BepInExBackup.Restore(zip, r.Path, l => AppendLog($"[{r.Name}] {l}")));
            AppendLog($"[{r.Name}] restored {n} file(s).");
            await RefreshRows(new List<GameRowViewModel> { r });
            Status = $"Restored {n} file(s) into {r.Name}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            AppendLog($"[{r.Name}] RESTORE ERROR: {Dialogs.Describe(ex)}");
            Dialogs.Error(Dialogs.Describe(ex) + "\n\nIf the game is running it keeps its files locked. Close it and try again.", "Restore backup");
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void OpenBackupsFolder()
    {
        var folder = System.IO.Path.Combine(ModKitPaths.DefaultDataRoot(), "Backups");
        Directory.CreateDirectory(folder);
        Dialogs.OpenPath(folder);
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task UninstallSelected()
    {
        var rows = SelectedRows.ToList();
        var ours = rows.Where(r => BepInExInstaller.HasManifest(r.Path)).ToList();
        foreach (var r in rows.Except(ours))
            AppendLog($"[{r.Name}] skipped: BepInEx was not installed by ModKit (nothing is deleted).");
        if (ours.Count == 0) { Dialogs.Info("None of the selected games has a ModKit install record.\nOnly installs made by ModKit can be removed."); return; }
        if (!Dialogs.Confirm($"Remove the BepInEx files installed by ModKit from {ours.Count} game(s)?\n\n" +
                             string.Join("\n", ours.Take(15).Select(r => "- " + r.Name)) +
                             "\n\nPlugins, configs and generated files are kept.", "Confirm uninstall")) return;
        IsBusy = true;
        try
        {
            foreach (var r in ours)
            {
                try { await Task.Run(() => BepInExInstaller.Uninstall(r.Path, l => { if (!l.StartsWith("  ")) AppendLog($"[{r.Name}] {l}"); })); }
                catch (Exception ex) { AppendLog($"[{r.Name}] ERROR: {Dialogs.Describe(ex)}"); }
            }
            await RefreshRows(ours);
        }
        finally { IsBusy = false; }
    }

    // ---------------- Shell actions / tab hand-off ----------------

    private GameRowViewModel? First => SelectedRows.FirstOrDefault();
    private string Bep(GameRowViewModel r, params string[] p) => System.IO.Path.Combine(new[] { r.Path, "BepInEx" }.Concat(p).ToArray());

    [RelayCommand] private void OpenFolder() { if (First is { } r) Dialogs.OpenPath(r.Path); }
    [RelayCommand] private void OpenPlugins() { if (First is { } r) Dialogs.OpenPath(Bep(r, "plugins")); }
    [RelayCommand] private void OpenLog() { if (First is { } r) Dialogs.OpenPath(Bep(r, "LogOutput.log")); }

    [RelayCommand]
    private void Launch()
    {
        if (First is not { } r) return;
        try
        {
            // Steam games are started through Steam so DRM/overlay work; others via their exe.
            if (r.Entry.Source == GameSource.Steam && !string.IsNullOrEmpty(r.Entry.AppId))
                Process.Start(new ProcessStartInfo($"steam://rungameid/{r.Entry.AppId}") { UseShellExecute = true });
            else if (r.Entry.ExePath != null && File.Exists(r.Entry.ExePath))
                Process.Start(new ProcessStartInfo(r.Entry.ExePath) { UseShellExecute = true, WorkingDirectory = r.Path });
            else { Dialogs.Error("Game executable not found. Try 'Refresh'."); return; }
            AppendLog($"[{r.Name}] launched.");
        }
        catch (Exception ex) { Dialogs.Error(Dialogs.Describe(ex)); }
    }

    [RelayCommand] private void SendToInspector() { if (First is { } r) _main.SendToInspector(r.Path); }
    [RelayCommand] private async Task InstallUnityExplorer() { if (First is { } r) await _main.InstallUnityExplorer(r.Path); }
    [RelayCommand] private void GenerateDump() { if (First is { } r) _main.OpenDumpGenerator(r.Path, r.Name); }
    [RelayCommand] private void SendToScaffolder() { if (First is { } r) _main.SendToScaffolder(r.Path); }
    [RelayCommand] private void ClearLog() => Log = "";

    public void Shutdown()
    {
        SaveStore();
        foreach (var z in _zipCache.Values) try { File.Delete(z); } catch { }
    }
}
