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
//! The same executable is the sandbox's setup helper (`--modrinth-sandbox-helper`), which may be started with
//! administrator rights once, to let the sandbox reach servers on this computer (localhost).

use std::{
    collections::BTreeMap,
    io::{BufRead, BufReader, PipeReader, Write},
    net::{Ipv4Addr, TcpListener},
    path::PathBuf,
    process::ExitCode,
    sync::Arc,
};

use anyhow::{Context, Result};
use modrinth_sandbox::{
    SandboxArg, SandboxEnv, SandboxStdio,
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
    /// The game's home folder (shared by all sandboxed instances).
    home: PathBuf,
    /// Where this writes the sandbox's Java agent. The game can't write here.
    launcher_files: PathBuf,
    logging_config: Option<PathBuf>,
    logging_argument: Option<String>,
    /// More files and folders the game may read (libraries, FreeType, ...).
    #[serde(default)]
    read_only: Vec<PathBuf>,
    /// JVM options without the classpath, library path and logging ones (the sandbox adds those).
    jvm_args: Vec<String>,
    main_class: String,
    game_args: Vec<String>,
    /// Stands for the access token in `game_args`; replaced with the stand-in token.
    token_placeholder: String,
    account_uuid: String,
    access_token: String,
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
        Err(err) => {
            // Modal looks for this prefix to tell the sandbox failing apart from the game failing.
            eprintln!("[Modal sandbox] {err:#}");
            ExitCode::from(87)
        }
    }
}

async fn run() -> Result<i32> {
    let mut line = String::new();
    tokio::io::BufReader::new(tokio::io::stdin()).read_line(&mut line).await.context("reading the launch")?;
    let launch: Launch = serde_json::from_str(&line).context("reading the launch")?;

    let env = SandboxEnv::new().await.context("setting up the sandbox")?;

    let uuid = Uuid::parse_str(&launch.account_uuid).unwrap_or_default();
    let port = free_port().context("finding a port for the sandbox service")?;
    let api = SandboxApiService::new(port, Arc::new(Account { token: launch.access_token.into() })).start(uuid);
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
    if let (Some(path), Some(argument)) = (launch.logging_config, launch.logging_argument) {
        command.logging_config = Some(MinecraftLoggingConfig { path, argument });
    }
    command.allow_network = true;
    command.jvm_args = launch.jvm_args.into_iter().map(SandboxArg::from).collect();
    command.main_class = launch.main_class.into();
    command.main_class_args = launch
        .game_args
        .into_iter()
        .map(|a| SandboxArg::from(a.replace(&launch.token_placeholder, &stand_in)))
        .collect();
    command.extra_environment = BTreeMap::from([("INSIDE_MODAL_SANDBOX".into(), "1".into())]);
    command.stdin = SandboxStdio::Null;
    command.stdout = SandboxStdio::Pipe;
    command.stderr = SandboxStdio::Pipe;

    let mut command = setup_minecraft_command(command).await.context("preparing the game for the sandbox")?;
    // Modal's own AppContainer, separate from the Modrinth App's.
    command.app_container_name = "ModalMinecraftSandbox".into();
    command.app_container_description = "Sandbox for Minecraft started by the Modal launcher".into();

    let mut child = env.spawn(command).await.context("starting the game in the sandbox")?;
    let out = forward(child.stdout.take(), || Box::new(std::io::stdout()));
    let err = forward(child.stderr.take(), || Box::new(std::io::stderr()));
    let status = child.wait().await.context("waiting for the game")?;
    for task in [out, err].into_iter().flatten() {
        _ = task.await;
    }
    Ok(status.code().unwrap_or(1))
}

fn free_port() -> std::io::Result<u16> {
    Ok(TcpListener::bind((Ipv4Addr::LOCALHOST, 0))?.local_addr()?.port())
}

fn forward(pipe: Option<PipeReader>, output: fn() -> Box<dyn Write + Send>) -> Option<tokio::task::JoinHandle<()>> {
    let pipe = pipe?;
    Some(tokio::task::spawn_blocking(move || {
        let mut output = output();
        let mut reader = BufReader::new(pipe);
        let mut line = Vec::new();
        while reader.read_until(b'\n', &mut line).is_ok_and(|n| n > 0) {
            if output.write_all(&line).and_then(|_| output.flush()).is_err() {
                break;
            }
            line.clear();
        }
    }))
}
