# Modal's changes to modrinth-sandbox

This is Modrinth's `modrinth-sandbox` crate (MIT OR Apache-2.0, © Modrinth) from
[modrinth/code](https://github.com/modrinth/code) at commit `7824492ad43c4dfdc131f89323708c8b42037a98`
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
4. **Each sandbox has its own app id** (Linux, `fake_flatpak_app_name`), derived from `app_container_name` (Modal
   sends one per instance), so document-portal grants made for one instance aren't open to the others (or to the
   Modrinth App's sandbox).
5. **Each game's home and AppData are its own on Windows** (`PERSISTENT_ENVIRONMENT` in `src/minecraft.rs`, and
   `src/backend/windows/appcontainer.rs` only filling in what the command doesn't set). `HOME`, `USERPROFILE`,
   `APPDATA`, `LOCALAPPDATA`, `TEMP` and `user.home` pointed at the AppContainer's own folders, which every game in
   the container shares; with `persistent_dir` set they now point inside it, as on Linux.
6. **The game's home folders are repaired before use** (`repair_dir` in `src/minecraft.rs`). The game can write
   there, so it could leave a file or a link where a folder goes, making the next launch fail (or land elsewhere).
   Anything in the way is removed, never followed.
7. **The AppContainer's own folders are emptied before each game** (`empty_folder`, Windows): `LocalState`,
   `RoamingState`, `TempState` and `AC\Temp`, which every game in the container can write, so one instance's game
   can't leave something there for another's.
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

`cargo test -p modrinth-sandbox modal_tests` checks the first and sixth; `pulse_proxy`'s own test checks the
filter's reading of requests.
