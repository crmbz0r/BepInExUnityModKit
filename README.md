# BepInEx Unity ModKit

[![CI](https://github.com/crmbz0r/BepInExUnityModKit/actions/workflows/ci.yml/badge.svg)](https://github.com/crmbz0r/BepInExUnityModKit/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
![Platform: Windows 10/11](https://img.shields.io/badge/platform-Windows%2010%2F11-informational)

A Windows toolkit for **modding Unity games with [BepInEx](https://github.com/BepInEx/BepInEx)**. It installs BepInEx for you, keeps track of the plugins in each game, and, if you write plugins yourself, lets you look inside a game's code and generates a ready-to-build plugin project.

<p align="center">
  <img src="docs/screenshots/plugin-management.png" alt="Plugin Management tab" width="860">
</p>

## What it does

| Tab | What it is for |
|---|---|
| **Game Inspector** | Tells you what kind of game a folder is (Mono or IL2CPP, Unity version, 32/64-bit) and installs, updates or removes the matching BepInEx. One-click install of [UnityExplorer](https://github.com/yukieiji/UnityExplorer) and [UniTweak](https://github.com/crmbz0r/UniTweak). |
| **dump.cs Browser** | Browse every class, method and field of a game and copy ready-made Harmony code. Can generate the `dump.cs` for you (IL2CPP through Il2CppDumper, Mono with a built-in reader). |
| **Plugin Creator** | Creates a plugin project (`.csproj`, `Plugin.cs`, an example patch, a build-and-deploy script) with the right references for the game, and keeps a list of your plugin projects to open, build and deploy them. |
| **Game Library** | Finds the Unity games on your PC (Steam, Epic, GOG and your own folders), shows their BepInEx status, updates several at once, and backs up or restores a game's BepInEx. |
| **Plugin Management** | Lists the plugins of a game. Add plugins by dragging in a `.dll`, folder or `.zip`; disable, enable and delete them; open their config; save and switch between profiles. |

Everything has a built-in **Help** (the **?** button or **F1**) that explains each tab in plain words, so you do not need to read this page to get started.

## Download

Download the zip from the [**Releases**](https://github.com/crmbz0r/BepInExUnityModKit/releases) page, unzip it anywhere and run `BepInExUnityModKit.exe`. It is a single self-contained file: no installer and no .NET installation needed. Requires Windows 10 or 11 (64-bit). The exe is also available on its own.

> ModKit is not code-signed, so Windows SmartScreen may show a warning the first time ("More info", then "Run anyway"). Each release has a `SHA256SUMS.txt` to verify your download, and you can build the exe yourself from this repository (see below).

## Quick start

**Just want to use mods?**
1. Open **Game Library** and press **Scan for games**.
2. Select your game and press **Install / update BepInEx**.
3. Start the game once and close it again (IL2CPP games need a few minutes and an internet connection for this first start).
4. Open **Plugin Management**, select the game and drag a plugin's `.dll` or `.zip` into the list.

**Writing your own plugins?** Generate a dump.cs in the **dump.cs Browser**, find the method you want to change and copy its Harmony prefix, then create a project in the **Plugin Creator** and paste the code in.

> **Status:** developed and tested on Windows 11 with Steam games and custom game folders. GOG and Epic discovery follows those launchers' documented formats but has not been tried on real installs yet. If your game is not found, add its folder with "Add folder..." or "Add single game folder..." and please open an issue.

## Screenshots

<table>
  <tr>
    <td><img src="docs/screenshots/game-library.png" alt="Game Library"><br><sub>Game Library: BepInEx status of every Unity game</sub></td>
    <td><img src="docs/screenshots/inspector.png" alt="Game Inspector"><br><sub>Game Inspector: detection, install, UnityExplorer and UniTweak</sub></td>
  </tr>
  <tr>
    <td><img src="docs/screenshots/dump-browser.png" alt="dump.cs Browser"><br><sub>dump.cs Browser: search a game's code, copy Harmony snippets</sub></td>
    <td><img src="docs/screenshots/plugin-creator.png" alt="Plugin Creator"><br><sub>Plugin Creator: a ready-to-build project with the right references</sub></td>
  </tr>
  <tr>
    <td><img src="docs/screenshots/help.png" alt="Help window"><br><sub>Built-in Help with a page for every tab</sub></td>
    <td><img src="docs/screenshots/options.png" alt="Options"><br><sub>Options: accent color, RGB wave, update check</sub></td>
  </tr>
</table>

The games, paths and plugins in the screenshots are made up.

## Safe by design

- **It asks first.** Nothing is downloaded or written into a game folder without a confirmation that lists the files.
- **It can undo what it did.** Every install is recorded in a manifest; uninstall removes exactly those files, restores anything it replaced and removes folders it created only if they are empty. It never deletes files it did not install. The one exception is the Delete button in Plugin Management, which moves a plugin to the Recycle Bin after you confirm.
- **Backups.** The Game Library can zip a game's BepInEx state before an update and restore it later.
- **No telemetry, no account.** ModKit talks only to GitHub and builds.bepinex.dev. When it starts, the Game Library asks for the latest BepInEx version (read-only) so it can show "Outdated". Downloads need your confirmation, and the check for newer ModKit releases is off unless you turn it on. Details: [Network use and privacy](docs/REFERENCE.md#network-use-and-privacy).
- **Everything stays next to the exe.** Settings, the game list, backups and dumps are stored beside `BepInExUnityModKit.exe` (or in `%AppData%\BepInExUnityModKit` if that folder is read-only). Delete them with the exe to remove ModKit.

## Documentation

- [Reference](docs/REFERENCE.md): how each feature works in detail (detection rules, install layouts, backups, zip handling, settings keys).
- [Development guide](docs/DEVELOPMENT.md): project layout, architecture, conventions, releasing.
- [Changelog](CHANGELOG.md) and [Contributing](CONTRIBUTING.md).

## Build from source

You need Windows 10/11 and the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```powershell
git clone https://github.com/crmbz0r/BepInExUnityModKit.git
cd BepInExUnityModKit
dotnet test
.\publish.ps1        # runs the tests, then writes the single-file exe to .\publish
```

You can also open `ModKit.sln` in Visual Studio 2022 (17.8 or newer, ".NET desktop development" workload).

## Credits and licenses

ModKit is released under the [MIT License](LICENSE). It uses [Mono.Cecil](https://github.com/jbevain/cecil) and the [.NET Community Toolkit](https://github.com/CommunityToolkit/dotnet) (both MIT). It downloads, only on request, [BepInEx](https://github.com/BepInEx/BepInEx), [Il2CppDumper](https://github.com/c01ns/Il2CppDumper), [UnityExplorer](https://github.com/yukieiji/UnityExplorer) and [UniTweak](https://github.com/crmbz0r/UniTweak) from their own repositories; they stay under their own licenses. See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

## Disclaimer

ModKit is an independent project and is not affiliated with Unity Technologies, BepInEx or any game publisher. Modding can break a game or violate its terms of service, especially in online games. Use it for single-player games, back up your saves, and use it at your own risk.
