# Third-party notices

## Included in the ModKit executable

| Component | License | Copyright |
|---|---|---|
| [Mono.Cecil](https://github.com/jbevain/cecil) 0.11.x | MIT | Copyright (c) 2008 - 2015 Jb Evain, Copyright (c) 2008 - 2011 Novell, Inc. |
| [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) 8.x | MIT | Copyright (c) .NET Foundation and Contributors |
| .NET 8 runtime and WPF (self-contained single-file build) | MIT | Copyright (c) .NET Foundation and Contributors, Microsoft Corporation |

Both libraries are licensed under the MIT License, whose text is the one in [LICENSE](LICENSE) with the copyright line of the respective project.

## Downloaded on request, not bundled

ModKit never ships these. It downloads them from their own GitHub releases only after you confirm, and they stay under their own licenses. See each project for the terms.

| Project | Used for |
|---|---|
| [BepInEx](https://github.com/BepInEx/BepInEx) | The mod loader that ModKit installs into games |
| [Il2CppDumper (c01ns fork)](https://github.com/c01ns/Il2CppDumper) | Generating dump.cs for IL2CPP games |
| [UnityExplorer](https://github.com/yukieiji/UnityExplorer) | In-game explorer that ModKit can install |
| [UniTweak](https://github.com/crmbz0r/UniTweak) | In-game value editor that ModKit can install |

Generated plugin projects reference [HarmonyLib](https://github.com/pardeike/Harmony) (the `0Harmony.dll` that ships with BepInEx) and the game's own assemblies.

ModKit is an independent project. It is not affiliated with or endorsed by Unity Technologies, BepInEx or any game publisher.
