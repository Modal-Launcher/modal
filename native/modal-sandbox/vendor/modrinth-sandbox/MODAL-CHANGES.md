# Modal's changes to modrinth-sandbox

This is Modrinth's `modrinth-sandbox` crate (MIT OR Apache-2.0, © Modrinth) from
[modrinth/code](https://github.com/modrinth/code) at commit `46880e161bf415a2fd1dd5ece43fd2bbaa43b695`
(`packages/modrinth-sandbox`). The licences are `LICENSE-MIT` and `LICENSE-APACHE` here.

Left out of the copy: the agent's Gradle cache, `agent/obfuscation/mappings.tar.zst` and `generate.py` (not used to
build), the examples, the C header and its cbindgen config. `Cargo.toml` names its dependencies' versions directly
instead of taking them from Modrinth's workspace, and has no dev-dependencies.

Modal changed these, each marked "Modal" in the code:

1. **The login proxy only signs the game's own requests** (`src/api/service.rs`, `game_may_send`). It used to put
   the real access token on any request to Mojang's services, session server or Realms, with any method, so a mod
   could rename the account, change skins and capes, or run the player's Realms. Now reads are allowed, and of the
   requests that change something only joining a server (on the session server, or the join address discovery
   gave), chat signing keys, player reports, telemetry, the chat filter setting, player lookups and the player's own
   side of Realms (accepting or declining an invite by number, the terms, region pings, notifications). Paths with
   `%`, `;`, `\` or `//` are refused. Everything else gets 403. Redirects aren't followed (they'd carry the token to a
   request that wasn't checked), and only a few request headers are passed on (no `X-HTTP-Method-Override`,
   `X-Forwarded-For` and the like).
2. **The local network is opt-in on Windows** (`allow_local_network` on `SandboxCommand` and `MinecraftCommand`,
   `src/backend/windows/appcontainer.rs`). With network access the AppContainer used to get `internetClientServer`
   and `privateNetworkClientServer`, which let a mod reach every device on the local network and accept connections.
   Without `allow_local_network` it now gets only `internetClient`. The loopback exemption stays: the game reaches the
   sandbox API on 127.0.0.1.
3. **Nothing on `PATH` inside the home folder is exposed** (Linux, `src/backend/linux/bubblewrap.rs`).
   `~/.local/bin`, `~/bin` and the like hold the user's own scripts; only `PATH` entries containing home were skipped.
4. **Each sandbox has its own app id** (Linux, `fake_flatpak_app_name`), derived from `sandbox_name` (Modal
   sends one per instance), so document-portal grants made for one instance aren't open to the others (or to the
   Modrinth App's sandbox).
5. **Each game's home and AppData are its own on Windows** (`PERSISTENT_ENVIRONMENT` in `src/minecraft.rs`, and
   `src/backend/windows/appcontainer.rs` only filling in what the command doesn't set). `HOME`, `USERPROFILE`,
   `APPDATA`, `LOCALAPPDATA`, `TEMP` and `user.home` pointed at the AppContainer's own folders, which every game in
   the container shares; with `persistent_dir` set they now point inside it, as on Linux. The links to shared folders
   that stand in the home (`linking.rs`) go into that home too. Windows overrides `LOCALAPPDATA`, `TEMP` and `TMP`
   when it starts the game, with `Packages\<container>\AC` under the `LOCALAPPDATA` it was given: that folder is made in
   the game's own AppData (`own_local_appdata`).
6. **The game's home folders are repaired before use** (`repair_dir` in `src/minecraft.rs`). The game can write
   there, so it could leave a file or a link where a folder goes, making the next launch fail (or land elsewhere).
   Anything in the way is removed, never followed.
7. **The AppContainer's own folders are emptied before each game** (`empty_folder` and `empty_container_folder`,
   Windows): `LocalState`, `RoamingState`, `TempState` and all of `AC` but the caches Windows and the graphics drivers
   keep there (`KEPT_IN_CONTAINER`). Every game in the container can write them, so one instance's game can't leave
   something there for another's.
8. **SignalRGB's effects folder is read-only** (`signalrgb_effects_dir`). SignalRGB runs those effects outside any
   sandbox, and every instance shares the folder.
9. **The game's file dialogs say the game is asking** (`handle_request_open_file_dialog`): the title starts with
   "Minecraft (sandboxed) asks", the game can't word the button, and only one dialog shows at a time, not right
   after the last.
10. **Only this user's programs may use the sandbox service** (Linux, `connection_from_this_user`). The stand-in
    token and the agent's secret are on the game's command line, which other users of the computer can read.
11. **Sound goes through a filter** (Linux, `src/backend/linux/pulse_proxy.rs`, in both the Bubblewrap and the
    Flatpak backend). Any client of PulseAudio (or PipeWire's PulseAudio server) can ask it to load a module, some of
    which load a library from a path the client names, outside the sandbox. The game gets a socket that refuses
    those requests (and shared memory, which would carry requests past it) instead of the server's own, and neither
    PipeWire's own socket nor the server's cookie.
12. **No Wayland socket when there's an X display** (Linux). Minecraft draws through X11; some Wayland compositors
    let any client capture the screen and type into other windows.
13. **The Flatpak backend's D-Bus proxy doesn't speak for the launcher** (`speaks_as_launcher` in
    `src/backend/linux/dbus_proxy.rs`). There it runs as the launcher itself, so the portals that act as their caller
    (Account, Camera, Location, Notification, Secret) and the document store are left out. The game no longer gets
    the input devices there either.

14. **The game can't reach the host's abstract Unix sockets** (Linux, `src/abstract_sockets.rs`, both backends).
    They belong to the network namespace, which the game shares for its network, so a mod could connect to the real
    session bus when it's on one (`unix:abstract=...`) and have a desktop service run a program outside the sandbox.
    Where Landlock can scope abstract sockets (Linux 6.12), the game is started through Modal's helper
    (`abstract_socket_wrapper`), which restricts itself and then runs Java. X is given under a display number with
    no abstract socket on the host (libxcb up to 1.17 only falls back to the file socket when the abstract one doesn't
    exist), with the X authority cookies renumbered to it. Without Landlock's scoping, the sandbox doesn't start
    when the session bus is abstract.
15. **The game may not log the player off, change system settings or switch desktops** (Windows, job object UI
    limits in `src/backend/windows/mod.rs`).
16. **A game doesn't start while an earlier one's access can't be taken back** (Windows, `AccessNotRevoked` in
    `src/backend/windows/appcontainer.rs`). Every game shares the AppContainer, so it would have that access too.
    It used to be logged and the game started anyway.
17. **The sandbox declines, rather than fails, when the way out is on this computer** (`Refused` in `src/lib.rs`). On
    Linux without Landlock's abstract socket scoping (before 6.12) the game only starts when the host has no
    abstract sockets but X's (input methods and buses are ways out); a PulseAudio-protocol server listening on TCP
    4713 stops it too (the game shares the network and could reach the server past the sound filter); the Flatpak
    backend no longer drops the block when the host uses the game's display number. The helper reports these apart
    (exit 91), so turning the sandbox off isn't what Modal offers.
18. **X display numbers are picked at random** (`free_display`), from 1000-59999: a game can claim (bind) abstract
    socket names, and claiming a short run used to make other instances' starts fail.
19. **No X for a forwarded display** (Linux): a `DISPLAY` that isn't local (SSH's `localhost:10.0`) no longer binds
    `/tmp/.X11-unix/X0` and every X authority cookie.
20. **Shared folders are optional** (`SandboxCommand::optional_paths`, Windows). Another game can recreate a folder
    shared with this one with permissions of its own: access that can't be granted to it is skipped, and write
    access that can't be taken back (the game's permissions, not the grant) is dropped, never an administrator
    prompt or a failed start.
21. **Home folders a game locked are moved aside** (`repair_dir`), and emptying the AppContainer's own folders never
    goes through a junction a game left there (`empty_folder`).
22. **The login proxy passes on GET, HEAD, POST and PUT only, spelled exactly** (`proxied_method` in
    `src/api/service.rs`). Methods were compared ignoring case but sent on as the game spelled them, so `get` passed
    as a GET (allowed anywhere) while the server was free to read it as something else.
23. **Links the game opens are checked harder** (`handle_request_open_uri`). One a second (no flood of tabs or
    programs); none with a user name or password (`https://minecraft.net@example.com` goes to example.com); Steam and
    SignalRGB links only in the exact forms Minecraft and its mods use (no port or fragment, an app id of digits, an
    effect name without `/`, `\`, `%` or `..`); a `file:` link is checked again where it really leads, after
    following links.
24. **A dropped file is checked and lent as itself** (`handle_request_request_access`). The path has to be absolute;
    it's resolved first, and the real file (a plain file, not a folder or a link the game could point elsewhere after
    the check) is what's checked, read as a zip and lent. Each refusal counts, and after eight the game can't ask any
    more, so it can't probe which files exist.
25. **File dialogs give no more than was picked** (`handle_request_open_file_dialog`). The title drops control and
    invisible characters (right-to-left overrides could turn `exe.png` around) and is cut at 80; a filter's extension
    is letters, digits, `_` and `-` only, and its label always shows it, so a filter can't call `.lnk` files
    "Screenshots"; a save dialog's suggested name is dropped when it's hidden, runnable or already there (the game
    picks the folder, not a file to overwrite); a picked network share, device name or blocked path is refused; and
    a file picked to open is lent read-only (it used to be read-write when the file allowed it).
26. **Dropped files are lent read-only, and never from a share** (Windows, `drag_intercept.rs`). Files dropped on the
    game from a network share or a device path (before or after following links) are skipped.
27. **A file the game opens is a private copy** (Linux, `private_copy` in `src/api/desktop/launch_file.rs`). Opened
    without following links, it has to be a plain file of at most 1 GiB, and it's copied into a folder only this
    user can open (checked to be ours, mode 0700), under a new random name created without following links. Copies
    older than an hour are removed.
28. **The shared file system passes on only plain files and folders** (Linux, `file_sharing.rs`). Opening anything
    else (a FIFO, socket or device in a shared folder) fails, including through `create` on a name that's already
    there, opens never block or take a terminal,
    `O_TRUNC` counts as writing, `mknod` makes only plain files and folders, and the game can't make links. Files it
    makes or changes are never executable, set-user-id, set-group-id or sticky.
29. **More file types count as runnable** (`EXECUTABLE_EXTENSIONS` in `src/path_access.rs`). On Windows: Office
    files with macros (`docm`, `xlsm`, `pptm`...), Access databases, disk images (`iso`, `img`, `vhd(x)`), `cab`,
    `msu`, certificates, `rdp`, `wsb`, `vsix`, `vsto`, `mht(ml)`, `iqy`, `slk` and the old PowerShell types. On Linux:
    Windows' own (`exe`, `bat`, `lnk`, `msi`... which Wine runs), `lua`, `love`, `php`, `pyw`, `tcl`, browser and
    desktop extensions (`crx`, `xpi`, `plasmoid`, `kwinscript`).
30. **More of the home folder is off limits** (`HARD_BLOCKED_IN_HOME` in `src/default_path_rules.rs`): shell and
    session startup files (`.bash_aliases`, `.xprofile`, `.xsession`, `.pam_environment`, `.zlogin`...), tools that
    run commands from their settings (`.vimrc`, `.emacs`, `.gdbinit`, `.tmux.conf`, Gradle's init scripts), session
    keys (`.Xauthority`, `.ICEauthority`, PulseAudio's cookie), shell and database histories, more credentials (cloud,
    database, Vault, Terraform, Yarn, NuGet, Steam, wallets, the Modrinth app's database, PolyMC's accounts) and the
    Flatpak and Snap browsers and messengers.
31. **Places programs are loaded from can't be written** (`HARD_BLOCKED_WRITE_IN_HOME`): `~/bin`, `~/.local/lib`,
    language toolchains (`.cargo/bin`, `.rustup`, `.nvm`, `.pyenv`, `.deno`, `.bun`, `go/bin`...), editors'
    extensions (`.vscode`, `.cursor`), and the desktop's plugins, services and file associations under
    `~/.local/share` (GNOME Shell, KDE, Nautilus, Nemo, Xfce, `mime`, Flatpak).
32. **Sockets and devices can't be handed over** (Linux, `HARD_BLOCKED_SYSTEM`): `/dev`, `/sys`, `/run/user`, the
    runtime folder (`XDG_RUNTIME_DIR`), the SSH agent and GnuPG, the system bus, Docker, Podman, containerd, libvirt,
    CUPS, smart cards, snapd, and X's sockets. The document portal (`$XDG_RUNTIME_DIR/doc`) stays readable, since a
    file dragged out of a Flatpak app is there. The sandbox still shows the game the devices it needs itself.
33. **Disk names without the disks** (Linux, `DEV_INFO_RO` in `bubblewrap.rs`): `/dev/disk/by-uuid`, `/dev/mapper`
    and the loop, RAM and device-mapper nodes are bound read-only and without device access, so a user in the
    `disk` group can't have the game read a disk raw.
34. **Access goes where the path leads now** (Windows, `expose_path` in `appcontainer.rs`). The resolved path is
    checked against the rules (and for leading to a share or device) again just before the grant, not only the path
    as given.
35. **The sound filter refuses more** (`BLOCKED` in `pulse_proxy.rs`): moving other programs' streams (where their
    sound goes, or what they record), default devices, card profiles, ports, suspending devices, and messages to the
    server's own modules (`SEND_OBJECT_MESSAGE`).
36. **The service listens on the port it was given** (`SandboxApiService::with_listener`). The port used to be
    chosen, let go and bound again, and when something else took it in between, the game was started pointing there
    anyway, sending it the service's secret and the stand-in token.
37. **No access to Discord** (`get_discord_rpc_paths`, left out of `src/minecraft.rs`). Modrinth lets the game open
    Discord's local socket for mods that set a status. Whatever can open it can also read which Discord account is
    signed in, and Modal shows the game's status itself.
38. **Showing a file in its folder works on Windows** (`src/api/desktop/open_dir.rs`). The path is canonical
    (`\\?\C:\...`), which `ILCreateFromPathW` doesn't take, so nothing opened. What the game asks to be shown is checked
    like a file it opens (23).
39. **Files moved into the game's folders can be read right away** (Windows, `src/backend/windows/moved_in.rs`). A file
    moved from elsewhere on the drive keeps its permissions, so a shader pack dragged from Downloads into the open
    shader pack folder couldn't be read until the next launch. The folders the game may change are watched, and what's
    moved in inherits from its folder. Links, hard links, files that lead outside the folder and ones with inheriting
    turned off are left alone.

`cargo test modal_tests` checks the first, sixth, seventh, fourteenth, eighteenth, twenty-second, thirty-eighth and
thirty-ninth (X authority renumbering, reading abstract socket names, telling an abstract session bus, random display numbers, the proxy's
methods); `pulse_proxy`'s own test checks the filter's reading of requests.
