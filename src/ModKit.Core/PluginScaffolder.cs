using System.Text;
using System.Text.RegularExpressions;

namespace ModKit.Core;

public sealed record ReferenceInfo(string Name, string RelativePath, bool Required, bool Found)
{
    public string Status => Found ? "found" : (Required ? "MISSING (required)" : "missing (optional)");
}

/// <summary>One DLL offered in the Plugin Creator's reference list.</summary>
public sealed record ReferenceCandidate(string Name, string RelativePath, string Group, bool Found, bool Required, bool IsDefault, bool IsFramework)
{
    public ReferenceInfo ToInfo() => new(Name, RelativePath, Required, Found);
}

public sealed class ScaffoldOptions
{
    public string GameFolder { get; set; } = "";
    public string OutputFolder { get; set; } = "";
    public string PluginName { get; set; } = "MyPlugin";
    public string Guid { get; set; } = "com.author.myplugin";
    public string Version { get; set; } = "1.0.0";
    public string Author { get; set; } = "Author";
    public ScriptingBackend Backend { get; set; } = ScriptingBackend.IL2CPP;
    public bool PostBuildCopy { get; set; } = true;
    /// <summary>IL2CPP only: also reference every DLL in BepInEx/interop via wildcard.</summary>
    public bool ReferenceAllInterop { get; set; } = true;
    /// <summary>Optional override, e.g. net35 for very old Mono games.</summary>
    public string? TargetFrameworkOverride { get; set; }
    /// <summary>References to write into the .csproj. Null = the default set from <see cref="PluginScaffolder.ScanReferences"/>.</summary>
    public List<ReferenceInfo>? References { get; set; }
}

/// <summary>Generates a ready-to-build BepInEx plugin project.</summary>
public static partial class PluginScaffolder
{
    // BepInEx 6 IL2CPP core runs on .NET 6 -> plugins target net6.0.
    // BepInEx 5 runs inside the game's Mono runtime -> .NET Framework (net472 works for Unity 2018+).
    public static string DefaultTargetFramework(ScriptingBackend b) => b == ScriptingBackend.IL2CPP ? "net6.0" : "net472";

    public static string SuggestGuid(string author, string name)
    {
        static string Clean(string s) => Regex.Replace(s.ToLowerInvariant(), @"[^a-z0-9]+", "");
        var a = Clean(author); var n = Clean(name);
        return $"com.{(a.Length > 0 ? a : "author")}.{(n.Length > 0 ? n : "plugin")}";
    }

    public static string SafeIdentifier(string name)
    {
        var s = Regex.Replace(name, @"[^A-Za-z0-9_]", "");
        if (s.Length == 0) s = "MyPlugin";
        if (char.IsDigit(s[0])) s = "_" + s;
        return s;
    }

    /// <summary>Lists required/optional references and whether they exist in the game folder.</summary>
    public static List<ReferenceInfo> ScanReferences(string gameFolder, ScriptingBackend backend)
    {
        var list = new List<(string name, string rel, bool req)>();
        if (backend == ScriptingBackend.IL2CPP)
        {
            list.Add(("BepInEx.Core", @"BepInEx\core\BepInEx.Core.dll", true));
            list.Add(("BepInEx.Unity.IL2CPP", @"BepInEx\core\BepInEx.Unity.IL2CPP.dll", true));
            list.Add(("0Harmony", @"BepInEx\core\0Harmony.dll", true));
            list.Add(("Il2CppInterop.Runtime", @"BepInEx\core\Il2CppInterop.Runtime.dll", true));
            list.Add(("Il2Cppmscorlib", @"BepInEx\interop\Il2Cppmscorlib.dll", true));
            list.Add(("UnityEngine.CoreModule", @"BepInEx\interop\UnityEngine.CoreModule.dll", true));
            list.Add(("Assembly-CSharp", @"BepInEx\interop\Assembly-CSharp.dll", false));
            list.Add(("UnityEngine", @"BepInEx\interop\UnityEngine.dll", false));
        }
        else
        {
            var data = GameInspector.FindDataFolder(gameFolder);
            var managed = data != null ? Path.Combine(Path.GetFileName(data), "Managed") : @"<Game>_Data\Managed";
            list.Add(("BepInEx", @"BepInEx\core\BepInEx.dll", true));
            list.Add(("0Harmony", @"BepInEx\core\0Harmony.dll", true));
            list.Add(("UnityEngine", managed + @"\UnityEngine.dll", true));
            list.Add(("UnityEngine.CoreModule", managed + @"\UnityEngine.CoreModule.dll", false)); // Unity 2017.2+
            list.Add(("Assembly-CSharp", managed + @"\Assembly-CSharp.dll", false));
        }
        return list.Select(x => new ReferenceInfo(x.name, x.rel, x.req,
            File.Exists(Path.Combine(gameFolder, x.rel.Replace('\\', Path.DirectorySeparatorChar))))).ToList();
    }

    public const string GroupCore = "BepInEx\\core";
    public const string GroupInterop = "BepInEx\\interop";
    public const string GroupManaged = "Managed";
    public const string GroupPlugins = "BepInEx\\plugins";

    /// <summary>
    /// Every DLL a plugin could reference: the defaults from <see cref="ScanReferences"/> (also when missing) plus all DLLs in
    /// BepInEx\core, BepInEx\plugins (recursive) and BepInEx\interop (IL2CPP) or &lt;Game&gt;_Data\Managed (Mono).
    /// Defaults come first, then by group and name.
    /// </summary>
    public static List<ReferenceCandidate> ListAvailableReferences(string gameFolder, ScriptingBackend backend)
    {
        var result = new List<ReferenceCandidate>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in ScanReferences(gameFolder, backend))
        {
            seen.Add(d.RelativePath.Replace('/', '\\'));   // Path.Combine may mix separators off Windows
            result.Add(new ReferenceCandidate(d.Name, d.RelativePath, GroupOf(d.RelativePath, backend), d.Found, d.Required, true, false));
        }

        var folders = new List<(string? Dir, string Group, bool Recursive)>
        {
            (PathCI.Resolve(gameFolder, "BepInEx", "core"), GroupCore, false),
            (PathCI.Resolve(gameFolder, "BepInEx", "plugins"), GroupPlugins, true),
        };
        if (backend == ScriptingBackend.IL2CPP)
            folders.Insert(1, (PathCI.Resolve(gameFolder, "BepInEx", "interop"), GroupInterop, false));
        else if (GameInspector.FindDataFolder(gameFolder) is { } data)
            folders.Insert(1, (PathCI.Resolve(data, "Managed"), GroupManaged, false));

        var extra = new List<ReferenceCandidate>();
        foreach (var (dir, group, recursive) in folders)
        {
            if (dir == null || !Directory.Exists(dir)) continue;
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(dir, "*.dll", recursive ? PathCI.RecursiveOptions : PathCI.Options).ToList(); }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }
            foreach (var f in files)
            {
                var rel = Path.GetRelativePath(gameFolder, f).Replace('/', '\\');
                if (!seen.Add(rel)) continue;
                var name = Path.GetFileNameWithoutExtension(f);
                extra.Add(new ReferenceCandidate(name, rel, group, true, false, false, group == GroupManaged && IsFrameworkAssembly(name)));
            }
        }
        result.AddRange(extra.OrderBy(c => folders.FindIndex(x => x.Group == c.Group))
                             .ThenBy(c => c.RelativePath, StringComparer.OrdinalIgnoreCase));
        return result;
    }

    static string GroupOf(string rel, ScriptingBackend backend) =>
        rel.StartsWith(@"BepInEx\core", StringComparison.OrdinalIgnoreCase) ? GroupCore
        : rel.StartsWith(@"BepInEx\interop", StringComparison.OrdinalIgnoreCase) ? GroupInterop
        : rel.StartsWith(@"BepInEx\plugins", StringComparison.OrdinalIgnoreCase) ? GroupPlugins
        : GroupManaged;

    /// <summary>
    /// .NET/Mono class libraries shipped in Managed (mscorlib, System.*, netstandard, Microsoft.*, Mono.*).
    /// The .NET Framework reference assemblies already provide them; referencing the game's copies usually causes conflicts.
    /// </summary>
    public static bool IsFrameworkAssembly(string name) =>
        name.Equals("mscorlib", StringComparison.OrdinalIgnoreCase)
        || name.Equals("netstandard", StringComparison.OrdinalIgnoreCase)
        || name.Equals("System", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("System.", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("Mono.", StringComparison.OrdinalIgnoreCase);

    /// <summary>Writes all project files and returns the list of created file paths.</summary>
    public static List<string> Generate(ScaffoldOptions o)
    {
        var id = SafeIdentifier(o.PluginName);
        var dir = Path.Combine(o.OutputFolder, id);
        Directory.CreateDirectory(dir);
        Directory.CreateDirectory(Path.Combine(dir, "Patches"));
        var refs = o.References ?? ScanReferences(o.GameFolder, o.Backend);
        var files = new Dictionary<string, string>
        {
            ["project.txt"] = ProjectTxt(o, id),
            [$"{id}.csproj"] = Csproj(o, id, refs),
            ["Plugin.cs"] = o.Backend == ScriptingBackend.IL2CPP ? PluginIl2Cpp(o, id) : PluginMono(o, id),
            [Path.Combine("Patches", "ExamplePatch.cs")] = ExamplePatch(o, id),
            ["build-and-deploy.ps1"] = BuildScript(),
            [".gitignore"] = "bin/\nobj/\ndist/\n.vs/\nPluginInfo.g.cs\n",
            [$"{id}.sln"] = Solution(id),
            ["README.md"] = Readme(o, id)
        };
        var created = new List<string>();
        foreach (var (rel, content) in files)
        {
            var p = Path.Combine(dir, rel);
            File.WriteAllText(p, content, new UTF8Encoding(false));
            created.Add(p);
        }
        return created;
    }

    static string Esc(string s) => s.Replace("\"", "\\\"");
    static string Xml(string s) => System.Security.SecurityElement.Escape(s) ?? s;

    /// <summary>
    /// A file from src/ModKit.Core/Templates (embedded resource). The templates are copied 1:1 from a working plugin
    /// project, so the generic build setup has a single source of truth.
    /// </summary>
    public static string Template(string fileName)
    {
        using var stream = typeof(PluginScaffolder).Assembly.GetManifestResourceStream("ModKit.Templates." + fileName)
            ?? throw new InvalidOperationException($"Embedded template '{fileName}' not found.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>project.txt: plugin name, version, game folder (one per line). The csproj reads its settings from it.</summary>
    public static string ProjectTxt(ScaffoldOptions o, string id) =>
        $"{id}\n{o.Version.Trim()}\n{o.GameFolder.Trim().TrimEnd('\\', '/')}\n";

    /// <summary>
    /// The project file: a per-plugin part (framework, references) followed by the generic build setup
    /// (Templates/BuildSetup.csproj.xml), which takes name, version and game folder from project.txt.
    /// </summary>
    public static string Csproj(ScaffoldOptions o, string id, List<ReferenceInfo> refs)
    {
        var tfm = string.IsNullOrWhiteSpace(o.TargetFrameworkOverride) ? DefaultTargetFramework(o.Backend) : o.TargetFrameworkOverride!.Trim();
        var sb = new StringBuilder();
        sb.AppendLine("<Project Sdk=\"Microsoft.NET.Sdk\">");
        sb.AppendLine();
        sb.AppendLine("  <!-- ===================== THIS PLUGIN =====================");
        sb.AppendLine("       Name, version and game folder come from project.txt (see the generic part below).");
        sb.AppendLine("       Here only add references the plugin needs. -->");
        sb.AppendLine();
        sb.AppendLine("  <PropertyGroup>");
        sb.AppendLine($"    <TargetFramework>{tfm}</TargetFramework>");
        sb.AppendLine("    <LangVersion>latest</LangVersion>");
        sb.AppendLine("    <Nullable>disable</Nullable>");
        sb.AppendLine("    <AllowUnsafeBlocks>true</AllowUnsafeBlocks>");
        sb.AppendLine("    <CopyLocalLockFileAssemblies>false</CopyLocalLockFileAssemblies>");
        sb.AppendLine("    <GenerateDocumentationFile>false</GenerateDocumentationFile>");
        if (!o.PostBuildCopy)
            sb.AppendLine("    <DeployToGame>false</DeployToGame>");
        sb.AppendLine("  </PropertyGroup>");
        sb.AppendLine();
        sb.AppendLine("  <!-- References are taken from the game folder and are NOT copied to the output (Private=false). -->");
        sb.AppendLine("  <ItemGroup>");
        var emitted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in refs)
        {
            if (!emitted.Add(r.Name))
            {
                // MSBuild would resolve only one of two references with the same assembly name
                sb.AppendLine($"    <!-- skipped duplicate assembly name {Xml(r.Name)}: $(GameDir)\\{Xml(r.RelativePath)} -->");
                continue;
            }
            var line = $"<Reference Include=\"{r.Name}\"><HintPath>$(GameDir)\\{r.RelativePath}</HintPath><Private>false</Private></Reference>";
            // Missing optional references are commented out to avoid build warnings.
            sb.AppendLine(!r.Found && !r.Required ? $"    <!-- missing (optional): {line} -->" : $"    {line}{(r.Found ? "" : "  <!-- MISSING: launch the game once with BepInEx -->")}");
        }
        sb.AppendLine("  </ItemGroup>");
        if (o.Backend == ScriptingBackend.IL2CPP)
        {
            if (o.ReferenceAllInterop)
            {
                sb.AppendLine("  <!-- All interop assemblies generated by BepInEx on first launch (excluding ones referenced above). -->");
                sb.AppendLine("  <ItemGroup>");
                var explicitNames = string.Join(";", refs.Where(r => r.RelativePath.StartsWith(@"BepInEx\interop")).Select(r => $"$(GameDir)\\{r.RelativePath}"));
                sb.AppendLine($"    <Reference Include=\"$(GameDir)\\BepInEx\\interop\\*.dll\" Exclude=\"{explicitNames}\"><Private>false</Private></Reference>");
                sb.AppendLine("  </ItemGroup>");
            }
        }
        else
        {
            sb.AppendLine("  <ItemGroup>");
            sb.AppendLine("    <!-- Lets you build .NET Framework targets without installing the targeting pack. -->");
            sb.AppendLine("    <PackageReference Include=\"Microsoft.NETFramework.ReferenceAssemblies\" Version=\"1.0.3\" PrivateAssets=\"all\" />");
            sb.AppendLine("  </ItemGroup>");
        }
        sb.AppendLine();
        sb.Append(Template("BuildSetup.csproj.xml").Replace("\r\n", "\n").TrimEnd('\n').Replace("\n", Environment.NewLine));
        sb.AppendLine();
        sb.AppendLine("</Project>");
        return sb.ToString();
    }

    /// <summary>GUID and author; name and version come from project.txt via the generated PluginInfo class.</summary>
    static string PluginIds(ScaffoldOptions o) => $$"""
    // Name and version come from project.txt: the build generates PluginInfo.g.cs (PluginInfo.Name / PluginInfo.Version).
    public const string PluginGuid = "{{Esc(o.Guid)}}";
    public const string PluginAuthor = "{{Esc(o.Author)}}";
""";

    static string Readme(ScaffoldOptions o, string id) => $"""
# {o.PluginName}

Generated by BepInEx Unity ModKit for {(o.Backend == ScriptingBackend.IL2CPP ? "BepInEx 6 (IL2CPP)" : "BepInEx 5 (Mono)")}.

## Settings

`project.txt` holds everything per project, one entry per line:

1. plugin name: assembly name, namespace, DLL name and the `BepInEx\plugins\<name>` folder
2. version
3. game folder (the one with the game .exe and BepInEx). Optional: leave it empty to use the nearest `gamepath.txt` in a parent folder.

The build generates `PluginInfo.g.cs` from it, so name and version are never repeated in code.
The `.csproj` only needs editing to add references; its generic part and `build-and-deploy.ps1` can be copied unchanged to other plugin projects.

## Build

- `./build-and-deploy.ps1` builds, checks that the game is not running, copies the DLL to `BepInEx\plugins\{id}\` and verifies the copy.
  `-Publish` also creates a release zip in `dist\`, `-NoDeploy` only builds.
- `dotnet build -c Release` builds and copies the DLL too (skip the copy with `-p:DeployToGame=false`).
""";

    public static string PluginIl2Cpp(ScaffoldOptions o, string id) => $$"""
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;

namespace {{id}};

// BepInEx 6 IL2CPP: plugins derive from BasePlugin and start in Load().
[BepInPlugin(PluginGuid, PluginInfo.Name, PluginInfo.Version)]
public class Plugin : BasePlugin
{
{{PluginIds(o)}}

    internal static new ManualLogSource Log;

    // Example config binding -> BepInEx/config/<GUID>.cfg
    internal static ConfigEntry<bool> EnableExamplePatch;
    internal static ConfigEntry<float> ExampleMultiplier;

    private Harmony _harmony;

    public override void Load()
    {
        Log = base.Log;

        EnableExamplePatch = Config.Bind("General", "EnableExamplePatch", true,
            "Logs a message when the game quits (demonstrates a Harmony patch).");
        ExampleMultiplier = Config.Bind("General", "ExampleMultiplier", 1.0f,
            new ConfigDescription("Example numeric setting.", new AcceptableValueRange<float>(0.1f, 10f)));

        _harmony = new Harmony(PluginGuid);
        if (EnableExamplePatch.Value)
            _harmony.PatchAll(typeof(Patches.ExamplePatch));

        Log.LogInfo($"{PluginInfo.Name} {PluginInfo.Version} loaded.");
    }

    public override bool Unload()
    {
        _harmony?.UnpatchSelf();
        return true;
    }
}

""";

    public static string PluginMono(ScaffoldOptions o, string id) => $$"""
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;

namespace {{id}};

// BepInEx 5 (Mono): plugins derive from BaseUnityPlugin (a MonoBehaviour) and start in Awake().
[BepInPlugin(PluginGuid, PluginInfo.Name, PluginInfo.Version)]
public class Plugin : BaseUnityPlugin
{
{{PluginIds(o)}}

    internal static ManualLogSource Log;

    // Example config binding -> BepInEx/config/<GUID>.cfg
    internal static ConfigEntry<bool> EnableExamplePatch;
    internal static ConfigEntry<float> ExampleMultiplier;

    private Harmony _harmony;

    private void Awake()
    {
        // Some games destroy the BepInEx manager object, which stops every plugin on it.
        // Same effect as HideManagerGameObject=true in BepInEx.cfg, without users having to change it.
        gameObject.hideFlags = UnityEngine.HideFlags.HideAndDontSave;

        Log = Logger;

        EnableExamplePatch = Config.Bind("General", "EnableExamplePatch", true,
            "Logs a message when the game quits (demonstrates a Harmony patch).");
        ExampleMultiplier = Config.Bind("General", "ExampleMultiplier", 1.0f,
            new ConfigDescription("Example numeric setting.", new AcceptableValueRange<float>(0.1f, 10f)));

        _harmony = new Harmony(PluginGuid);
        if (EnableExamplePatch.Value)
            _harmony.PatchAll(typeof(Patches.ExamplePatch));

        Log.LogInfo($"{PluginInfo.Name} {PluginInfo.Version} loaded.");
    }

    private void OnDestroy() => _harmony?.UnpatchSelf();
}

""";

    public static string ExamplePatch(ScaffoldOptions o, string id) => $$"""
using HarmonyLib;

namespace {{id}}.Patches;

// Example Harmony patch. Replace the target with a game method
// (use the dump.cs browser in ModKit to generate stubs).
[HarmonyPatch(typeof(UnityEngine.Application), nameof(UnityEngine.Application.Quit), new System.Type[0])]
internal static class ExamplePatch
{
    // Prefix runs before the original. Return false to skip it.
    [HarmonyPrefix]
    private static bool Prefix()
    {
        Plugin.Log.LogInfo("Application.Quit() was called.");
        return true;
    }
}

""";

    /// <summary>The generic build-and-deploy.ps1 (Templates); it reads everything it needs from the project.</summary>
    public static string BuildScript() => Template("build-and-deploy.ps1");

    static string Solution(string id)
    {
        var projGuid = System.Guid.NewGuid().ToString("B").ToUpperInvariant();
        return $$"""

Microsoft Visual Studio Solution File, Format Version 12.00
# Visual Studio Version 17
VisualStudioVersion = 17.0.31903.59
MinimumVisualStudioVersion = 10.0.40219.1
Project("{9A19103F-16F7-4668-BE54-9A1E7A4F7556}") = "{{id}}", "{{id}}.csproj", "{{projGuid}}"
EndProject
Global
	GlobalSection(SolutionConfigurationPlatforms) = preSolution
		Debug|Any CPU = Debug|Any CPU
		Release|Any CPU = Release|Any CPU
	EndGlobalSection
	GlobalSection(ProjectConfigurationPlatforms) = postSolution
		{{projGuid}}.Debug|Any CPU.ActiveCfg = Debug|Any CPU
		{{projGuid}}.Debug|Any CPU.Build.0 = Debug|Any CPU
		{{projGuid}}.Release|Any CPU.ActiveCfg = Release|Any CPU
		{{projGuid}}.Release|Any CPU.Build.0 = Release|Any CPU
	EndGlobalSection
EndGlobal

""";
    }
}
