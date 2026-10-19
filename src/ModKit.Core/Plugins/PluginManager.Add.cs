using System.IO.Compression;

namespace ModKit.Core.Plugins;

// Adding plugins (.dll, folder, .zip) and finding their config files.
public static partial class PluginManager
{
    static readonly string[] KnownRoots = { "plugins", "patchers", "config" };
    static readonly string[] JunkNames = { "__MACOSX", ".DS_Store", "Thumbs.db", "desktop.ini" };

    /// <summary>
    /// Checks a dropped .dll, plugin folder or .zip and says where its files would go. Throws InvalidDataException for things that are not
    /// plugins. The returned plan may hold an extracted temp folder (zip), so dispose it when done.
    /// </summary>
    public static AddPlan PlanAdd(string game, string source)
    {
        var bep = PathCI.Resolve(game, "BepInEx");
        if (bep == null || !Directory.Exists(bep)) throw new InvalidOperationException("BepInEx is not installed in this game.");
        var plugins = RootDir(game, PluginKind.Plugin) ?? Path.Combine(bep, "plugins");

        var name = Path.GetFileName(source.TrimEnd('\\', '/'));
        if (Directory.Exists(source)) return PlanFolder(game, source, name, plugins);
        if (!File.Exists(source)) throw new FileNotFoundException("Not found: " + source);
        if (EndsWithCI(name, ".dll")) return PlanDll(game, source, name, plugins);
        if (EndsWithCI(name, ".zip")) return PlanZip(game, source, name, bep);
        throw new InvalidDataException($"'{name}' cannot be added. Drop plugin .dll files, plugin folders or .zip archives.");
    }

    static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);

    static IEnumerable<string> DisabledTwins(string dllPath)
    {
        yield return dllPath + DisabledSuffix;
        if (EndsWithCI(dllPath, ".dll")) yield return dllPath[..^2] + "l_";   // x.dl_
    }

    static bool IsJunk(string path) =>
        path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(seg => JunkNames.Contains(seg, StringComparer.OrdinalIgnoreCase));

    static bool IsKnownRoot(string s) => KnownRoots.Contains(s, StringComparer.OrdinalIgnoreCase);

    static AddPlan PlanDll(string game, string source, string name, string plugins)
    {
        var target = Path.Combine(plugins, name);
        if (SamePath(source, target)) throw new InvalidOperationException($"'{name}' is already in BepInEx\\plugins.");
        return new AddPlan
        {
            Source = source, Name = name, Targets = new[] { Rel(game, target) },
            Files = new[] { new AddFile(source, target, File.Exists(target), false) },
            DisabledCopies = DisabledTwins(target).Where(File.Exists).ToList()
        };
    }

    static AddPlan PlanFolder(string game, string source, string name, string plugins)
    {
        var files = Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).Where(f => !IsJunk(f))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        if (!files.Any(f => EndsWithCI(f, ".dll"))) throw new InvalidDataException($"'{name}' contains no .dll files, so it is not a BepInEx plugin.");
        var target = Path.Combine(plugins, name);
        if (SamePath(source, target)) throw new InvalidOperationException($"'{name}' is already in BepInEx\\plugins.");
        var planned = files.Select(f =>
        {
            var t = Path.Combine(target, Path.GetRelativePath(source, f));
            return new AddFile(f, t, File.Exists(t), false);
        }).ToList();
        return new AddPlan
        {
            Source = source, Name = name, Targets = new[] { Rel(game, target) }, Files = planned,
            DisabledCopies = planned.Where(p => EndsWithCI(p.Target, ".dll")).SelectMany(p => DisabledTwins(p.Target)).Where(File.Exists).ToList()
        };
    }

    /// <summary>
    /// Zip layouts understood: a BepInEx\ folder, a plugins\ / patchers\ / config\ folder (relative to BepInEx), a wrapper folder, a single
    /// loose .dll, or loose files (these go into a folder named after the zip or its wrapper folder). BepInEx\core and files outside
    /// BepInEx are refused: that is BepInEx itself, which is installed from the Game Inspector or Game Library.
    /// </summary>
    static AddPlan PlanZip(string game, string zipPath, string zipName, string bep)
    {
        var temp = Path.Combine(Path.GetTempPath(), "ModKit_Plugin_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(temp);   // .NET creates it only when the archive has entries
            try { ZipFile.ExtractToDirectory(zipPath, temp); }
            catch (Exception ex) when (ex is IOException and not FileNotFoundException and not DirectoryNotFoundException)
            {
                // .NET refuses entries that would escape the folder ("../"); corrupt archives end up here too.
                throw new InvalidDataException("The zip is corrupt or contains unsafe paths: " + ex.Message, ex);
            }
            var entries = Directory.EnumerateFiles(temp, "*", SearchOption.AllDirectories).Where(f => !IsJunk(f))
                .Select(f => (Full: f, Segs: Path.GetRelativePath(temp, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)))
                .OrderBy(e => string.Join("/", e.Segs), StringComparer.OrdinalIgnoreCase).ToList();
            if (entries.Count == 0) throw new InvalidDataException("The zip is empty.");

            // Strip wrapper folders ("CoolMod-1.2/...") until a known root, BepInEx or loose files appear.
            int skip = 0;
            string? wrapper = null;
            while (entries.All(e => e.Segs.Length > skip + 1)
                   && entries.Select(e => e.Segs[skip]).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1
                   && !IsKnownRoot(entries[0].Segs[skip]) && !entries[0].Segs[skip].Equals("BepInEx", StringComparison.OrdinalIgnoreCase))
            { wrapper = entries[0].Segs[skip]; skip++; }
            var rel = entries.Select(e => (e.Full, Segs: e.Segs.Skip(skip).ToArray())).ToList();

            var files = new List<AddFile>();
            var targets = new List<string>();
            var root = Path.GetFullPath(bep).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

            // underBep = path below the BepInEx folder, starting with plugins | patchers | config
            void Map(string full, string[] underBep)
            {
                var dest = Path.GetFullPath(Path.Combine(new[] { bep }.Concat(underBep).ToArray()));
                if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"'{string.Join("/", underBep)}' would be written outside BepInEx.");
                bool isConfig = underBep[0].Equals("config", StringComparison.OrdinalIgnoreCase);
                files.Add(new AddFile(full, dest, File.Exists(dest), isConfig));
                // plugins/<item>/... is listed as the item; a config file is listed on its own
                var top = underBep.Length > 2 && !isConfig ? underBep.Take(2) : underBep;
                var t = Rel(game, Path.Combine(new[] { bep }.Concat(top).ToArray()));
                if (!targets.Contains(t, StringComparer.OrdinalIgnoreCase)) targets.Add(t);
            }

            bool hasBep = rel.Any(r => r.Segs[0].Equals("BepInEx", StringComparison.OrdinalIgnoreCase));
            bool allRoots = rel.All(r => r.Segs.Length > 1 && IsKnownRoot(r.Segs[0]));
            if (hasBep)
            {
                foreach (var r in rel)
                {
                    var shown = string.Join("/", r.Segs);
                    if (!r.Segs[0].Equals("BepInEx", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"The zip contains files outside BepInEx ('{shown}'). It looks like a BepInEx package; install BepInEx from the Game Inspector or Game Library.");
                    if (r.Segs.Length < 3 || !IsKnownRoot(r.Segs[1]))
                        throw new InvalidDataException($"The zip contains '{shown}'. Only BepInEx/plugins, patchers and config can be added here; BepInEx itself is installed from the Game Inspector or Game Library.");
                    Map(r.Full, r.Segs.Skip(1).ToArray());
                }
            }
            else if (allRoots)
                foreach (var r in rel) Map(r.Full, r.Segs);
            else if (rel.Count == 1 && rel[0].Segs.Length == 1 && EndsWithCI(rel[0].Segs[0], ".dll"))
                Map(rel[0].Full, new[] { "plugins", rel[0].Segs[0] });
            else
            {
                var folder = SafeFolderName(wrapper ?? Path.GetFileNameWithoutExtension(zipName));
                foreach (var r in rel) Map(r.Full, new[] { "plugins", folder }.Concat(r.Segs).ToArray());
            }

            var configDir = Path.Combine(bep, "config") + Path.DirectorySeparatorChar;
            if (!files.Any(f => EndsWithCI(f.Target, ".dll") && !f.Target.StartsWith(configDir, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("The zip contains no plugin .dll, so it is not a BepInEx plugin.");
            return new AddPlan
            {
                Source = zipPath, Name = zipName, TempDir = temp, Files = files, Targets = targets,
                DisabledCopies = files.Where(f => EndsWithCI(f.Target, ".dll")).SelectMany(f => DisabledTwins(f.Target)).Where(File.Exists).ToList()
            };
        }
        catch
        {
            try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { /* best effort */ }
            throw;
        }
    }

    static string SafeFolderName(string s)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(s.Where(c => !invalid.Contains(c)).ToArray()).Trim().TrimEnd('.');
        return clean.Length == 0 ? "Plugin" : clean;
    }

    /// <summary>
    /// Copies the planned files (BepInEx\plugins and friends are created if missing). Existing files are replaced only with
    /// <paramref name="overwrite"/>; config files that already exist are never replaced. Returns the number of files copied.
    /// </summary>
    public static int Add(AddPlan plan, bool overwrite)
    {
        if (plan.WillReplace && !overwrite) throw new IOException($"'{plan.Name}' would replace existing files.");
        int copied = 0;
        foreach (var f in plan.Files)
        {
            if (f.KeepExisting && File.Exists(f.Target)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(f.Target)!);
            File.Copy(f.Source, f.Target, true);
            copied++;
        }
        // A disabled copy next to the new enabled one would be a confusing duplicate, so the pair collapses into one.
        foreach (var twin in plan.DisabledCopies) if (File.Exists(twin)) File.Delete(twin);
        return copied;
    }

    // ======================= config =======================

    /// <summary>BepInEx writes a plugin's settings to BepInEx\config\&lt;plugin GUID&gt;.cfg once the plugin has run. Returns the ones that exist.</summary>
    public static List<string> FindConfigFiles(string game, PluginItem item)
    {
        var dir = PathCI.Resolve(game, "BepInEx", "config");
        var found = new List<string>();
        if (dir == null || !Directory.Exists(dir)) return found;
        foreach (var guid in item.BepInPlugins.Select(p => p.Guid).Where(g => g.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
            if (PathCI.Resolve(dir, guid + ".cfg") is { } f && File.Exists(f)) found.Add(f);
        return found;
    }
}
