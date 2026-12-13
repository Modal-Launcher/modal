use std::path::PathBuf;

use crate::SandboxHandle;

pub async fn launch_file_safe(path: PathBuf, sandbox_handle: SandboxHandle) {
    let Some(extension) = path.extension() else {
        return;
    };

    // Ensure extension matches files we allow (images, video, audio)
    match extension.to_ascii_lowercase().as_encoded_bytes() {
        // Image formats
        b"jpg" | b"jpeg" | b"png" | b"gif" | b"webp" | b"cr2" | b"tif"
        | b"tiff" | b"bmp" => {}
        // Video formats
        b"mp4" | b"m4v" | b"mkv" | b"webm" | b"mov" | b"avi" | b"mpg" => {}
        // Audio formats
        b"mid" | b"mp3" | b"m4a" | b"ogg" | b"flac" | b"wav" | b"amr"
        | b"aac" | b"aiff" => {}
        // Refuse to open other formats
        _ => {
            return;
        }
    }

    // On Linux, file opening is typically determined by the mime type rather than extension
    // Therefore, for security reasons, we need to copy the file to a safe place before we check the mime type
    // of the file. This is to prevent a TOCTOU exploit where the program could replace the file
    // with a malicious executable after we check the mime.
    // Modal: the copy reads the file itself, never a link (the game could point one at a private file, or at
    // /dev/zero to fill /tmp, which is often memory), only a plain file of a sensible size, into a folder only this
    // user can read (a copy in /tmp kept the original's permissions, readable by every user if it was), and old
    // copies are removed.
    #[cfg(target_os = "linux")]
    let path = {
        let extension = extension.to_os_string();
        match tokio::task::spawn_blocking(move || private_copy(&path, &extension)).await {
            Ok(Ok(copy)) => copy,
            Ok(Err(err)) => {
                tracing::warn!("SandboxAPI not opening the file: {err}");
                return;
            }
            Err(_) => return,
        }
    };

    // Ensure mime type is image, video or audio
    let Ok(Some(file_type)) = infer::get_from_path(&path) else {
        return;
    };
    let matcher_type = file_type.matcher_type();
    if !matches!(
        matcher_type,
        infer::MatcherType::Image
            | infer::MatcherType::Video
            | infer::MatcherType::Audio
    ) {
        return;
    }

    launch_file(path, sandbox_handle).await
}

async fn launch_file(
    path: PathBuf,
    #[cfg_attr(not(target_os = "macos"), allow(unused))]
    sandbox_handle: SandboxHandle,
) {
    #[cfg(target_os = "macos")]
    launch_file_macos(&path, &sandbox_handle);

    #[cfg(target_os = "linux")]
    {
        let Ok(file) = std::fs::File::open(&path) else {
            return;
        };
        let result = ashpd::desktop::open_uri::OpenFileRequest::default()
            .send_file(&std::os::fd::AsFd::as_fd(&file))
            .await;
        if let Err(err) = result {
            tracing::error!("SandboxAPI failed to send OpenFile: {err}");
        } else {
            return;
        }
    }

    #[cfg(not(target_os = "macos"))]
    if let Err(err) = open::that_detached(path) {
        tracing::error!("SandboxAPI failed to open file: {err}");
    }
}

#[cfg(target_os = "macos")]
fn launch_file_macos(path: &std::path::Path, sandbox_handle: &SandboxHandle) {
    use objc2_app_kit::NSWorkspace;
    use objc2_foundation::NSURL;

    let Some(url) = NSURL::from_file_path(path) else {
        return;
    };
    let Some(extension) = path.extension().and_then(|ext| ext.to_str()) else {
        return;
    };

    // We explicitly look up the application ourselves to avoid exploits
    // involving replacing the file with a symlink pointing at a different
    // file type.
    // If a malicious mod tries to replace `a.png` with a symlink
    // pointing at `b.sh` then `b.sh` will end up being opened with Preview
    // which will probably fail

    let workspace = NSWorkspace::sharedWorkspace();
    let Some(application) = find_application_for_extension(
        &workspace, extension,
    )
    .and_then(|application| {
        super::resolve_trusted_application(&application, sandbox_handle)
    }) else {
        tracing::warn!(
            "SandboxAPI found no trusted application to open .{extension} files"
        );
        return;
    };

    super::open_with_application(&workspace, &url, &application);
}

#[cfg(target_os = "macos")]
fn find_application_for_extension(
    workspace: &objc2_app_kit::NSWorkspace,
    extension: &str,
) -> Option<objc2::rc::Retained<objc2_foundation::NSURL>> {
    if objc2::available!(macos = 12.0) {
        let content_type = super::content_type_for_extension(extension)?;
        return unsafe {
            objc2::msg_send![
                workspace,
                URLForApplicationToOpenContentType: &*content_type
            ]
        };
    }

    let placeholder = tempfile::Builder::new()
        .suffix(&format!(".{extension}"))
        .tempfile()
        .ok()?;
    let url = objc2_foundation::NSURL::from_file_path(placeholder.path())?;
    workspace.URLForApplicationToOpenURL(&url)
}

/// Modal: the largest file the game may have opened (a video, say).
#[cfg(target_os = "linux")]
const MAX_OPENED_FILE: u64 = 1 << 30;

/// Modal: copies `path` (a plain file, not followed if it's a link) into a folder of this user's own and returns the
/// copy. Copies older than an hour are removed first.
#[cfg(target_os = "linux")]
fn private_copy(path: &std::path::Path, extension: &std::ffi::OsStr) -> std::io::Result<PathBuf> {
    use std::{
        io::{Error, ErrorKind, Read},
        os::unix::fs::{DirBuilderExt, MetadataExt, OpenOptionsExt},
    };

    let source = std::fs::OpenOptions::new()
        .read(true)
        .custom_flags(libc::O_NOFOLLOW | libc::O_NONBLOCK)
        .open(path)?;
    let meta = source.metadata()?;
    if !meta.is_file() {
        return Err(Error::new(ErrorKind::InvalidInput, "not a plain file"));
    }
    if meta.len() > MAX_OPENED_FILE {
        return Err(Error::new(ErrorKind::InvalidInput, "too large"));
    }

    let base = directories::BaseDirs::new()
        .and_then(|dirs| dirs.runtime_dir().map(std::path::Path::to_path_buf))
        .or_else(|| directories::BaseDirs::new().map(|dirs| dirs.cache_dir().to_path_buf()))
        .ok_or_else(|| Error::new(ErrorKind::NotFound, "no private folder"))?;
    let folder = base.join("modal-sandbox-opened");
    match std::fs::DirBuilder::new().mode(0o700).create(&folder) {
        Ok(()) => {}
        Err(err) if err.kind() == ErrorKind::AlreadyExists => {}
        Err(err) => return Err(err),
    }
    let folder_meta = std::fs::symlink_metadata(&folder)?;
    if !folder_meta.is_dir() || folder_meta.uid() != unsafe { libc::getuid() } || folder_meta.mode() & 0o077 != 0 {
        return Err(Error::new(ErrorKind::PermissionDenied, "the folder for opened files isn't this user's own"));
    }
    if let Ok(entries) = std::fs::read_dir(&folder) {
        for entry in entries.flatten() {
            let old = entry
                .metadata()
                .and_then(|meta| meta.modified())
                .ok()
                .and_then(|modified| modified.elapsed().ok())
                .is_some_and(|age| age > std::time::Duration::from_secs(60 * 60));
            if old {
                _ = std::fs::remove_file(entry.path());
            }
        }
    }

    let mut copy_path = folder.join(uuid::Uuid::now_v7().to_string());
    copy_path.set_extension(extension);
    let mut copy = std::fs::OpenOptions::new()
        .write(true)
        .create_new(true)
        .mode(0o600)
        .custom_flags(libc::O_NOFOLLOW)
        .open(&copy_path)?;
    let copied = std::io::copy(&mut source.take(MAX_OPENED_FILE + 1), &mut copy);
    if !copied.is_ok_and(|bytes| bytes <= MAX_OPENED_FILE) {
        _ = std::fs::remove_file(&copy_path);
        return Err(Error::new(ErrorKind::InvalidData, "couldn't copy the file"));
    }
    Ok(copy_path)
}
