# Changelog

All notable changes to BepInEx Unity ModKit. The project uses `0.x` versions; small changes bump only the patch number.

## 0.7.1
- **Plugin Creator:** new projects use a reusable build setup. `project.txt` holds the plugin name, version and game folder (one per line; the game folder can also come from a `gamepath.txt` in a parent folder). The csproj's generic part and `build-and-deploy.ps1` contain no names or paths, so they can be copied to other projects unchanged. The build generates `PluginInfo.Name`/`.Version`; the deploy script checks for a running game, verifies the copy and can pack a release zip (`-Publish`). Mono plugins keep themselves alive with `HideAndDontSave`. The templates live in `src/ModKit.Core/Templates`.
- **Plugin Creator: My projects.** Generated projects are remembered (`ModKit.projects.json`) and listed newest change first, with version, game, backend and build status. Open the folder, Visual Studio or VS Code, Build & deploy / Build only through the project's script, edit `project.txt`, start a new project for the same game, or remove a project from the list (its folder stays). "Add existing..." picks up older project folders; on the first start the output folder is searched once.
- The repository is back on GitHub (release workflow, CI, issue templates restored; README links fixed). `publish.ps1 -Release` checks that everything is committed and the CHANGELOG has the version, then pushes `main` and the tag, which starts the GitHub release build.

## 0.7.0
- **Plugin Management:** drag `.zip` plugin downloads onto the list (the archive is inspected and each file goes where BepInEx expects it), an **Open config** button for a plugin's settings file, and **profiles** (saved sets of enabled plugins per game).
- **Game Library:** **Back up...** and **Restore...** for a game's BepInEx state, and an offer to back up first when updating a game that already has BepInEx.
- The Help overview opens once on the first start.

## 0.6.8
- New **Help window** (the `?` button or F1): an overview, one page per tab, the options and a troubleshooting page. Tests keep the help in sync with the UI.

## 0.6.7
- New **Plugin Management** tab: games with BepInEx on the left, their plugins and patchers on the right. Add by drag and drop, disable and enable (renames to `.dll.disabled`), delete to the Recycle Bin.
- Unexpected errors are written with their stack trace to `ModKit.crash.log`.

## 0.6.6
- dump.cs Browser: one adaptive "Method call" / "Field/Prop access" button instead of two that copied the same text. IL2CPP snippets no longer produce `instance.Method = value;` for methods.

## 0.6.5
- New **Options** window (cogwheel): RGB wave on/off, accent hue slider, update check, data folders.

## 0.6.4
- A fresh BepInEx install also creates the empty `config`, `patchers` and `plugins` folders.
- `publish.ps1` builds the single-file exe.

## 0.6.3
- **UniTweak installer** in the Game Inspector.
- Repository flattened to a standard layout.

## 0.6.2
- UnityExplorer versions of manual installs are read from the DLLs.
- Plugin Creator: reference list with checkboxes.

## 0.6.1
- App icon.

## 0.6.0
- dump.cs Browser: "Hide compiler-generated" filter.
- **UnityExplorer installer**.

## 0.5.x
- Mono dump.cs generation with a built-in Mono.Cecil reader, with assembly selection (0.5.1).
- Pages and the Generate dump.cs window scroll when the window is too short (0.5.2).

## 0.4
- Generate dump.cs for IL2CPP games with Il2CppDumper (downloaded on request).

## 0.3
- Dark theme with a token-based `Theme.xaml`, custom title bar with an animated RGB wave.

## 0.1 - 0.2
- Game Inspector, BepInEx download and install with an uninstall manifest, dump.cs Browser with Harmony snippets, Plugin Creator, Game Library.
