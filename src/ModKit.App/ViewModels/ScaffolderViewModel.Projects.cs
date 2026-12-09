using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModKit.App.Services;
using ModKit.Core;
using ModKit.Core.Projects;

namespace ModKit.App.ViewModels;

/// <summary>Row in the "My projects" list.</summary>
public sealed class PluginProjectRow
{
    public PluginProjectRow(PluginProjectInfo info) => Info = info;
    public PluginProjectInfo Info { get; }
    public string Folder => Info.Folder;
    public string Name => Info.Name;
    public string Version => Info.Version;
    public string Game => Info.GameName;
    public string Backend => Info.Backend == ScriptingBackend.Unknown ? "" : Info.Backend.ToString();
    public string Status => Info.Status;
    public bool Exists => Info.Exists;
    public bool IsProblem => !Info.Exists || (Info.GameFolder != null && !Info.GameFolderExists) || Info.GameFolder == null;
    public string Modified => Format(Info.LastModifiedUtc);
    public string Built => Format(Info.LastBuildUtc);
    public string ToolTip => Info.Folder + (Info.GameFolder != null ? "\nGame: " + Info.GameFolder : "");

    static string Format(DateTime? utc)
    {
        if (utc == null) return "";
        var t = utc.Value.ToLocalTime();
        return t.Date == DateTime.Today ? "today " + t.ToString("HH:mm")
             : t.Date == DateTime.Today.AddDays(-1) ? "yesterday " + t.ToString("HH:mm")
             : t.ToString("yyyy-MM-dd HH:mm");
    }
}

public sealed partial class ScaffolderViewModel
{
    private PluginProjectStore _projects = new();

    /// <summary>Remembered plugin projects, newest change first.</summary>
    public ObservableCollection<PluginProjectRow> Projects { get; } = new();
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSelectedProject))] private PluginProjectRow? selectedProject;
    [ObservableProperty] private string projectsSummary = "";
    public bool HasSelectedProject => SelectedProject != null;

    private void InitProjects()
    {
        bool firstStart = !PluginProjectStore.Exists();
        _projects = PluginProjectStore.Load();
        // First start of the list: pick up the projects already sitting in the output folder.
        if (firstStart && Directory.Exists(OutputFolder))
        {
            foreach (var p in PluginProjectReader.FindProjects(OutputFolder)) _projects.Add(p);
            if (_projects.Projects.Count > 0) SaveProjects();
        }
        RefreshProjects();
    }

    private void SaveProjects()
    {
        try { _projects.Save(); }
        catch (Exception ex) { Dialogs.Error("Could not save the project list:\n" + Dialogs.Describe(ex)); }
    }

    private void RememberProject(string folder)
    {
        if (_projects.Add(folder)) SaveProjects();
        RefreshProjects(folder);
    }

    [RelayCommand]
    private void RefreshProjects() => RefreshProjects(SelectedProject?.Folder);

    private void RefreshProjects(string? select)
    {
        Projects.Clear();
        foreach (var info in _projects.ReadAll()) Projects.Add(new PluginProjectRow(info));
        SelectedProject = Projects.FirstOrDefault(p => string.Equals(p.Folder, select is null ? null : PluginProjectReader.Normalize(select), StringComparison.OrdinalIgnoreCase))
                          ?? Projects.FirstOrDefault();
        int missing = Projects.Count(p => !p.Exists);
        ProjectsSummary = Projects.Count == 0
            ? "No projects yet. Generate one, or add existing project folders with \"Add existing...\"."
            : $"{Projects.Count} project(s), newest change first" + (missing > 0 ? $", {missing} folder(s) missing" : "") + ". Double-click opens the folder.";
    }

    /// <summary>Adds a project folder, or every project folder found inside the picked folder (2 levels deep).</summary>
    [RelayCommand]
    private void AddExistingProject()
    {
        var f = Dialogs.PickFolder("Select a plugin project folder (with project.txt), or a folder that contains several", OutputFolder);
        if (f == null) return;
        var found = PluginProjectReader.FindProjects(f);
        if (found.Count == 0)
        {
            Dialogs.Error("No plugin projects found there. A project folder holds a project.txt and a .csproj (the layout the Plugin Creator writes).");
            return;
        }
        int added = found.Count(p => _projects.Add(p));
        if (added > 0) SaveProjects();
        RefreshProjects(found[0]);
        if (found.Count > 1) Dialogs.Info($"Found {found.Count} project(s), {added} new.");
    }

    /// <summary>Takes the project off the list; the folder on disk stays untouched.</summary>
    [RelayCommand]
    private void RemoveProject()
    {
        if (SelectedProject is not { } p) return;
        if (!Dialogs.Confirm($"Remove '{p.Name}' from the list?\n\nThe project folder is not deleted:\n{p.Folder}")) return;
        _projects.Remove(p.Folder);
        SaveProjects();
        RefreshProjects();
    }

    [RelayCommand] private void BuildAndDeploy() => RunBuild(deploy: true);
    [RelayCommand] private void BuildOnly() => RunBuild(deploy: false);

    /// <summary>Runs the project's build-and-deploy.ps1 in a visible PowerShell window (it may ask about a running game).</summary>
    private void RunBuild(bool deploy)
    {
        if (SelectedFolder() is not { } dir) return;
        var p = SelectedProject!.Info;
        string args;
        if (p.HasBuildScript)
        {
            if (deploy)
            {
                var target = p.GameFolder != null ? Path.Combine(p.GameFolder, "BepInEx", "plugins", p.Name) : "the game's BepInEx\\plugins folder";
                if (!Dialogs.Confirm($"Build '{p.Name}' and copy the DLL to\n{target}?")) return;
            }
            args = $"-NoExit -NoProfile -ExecutionPolicy Bypass -File \"{PluginProjectReader.BuildScript}\"" + (deploy ? "" : " -NoDeploy");
        }
        else
        {
            // Older projects without the script: a plain build (post-build copy, if the csproj has one, still deploys).
            if (!Dialogs.Confirm($"'{p.Name}' has no {PluginProjectReader.BuildScript}. Run 'dotnet build -c Release' instead?")) return;
            args = "-NoExit -NoProfile -Command dotnet build -c Release" + (deploy ? "" : " -p:DeployToGame=false");
        }
        try { Process.Start(new ProcessStartInfo("powershell.exe", args) { WorkingDirectory = dir, UseShellExecute = true }); }
        catch (Exception ex) { Dialogs.Error(Dialogs.Describe(ex)); }
    }

    /// <summary>Fills the form with the project's game, to start another plugin for the same game.</summary>
    [RelayCommand]
    private void UseProjectGame()
    {
        if (SelectedProject?.Info is not { GameFolder: { } game } || !Directory.Exists(game)) { Dialogs.Error("The project has no existing game folder."); return; }
        try { ApplyGame(GameInspector.Inspect(game)); }
        catch (Exception ex) { Dialogs.Error(Dialogs.Describe(ex)); }
    }

    [RelayCommand]
    private void OpenProjectTxt()
    {
        if (SelectedFolder() is not { } dir) return;
        var f = PathCI.Resolve(dir, PluginProjectReader.ProjectFile);
        if (f != null && File.Exists(f)) Dialogs.OpenInEditor(f);
        else Dialogs.Error("project.txt not found.");
    }

    private string? SelectedFolder()
    {
        if (SelectedProject is null) { Dialogs.Error("Select a project in My projects first (or generate one)."); return null; }
        if (Directory.Exists(SelectedProject.Folder)) return SelectedProject.Folder;
        Dialogs.Error($"The project folder no longer exists:\n{SelectedProject.Folder}\n\nUse \"Remove from list\" to take it off the list.");
        return null;
    }
}
