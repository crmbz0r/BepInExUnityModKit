using CommunityToolkit.Mvvm.ComponentModel;
using ModKit.Core;

namespace ModKit.App.ViewModels;

/// <summary>
/// Root ViewModel. MainWindow sets this as its DataContext, so every binding in the
/// window resolves against this object (e.g. {Binding Inspector.GameFolder}).
/// </summary>
public sealed class MainViewModel : ObservableObject
{
    public AppSettings Settings { get; }
    public InspectorViewModel Inspector { get; }
    public DumpBrowserViewModel DumpBrowser { get; }
    public ScaffolderViewModel Scaffolder { get; }
    public GameLibraryViewModel Library { get; }
    public PluginManagementViewModel PluginManagement { get; }

    /// <summary>Bound to TabControl.SelectedIndex so other tabs can switch tabs.</summary>
    private int _selectedTabIndex;
    public int SelectedTabIndex
    {
        get => _selectedTabIndex;
        set { if (SetProperty(ref _selectedTabIndex, value) && value == PluginManagementTabIndex) PluginManagement?.OnTabShown(); }
    }
    public const int PluginManagementTabIndex = 4;

    public MainViewModel()
    {
        Settings = AppSettings.Load();
        Inspector = new InspectorViewModel(this);
        DumpBrowser = new DumpBrowserViewModel(this);
        Scaffolder = new ScaffolderViewModel(this);
        Library = new GameLibraryViewModel(this);
        PluginManagement = new PluginManagementViewModel(this);
        if (!string.IsNullOrEmpty(Settings.LastGameFolder)) Inspector.GameFolder = Settings.LastGameFolder;
    }

    /// <summary>Called by the inspector so the scaffolder can reuse the detected game.</summary>
    public void OnGameInspected(GameInfo info)
    {
        Settings.LastGameFolder = info.GameFolder;
        SaveSettings();
        Scaffolder.ApplyGame(info);
    }

    /// <summary>Game Library -> Game Inspector tab (reuses the drop handler, which inspects the folder).</summary>
    public void SendToInspector(string gameFolder)
    {
        SelectedTabIndex = 0;
        Inspector.OnDrop(gameFolder);
    }

    /// <summary>Game Library -> Plugin Creator tab.</summary>
    public void SendToScaffolder(string gameFolder)
    {
        try { Scaffolder.ApplyGame(GameInspector.Inspect(gameFolder)); SelectedTabIndex = 2; }
        catch (Exception ex) { Services.Dialogs.Error(Services.Dialogs.Describe(ex)); }
    }

    // ---- "Generate dump.cs" window (single instance) ----
    private DumpGeneratorViewModel? _dumpGenerator;
    private Views.DumpGeneratorWindow? _dumpGeneratorWindow;

    /// <summary>Opens (or focuses) the Generate dump.cs window, optionally preselecting a game.</summary>
    public void OpenDumpGenerator(string? gameFolder, string? gameName)
    {
        _dumpGenerator ??= new DumpGeneratorViewModel(this);
        if (_dumpGeneratorWindow == null)
        {
            _dumpGeneratorWindow = new Views.DumpGeneratorWindow { DataContext = _dumpGenerator, Owner = System.Windows.Application.Current.MainWindow };
            _dumpGeneratorWindow.Closed += (_, _) => _dumpGeneratorWindow = null;
            _dumpGeneratorWindow.Show();
        }
        else
        {
            if (_dumpGeneratorWindow.WindowState == System.Windows.WindowState.Minimized) _dumpGeneratorWindow.WindowState = System.Windows.WindowState.Normal;
            _dumpGeneratorWindow.Activate();
        }
        if (!string.IsNullOrWhiteSpace(gameFolder)) _dumpGenerator.SetGame(gameFolder, gameName);
    }

    /// <summary>Loads a generated dump.cs into the dump.cs Browser tab (LoadFile also adds it to the recent list).</summary>
    /// <summary>Game Library -> "Install UnityExplorer": inspect the game in tab 1, then run the UnityExplorer install flow.</summary>
    public async Task InstallUnityExplorer(string gameFolder)
    {
        SelectedTabIndex = 0;
        Inspector.GameFolder = gameFolder;
        await Inspector.InspectCommand.ExecuteAsync(null);
        if (Inspector.Info != null && Inspector.Explorer.InstallCommand.CanExecute(null))
            await Inspector.Explorer.InstallCommand.ExecuteAsync(null);
    }

    public async Task LoadGeneratedDump(string dumpCsPath)
    {
        SelectedTabIndex = 1;
        await DumpBrowser.LoadFile(dumpCsPath);
    }

    /// <summary>Raised after the wave / accent settings changed (MainWindow shows or hides the wave strip).</summary>
    public event Action? AppearanceChanged;

    /// <summary>Applies the accent hue and notifies the window. Called at startup and by the Options window.</summary>
    public void ApplyAppearance()
    {
        Services.ThemeService.ApplyAccent(Settings.AccentHue);
        AppearanceChanged?.Invoke();
    }

    /// <summary>Opt-in startup check (Settings.CheckForUpdatesOnStartup). Silent unless a newer release exists or the check fails.</summary>
    public async Task CheckForUpdateOnStartup()
    {
        if (!Settings.CheckForUpdatesOnStartup) return;
        try
        {
            var r = await UpdateChecker.CheckAsync(new Core.Dumper.HttpDumperDownloader(), Services.AppVersion.Current);
            if (r.Status == UpdateStatus.UpdateAvailable &&
                Services.Dialogs.Confirm($"ModKit {r.LatestTag} is available (you have {r.CurrentVersion}).\n\nOpen the release page?", "Update available"))
                Services.Dialogs.OpenUrl(r.ReleaseUrl);
        }
        catch { /* startup check is best-effort: offline, rate limit, bad response */ }
    }

    public void SaveSettings()
    {
        try { Settings.Save(); } catch { /* settings are best-effort */ }
    }
}
