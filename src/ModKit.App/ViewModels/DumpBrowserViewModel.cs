using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModKit.App.Services;
using ModKit.Core;
using ModKit.Core.Dump;
using ModKit.Core.MonoDump;

namespace ModKit.App.ViewModels;

/// <summary>A namespace node in the tree; its children are the types in that namespace.</summary>
public sealed class NamespaceNode
{
    public string Name { get; init; } = "";
    public List<DumpType> Types { get; init; } = new();
    public string Display => $"{(Name.Length == 0 ? "<global>" : Name)}  ({Types.Count})";
}

public sealed partial class DumpBrowserViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private DumpIndex? _index;
    private DumpHeaderInfo? _header;
    // Compiler-generated types of the loaded index, computed once per load so toggling the filter is instant.
    private HashSet<DumpType> _generated = new();
    private string _loadedStatus = "";
    private CancellationTokenSource? _loadCts, _searchCts;
    private readonly DispatcherTimer _debounce;

    public DumpBrowserViewModel(MainViewModel main)
    {
        _main = main;
        RecentFiles = new ObservableCollection<string>(main.Settings.RecentDumps);
        hideCompilerGenerated = main.Settings.HideCompilerGeneratedTypes;
        // Debounce: wait 300 ms after the last keystroke before searching.
        _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _debounce.Tick += async (_, _) => { _debounce.Stop(); await RunSearch(); };
    }

    // ObservableCollection notifies the UI when items are added/removed.
    public ObservableCollection<string> RecentFiles { get; }

    [ObservableProperty] private List<NamespaceNode> namespaces = new();
    [ObservableProperty] private DumpType? selectedType;
    [ObservableProperty] private DumpMember? selectedMember;
    [ObservableProperty] private List<SearchHit> searchResults = new();
    [ObservableProperty] private SearchHit? selectedHit;
    [ObservableProperty] private string searchText = "";
    [ObservableProperty] private bool searchClasses = true;
    [ObservableProperty] private bool searchMethods = true;
    [ObservableProperty] private bool searchFields = true;
    [ObservableProperty] private bool useRegex;
    /// <summary>View-only filter (persisted). The index keeps all types, so toggling never reparses.</summary>
    [ObservableProperty] private bool hideCompilerGenerated;
    [ObservableProperty] private bool isSearching;
    [ObservableProperty] private double progress;
    [ObservableProperty] private bool isLoading;
    [ObservableProperty] private string status = "Load a dump.cs (Il2CppDumper or ModKit Mono dump; drag & drop works too).";
    [ObservableProperty] private string preview = "";

    public bool HasIndex => _index != null;
    /// <summary>Backend of the loaded dump (Il2Cpp for classic Il2CppDumper files without a ModKit marker).</summary>
    public DumpBackend Backend => _index?.Backend ?? DumpBackend.Il2Cpp;
    public bool IsMono => Backend == DumpBackend.Mono;
    public string RawButtonText => IsMono ? "Type::Member" : "RVA/Offset";
    public string RawButtonToolTip => IsMono
        ? "RVA/offset not available for Mono - copies Type::Member instead"
        : "Copy the RVA / field offset line";
    /// <summary>One button/menu item for field access and method call: its label follows the selected member.</summary>
    public string UsageButtonText => SnippetGenerator.UsageLabel(SelectedMember);
    public string UsageMenuText => "Copy " + SnippetGenerator.UsageLabel(SelectedMember).ToLowerInvariant();
    public string RawMenuText => IsMono ? "Copy Type::Member" : "Copy RVA/Offset line";
    public IEnumerable<DumpMember> Members => SelectedType?.Members ?? Enumerable.Empty<DumpMember>();
    public string TypeHeader => SelectedType == null ? "" :
        $"{SelectedType.Modifiers} {SelectedType.Kind.ToString().ToLowerInvariant()} {SelectedType.FullName}" +
        (SelectedType.BaseTypes.Count > 0 ? " : " + string.Join(", ", SelectedType.BaseTypes) : "") +
        (SelectedType.TypeDefIndex >= 0 ? $"   // TypeDefIndex {SelectedType.TypeDefIndex}" : "");

    partial void OnSelectedTypeChanged(DumpType? value)
    {
        OnPropertyChanged(nameof(Members)); OnPropertyChanged(nameof(TypeHeader));
        OpenInDecompilerCommand.NotifyCanExecuteChanged();
    }
    partial void OnSelectedMemberChanged(DumpMember? value)
    {
        Preview = value == null ? "" : SnippetGenerator.HarmonyPatch(value, prefix: true, Backend);
        OnPropertyChanged(nameof(UsageButtonText)); OnPropertyChanged(nameof(UsageMenuText));
    }
    partial void OnSelectedHitChanged(SearchHit? value)
    {
        if (value == null) return;
        SelectedType = value.Type;
        SelectedMember = value.Member;
    }
    partial void OnSearchTextChanged(string value) { _debounce.Stop(); _debounce.Start(); OnPropertyChanged(nameof(ShowSearch)); OnPropertyChanged(nameof(ShowTree)); }
    public bool ShowSearch => !string.IsNullOrWhiteSpace(SearchText);
    public bool ShowTree => !ShowSearch;
    partial void OnSearchClassesChanged(bool value) => _debounce.Start();
    partial void OnSearchMethodsChanged(bool value) => _debounce.Start();
    partial void OnSearchFieldsChanged(bool value) => _debounce.Start();
    partial void OnUseRegexChanged(bool value) => _debounce.Start();

    partial void OnHideCompilerGeneratedChanged(bool value)
    {
        _main.Settings.HideCompilerGeneratedTypes = value;
        _main.SaveSettings();
        if (_index == null) return;
        var keep = SelectedType;
        RebuildTree();
        if (keep != null && value && _generated.Contains(keep)) SelectedType = null;
        if (!string.IsNullOrWhiteSpace(SearchText)) _ = RunSearch();
    }

    private bool IsHidden(DumpType t) => HideCompilerGenerated && _generated.Contains(t);

    /// <summary>Namespace tree + counts from the cached index, honoring the compiler-generated filter.</summary>
    private void RebuildTree()
    {
        if (_index == null) return;
        var (groups, hidden) = DumpViewFilter.BuildTree(_index.Types, HideCompilerGenerated ? _generated.Contains : null);
        Namespaces = groups.Select(g => new NamespaceNode { Name = g.Name, Types = g.Types }).ToList();
        Status = _loadedStatus + (HideCompilerGenerated
            ? $" | {hidden:N0} compiler-generated hidden"
            : $" | {_generated.Count:N0} compiler-generated shown");
    }

    [RelayCommand]
    private async Task Open()
    {
        var f = Dialogs.PickFile("Open dump.cs", "dump.cs|*.cs|All files|*.*");
        if (f != null) await LoadFile(f);
    }

    [RelayCommand]
    private async Task OpenRecent(string path) => await LoadFile(path);

    /// <summary>Opens the "Generate dump.cs" window, preselecting the game from the Game Inspector tab if any.</summary>
    [RelayCommand]
    private void GenerateFromGame()
    {
        var folder = _main.Inspector.GameFolder;
        _main.OpenDumpGenerator(System.IO.Directory.Exists(folder) ? folder : null, null);
    }

    public async Task LoadFile(string path)
    {
        if (!File.Exists(path))
        {
            Dialogs.Error($"File not found:\n{path}");
            RecentFiles.Remove(path); _main.Settings.RecentDumps.Remove(path); _main.SaveSettings();
            return;
        }
        _loadCts?.Cancel();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;
        IsLoading = true; Progress = 0;
        Status = $"Parsing {Path.GetFileName(path)} ...";
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            // Progress<T> captures the UI thread, so Report() calls from the worker update the bar safely.
            var prog = new Progress<double>(p => Progress = p * 100);
            var index = await Task.Run(() => DumpParser.ParseFile(path, prog, ct), ct);
            var header = await Task.Run(() => { try { return DumpHeaderInfo.Read(path); } catch (IOException) { return null; } }, ct);
            var generated = await Task.Run(() => index.Types.Where(CompilerGeneratedTypes.IsCompilerGenerated).ToHashSet(), ct);
            _index = index;
            _header = header;
            _generated = generated;
            SelectedType = null; SearchResults = new();
            OnPropertyChanged(nameof(HasIndex));
            foreach (var n in new[] { nameof(Backend), nameof(IsMono), nameof(RawButtonText), nameof(RawButtonToolTip), nameof(RawMenuText) }) OnPropertyChanged(n);
            OpenInDecompilerCommand.NotifyCanExecuteChanged();
            var backendName = index.Backend switch { DumpBackend.Mono => "Mono", DumpBackend.Il2Cpp => "IL2CPP", _ => "Unknown" };
            _loadedStatus = $"{Path.GetFileName(path)}: {index.Types.Count:N0} types, {index.MemberCount:N0} members, {index.LineCount:N0} lines ({sw.Elapsed.TotalSeconds:F1}s) | Backend: {backendName}";
            RebuildTree();
            _main.Settings.AddRecentDump(path);
            _main.SaveSettings();
            RecentFiles.Clear();
            foreach (var r in _main.Settings.RecentDumps) RecentFiles.Add(r);
            if (!string.IsNullOrWhiteSpace(SearchText)) await RunSearch();
        }
        catch (OperationCanceledException) { Status = "Loading cancelled."; }
        catch (Exception ex) { Status = "Failed to load."; Dialogs.Error(Dialogs.Describe(ex)); }
        finally { IsLoading = false; }
    }

    [RelayCommand] private void CancelLoad() => _loadCts?.Cancel();

    private async Task RunSearch()
    {
        _searchCts?.Cancel();
        if (_index == null || string.IsNullOrWhiteSpace(SearchText)) { SearchResults = new(); return; }
        _searchCts = new CancellationTokenSource();
        var ct = _searchCts.Token;
        var opts = new SearchOptions { Classes = SearchClasses, Methods = SearchMethods, Fields = SearchFields, UseRegex = UseRegex };
        if (HideCompilerGenerated) { var gen = _generated; opts.TypeFilter = t => !gen.Contains(t); }
        var q = SearchText.Trim();
        var idx = _index;
        IsSearching = true;
        try
        {
            var hits = await Task.Run(() => DumpSearch.Search(idx, q, opts, ct), ct);
            SearchResults = hits;
            Status = $"{hits.Count:N0} result(s){(hits.Count >= opts.MaxResults ? " (limit reached, refine your search)" : "")}"
                     + (HideCompilerGenerated && _generated.Count > 0 ? $" | {_generated.Count:N0} compiler-generated types hidden" : "");
        }
        catch (OperationCanceledException) { }
        catch (ArgumentException ex) { Status = "Invalid regex: " + ex.Message; }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { Status = "Regex too slow, simplify it."; }
        finally { IsSearching = false; }
    }

    // ----- Context actions: CommandParameter is the member (or null = selected one) -----
    private DumpMember? Target(DumpMember? m) => m ?? SelectedMember;
    private void Copy(string text, string what) { if (Dialogs.CopyToClipboard(text)) Status = $"Copied {what} to clipboard."; Preview = text; }

    [RelayCommand] private void CopyPrefix(DumpMember? m) { if (Target(m) is { } t) Copy(SnippetGenerator.HarmonyPatch(t, true, Backend), "Harmony Prefix"); }
    [RelayCommand] private void CopyPostfix(DumpMember? m) { if (Target(m) is { } t) Copy(SnippetGenerator.HarmonyPatch(t, false, Backend), "Harmony Postfix"); }
    [RelayCommand] private void CopyUsage(DumpMember? m) { if (Target(m) is { } t) Copy(SnippetGenerator.MemberUsage(t, Backend), t.Kind == MemberKind.Method ? "call snippet" : "access snippet"); }
    [RelayCommand] private void CopyAccess(DumpMember? m) { if (Target(m) is { } t) Copy(SnippetGenerator.FieldAccess(t, Backend), "access snippet"); }
    [RelayCommand] private void CopyCall(DumpMember? m) { if (Target(m) is { } t) Copy(SnippetGenerator.MethodCall(t, Backend), "call snippet"); }
    [RelayCommand] private void CopyRaw(DumpMember? m) { if (Target(m) is { } t) Copy(SnippetGenerator.RawAddress(t, Backend), IsMono ? "Type::Member" : "RVA/offset line"); }
    [RelayCommand] private void CopyTypeName() { if (SelectedType != null) Copy(SelectedType.FullName, "type name"); }

    private bool CanOpenInDecompiler() => IsMono && SelectedType != null;

    /// <summary>Mono only: opens the selected type's assembly in an installed ILSpy / dnSpy(Ex). Never downloads anything.</summary>
    [RelayCommand(CanExecute = nameof(CanOpenInDecompiler))]
    private void OpenInDecompiler()
    {
        if (SelectedType == null || _header == null) return;
        var asm = _header.AssemblyPathFor(SelectedType)
                  ?? (_header.ManagedDir is { } md ? PathCI.Resolve(md, "Assembly-CSharp.dll") : null);
        if (asm == null || !File.Exists(asm))
        {
            Dialogs.Error($"The assembly for {SelectedType.FullName} was not found.\nManaged folder from the dump header: {_header.ManagedDir ?? "(none)"}", "Open in ILSpy/dnSpy");
            return;
        }
        var found = DecompilerLocator.Find(Environment.GetEnvironmentVariable, File.Exists);
        if (found.Count == 0) { Dialogs.Info(DecompilerLocator.NotFoundHint, "ILSpy / dnSpy not found"); return; }
        var spec = DecompilerLocator.LaunchSpec(found[0], asm);
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo(spec.FileName) { UseShellExecute = false, WorkingDirectory = spec.WorkingDirectory };
            foreach (var a in spec.Arguments) psi.ArgumentList.Add(a);
            System.Diagnostics.Process.Start(psi);
            Status = $"Opened {Path.GetFileName(asm)} in {found[0].Name} ({SelectedType.FullName}).";
        }
        catch (Exception ex) { Dialogs.Error(Dialogs.Describe(ex), $"Could not start {found[0].Name}"); }
    }
}
