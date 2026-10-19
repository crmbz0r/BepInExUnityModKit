using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModKit.App.Services;
using ModKit.Core;
using ModKit.Core.Dumper;
using ModKit.Core.MonoDump;

namespace ModKit.App.ViewModels;

/// <summary>One DLL in the Mono "Managed" list (checked = goes into dump.cs).</summary>
public sealed partial class AssemblyRow : ObservableObject
{
    public AssemblyRow(string path, bool framework, bool selected)
    {
        Path = path;
        FileName = System.IO.Path.GetFileName(path);
        IsFramework = framework;
        isSelected = selected;
        try { Size = DumpPaths.FormatSize(new FileInfo(path).Length); } catch (IOException) { Size = "?"; }
    }
    public string Path { get; }
    public string FileName { get; }
    public string Size { get; }
    public bool IsFramework { get; }
    public string Tag => IsFramework ? "Unity/BCL" : "game";
    [ObservableProperty] private bool isSelected;
}

/// <summary>One row in the "Existing dumps" list.</summary>
public sealed class DumpEntryRow
{
    public DumpEntryRow(DumpEntry e) => Entry = e;
    public DumpEntry Entry { get; }
    public string Date => Entry.Created.ToString("yyyy-MM-dd HH:mm");
    public string Size => DumpPaths.FormatSize(Entry.SizeBytes);
    public string Label => Entry.Label;
    public bool HasDumpCs => Entry.DumpCsPath != null;
    public string DumpCsText => HasDumpCs ? "dump.cs" : "no dump.cs";
}

/// <summary>
/// "Generate dump.cs" window. IL2CPP games use ModKit.Core.Dumper (DumperToolManager, DumpGenerator),
/// Mono games use ModKit.Core.MonoDump (MonoDumpGenerator, Mono.Cecil, no download);
/// this class only connects it to buttons, dialogs and the log panel.
/// </summary>
public sealed partial class DumpGeneratorViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly DumperToolManager _tools;
    private readonly DumpGenerator _generator = new(new SystemProcessRunner());
    private CancellationTokenSource? _cts;
    private int? _metadataVersion;
    private int _refreshId;

    public string DataRoot { get; }
    public string DumpsRoot => DumpPaths.DumpsRoot(DataRoot);
    public string WarningText => ExperimentalCheck.WarningText;
    public ObservableCollection<DumpEntryRow> Dumps { get; } = new();

    public DumpGeneratorViewModel(MainViewModel main)
    {
        _main = main;
        DataRoot = ModKitPaths.DefaultDataRoot();
        _tools = new DumperToolManager(Path.Combine(DataRoot, "Tools"), new HttpDumperDownloader());
        RefreshTool();
    }

    [ObservableProperty] private string gameFolder = "";
    [ObservableProperty] private string gameName = "";
    [ObservableProperty] private string unityVersion = "?";
    [ObservableProperty] private string metadataText = "?";
    [ObservableProperty] private string precheckText = "Select an IL2CPP or Mono game folder.";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsMono), nameof(IsIl2Cpp), nameof(BackendText))]
    private GameDumpBackend backend = GameDumpBackend.None;
    public ObservableCollection<AssemblyRow> Assemblies { get; } = new();
    public string AssemblyCountText => $"{Assemblies.Count(a => a.IsSelected)} of {Assemblies.Count} selected";

    public bool IsMono => Backend == GameDumpBackend.Mono;
    /// <summary>The Il2CppDumper card is shown for IL2CPP games and while no game is detected yet.</summary>
    public bool IsIl2Cpp => Backend != GameDumpBackend.Mono;
    public string BackendText => Backend switch
    {
        GameDumpBackend.Mono => "Mono (Mono.Cecil, built in - no download)",
        GameDumpBackend.Il2Cpp => "IL2CPP (Il2CppDumper)",
        _ => "?"
    };
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(GenerateCommand))] private bool precheckOk;
    [ObservableProperty] private bool showWarning;
    [ObservableProperty] private string toolText = "";
    [ObservableProperty] private string toolPath = "";
    [ObservableProperty] private string runtimeText = "";
    [ObservableProperty] private string sourceText = "";
    [ObservableProperty] private string status = "Ready.";
    [ObservableProperty] private double progress;
    [ObservableProperty] private bool progressIndeterminate;
    [ObservableProperty] private string log = "";
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(LoadSelectedDumpCommand), nameof(OpenSelectedDumpFolderCommand))]
    private DumpEntryRow? selectedDump;

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(GenerateCommand), nameof(CancelCommand), nameof(CheckForUpdatesCommand), nameof(UseLocalCopyCommand), nameof(EditSourceCommand))]
    private bool isBusy;

    private bool NotBusy() => !IsBusy;
    private bool CanGenerate() => !IsBusy && PrecheckOk;

    // True while the game name simply follows the folder name (no name from the library / no manual edit).
    private bool _autoName = true;

    /// <summary>Called from the Game Library / dump.cs Browser to preselect a game.</summary>
    public void SetGame(string folder, string? name)
    {
        if (IsBusy) return;
        _autoName = string.IsNullOrWhiteSpace(name);
        bool same = string.Equals(GameFolder, folder, StringComparison.OrdinalIgnoreCase);
        GameFolder = folder;
        GameName = _autoName ? FolderName(folder) : name!;
        if (same) _ = RefreshGameAsync();
    }

    // Generated by [ObservableProperty]: runs whenever GameFolder changes.
    partial void OnGameFolderChanged(string value)
    {
        if (_autoName) GameName = FolderName(value);
        _ = RefreshGameAsync();
    }

    partial void OnGameNameChanged(string value)
    {
        _autoName = string.Equals(value, FolderName(GameFolder), StringComparison.Ordinal);
        RefreshDumps();
    }

    private static string FolderName(string folder) =>
        string.IsNullOrWhiteSpace(folder) ? "" : Path.GetFileName(Path.TrimEndingDirectorySeparator(folder.Trim()));

    /// <summary>Precheck + Unity version + metadata version (file access runs off the UI thread).</summary>
    private async Task RefreshGameAsync()
    {
        int id = ++_refreshId;
        var folder = GameFolder;
        var (det, unity, md) = await Task.Run(() =>
        {
            var d = DumpBackendDetector.Detect(folder);
            string? u = null;
            try { if (Directory.Exists(folder)) u = GameInspector.Inspect(folder).UnityVersion; } catch { /* best effort */ }
            MetadataInfo? m = d.Backend == GameDumpBackend.Il2Cpp ? MetadataHeader.Read(d.Il2Cpp.MetadataPath!) : null;
            return (d, u, m);
        });
        if (id != _refreshId) return;   // a newer refresh started meanwhile

        Backend = det.Backend;
        UnityVersion = unity ?? "?";
        SetAssemblies(det.Backend == GameDumpBackend.Mono ? await Task.Run(() => ListManaged(det.Mono.ManagedDir!)) : new());
        if (id != _refreshId) return;
        if (det.Backend == GameDumpBackend.Mono)
        {
            PrecheckOk = true;
            PrecheckText = det.Message;
            _metadataVersion = null;
            MetadataText = "n/a (Mono)";
            ShowWarning = false;   // experimental warning is IL2CPP-only
        }
        else
        {
            PrecheckOk = det.Backend == GameDumpBackend.Il2Cpp && md?.ValidMagic == true;
            PrecheckText = md is { ValidMagic: false } ? md.Error! : det.Message;
            _metadataVersion = md?.Version;
            MetadataText = md == null ? "?" : md.ValidMagic ? $"v{md.Version}" : "invalid header (encrypted?)";
            ShowWarning = det.Backend == GameDumpBackend.Il2Cpp && ExperimentalCheck.IsExperimental(_metadataVersion, unity);
        }
        RefreshDumps();
    }

    /// <summary>All DLLs in Managed; game assemblies are pre-selected, Unity/BCL ones are not.</summary>
    private static List<AssemblyRow> ListManaged(string managedDir)
    {
        try
        {
            return MonoAssemblySelector.Select(managedDir, includeAll: true)
                .Select(p => { bool fw = MonoAssemblySelector.IsFrameworkAssembly(Path.GetFileName(p)); return new AssemblyRow(p, fw, !fw); })
                .OrderBy(r => r.IsFramework).ThenBy(r => r.FileName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new(); }
    }

    private void SetAssemblies(List<AssemblyRow> rows)
    {
        // Keep the user's ticks when the same game is refreshed (e.g. right before Generate).
        var previous = Assemblies.ToDictionary(a => a.Path, a => a.IsSelected, StringComparer.OrdinalIgnoreCase);
        foreach (var a in Assemblies) a.PropertyChanged -= OnAssemblyRowChanged;
        Assemblies.Clear();
        foreach (var r in rows)
        {
            if (previous.TryGetValue(r.Path, out var sel)) r.IsSelected = sel;
            r.PropertyChanged += OnAssemblyRowChanged;
            Assemblies.Add(r);
        }
        OnPropertyChanged(nameof(AssemblyCountText));
    }

    private void OnAssemblyRowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AssemblyRow.IsSelected)) OnPropertyChanged(nameof(AssemblyCountText));
    }

    private void SelectWhere(Func<AssemblyRow, bool> pick) { foreach (var a in Assemblies) a.IsSelected = pick(a); }

    [RelayCommand] private void SelectGameAssemblies() => SelectWhere(a => !a.IsFramework);
    [RelayCommand] private void SelectAllAssemblies() => SelectWhere(_ => true);
    [RelayCommand] private void SelectNoAssemblies() => SelectWhere(_ => false);

    private void RefreshTool()
    {
        var s = _tools.LoadState();
        var exe = _tools.InstalledExePath();
        ToolText = s == null || exe == null ? "Not installed (downloaded on first use, after confirmation)"
                                            : $"{s.Display}  (installed {s.InstalledUtc.ToLocalTime():yyyy-MM-dd})";
        ToolPath = exe ?? _tools.ToolDir;
        RuntimeText = exe == null ? "-" : DumperRuntime.Analyze(exe).Display;
        var src = _main.Settings.GetDumperSource();
        SourceText = $"{src.Display}   |   asset: {src.AssetPattern}";
    }

    private void RefreshDumps()
    {
        Dumps.Clear();
        try { foreach (var d in DumpPaths.ListDumps(DumpsRoot, GameName)) Dumps.Add(new DumpEntryRow(d)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void AppendLog(string line) =>
        Application.Current.Dispatcher.InvokeAsync(() => Log += $"[{DateTime.Now:HH:mm:ss}] {line}\n");

    private string ToolDisplay() => _tools.LoadState()?.Display ?? "unknown dumper";

    // ======================= Commands =======================

    [RelayCommand]
    private void BrowseGame()
    {
        var f = Dialogs.PickFolder("Select the game folder (contains the game .exe)", GameFolder);
        if (f != null) { _autoName = true; GameFolder = f; }
    }

    [RelayCommand(CanExecute = nameof(CanGenerate))]
    private async Task Generate()
    {
        IsBusy = true;
        _cts = new CancellationTokenSource();
        try
        {
            await RefreshGameAsync();
            if (!PrecheckOk) { Dialogs.Error(PrecheckText, "Cannot generate dump.cs"); return; }
            if (Backend == GameDumpBackend.Mono) { await GenerateMono(_cts.Token); return; }

            var exe = _tools.InstalledExePath();
            if (exe == null)
            {
                if (!await DownloadFlow(fromGenerate: true, _cts.Token)) return;
                exe = _tools.InstalledExePath();
                if (exe == null) return;
            }
            if (!await EnsureRuntime(exe, _cts.Token)) return;

            if (ShowWarning) AppendLog("WARNING: " + ExperimentalCheck.WarningText);   // informational only, never blocks
            Status = "Running Il2CppDumper ...";
            ProgressIndeterminate = true;
            var timeout = TimeSpan.FromMinutes(Math.Max(1, _main.Settings.DumperTimeoutMinutes));
            var req = new DumpRequest(GameFolder, GameName, UnityVersion == "?" ? null : UnityVersion, DumpsRoot, exe, ToolDisplay(), timeout);
            var token = _cts.Token;
            var r = await Task.Run(() => _generator.RunAsync(req, AppendLog, token));
            RefreshDumps();

            if (r.Cancelled) { Status = "Cancelled."; AppendLog("Cancelled by user."); return; }
            if (!r.Success)
            {
                Status = "Dump failed.";
                AppendLog("FAILED: " + r.Message.Replace("\n", " "));
                Dialogs.Error(r.Message, "Dump failed");
                return;
            }
            Status = r.Incomplete ? "dump.cs created (possibly incomplete)." : "dump.cs created.";
            AppendLog(r.Message.Replace("\n", " "));
            if (r.Incomplete) Dialogs.Info(r.Message, "Dump may be incomplete");
            await _main.LoadGeneratedDump(r.DumpCsPath!);
        }
        catch (Exception ex) { Status = "Error."; AppendLog("ERROR: " + ex.Message); Dialogs.Error(Dialogs.Describe(ex)); }
        finally
        {
            ProgressIndeterminate = false;
            Progress = 0;
            IsBusy = false;
            _cts?.Dispose(); _cts = null;
        }
    }

    /// <summary>Mono flow: in-process Mono.Cecil dump, no dumper download or runtime check.</summary>
    private async Task GenerateMono(CancellationToken token)
    {
        Status = "Reading Mono assemblies (Mono.Cecil) ...";
        ProgressIndeterminate = false;
        Progress = 0;
        var selected = Assemblies.Where(a => a.IsSelected).Select(a => a.FileName).ToList();
        if (selected.Count == 0) { Dialogs.Error("No assemblies selected. Tick at least one DLL in the Managed list.", "Cannot generate dump.cs"); return; }
        var req = new MonoDumpRequest(GameFolder, GameName, UnityVersion == "?" ? null : UnityVersion, DumpsRoot, false, selected);
        var progress = new Progress<double>(p => Progress = p * 100);
        var r = await new MonoDumpGenerator().RunAsync(req, AppendLog, progress, token);
        RefreshDumps();

        if (r.Cancelled) { Status = "Cancelled."; AppendLog("Cancelled by user."); return; }
        if (!r.Success)
        {
            Status = "Dump failed.";
            AppendLog("FAILED: " + r.Message.Replace("\n", " "));
            Dialogs.Error(r.Message, "Dump failed");
            return;
        }
        Status = r.Incomplete ? "dump.cs created (some assemblies/types skipped)." : "dump.cs created.";
        AppendLog(r.Message.Replace("\n", " "));
        if (r.Incomplete) Dialogs.Info(r.Message, "Dump may be incomplete");
        await _main.LoadGeneratedDump(r.DumpCsPath!);
    }

    [RelayCommand(CanExecute = nameof(IsBusy))]
    private void Cancel() => _cts?.Cancel();

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task CheckForUpdates()
    {
        IsBusy = true;
        _cts = new CancellationTokenSource();
        try { await DownloadFlow(fromGenerate: false, _cts.Token); }
        catch (Exception ex) { AppendLog("ERROR: " + ex.Message); Dialogs.Error(Dialogs.Describe(ex) + "\n\nOffline? Use 'Use local copy...'."); }
        finally { IsBusy = false; Progress = 0; ProgressIndeterminate = false; _cts?.Dispose(); _cts = null; }
    }

    /// <summary>GitHub /releases/latest -> matching asset -> confirmation -> download -> staged install.</summary>
    private async Task<bool> DownloadFlow(bool fromGenerate, CancellationToken ct)
    {
        var src = _main.Settings.GetDumperSource();
        Status = $"Checking {src.Display} on GitHub ...";
        ProgressIndeterminate = true;
        UpdateCheckResult check;
        try { check = await _tools.CheckLatestAsync(src, ct); }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException)
        {
            Status = "GitHub check failed.";
            Dialogs.Error(Dialogs.Describe(ex) + "\n\nOffline? Use 'Use local copy...' with a downloaded Il2CppDumper zip.", "Il2CppDumper download");
            return false;
        }
        finally { ProgressIndeterminate = false; }
        AppendLog(check.Message.Replace("\n", " "));
        Status = check.Message.Split('\n')[0];
        if (check.Asset == null || check.Release == null) { Dialogs.Error(check.Message, "No matching Il2CppDumper release"); return false; }
        if (!check.UpdateAvailable) { if (!fromGenerate) Dialogs.Info(check.Message, "Il2CppDumper"); return true; }

        var prefix = fromGenerate ? "Il2CppDumper is not installed yet. It is a third-party tool and is not bundled with ModKit." : check.Message;
        if (!Dialogs.Confirm($"{prefix}\n\nDownload from {src.RepoUrl}\nRelease: {check.Release.Tag}\nAsset: {check.Asset.Name} ({DumpPaths.FormatSize(check.Asset.Size)})\n\n"
                             + $"Install into:\n{_tools.ToolDir}\n\nContinue?", "Download Il2CppDumper")) return false;

        var progress = new Progress<double>(p => Progress = p);
        await _tools.InstallReleaseAsync(src, check.Release, check.Asset, progress, AppendLog, ct);
        RefreshTool();
        Status = $"Installed {src.Display} {check.Release.Tag}.";
        return true;
    }

    private async Task<bool> EnsureRuntime(string exe, CancellationToken ct)
    {
        var info = DumperRuntime.Analyze(exe);
        RuntimeText = info.Display;
        AppendLog($"Dumper runtime: {info.Display} ({info.Reason})");
        var roots = DumperRuntime.CandidateRoots(Environment.GetEnvironmentVariable);
        if (await DumperRuntime.IsRuntimeAvailableAsync(info, roots, new SystemProcessRunner(), ct)) return true;
        var hint = DumperRuntime.MissingRuntimeHint(info);
        AppendLog("ERROR: " + hint.Split('\n')[0]);
        Status = ".NET 8 runtime missing.";
        if (Dialogs.Confirm(hint + "\n\nOpen the download page now?", ".NET 8 runtime missing")) Dialogs.OpenUrl(DumperRuntime.DownloadUrl);
        return false;
    }

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private void UseLocalCopy()
    {
        var f = Dialogs.PickFile("Select an Il2CppDumper release zip or Il2CppDumper.exe",
                                 "Il2CppDumper zip or exe|*.zip;Il2CppDumper.exe|All files|*.*");
        if (f == null) return;
        try
        {
            var s = _tools.InstallLocal(f, AppendLog);
            RefreshTool();
            Status = $"Installed {s.Display}.";
        }
        catch (Exception ex) { AppendLog("ERROR: " + ex.Message); Dialogs.Error(Dialogs.Describe(ex), "Use local copy"); }
    }

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private void EditSource()
    {
        var current = _main.Settings.GetDumperSource();
        var edited = Views.DumperSourceWindow.Edit(current);
        if (edited == null || edited == current) return;
        _main.Settings.SetDumperSource(edited);
        _main.SaveSettings();
        RefreshTool();
        AppendLog($"Dumper source set to {edited.Display} (asset pattern \"{edited.AssetPattern}\"). Use 'Check for updates' to download it.");
    }

    [RelayCommand]
    private void OpenToolFolder()
    {
        Directory.CreateDirectory(_tools.ToolsRoot);
        Dialogs.OpenPath(Directory.Exists(_tools.ToolDir) ? _tools.ToolDir : _tools.ToolsRoot);
    }

    [RelayCommand]
    private void OpenDumpsFolder()
    {
        Directory.CreateDirectory(DumpsRoot);
        var game = PathCI.Resolve(DumpsRoot, DumpPaths.Sanitize(GameName));
        Dialogs.OpenPath(game ?? DumpsRoot);
    }

    private bool HasSelectedDump() => SelectedDump != null;
    private bool HasSelectedDumpCs() => SelectedDump?.HasDumpCs == true;

    [RelayCommand(CanExecute = nameof(HasSelectedDumpCs))]
    private async Task LoadSelectedDump()
    {
        if (SelectedDump?.Entry.DumpCsPath is { } p) await _main.LoadGeneratedDump(p);
    }

    [RelayCommand(CanExecute = nameof(HasSelectedDump))]
    private void OpenSelectedDumpFolder() { if (SelectedDump != null) Dialogs.OpenPath(SelectedDump.Entry.Folder); }

    [RelayCommand] private void RefreshDumpList() => RefreshDumps();
    [RelayCommand] private void ClearLog() => Log = "";

    /// <summary>Used by the window's Closing handler.</summary>
    public void CancelRunning() => _cts?.Cancel();
}
