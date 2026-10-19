using System.IO;
using System.Net.Http;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModKit.App.Services;
using ModKit.Core;

namespace ModKit.App.ViewModels;

/// <summary>
/// ViewModel for tab 1. [ObservableProperty] on a field generates a public property
/// (e.g. gameFolder -> GameFolder) that raises PropertyChanged, which is what makes
/// bound UI elements refresh automatically. [RelayCommand] turns a method into an
/// ICommand property (Install() -> InstallCommand) that Buttons can bind to.
/// </summary>
public sealed partial class InspectorViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly BepInExDownloader _downloader = new(new HttpClient { Timeout = TimeSpan.FromSeconds(60) });

    public InspectorViewModel(MainViewModel main)
    {
        _main = main;
        Explorer = new UnityExplorerViewModel(main, this);
        UniTweak = new UniTweakViewModel(main, this);
    }

    /// <summary>"UnityExplorer" section (installer for yukieiji/UnityExplorer).</summary>
    public UnityExplorerViewModel Explorer { get; }

    /// <summary>"UniTweak" section (installer for crmbz0r/UniTweak).</summary>
    public UniTweakViewModel UniTweak { get; }

    [ObservableProperty] private string gameFolder = "";
    [ObservableProperty] private GameInfo? info;
    [ObservableProperty] private string backendText = "-";
    [ObservableProperty] private string unityText = "-";
    [ObservableProperty] private string archText = "-";
    [ObservableProperty] private string bepinexText = "-";
    [ObservableProperty] private string recommendation = "Pick a game folder to start.";
    [ObservableProperty] private string log = "";
    [ObservableProperty] private double progress;

    // NotifyCanExecuteChangedFor re-evaluates the buttons' enabled state when IsBusy changes.
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand), nameof(InstallLocalCommand), nameof(UninstallCommand), nameof(InspectCommand))]
    private bool isBusy;

    public string NextSteps =>
        "1. Launch the game once. BepInEx creates its folders" + (Info?.Backend == ScriptingBackend.IL2CPP
            ? " and generates interop assemblies in BepInEx\\interop (first start can take minutes)." : ".") + "\n" +
        "2. Close the game. Put plugin DLLs into BepInEx\\plugins.\n" +
        "3. Config files appear in BepInEx\\config after a plugin runs once.\n" +
        "4. Check BepInEx\\LogOutput.log if something does not load.\n" +
        "5. Optional: set Enabled = true under [Logging.Console] in BepInEx\\config\\BepInEx.cfg for a console window.";

    private bool NotBusy() => !IsBusy;
    private bool HasGame() => Info != null && !IsBusy;

    partial void OnInfoChanged(GameInfo? value)
    {
        OnPropertyChanged(nameof(NextSteps));
        InstallCommand.NotifyCanExecuteChanged();
        InstallLocalCommand.NotifyCanExecuteChanged();
        UninstallCommand.NotifyCanExecuteChanged();
        Explorer.OnGameChanged();
        UniTweak.OnGameChanged();
    }

    internal void AppendLog(string line) =>
        Application.Current.Dispatcher.Invoke(() => Log += $"[{DateTime.Now:HH:mm:ss}] {line}\n");

    [RelayCommand]
    private void Browse()
    {
        var f = Dialogs.PickFolder("Select the game folder (the one containing the game .exe)", GameFolder);
        if (f != null) { GameFolder = f; _ = Inspect(); }
    }

    /// <summary>Called from the View's Drop event handler.</summary>
    public void OnDrop(string path)
    {
        GameFolder = File.Exists(path) ? Path.GetDirectoryName(path)! : path;
        _ = Inspect();
    }

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task Inspect()
    {
        if (string.IsNullOrWhiteSpace(GameFolder)) { Dialogs.Error("Please select a game folder first."); return; }
        try
        {
            IsBusy = true;
            // Run file I/O on a background thread so the UI stays responsive.
            var folder = GameFolder;
            var gi = await Task.Run(() => GameInspector.Inspect(folder));
            Info = gi;
            BackendText = gi.Backend.ToString();
            UnityText = gi.UnityVersion != null ? $"{gi.UnityVersion}  (from {gi.UnityVersionSource})" : "unknown";
            ArchText = gi.Architecture.ToString().ToLowerInvariant();
            BepinexText = gi.BepInEx.ToString() + (BepInExInstaller.HasManifest(gi.GameFolder) ? "  [installed by ModKit]" : "");
            Recommendation = BuildRecommendation(gi);
            AppendLog($"Inspected {gi.GameFolder}: {gi.Backend}, Unity {gi.UnityVersion ?? "?"}, {ArchText}");
            foreach (var n in gi.Notes) AppendLog("Note: " + n);
            _main.OnGameInspected(gi);
        }
        catch (Exception ex) { Info = null; Dialogs.Error(Dialogs.Describe(ex)); }
        finally { IsBusy = false; }
    }

    private static string BuildRecommendation(GameInfo gi)
    {
        var sb = new StringBuilder();
        switch (gi.Backend)
        {
            case ScriptingBackend.Mono: sb.Append("Mono game -> BepInEx 5.4.x (stable) "); break;
            case ScriptingBackend.IL2CPP: sb.Append("IL2CPP game -> BepInEx 6 bleeding-edge (Unity.IL2CPP) "); break;
            default: return "Could not detect the scripting backend. Is this the folder with the game .exe?";
        }
        sb.Append(gi.Architecture == Architecture.X86 ? "win-x86." : "win-x64.");
        var b = gi.BepInEx;
        if (b.Installed)
        {
            bool mismatch = (gi.Backend == ScriptingBackend.IL2CPP && (b.Major != 6 || b.Flavor != "IL2CPP")) ||
                            (gi.Backend == ScriptingBackend.Mono && b.Flavor == "IL2CPP");
            sb.Append(mismatch ? "\nWARNING: the installed BepInEx does not match this game's backend." : "\nA matching BepInEx is already installed.");
        }
        if (gi.Architecture == Architecture.Arm64) sb.Append("\nNote: ARM64 builds are not officially supported by BepInEx.");
        return sb.ToString();
    }

    [RelayCommand(CanExecute = nameof(HasGame))]
    private async Task Install()
    {
        var gi = Info!;
        if (gi.Backend == ScriptingBackend.Unknown && !Dialogs.Confirm("Backend unknown. Install BepInEx 5 (Mono) anyway?")) return;
        string? tmp = null;
        try
        {
            IsBusy = true; Progress = 0;
            var pkg = await _downloader.ResolveAsync(gi.Backend, gi.Architecture, AppendLog);
            AppendLog($"Selected {pkg.FileName} ({pkg.Source})");
            AppendLog($"URL: {pkg.Url}");
            tmp = Path.Combine(Path.GetTempPath(), "ModKit_" + Guid.NewGuid().ToString("N") + ".zip");
            var prog = new Progress<double>(p => Progress = p * 100);
            await _downloader.DownloadAsync(pkg.Url, tmp, prog, CancellationToken.None);
            AppendLog("Download complete.");
            await InstallZip(tmp, pkg.FileName);
        }
        catch (Exception ex) { AppendLog("ERROR: " + ex.Message); Dialogs.Error(Dialogs.Describe(ex)); }
        finally
        {
            IsBusy = false;
            if (tmp != null) try { File.Delete(tmp); } catch { }
        }
    }

    [RelayCommand(CanExecute = nameof(HasGame))]
    private async Task InstallLocal()
    {
        var zip = Dialogs.PickFile("Select a BepInEx zip", "Zip archives (*.zip)|*.zip");
        if (zip == null) return;
        var name = Path.GetFileName(zip);
        if (Info!.Backend == ScriptingBackend.IL2CPP && !name.Contains("IL2CPP", StringComparison.OrdinalIgnoreCase) &&
            !Dialogs.Confirm($"'{name}' does not look like an IL2CPP build, but the game is IL2CPP. Continue?")) return;
        if (Info!.Backend == ScriptingBackend.Mono && name.Contains("IL2CPP", StringComparison.OrdinalIgnoreCase) &&
            !Dialogs.Confirm($"'{name}' looks like an IL2CPP build, but the game is Mono. Continue?")) return;
        try { IsBusy = true; await InstallZip(zip, name); }
        catch (Exception ex) { AppendLog("ERROR: " + ex.Message); Dialogs.Error(Dialogs.Describe(ex)); }
        finally { IsBusy = false; }
    }

    private async Task InstallZip(string zip, string displayName)
    {
        var game = Info!.GameFolder;
        var (total, overwrites) = await Task.Run(() => BepInExInstaller.Preview(zip, game));
        var msg = $"Install {displayName} into\n{game}?\n\n{total} files will be written.";
        if (overwrites.Count > 0)
            msg += $"\n{overwrites.Count} existing file(s) will be overwritten (a backup is kept for uninstall):\n  " +
                   string.Join("\n  ", overwrites.Take(10)) + (overwrites.Count > 10 ? "\n  ..." : "");
        if (!Dialogs.Confirm(msg, "Confirm install")) { AppendLog("Install cancelled."); return; }
        AppendLog($"Extracting {displayName} ...");
        await Task.Run(() => BepInExInstaller.Install(zip, game, AppendLog));
        AppendLog("Done. Nothing was started. Launch the game once to let BepInEx initialize.");
        await Inspect();
    }

    [RelayCommand(CanExecute = nameof(HasGame))]
    private async Task Uninstall()
    {
        var game = Info!.GameFolder;
        if (!BepInExInstaller.HasManifest(game))
        {
            Dialogs.Info("No ModKit install record found in this folder.\nOnly installs made by ModKit can be removed (to protect your own files).");
            return;
        }
        if (!Dialogs.Confirm("Remove the BepInEx files installed by ModKit?\nYour plugins, configs and generated files (interop, cache, logs) are kept.", "Confirm uninstall")) return;
        try { IsBusy = true; await Task.Run(() => BepInExInstaller.Uninstall(game, AppendLog)); }
        catch (Exception ex) { Dialogs.Error(Dialogs.Describe(ex)); }
        finally { IsBusy = false; }
        await Inspect();
    }

    private string Bep(params string[] parts) => Path.Combine(new[] { GameFolder, "BepInEx" }.Concat(parts).ToArray());
    [RelayCommand] private void OpenPlugins() => Dialogs.OpenPath(Bep("plugins"));
    [RelayCommand] private void OpenConfig() => Dialogs.OpenPath(Bep("config"));
    [RelayCommand] private void OpenLog() => Dialogs.OpenPath(Bep("LogOutput.log"));
    [RelayCommand] private void OpenGameFolder() => Dialogs.OpenPath(GameFolder);
    [RelayCommand] private void ClearLog() => Log = "";
}
