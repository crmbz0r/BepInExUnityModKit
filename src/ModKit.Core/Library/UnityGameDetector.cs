namespace ModKit.Core.Library;

public static class UnityGameDetector
{
    /// <summary>
    /// True if the folder is a Unity game. Delegates to the shared UnityFolderDetector
    /// (same logic as the Game Inspector). Never throws.
    /// </summary>
    public static bool IsUnityGame(string folder) => UnityFolderDetector.Check(folder).IsUnity;

    /// <summary>
    /// Launch target of a Unity game: the exe matching the *_Data folder name, otherwise the first exe.
    /// Null if the folder is not a Unity game or contains no exe.
    /// </summary>
    public static string? FindMainExe(string folder) => UnityFolderDetector.Check(folder) is { IsUnity: true } c ? c.ExePath : null;

    /// <summary>Counts plugin DLLs in BepInEx/plugins (recursive).</summary>
    public static int CountPlugins(string gameFolder)
    {
        var dir = Path.Combine(gameFolder, "BepInEx", "plugins");
        try { return Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*.dll", SearchOption.AllDirectories).Count() : 0; }
        catch { return 0; }
    }
}
