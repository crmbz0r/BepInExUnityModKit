using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModKit.App.Services;
using ModKit.Core;
using ModKit.Core.Dumper;

namespace ModKit.App.ViewModels;

/// <summary>Options window: appearance (wave, accent hue), update check, data folders. Changes apply live and are saved when the window closes.</summary>
public sealed partial class OptionsViewModel : ObservableObject
{
    private readonly MainViewModel _main;

    public OptionsViewModel(MainViewModel main)
    {
        _main = main;
        // Backing fields are set directly so the change hooks below do not fire during construction.
        animatedTitleBar = main.Settings.AnimatedTitleBar;
        accentHue = AccentPalette.Normalize(main.Settings.AccentHue);
        checkOnStartup = main.Settings.CheckForUpdatesOnStartup;
    }

    public string VersionText => "Version " + AppVersion.Current;
    public string RepoUrl => AppInfo.RepoUrl;
    public string SettingsPath => AppSettings.ActivePath;

    [ObservableProperty] private bool animatedTitleBar;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HueText))] private double accentHue;
    [ObservableProperty] private bool checkOnStartup;
    [ObservableProperty] private string updateMessage = "Not checked yet.";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowReleaseButton))] private string? releaseUrl;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(CheckForUpdatesCommand))] private bool isChecking;

    public string HueText => AccentPalette.IsDefault(AccentHue) ? $"{AccentHue:0}° (default blue)" : $"{AccentHue:0}°";
    public bool ShowReleaseButton => ReleaseUrl != null;

    partial void OnAnimatedTitleBarChanged(bool value)
    {
        _main.Settings.AnimatedTitleBar = value;
        _main.ApplyAppearance();
    }

    partial void OnAccentHueChanged(double value)
    {
        _main.Settings.AccentHue = value;
        _main.ApplyAppearance();
    }

    partial void OnCheckOnStartupChanged(bool value) => _main.Settings.CheckForUpdatesOnStartup = value;

    [RelayCommand]
    private void ResetAppearance()
    {
        AnimatedTitleBar = true;
        AccentHue = AccentPalette.DefaultHue;
    }

    private bool CanCheck() => !IsChecking;

    [RelayCommand(CanExecute = nameof(CanCheck))]
    private async Task CheckForUpdates()
    {
        IsChecking = true;
        ReleaseUrl = null;
        UpdateMessage = $"Checking {AppInfo.Source.Display} ...";
        try
        {
            var r = await UpdateChecker.CheckAsync(new HttpDumperDownloader(), AppVersion.Current);
            switch (r.Status)
            {
                case UpdateStatus.UpdateAvailable:
                    UpdateMessage = $"Update available: {r.LatestTag} (you have {r.CurrentVersion}).";
                    ReleaseUrl = r.ReleaseUrl;
                    break;
                case UpdateStatus.UpToDate:
                    UpdateMessage = $"You are up to date ({r.CurrentVersion}, latest release {r.LatestTag}).";
                    break;
                default:
                    UpdateMessage = $"No release found on {AppInfo.Source.Display} yet.";
                    break;
            }
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or InvalidDataException or System.Text.Json.JsonException)
        {
            UpdateMessage = "Check failed: " + ex.Message;
        }
        finally { IsChecking = false; }
    }

    [RelayCommand]
    private void OpenReleasePage() => Dialogs.OpenUrl(ReleaseUrl ?? AppInfo.ReleasesUrl);

    [RelayCommand]
    private void OpenRepository() => Dialogs.OpenUrl(AppInfo.RepoUrl);

    [RelayCommand]
    private void OpenDataFolder()
    {
        var dir = ModKitPaths.DefaultDataRoot();
        Directory.CreateDirectory(dir);
        Dialogs.OpenPath(dir);
    }

    [RelayCommand]
    private void OpenSettingsFolder()
    {
        _main.SaveSettings();
        var dir = Path.GetDirectoryName(SettingsPath);
        if (dir != null && Directory.Exists(dir)) Dialogs.OpenPath(dir);
    }
}
