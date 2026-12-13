pub mod bubblewrap;
mod dbus_proxy;
mod file_sharing;
pub mod flatpak;
mod pulse_proxy;

use std::{
    ffi::CStr,
    os::fd::{AsRawFd, FromRawFd, OwnedFd},
};

use crate::backend::unix::cvt;

use std::{
    env,
    ffi::OsStr,
    path::{Path, PathBuf},
};

use anyhow::{Context, Result, anyhow};
use tokio::fs;

/// Modal: refuses (see [`crate::Refused`]) when a PulseAudio-protocol server listens on TCP port 4713 ("network
/// access" in paprefs, or pipewire-pulse's `tcp:` server). The game shares the network, so it could connect there
/// past the sound filter (see pulse_proxy) and have the server load a module, running code outside the sandbox.
pub(crate) fn refuse_network_sound_server() -> Result<()> {
    const LISTEN: &str = "0A";
    const PORT: &str = ":1261"; // 4713
    for table in ["/proc/net/tcp", "/proc/net/tcp6"] {
        let Ok(text) = std::fs::read_to_string(table) else {
            continue;
        };
        for line in text.lines().skip(1) {
            let fields: Vec<&str> = line.split_whitespace().collect();
            if fields.len() > 3 && fields[3] == LISTEN && fields[1].ends_with(PORT) {
                return Err(crate::Refused(
                    "the sound server accepts connections over the network (port 4713), which a sandboxed game could                      use to run code outside the sandbox: turn its network access off (PulseAudio's paprefs, or                      pipewire-pulse's tcp: server)"
                        .into(),
                )
                .into());
            }
        }
    }
    Ok(())
}

pub async fn find_command(
    command: &(impl AsRef<OsStr> + ?Sized),
) -> Result<PathBuf> {
    find_command_(command.as_ref()).await
}

async fn find_command_(command: &OsStr) -> Result<PathBuf> {
    let path = env::var_os("PATH").context("missing `PATH`")?;
    for mut path in env::split_paths(&path) {
        if !path.is_absolute() {
            continue;
        }
        path.push(command);
        if fs::try_exists(&path).await.unwrap_or(false) {
            return Ok(path);
        }
    }

    Err(anyhow!("command not found in `PATH`"))
}

pub struct WritableMemoryFile {
    fd: OwnedFd,
}

impl WritableMemoryFile {
    pub fn open(name: &CStr) -> anyhow::Result<Self> {
        let fd = unsafe {
            OwnedFd::from_raw_fd(cvt(libc::memfd_create(
                name.as_ptr(),
                libc::MFD_CLOEXEC | libc::MFD_ALLOW_SEALING,
            ))?)
        };
        Ok(Self { fd })
    }

    pub fn write_filter(
        mut self,
        filter: libseccomp::ScmpFilterContext,
    ) -> anyhow::Result<OwnedFd> {
        filter.export_bpf(&self.fd)?;
        self.reset_and_seal()?;
        Ok(self.fd)
    }

    pub fn write(mut self, data: &CStr) -> anyhow::Result<OwnedFd> {
        unsafe {
            let fd = self.fd.as_raw_fd();
            cvt(libc::write(
                fd,
                data.as_ptr().cast(),
                data.count_bytes() as libc::size_t,
            ))?;
            self.reset_and_seal()?;
        }
        Ok(self.fd)
    }

    /// Modal: like [`Self::write`], for data that may hold NUL bytes (an X authority file).
    pub fn write_bytes(mut self, mut data: &[u8]) -> anyhow::Result<OwnedFd> {
        while !data.is_empty() {
            let written = unsafe {
                cvt(libc::write(self.fd.as_raw_fd(), data.as_ptr().cast(), data.len() as libc::size_t))?
            };
            data = &data[written as usize..];
        }
        self.reset_and_seal()?;
        Ok(self.fd)
    }

    fn reset_and_seal(&mut self) -> anyhow::Result<()> {
        unsafe {
            let fd = self.fd.as_raw_fd();
            libc::lseek(fd, 0, libc::SEEK_SET);
            cvt(libc::fcntl(
                fd,
                libc::F_ADD_SEALS,
                libc::F_SEAL_SEAL
                    | libc::F_SEAL_SHRINK
                    | libc::F_SEAL_GROW
                    | libc::F_SEAL_WRITE,
            ))?;
        }
        Ok(())
    }
}

pub fn open_pipe() -> anyhow::Result<(OwnedFd, OwnedFd)> {
    let mut fds = [0, 0];
    unsafe {
        cvt(libc::pipe2(&raw mut fds as *mut _, libc::O_CLOEXEC))?;
        Ok((OwnedFd::from_raw_fd(fds[0]), OwnedFd::from_raw_fd(fds[1])))
    }
}

pub async fn ensure_valid_command(
    command: &crate::SandboxCommand,
) -> Result<()> {
    for path in command
        .ensure_dirs_exist
        .iter()
        .chain(&command.read_only_paths)
        .chain(&command.read_write_paths)
        .chain(std::iter::once(&command.executable))
        .chain(command.working_directory.iter())
    {
        ensure_exposable_path(path).await?;
    }
    Ok(())
}

async fn ensure_exposable_path(path: &Path) -> Result<()> {
    let check = |path: &Path| {
        anyhow::ensure!(
            !path.starts_with("/tmp"),
            "cannot expose {}: Flatpak's private /tmp cannot be exposed through the host portal; use a persistent or cache directory instead",
            path.display()
        );
        Ok(())
    };
    check(path)?;
    for ancestor in path.ancestors() {
        match tokio::fs::canonicalize(ancestor).await {
            Ok(canonical) => return check(&canonical),
            Err(error) if error.kind() == std::io::ErrorKind::NotFound => {
                continue;
            }
            Err(_) => break,
        }
    }
    Ok(())
}
