using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModKit.App.Services;
using ModKit.Core;

namespace ModKit.App.ViewModels;

/// <summary>Checkbox row in the References list.</summary>
public sealed partial class ReferenceItem : ObservableObject
{
    public ReferenceItem(ReferenceCandidate c, bool selected) { Candidate = c; isSelected = selected || IsLocked; }
    public ReferenceCandidate Candidate { get; }
    public string Name => Candidate.Name;
    public string RelativePath => Candidate.RelativePath;
    public string Group => Candidate.Group;
    public bool Found => Candidate.Found;
    /// <summary>Required defaults (BepInEx, 0Harmony, ...) cannot be unchecked.</summary>
    public bool IsLocked => Candidate.IsDefault && Candidate.Required;
    public bool IsUnlocked => !IsLocked;
    public string Status => !Candidate.Found ? (Candidate.Required ? "MISSING (required)" : "missing (optional)")
                          : Candidate.IsDefault ? (Candidate.Required ? "default, required" : "default")
                          : Candidate.IsFramework ? "framework assembly" : "";
    [ObservableProperty] private bool isSelected;
}

public sealed partial class ScaffolderViewModel : ObservableObject   // project list: ScaffolderViewModel.Projects.cs
{
    private readonly MainViewModel _main;
    private bool _guidEdited;
    private bool _settingGuid;

    public ScaffolderViewModel(MainViewModel main)
    {
        _main = main;
        author = main.Settings.Author ?? Environment.UserName;
        outputFolder = main.Settings.LastOutputFolder ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "BepInExPlugins");
        UpdateGuid();
        ReferencesView = CollectionViewSource.GetDefaultView(ReferenceItems);
        ReferencesView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ReferenceItem.Group)));
        ReferencesView.Filter = o => o is ReferenceItem r && FilterReference(r);
        InitProjects();
    }

    [ObservableProperty] private string gameFolder = "";
    [ObservableProperty] private string pluginName = "MyPlugin";
    [ObservableProperty] private string guid = "";
    [ObservableProperty] private string version = "1.0.0";
    [ObservableProperty] private string author;
    [ObservableProperty] private string outputFolder;
    [ObservableProperty] private bool isIl2Cpp = true;   // bound to two RadioButtons
    [ObservableProperty] private string detectedBackend = "not detected";
    [ObservableProperty] private string targetFrameworkOverride = "";
    [ObservableProperty] private bool postBuildCopy = true;
    [ObservableProperty] private bool referenceAllInterop = true;
    /// <summary>All DLLs that can be referenced (defaults preselected). Selection survives rescans of the same game.</summary>
    public ObservableCollection<ReferenceItem> ReferenceItems { get; } = new();
    public ICollectionView ReferencesView { get; }
    [ObservableProperty] private string referenceFilter = "";
    [ObservableProperty] private bool showFrameworkAssemblies;
    [ObservableProperty] private string referenceSummary = "";
    // Explicit user choices by relative path (true = checked, false = unchecked default)
    private readonly Dictionary<string, bool> _choices = new(StringComparer.OrdinalIgnoreCase);
    private string? _choicesForGame;

    partial void OnReferenceFilterChanged(string value) => ReferencesView.Refresh();
    partial void OnShowFrameworkAssembliesChanged(bool value) { ReferencesView.Refresh(); UpdateReferenceSummary(); }

    private bool FilterReference(ReferenceItem r)
    {
        // Framework assemblies stay hidden unless shown explicitly or already selected
        if (r.Candidate.IsFramework && !r.IsSelected && !ShowFrameworkAssemblies) return false;
        return ReferenceFilter.Length == 0
               || r.Name.Contains(ReferenceFilter, StringComparison.OrdinalIgnoreCase)
               || r.RelativePath.Contains(ReferenceFilter, StringComparison.OrdinalIgnoreCase);
    }

    private void OnReferenceItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ReferenceItem.IsSelected) || sender is not ReferenceItem r) return;
        _choices[r.RelativePath] = r.IsSelected;
        UpdateReferenceSummary();
    }

    private void UpdateReferenceSummary()
    {
        int sel = ReferenceItems.Count(r => r.IsSelected), extra = ReferenceItems.Count(r => r.IsSelected && !r.Candidate.IsDefault);
        int hidden = ReferenceItems.Count(r => r.Candidate.IsFramework && !r.IsSelected);
        ReferenceSummary = $"{sel} selected ({extra} extra) of {ReferenceItems.Count} DLLs"
                           + (hidden > 0 && !ShowFrameworkAssemblies ? $", {hidden} framework assemblies hidden" : "")
                           + (IsIl2Cpp && ReferenceAllInterop ? ". 'Reference all interop assemblies' adds every BepInEx\\interop DLL anyway." : "");
    }

    partial void OnReferenceAllInteropChanged(bool value) => UpdateReferenceSummary();

    [RelayCommand]
    private void ResetReferences()
    {
        _choices.Clear();
        foreach (var r in ReferenceItems) r.IsSelected = r.Candidate.IsDefault;
        _choices.Clear();
        ReferencesView.Refresh();
    }
    [ObservableProperty] private string log = "";
    [ObservableProperty] private string? lastProjectDir;

    public bool IsMono { get => !IsIl2Cpp; set => IsIl2Cpp = !value; }
    public string DefaultTfm => PluginScaffolder.DefaultTargetFramework(Backend);
    private ScriptingBackend Backend => IsIl2Cpp ? ScriptingBackend.IL2CPP : ScriptingBackend.Mono;

    partial void OnIsIl2CppChanged(bool value) { OnPropertyChanged(nameof(IsMono)); OnPropertyChanged(nameof(DefaultTfm)); ScanReferences(); }
    partial void OnPluginNameChanged(string value) => UpdateGuid();
    partial void OnAuthorChanged(string value) => UpdateGuid();
    partial void OnGuidChanged(string value) { if (!_settingGuid) _guidEdited = true; }
    partial void OnGameFolderChanged(string value) => ScanReferences();

    private void UpdateGuid()
    {
        if (_guidEdited) return;
        _settingGuid = true;
        Guid = PluginScaffolder.SuggestGuid(Author ?? "", PluginName ?? "");
        _settingGuid = false;
    }

    [RelayCommand] private void ResetGuid() { _guidEdited = false; UpdateGuid(); }

    public void ApplyGame(GameInfo info)
    {
        GameFolder = info.GameFolder;
        DetectedBackend = info.Backend.ToString();
        if (info.Backend != ScriptingBackend.Unknown) IsIl2Cpp = info.Backend == ScriptingBackend.IL2CPP;
        ScanReferences();
    }

    [RelayCommand]
    private void BrowseGame()
    {
        var f = Dialogs.PickFolder("Select the game folder", GameFolder);
        if (f == null) return;
        try { ApplyGame(GameInspector.Inspect(f)); }
        catch (Exception ex) { Dialogs.Error(Dialogs.Describe(ex)); }
    }

    [RelayCommand]
    private void BrowseOutput()
    {
        var f = Dialogs.PickFolder("Select where the project folder should be created", OutputFolder);
        if (f != null) OutputFolder = f;
    }

    [RelayCommand]
    private void ScanReferences()
    {
        if (!string.Equals(_choicesForGame, GameFolder, StringComparison.OrdinalIgnoreCase)) { _choices.Clear(); _choicesForGame = GameFolder; }
        foreach (var r in ReferenceItems) r.PropertyChanged -= OnReferenceItemChanged;
        ReferenceItems.Clear();
        var list = Directory.Exists(GameFolder) ? PluginScaffolder.ListAvailableReferences(GameFolder, Backend) : new();
        foreach (var c in list)
        {
            var item = new ReferenceItem(c, _choices.TryGetValue(c.RelativePath, out var chosen) ? chosen : c.IsDefault);
            item.PropertyChanged += OnReferenceItemChanged;
            ReferenceItems.Add(item);
        }
        UpdateReferenceSummary();
    }

    [RelayCommand]
    private void Generate()
    {
        if (string.IsNullOrWhiteSpace(PluginName)) { Dialogs.Error("Plugin name is required."); return; }
        if (!Directory.Exists(GameFolder) && !Dialogs.Confirm("Game folder not set or missing. Generate anyway (you can set the game folder on line 3 of project.txt later)?")) return;
        var selected = ReferenceItems.Where(r => r.IsSelected).Select(r => r.Candidate.ToInfo()).ToList();
        var missing = selected.Where(r => r.Required && !r.Found).ToList();
        var dupes = selected.GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).ToList();
        if (dupes.Count > 0 && !Dialogs.Confirm("These assembly names are selected more than once (only the first one is used):\n  "
                + string.Join("\n  ", dupes.SelectMany(g => g.Select(r => r.RelativePath))) + "\n\nGenerate anyway?")) return;
        if (missing.Count > 0 && !Dialogs.Confirm(
                "Some required references are missing:\n  " + string.Join("\n  ", missing.Select(m => m.RelativePath)) +
                (IsIl2Cpp ? "\n\nFor IL2CPP, launch the game once with BepInEx 6 to generate BepInEx\\interop." : "") +
                "\n\nGenerate anyway?")) return;

        var id = PluginScaffolder.SafeIdentifier(PluginName);
        var target = Path.Combine(OutputFolder, id);
        if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any() &&
            !Dialogs.Confirm($"'{target}' already exists. Overwrite the generated files?")) return;
        if (!Dialogs.Confirm($"Create plugin project in\n{target}?", "Confirm")) return;

        try
        {
            var files = PluginScaffolder.Generate(new ScaffoldOptions
            {
                GameFolder = GameFolder, OutputFolder = OutputFolder, PluginName = PluginName, Guid = Guid,
                Version = Version, Author = Author, Backend = Backend, PostBuildCopy = PostBuildCopy,
                ReferenceAllInterop = ReferenceAllInterop,
                References = Directory.Exists(GameFolder) ? selected : null,
                TargetFrameworkOverride = string.IsNullOrWhiteSpace(TargetFrameworkOverride) ? null : TargetFrameworkOverride
            });
            LastProjectDir = target;
            Log = "Created:\n" + string.Join("\n", files) + "\n\nBuild with \"Build & deploy\" in My projects, or run build-and-deploy.ps1 in the project folder.";
            RememberProject(target);
            _main.Settings.Author = Author;
            _main.Settings.LastOutputFolder = OutputFolder;
            _main.SaveSettings();
        }
        catch (Exception ex) { Dialogs.Error(Dialogs.Describe(ex)); }
    }

    // The open buttons act on the project selected in "My projects" (a new project is selected after Generate).
    [RelayCommand]
    private void OpenInVisualStudio()
    {
        if (SelectedFolder() is not { } dir) return;
        var vs = EditorLocator.FindVisualStudio();
        if (vs == null) { Dialogs.Error("Visual Studio was not found (vswhere.exe missing)."); return; }
        var target = Directory.EnumerateFiles(dir, "*.sln").FirstOrDefault() ?? Directory.EnumerateFiles(dir, "*.csproj").FirstOrDefault() ?? dir;
        Process.Start(new ProcessStartInfo(vs, $"\"{target}\"") { UseShellExecute = false });
    }

    [RelayCommand]
    private void OpenInVsCode()
    {
        if (SelectedFolder() is not { } dir) return;
        var code = EditorLocator.FindVsCode();
        if (code == null) { Dialogs.Error("VS Code was not found."); return; }
        Process.Start(new ProcessStartInfo(code, $"\"{dir}\"") { UseShellExecute = false });
    }

    [RelayCommand] private void OpenProjectFolder() { if (SelectedFolder() is { } dir) Dialogs.OpenPath(dir); }
}
