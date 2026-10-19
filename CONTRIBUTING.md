# Contributing

Thanks for taking an interest. Bug reports, ideas and pull requests are welcome.

## Reporting a bug
Open an issue and fill in the template. Useful things to include:
- the ModKit version (Options window, or the exe's Properties),
- the game's backend (Mono or IL2CPP) and Unity version, as shown in the Game Inspector,
- `ModKit.crash.log` if an error dialog appeared (it is next to the exe or in `%AppData%\BepInExUnityModKit`),
- the relevant part of `BepInEx\LogOutput.log` for plugin problems.

Please remove personal paths and names from logs before you post them.

## Building
You need Windows 10/11 and the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```powershell
dotnet build ModKit.sln
dotnet test
.\publish.ps1            # tests + single-file exe in .\publish
```

See [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md) for the project layout and the conventions below in more detail.

## Ground rules
- **Logic goes into `ModKit.Core`**, which has no WPF and is covered by unit tests. The WPF app (`ModKit.App`) only holds views and view models.
- **New logic needs tests** in `tests/ModKit.Tests`. Use temp folders and fakes; tests must not touch the network or real game folders.
- **Never write into a game folder** without an explicit user action and a confirmation that lists the files. Uninstall removes only what ModKit installed.
- **Paths:** build them with `Path.Combine` and compare names case-insensitively (`PathCI`).
- **Do not hardcode release tags or download URLs.** Ask the GitHub API for `/releases/latest`.
- **Help text:** if you add or rename a tab, button or checkbox that the Help window describes, update `ModKit.Core/HelpContent.cs`. `HelpContentTests` fails when the help and the XAML drift apart.
- **English only** in code comments and in the UI.
- Keep changes focused. Please do not reformat unrelated code.

## Pull requests
1. Fork, create a branch, make your change with tests.
2. Run `dotnet test` and make sure it passes.
3. Describe what changed and why in the pull request. Screenshots help for UI changes.
