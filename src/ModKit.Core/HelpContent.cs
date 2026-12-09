using System.Text.RegularExpressions;

namespace ModKit.Core;

public enum HelpLineKind { Text, Bullet, Step, Note }

/// <summary>One rendered line of help text: a paragraph, "- bullet", "1. step" or a "Tip:"/"Note:" box.</summary>
public sealed record HelpLine(HelpLineKind Kind, string Marker, string Text)
{
    static readonly Regex StepRegex = new(@"^(\d+)\.\s+(.*)$", RegexOptions.Compiled | RegexOptions.Singleline);

    public static HelpLine Parse(string raw)
    {
        if (raw.StartsWith("- ")) return new(HelpLineKind.Bullet, "•", raw[2..]);
        var step = StepRegex.Match(raw);
        if (step.Success) return new(HelpLineKind.Step, step.Groups[1].Value + ".", step.Groups[2].Value);
        if (raw.StartsWith("Tip: ")) return new(HelpLineKind.Note, "Tip", raw[5..]);
        if (raw.StartsWith("Note: ")) return new(HelpLineKind.Note, "Note", raw[6..]);
        return new(HelpLineKind.Text, "", raw);
    }
}

public sealed record HelpSection(string Heading, IReadOnlyList<HelpLine> Lines)
{
    public HelpSection(string heading, params string[] lines) : this(heading, lines.Select(HelpLine.Parse).ToList()) { }
}

public sealed record HelpTopic(string Title, string Summary, IReadOnlyList<HelpSection> Sections);

/// <summary>
/// The text of the Help window: an overview, one topic per main tab (same order as the tabs), and a troubleshooting topic.
/// Kept in Core so tests can make sure every tab has a topic. Keep it in sync when a tab's buttons change.
/// </summary>
public static class HelpContent
{
    public const int OverviewIndex = 0;
    /// <summary>Topics 1..5 are the five tabs in tab order.</summary>
    public const int FirstTabTopic = 1;
    public const int TabCount = 5;

    /// <summary>Help topic that explains the given main tab (0 = Game Inspector ... 4 = Plugin Management); anything else shows the overview.</summary>
    public static int TopicForTab(int tabIndex) => tabIndex is >= 0 and < TabCount ? FirstTabTopic + tabIndex : OverviewIndex;

    public static IReadOnlyList<HelpTopic> Topics { get; } = Build();

    static List<HelpTopic> Build() => new()
    {
        new("Overview",
            "ModKit helps you mod Unity games with BepInEx: install the mod loader, add and manage plugins and, if you write your own plugins, look inside the game's code and create a plugin project.",
            new List<HelpSection>
            {
                new("A few words first",
                    "- BepInEx is the mod loader. It is installed into the game's folder and loads plugins every time the game starts.",
                    "- A plugin is a .dll file in the game's BepInEx\\plugins folder. Plugins are made by other people (or by you).",
                    "- Unity games come in two kinds, called backends: Mono (ordinary .NET code, uses BepInEx 5) and IL2CPP (compiled to native code, uses BepInEx 6). ModKit detects which one a game uses and picks the right BepInEx for you."),
                new("I just want to use mods",
                    "1. Open the Game Library tab and press \"Scan for games\".",
                    "2. Select your game and press \"Install / update BepInEx\" (the Game Inspector tab can do the same for a single game).",
                    "3. Start the game once and close it again. BepInEx creates its files on the first start. IL2CPP games need extra time and an internet connection for this first start (see Troubleshooting).",
                    "4. Open the Plugin Management tab, select the game and drag the plugin's .dll or .zip file into the list.",
                    "5. Start the game. If a plugin does not show up, read BepInEx\\LogOutput.log in the game folder (the Game Inspector has a button for it).",
                    "Tip: UnityExplorer and UniTweak can be installed with one click from the Game Inspector tab. They are handy in-game tools for looking at and changing values."),
                new("I want to write my own plugins",
                    "1. dump.cs Browser: generate a dump.cs for the game and search it for the class or method you want to change. The browser copies ready-made Harmony code for it.",
                    "2. Plugin Creator: generate a plugin project for the game (.csproj, Plugin.cs, build script) and paste the code in.",
                    "3. Build the project. The generated build-and-deploy.ps1 copies the finished .dll into the game's BepInEx\\plugins folder."),
                new("The tabs at a glance",
                    "- Game Inspector: look at one game, install or remove BepInEx, UnityExplorer and UniTweak.",
                    "- dump.cs Browser: explore a game's classes, methods and fields and copy code snippets.",
                    "- Plugin Creator: create a ready-to-build plugin project.",
                    "- Game Library: all Unity games on this PC with their BepInEx status.",
                    "- Plugin Management: add, disable, enable and delete the plugins of a game.",
                    "- The ? button (or F1) opens this help on the page of the tab you are in. The cogwheel next to it opens the Options."),
                new("Safety",
                    "- ModKit asks before it downloads anything or writes into a game folder, and shows the file list first.",
                    "- Uninstall removes only the files ModKit itself installed and restores files it replaced. A BepInEx you installed by hand cannot be uninstalled by ModKit.",
                    "- Deleting a plugin in Plugin Management moves it to the Recycle Bin.",
                    "- Before updating BepInEx, ModKit can back up the game's BepInEx and plugins to a zip (Game Library: Back up... and Restore...).",
                    "- Dumps and downloaded tools are stored next to the ModKit exe, never in the game folder."),
            }),

        new("Game Inspector",
            "Looks at one game folder, tells you what it is and whether BepInEx fits, and installs or removes BepInEx, UnityExplorer and UniTweak.",
            new List<HelpSection>
            {
                new("What it shows",
                    "- Backend: Mono or IL2CPP.",
                    "- Unity version and architecture (x86 = 32-bit, x64 = 64-bit).",
                    "- BepInEx: whether it is installed and which version."),
                new("Install BepInEx",
                    "1. Drop the game's folder (or its .exe) anywhere on this tab, or press Browse...",
                    "2. Press Inspect. The Detected box fills in.",
                    "3. Press \"Download & install\". ModKit picks the matching BepInEx (Mono: the stable 5.4.x release, IL2CPP: the newest BepInEx 6 build), shows what it will copy and asks you to confirm.",
                    "4. Start the game once and close it. BepInEx finishes setting itself up on that first start.",
                    "Tip: \"Use local zip...\" installs a BepInEx zip you already downloaded (offline). The install also creates the empty BepInEx\\config, patchers and plugins folders so you can add plugins right away."),
                new("Uninstall BepInEx",
                    "\"Uninstall BepInEx\" removes exactly the files ModKit installed and restores anything it replaced. Your plugins and configs stay where they are. It only works for installs made by ModKit."),
                new("Next steps buttons",
                    "These open the game folder, BepInEx\\plugins, BepInEx\\config and BepInEx\\LogOutput.log. The log is the first place to look when a plugin does not load."),
                new("UnityExplorer",
                    "An in-game tool that shows the game's objects and components and lets you inspect and change them. Press F7 in the game to open it.",
                    "1. \"Check latest release\" asks GitHub for the newest version.",
                    "2. \"Install / update\" downloads the build that fits your BepInEx. The Asset box shows the choice; only change it if you know why.",
                    "3. Start the game (IL2CPP: after its first start). \"Uninstall\" removes only what ModKit installed."),
                new("UniTweak",
                    "An in-game overlay for finding, editing, freezing and saving game values, a bit like Cheat Engine. Press F9 in the game to open it, F10 for pick mode.",
                    "It is installed exactly like UnityExplorer: Check latest release, then Install / update. ModKit chooses the Mono (net472 or net35) or IL2CPP build that matches the game."),
                new("The log",
                    "The box on the right lists everything ModKit did and every file it copied. Clear empties it."),
                new("Warnings you may see",
                    "Note: \"does not match the game backend\" means the installed BepInEx is the wrong kind for this game (for example BepInEx 5 on an IL2CPP game). Install the matching BepInEx first.",
                    "Note: a warning that the recommendation is \"uncertain\" means ModKit could not confirm that the suggested build suits your BepInEx version. You can still install it; check the tool's GitHub page if it does not start."),
            }),

        new("dump.cs Browser",
            "Lets you look inside a game's code: every class, method and field. You only need it if you want to write your own plugins or patches.",
            new List<HelpSection>
            {
                new("What is a dump.cs?",
                    "A dump.cs is a plain text file that lists everything a game's code contains: classes, methods, fields and their types. It is like a table of contents of the game, without the actual code inside the methods.",
                    "You use it to find the name of the thing you want to change (for example the method that deals damage) and to get the exact spelling for your plugin.",
                    "ModKit can create one for you: IL2CPP games are read with the Il2CppDumper tool, Mono games with a reader built into ModKit."),
                new("Step 1 - get a dump.cs",
                    "1. Press \"Generate from game...\" (or right-click a game in the Game Library and choose \"Generate dump.cs\").",
                    "2. A window opens. Pick the game with Browse... (it is already filled in if you came from the Game Library). IL2CPP game: ModKit downloads the Il2CppDumper tool after you confirm (it needs the .NET 8 runtime). Mono game: nothing is downloaded; the window lists the game's DLLs and \"Game only\" is almost always what you want.",
                    "3. Press \"Generate dump.cs\" and wait. When it is done, the dump.cs opens in the browser by itself.",
                    "Tip: you can also open an existing file with \"Open dump.cs...\" or drag it into the window. \"Recent\" lists files you opened before. Generated dumps are saved in the Dumps folder next to the ModKit exe."),
                new("Step 2 - find something",
                    "- The tree on the left groups the types by namespace. Click a class to see its members on the right.",
                    "- Or type a part of a name into the Search box. It is not case sensitive. Use the Classes, Methods and Fields/Props ticks to choose what is searched, and Regex if you want to use a pattern.",
                    "- \"Hide compiler-generated\" hides the noise that the C# compiler creates behind the scenes (names with <>, closures, async helpers). Leave it on unless you are looking for exactly those."),
                new("Step 3 - copy code",
                    "Click a member (a method, field or property) and use the buttons above the member list. The text is copied to the clipboard and shown at the bottom, ready to paste into your plugin.",
                    "- Harmony Prefix: code that runs before the original method. It can change the arguments or skip the original completely.",
                    "- Harmony Postfix: code that runs after the original method. It can read or change the result.",
                    "- Method call / Field/Prop access: the label follows what you selected. It gives you code to call a method or to read and write a field or property.",
                    "- RVA/Offset (IL2CPP) or Type::Member (Mono): the member's address or full name, mainly for advanced tools and notes.",
                    "Tip: double-click a member to copy its Prefix (methods) or its access code (fields). The right-click menu has the same entries."),
                new("An example",
                    "You want a player who cannot take damage. Search \"TakeDamage\" with Methods ticked, select the method, press Harmony Prefix and paste the code into your plugin's Patches folder. A Prefix that returns false skips the original method, so no damage is dealt."),
                new("Good to know",
                    "- The snippets are starting points. Type names come straight from the dump, so IL2CPP code sometimes needs Il2CppSystem.* names, and generic methods are marked with a TODO.",
                    "- Mono dumps have no offsets or RVA lines. \"Open in ILSpy/dnSpy\" (Mono only) opens the selected type's DLL in ILSpy or dnSpy if you have one installed, so you can read the real code.",
                    "- Big games have tens of thousands of types. Loading takes a moment and a large dump uses a lot of memory."),
            }),

        new("Plugin Creator",
            "Creates a ready-to-build plugin project for a game, with the right BepInEx references already set up.",
            new List<HelpSection>
            {
                new("Create a project",
                    "1. Game folder: filled in automatically after you inspected a game, or press Browse...",
                    "2. Plugin name, Version and Author: whatever you like. GUID is a unique id for the plugin; \"Suggest\" builds one from author and name.",
                    "3. Backend: IL2CPP (BepInEx 6) or Mono (BepInEx 5). It is chosen from the game; change it only if detection is wrong.",
                    "4. Output folder: where the project is created.",
                    "5. Press \"Generate project\". The new project appears at the top of My projects, selected, ready to open or build."),
                new("What you get",
                    "- project.txt (line 1 plugin name, line 2 version, line 3 game folder), a .csproj and .sln, Plugin.cs (the entry point that BepInEx starts), Patches\\ExamplePatch.cs and build-and-deploy.ps1.",
                    "- To rename the plugin, bump its version or point it at another game folder, edit project.txt; the csproj and the script need no changes.",
                    "- Run build-and-deploy.ps1 to build the plugin and copy the .dll into the game's BepInEx\\plugins folder. It refuses to deploy while the game is running.",
                    "Note: you need the .NET SDK installed to build the project."),
                new("My projects",
                    "Every project you generate is remembered here, the most recently changed one first, so you can find your mod folders again quickly.",
                    "- Open project folder, Open in Visual Studio, Open in VS Code: open the selected project. Double-click a row to open its folder.",
                    "- \"Build & deploy\" runs the project's build-and-deploy.ps1 in a PowerShell window; \"Build only\" builds without touching the game folder.",
                    "- \"Add existing...\" adds a project folder you made earlier (one with project.txt), or every project inside a folder you pick.",
                    "- \"Remove from list\" only forgets the project; its folder stays on disk. Refresh reads the folders again.",
                    "- Right-click a row for more: edit project.txt, or start a new project for the same game.",
                    "- Status: Built, Changed since build, Not built, or a warning when the project or game folder is missing."),
                new("Options",
                    "- Post-build copy: copies the built .dll into BepInEx\\plugins every time you build.",
                    "- Reference all interop assemblies (IL2CPP): links every generated game DLL instead of just the defaults.",
                    "- Target framework: leave empty for the default. Very old Mono games (Unity 5) may need net35."),
                new("References",
                    "The list at the bottom shows every DLL your plugin can link against. The required ones are ticked and locked, the others are optional. Use the filter box to find one, Defaults to reset the selection and Rescan after the game folder changed.",
                    "Note: for IL2CPP games the interop DLLs only exist after the game was started once with BepInEx 6. Until then they are listed as missing; start the game, then press Rescan."),
            }),

        new("Game Library",
            "A list of all Unity games on this PC and the BepInEx state of each. The quickest way to install or update BepInEx for several games.",
            new List<HelpSection>
            {
                new("Find your games",
                    "1. Press \"Scan for games\". Steam, Epic and GOG are searched automatically (use the ticks to leave one out).",
                    "2. Games installed somewhere else: \"Add folder...\" adds a folder that contains games (searched one level deep). \"Add single game folder...\" adds just one game. Then press Rescan.",
                    "The results are remembered, so the list is there instantly the next time. Search and the Backend buttons filter the list."),
                new("Reading the list",
                    "- Backend, Unity version and architecture come from the same detection as the Game Inspector.",
                    "- BepInEx: Not installed, the installed version, Outdated (a newer BepInEx exists) or Mismatch (the installed BepInEx does not suit this game).",
                    "- Plugins: how many plugin DLLs are in BepInEx\\plugins."),
                new("What you can do",
                    "- Install / update BepInEx for the selected game(s). Select several rows at once to do many in one go; \"Update all outdated\" updates every outdated game. If a game already has BepInEx, ModKit offers to back it up first.",
                    "- Back up... zips BepInEx, plugins, patchers and config of the selected game(s) into the Backups folder next to the ModKit exe (the big generated interop and cache folders and the logs are left out). Restore... unpacks a backup over the game again, so you can roll back a bad update.",
                    "- Uninstall BepInEx (installs made by ModKit only), Refresh detection after you changed something outside ModKit.",
                    "- Open the game folder, the plugins folder or the log, and Launch game.",
                    "- To Inspector (double-click a row) and To Creator send the game to those tabs.",
                    "- Right-click a game for more: Install UnityExplorer and Generate dump.cs.",
                    "- Hide / unhide entry removes games you do not care about from the list; \"Show hidden\" brings them back."),
                new("Good to know",
                    "Note: Mismatch means the wrong kind of BepInEx is installed (for example BepInEx 5 on an IL2CPP game). Installing again from here puts the right one in, but it does not remove old BepInEx files that are in the way; the app tells you when that applies."),
            }),

        new("Plugin Management",
            "Add, disable, enable and delete the plugins of a game without opening Explorer.",
            new List<HelpSection>
            {
                new("How it works",
                    "The left list shows the games where BepInEx is installed and how many plugins each has. It comes from the Game Library, so scan there first. Select a game and its plugins and patchers appear on the right."),
                new("Add a plugin",
                    "Drag the plugin's .dll file, its whole folder or its .zip download onto the list, or press \"Add plugin...\".",
                    "- A zip is looked into first: plugins go to BepInEx\\plugins, patchers to BepInEx\\patchers and config files to BepInEx\\config. A zip that contains BepInEx itself is refused; install BepInEx from the Game Inspector or Game Library.",
                    "- ModKit shows what it will copy and what it would replace, then asks you to confirm. Config files that already exist are never overwritten, and your original files stay where they are."),
                new("Disable and enable",
                    "Select a plugin and press Disable. ModKit renames x.dll to x.dll.disabled. BepInEx only loads .dll files, so the plugin is skipped; nothing is lost. Press Enable to switch it back on. For a plugin folder, every DLL inside is renamed.",
                    "Tip: change plugins while the game is closed. A running game keeps its DLLs locked, and ModKit then tells you which files could not be renamed."),
                new("Delete",
                    "Delete moves the selected plugin to the Recycle Bin after a confirmation, so you can restore it from there."),
                new("Open config",
                    "Select a plugin and press \"Open config\" to edit its settings file (BepInEx\\config\\<plugin id>.cfg) in Notepad.",
                    "Note: BepInEx only creates that file after the game has run with the plugin once. For a new plugin, start the game, close it, then open the config."),
                new("Profiles",
                    "A profile remembers which plugins are on and off for the selected game, so you can switch between setups in one click.",
                    "- \"Save profile...\" stores the current on/off state under a name (an existing name is replaced).",
                    "- Pick a profile in the Profile box and press \"Apply profile\". ModKit shows what will be switched on or off before it does anything. Plugins you added after saving the profile are left as they are.",
                    "- \"Delete profile\" forgets a profile; your plugins are not changed.",
                    "Tip: try profiles such as \"Vanilla\", \"Only UniTweak\" and \"Everything\".",
                    "Profiles only switch plugins on and off (renaming them). They never add or remove plugin files."),
                new("Reading the list",
                    "- Plugin shows the name the plugin gives itself, Version its version.",
                    "- Type: Plugin, Library (a helper DLL other plugins need, do not delete it unless you know it is unused), Patcher (starts very early, before the game's own code) or Unknown.",
                    "- \"Installed by\" shows UnityExplorer or UniTweak for items that ModKit installed.",
                    "- Show in folder and Open plugins folder open Explorer; Refresh reads the folder again."),
            }),

        new("Options",
            "The cogwheel at the right end of the tab row opens the Options.",
            new List<HelpSection>
            {
                new("Appearance",
                    "- Show the animated RGB wave: turns the colourful strip in the title bar on or off.",
                    "- Accent colour: the slider changes the colour of buttons, selections and the tab underline. \"Reset appearance\" puts the original blue back."),
                new("Updates",
                    "\"Check for updates\" asks GitHub whether a newer ModKit release exists and offers to open its page. Nothing is downloaded or installed. If you tick \"Check for updates when ModKit starts\", ModKit does this check on every start; it is off by default, so ModKit does not look for its own updates unless you ask."),
                new("Files",
                    "Opens the data folder (downloaded tools and generated dumps) and the folder that holds ModKit.settings.json."),
            }),

        new("Troubleshooting & FAQ",
            "Common problems and where to look.",
            new List<HelpSection>
            {
                new("The game starts, but mods do not load",
                    "- Start the game once and check BepInEx\\LogOutput.log in the game folder. It lists every plugin BepInEx loaded and any error.",
                    "- Make sure the plugin fits the game: Mono games need BepInEx 5 plugins, IL2CPP games need BepInEx 6 plugins. The Game Library's status column shows a Mismatch.",
                    "- A plugin shown as \"Disabled\" in Plugin Management is switched off; press Enable.",
                    "- Some virus scanners flag BepInEx's start-up file (winhttp.dll in the game folder). If that happens, allow the game folder."),
                new("An IL2CPP game takes very long on its first start",
                    "That is normal. On the first start BepInEx 6 creates the game's interop files (BepInEx\\interop). It needs an internet connection and can take several minutes; wait until the game window appears. UnityExplorer, UniTweak and plugins load after that."),
                new("Generating a dump.cs fails",
                    "- IL2CPP: the Il2CppDumper tool needs the .NET 8 runtime (x64); ModKit shows a hint if it is missing. Some games protect or change their data files, and then no dump is possible.",
                    "- Mono: damaged, protected or obfuscated DLLs are skipped and listed in the dump's header. The dump only fails if no DLL could be read."),
                new("An update or a plugin broke my game",
                    "- If you made a backup (Game Library: Back up..., or the offer when updating), select the game and press \"Restore...\", then pick the zip. ModKit shows how many files it will put back and asks first.",
                    "- Without a backup, use Plugin Management to disable plugins one by one (or switch to a profile) to find the one that causes the problem.",
                    "- A running game keeps its files locked: close it before restoring, disabling or deleting."),
                new("A game is missing from the Game Library",
                    "Games outside the normal Steam, Epic and GOG locations are not found automatically. Add the folder that contains them with \"Add folder...\", or the game itself with \"Add single game folder...\", then Rescan."),
                new("Where does ModKit keep its files?",
                    "- Settings (ModKit.settings.json) and the game list cache (ModKit.library.json) are next to the ModKit exe, or in %AppData%\\BepInExUnityModKit if that folder is read-only.",
                    "- Downloaded tools, generated dumps and BepInEx backups are in the Tools, Dumps and Backups folders next to the exe. Plugin profiles are in ModKit.profiles.json.",
                    "- Unexpected errors are written to ModKit.crash.log in the same place. Include that file when you report a problem."),
                new("How do I get rid of ModKit again?",
                    "Uninstall BepInEx, UnityExplorer and UniTweak from the tabs first if you want them removed from your games, then delete the ModKit exe and the files next to it. ModKit puts nothing anywhere else."),
            }),
    };
}
