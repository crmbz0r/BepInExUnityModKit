using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModKit.App.Services;
using ModKit.Core;
using ModKit.Core.Dumper;
using ModKit.Core.UnityExplorer;

namespace ModKit.App.ViewModels;

/// <summary>One entry of the asset dropdown (a real asset of the latest release).</summary>
public sealed class UeAssetOption
{
    public UeAssetOption(ReleaseAsset asset, bool recommended)
    {
        Asset = asset;
        Variant = UnityExplorerAssets.Classify(asset.Name);
        IsRecommended = recommended;
    }
    public ReleaseAsset Asset { get; }
    public UeVariant? Variant { get; }
    public bool IsRecommended { get; }
    public string Display => $"{(IsRecommended ? "[recommended] " : "")}{Asset.Name}  ({DumpPaths.FormatSize(Asset.Size)})"
                             + (Variant is { } v ? "  -  " + UnityExplorerAssets.Describe(v) : "  -  unknown variant");
}

/// <summary>
/// "UnityExplorer" section of the Game Inspector. Logic lives in ModKit.Core.UnityExplorer
/// (LoaderProbe, UnityExplorerAssets, UnityExplorerReleases, UnityExplorerInstaller).
/// </summary>
public sealed partial class UnityExplorerViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly InspectorViewModel _insp;
    private readonly UnityExplorerReleases _releases = new(new HttpDumperDownloader());
    private readonly UnityExplorerInstaller _installer = new();
    private ReleaseInfo? _release;
    private AssetRecommendation? _rec;

    public UnityExplorerViewModel(MainViewModel main, InspectorViewModel insp) { _main = main; _insp = insp; }

    public ObservableCollection<UeAssetOption> Assets { get; } = new();

    [ObservableProperty] private string installedText = "-";
    [ObservableProperty] private string latestText = "Not checked yet. Use 'Check latest release'.";
    [ObservableProperty] private string recommendationText = "Inspect a game first.";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowWarnings))] private string warningText = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowUpdate))] private string updateHint = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowNextSteps))] private string nextSteps = "";
    [ObservableProperty] private double progress;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(InstallCommand))] private UeAssetOption? selectedAsset;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckLatestCommand), nameof(InstallCommand), nameof(InstallLocalCommand), nameof(UninstallCommand))]
    private bool isBusy;

    public bool ShowWarnings => WarningText.Length > 0;
    public bool ShowUpdate => UpdateHint.Length > 0;
    public bool ShowNextSteps => NextSteps.Length > 0;

    private string? Game => _insp.Info?.GameFolder;
    private bool CanAct() => Game != null && !IsBusy;
    private bool CanUninstall() => CanAct() && _installer.ReadManifest(Game!) != null;
    private bool CanInstall() => CanAct();
    private DumperSource Source => _main.Settings.GetUnityExplorerSource();
    private void Log(string line) => _insp.AppendLog("[UnityExplorer] " + line);

    /// <summary>Called by the Inspector whenever a game was (re-)inspected.</summary>
    public void OnGameChanged()
    {
        Refresh();
        CheckLatestCommand.NotifyCanExecuteChanged();
        InstallCommand.NotifyCanExecuteChanged();
        InstallLocalCommand.NotifyCanExecuteChanged();
        UninstallCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Installed version (manifest), loader probe, recommendation, warnings, dropdown preselection.</summary>
    private void Refresh()
    {
        var gi = _insp.Info;
        if (gi == null) { InstalledText = "-"; RecommendationText = "Inspect a game first."; WarningText = ""; UpdateHint = ""; NextSteps = ""; return; }

        var m = _installer.ReadManifest(gi.GameFolder);
        // Copies not installed by ModKit (manual installs); versions are read from the DLL metadata
        var manual = UnityExplorerDetector.Find(gi.GameFolder, m?.Files);
        var first = manual.FirstOrDefault();
        if (m != null)
            InstalledText = $"{m.Tag}  ({m.AssetName}, installed {m.InstalledAtUtc.ToLocalTime():yyyy-MM-dd} by ModKit)";
        else if (first != null)
            InstalledText = $"{first.Describe()}\nInstalled manually in {first.FolderRelative} (not by ModKit), so Uninstall is not available. "
                            + "'Install / update' replaces these files and backs up the originals (restored on uninstall).";
        else
            InstalledText = "Not installed";
        var installedVersion = m?.Tag ?? first?.Version;
        UpdateHint = installedVersion != null && _release != null && UnityExplorerReleases.IsUpdateAvailable(installedVersion, _release.Tag)
            ? $"Update available: {installedVersion} -> {_release.Tag}" : "";
        NextSteps = m != null ? BuildNextSteps(gi) : "";

        var probe = LoaderProbe.Probe(gi.GameFolder);
        _rec = UnityExplorerAssets.Recommend(gi.Backend, probe, gi.UnityVersion);
        RecommendationText = (_rec.AssetName != null ? $"Recommended: {_rec.AssetName}\n" : "No automatic choice. Pick an asset from the list.\n") + _rec.Reason;

        var warnings = new List<string>(_rec.Warnings);
        if (_rec.Uncertain && _rec.Variant != null) warnings.Insert(0, "The recommendation is uncertain. Check the README table before installing.");
        if (_release != null && UnityExplorerReleases.IsStale(_release.PublishedAt, DateTimeOffset.Now)) warnings.Add(UnityExplorerReleases.StaleWarning);
        var target = Path.Combine("BepInEx", "plugins", UnityExplorerInstaller.PluginFolderName);
        if (manual.Count > 1)
            warnings.Add("Several UnityExplorer copies were found (" + string.Join(", ", manual.Select(d => d.FolderRelative)) + "). BepInEx would load more than one; keep only one.");
        foreach (var d in manual.Where(d => m != null || !string.Equals(d.FolderRelative.Replace('/', '\\'), target, StringComparison.OrdinalIgnoreCase)))
            warnings.Add($"{d.FolderRelative} contains a UnityExplorer copy that a ModKit install would not replace (it installs to {target}). Remove that copy to avoid loading two.");
        WarningText = string.Join("\n", warnings);
        RebuildAssetList();
    }

    private void RebuildAssetList()
    {
        // Keep a manual pick while the same game is shown; a different game starts from the recommendation.
        var keep = string.Equals(_assetsForGame, Game, StringComparison.OrdinalIgnoreCase) ? SelectedAsset?.Asset.Name : null;
        _assetsForGame = Game;
        Assets.Clear();
        if (_release == null) return;
        foreach (var a in UnityExplorerReleases.FilterAssets(_release.Assets, Source.AssetPattern))
            Assets.Add(new UeAssetOption(a, _rec?.Variant != null && UnityExplorerAssets.Classify(a.Name) == _rec.Variant));
        SelectedAsset = (keep != null ? Assets.FirstOrDefault(a => a.Asset.Name == keep) : null)
                        ?? Assets.FirstOrDefault(a => a.IsRecommended);
    }

    private string? _assetsForGame;

    private static string BuildNextSteps(GameInfo gi) =>
        (gi.Backend == ScriptingBackend.IL2CPP
            ? "1. Launch the game once and wait: BepInEx first generates the IL2CPP interop assemblies (BepInEx\\interop). This can take several minutes, and UnityExplorer only loads after that.\n"
            : "1. Launch the game.\n") +
        $"2. Press {UnityExplorerSource.DefaultToggleKey} (default) to show or hide the UnityExplorer menu.\n" +
        $"3. Settings: BepInEx\\config\\{UnityExplorerSource.ConfigFileName} (created on first launch) or the menu's Options tab.\n" +
        "4. If it does not appear, check BepInEx\\LogOutput.log. The README suggests raising 'Startup_Delay_Time' to 5-10 s if UnityExplorer is destroyed during startup.";

    // ======================= Commands =======================

    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task CheckLatest()
    {
        IsBusy = true;
        try { await LoadLatest(); }
        finally { IsBusy = false; }
    }

    private async Task<bool> LoadLatest()
    {
        var src = Source;
        try
        {
            Log($"Checking {src.Display} (GitHub /releases/latest) ...");
            _release = await _releases.GetLatestAsync(src, CancellationToken.None);
            var age = _release.PublishedAt is { } p ? $"{p.ToLocalTime():yyyy-MM-dd} ({(int)(DateTimeOffset.Now - p).TotalDays} days ago)" : "date unknown";
            var count = UnityExplorerReleases.FilterAssets(_release.Assets, src.AssetPattern).Count;
            LatestText = $"{_release.Tag}, published {age}, {count} matching asset(s) of {_release.Assets.Count}";
            Log($"Latest release {_release.Tag}: {string.Join(", ", _release.Assets.Select(a => a.Name))}");
            Refresh();
            return true;
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or InvalidOperationException or InvalidDataException or System.Text.Json.JsonException)
        {
            LatestText = "Check failed: " + ex.Message;
            Log("ERROR: " + ex.Message);
            Dialogs.Error(Dialogs.Describe(ex) + "\n\nOffline? Use 'Use local zip...' with a downloaded UnityExplorer BepInEx zip.", "UnityExplorer release check");
            return false;
        }
    }

    /// <summary>UnityExplorer needs BepInEx; offers the existing BepInEx install flow first.</summary>
    private async Task<bool> EnsureBepInEx()
    {
        if (LoaderProbe.Probe(Game!).Installed) return true;
        if (!Dialogs.Confirm("BepInEx is not installed in this game, and UnityExplorer is a BepInEx plugin.\n\n"
                             + "Install BepInEx first (same as 'Download & install' in the Recommendation section)?", "BepInEx required")) return false;
        await _insp.InstallCommand.ExecuteAsync(null);
        if (LoaderProbe.Probe(Game!).Installed) { Refresh(); return true; }
        Dialogs.Info("BepInEx was not installed, so UnityExplorer was not installed either.", "UnityExplorer");
        return false;
    }

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private async Task Install()
    {
        IsBusy = true;
        string? tmp = null;
        try
        {
            if (!await EnsureBepInEx()) return;
            if (_release == null && !await LoadLatest()) return;
            var opt = SelectedAsset;
            if (opt == null) { Dialogs.Error("Select a UnityExplorer asset in the list first.", "UnityExplorer"); return; }
            if (_rec?.Variant != null && opt.Variant != _rec.Variant &&
                !Dialogs.Confirm($"You selected {opt.Asset.Name}, but {_rec.AssetName} is recommended for this game:\n{_rec.Reason}\n\nInstall your selection anyway?", "Different asset selected")) return;
            if (_rec?.Variant == null &&
                !Dialogs.Confirm($"ModKit could not determine the right build automatically:\n{_rec?.Reason}\n\nInstall {opt.Asset.Name} anyway?", "Manual selection")) return;

            var r = _release!;
            if (!Dialogs.Confirm($"Download {opt.Asset.Name} ({DumpPaths.FormatSize(opt.Asset.Size)})\nfrom {Source.RepoUrl}, release {r.Tag}?\n\n"
                                 + "The zip is extracted to a temp folder first. You will see the file list before anything is copied into the game.", "Download UnityExplorer")) return;
            tmp = Path.Combine(Path.GetTempPath(), "ModKit_UE_" + Guid.NewGuid().ToString("N") + ".zip");
            Log($"Downloading {opt.Asset.DownloadUrl}");
            Progress = 0;
            await _releases.DownloadAsync(opt.Asset, tmp, new Progress<double>(p => Progress = p), CancellationToken.None);
            Log("Download complete.");
            await InstallZip(tmp, r.Tag, opt.Asset.Name);
        }
        catch (Exception ex) { Log("ERROR: " + ex.Message); Dialogs.Error(Dialogs.Describe(ex), "UnityExplorer install"); }
        finally
        {
            if (tmp != null) try { File.Delete(tmp); } catch { /* temp file */ }
            Progress = 0;
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task InstallLocal()
    {
        var zip = Dialogs.PickFile("Select a UnityExplorer BepInEx zip", "Zip archives (*.zip)|*.zip");
        if (zip == null) return;
        IsBusy = true;
        try
        {
            if (!await EnsureBepInEx()) return;
            var name = Path.GetFileName(zip);
            var v = UnityExplorerAssets.Classify(name);
            if (_rec?.Variant != null && v != null && v != _rec.Variant &&
                !Dialogs.Confirm($"'{name}' is the {UnityExplorerAssets.Describe(v.Value)} build, but {_rec.AssetName} is recommended:\n{_rec.Reason}\n\nContinue?", "Different asset")) return;
            await InstallZip(zip, "local:" + name, name);
        }
        catch (Exception ex) { Log("ERROR: " + ex.Message); Dialogs.Error(Dialogs.Describe(ex), "UnityExplorer install"); }
        finally { IsBusy = false; }
    }

    /// <summary>Extract to temp, show the layout and file list, copy only after confirmation, write the manifest.</summary>
    private async Task InstallZip(string zip, string tag, string assetName)
    {
        var game = Game!;
        using var plan = await Task.Run(() => _installer.Plan(zip, game));
        Log($"Zip layout: {plan.Layout} ({plan.Files.Count} files)");
        foreach (var f in plan.Files) Log($"  planned: {f.RelativeTarget}{(f.Exists ? f.OwnedByModKit ? "  (replaces ModKit-installed file)" : "  (EXISTS, will be backed up)" : "")}");
        var foreign = plan.ForeignOverwrites.ToList();
        var msg = $"Install UnityExplorer {tag} into\n{game}?\n\nZip layout: {plan.Layout}\n{plan.Files.Count} file(s):\n  "
                  + string.Join("\n  ", plan.Files.Take(15).Select(f => f.RelativeTarget)) + (plan.Files.Count > 15 ? "\n  ..." : "");
        if (foreign.Count > 0)
            msg += $"\n\n{foreign.Count} existing file(s) not installed by ModKit will be overwritten. Backups go to BepInEx\\ModKit and are restored on uninstall.";
        if (_installer.ReadManifest(game) is { } old) msg += $"\n\nThe previous ModKit install ({old.Tag}) is removed first.";
        if (!Dialogs.Confirm(msg, "Confirm UnityExplorer install")) { Log("Install cancelled."); return; }

        await Task.Run(() => _installer.Install(plan, game, tag, assetName, Source.Display, Log));
        Refresh();
        UninstallCommand.NotifyCanExecuteChanged();
        Log("Done. Nothing was started.");
        Dialogs.Info($"UnityExplorer {tag} installed.\n\n{NextSteps}", "UnityExplorer installed");
    }

    [RelayCommand(CanExecute = nameof(CanUninstall))]
    private async Task Uninstall()
    {
        var game = Game!;
        var m = _installer.ReadManifest(game);
        if (m == null) return;
        if (!Dialogs.Confirm($"Remove UnityExplorer {m.Tag}?\n\nOnly the {m.Files.Count} file(s) ModKit installed are deleted:\n  "
                             + string.Join("\n  ", m.Files.Take(15)) + "\n\nConfigs, scripts and anything else are kept. Backed-up originals are restored.", "Uninstall UnityExplorer")) return;
        IsBusy = true;
        try { await Task.Run(() => _installer.Uninstall(game, Log)); }
        catch (Exception ex) { Log("ERROR: " + ex.Message); Dialogs.Error(Dialogs.Describe(ex)); }
        finally { IsBusy = false; }
        Refresh();
        UninstallCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void OpenConfigFolder()
    {
        if (Game == null) return;
        var dir = UnityExplorerInstaller.ConfigDir(Game);
        if (!Directory.Exists(dir)) { Dialogs.Info($"{dir}\ndoes not exist yet. It is created when the game runs with BepInEx for the first time.", "UnityExplorer config"); return; }
        Dialogs.OpenPath(dir);
    }

    [RelayCommand]
    private void OpenRepository() => Dialogs.OpenUrl(Source.RepoUrl);
}
