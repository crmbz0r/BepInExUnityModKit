namespace ModKit.Core.Dumper;

public sealed record PrecheckResult(
    bool Ok, string Message, string GameFolder,
    string? GameAssemblyPath, string? MetadataPath, string? DataFolder, bool LooksLikeMono);

/// <summary>
/// Checks that a folder is a Windows IL2CPP game:
/// GameAssembly.dll in the game folder + &lt;Name&gt;_Data/il2cpp_data/Metadata/global-metadata.dat (all case-insensitive).
/// </summary>
public static class Il2CppPrecheck
{
    public static PrecheckResult Check(string? gameFolder)
    {
        string folder = gameFolder?.Trim() ?? "";
        if (folder.Length == 0 || !Directory.Exists(folder))
            return Fail(folder, "Game folder not found. Select the folder that contains the game's .exe.");

        var gameAssembly = PathCI.Resolve(folder, "GameAssembly.dll");
        string? dataWithMetadata = null, metadata = null;
        bool mono = PathCI.DirectoryExists(folder, "MonoBleedingEdge") || PathCI.DirectoryExists(folder, "Mono");
        foreach (var data in DataFolders(folder))
        {
            if (PathCI.FileExists(data, "Managed", "Assembly-CSharp.dll")) mono = true;
            var md = PathCI.Resolve(data, "il2cpp_data", "Metadata", "global-metadata.dat");
            if (md != null && File.Exists(md) && metadata == null) { metadata = md; dataWithMetadata = data; }
        }

        if (gameAssembly != null && File.Exists(gameAssembly) && metadata != null)
            return new(true, "IL2CPP game detected.", folder, gameAssembly, metadata, dataWithMetadata, false);

        if (gameAssembly == null && mono)
            return Fail(folder, "This is a Mono game. Mono games have no dump.cs: their real assemblies are in <Name>_Data\\Managed "
                              + "and can be opened directly with dnSpy or ILSpy.", mono: true);
        if (gameAssembly == null)
            return Fail(folder, "GameAssembly.dll was not found in the game folder, so this is not an IL2CPP game "
                              + "(or the wrong folder is selected - pick the folder that contains the game's .exe).", mono: mono);
        return new(false, "GameAssembly.dll was found, but <Name>_Data\\il2cpp_data\\Metadata\\global-metadata.dat is missing. "
                        + "The metadata may be renamed, embedded in the binary or encrypted (protected game).",
                   folder, gameAssembly, null, null, mono);
    }

    static PrecheckResult Fail(string folder, string message, bool mono = false) => new(false, message, folder, null, null, null, mono);

    static IEnumerable<string> DataFolders(string folder)
    {
        try
        {
            return Directory.EnumerateDirectories(folder, "*_Data", PathCI.Options)
                .Where(d => Path.GetFileName(d).EndsWith("_Data", StringComparison.OrdinalIgnoreCase))
                .OrderBy(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
    }
}
