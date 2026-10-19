using System.Text.Json;

namespace ModKit.Core.Plugins;

/// <summary>A saved set of enabled/disabled plugins of one game. Items are identified by <see cref="PluginItem.Key"/> (kind + name).</summary>
public sealed class PluginProfile
{
    public string Name { get; set; } = "";
    public List<string> Enabled { get; set; } = new();
    public List<string> Disabled { get; set; } = new();
    public DateTime SavedAtUtc { get; set; }
}

/// <summary>What applying a profile to the current plugin list would change.</summary>
public sealed record ProfilePlan(List<PluginItem> ToEnable, List<PluginItem> ToDisable, List<string> Missing, List<string> NotInProfile, int AlreadyCorrect)
{
    public bool HasChanges => ToEnable.Count > 0 || ToDisable.Count > 0;
}

public static class PluginProfiles
{
    public const int MaxNameLength = 60;

    /// <summary>Trimmed name, or null if it is empty or too long.</summary>
    public static string? CleanName(string? name)
    {
        var n = name?.Trim();
        return string.IsNullOrEmpty(n) || n.Length > MaxNameLength ? null : n;
    }

    /// <summary>
    /// Snapshot of the current state. Partly disabled items are left out: they are neither on nor off, so applying the profile does not touch them.
    /// </summary>
    public static PluginProfile Capture(string name, IEnumerable<PluginItem> items, DateTime? now = null)
    {
        var list = items.ToList();
        return new PluginProfile
        {
            Name = name,
            SavedAtUtc = now ?? DateTime.UtcNow,
            Enabled = list.Where(i => i.State == PluginState.Enabled).Select(i => i.Key).OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList(),
            Disabled = list.Where(i => i.State == PluginState.Disabled).Select(i => i.Key).OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList()
        };
    }

    /// <summary>Compares a profile with the current items. Items the profile does not know (added later) are left alone and reported.</summary>
    public static ProfilePlan Plan(PluginProfile profile, IEnumerable<PluginItem> items)
    {
        var on = new HashSet<string>(profile.Enabled, StringComparer.OrdinalIgnoreCase);
        var off = new HashSet<string>(profile.Disabled, StringComparer.OrdinalIgnoreCase);
        var toEnable = new List<PluginItem>();
        var toDisable = new List<PluginItem>();
        var unknown = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int ok = 0;
        foreach (var item in items)
        {
            seen.Add(item.Key);
            if (on.Contains(item.Key)) { if (item.State == PluginState.Enabled) ok++; else toEnable.Add(item); }
            else if (off.Contains(item.Key)) { if (item.State == PluginState.Disabled) ok++; else toDisable.Add(item); }
            else unknown.Add(item.Name);
        }
        var missing = on.Concat(off).Where(k => !seen.Contains(k)).Select(k => k[(k.IndexOf(':') + 1)..]).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        return new ProfilePlan(toEnable, toDisable, missing, unknown, ok);
    }
}

/// <summary>Profiles of all games, stored in ModKit.profiles.json next to the settings (same fallback to %AppData% as the settings).</summary>
public sealed class PluginProfileStore
{
    public const string FileName = "ModKit.profiles.json";
    static readonly JsonSerializerOptions Opts = new() { WriteIndented = true };

    /// <summary>Game folder (full path) -> its profiles.</summary>
    public Dictionary<string, List<PluginProfile>> Games { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public static string DefaultPath => Path.Combine(AppContext.BaseDirectory, FileName);
    static string FallbackPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BepInExUnityModKit", FileName);

    static string Key(string game) => Path.GetFullPath(game).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    public IReadOnlyList<PluginProfile> Get(string game) =>
        Games.TryGetValue(Key(game), out var l) ? l.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList() : new List<PluginProfile>();

    /// <summary>Adds the profile or replaces the one with the same name (case-insensitive).</summary>
    public void Upsert(string game, PluginProfile profile)
    {
        var k = Key(game);
        if (!Games.TryGetValue(k, out var list)) Games[k] = list = new List<PluginProfile>();
        list.RemoveAll(p => string.Equals(p.Name, profile.Name, StringComparison.OrdinalIgnoreCase));
        list.Add(profile);
    }

    public bool Remove(string game, string name)
    {
        var k = Key(game);
        if (!Games.TryGetValue(k, out var list)) return false;
        bool removed = list.RemoveAll(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) > 0;
        if (list.Count == 0) Games.Remove(k);
        return removed;
    }

    public static PluginProfileStore Load(string? path = null)
    {
        foreach (var p in path != null ? new[] { path } : new[] { DefaultPath, FallbackPath })
        {
            try
            {
                if (!File.Exists(p)) continue;
                var loaded = JsonSerializer.Deserialize<PluginProfileStore>(File.ReadAllText(p)) ?? new();
                // The JSON reader builds a default dictionary; put the case-insensitive comparer back.
                return new PluginProfileStore { Games = new Dictionary<string, List<PluginProfile>>(loaded.Games ?? new(), StringComparer.OrdinalIgnoreCase) };
            }
            catch { /* corrupt file: start fresh */ }
        }
        return new PluginProfileStore();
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
