<img src="branding/logo.svg" alt="" width="112">

# Sprint Engine

**Sprint Engine** is a free, open source Minecraft launcher for Windows. It installs Minecraft 1.21.11, Fabric, Java and
the **PvP Practice** modpack for training PvP against bots, keeps them up to date, and starts the game.

Version 2.0.0 was called "PvP Practice Launcher".

![The Play page of the launcher](docs/launcher.png)

## What it does

- **One click to play:** installs the [PvP Practice](https://pvp-practice.pages.dev) modpack with
  everything it needs, checks every file, and updates it when a new version is out. Your worlds, settings and own mods
  stay as they are.
- **Accounts:** sign in with the Microsoft account that owns Minecraft: Java Edition. After that you can add local
  accounts too, and switch between them.
- **Leaderboard and friends:** shows the PvP Practice season ranking. Linking a Google account is optional.
- **Mods, resource packs and shaders:** search and install from Modrinth, for the right Minecraft version.
- **Skins and capes:** a live 3D preview, and your own picture for each account.
- **Repair:** finds and fixes damaged modpack files, with undo.

## Download

Get `SprintEngine-Setup-<version>.exe` from [Releases](https://github.com/ProtonSir/sprint-engine/releases).
You need 64-bit Windows 10 or 11 and Minecraft: Java Edition. `SprintEngine.exe` on the same page is the launcher without an installer.

Every release is built by [GitHub Actions](.github/workflows/build-pc.yml) from the code in this repository.
`SHA256SUMS.txt` lets you check your download:

```powershell
Get-FileHash .\SprintEngine-Setup-2.3.0.exe
```

**To uninstall,** use *Windows Settings > Apps > Sprint Engine*, or *Settings > Uninstall Launcher* in the launcher.
The game folder (`PvPPracticeData`) with your worlds stays; delete it yourself if you do not want it.

## Code signing policy

Releases are not signed yet, so Windows may show an "unknown publisher" message. The project is applying for:

> Free code signing provided by [SignPath.io](https://about.signpath.io/), certificate by
> [SignPath Foundation](https://signpath.org/)

- Committers and reviewers: [ProtonSir](https://github.com/ProtonSir)
- Approvers: [ProtonSir](https://github.com/ProtonSir)
- Privacy policy: [PRIVACY.md](PRIVACY.md)

Only files built by GitHub Actions from this repository will be signed, and an approver has to accept each release.

## Privacy

The launcher has no analytics and no tracking. It only contacts the services it needs to install the game and show its
pages. [PRIVACY.md](PRIVACY.md) lists each one and what it receives.

## Build it yourself

Needs Windows and the .NET 8 SDK.

```powershell
dotnet publish pc-bootstrapper/SprintEngine.csproj -c Release -r win-x64 --self-contained true -o publish
```

The installer also needs [Inno Setup 6](https://jrsoftware.org/isinfo.php):

```powershell
& "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" installer\sprintengine.iss
```

[docs/how-it-works.md](docs/how-it-works.md) explains the code. Found a bug or have an idea?
[Open an issue](https://github.com/ProtonSir/sprint-engine/issues).

## License

Copyright (C) 2026 ProtonSir

The launcher is free software under the **GNU General Public License, version 3 only** (see [LICENSE](LICENSE)).
You may use, change and share it. If you share it or a changed version, you must keep the copyright and
license notices, say what you changed, and publish your full source code under the same license.
[NOTICE](NOTICE) has the credit line that must stay.

Libraries by other people keep their own licenses: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

The Minecraft mod and the modpack that the launcher downloads are separate works and are not covered by this license.

Not an official Minecraft product. Not approved by or associated with Mojang or Microsoft.
