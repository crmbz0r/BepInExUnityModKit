# Security policy

ModKit downloads and installs files into game folders, so security reports are taken seriously.

## Reporting a vulnerability
Please do **not** open a public issue for a security problem. Use GitHub's private reporting instead:
**Security** tab of this repository, then **Report a vulnerability**.

Examples of things worth reporting: a way to make ModKit write or delete files outside the folders it manages (for example through a crafted zip), or a way to make it download and run something the user did not confirm.

## What ModKit does and does not do
- It talks only to GitHub and builds.bepinex.dev. Downloading a file (BepInEx, UnityExplorer, UniTweak, Il2CppDumper) always needs your confirmation. Without asking, it only reads version information: the Game Library asks for the latest BepInEx version when it starts so it can show "Outdated". The check for newer ModKit releases is off by default.
- It never runs a downloaded file without being asked. The Il2CppDumper tool is started only when you press "Generate dump.cs".
- It does not collect or send any telemetry.
