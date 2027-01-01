<div align="center">

<a href="https://modallauncher.com">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/assets/brand/modal-logo-for-dark.svg">
    <source media="(prefers-color-scheme: light)" srcset="docs/assets/brand/modal-logo-for-light.svg">
    <img src="docs/assets/brand/modal-logo-for-light.svg" alt="Modal" width="300">
  </picture>
</a>

**A free, open-source launcher for Minecraft: Java Edition.**
<br>
Java, the mod loader and the game files are set up for you when you press Play.

[![License: AGPL-3.0-only](https://img.shields.io/badge/license-AGPL--3.0--only-blue)](LICENSE)
![.NET 8](https://img.shields.io/badge/.NET-8-512BD4)
![Avalonia 12](https://img.shields.io/badge/Avalonia-12-8B44AC)
![Platforms](https://img.shields.io/badge/platforms-Windows%20%7C%20macOS%20%7C%20Linux-lightgrey)

[modallauncher.com](https://modallauncher.com)

</div>

---

## Table of contents

- [Overview](#overview)
- [Features](#features)
  - [Instances](#instances)
  - [Mod loaders and Java](#mod-loaders-and-java)
  - [Discover: Modrinth and CurseForge](#discover-modrinth-and-curseforge)
  - [Mods and modpacks](#mods-and-modpacks)
  - [Worlds](#worlds)
  - [Skins and capes](#skins-and-capes)
  - [Servers (beta)](#servers-beta)
  - [Microsoft sign-in](#microsoft-sign-in)
  - [Settings](#settings)
  - [Discord presence](#discord-presence)
  - [Languages and translations](#languages-and-translations)
  - [Onboarding](#onboarding)
- [Installation](#installation)
- [Building from source](#building-from-source)
- [Project structure](#project-structure)
- [Smoke tests](#smoke-tests)
- [Snapshot tool](#snapshot-tool)
- [Translation file format](#translation-file-format)
- [Where data is stored](#where-data-is-stored)
- [Developer notes](#developer-notes)
- [FAQ](#faq)
- [Contributing and security](#contributing-and-security)
- [License](#license)

## Overview

Modal is a launcher for Minecraft: Java Edition on Windows, macOS and Linux, built with [Avalonia](https://avaloniaui.net) 12
and .NET 8. It sets everything up for you: the right Java, the mod loader and the game files are fetched when you press
Play. Mods, modpacks, resource packs, shaders and worlds install from Modrinth and CurseForge into instances that each
keep their own setup.

Modal is out on 15 November 2026 at [modallauncher.com](https://modallauncher.com).

## Features

### Instances

- Each instance has its own folder with an `instance.json` and a `minecraft/` game directory (mods, saves, config and so on).
- An instance's **Content** tab lists its mods, resource packs, shaders, data packs and worlds.
- **Drop files in**: mods, resource packs, shaders and worlds dropped on an instance go where they belong.
- **Import from Prism Launcher**: **New** on the Instances page copies the instances you pick, with their worlds, mods and
  settings. Prism Launcher keeps its own.
- Removed packs and worlds go to the Recycle Bin.
- Instance settings save as you change them.

### Mod loaders and Java

- **Every loader**: Vanilla, Fabric, Forge, NeoForge and Quilt, from legacy 1.12.2 up to the latest year-based
  versions (26.x).
- **Java handled for you**: each Minecraft version gets the Java runtime Mojang ships for it (8, 17, 21 or 25),
  downloaded on first launch.

### Discover: Modrinth and CurseForge

- Search mods, resource packs, data packs and shaders from Modrinth and CurseForge, plus worlds from CurseForge.
- **Install** picks the version that fits your instance and brings its required mods with it.
- Quilt instances also accept Fabric mods.
- Browse without picking an instance first; Modal asks where to install when you press Install (and which world, for
  data packs).
- **Recommendations** are worked out on your own PC, from what you play and install.
- Modrinth works out of the box. CurseForge currently needs a personal API key (see the [FAQ](#faq)).

### Mods and modpacks

- Required mod dependencies are installed automatically.
- Modpacks become instances of their own.

### Worlds

- Install worlds from CurseForge or drop a world archive onto an instance; they appear in the instance's Content tab.
- World archives are extracted with path checks (zip-slip protected).

### Skins and capes

- Keep a library of skins (from a PNG file, or copied from any player's name) and wear one with a click.
- See the skin you picked, and your cape, on a 3D character that walks.
- Switch between the capes your account owns.
- Paint your own in the pixel editor: pencil, eraser, fill and picker tools, undo/redo, Classic/Slim arms, and live
  front and back previews on a 3D figure.

### Playing with friends

- The **Share** button beside Play copies a link for an instance. It opens Modal for your friends, which lists the mods
  and makes them an instance with the same ones in the same versions. Later changes are shown before they're made.
- Only the list is shared, encrypted on your PC. The mods come from Modrinth and CurseForge. How it works:
  [sync/README.md](sync/README.md).

### Servers (beta)

- A short list of featured servers with live player counts, MOTD and icon.
- **Play** adds the server to the instance's multiplayer list and joins it as soon as the game has loaded (Quick Play
  on 1.20+, `--server` on older versions).

### Microsoft sign-in

- Sign in on Microsoft's page in your own browser, or with a code on another device.
- Passkeys, 2FA and password managers all work.
- Tokens stay encrypted on your PC (Windows DPAPI on Windows).

### Settings

- **Themes**: Dark by default, with Light and System themes and a light-blue accent.
- **Layout**: Lines or Cards.
- **Fonts**: choose the interface font.
- **Sync**: choose, per option, what an instance shares and which instance it comes from, including
  **All instances (combined)**.
- **Mod platforms**: add your CurseForge API key.
- **GPU acceleration**: Modal uses software rendering by default (about 50 MB private memory while idle). Turn this on
  for very large or high-refresh screens; it costs about 80 MB more.
- **Reduce motion** turns off the few restrained animations (page transitions, dialog pop-in, toasts, card hover,
  skeleton loaders).
- **Language**: pick any of the 19 languages.

The interface uses [Lucide](https://lucide.dev) icons at one consistent size and slim themed scroll bars.

### Discord presence

Modal can show what you are playing as Discord Rich Presence, over Discord's local IPC (`src/Modal.Core/Discord`).

### Languages and translations

Modal ships in 19 languages: English (United States), English (United Kingdom) and 17 translations: bg-BG, cs-CZ,
de-AT, de-CH, de-DE, es-ES, es-US, fr-CA, fr-FR, hu-HU, nl-NL, pt-BR, pt-PT, sk-SK, sl-SI, sv-FI and sv-SE.
See [Translation file format](#translation-file-format).

### Onboarding

A first-run onboarding flow walks new players through getting set up and signing in. If you have instances in Prism
Launcher, it offers to copy them.

## Installation

**Windows**

1. Download `ModalSetup.exe` and run it. It installs for your user only, so no admin rights are needed.
2. Open Modal from the Start menu or the desktop shortcut, then sign in with the Microsoft account that owns Minecraft.

Prefer not to install? Unzip `Modal-portable.zip` anywhere and run `Modal.exe`. To uninstall, use *Installed apps* in
Windows Settings.

**macOS** (12 or newer)

1. Download `Modal-macos-arm64.dmg` for a Mac with Apple silicon (M1 and newer), or `Modal-macos-x64.dmg` for an Intel Mac.
   **Apple menu > About This Mac** says which one you have.
2. Open it and drag Modal into Applications.
3. Open Modal. It isn't notarized by Apple yet, so macOS stops it the first time. Choose **Done**, then go to
   **System Settings > Privacy & Security**, scroll down to the message about Modal and choose **Open Anyway**. You only
   do this once. Updates Modal installs itself don't need it.

On Apple silicon, Minecraft 1.19 and newer run natively. 1.18.2 and older only exist for Intel Macs, so they need Apple's
Rosetta. If it isn't installed, Modal says so when you press Play: open Terminal, enter `softwareupdate --install-rosetta`
and press Play again.

macOS asks before a game uses the microphone (for voice chat mods), and before Modal opens files you keep in Desktop,
Documents or Downloads. You can change your answers in **System Settings > Privacy & Security**. The game sandbox isn't
available on macOS.

**Linux**

1. Download `Modal-x86_64.AppImage`.
2. Make it executable and run it: `chmod +x Modal-x86_64.AppImage && ./Modal-x86_64.AppImage`

Settings › Linux has the graphics card, X11 or Wayland, GameMode, MangoHud, Zink, your distribution's GLFW, SDL and OpenAL,
environment variables, and a command to start the game through. Each instance can have its own.

- On a laptop with two graphics cards, games use the dedicated one unless you pick another.
- Minecraft 1.19 and newer can run on Wayland. 1.18.2 and older need X11 (XWayland is enough), unless you use your
  distribution's GLFW with 1.13 to 1.18.2.
- The Flatpak has no access to Wayland by default. To allow it:
  `flatpak override --user --socket=wayland io.github.ModalLauncher.Modal`
- The Flatpak can't see Prism Launcher's instances by default. To import them, let it read their folder:
  `flatpak override --user --filesystem=xdg-data/PrismLauncher/instances:ro io.github.ModalLauncher.Modal`. For Prism
  Launcher from Flathub, that folder is `~/.var/app/org.prismlauncher.PrismLauncher/data/PrismLauncher/instances`.
- Your distribution's SDL has to be 3.4 or newer for Minecraft 26.3 and up. With an older one, Modal uses Minecraft's own.
- Modal is built for x86-64 only.

**Updates**

Modal looks for a new version on GitHub when it starts and every 2 hours while it's open. If you've started Modal more
than 5 times in the last 2 hours, it skips the look at start, and the 2-hourly one still happens. When there's one, the
sidebar says so and nothing else happens until you click **Update**. Modal then downloads it (with
[Velopack](https://velopack.io)) and installs it when you close Modal, or straight away with **Restart now**. A new version
is offered once it has been out for a day. The one exception is an update marked critical, for a serious security problem:
it downloads by itself, and Modal can't be used until it's installed.

This works for the installed app, the portable zip, the Mac app and the AppImage. The .deb, .rpm, Flatpak and AUR packages are updated by your
package manager instead. Copies from before 1.1 can't update themselves: run `ModalSetup.exe` 1.1 or newer once, or
download the new portable zip or AppImage.

Modal's files aren't code-signed yet, so some antivirus apps may flag them. If yours does, restore the file and allow it.

## Building from source

You need the [.NET 8 SDK](https://dotnet.microsoft.com/download) or newer.

```bash
dotnet build Modal.sln
```

Run the launcher from source:

```bash
dotnet run --project src/Modal
```

Build the installer, a portable zip and the Linux AppImage into `artifacts/`:

```powershell
powershell -ExecutionPolicy Bypass -File build/build.ps1
```

`build/build.ps1`:

1. Publishes the launcher as a self-contained Windows app (no .NET install needed), precompiled with ReadyToRun.
2. Packs it with Velopack's `vpk` tool (`dotnet tool install -g vpk --version 1.2.161`). This makes the update files,
   `Modal-<version>-full.nupkg` and `releases.win.json`. If the last GitHub release has a package, it also makes a
   `-delta.nupkg`. Velopack's self-updating portable zip becomes `Modal-portable.zip`.
3. Publishes `ModalSetup.exe` with the full package embedded. Setup lays the app out the way Velopack expects:
   `current\Modal.exe`, with `Update.exe` beside `current`.
4. Builds a local Linux AppImage (`build/build-appimage.ps1`). The AppImage on GitHub is built by the release workflow
   with Velopack, so it can update itself.

Output: `artifacts/ModalSetup.exe`, `artifacts/Modal-portable.zip`, `artifacts/velopack/` and
`artifacts/Modal-x86_64.AppImage`. Attach `releases.win.json` and the version's `.nupkg` files from `artifacts/velopack/`
to the GitHub release along with the installer and the zip, or installed copies won't see the update.
Parameters: `-Configuration` (default `Release`) and `-Runtime` (default `win-x64`).

More developer notes (Microsoft Entra app setup, website export, adding Lucide icons) are in
[docs/DEVELOPMENT.md](docs/DEVELOPMENT.md).

## Project structure

```
src/Modal              The launcher app (MVVM with CommunityToolkit.Mvvm): views, view models, services,
                       Languages/*.tsv, THIRD-PARTY-NOTICES.txt
src/Modal.Core         Launcher engine (no UI): downloads, version resolution, Java runtimes,
                       Fabric/Quilt/Forge/NeoForge installers, launching, Microsoft auth,
                       Modrinth/CurseForge clients, settings, skins, servers, worlds, Discord
src/Modal.UI           Shared theme (colours, control themes), LucideIcon and ModalLogo controls, fonts
src/Modal.Installer    ModalSetup.exe
tests/Modal.Smoke      End-to-end checks against the real services
tools/Modal.IconGen    Renders the logo into src/Modal/Assets/modal.ico
tools/lucide           Generates icon geometry from lucide-static
build/                 build.ps1 (installer + portable zip + AppImage), build-appimage.ps1, Linux packaging
```

## Smoke tests

`tests/Modal.Smoke` runs end-to-end checks against the real services:

```bash
dotnet run --project tests/Modal.Smoke -- versions <mc>                 # list loader versions for every loader
dotnet run --project tests/Modal.Smoke -- install <mc> <loader> [ver]   # create and fully prepare an instance
dotnet run --project tests/Modal.Smoke -- boot <mc> <loader> [ver]      # prepare and start with a dummy offline account
dotnet run --project tests/Modal.Smoke -- mods <mc> <loader> <query>    # search Modrinth and install the top hit
dotnet run --project tests/Modal.Smoke -- content <mc> <type> <query>   # same for ResourcePack / DataPack / Shader
dotnet run --project tests/Modal.Smoke -- ping <address|all|parallel>   # Server List Ping
dotnet run --project tests/Modal.Smoke -- worldzip x                    # world archive extraction (incl. zip-slip)
dotnet run --project tests/Modal.Smoke -- serversdat x                  # write and read back servers.dat
dotnet run --project tests/Modal.Smoke -- security x                    # path, version, backup and download checks
dotnet run --project tests/Modal.Smoke -- switch x                      # switching versions with files held open
dotnet run --project tests/Modal.Smoke -- mac x                         # starting games on a Mac, on made-up ones
```

See the header of `tests/Modal.Smoke/Program.cs` for the full list.

## Translation file format

Translations live in `src/Modal/Languages/<locale>.tsv`, one string per line:

```
English<TAB>Translation
```

- Lines starting with `#` are comments.
- The English column is Modal's US English, exactly as the app shows it.
- `{0}` is a part that changes (looked up on its own too), `{0:n}` a number, `{0:t}` a text that is in the file itself.
- Brand and product names (Modal, Modrinth, CurseForge, Discord, Java, Minecraft, Fabric and so on) stay as they are.

New UI strings must be added to all 17 TSV files.

## Where data is stored

| What | Where |
| --- | --- |
| App (installed, Windows) | `%LOCALAPPDATA%\Programs\Modal`: the app in `current`, Velopack's `Update.exe` and downloaded updates in `packages` |
| Data folder | Windows `%APPDATA%\Modal`, Linux `$XDG_DATA_HOME/modal`, macOS `~/Library/Application Support/Modal`. Set `MODAL_HOME` to use another folder. |
| Instances | `<data>/instances` |
| Shared libraries, assets, versions, Java runtimes | `<data>/libraries`, `assets`, `versions`, `runtimes` |
| Servers you run on this PC | `<data>/servers` |
| Settings and accounts | `<data>/settings.json`, `accounts.json`. Secrets are encrypted. |
| Skin library | `<data>/skins` (PNG files plus `skins.json`) |
| Launcher log | `<data>/logs/modal.log` (update checks write here too) |
| Recent starts (for the update check) | `<data>/starts.txt` |

## Developer notes

- Avalonia 12's Roslyn source generators need a newer compiler than the .NET 8 SDK ships. Views therefore call
  `AvaloniaXamlLoader.Load(this)` themselves, and the generator is disabled in `Directory.Build.props`. Compiled
  bindings still work, because the XAML compiler is unaffected.
- UI spacing follows an 8px grid: every Margin, Padding and Spacing value is 0, 4 or a multiple of 8.
- Icons are Lucide, all at one size (18px) from the theme: `<ui:LucideIcon Kind="YourIcon" />`.

## FAQ

**Do I need to install Java?**
No. Modal downloads the Java runtime Mojang ships for each Minecraft version.

**Why does CurseForge ask for an API key?**
CurseForge requires a personal API key for now. Create one in the
[CurseForge for Studios console](https://console.curseforge.com/) and paste it when you open the CurseForge tab in
Discover, or under **Settings > Mod platforms**. Some CurseForge authors disable downloads through other apps; Modal
then links you to the file page instead.

**My antivirus flagged Modal.**
Modal's binaries aren't code-signed yet, and some machine-learning heuristics flag fresh unsigned .NET builds. Restore
the file and add an exclusion for the install folder.

**Where are my instances and logs?**
See [Where data is stored](#where-data-is-stored). Set `MODAL_HOME` to move everything.

**Are my Microsoft tokens safe?**
On Windows they are stored encrypted. On macOS and Linux they are in a file only your user account can read. They are used
only to sign in to Minecraft.

**Can I use Modal without installing it?**
Yes: unzip `Modal-portable.zip` and run `Modal.exe`, or use the AppImage on Linux. Both update themselves.

**How does Modal update?**
By itself, with Velopack. See *Updates* under [Installation](#installation).

## Contributing and security

- [CONTRIBUTING.md](CONTRIBUTING.md): how to build, test and send changes.
- [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md): how we treat each other, and how to report a problem.
- [SECURITY.md](SECURITY.md): how to report a vulnerability privately.
- Third-party licences: [src/Modal/THIRD-PARTY-NOTICES.txt](src/Modal/THIRD-PARTY-NOTICES.txt).

## License

Modal is licensed under the **GNU Affero General Public License v3.0 only** (`AGPL-3.0-only`). See [LICENSE](LICENSE).

Not an official Minecraft product. Not approved by or associated with Mojang or Microsoft. Minecraft is a trademark of
Mojang Synergies AB.
