# CLAUDE.md - BepInEx Unity ModKit

## Purpose
ModKit is a Windows WPF tool (.NET 8) for modding Unity games. It covers:
- **Game Inspector** detects the backend (IL2CPP/Mono), Unity version, architecture and BepInEx state. It also downloads and installs the matching BepInEx build and can uninstall it.
- **dump.cs Browser** has a namespace tree, search, a "hide compiler-generated" filter, and Harmony/Il2CppInterop snippet generation. Access and call share one button/menu item (`SnippetGenerator.MemberUsage` / `UsageLabel`): FieldAccess and MethodCall fall back to each other, so separate buttons copied identical text.
- **Generate dump.cs** runs Il2CppDumper (IL2CPP) or a built-in Mono.Cecil writer (Mono), then opens the result in the browser.
- **Plugin Creator** generates a ready-to-build plugin project: `project.txt` (name, version, game folder), `.csproj` (per-plugin part + generic `Templates/BuildSetup.csproj.xml`), `.sln`, `Plugin.cs`, an example patch and `Templates/build-and-deploy.ps1`. The reference list has checkboxes. **My projects** (lower left) remembers generated projects and lists them newest change first: open folder/VS/VS Code, Build & deploy / Build only (runs the script in a visible PowerShell window), add existing, remove from list.
- **Game Library** scans Steam, Epic, GOG and custom folders for Unity games. It shows the BepInEx status, offers batch updates, and can launch games.
- **UnityExplorer installer** downloads the GitHub latest release, picks the asset automatically and uninstalls via a manifest.
- **UniTweak installer** (crmbz0r/UniTweak, in-game value editor) works the same way, in its own Game Inspector section.
- **Plugin Management** (tab 5): games with BepInEx (from the Game Library scan) and the plugins/patchers of the selected game: drag-and-drop add (.dll, folder or .zip), disable/enable by renaming to `.dll.disabled`, delete to the Recycle Bin, open a plugin's config file, and profiles (saved sets of enabled plugins).
- **Backups** (Game Library): Back up... / Restore... zip a game's BepInEx state (`BepInExBackup`); updating a game that already has BepInEx offers a backup first.
- **First start:** the Help overview opens once (`AppSettings.WelcomeShown`).
- **Help window** (`?` button or F1, next to the cogwheel): overview, one page per tab, options, troubleshooting. The text is `ModKit.Core/HelpContent.cs`.
- **Options window** (cogwheel in the tab row): RGB wave on/off, accent hue slider, update check (GitHub `/releases/latest`, opt-in on startup), data/settings folders.
- **Custom dark title bar** with an animated RGB wave (`RgbWaveBar`) and the app icon.

Current version is **0.7.1**. Keep the 0.x scheme: small changes bump only the patch number. The test suite has 386 xUnit tests.

## Solution layout
| Project | Role |
|---|---|
| `src/ModKit.Core` | Plain `net8.0` library with all logic. No WPF. Only package: Mono.Cecil. |
| `src/ModKit.App` | WPF `net8.0-windows` app (MVVM, CommunityToolkit.Mvvm). AssemblyName is `BepInExUnityModKit`. |
| `tests/ModKit.Tests` | xUnit tests against ModKit.Core only. `TestData/sample_dump.cs.txt` holds a sample dump. |

| Feature | Core (ModKit.Core) | App (ModKit.App) |
|---|---|---|
| Game detection | `UnityFolderDetector` (shared "is Unity game" check), `GameInspector`, `GameInfo`, `PeHelper`, `PathCI` | `InspectorViewModel` |
| BepInEx install | `BepInExDownloader` (GitHub + builds.bepinex.dev), `BepInExInstaller` + `InstallManifest` | `InspectorViewModel` |
| dump.cs browsing | `DumpParser`, `DumpModel` (`DumpIndex`/`DumpType`/`DumpMember`), `DumpSearch`, `CompilerGeneratedTypes` + `DumpViewFilter`, `SnippetGenerator`, `MonoSnippets` | `DumpBrowserViewModel` |
| IL2CPP dump generator | `Dumper/`: `DumpGenerator`, `Il2CppPrecheck`, `MetadataHeader`, `DumperToolManager`, `DumperRuntime`, `DumperCommand`, `GitHubReleases`, `AssetMatcher`, `DumpPaths`, `ProcessRunner` | `DumpGeneratorViewModel`, `Views/DumpGeneratorWindow`, `Views/DumperSourceWindow` |
| Mono dump generator | `MonoDump/`: `MonoPrecheck` (+ `DumpBackendDetector`, `MonoAssemblySelector`), `MonoDumpWriter`, `MonoDumpGenerator`, `DumpHeaderInfo`, `DecompilerLocator` (ILSpy/dnSpy) | `DumpGeneratorViewModel` |
| Plugin Creator (class names still say Scaffolder) | `PluginScaffolder` (`ScaffoldOptions`, `ReferenceInfo`, `ReferenceCandidate`), `Templates/` (embedded); `Projects/PluginProjects.cs`: `PluginProjectReader` (reads project.txt/csproj, build status, `FindProjects`), `PluginProjectInfo`, `PluginProjectStore` | `ScaffolderViewModel` (+ `ReferenceItem`), `ScaffolderViewModel.Projects.cs` (+ `PluginProjectRow`), `Services/EditorLocator` |
| Game Library | `Library/`: `GameScanner`, `Locators` (Steam/Epic/GOG/custom), `Vdf`, `UnityGameDetector`, `BepInExStatus`, `GameEntry`, `GameLibraryStore`, `IRegistryReader` | `GameLibraryViewModel`, `GameRowViewModel`, `Views/GameLibraryView`, `Services/WindowsRegistryReader` |
| UnityExplorer | `UnityExplorer/`: `UnityExplorerSource` (+ `UnityExplorerReleases`), `UnityExplorerAssets` (+ `LoaderProbe`), `UnityExplorerInstaller` (+ `UeManifest`), `UnityExplorerDetector`, `FileSystem` (`IFileSystem`); also `AssemblyVersionReader` | `UnityExplorerViewModel` (+ `UeAssetOption`) |
| UniTweak | `UniTweak/`: `UniTweakSource` (defaults + `PluginPackage`), `UniTweakAssets` (asset mapping + `Recommend`), `UniTweakDetector`. Installs through `UnityExplorerInstaller` constructed with `UniTweakSource.Package`; releases via `UnityExplorerReleases` | `UniTweakViewModel` (+ `UniTweakAssetOption`) |
| Help | `HelpContent` (`HelpTopic`/`HelpSection`/`HelpLine`, `TopicForTab`) | `Views/HelpWindow` (+ `HelpViewModel`); opened by `MainWindow.OpenHelp` (button and F1) |
| Plugin Management | `Plugins/`: `PluginManager` (scan, `SetEnabled`, `Delete`; `PluginManager.Add.cs`: `PlanAdd`/`Add` for dll, folder and zip, `FindConfigFiles`), `PluginReader` (Cecil `[BepInPlugin]`), `PluginModels` (`PluginItem`, `PluginDll`, `AddPlan` (disposable: holds the extracted zip), `AddFile`), `PluginProfiles` (`PluginProfile`, `PluginProfiles.Capture/Plan`, `PluginProfileStore`) | `PluginManagementViewModel`, `Views/PluginManagementView`, `Services/RecycleBin`; tab index in `MainViewModel.PluginManagementTabIndex` |
| Backups | `BepInExBackup` (`Create`, `Validate`, `Restore`, `ListFiles`, backup paths) | `GameLibraryViewModel` (`BackupSelected`, `RestoreBackup`, `BackupGameAsync`, the Yes/No/Cancel offer in `InstallBatch`) |
| Options | `AccentPalette` (hue math, `Rgb`), `UpdateChecker` + `AppInfo` (repo, release check) | `OptionsViewModel`, `Views/OptionsWindow`, `Services/ThemeService` (writes accent Color/Brush overrides into the app resources), `Services/AppVersion`; the cog is `TabControl.Tag` in `MainWindow.xaml`, shown by the TabControl template in `Theme.xaml` |
| Settings | `AppSettings` | `MainViewModel` (holds the settings and the tab VMs) |
| Look and feel | - | `Themes/Theme.xaml`, `Controls/RgbWaveBar.cs`, `Controls/FitScrollViewer.cs`, `Services/DarkTitleBar.cs`, `Services/Dialogs.cs`, `Assets/ModKit.ico` + `.png` |

`Theme.xaml` keys:
- Colors and brushes: `Color.*` / `Brush.*` (Background, Surface, Accent, Success, Warning, Error ...)
- Spacing, padding, radius, fonts: `Space.*`, `Padding.*`, `Radius.*`, `FontSize.*`, `Font.UI`, `Font.Mono`
- Styles: `Button.Base`, `Button.Accent`, `Button.Subtle`, `Button.Caption`, `Button.CaptionClose`, `H`, `LogBox`

The accent hue is applied at runtime by `ThemeService.ApplyAccent`, which replaces `Color.Accent*`, `Brush.Accent*`, `Brush.OnAccent`, the legacy `Accent`/`AccentHover` aliases and `SystemColors.HighlightBrushKey` in `Application.Resources`. New XAML must use `DynamicResource` for accent colors (never `StaticResource`), or it will not follow the hue.

Wave tuning lives in the `public const` values at the top of `RgbWaveBar.cs` (`BarWidth`, `BarGap`, `HueStepPerPixel`, `WaveFreqPerPixel`, `EdgeFraction`, ...).

## Architecture rules
- **MVVM.** ViewModels use `[ObservableProperty]` / `[RelayCommand]`. Views bind to them, and dialogs go through `Services/Dialogs`.
- **Logic stays in ModKit.Core** so it is testable on any OS. Side effects sit behind small interfaces with fakes in the tests:
  - `IDumperDownloader` (HTTP; `HttpDumperDownloader`)
  - `IProcessRunner` (`SystemProcessRunner`)
  - `IFileSystem` (`PhysicalFileSystem`)
  - `IRegistryReader` (Windows implementation in the App)
- **`MainWindow.xaml.cs` holds UI glue only:**
  - drag and drop (`GameFolder_Drop`, `Dump_Drop`)
  - TreeView/list events (`TypeTree_SelectedItemChanged`, `Members_DoubleClick`, `Recent_Click`)
  - log auto-scroll
  - custom title bar (`Minimize_Click`, `MaximizeRestore_Click`, `Close_Click`, `Window_StateChanged`, `Window_ActiveChanged`)
- **Window chrome.** `MainWindow` uses `WindowStyle=None` + `WindowChrome`. Caption buttons need `WindowChrome.IsHitTestVisibleInChrome="True"`. Pages are wrapped in `FitScrollViewer` (`ContentMinHeight`) so they scroll when the window is short.
- **Storage locations:**
  - Crash log: `ModKit.crash.log` in the data root (full stack trace of unhandled errors).
  - Backups: `<data>\Backups\<Game>\<yyyyMMdd-HHmmss>.zip`. Plugin profiles: `ModKit.profiles.json`, same location rule as the settings.
  - Settings: `ModKit.settings.json` next to the exe (includes `AccentHue`, `AnimatedTitleBar`, `CheckForUpdatesOnStartup`). Falls back to `%AppData%\BepInExUnityModKit` if the folder isn't writable.
  - Library cache: `ModKit.library.json`, same rule as the settings.
  - Plugin Creator project list: `ModKit.projects.json`, same rule as the settings (only folder + added date; everything else is read from disk on refresh).
  - Data root (`ModKitPaths.DefaultDataRoot`): exe folder if writable, else `%AppData%\BepInExUnityModKit`.
  - Dumper tool: `<data>\Tools\Il2CppDumper`. The state file `modkit-dumper.json` marks the folder as ModKit-managed.
  - Dumps: `<data>\Dumps\<Game>_<Unity>_<yyyyMMdd-HHmm>` (`DumpPaths`).
  - BepInEx install manifest: `<game>\.modkit_bepinex_manifest.json`, backups in `<game>\.modkit_backup`. A BepInEx install also creates the missing `BepInEx\config|patchers|plugins` folders (`CreatedDirectories` in the manifest, removed on uninstall only if empty).
  - UnityExplorer manifest: `<game>\BepInEx\ModKit\UnityExplorer.manifest.json`, backups in `BepInEx\ModKit\UnityExplorer.backup`.
  - UniTweak manifest: `<game>\BepInEx\ModKit\UniTweak.manifest.json`, backups in `BepInEx\ModKit\UniTweak.backup`; plugin folder `BepInEx\plugins\UniTweak`.

## Conventions
- All code comments and all UI text are in English.
- Use `Path.Combine` for file-system paths, never hardcoded `\`. The one exception is text written into generated Windows files: the Plugin Creator's `.csproj` HintPaths and `build-and-deploy.ps1`.
- File and folder name checks are case-insensitive: use `PathCI.Resolve`, `PathCI.FileExists`, `PathCI.Options`/`RecursiveOptions` and `StringComparison.OrdinalIgnoreCase`. Tests run on Linux, so this matters.
- Never write into game folders except for installs the user confirmed (this includes Plugin Management adds, disable/enable renames and profile applies, and backup restores, all started by an explicit click). Extract to a temp folder first, show the file list, then copy.
- Never delete files the app did not install. Uninstall works from the install manifests only, restores backups, and removes created folders only if they are empty.
- Ask before downloading anything or writing files (`Dialogs.Confirm`). Offer a "local zip" path for offline use.
- Never hardcode release tags or download URLs for the dumper, UnityExplorer or UniTweak. Always query GitHub `/releases/latest`.
- Don't rewrite unrelated code. Keep `x:Name`s, event handlers and bindings stable.
- Help text: when you add or rename a tab, button or checkbox that `HelpContent` describes, update `ModKit.Core/HelpContent.cs`. `HelpContentTests` fails if a tab has no help page, a topic title differs from its tab header, or a button name used in the help is no longer in the XAML.
- Releasing: bump `<Version>` in `src/ModKit.App/ModKit.App.csproj`, add the entry to `CHANGELOG.md`, update `README.md` / `docs/` if behavior changed, commit, then `.\publish.ps1 -Release` (pre-checks, asks, pushes `main` + tag `v<version>` to `origin` = GitHub; `.github/workflows/release.yml` checks that tag and version match, builds and creates the release). The repo lives on GitHub (`crmbz0r/BepInExUnityModKit`); the `gitlab` remote is an old mirror. The long feature reference is `docs/REFERENCE.md`, the developer guide `docs/DEVELOPMENT.md`.
- No personal data in the repository: no real game names, user names, e-mail addresses or local paths (use invented names such as "Example Game" and neutral drive letters in tests, docs and screenshots).
- New logic needs unit tests in `tests/ModKit.Tests`. Use temp directories and fakes, and no network.

## Commands
Windows (PowerShell). `.\publish.ps1` runs the tests and the publish below (`-SkipTests` to skip the tests; it refuses to run while the app is open):
```powershell
dotnet build ModKit.sln
dotnet test
dotnet publish src/ModKit.App -c Release -r win-x64 --self-contained `
    -p:PublishSingleFile=true `
    -o publish
```
The csproj already sets `RuntimeIdentifier=win-x64`, `SelfContained`, `PublishSingleFile`, `IncludeNativeLibrariesForSelfExtract`, `EnableCompressionInSingleFile`, `DebugType=embedded` and `ApplicationIcon=Assets\ModKit.ico`. The output is `BepInExUnityModKit.exe`.

Linux/CI: add `-p:EnableWindowsTargeting=true` to build and publish:
```bash
dotnet build ModKit.sln -p:EnableWindowsTargeting=true
dotnet test
dotnet publish src/ModKit.App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:EnableWindowsTargeting=true -o /tmp/pub
```

## Verification status
Unit tests run on any OS (Core only; there is no WPF off Windows). The maintainer tries every feature by hand on Windows 11 once it is added, and does not log each click. This section only records what has been stated; **ask the maintainer instead of assuming** something is untested.

Confirmed by the maintainer on Windows 11:
- UI: dark theme, custom title bar, RGB wave, title-bar icon, all tabs.
- Game Library: a scan with custom roots finds dozens of Unity games, including games downloaded by hand (Unity 5.x, no `UnityPlayer.dll` needed). Steam discovery via registry works; outdated/mismatch status shows correctly.
- Game Inspector detects an existing BepInEx (checked on a Mono game, Unity 5.6.4p2). BepInEx and UnityExplorer have been downloaded and installed through ModKit for many games; installing UnityExplorer and UniTweak works.
- Plugin Creator generates projects (checked on a Mono game; `build-and-deploy.ps1` copies the DLL into `BepInEx\plugins`).
- Mono dump of a large game (~8,000 types) loads in the dump.cs Browser; the Mono Harmony prefix stub looks correct.
- Generate dump.cs: the IL2CPP flow (Il2CppDumper, downloaded through the app) and the Mono flow (Mono.Cecil) both work on real games. IL2CPP verified on Unity 6000.3.0f1 / metadata v39 (c01ns fork v39.1): experimental banner, header detection, dump, structs and DummyDll all fine, and the dump loads in the browser (~20k types in 3.4 s). The shared-framework check (.NET 8 runtime) also worked.
- UnityExplorer version detection for existing installs.
- Plugin Management tab and the Options window (including changing the accent color) have been used.
- The app icon shows everywhere it should (title bar, taskbar, Alt+Tab, secondary windows such as Generate dump.cs).

Also checked by the assistant (headless, with fake data and the real library): opening the Plugin Management tab and selecting every game, disable/enable and profile save/apply through the real view models, the Help window opening on the right page, and the README screenshots.

Not recorded as tested (unknown, so ask): zip drops into Plugin Management, Open config, Back up / Restore and the backup offer before an update, the first-start Help popup and the F1 / `?` entry points, the check for newer ModKit releases against a real release (the GitHub repo did not exist yet), GOG and Epic discovery, launching games, launching ILSpy/dnSpy, metadata v35/v38, process-tree kill on Cancel/timeout, behavior on obfuscated assemblies, BepInEx bleeding-edge builds be.578-646 (not covered by the UnityExplorer README, so flagged UNCERTAIN), and the generated Harmony snippets compiled against a real BepInEx setup.

Known limitations:
- IL2CPP interop references exist only after the game has been launched once with BepInEx 6. Until then the Plugin Creator marks them as missing.
- Snippet type names come straight from the dump. Some need `Il2CppSystem.*` renames, and generics/nested types are best effort. Generic methods get `typeof(object)` type arguments marked with a TODO comment.
- Very old Mono games may need the TFM override `net35` in the Plugin Creator.
- Memory: a 58 MB dump uses about 500 MB of RAM, because raw lines are kept for copying.
- Library detection uses the shared `UnityFolderDetector` rule: a `*_Data` folder containing `Managed\Assembly-CSharp.dll`, `globalgamemanagers`, `data.unity3d`, `level0` or `resources.assets`, or `GameAssembly.dll` + `global-metadata.dat`. `UnityPlayer.dll` and a matching exe name are NOT required. Roots are scanned one level deep and also as a game themselves; the log shows accepted/rejected per custom folder with the reason. Games outside the default Steam/Epic/GOG locations must be added as custom folders. Steam is found only via the registry/default path, Epic only via the default manifest folder.
- `6.0.0-pre.x` installs are treated as current. BepInEx 6 on Mono gets no Outdated check. Installing over a mismatched BepInEx leaves the old files in place (the app warns about this).
- Manual (non-ModKit) UnityExplorer installs can't be uninstalled by ModKit. Their versions are only read from the DLL metadata.

Open ideas / TODOs:
- Treat type names starting with `$` (e.g. `$BurstDirectCallInitializer`, Burst-generated) as compiler-generated in `CompilerGeneratedTypes`, plus a unit test.
- UnityExplorer shows raw `<color=...>` rich-text tags in its hook method lists. That is a bug in the upstream UnityExplorer repo, not in ModKit. Plan: fix it in a separate fork, then point `UnityExplorerRepoOwner` / `UnityExplorerRepoName` (settings JSON) at the fork. No ModKit code change needed except the asset-name mapping if the fork renames its release assets.
- Optionally use the 32 px icon frame instead of `ModKit.png` in the title bar.

## External sources
| Source | Used for | Configured in |
|---|---|---|
| [c01ns/Il2CppDumper](https://github.com/c01ns/Il2CppDumper) | IL2CPP dump.cs generation | `Dumper/DumperSource.cs` defaults (asset pattern `Il2CppDumper-win-x64-net*-v*.zip`). Overridable via `DumperRepoOwner` / `DumperRepoName` / `DumperAssetPattern` in the settings JSON or the "Dumper source" dialog. |
| [yukieiji/UnityExplorer](https://github.com/yukieiji/UnityExplorer) | UnityExplorer installer (BepInEx builds; F7 toggle, config `BepInEx\config\com.sinai.unityexplorer.cfg`) | `UnityExplorer/UnityExplorerSource.cs` defaults (pattern `*BepInEx*.zip`). Overridable via `UnityExplorerRepoOwner` / `UnityExplorerRepoName` / `UnityExplorerAssetPattern` in the settings JSON. The asset mapping lives in `UnityExplorerAssets.Recommend`. |
| [crmbz0r/UniTweak](https://github.com/crmbz0r/UniTweak) | UniTweak installer (F9 overlay, F10 pick; config `BepInEx\config\com.crmbz0r.unitweak.cfg`) | `UniTweak/UniTweakSource.cs` defaults (pattern `UniTweak-*.zip`). Overridable via `UniTweakRepoOwner` / `UniTweakRepoName` / `UniTweakAssetPattern` in the settings JSON. The asset mapping lives in `UniTweakAssets.Recommend`. |
| [BepInEx/BepInEx releases](https://github.com/BepInEx/BepInEx/releases) | BepInEx 5.x stable (Mono) | Constants in `BepInExDownloader.cs` (`GitHubReleasesApi`, `GitHubLatestPage`, plus a built-in fallback URL). |
| [builds.bepinex.dev](https://builds.bepinex.dev/projects/bepinex_be) | BepInEx 6 bleeding-edge (IL2CPP) | `BepInExDownloader.BleedingEdgeIndex` |
| [.NET 8 runtime](https://dotnet.microsoft.com/download/dotnet/8.0) | Needed by framework-dependent dumper builds | `DumperRuntime.DownloadUrl` |
