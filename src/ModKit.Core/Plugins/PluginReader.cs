using Mono.Cecil;

namespace ModKit.Core.Plugins;

/// <summary>Reads [BepInPlugin(guid, name, version)] from managed DLLs with Mono.Cecil (the game's runtime never loads them).</summary>
public static class PluginReader
{
    const string AttributeName = "BepInEx.BepInPlugin";

    /// <summary>Readable = a managed assembly. Plugins = every [BepInPlugin] found (usually one).</summary>
    public static (bool Readable, List<BepInPluginInfo> Plugins) Read(string path)
    {
        var found = new List<BepInPluginInfo>();
        try
        {
            // InMemory: the file is not kept open, so it can be renamed or deleted right after the read.
            using var module = ModuleDefinition.ReadModule(path, new ReaderParameters { InMemory = true, ReadingMode = ReadingMode.Deferred });
            foreach (var type in module.GetTypes())
            {
                if (!type.HasCustomAttributes) continue;
                var attr = type.CustomAttributes.FirstOrDefault(a => a.AttributeType.FullName == AttributeName);
                if (attr == null || attr.ConstructorArguments.Count < 3) continue;
                string Arg(int i) => attr.ConstructorArguments[i].Value?.ToString() ?? "";
                found.Add(new BepInPluginInfo(Arg(0), Arg(1), Arg(2)));
            }
            return (true, found);
        }
        catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            return (false, found);   // native DLL, truncated file, ...
        }
    }
}
