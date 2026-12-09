# Development guide

## Requirements
- Windows 10/11 x64
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- Visual Studio 2022 (17.8+, ".NET desktop development" workload) or VS Code with the C# extension. Both work; the solution is `ModKit.sln`.

## Build, test, publish
```powershell
dotnet build ModKit.sln
dotnet test
.\publish.ps1              # runs the tests, then publishes the single-file exe to .\publish
.\publish.ps1 -SkipTests
```
`publish.ps1` runs the same publish command as the release workflow:
```powershell
dotnet publish .\src\ModKit.App\ModKit.App.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o .\publish
```
It refuses to run while `BepInExUnityModKit.exe` is open, because Windows would block overwriting it. The project file already sets `RuntimeIdentifier`, `SelfContained`, `PublishSingleFile`, `IncludeNativeLibrariesForSelfExtract`, `EnableCompressionInSingleFile`, `DebugType=embedded` and the app icon. The output is `BepInExUnityModKit.exe` (about 65 MB, because the .NET runtime is inside).

## Repository layout
```
src/ModKit.Core      Plain net8.0 library with all logic. No WPF. Only package: Mono.Cecil.
src/ModKit.App       WPF app (MVVM, CommunityToolkit.Mvvm). AssemblyName: BepInExUnityModKit.
tests/ModKit.Tests   xUnit tests against ModKit.Core (TestData/sample_dump.cs.txt is a hand-written dump).
docs/                Reference and this guide.
.github/             CI, release workflow, issue and pull request templates.
```

Inside `ModKit.Core`:

| Folder / file | Purpose |
|---|---|
| `GameInspector`, `UnityFolderDetector`, `PeHelper`, `PathCI` | Detect a game: backend, Unity version, architecture, BepInEx |
| `BepInExDownloader`, `BepInExInstaller`, `BepInExBackup` | Download, install/uninstall (manifest based) and back up BepInEx |
| `DumpParser`, `DumpModel`, `DumpSearch`, `CompilerGeneratedTypes`, `SnippetGenerator`, `MonoSnippets` | dump.cs parsing, search and snippet generation |
| `Dumper/` | IL2CPP dump generation (Il2CppDumper tool manager, precheck, process runner, GitHub releases) |
| `MonoDump/` | Mono dump generation with Mono.Cecil, backend detection, ILSpy/dnSpy locator |
| `PluginScaffolder` | Plugin project generator |
| `Library/` | Game discovery (Steam, Epic, GOG, custom folders), BepInEx status, cache |
| `UnityExplorer/` | Release lookup, asset mapping, generic zip planner/installer with manifest (`PluginPackage`) |
| `UniTweak/` | UniTweak asset mapping and detector; installs through the same installer |
| `Plugins/` | Plugin scan (`[BepInPlugin]` reader), enable/disable, delete, add (dll, folder, zip), profiles |
| `HelpContent`, `AccentPalette`, `UpdateChecker`, `AppSettings` | Help text, theme math, ModKit's own update check, settings |

`ModKit.App` holds `Views/` (XAML), `ViewModels/` (state and commands), `Services/` (dialogs, theme, Recycle Bin, registry reader, version), `Controls/`, `Themes/Theme.xaml` and `Assets/`.

## Architecture rules
- **MVVM.** View models use `[ObservableProperty]` and `[RelayCommand]`. Views bind to them; dialogs go through `Services/Dialogs`.
- **Logic stays in `ModKit.Core`** so it can be tested without WPF. Side effects sit behind small interfaces that tests replace with fakes: `IDumperDownloader` (HTTP), `IProcessRunner`, `IFileSystem`, `IRegistryReader`.
- **`MainWindow.xaml.cs` is UI glue only:** drag and drop, tree/list events, log auto-scroll, the custom title bar, the Help and Options buttons.
- **Window chrome.** `MainWindow` uses `WindowStyle=None` with `WindowChrome`. Caption buttons need `WindowChrome.IsHitTestVisibleInChrome="True"`. Pages are wrapped in `FitScrollViewer` so they scroll when the window is short. The cogwheel and help buttons sit in the tab row through `TabControl.Tag`, which the `TabControl` template in `Theme.xaml` displays.

## Conventions
- Comments and UI text are English.
- Build paths with `Path.Combine`. The exceptions are text written into generated Windows files (the Plugin Creator's `.csproj` hint paths and `build-and-deploy.ps1`).
- Compare file and folder names case-insensitively: `PathCI.Resolve`, `PathCI.FileExists`, `PathCI.Options` / `RecursiveOptions`, `StringComparison.OrdinalIgnoreCase`.
- **Never write into a game folder** except for an explicit, confirmed user action. Extract to a temp folder first, show the file list, then copy.
- **Never delete files ModKit did not install**, except where the user explicitly asks and it goes to the Recycle Bin (Plugin Management). Uninstalls work from the manifests, restore backups, and remove created folders only if empty.
- Ask before downloading (`Dialogs.Confirm`) and offer a local zip for offline use.
- Never hardcode release tags or download URLs; ask the GitHub API for `/releases/latest`.
- New logic gets unit tests with temp folders and fakes, and no network.
- Help text: when a tab, button or checkbox that `HelpContent` describes changes, update `ModKit.Core/HelpContent.cs`. `HelpContentTests` checks that every tab has a page, that topic titles match the tab headers, and that every button name the help uses still exists in the XAML.

## Theme
Everything visual is defined in `src/ModKit.App/Themes/Theme.xaml`: color tokens (`Color.*` and matching `Brush.*`), sizes (`Space.*`, `Padding.*`, `Radius.*`, `FontSize.*`), fonts (`Font.UI`, `Font.Mono`, `Font.Icons`) and styles (`Button.Accent`, `Button.Subtle`, `Button.Caption`, `Button.CaptionClose`, `H`, `LogBox`, `Slider.Hue`, ...).

The accent hue chosen in the Options is applied at runtime by `ThemeService.ApplyAccent`, which replaces `Color.Accent*`, `Brush.Accent*`, `Brush.OnAccent`, the legacy `Accent` / `AccentHover` aliases and `SystemColors.HighlightBrushKey` in `Application.Resources`. **Use `DynamicResource` for accent colors**, never `StaticResource`, or the element will not follow the hue.

The RGB wave in the title bar is `Controls/RgbWaveBar.cs`; its tuning constants (`BarWidth`, `BarGap`, `HueStepPerPixel`, `WaveFreqPerPixel`, `EdgeFraction`, ...) are at the top of the class.

## Releasing
1. Update the version in `src/ModKit.App/ModKit.App.csproj` (`<Version>`), add the entry to `CHANGELOG.md` and update the docs.
2. Run `.\publish.ps1` and try the exe.
3. Commit everything, then run `.\publish.ps1 -Release`. It checks that the tree is clean, you are on `main`, `CHANGELOG.md` has a `## <version>` heading and the tag does not exist yet; it runs the tests and the local publish, asks, then pushes `main` and the tag `v<version>` to `origin` (GitHub). By hand, the same is `git push origin main`, `git tag -a v0.7.1 -m "Release v0.7.1"`, `git push origin v0.7.1`.
4. The release workflow checks that the tag equals the project version, runs the tests, publishes the single-file exe and creates the GitHub release with a zip (exe, `LICENSE`, `THIRD_PARTY_NOTICES.md`, `README.md`), the bare exe and `SHA256SUMS.txt`. ModKit's own update check (Options) compares the running version with the latest release tag, so the tag and the `<Version>` must always agree.

## Known limitations
- IL2CPP interop references exist only after the game was launched once with BepInEx 6; until then the Plugin Creator marks them missing.
- Very old Mono games may need the target framework override `net35`.
- Snippet type names come straight from the dump; some need manual `Il2CppSystem.*` renames.
- Manually installed UnityExplorer copies cannot be uninstalled by ModKit.
