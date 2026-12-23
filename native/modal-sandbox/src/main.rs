//! Starts Minecraft inside an OS sandbox for Modal (Windows AppContainer, macOS Seatbelt, Linux Bubblewrap or the
//! Flatpak portal), using Modrinth's `modrinth-sandbox` crate (MIT OR Apache-2.0).
//!
//! Modal starts this in place of Java and writes one line of JSON (a [`Launch`]) to its standard input. The game's
//! output comes back on this process's standard output and error, and this exits with the game's exit code. Ending
//! this process ends the game.
//!
//! The game never sees the account's access token: it gets a stand-in, and the sandbox's local service puts the real
//! one on the requests that need it (joining servers, skins and so on).
//!
//! When the sandbox itself fails, this says so on standard error as `[Modal sandbox <tag>] <why>` and exits with
//! 87 when the sandbox can't run on this computer, 88 when another game is already running in the same sandbox, or
//! 89 when this launch's files couldn't be prepared. The tag is a random one Modal sends with the launch: the game
//! never sees it, so a mod can't pass its own words off as the sandbox failing (and get Modal to offer turning the
//! sandbox off). Files the game can change (its home folder) are repaired before use, so a mod can't make the
//! sandbox fail either.
//!
//! On Linux the game is started through this same executable (`--modal-block-abstract-sockets -- java ...`), inside
//! the sandbox: it keeps itself from the host's abstract Unix sockets with Landlock, then becomes Java. A copy is kept
//! in the launcher files folder, where both Linux sandboxes can show it to the game. Exit code 90 means the sandbox
//! couldn't take back access an earlier game was given (Windows), so this one didn't start, and 91 that it declined
//! to start the game because of something on this computer the game could reach (Linux: abstract sockets on a kernel
//! without Landlock's scoping, a sound server on the network).
//!
//! The same executable is the sandbox's setup helper (`--modrinth-sandbox-helper`), which may be started with
//! administrator rights once, to let the sandbox reach servers on this computer (localhost).

use std::{
    collections::BTreeMap,
    io::{BufRead, BufReader, PipeReader, Read, Write},
    net::{Ipv4Addr, TcpListener},
    path::PathBuf,
    process::ExitCode,
    sync::{Arc, OnceLock},
};

use anyhow::Result;
use modrinth_sandbox::{
    PathRule, SandboxArg, SandboxEnv, SandboxStdio,
    api::{SandboxApiLauncher, SandboxApiService},
    minecraft::{MinecraftCommand, MinecraftLoggingConfig, setup_minecraft_command},
};
use serde::Deserialize;
use tokio::io::AsyncBufReadExt;
use uuid::Uuid;

/// What Modal sends. Paths are on this computer; the sandbox shows them at the same place inside.
#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct Launch {
    /// The Java runtime's folder (the one holding `bin`).
    java_home: PathBuf,
    classpath: Vec<PathBuf>,
    natives: PathBuf,
    assets: PathBuf,
    /// The instance's game folder: the only place the game can change.
    instance: PathBuf,
    /// The game's home folder (the instance's own).
    home: PathBuf,
    /// Where this writes the sandbox's Java agent. The game can't write here.
    launcher_files: PathBuf,
    logging_config: Option<PathBuf>,
    logging_argument: Option<String>,
    /// More files and folders the game may read (libraries, FreeType, ...).
    #[serde(default)]
    read_only: Vec<PathBuf>,
    /// More folders the game may change: the ones the player shares with other instances (Settings › Sync).
    #[serde(default)]
    read_write: Vec<PathBuf>,
    /// JVM options without the classpath, library path and logging ones (the sandbox adds those).
    jvm_args: Vec<String>,
    main_class: String,
    game_args: Vec<String>,
    /// Stands for the access token in `game_args`; replaced with the stand-in token.
    token_placeholder: String,
    account_uuid: String,
    access_token: String,
    /// Marks this helper's own error lines (see the top of this file).
    #[serde(default)]
    error_tag: String,
    /// The sandbox's name: the AppContainer on Windows (one for every instance, so one game at a time), the app id
    /// on Linux (one per instance). Only one game runs under a name at a time.
    #[serde(default)]
    container_name: String,
    /// Let the game reach servers on this computer and the local network (Windows; Linux always can).
    #[serde(default)]
    allow_local_network: bool,
    /// Variables for the game beside the ones the sandbox passes on by itself (Linux: the graphics card, overlays and
    /// what the player set). Those that lead to a server or socket are still the sandbox's own to set.
    #[serde(default)]
    environment: BTreeMap<String, String>,
    /// Files the game may never be given, not even by the player picking them in a file dialog (Modal's own logins
    /// and settings).
    #[serde(default)]
    blocked: Vec<PathBuf>,
    /// Folders the game can't be given once it runs (Modal's own folder); what it starts with may be inside.
    #[serde(default)]
    soft_blocked: Vec<PathBuf>,
}

static ERROR_TAG: OnceLock<String> = OnceLock::new();

/// The sandbox can't run on this computer (or the launch couldn't be read).
const SANDBOX_FAILED: u8 = 87;
/// Another game is already running under the same sandbox name.
const SANDBOX_BUSY: u8 = 88;
/// This launch's files couldn't be prepared.
const LAUNCH_FILES_FAILED: u8 = 89;
/// Access an earlier game was given couldn't be taken back (Windows).
const ACCESS_NOT_REVOKED: u8 = 90;
/// The sandbox declined to start the game because of something on this computer a game could reach, or could have
/// set up itself (see `modrinth_sandbox::Refused`): turning the sandbox off isn't the way out of that.
const SANDBOX_REFUSED: u8 = 91;

/// Variables the sandbox sets for the game itself, whatever the launch says.
const KEPT_BY_THE_SANDBOX: &[&str] = &[
    "DBUS_SESSION_BUS_ADDRESS",
    "DBUS_SYSTEM_BUS_ADDRESS",
    "DISPLAY",
    "PIPEWIRE_REMOTE",
    "PULSE_SERVER",
    "WAYLAND_DISPLAY",
    "XAUTHORITY",
    "XDG_RUNTIME_DIR",
];

struct Failure(u8, anyhow::Error);

trait Stage<T> {
    fn stage(self, code: u8, what: &'static str) -> Result<T, Failure>;
}

impl<T, E: Into<anyhow::Error>> Stage<T> for Result<T, E> {
    fn stage(self, code: u8, what: &'static str) -> Result<T, Failure> {
        self.map_err(|err| Failure(code, err.into().context(what)))
    }
}

/// The AppContainer's name: letters, digits, dots and dashes, at most 64 characters (Windows' limit).
fn container_name(wanted: &str) -> String {
    let ok = !wanted.is_empty()
        && wanted.len() <= 64
        && wanted.chars().all(|c| c.is_ascii_alphanumeric() || c == '.' || c == '-');
    if ok { wanted.to_owned() } else { "ModalMinecraftSandbox".to_owned() }
}

struct Account {
    token: Arc<str>,
}

impl SandboxApiLauncher for Account {
    fn login(&self, _uuid: Uuid, token: tokio::sync::oneshot::Sender<Arc<str>>) {
        _ = token.send(self.token.clone());
    }
}

fn main() -> ExitCode {
    // Inside the sandbox: block the host's abstract sockets, then become the game.
    let arguments: Vec<std::ffi::OsString> = std::env::args_os().collect();
    if arguments.get(1).is_some_and(|a| a == modrinth_sandbox::abstract_sockets::WRAPPER_ARGUMENT) {
        return run_blocked(&arguments[2..]);
    }

    match modrinth_sandbox::helper::run_default() {
        Ok(true) => return ExitCode::SUCCESS,
        Ok(false) => {}
        Err(err) => {
            eprintln!("[Modal sandbox] setup helper failed: {err:#}");
            return ExitCode::FAILURE;
        }
    }

    let runtime = tokio::runtime::Builder::new_multi_thread().enable_all().build().expect("tokio runtime");
    match runtime.block_on(run()) {
        Ok(code) => {
            runtime.shutdown_timeout(std::time::Duration::from_secs(1));
            std::process::exit(code)
        }
        Err(Failure(code, err)) => {
            // Modal looks for this prefix (with its tag) to tell the sandbox failing apart from the game failing.
            match ERROR_TAG.get() {
                Some(tag) => eprintln!("[Modal sandbox {tag}] {err:#}"),
                None => eprintln!("[Modal sandbox] {err:#}"),
            }
            ExitCode::from(code)
        }
    }
}

async fn run() -> Result<i32, Failure> {
    let mut line = String::new();
    tokio::io::BufReader::new(tokio::io::stdin()).read_line(&mut line).await.stage(SANDBOX_FAILED, "reading the launch")?;
    let launch: Launch = serde_json::from_str(&line).stage(SANDBOX_FAILED, "reading the launch")?;
    if !launch.error_tag.is_empty() {
        _ = ERROR_TAG.set(launch.error_tag.clone());
    }
    let container = container_name(&launch.container_name);

    // Held until this process ends (and the game with it). Modal checks for a running game itself, but not across
    // restarts of Modal or a second copy of it; this does.
    let _lock = hold_lock(&launch.launcher_files, &container)?;

    let env = SandboxEnv::new().await.stage(SANDBOX_FAILED, "setting up the sandbox")?;

    let uuid = Uuid::parse_str(&launch.account_uuid).unwrap_or_default();
    // The service listens on the port it was given here, never on one chosen, let go and bound again.
    let api = TcpListener::bind((Ipv4Addr::LOCALHOST, 0))
        .and_then(|listener| {
            SandboxApiService::with_listener(listener, Arc::new(Account { token: launch.access_token.into() }))
        })
        .stage(SANDBOX_FAILED, "listening for the game on this computer")?
        .start(uuid);
    let stand_in = api.get_dummy_access_token();

    let mut command = MinecraftCommand::default();
    command.sandbox_api_child = Some(api);
    command.jre_path = launch.java_home;
    command.classpath = launch.classpath;
    command.natives_path = launch.natives;
    command.assets_path = launch.assets;
    command.instance_path = launch.instance;
    command.persistent_dir = Some(launch.home);
    command.launcher_files_dir = Some(launch.launcher_files);
    command.read_only_paths = launch.read_only;
    command.read_write_paths = launch.read_write;
    #[cfg(target_os = "linux")]
    {
        let launcher_files = command.launcher_files_dir.clone().unwrap_or_default();
        command.abstract_socket_wrapper = Some(
            tokio::task::spawn_blocking(move || wrapper_copy(&launcher_files))
                .await
                .map_err(std::io::Error::other)
                .and_then(|copy| copy)
                .stage(LAUNCH_FILES_FAILED, "copying the sandbox helper for the game")?,
        );
    }
    if let (Some(path), Some(argument)) = (launch.logging_config, launch.logging_argument) {
        command.logging_config = Some(MinecraftLoggingConfig { path, argument });
    }
    command.allow_network = true;
    command.allow_local_network = launch.allow_local_network;
    command.path_rules = launch
        .soft_blocked
        .into_iter()
        .map(PathRule::SoftBlock)
        .chain(launch.blocked.into_iter().map(PathRule::HardBlock))
        .collect();
    command.jvm_args = launch.jvm_args.into_iter().map(SandboxArg::from).collect();
    command.main_class = launch.main_class.into();
    command.main_class_args = launch
        .game_args
        .into_iter()
        .map(|a| SandboxArg::from(a.replace(&launch.token_placeholder, &stand_in)))
        .collect();
    command.extra_environment = launch
        .environment
        .into_iter()
        // Never the way out of the sandbox a variable can be: its own bus, sound and display addresses stay.
        .filter(|(name, _)| !KEPT_BY_THE_SANDBOX.contains(&name.as_str()))
        .map(|(name, value)| (name.into(), value.into()))
        .chain([("INSIDE_MODAL_SANDBOX".into(), "1".into())])
        .collect();
    command.stdin = SandboxStdio::Null;
    command.stdout = SandboxStdio::Pipe;
    command.stderr = SandboxStdio::Pipe;

    let mut command =
        setup_minecraft_command(command).await.stage(LAUNCH_FILES_FAILED, "preparing the game's files for the sandbox")?;
    // Modal's own sandbox, separate from the Modrinth App's.
    command.app_container_name = container.into();
    command.app_container_description = "Sandbox for Minecraft started by the Modal launcher".into();

    let mut child = env.spawn(command).await.map_err(|err| {
        let err: anyhow::Error = err.into();
        let code = if err.chain().any(|cause| cause.is::<modrinth_sandbox::AccessNotRevoked>()) {
            ACCESS_NOT_REVOKED
        } else if err.chain().any(|cause| cause.is::<modrinth_sandbox::Refused>()) {
            SANDBOX_REFUSED
        } else {
            SANDBOX_FAILED
        };
        Failure(code, err.context("starting the game in the sandbox"))
    })?;
    let out = forward(child.stdout.take(), || Box::new(std::io::stdout()));
    let err = forward(child.stderr.take(), || Box::new(std::io::stderr()));
    let status = child.wait().await.stage(SANDBOX_FAILED, "waiting for the game")?;
    for task in [out, err].into_iter().flatten() {
        _ = task.await;
    }
    Ok(status.code().unwrap_or(1))
}

/// An exclusive lock on `<Modal>/sandbox/running-<name>.lock` (next to the launcher files folder, out of the game's
/// reach), or [`SANDBOX_BUSY`] when another game holds it.
fn hold_lock(launcher_files: &std::path::Path, container: &str) -> Result<std::fs::File, Failure> {
    let folder = launcher_files.parent().unwrap_or(launcher_files);
    std::fs::create_dir_all(folder).stage(SANDBOX_FAILED, "creating the sandbox folder")?;
    let file = std::fs::OpenOptions::new()
        .create(true)
        .truncate(false)
        .write(true)
        .open(folder.join(format!("running-{container}.lock")))
        .stage(SANDBOX_FAILED, "opening the sandbox's lock")?;
    match file.try_lock() {
        Ok(()) => Ok(file),
        Err(std::fs::TryLockError::WouldBlock) => Err(Failure(
            SANDBOX_BUSY,
            anyhow::anyhow!("another game is already running in the sandbox"),
        )),
        Err(std::fs::TryLockError::Error(err)) => Err(err).stage(SANDBOX_FAILED, "locking the sandbox"),
    }
}

/// Inside the sandbox (Linux): keeps this process from abstract sockets made outside it, then runs `-- program
/// args...` in its place. Its failures are the game's output (the sandbox doesn't know the error tag).
fn run_blocked(arguments: &[std::ffi::OsString]) -> ExitCode {
    let Some((program, rest)) = arguments.split_first().filter(|(first, _)| *first == "--").and_then(|(_, rest)| rest.split_first())
    else {
        eprintln!("[Modal sandbox] nothing to run");
        return ExitCode::from(SANDBOX_FAILED);
    };
    #[cfg(target_os = "linux")]
    {
        use std::os::unix::process::CommandExt;
        if let Err(err) = modrinth_sandbox::abstract_sockets::restrict_self() {
            eprintln!("[Modal sandbox] couldn't keep the game from the host's abstract sockets: {err}");
            return ExitCode::from(SANDBOX_FAILED);
        }
        let err = std::process::Command::new(program).args(rest).exec();
        eprintln!("[Modal sandbox] couldn't start {}: {err}", program.to_string_lossy());
        ExitCode::from(SANDBOX_FAILED)
    }
    #[cfg(not(target_os = "linux"))]
    {
        _ = (program, rest);
        eprintln!("[Modal sandbox] the abstract socket wrapper only runs on Linux");
        ExitCode::from(SANDBOX_FAILED)
    }
}

/// A copy of this executable in the launcher files folder (which the game can read but not change), named by its
/// contents, for the game to be started through. Older copies are removed.
#[cfg(target_os = "linux")]
fn wrapper_copy(launcher_files: &std::path::Path) -> std::io::Result<PathBuf> {
    use std::hash::{Hash, Hasher};
    use std::os::unix::fs::PermissionsExt;
    let bytes = std::fs::read(std::env::current_exe()?)?;
    let mut hasher = std::collections::hash_map::DefaultHasher::new();
    bytes.hash(&mut hasher);
    std::fs::create_dir_all(launcher_files)?;
    let name = format!("modal-sandbox-wrapper-{:016x}", hasher.finish());
    let path = launcher_files.join(&name);
    if !path.is_file() {
        let temp = launcher_files.join(format!("{name}.{}.part", std::process::id()));
        std::fs::write(&temp, &bytes)?;
        std::fs::set_permissions(&temp, std::fs::Permissions::from_mode(0o755))?;
        std::fs::rename(&temp, &path)?;
    }
    if let Ok(entries) = std::fs::read_dir(launcher_files) {
        for entry in entries.flatten() {
            let other = entry.file_name();
            let other = other.to_string_lossy();
            if other.starts_with("modal-sandbox-wrapper-") && other != name && !other.ends_with(".part") {
                _ = std::fs::remove_file(entry.path());
            }
        }
    }
    Ok(path)
}

fn forward(pipe: Option<PipeReader>, output: fn() -> Box<dyn Write + Send>) -> Option<tokio::task::JoinHandle<()>> {
    let pipe = pipe?;
    Some(tokio::task::spawn_blocking(move || {
        // A line is passed on in pieces of at most this much: the game's output is the game's, and one printed
        // without line breaks would otherwise be held here whole.
        const MAX_LINE: u64 = 64 * 1024;
        let mut output = output();
        let mut reader = BufReader::new(pipe);
        let mut line = Vec::new();
        while (&mut reader).take(MAX_LINE).read_until(b'\n', &mut line).is_ok_and(|n| n > 0) {
            if output.write_all(&line).and_then(|_| output.flush()).is_err() {
                break;
            }
            line.clear();
        }
    }))
}
