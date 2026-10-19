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
            [$"{id}.csproj"] = Csproj(o, id, refs),
            ["Plugin.cs"] = o.Backend == ScriptingBackend.IL2CPP ? PluginIl2Cpp(o, id) : PluginMono(o, id),
            [Path.Combine("Patches", "ExamplePatch.cs")] = ExamplePatch(o, id),
            ["build-and-deploy.ps1"] = BuildScript(o, id),
            [$"{id}.sln"] = Solution(id),
            ["README.md"] = $"# {o.PluginName}\n\nGenerated by BepInEx Unity ModKit for {(o.Backend == ScriptingBackend.IL2CPP ? "BepInEx 6 (IL2CPP)" : "BepInEx 5 (Mono)")}.\n\nBuild: `dotnet build -c Release` or run `./build-and-deploy.ps1`.\n"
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

    public static string Csproj(ScaffoldOptions o, string id, List<ReferenceInfo> refs)
    {
        var tfm = string.IsNullOrWhiteSpace(o.TargetFrameworkOverride) ? DefaultTargetFramework(o.Backend) : o.TargetFrameworkOverride!.Trim();
        var sb = new StringBuilder();
        sb.AppendLine("<Project Sdk=\"Microsoft.NET.Sdk\">");
        sb.AppendLine("  <PropertyGroup>");
        sb.AppendLine($"    <TargetFramework>{tfm}</TargetFramework>");
        sb.AppendLine($"    <AssemblyName>{id}</AssemblyName>");
        sb.AppendLine($"    <RootNamespace>{id}</RootNamespace>");
        sb.AppendLine($"    <Version>{Xml(o.Version)}</Version>");
        sb.AppendLine("    <LangVersion>latest</LangVersion>");
        sb.AppendLine("    <Nullable>disable</Nullable>");
        sb.AppendLine("    <AllowUnsafeBlocks>true</AllowUnsafeBlocks>");
        sb.AppendLine("    <CopyLocalLockFileAssemblies>false</CopyLocalLockFileAssemblies>");
        sb.AppendLine("    <GenerateDocumentationFile>false</GenerateDocumentationFile>");
        sb.AppendLine("    <!-- Path to the game. Override on the command line: dotnet build -p:GameDir=\"D:\\Games\\X\" -->");
        sb.AppendLine($"    <GameDir>{Xml(o.GameFolder.TrimEnd('\\', '/'))}</GameDir>");
        sb.AppendLine($"    <DeployToGame>{(o.PostBuildCopy ? "true" : "false")}</DeployToGame>");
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
        sb.AppendLine("  <!-- Post-build: copy the plugin DLL into BepInEx/plugins/<Name>/ -->");
        sb.AppendLine("  <Target Name=\"DeployToPlugins\" AfterTargets=\"Build\" Condition=\"'$(DeployToGame)' == 'true' And Exists('$(GameDir)\\BepInEx')\">");
        sb.AppendLine("    <MakeDir Directories=\"$(GameDir)\\BepInEx\\plugins\\$(AssemblyName)\" />");
        sb.AppendLine("    <Copy SourceFiles=\"$(TargetPath)\" DestinationFolder=\"$(GameDir)\\BepInEx\\plugins\\$(AssemblyName)\" />");
        sb.AppendLine("    <Message Importance=\"high\" Text=\"Deployed $(TargetFileName) to $(GameDir)\\BepInEx\\plugins\\$(AssemblyName)\" />");
        sb.AppendLine("  </Target>");
        sb.AppendLine("</Project>");
        return sb.ToString();
    }

    static string PluginInfo(ScaffoldOptions o) => $$"""
    /// <summary>Plugin metadata used by the [BepInPlugin] attribute.</summary>
    public static class MyPluginInfo
    {
        public const string PLUGIN_GUID = "{{Esc(o.Guid)}}";
        public const string PLUGIN_NAME = "{{Esc(o.PluginName)}}";
        public const string PLUGIN_VERSION = "{{Esc(o.Version)}}";
        public const string PLUGIN_AUTHOR = "{{Esc(o.Author)}}";
    }
""";

    public static string PluginIl2Cpp(ScaffoldOptions o, string id) => $$"""
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;

namespace {{id}};

{{PluginInfo(o)}}

// BepInEx 6 IL2CPP: plugins derive from BasePlugin and start in Load().
[BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
public class Plugin : BasePlugin
{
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

        _harmony = new Harmony(MyPluginInfo.PLUGIN_GUID);
        if (EnableExamplePatch.Value)
            _harmony.PatchAll(typeof(Patches.ExamplePatch));

        Log.LogInfo($"{MyPluginInfo.PLUGIN_NAME} {MyPluginInfo.PLUGIN_VERSION} loaded.");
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

{{PluginInfo(o)}}

// BepInEx 5 (Mono): plugins derive from BaseUnityPlugin (a MonoBehaviour) and start in Awake().
[BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
public class Plugin : BaseUnityPlugin
{
    internal static ManualLogSource Log;

    // Example config binding -> BepInEx/config/<GUID>.cfg
    internal static ConfigEntry<bool> EnableExamplePatch;
    internal static ConfigEntry<float> ExampleMultiplier;

    private Harmony _harmony;

    private void Awake()
    {
        Log = Logger;

        EnableExamplePatch = Config.Bind("General", "EnableExamplePatch", true,
            "Logs a message when the game quits (demonstrates a Harmony patch).");
        ExampleMultiplier = Config.Bind("General", "ExampleMultiplier", 1.0f,
            new ConfigDescription("Example numeric setting.", new AcceptableValueRange<float>(0.1f, 10f)));

        _harmony = new Harmony(MyPluginInfo.PLUGIN_GUID);
        if (EnableExamplePatch.Value)
            _harmony.PatchAll(typeof(Patches.ExamplePatch));

        Log.LogInfo($"{MyPluginInfo.PLUGIN_NAME} {MyPluginInfo.PLUGIN_VERSION} loaded.");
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

    public static string BuildScript(ScaffoldOptions o, string id) => $$"""
# Build and deploy {{id}} into the game's BepInEx/plugins folder.
# Usage: .\build-and-deploy.ps1 [-Configuration Release] [-GameDir "D:\Games\X"]
param(
    [string]$Configuration = "Release",
    [string]$GameDir = "{{o.GameFolder.Replace("\"", "`\"")}}"
)
$ErrorActionPreference = "Stop"
Set-Location -Path $PSScriptRoot

dotnet build "{{id}}.csproj" `
    --configuration $Configuration `
    -p:GameDir="$GameDir" `
    -p:DeployToGame=false
if ($LASTEXITCODE -ne 0) { throw "Build failed." }

$dll = Get-ChildItem -Path "bin\$Configuration" -Recurse -Filter "{{id}}.dll" |
    Sort-Object LastWriteTime -Descending |
    Select-Object -First 1
$target = Join-Path $GameDir "BepInEx\plugins\{{id}}"
New-Item -ItemType Directory -Force -Path $target | Out-Null
Copy-Item -Path $dll.FullName `
    -Destination $target `
    -Force
Write-Host "Deployed $($dll.Name) to $target" -ForegroundColor Green

""";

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
