using System.Text.Json;
using System.Text.Json.Serialization;

namespace ModKit.Core.Library;

/// <summary>Library cache persisted as ModKit.library.json next to the exe (fallback: %AppData%).</summary>
public sealed class GameLibraryStore
{
    public List<string> CustomRoots { get; set; } = new();
    public List<string> ManualFolders { get; set; } = new();
    public List<string> HiddenPaths { get; set; } = new();
    public List<GameEntry> Games { get; set; } = new();
    public DateTime? LastScanUtc { get; set; }
    public string? LatestStable5 { get; set; }
    public string? LatestBleedingEdge { get; set; }
    public DateTime? LatestCheckedUtc { get; set; }

    public const string FileName = "ModKit.library.json";
    static readonly JsonSerializerOptions Opts = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    public static string DefaultPath => Path.Combine(AppContext.BaseDirectory, FileName);
    static string FallbackPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BepInExUnityModKit", FileName);

    public bool IsHidden(string path) => HiddenPaths.Contains(path, StringComparer.OrdinalIgnoreCase);

    public static GameLibraryStore Load(string? path = null)
    {
        foreach (var p in path != null ? new[] { path } : new[] { DefaultPath, FallbackPath })
        {
            try { if (File.Exists(p)) return JsonSerializer.Deserialize<GameLibraryStore>(File.ReadAllText(p), Opts) ?? new(); }
            catch { /* corrupt cache: start fresh */ }
        }
        return new GameLibraryStore();
    }

    public void Save(string? path = null)
    {
        var json = JsonSerializer.Serialize(this, Opts);
        try { File.WriteAllText(path ?? DefaultPath, json); }
        catch (Exception ex) when (path == null && ex is UnauthorizedAccessException or IOException)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FallbackPath)!);
            File.WriteAllText(FallbackPath, json);
        }
    }
}
