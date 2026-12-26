//! Modal: gives the game what's moved into its folders while it runs.
//!
//! Windows only works out a file's inherited permissions when it's created. A
//! file moved in from elsewhere on the same drive (a shader pack dragged from
//! Downloads into the folder the game opened) keeps the ones it had, so the game
//! sees it but isn't allowed to read it until the next launch grants the folder
//! again. This watches the folders the game may change, and has such files take
//! their folder's permissions, as if they had been copied there.

use std::{
    ffi::OsString,
    fs::{File, OpenOptions},
    os::windows::{
        ffi::OsStringExt,
        fs::OpenOptionsExt,
        io::{AsRawHandle, OwnedHandle},
    },
    path::{Path, PathBuf},
    sync::Arc,
};

use anyhow::{Context, Result, ensure};
use windows::{
    Win32::{
        Foundation::{
            ERROR_IO_PENDING, HANDLE, HLOCAL, LocalFree, WAIT_OBJECT_0,
        },
        Security::{
            ACL,
            Authorization::{
                ConvertStringSidToSidW, GetSecurityInfo, SE_FILE_OBJECT,
                SetSecurityInfo,
            },
            DACL_SECURITY_INFORMATION, GetSecurityDescriptorControl,
            PSECURITY_DESCRIPTOR, PSID, SE_DACL_PROTECTED,
            UNPROTECTED_DACL_SECURITY_INFORMATION,
        },
        Storage::FileSystem::{
            BY_HANDLE_FILE_INFORMATION, FILE_ACTION_ADDED,
            FILE_ATTRIBUTE_DIRECTORY, FILE_ATTRIBUTE_REPARSE_POINT,
            FILE_FLAG_BACKUP_SEMANTICS, FILE_FLAG_OPEN_REPARSE_POINT,
            FILE_FLAG_OVERLAPPED, FILE_LIST_DIRECTORY, FILE_NAME_NORMALIZED,
            FILE_NOTIFY_CHANGE_DIR_NAME, FILE_NOTIFY_CHANGE_FILE_NAME,
            FILE_NOTIFY_INFORMATION, FILE_READ_ATTRIBUTES, FILE_SHARE_DELETE,
            FILE_SHARE_READ, FILE_SHARE_WRITE, GetFileInformationByHandle,
            GetFinalPathNameByHandleW, READ_CONTROL, ReadDirectoryChangesW,
            WRITE_DAC,
        },
        System::{
            IO::{CancelIoEx, GetOverlappedResult, OVERLAPPED},
            Threading::{
                CreateEventW, INFINITE, SetEvent, WaitForMultipleObjects,
            },
        },
    },
    core::PCWSTR,
};

use super::appcontainer::has_read_entry_for;
use crate::util::to_wide;

/// Stops watching when dropped.
#[derive(Debug)]
pub struct MovedInWatch {
    stop: Arc<OwnedHandle>,
}

impl MovedInWatch {
    /// `folders` are the ones the sandbox can write to.
    pub fn start(folders: Vec<PathBuf>, app_container_sid: &OsString) -> Result<Self> {
        let stop = Arc::new(new_event()?);
        for folder in folders {
            let Ok(folder) = folder.canonicalize() else {
                continue;
            };
            if !folder.is_dir() {
                continue;
            }
            let stop = stop.clone();
            let sid = app_container_sid.clone();
            std::thread::Builder::new()
                .name("Modal Sandbox Moved In".to_string())
                .spawn(move || {
                    if let Err(err) = watch(&folder, &sid, &stop) {
                        tracing::warn!("no longer watching {folder:?} for moved files: {err:#}");
                    }
                })
                .context("spawning moved in thread")?;
        }
        Ok(Self { stop })
    }
}

impl Drop for MovedInWatch {
    fn drop(&mut self) {
        _ = unsafe { SetEvent(HANDLE(self.stop.as_raw_handle())) };
    }
}

fn new_event() -> Result<OwnedHandle> {
    super::to_owned_handle(unsafe { CreateEventW(None, true, false, None)? })
}

struct ContainerSid(PSID);

impl ContainerSid {
    fn parse(sid: &OsString) -> Result<Self> {
        let encoded = to_wide(sid);
        let mut parsed = PSID::default();
        unsafe { ConvertStringSidToSidW(PCWSTR(encoded.as_ptr()), &raw mut parsed) }
            .context("converting app container string sid to sid")?;
        Ok(Self(parsed))
    }
}

impl Drop for ContainerSid {
    fn drop(&mut self) {
        unsafe { LocalFree(Some(HLOCAL(self.0.0))) };
    }
}

fn watch(folder: &Path, sid: &OsString, stop: &OwnedHandle) -> Result<()> {
    let sid = ContainerSid::parse(sid)?;
    let directory = OpenOptions::new()
        .access_mode(FILE_LIST_DIRECTORY.0)
        .share_mode((FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE).0)
        .custom_flags((FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OVERLAPPED).0)
        .open(folder)
        .context("opening folder")?;
    let handle = HANDLE(directory.as_raw_handle());
    let changed = new_event()?;

    // Aligned for FILE_NOTIFY_INFORMATION
    let mut buffer = vec![0u32; 16 * 1024];
    // Whatever arrived between granting the folder and watching it, and when more changed than fits the buffer
    let mut look_around = true;
    loop {
        let mut overlapped = OVERLAPPED {
            hEvent: HANDLE(changed.as_raw_handle()),
            ..Default::default()
        };
        unsafe {
            ReadDirectoryChangesW(
                handle,
                buffer.as_mut_ptr().cast(),
                (buffer.len() * 4) as u32,
                true,
                FILE_NOTIFY_CHANGE_FILE_NAME | FILE_NOTIFY_CHANGE_DIR_NAME,
                None,
                Some(&raw mut overlapped),
                None,
            )
        }
        .context("watching folder")?;
        if look_around {
            look_around = false;
            check_entries(folder, folder, &sid, 2);
        }

        let signaled = unsafe {
            WaitForMultipleObjects(
                &[
                    HANDLE(stop.as_raw_handle()),
                    HANDLE(changed.as_raw_handle()),
                ],
                false,
                INFINITE,
            )
        };
        let mut length = 0;
        if signaled.0 != WAIT_OBJECT_0.0 + 1 {
            // The buffer must outlive the request, so wait for it to be cancelled
            unsafe {
                _ = CancelIoEx(handle, Some(&raw const overlapped));
                _ = GetOverlappedResult(handle, &raw const overlapped, &raw mut length, true);
            }
            return Ok(());
        }
        if let Err(err) =
            unsafe { GetOverlappedResult(handle, &raw const overlapped, &raw mut length, true) }
            && err.code() != ERROR_IO_PENDING.to_hresult()
        {
            return Err(err).context("reading folder changes");
        }
        if length == 0 {
            look_around = true;
            continue;
        }
        for name in added_names(&buffer, length as usize) {
            check(folder, &folder.join(name), &sid);
        }
    }
}

/// The paths (relative to the watched folder) of new entries.
fn added_names(buffer: &[u32], length: usize) -> Vec<PathBuf> {
    let mut names = Vec::new();
    let name_offset = std::mem::offset_of!(FILE_NOTIFY_INFORMATION, FileName);
    let length = length.min(size_of_val(buffer));
    let start = buffer.as_ptr().cast::<u8>();
    let mut offset = 0;
    while offset + name_offset <= length {
        let entry = unsafe { start.add(offset) };
        // The last entry can be shorter than the struct
        let (next, action, name_length) = unsafe {
            let entry = entry.cast::<u32>();
            (entry.read(), entry.add(1).read(), entry.add(2).read() as usize)
        };
        if offset + name_offset + name_length > length {
            break;
        }
        if action == FILE_ACTION_ADDED.0 {
            let name = unsafe {
                std::slice::from_raw_parts(entry.add(name_offset).cast::<u16>(), name_length / 2)
            };
            names.push(PathBuf::from(OsString::from_wide(name)));
        }
        if next == 0 {
            break;
        }
        offset += next as usize;
    }
    names
}

fn check_entries(root: &Path, folder: &Path, sid: &ContainerSid, depth: u32) {
    let Ok(entries) = std::fs::read_dir(folder) else {
        return;
    };
    for entry in entries.flatten() {
        let path = entry.path();
        let shared = check(root, &path, sid);
        // (What's in a folder that was just given is given with it)
        if !shared && depth > 1 && entry.file_type().is_ok_and(|kind| kind.is_dir()) {
            check_entries(root, &path, sid, depth - 1);
        }
    }
}

fn check(root: &Path, path: &Path, sid: &ContainerSid) -> bool {
    match take_folder_permissions(root, path, &sid.0) {
        Ok(changed) => {
            if changed {
                tracing::info!(path = %path.display(), "sandbox given a file moved into its folder");
            }
            changed
        }
        Err(err) => {
            // Often a temporary file that's gone again
            tracing::debug!("unable to check {path:?}: {err:#}");
            false
        }
    }
}

/// Has `path` inherit from the folder it's in, if the sandbox may not read it as it is. Returns whether it did.
///
/// The game can change `root` at the same time, so everything is asked of (and done to) the file that was opened: not a
/// link, really inside of `root`, and not known by another name elsewhere too (a hard link shares its permissions).
fn take_folder_permissions(root: &Path, path: &Path, sid: &PSID) -> Result<bool> {
    let file = OpenOptions::new()
        .access_mode((READ_CONTROL | WRITE_DAC | FILE_READ_ATTRIBUTES).0)
        .share_mode((FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE).0)
        .custom_flags((FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT).0)
        .open(path)
        .context("opening")?;
    let handle = HANDLE(file.as_raw_handle());

    let mut info = BY_HANDLE_FILE_INFORMATION::default();
    unsafe { GetFileInformationByHandle(handle, &raw mut info) }.context("reading attributes")?;
    let is_directory = info.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY.0 != 0;
    if info.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT.0 != 0
        || (!is_directory && info.nNumberOfLinks > 1)
    {
        return Ok(false);
    }
    let real = final_path(&file)?;
    ensure!(
        real != root && real.starts_with(root),
        "leads to {real:?}, outside of the game's folder"
    );

    let mut acl: *mut ACL = std::ptr::null_mut();
    let mut descriptor = PSECURITY_DESCRIPTOR::default();
    unsafe {
        GetSecurityInfo(
            handle,
            SE_FILE_OBJECT,
            DACL_SECURITY_INFORMATION,
            None,
            None,
            Some(&raw mut acl),
            None,
            Some(&raw mut descriptor),
        )
    }
    .ok()
    .context("reading permissions")?;
    scopeguard::defer! {
        unsafe { LocalFree(Some(HLOCAL(descriptor.0))) };
    }
    let (mut control, mut revision) = (0, 0);
    unsafe { GetSecurityDescriptorControl(descriptor, &raw mut control, &raw mut revision) }
        .context("reading permission flags")?;
    // Someone turned inheriting off for this one: it stays as they set it
    if acl.is_null() || control & SE_DACL_PROTECTED.0 != 0 || has_read_entry_for(sid, acl)? {
        return Ok(false);
    }

    // Windows leaves the entries the file came with that were its own, and works out the inherited ones again
    unsafe {
        SetSecurityInfo(
            handle,
            SE_FILE_OBJECT,
            DACL_SECURITY_INFORMATION | UNPROTECTED_DACL_SECURITY_INFORMATION,
            None,
            None,
            Some(acl),
            None,
        )
    }
    .ok()
    .context("inheriting permissions")?;
    Ok(true)
}

fn final_path(file: &File) -> Result<PathBuf> {
    let mut buffer = vec![0u16; 1024];
    loop {
        let length = unsafe {
            GetFinalPathNameByHandleW(HANDLE(file.as_raw_handle()), &mut buffer, FILE_NAME_NORMALIZED)
        } as usize;
        ensure!(length != 0, "reading path: {}", windows::core::Error::from_win32());
        if length < buffer.len() {
            return Ok(PathBuf::from(OsString::from_wide(&buffer[..length])));
        }
        buffer.resize(length + 1, 0);
    }
}

#[cfg(test)]
mod modal_tests {
    use super::*;
    use std::process::Command;

    /// No real container's.
    const SID: &str = "S-1-15-2-1-22-333-4444-55555-666666-7777777";

    fn icacls(path: &Path, arguments: &[&str]) {
        let path = super::super::appcontainer::strip_verbatim_prefix(path);
        assert!(Command::new("icacls").arg(path).args(arguments).output().unwrap().status.success());
    }

    fn readable(path: &Path) -> bool {
        let path = super::super::appcontainer::strip_verbatim_prefix(path);
        let listed = Command::new("icacls").arg(path).output().unwrap();
        String::from_utf8_lossy(&listed.stdout).contains(SID)
    }

    /// A folder the container may change, and one beside it that it knows nothing of.
    fn folders() -> (tempfile::TempDir, PathBuf, PathBuf) {
        let temp = tempfile::tempdir().unwrap();
        let root = temp.path().canonicalize().unwrap();
        let (game, downloads) = (root.join("game"), root.join("downloads"));
        std::fs::create_dir_all(game.join("shaderpacks")).unwrap();
        std::fs::create_dir_all(downloads.join("Pack/shaders")).unwrap();
        std::fs::write(downloads.join("Pack/shaders/a.fsh"), b"x").unwrap();
        for name in ["pack.zip", "own.zip", "hard.zip", "private.txt"] {
            std::fs::write(downloads.join(name), b"x").unwrap();
        }
        icacls(&game, &["/grant", &format!("*{SID}:(OI)(CI)(M)")]);
        (temp, game, downloads)
    }

    #[test]
    fn whats_moved_in_takes_the_folders_permissions() {
        let (_temp, game, downloads) = folders();
        let sid = ContainerSid::parse(&SID.into()).unwrap();
        let packs = game.join("shaderpacks");
        let take = |path: &Path| take_folder_permissions(&game, path, &sid.0);

        std::fs::rename(downloads.join("pack.zip"), packs.join("pack.zip")).unwrap();
        std::fs::rename(downloads.join("Pack"), packs.join("Pack")).unwrap();
        assert!(!readable(&packs.join("pack.zip")));
        assert!(take(&packs.join("pack.zip")).unwrap());
        assert!(take(&packs.join("Pack")).unwrap());
        assert!(readable(&packs.join("pack.zip")));
        assert!(readable(&packs.join("Pack/shaders/a.fsh")));
        // Already right: nothing to do.
        assert!(!take(&packs.join("pack.zip")).unwrap());

        // Permissions that were set on purpose, and a file that's elsewhere too, stay as they are.
        icacls(&downloads.join("own.zip"), &["/inheritance:d"]);
        std::fs::rename(downloads.join("own.zip"), packs.join("own.zip")).unwrap();
        std::fs::hard_link(downloads.join("hard.zip"), packs.join("hard.zip")).unwrap();
        for name in ["own.zip", "hard.zip"] {
            assert!(!take(&packs.join(name)).unwrap());
            assert!(!readable(&packs.join(name)));
        }

        // A link leads nowhere: neither it nor what's behind it.
        junction::create(super::super::appcontainer::strip_verbatim_prefix(&downloads), game.join("link")).unwrap();
        assert!(!take(&game.join("link")).unwrap());
        assert!(take(&game.join("link/private.txt")).is_err());
        assert!(!readable(&downloads.join("private.txt")));
        assert!(!readable(&downloads));
    }

    #[test]
    fn moved_in_files_are_noticed() {
        let (_temp, game, downloads) = folders();
        let packs = game.join("shaderpacks");
        // Before and while it's watched
        std::fs::rename(downloads.join("own.zip"), packs.join("own.zip")).unwrap();
        let _watch = MovedInWatch::start(vec![game.clone()], &SID.into()).unwrap();
        std::thread::sleep(std::time::Duration::from_millis(300));
        std::fs::rename(downloads.join("pack.zip"), packs.join("pack.zip")).unwrap();
        let both = || readable(&packs.join("own.zip")) && readable(&packs.join("pack.zip"));
        assert!((0..50).any(|_| {
            std::thread::sleep(std::time::Duration::from_millis(100));
            both()
        }));
    }
}
