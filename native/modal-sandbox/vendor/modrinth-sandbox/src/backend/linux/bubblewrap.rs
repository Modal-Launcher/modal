use std::{
    collections::BTreeMap,
    ffi::{CStr, CString, OsStr, OsString},
    os::fd::{AsRawFd, OwnedFd},
    path::{Path, PathBuf},
    sync::Arc,
};

use anyhow::{Context, Result, anyhow, bail};
use async_trait::async_trait;
use derive_more::Debug;
use libseccomp::{
    ScmpAction, ScmpArgCompare, ScmpCompareOp, ScmpFilterContext, ScmpSyscall,
};
use uuid::Uuid;

use crate::{
    ExposedPath,
    backend::{
        Backend, SandboxChild, SandboxChildOp, SandboxCommand, SandboxEnv,
        SandboxExitStatus, SandboxHandle, SandboxHandleOp,
        linux::{
            WritableMemoryFile, dbus_proxy::DbusProxy,
            file_sharing::FileSharing, find_command, pulse_proxy::PulseProxy,
        },
        pathset::{PathSet, ReadWritePathSet},
        unix::{self, UnixChild},
    },
    path_access::{PathPermission, PathRules},
    util::SandboxArg,
};

#[derive(Debug)]
pub struct Bubblewrap;

#[async_trait]
impl Backend for Bubblewrap {
    async fn init(
        _make_helper: crate::helper::MakeHelper,
    ) -> Result<Box<dyn SandboxEnv>> {
        init().await.map(|env| Box::new(env) as Box<dyn SandboxEnv>)
    }
}

async fn init() -> Result<BubblewrapEnv> {
    let bwrap = find_command("bwrap")
        .await
        .context("searching for `bwrap` executable")?;
    let xdg_dbus_proxy = find_command("xdg-dbus-proxy")
        .await
        .context("searching for `xdg-dbus-proxy` executable")?;
    let dev_null = unix::open_dev_null().context("opening /dev/null")?;
    Ok(BubblewrapEnv {
        bwrap,
        xdg_dbus_proxy,
        dev_null,
    })
}

#[derive(Debug, Clone)]
#[debug("BubblewrapEnv")]
pub struct BubblewrapEnv {
    bwrap: PathBuf,
    xdg_dbus_proxy: PathBuf,
    dev_null: libc::c_int,
}

#[async_trait]
impl SandboxEnv for BubblewrapEnv {
    async fn spawn(
        &self,
        command: SandboxCommand,
    ) -> Result<crate::SandboxChild> {
        super::ensure_valid_command(&command).await?;
        let env = self.clone();
        crate::backend::run_on_spawn_thread(move || spawn(&env, command))
            .await?
    }
}

const DEV_BINDS: &[&str] = &[
    // Graphics
    "/dev/dri",
    "/dev/udmabuf",
    // Graphics (mali)
    "/dev/mali",
    "/dev/mali0",
    "/dev/umplock",
    // Graphics (adreno)
    "/dev/kgsl-3d0",
    "/dev/ion",
    // NT Sync Primitives (Wine)
    "/dev/ntsync",
    // Raw ALSA
    "/dev/snd",
    // AMD Compute
    "/dev/kfd",
];

/// Modal: shown for system information (disk names), without device access: these are disks and the device
/// mapper's control node, which a user in the `disk` group could otherwise read raw.
const DEV_INFO_RO: &[&str] = &[
    "/dev/disk/by-uuid",
    "/dev/dm",
    "/dev/loop",
    "/dev/mapper",
    "/dev/ram",
];

const SYSTEM_FILES_RO: &[&str] = &[
    "/bin",
    "/sbin",
    "/usr",
    "/lib",
    "/lib32",
    "/lib64",
    "/etc/alternatives",
    "/etc/resolv.conf",
    "/run/systemd/resolve",
    "/usr/share/ca-certificates",
    "/etc/ca-certificates",
    "/etc/ssl",
    "/etc/pki",
    "/etc/pkcs11",
    "/etc/hosts",
    "/etc/ld.so.cache",
    "/etc/ld.so.conf.d",
    "/etc/localtime",
    "/etc/os-release",
    "/etc/machine-id",
    "/etc/timezone",
    "/etc/fonts",
    "/sys/block",
    "/sys/bus",
    "/sys/class",
    "/sys/dev",
    "/sys/devices",
    "/sys/firmware/devicetree/base/model",
    "/proc/apm",
    "/proc/acpi",
    "/etc/glvnd",
    "/etc/vulkan",
    "/etc/alsa",
    "/etc/egl",
    "/etc/static/egl",
    "/nix/store",
    // NVIDIA kernel module state (needed for driver init in user ns)
    "/sys/module/nvidia",
    "/sys/module/nvidia_drm",
    "/sys/module/nvidia_modeset",
    "/sys/module/nvidia_uvm",
];

const FAKE_FLATPAK_APP_NAME: &str = "com.modrinth.sandbox.ModrinthSandbox";

/// Modal: the app id the sandbox shows the document portal and D-Bus. Each sandbox (each Modal instance) has its
/// own, so files handed to one aren't open to the others.
fn fake_flatpak_app_name(container: &SandboxArg) -> String {
    let name: String = container
        .as_os_str()
        .to_string_lossy()
        .chars()
        .filter(|c| c.is_ascii_alphanumeric() || *c == '_')
        .take(64)
        .collect();
    match name.chars().next() {
        Some(first) if first.is_ascii_alphabetic() => {
            format!("io.github.ModalLauncher.Game.{name}")
        }
        _ => FAKE_FLATPAK_APP_NAME.to_owned(),
    }
}

#[derive(Default)]
struct BubblewrapCommandBuilder {
    arguments: Vec<SandboxArg>,
    read: PathSet,
    write: PathSet,
    symlinks: BTreeMap<PathBuf, PathBuf>,
}

enum BindBehaviour {
    Device,
    FollowRead,
    FollowWrite,
    NoFollowRead,
    NoFollowWrite,
}

impl BubblewrapCommandBuilder {
    pub fn push(&mut self, arg: impl Into<SandboxArg>) {
        self.arguments.push(arg.into());
    }

    pub fn create_dir(
        &mut self,
        path: impl Into<SandboxArg>,
        permissions: u32,
    ) {
        self.push("--perms");
        self.push(format!("{permissions:o}"));
        self.push("--dir");
        self.push(path);
    }

    /// Bind every intermediate symlink returning the final path
    fn bind_links(&mut self, path: &Path) -> std::io::Result<PathBuf> {
        const MAX_HOPS: u8 = 40;

        fn push_components(
            path: &Path,
            components: &mut Vec<OsString>,
        ) -> std::io::Result<()> {
            for component in path.components().rev() {
                match component {
                    std::path::Component::Prefix(_) => {
                        return Err(std::io::ErrorKind::InvalidFilename.into());
                    }
                    std::path::Component::RootDir
                    | std::path::Component::CurDir => {}
                    std::path::Component::ParentDir => {
                        components.push(OsStr::new("..").to_os_string());
                    }
                    std::path::Component::Normal(os_str) => {
                        components.push(os_str.to_os_string());
                    }
                }
            }
            Ok(())
        }

        let mut components = Vec::new();
        push_components(path, &mut components)?;

        let mut resolved = PathBuf::from("/");
        let mut hops = 0;

        while let Some(component) = components.pop() {
            if component == ".." {
                resolved.pop();
                continue;
            }
            resolved.push(component);

            if let Ok(link) = std::fs::read_link(&resolved) {
                hops += 1;
                if hops > MAX_HOPS {
                    return Err(std::io::ErrorKind::TooManyLinks.into());
                }
                if !self.read.contains(resolved.clone())
                    && !self.write.contains(resolved.clone())
                {
                    self.symlinks.insert(resolved.clone(), link.clone());
                }
                if link.is_absolute() {
                    resolved = PathBuf::from("/");
                } else {
                    resolved.pop();
                }
                push_components(&link, &mut components)?;
            }
        }

        Ok(resolved)
    }

    pub fn bind_if_exists(
        &mut self,
        bind_behaviour: BindBehaviour,
        path: &Path,
    ) {
        let Ok(path) = std::path::absolute(path) else {
            return;
        };
        match bind_behaviour {
            BindBehaviour::FollowRead => {
                if let Ok(target) = self.bind_links(&path) {
                    if target.parent().is_none() {
                        return;
                    }
                    self.read.insert(target);
                }
            }
            BindBehaviour::FollowWrite => {
                if let Ok(target) = self.bind_links(&path) {
                    if target.parent().is_none() {
                        return;
                    }
                    self.write.insert(target);
                }
            }
            BindBehaviour::Device => {
                self.push("--dev-bind-try");
                self.push(path.clone());
                self.push(path);
            }
            BindBehaviour::NoFollowRead => {
                let Some(parent) = path.parent() else {
                    return;
                };
                let Some(filename) = path.file_name() else {
                    return;
                };
                let Ok(real_parent) = self.bind_links(parent) else {
                    return;
                };
                let path = real_parent.join(filename);
                if let Ok(src) = std::fs::read_link(&path) {
                    self.symlinks.insert(path, src);
                } else {
                    self.read.insert(path);
                }
            }
            BindBehaviour::NoFollowWrite => {
                let Some(parent) = path.parent() else {
                    return;
                };
                let Some(filename) = path.file_name() else {
                    return;
                };
                let Ok(real_parent) = self.bind_links(parent) else {
                    return;
                };
                let path = real_parent.join(filename);
                if let Ok(src) = std::fs::read_link(&path) {
                    self.symlinks.insert(path, src);
                } else {
                    self.write.insert(path);
                }
            }
        }
    }

    pub fn finish(mut self) -> (Vec<SandboxArg>, ReadWritePathSet) {
        let mut read_write_path_set = ReadWritePathSet::default();

        for (symlink_dest, symlink_src) in std::mem::take(&mut self.symlinks) {
            if self.read.contains(symlink_dest.clone())
                || self.write.contains(symlink_dest.clone())
            {
                continue;
            }

            self.push("--symlink");
            self.push(symlink_src);
            self.push(symlink_dest);
        }

        for read_path in std::mem::take(&mut self.read).iter() {
            read_write_path_set.insert_readable(read_path.clone());

            self.push("--ro-bind-try");
            self.push(read_path.clone());
            self.push(read_path.clone());
        }

        for write_path in std::mem::take(&mut self.write).iter() {
            read_write_path_set.insert_writable(write_path.clone());

            self.push("--bind-try");
            self.push(write_path.clone());
            self.push(write_path.clone());
        }

        (self.arguments, read_write_path_set)
    }
}

fn spawn(
    env: &BubblewrapEnv,
    mut command: SandboxCommand,
) -> Result<crate::SandboxChild> {
    let mut builder = BubblewrapCommandBuilder::default();
    let app_name = fake_flatpak_app_name(&command.app_container_name);

    let Some(directories) = directories::BaseDirs::new() else {
        return Err(anyhow!("unable to determine base directories"));
    };

    let mut environment = command.take_environment();

    // Modal: the host's abstract Unix sockets (see abstract_sockets). Landlock keeps the game from them where the
    // kernel can; elsewhere an abstract session bus would be a way out, so the sandbox doesn't start.
    let host_abstract = crate::abstract_sockets::host_abstract_names();
    let abstract_socket_wrapper = command
        .abstract_socket_wrapper
        .clone()
        .filter(|_| crate::abstract_sockets::supported());
    // Modal: without Landlock, every abstract socket on the host is open to the game (input methods, buses...), so
    // the sandbox only starts when there's none but X's. Refused (not failed): turning the sandbox off isn't the fix.
    if abstract_socket_wrapper.is_none()
        && let Some(why) = crate::abstract_sockets::refusal_without_landlock(&host_abstract)
    {
        return Err(crate::Refused(why).into());
    }
    super::refuse_network_sound_server()?;

    let xdg_runtime_dir = directories
        .runtime_dir()
        .context("XDG_RUNTIME_DIR is not set")?;

    let file_sharing_mountpoint = xdg_runtime_dir
        .join(format!("modrinth-file-sharing-{}", Uuid::now_v7()));
    let file_sharing = match super::file_sharing::mount(
        file_sharing_mountpoint.clone(),
    ) {
        Ok(file_sharing) => Some(file_sharing),
        Err(err) => {
            tracing::warn!(
                "Unable to start file sharing, some features may be unavailable: {}",
                err
            );
            None
        }
    };

    // Namespaces
    builder.push("--unshare-all");
    if command.allow_network {
        builder.push("--share-net");
    }

    // Detach from the controlling terminal so TIOCSTI can't inject input into it (CVE-2017-5226)
    builder.push("--new-session");

    // Special filesystems
    builder.push("--proc");
    builder.push("/proc");

    builder.push("--dev");
    builder.push("/dev");

    builder.push("--tmpfs");
    builder.push("/tmp");
    // set sticky bit on the tmp dir
    // required for some mods which do weird stuff like Waylandcraft;
    // it spawns xwayland-satellite, which spawns X11, which expects
    // the temp dir to have the sticky bit set for safety.
    builder.push("--chmod");
    builder.push("1777");
    builder.push("/tmp");

    builder.create_dir("/tmp/.X11-unix", 0o1777);

    // Other arguments
    if command.die_with_parent {
        builder.push("--die-with-parent");
    }
    if let Some(path) = command.working_directory.clone() {
        builder.push("--chdir");
        builder.push(path);
    }

    // Binds
    for dev_bind in DEV_BINDS {
        builder.bind_if_exists(BindBehaviour::Device, Path::new(*dev_bind));
    }
    for info in DEV_INFO_RO {
        if Path::new(info).exists() {
            builder.push("--ro-bind-try");
            builder.push(*info);
            builder.push(*info);
        }
    }
    if let Ok(read_dir) = std::fs::read_dir("/dev") {
        for entry in read_dir {
            let Ok(entry) = entry else {
                break;
            };
            let path = entry.path();
            let Some(file_name) = path.file_name() else {
                continue;
            };
            if file_name.as_encoded_bytes().starts_with(b"nvidia") {
                builder.bind_if_exists(BindBehaviour::Device, &path);
            }
        }
    }

    for file_ro in SYSTEM_FILES_RO {
        builder.bind_if_exists(BindBehaviour::FollowRead, Path::new(*file_ro));
    }

    // Bind everything in $PATH
    if let Some(path) = std::env::var_os("PATH") {
        let home = directories.home_dir();
        let home = home.canonicalize().unwrap_or_else(|_| home.to_path_buf());
        for path in std::env::split_paths(&path) {
            if !path.is_absolute() {
                continue;
            }
            // Modal: nor folders inside home (~/.local/bin, ~/bin...), which hold the user's own scripts.
            let canonical =
                path.canonicalize().unwrap_or_else(|_| path.clone());
            if home.starts_with(&canonical) || canonical.starts_with(&home) {
                tracing::warn!(
                    "not exposing {path:?} from PATH, since it contains or is inside the home directory"
                );
                continue;
            }
            builder.bind_if_exists(BindBehaviour::FollowRead, &path);
        }
    }

    // Bind files in xdg runtime dir
    builder.create_dir(xdg_runtime_dir.to_path_buf(), 0o700);

    // Modal: Minecraft draws through X11 (XWayland on a Wayland desktop), so when there's an X display the game
    // doesn't get the Wayland socket: some compositors (Sway, Hyprland...) let any Wayland client capture the
    // screen and type into other windows. Without an X display it's the only way to draw.
    let has_x11 = std::env::var_os("DISPLAY").is_some_and(|display| !display.is_empty());
    if has_x11 {
        environment.remove(&SandboxArg::from("WAYLAND_DISPLAY"));
    } else {
        let wayland_display_path = xdg_runtime_dir.join(
            std::env::var_os("WAYLAND_DISPLAY")
                .as_deref()
                .unwrap_or(OsStr::new("wayland-0")),
        );
        builder.bind_if_exists(BindBehaviour::FollowRead, &wayland_display_path);
    }

    // Modal: not PipeWire's own socket either. Its clients can have the server load plugins too; sound goes
    // through the filtered PulseAudio socket below (PipeWire serves that protocol as well).
    environment.remove(&SandboxArg::from("PIPEWIRE_REMOTE"));

    // Set up flatpak document portal
    let document_portal_path = xdg_runtime_dir.join("doc");
    let document_portal_path_by_app = document_portal_path
        .join("by-app")
        .join(&app_name);
    _ = std::fs::create_dir_all(&document_portal_path_by_app);

    builder.push("--bind");
    builder.push(document_portal_path_by_app);
    builder.push("/run/flatpak/doc");

    builder.push("--symlink");
    builder.push("/run/flatpak/doc");
    builder.push(document_portal_path);

    let pulse_path = xdg_runtime_dir.join("pulse");
    builder.create_dir(pulse_path.clone(), 0o700);

    // Bind our file-sharing
    if file_sharing.is_some() {
        // We could bind it to $XDG_RUNTIME_DIR/modrinth-file-sharing, but it's
        // simpler just to bind it to the real location on disk
        builder.bind_if_exists(
            BindBehaviour::NoFollowWrite,
            &file_sharing_mountpoint,
        );
    }

    // Modal: the game gets a filter in front of the sound server (see pulse_proxy), never the server's own socket,
    // the server's cookie (~/.config/pulse, ~/.pulse) or the system-wide server's folder.
    environment.remove(&SandboxArg::from("PULSE_SERVER"));
    let pulse_proxy = PulseProxy::find_server(xdg_runtime_dir).and_then(|server| {
        let folder = xdg_runtime_dir.join(format!("modal-sound-{}", Uuid::now_v7()));
        PulseProxy::start(server, folder)
            .inspect_err(|err| tracing::warn!("unable to start the sound filter, the game will have no sound: {err}"))
            .ok()
    });
    if let Some(pulse_proxy) = &pulse_proxy {
        let inside = pulse_path.join("native");
        builder.push("--bind");
        builder.push(pulse_proxy.socket_path().to_path_buf());
        builder.push(inside.clone());

        let mut pulse_server = OsString::from("unix:");
        pulse_server.push(inside);
        environment.insert("PULSE_SERVER".into(), pulse_server.into());
    }

    let asound_home_config_dir = directories.home_dir().join(".asoundrc");
    builder.bind_if_exists(BindBehaviour::FollowRead, &asound_home_config_dir);

    // Bind X11 sockets/xauthority
    // Modal: with the abstract sockets blocked, X goes under a number with no abstract socket on the host: libxcb
    // tries that first and only falls back to the file socket when it doesn't exist (a blocked one would just fail).
    // The X authority cookies are renumbered to match, in a file of the game's own.
    let mut xauthority_data = None;
    let remapped_display = abstract_socket_wrapper
        .as_ref()
        .and(std::env::var("DISPLAY").ok())
        .and_then(|display| {
            crate::abstract_sockets::parse_local_display(&display)
                .map(|(number, screen)| (number, screen.to_owned()))
        });
    if let Some((host_number, screen)) = remapped_display {
        let number = crate::abstract_sockets::free_display(host_number, &host_abstract).ok_or_else(|| {
            crate::Refused("no free X display number for the game: something has claimed them".into())
        })?;
        let socket = PathBuf::from(format!("/tmp/.X11-unix/X{host_number}"));
        if socket.exists() {
            builder.push("--ro-bind");
            builder.push(socket);
            builder.push(format!("/tmp/.X11-unix/X{number}"));
        }
        environment.insert("DISPLAY".into(), format!(":{number}{screen}").into());
        environment.remove(&SandboxArg::from("XAUTHORITY"));
        let xauthority = std::env::var_os("XAUTHORITY")
            .map(PathBuf::from)
            .unwrap_or_else(|| directories.home_dir().join(".Xauthority"));
        if let Ok(data) = std::fs::read(&xauthority) {
            let mut hostname = [0u8; 256];
            let hostname = if unsafe { libc::gethostname(hostname.as_mut_ptr().cast(), hostname.len()) } == 0 {
                let end = hostname.iter().position(|b| *b == 0).unwrap_or(hostname.len());
                hostname[..end].to_vec()
            } else {
                Vec::new()
            };
            let rewritten = crate::abstract_sockets::rewrite_xauthority(&data, &hostname, host_number, number);
            let fd = WritableMemoryFile::open(c"modal-sandbox-xauthority")?.write_bytes(&rewritten)?;
            environment.insert("XAUTHORITY".into(), MODAL_XAUTHORITY.into());
            xauthority_data = Some(fd);
        }
    } else if let Some(display_index) = std::env::var("DISPLAY")
        .ok()
        .and_then(|display| crate::abstract_sockets::parse_local_display(&display).map(|(number, _)| number))
    {
        // Modal: only a local display. One forwarded over SSH (localhost:10.0) isn't this computer's X server, and
        // binding X0 and every cookie would hand the game a display the player didn't share with it.
        builder.bind_if_exists(
            BindBehaviour::FollowRead,
            Path::new(&format!("/tmp/.X11-unix/X{display_index}")),
        );
        if let Some(xauthority) = std::env::var_os("XAUTHORITY") {
            builder
                .bind_if_exists(BindBehaviour::FollowRead, Path::new(&xauthority));
        } else {
            builder.bind_if_exists(
                BindBehaviour::FollowRead,
                &directories.home_dir().join(".Xauthority"),
            );
        }
    }

    // Bind executable
    builder.bind_if_exists(BindBehaviour::FollowRead, &command.executable);

    for path in &command.ensure_dirs_exist {
        std::fs::create_dir_all(path)
            .with_context(|| anyhow!("creating directory {path:?}"))?;
    }

    // Bind custom paths
    // Read-only directories can contain a read-write, but not vice-versa. So we bind read then write
    let (path_set, path_rules) = command.take_paths()?;
    for path in path_set.iter_read_only() {
        builder.bind_if_exists(BindBehaviour::NoFollowRead, path);
    }
    for path in path_set.iter_read_write() {
        builder.bind_if_exists(BindBehaviour::NoFollowWrite, path);
    }

    let (mut arguments, path_set) = builder.finish();

    let flatpak_instances_dir = xdg_runtime_dir.join(".flatpak");
    let mut instance_id = rand::random::<u32>() & 0x7FFFFFFF;
    let mut instance_dir = flatpak_instances_dir.join(instance_id.to_string());
    _ = std::fs::create_dir_all(&flatpak_instances_dir);
    for attempt in 0..=100 {
        if std::fs::create_dir(&instance_dir).is_ok() {
            break;
        }

        if attempt == 100 {
            return Err(anyhow!(
                "Unable to find unique instance-id for .flatpak-info"
            ));
        } else {
            instance_id = rand::random::<u32>() & 0x7FFFFFFF;
            instance_dir = flatpak_instances_dir.join(instance_id.to_string());
        }
    }

    // Set up /.flatpak-info
    let flatpak_info = format!(
        "
[Application]
name={app_name}

[Instance]
instance-id={instance_id}
\0"
    );
    let flatpak_info: CString =
        CString::from_vec_with_nul(flatpak_info.into_bytes())?;
    let flatpak_info_fd1 =
        WritableMemoryFile::open(c"modrinth-sandbox-bwrap-flatpak-info1")?;
    let flatpak_info_fd1 = flatpak_info_fd1.write(flatpak_info.as_c_str())?;
    let flatpak_info_fd2 =
        WritableMemoryFile::open(c"modrinth-sandbox-bwrap-flatpak-info2")?;
    let flatpak_info_fd2 = flatpak_info_fd2.write(flatpak_info.as_c_str())?;

    arguments.push("--file".into());
    arguments.push(format!("{}", flatpak_info_fd1.as_raw_fd()).into());
    arguments.push("/.flatpak-info".into());
    arguments.push("--ro-bind-data".into());
    arguments.push(format!("{}", flatpak_info_fd2.as_raw_fd()).into());
    arguments.push("/.flatpak-info".into());

    // Set up $XDG_RUNTIME_DIR/.flatpak/{instance_id}/bwrapinfo.json
    let bwrapinfo = instance_dir.join("bwrapinfo.json");
    let bwrapinfo_fd: OwnedFd = std::fs::File::create(bwrapinfo)?.into();
    arguments.push("--info-fd".into());
    arguments.push(format!("{}", bwrapinfo_fd.as_raw_fd()).into());

    // Set up xdg-dbus-proxy
    let dbus_proxy_result =
        start_dbus_proxy(env, xdg_runtime_dir, &flatpak_info);
    let dbus_proxy = match dbus_proxy_result {
        Ok(dbus_proxy) => {
            arguments.push("--bind".into());
            arguments.push(dbus_proxy.socket_path().to_path_buf().into());
            let mapped_bus_dir = xdg_runtime_dir.join("bus");
            arguments.push(mapped_bus_dir.clone().into());

            let mut dbus_session_bus_address = OsString::new();
            dbus_session_bus_address.push("unix:path=");
            dbus_session_bus_address.push(mapped_bus_dir);

            environment.insert(
                "DBUS_SESSION_BUS_ADDRESS".into(),
                dbus_session_bus_address.into(),
            );

            Some(dbus_proxy)
        }
        Err(err) => {
            tracing::warn!(
                "Unable to start dbus proxy, some functionality may be broken: {err}"
            );
            None
        }
    };

    // Set up seccomp filtering
    let seccomp_fd = create_seccomp_filter()?;
    arguments.push("--seccomp".into());
    arguments.push(format!("{}", seccomp_fd.as_raw_fd()).into());

    // Modal: the game's own X authority file (see above).
    if let Some(fd) = &xauthority_data {
        arguments.push("--ro-bind-data".into());
        arguments.push(format!("{}", fd.as_raw_fd()).into());
        arguments.push(MODAL_XAUTHORITY.into());
    }

    arguments.push("--".into());
    // Modal: through the helper, which blocks the abstract sockets and then runs the game.
    if let Some(wrapper) = abstract_socket_wrapper {
        arguments.push(wrapper.into());
        arguments.push(crate::abstract_sockets::WRAPPER_ARGUMENT.into());
        arguments.push("--".into());
    }
    arguments.push(command.executable.into());
    for arg in command.args {
        arguments.push(arg);
    }

    let mut inherited_fds = vec![flatpak_info_fd1, flatpak_info_fd2, bwrapinfo_fd, seccomp_fd];
    inherited_fds.extend(xauthority_data);
    let (pipes, child) = unix::spawn(
        env.bwrap.clone().into(),
        arguments,
        environment,
        command.stdin,
        command.stdout,
        command.stderr,
        command.working_directory,
        inherited_fds,
        env.dev_null,
        false,
        command.die_with_parent,
    )
    .context("spawning child")?;

    let mut child = crate::SandboxChild {
        stdin: pipes.stdin,
        stdout: pipes.stdout,
        stderr: pipes.stderr,
        imp: SandboxChild::Bubblewrap(BubblewrapChild {
            child,
            instance_dir,
            _dbus_proxy: dbus_proxy,
            _pulse_proxy: pulse_proxy,
        }),
        handle: SandboxHandle::Bubblewrap(BubblewrapSandboxHandle {
            file_sharing,
            path_set: Arc::new(path_set),
            path_rules: Arc::new(path_rules),
        }),
        on_finish: command.on_finish,
    };

    for on_start in command.on_start {
        (on_start)(&mut child);
    }

    Ok(child)
}

/// Modal: where the game's renumbered X authority file is (inside its own /tmp).
const MODAL_XAUTHORITY: &str = "/tmp/.modal-Xauthority";

#[derive(Debug)]
pub(crate) struct BubblewrapChild {
    child: UnixChild,
    instance_dir: PathBuf,
    _dbus_proxy: Option<DbusProxy>,
    _pulse_proxy: Option<PulseProxy>,
}

impl Drop for BubblewrapChild {
    fn drop(&mut self) {
        _ = std::fs::remove_dir_all(&self.instance_dir);
    }
}

#[async_trait]
impl SandboxChildOp for BubblewrapChild {
    fn id(&self) -> Option<u32> {
        self.child.id()
    }

    fn try_wait(&mut self) -> Result<Option<SandboxExitStatus>> {
        self.child.try_wait()
    }

    async fn wait(&mut self) -> Result<SandboxExitStatus> {
        self.child.wait().await
    }

    async fn kill(&mut self) -> Result<()> {
        self.child.kill().await
    }
}

#[derive(Clone, Debug)]
pub struct BubblewrapSandboxHandle {
    file_sharing: Option<FileSharing>,
    path_set: Arc<ReadWritePathSet>,
    path_rules: Arc<PathRules>,
}

impl SandboxHandleOp for BubblewrapSandboxHandle {
    fn expose_path(
        &self,
        path: &Path,
        permission: PathPermission,
    ) -> anyhow::Result<ExposedPath> {
        let is_accessible = |path: &Path, permission| match permission {
            PathPermission::ReadOnly => self.is_path_readable(path),
            PathPermission::ReadWrite => self.is_path_writable(path),
        };
        if is_accessible(path, permission) {
            return Ok(ExposedPath::Direct);
        }
        let permission =
            permission.min(self.path_rules.calculate_expose_permission(path)?);
        if is_accessible(path, permission) {
            return Ok(ExposedPath::Direct);
        }
        let Some(file_sharing) = &self.file_sharing else {
            bail!(
                "file cannot be shared because file sharing filesystem failed to start"
            );
        };

        let proxied_path = file_sharing.add(path.to_path_buf(), permission)?;
        Ok(ExposedPath::Proxied(proxied_path))
    }

    fn is_path_readable(&self, path: &Path) -> bool {
        self.path_set.can_read(path.to_path_buf())
    }

    fn is_path_writable(&self, path: &Path) -> bool {
        self.path_set.can_write(path.to_path_buf())
    }

    fn is_path_blocked(&self, path: &Path) -> bool {
        self.path_rules.is_blocked(path)
    }
}

fn start_dbus_proxy(
    env: &BubblewrapEnv,
    runtime_dir: &Path,
    flatpak_info: &CStr,
) -> Result<DbusProxy> {
    let mut builder = BubblewrapCommandBuilder::default();

    builder.push("--new-session");

    let socket_path = runtime_dir.join(format!(
        "modrinth-xdg-dbus-proxy-session-{}",
        Uuid::now_v7()
    ));

    builder.bind_if_exists(BindBehaviour::FollowRead, Path::new("/usr"));
    builder.bind_if_exists(BindBehaviour::FollowRead, Path::new("/lib64"));
    builder.bind_if_exists(BindBehaviour::FollowRead, Path::new("/nix/store"));
    builder.bind_if_exists(BindBehaviour::FollowWrite, runtime_dir);

    let (mut arguments, _) = builder.finish();

    let flatpak_info_fd1 =
        WritableMemoryFile::open(c"modrinth-sandbox-proxy-flatpak-info1")
            .context("creating flatpak-info memory file 1")?;
    let flatpak_info_fd1 = flatpak_info_fd1
        .write(flatpak_info)
        .context("writing to flatpak-info memory file 1")?;
    let flatpak_info_fd2 =
        WritableMemoryFile::open(c"modrinth-sandbox-proxy-flatpak-info2")
            .context("creating flatpak-info memory file 2")?;
    let flatpak_info_fd2 = flatpak_info_fd2
        .write(flatpak_info)
        .context("writing to flatpak-info memory file 2")?;

    arguments.push("--file".into());
    arguments.push(format!("{}", flatpak_info_fd1.as_raw_fd()).into());
    arguments.push("/.flatpak-info".into());
    arguments.push("--ro-bind-data".into());
    arguments.push(format!("{}", flatpak_info_fd2.as_raw_fd()).into());
    arguments.push("/.flatpak-info".into());

    arguments.push("--".into());
    arguments.push(env.xdg_dbus_proxy.clone().into());

    DbusProxy::start(
        env.bwrap.clone(),
        arguments,
        socket_path,
        runtime_dir.to_path_buf(),
        vec![flatpak_info_fd1, flatpak_info_fd2],
        env.dev_null,
        false,
    )
}

// Syscall allowlist copied from https://github.com/moby/profiles/blob/fa50b7287199d1c781284d1a34d1395a62e57f1e/seccomp/default.json
// Licensed as Apache 2.0 (https://github.com/moby/profiles/blob/fa50b7287199d1c781284d1a34d1395a62e57f1e/LICENSE)
const ALLOWED_SYSCALLS: &[&str] = &[
    "accept",
    "accept4",
    "access",
    "adjtimex",
    "alarm",
    "bind",
    "brk",
    "cachestat",
    "capget",
    "capset",
    "chdir",
    "chmod",
    "chown",
    "chown32",
    "clock_adjtime",
    "clock_adjtime64",
    "clock_getres",
    "clock_getres_time64",
    "clock_gettime",
    "clock_gettime64",
    "clock_nanosleep",
    "clock_nanosleep_time64",
    "close",
    "close_range",
    "connect",
    "copy_file_range",
    "creat",
    "dup",
    "dup2",
    "dup3",
    "epoll_create",
    "epoll_create1",
    "epoll_ctl",
    "epoll_ctl_old",
    "epoll_pwait",
    "epoll_pwait2",
    "epoll_wait",
    "epoll_wait_old",
    "eventfd",
    "eventfd2",
    "execve",
    "execveat",
    "exit",
    "exit_group",
    "faccessat",
    "faccessat2",
    "fadvise64",
    "fadvise64_64",
    "fallocate",
    "fanotify_mark",
    "fchdir",
    "fchmod",
    "fchmodat",
    "fchmodat2",
    "fchown",
    "fchown32",
    "fchownat",
    "fcntl",
    "fcntl64",
    "fdatasync",
    "fgetxattr",
    "flistxattr",
    "flock",
    "fork",
    "fremovexattr",
    "fsetxattr",
    "fstat",
    "fstat64",
    "fstatat64",
    "fstatfs",
    "fstatfs64",
    "fsync",
    "ftruncate",
    "ftruncate64",
    "futex",
    "futex_requeue",
    "futex_time64",
    "futex_wait",
    "futex_waitv",
    "futex_wake",
    "futimesat",
    "getcpu",
    "getcwd",
    "getdents",
    "getdents64",
    "getegid",
    "getegid32",
    "geteuid",
    "geteuid32",
    "getgid",
    "getgid32",
    "getgroups",
    "getgroups32",
    "getitimer",
    "getpeername",
    "getpgid",
    "getpgrp",
    "getpid",
    "getppid",
    "getpriority",
    "getrandom",
    "getresgid",
    "getresgid32",
    "getresuid",
    "getresuid32",
    "getrlimit",
    "get_robust_list",
    "getrusage",
    "getsid",
    "getsockname",
    "getsockopt",
    "get_thread_area",
    "gettid",
    "gettimeofday",
    "getuid",
    "getuid32",
    "getxattr",
    "getxattrat",
    "inotify_add_watch",
    "inotify_init",
    "inotify_init1",
    "inotify_rm_watch",
    "io_cancel",
    "ioctl",
    "io_destroy",
    "io_getevents",
    "io_pgetevents",
    "io_pgetevents_time64",
    "ioprio_get",
    "ioprio_set",
    "io_setup",
    "io_submit",
    "ipc",
    "kill",
    "landlock_add_rule",
    "landlock_create_ruleset",
    "landlock_restrict_self",
    "lchown",
    "lchown32",
    "lgetxattr",
    "link",
    "linkat",
    "listen",
    "listmount",
    "listxattr",
    "listxattrat",
    "llistxattr",
    "_llseek",
    "lremovexattr",
    "lseek",
    "lsetxattr",
    "lstat",
    "lstat64",
    "madvise",
    "map_shadow_stack",
    "membarrier",
    "memfd_create",
    "memfd_secret",
    "mincore",
    "mkdir",
    "mkdirat",
    "mknod",
    "mknodat",
    "mlock",
    "mlock2",
    "mlockall",
    "mmap",
    "mmap2",
    "mprotect",
    "mq_getsetattr",
    "mq_notify",
    "mq_open",
    "mq_timedreceive",
    "mq_timedreceive_time64",
    "mq_timedsend",
    "mq_timedsend_time64",
    "mq_unlink",
    "mremap",
    "mseal",
    "msgctl",
    "msgget",
    "msgrcv",
    "msgsnd",
    "msync",
    "munlock",
    "munlockall",
    "munmap",
    "name_to_handle_at",
    "nanosleep",
    "newfstatat",
    "_newselect",
    "open",
    "openat",
    "openat2",
    "pause",
    "pidfd_open",
    "pidfd_send_signal",
    "pipe",
    "pipe2",
    "pkey_alloc",
    "pkey_free",
    "pkey_mprotect",
    "poll",
    "ppoll",
    "ppoll_time64",
    "prctl",
    "pread64",
    "preadv",
    "preadv2",
    "prlimit64",
    "process_mrelease",
    "pselect6",
    "pselect6_time64",
    "pwrite64",
    "pwritev",
    "pwritev2",
    "read",
    "readahead",
    "readlink",
    "readlinkat",
    "readv",
    "recv",
    "recvfrom",
    "recvmmsg",
    "recvmmsg_time64",
    "recvmsg",
    "remap_file_pages",
    "removexattr",
    "removexattrat",
    "rename",
    "renameat",
    "renameat2",
    "restart_syscall",
    "riscv_hwprobe",
    "rmdir",
    "rseq",
    "rt_sigaction",
    "rt_sigpending",
    "rt_sigprocmask",
    "rt_sigqueueinfo",
    "rt_sigreturn",
    "rt_sigsuspend",
    "rt_sigtimedwait",
    "rt_sigtimedwait_time64",
    "rt_tgsigqueueinfo",
    "sched_getaffinity",
    "sched_getattr",
    "sched_getparam",
    "sched_get_priority_max",
    "sched_get_priority_min",
    "sched_getscheduler",
    "sched_rr_get_interval",
    "sched_rr_get_interval_time64",
    "sched_setaffinity",
    "sched_setattr",
    "sched_setparam",
    "sched_setscheduler",
    "sched_yield",
    "seccomp",
    "select",
    "semctl",
    "semget",
    "semop",
    "semtimedop",
    "semtimedop_time64",
    "send",
    "sendfile",
    "sendfile64",
    "sendmmsg",
    "sendmsg",
    "sendto",
    "setfsgid",
    "setfsgid32",
    "setfsuid",
    "setfsuid32",
    "setgid",
    "setgid32",
    "setgroups",
    "setgroups32",
    "setitimer",
    "setpgid",
    "setpriority",
    "setregid",
    "setregid32",
    "setresgid",
    "setresgid32",
    "setresuid",
    "setresuid32",
    "setreuid",
    "setreuid32",
    "setrlimit",
    "set_robust_list",
    "setsid",
    "setsockopt",
    "set_thread_area",
    "set_tid_address",
    "setuid",
    "setuid32",
    "setxattr",
    "setxattrat",
    "shmat",
    "shmctl",
    "shmdt",
    "shmget",
    "shutdown",
    "sigaltstack",
    "signalfd",
    "signalfd4",
    "sigprocmask",
    "sigreturn",
    "socketcall",
    "socketpair",
    "splice",
    "stat",
    "stat64",
    "statfs",
    "statfs64",
    "statmount",
    "statx",
    "symlink",
    "symlinkat",
    "sync",
    "sync_file_range",
    "syncfs",
    "sysinfo",
    "tee",
    "tgkill",
    "time",
    "timer_create",
    "timer_delete",
    "timer_getoverrun",
    "timer_gettime",
    "timer_gettime64",
    "timer_settime",
    "timer_settime64",
    "timerfd_create",
    "timerfd_gettime",
    "timerfd_gettime64",
    "timerfd_settime",
    "timerfd_settime64",
    "times",
    "tkill",
    "truncate",
    "truncate64",
    "ugetrlimit",
    "umask",
    "uname",
    "unlink",
    "unlinkat",
    "uretprobe",
    "utime",
    "utimensat",
    "utimensat_time64",
    "utimes",
    "vfork",
    "vmsplice",
    "wait4",
    "waitid",
    "waitpid",
    "write",
    "writev",
    #[cfg(any(target_arch = "x86_64", target_arch = "x86"))]
    "arch_prctl",
];

fn create_seccomp_filter() -> Result<std::os::fd::OwnedFd> {
    // We could cache the fd and dup, but I'm worried that this might allow the child
    // to modify the memfd even when it is sealed, so we just recreate the bpf memfd from scratch

    let Ok(mut filter) = ScmpFilterContext::new(ScmpAction::Errno(libc::EPERM))
    else {
        return Err(anyhow!("unable to init seccomp filter context"));
    };

    for syscall in ALLOWED_SYSCALLS {
        let Ok(syscall) = ScmpSyscall::from_name(syscall) else {
            continue;
        };
        _ = filter.add_rule(ScmpAction::Allow, syscall);
    }
    if let Ok(syscall) = ScmpSyscall::from_name("clone") {
        let disallowed_clones = libc::CLONE_NEWNS
            | libc::CLONE_NEWUTS
            | libc::CLONE_NEWIPC
            | libc::CLONE_NEWUSER
            | libc::CLONE_NEWPID
            | libc::CLONE_NEWNET
            | libc::CLONE_NEWCGROUP;
        _ = filter.add_rule_conditional(
            ScmpAction::Allow,
            syscall,
            &[ScmpArgCompare::new(
                0,
                ScmpCompareOp::MaskedEqual(disallowed_clones as u64),
                0,
            )],
        );
    }
    if let Ok(syscall) = ScmpSyscall::from_name("clone3") {
        _ = filter.add_rule(ScmpAction::Errno(libc::ENOSYS), syscall);
    }
    if let Ok(syscall) = ScmpSyscall::from_name("socket") {
        _ = filter.add_rule_conditional(
            ScmpAction::Allow,
            syscall,
            &[ScmpArgCompare::new(
                0,
                ScmpCompareOp::NotEqual,
                libc::AF_VSOCK as u64,
            )],
        );
    }
    if let Ok(syscall) = ScmpSyscall::from_name("personality") {
        _ = filter.add_rule_conditional(
            ScmpAction::Allow,
            syscall,
            &[ScmpArgCompare::new(0, ScmpCompareOp::Equal, 0x0)],
        );
        _ = filter.add_rule_conditional(
            ScmpAction::Allow,
            syscall,
            &[ScmpArgCompare::new(0, ScmpCompareOp::Equal, 0x8)],
        );
        _ = filter.add_rule_conditional(
            ScmpAction::Allow,
            syscall,
            &[ScmpArgCompare::new(0, ScmpCompareOp::Equal, 0x20000)],
        );
        _ = filter.add_rule_conditional(
            ScmpAction::Allow,
            syscall,
            &[ScmpArgCompare::new(0, ScmpCompareOp::Equal, 0x20008)],
        );
        _ = filter.add_rule_conditional(
            ScmpAction::Allow,
            syscall,
            &[ScmpArgCompare::new(0, ScmpCompareOp::Equal, 0xffffffff)],
        );
    }
    let fd = WritableMemoryFile::open(c"modrinth-sandbox-seccomp-bpf")?;
    let fd = fd.write_filter(filter)?;
    Ok(fd)
}
