# Developing Modal

Modal is a sleek Minecraft: Java Edition launcher built with [Avalonia](https://avaloniaui.net) 12 and .NET 8.

- **Every loader**: Vanilla, Fabric, Forge, NeoForge and Quilt, from legacy 1.12.2 up to the latest year-based versions (26.x).
- **Java handled for you**: each Minecraft version gets the Java runtime Mojang ships for it (8, 17, 21 or 25), downloaded on first launch.
- **Discover**: mods, resource packs, data packs and shaders from Modrinth and CurseForge, plus worlds from CurseForge. Required mod dependencies are installed automatically, and Quilt instances also accept Fabric mods. You can browse without picking an instance first; Modal asks where to install when you press Install (and which world, for data packs).
- **Servers**: a short list of featured servers with live player counts, MOTD and icon. *Play* adds the server to the instance's multiplayer list and joins it as soon as the game has loaded (Quick Play on 1.20+, `--server` on older versions).
- **Instances**: each instance's Content tab lists its mods, resource packs, shaders, data packs and worlds. Removed packs and worlds go to the Recycle Bin. Instance settings save as you change them.
- **Microsoft sign-in** in your own browser, or with a code on another device. Passkeys, 2FA and password managers all work. Tokens are encrypted with Windows DPAPI.
- **Skins and capes**: keep a library of skins (from a PNG file, or copied from any player's name), wear them with one click, switch between capes your account owns, and draw your own in the pixel editor. The editor has pencil, eraser, fill and picker tools, undo/redo, Classic/Slim arms, and live front and back previews.
- **Light on memory**: about 50 MB private memory while idle. It uses software rendering by default. Turn on *Settings → GPU acceleration* for very large or high-refresh screens; it costs about 80 MB more.
- **Dark by default**, with Light and System themes, a light-blue accent, [Lucide](https://lucide.dev) icons at one consistent size, and a few restrained animations (page transitions, dialog pop-in, toasts, card hover, skeleton loaders), slim themed scroll bars. "Reduce motion" turns them off.
- **A real installer**: `ModalSetup.exe`, per-user (no admin), with Start menu/desktop shortcuts, in-place updates and an entry in *Installed apps* for uninstalling.

## Building

You need the [.NET 8 SDK](https://dotnet.microsoft.com/download) or newer.

```bash
dotnet build Modal.sln
```

Run the launcher from source:

```bash
dotnet run --project src/Modal
```

Build the installer and a portable zip into `artifacts/`:

```bash
powershell -ExecutionPolicy Bypass -File build/build.ps1
```

### macOS

`packaging/macos/build.sh <arm64|x64> <version> [out folder]` makes `Modal.app`, `Modal-macos-<arch>.dmg` and the update
packages. It needs a Mac with the .NET 8 SDK, Xcode's command line tools and Velopack's `vpk`. On another system it stops
after an unsigned `Modal.app` and a `.tar.gz` of it.

- `Info.plist` has the bundle's settings: the minimum macOS (12, the oldest .NET 8 supports), `modal://` links, the module
  file type, and the reasons macOS shows when it asks for a permission.
- `entitlements.plist` is what .NET needs to run under the hardened runtime, and the microphone for voice chat mods.
- Each processor has its own update channel, `osx-arm64` and `osx-x64`.

The release workflow builds both on GitHub's Macs. It installs the app from its disk image, checks that it shows its window
and prepares two games, and uploads nothing if one of these fails.

Without an Apple Developer account the app is signed ad hoc, and players have to allow it once in System Settings. With
one, add these repository secrets, and the workflow signs and notarizes it:

| Secret | What it is |
|---|---|
| `MACOS_CERTIFICATE` | A Developer ID Application certificate with its key, as a `.p12` file in base64 |
| `MACOS_CERTIFICATE_PASSWORD` | That file's password |
| `MACOS_SIGN_IDENTITY` | `Developer ID Application: Name (TEAMID)` |
| `MACOS_NOTARY_APPLE_ID`, `MACOS_NOTARY_TEAM_ID`, `MACOS_NOTARY_PASSWORD` | The account, its team and an app-specific password, for notarizing |

Code for the Mac is in `src/Modal.Core/Mac` (starting games), `src/Modal/Services/MacApp.cs` (menus, the Dock, links and
files) and `src/Modal/Views/MainWindow.Mac.cs` (the window). `src/Modal/MacWords.tsv` has the texts a Mac says differently,
such as Finder and ⌘: add a line when a new text says PC, Ctrl, File Explorer or Recycle Bin.

## One-time setup

### Microsoft sign-in

Sign-in is built in: players just choose **Sign in** and use their Microsoft account. Every sign-in uses Modal's own
Microsoft Entra app, `c36a9fb6-4f2a-41ff-90bd-ae7cc92031eb` (`MicrosoftClientIds.BuiltIn` in
`src/Modal.Core/Auth/MicrosoftClientIds.cs`), which Mojang has approved for the Minecraft API. There's no way to pick
another one in the app. If it's ever replaced, the new app's registration in the
[Azure portal](https://portal.azure.com/#view/Microsoft_AAD_RegisteredApps/ApplicationsListBlade) needs:

- *Supported account types*: **Personal Microsoft accounts** (alone, or together with organizational accounts). Minecraft
  accounts are personal accounts; an app limited to one organization fails with `AADSTS700016` / `AADSTS50059`.
- *Authentication*: the **Mobile and desktop applications** platform with the redirect URI `http://localhost`, and
  **Allow public client flows** set to **Yes** (for "Use another device").
- **Minecraft API access** from Mojang ([review form](https://aka.ms/mce-reviewappid)). Until it's approved, Minecraft
  refuses the sign-in after the Microsoft step.

Modal tries `http://localhost`, then `https://login.microsoftonline.com/common/oauth2/nativeclient`, then
`https://login.live.com/oauth20_desktop.srf`, and remembers the redirect address that works.

### CurseForge (optional)

Modrinth works out of the box. CurseForge requires a personal API key for now: create one in the [CurseForge for Studios console](https://console.curseforge.com/) and paste it when you open the CurseForge tab in **Discover**, or under **Settings → Mod platforms**. Some CurseForge authors disable downloads through other apps. Modal then links you to the file page instead of downloading it.

## Where things live

| What | Where |
| --- | --- |
| App (installed) | `%LOCALAPPDATA%\Programs\Modal` |
| Instances, libraries, assets, Java runtimes | `%APPDATA%\Modal`. Set `MODAL_HOME` to use another folder. |
| Settings and accounts | `%APPDATA%\Modal\settings.json`, `accounts.json`. Secrets are encrypted. |
| Skin library | `%APPDATA%\Modal\skins` (PNG files plus `skins.json`) |
| Launcher log | `%APPDATA%\Modal\logs\modal.log` |

Each instance has its own folder with an `instance.json` and a `minecraft/` game directory (mods, saves, config…).

## Project layout

```
src/Modal.Core        Launcher engine (no UI): downloads, version resolution, Java runtimes,
                      Fabric/Quilt/Forge/NeoForge installers, launching, Microsoft auth,
                      Modrinth/CurseForge clients, settings
src/Modal.UI          Shared theme (colours, control themes) + LucideIcon and ModalLogo controls
src/Modal             The launcher app (MVVM with CommunityToolkit.Mvvm)
src/Modal.Installer   ModalSetup.exe
tests/Modal.Smoke     End-to-end checks against the real services (see Program.cs for commands)
tools/lucide          Generates icon geometry from lucide-static (add names to ICONS and re-run)
tools/Modal.IconGen   Renders the logo into src/Modal/Assets/modal.ico
```

### Adding a Lucide icon

Add its name, as on lucide.dev, to `ICONS` in `tools/lucide/generate.mjs`, then run:

```bash
node tools/lucide/generate.mjs
```

Use it as `<ui:LucideIcon Kind="YourIcon" />`. All icons share one size (18px) from the theme.

## Antivirus false positives

Modal's binaries aren't code-signed. Machine-learning antivirus heuristics, for example Malwarebytes' "MachineLearning/Anomalous", can flag fresh unsigned .NET builds and quarantine `Modal.dll` or `Modal.exe`. If that happens, restore the file and add an exclusion for the project or install folder. For a public release, sign the executables (Authenticode) and report the false positive to the vendor.

## Notes

- Avalonia 12's Roslyn source generators need a newer compiler than the .NET 8 SDK ships. Views therefore call `AvaloniaXamlLoader.Load(this)` themselves, and the generator is disabled in `Directory.Build.props`. Compiled bindings still work, because the XAML compiler is unaffected.
- Not affiliated with Mojang or Microsoft. Minecraft is a trademark of Mojang Synergies AB.
