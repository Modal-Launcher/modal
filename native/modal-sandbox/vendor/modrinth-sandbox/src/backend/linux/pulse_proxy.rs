//! Modal: a filter between the game and the sound server (PulseAudio, or PipeWire's PulseAudio server).
//!
//! Any client of the sound server may ask it to load a module, and some modules load a library from a path the
//! client names (`module-ladspa-sink plugin=…`): a mod could have the sound server, which runs outside the
//! sandbox, run its own code. The game gets this filter's socket instead of the server's. It passes everything on
//! except the requests that load or unload modules, end the server or other clients' streams, move other
//! programs' streams, change the computer's sound setup (default devices, card profiles, ports, suspending a
//! device), or talk to a module's own extension commands or message handlers, which it answers with "access
//! denied".
//!
//! It also turns off shared memory (by clearing the flags in the client's `AUTH`): with it, requests can travel
//! through a shared ring buffer this filter wouldn't see. Sound then goes through the socket, which is plenty for a
//! game.
//!
//! The protocol: each frame is a 20-byte header (big-endian length, channel, two offset words and flags) and a
//! payload. Requests are on channel `u32::MAX`; their payload is a tag struct starting with the command
//! (`'L'` + u32) and the request's tag (`'L'` + u32).

use std::{
    io::{self, Read, Write},
    net::Shutdown,
    os::unix::{
        fs::PermissionsExt,
        net::{UnixListener, UnixStream},
    },
    path::{Path, PathBuf},
    sync::{
        Arc, Mutex,
        atomic::{AtomicBool, Ordering},
    },
};

const HEADER: usize = 20;
const PACKET_CHANNEL: u32 = u32::MAX;
const TAG_U32: u8 = b'L';
const COMMAND_AUTH: u32 = 8;
/// EXIT, KILL_CLIENT, KILL_SINK_INPUT, KILL_SOURCE_OUTPUT, LOAD_MODULE, UNLOAD_MODULE, EXTENSION; and the ones that
/// change how the whole computer's sound is set up or steer other programs' streams, which a game never sends:
/// SET_DEFAULT_SINK, SET_DEFAULT_SOURCE, MOVE_SINK_INPUT, MOVE_SOURCE_OUTPUT (another program's sound, or what it
/// records, sent somewhere else), SUSPEND_SINK, SUSPEND_SOURCE, SET_CARD_PROFILE, SET_SINK_PORT, SET_SOURCE_PORT,
/// SET_PORT_LATENCY_OFFSET and SEND_OBJECT_MESSAGE (requests to the server's own modules, such as switching a
/// Bluetooth headset's codec).
const BLOCKED: &[u32] = &[7, 44, 45, 48, 49, 50, 51, 52, 67, 68, 70, 71, 87, 90, 96, 97, 100, 104];
const ERROR_ACCESS: u32 = 1;
/// PA_PROTOCOL_FLAG_SHM and PA_PROTOCOL_FLAG_MEMFD.
const SHARED_MEMORY_FLAGS: u32 = 0xC000_0000;
/// The largest frame passed on; PulseAudio's own limit is far below.
const MAX_FRAME: usize = 16 << 20;

#[derive(Debug)]
pub struct PulseProxy {
    folder: PathBuf,
    socket: PathBuf,
    stop: Arc<AtomicBool>,
}

impl PulseProxy {
    /// Listens at `folder/native` (a new folder only this user can open) for clients of the server at `upstream`.
    pub fn start(upstream: PathBuf, folder: PathBuf) -> io::Result<Self> {
        std::fs::create_dir(&folder)?;
        std::fs::set_permissions(&folder, std::fs::Permissions::from_mode(0o700))?;
        let socket = folder.join("native");
        let listener = UnixListener::bind(&socket)?;
        let stop = Arc::new(AtomicBool::new(false));
        let stopped = stop.clone();
        std::thread::Builder::new()
            .name("pulse-filter".into())
            .spawn(move || {
                for client in listener.incoming() {
                    if stopped.load(Ordering::Relaxed) {
                        break;
                    }
                    let Ok(client) = client else {
                        continue;
                    };
                    let upstream = upstream.clone();
                    _ = std::thread::Builder::new()
                        .name("pulse-filter-client".into())
                        .spawn(move || {
                            if let Err(err) = serve(client, &upstream) {
                                tracing::debug!("sound filter connection ended: {err}");
                            }
                        });
                }
            })?;
        Ok(Self { folder, socket, stop })
    }

    pub fn socket_path(&self) -> &Path {
        &self.socket
    }

    /// The sound server's socket, if it's a local one: `PULSE_SERVER` (`unix:` entries), else the usual places.
    pub fn find_server(runtime_dir: &Path) -> Option<PathBuf> {
        if let Some(servers) = std::env::var_os("PULSE_SERVER") {
            return servers
                .to_string_lossy()
                .split_whitespace()
                .find_map(|server| server.strip_prefix("unix:"))
                .map(PathBuf::from)
                .filter(|path| path.exists());
        }
        [runtime_dir.join("pulse").join("native"), PathBuf::from("/run/pulse/native")]
            .into_iter()
            .find(|path| path.exists())
    }
}

impl Drop for PulseProxy {
    fn drop(&mut self) {
        self.stop.store(true, Ordering::Relaxed);
        // Wakes the listening thread so it sees `stop`.
        _ = UnixStream::connect(&self.socket);
        _ = std::fs::remove_dir_all(&self.folder);
    }
}

fn serve(client: UnixStream, upstream: &Path) -> io::Result<()> {
    let server = UnixStream::connect(upstream)?;
    let to_client = Arc::new(Mutex::new(client.try_clone()?));

    // Server to client: whole frames, so they don't interleave with the refusals written below.
    {
        let mut from_server = server.try_clone()?;
        let to_client = to_client.clone();
        let client = client.try_clone()?;
        std::thread::Builder::new()
            .name("pulse-filter-server".into())
            .spawn(move || {
                while let Ok(frame) = read_frame(&mut from_server) {
                    let written = to_client.lock().map_err(|_| ()).and_then(|mut to| to.write_all(&frame).map_err(|_| ()));
                    if written.is_err() {
                        break;
                    }
                }
                _ = client.shutdown(Shutdown::Both);
            })?;
    }

    let mut from_client = client;
    let mut to_server = server;
    let result = loop {
        let mut frame = match read_frame(&mut from_client) {
            Ok(frame) => frame,
            Err(err) if err.kind() == io::ErrorKind::UnexpectedEof => break Ok(()),
            Err(err) => break Err(err),
        };
        if let Some(command) = packet_u32(&frame, 0) {
            if command == COMMAND_AUTH {
                // The version (third value) carries the shared memory flags in its top bits.
                if let Some(version) = packet_u32(&frame, 2) {
                    let start = HEADER + 2 * 5 + 1;
                    frame[start..start + 4].copy_from_slice(&(version & !SHARED_MEMORY_FLAGS).to_be_bytes());
                }
            } else if BLOCKED.contains(&command) {
                tracing::warn!("refused sound server command {command} from the game");
                if let Some(tag) = packet_u32(&frame, 1) {
                    let refusal = error_packet(tag);
                    let written = to_client.lock().map_err(|_| io::ErrorKind::Other.into()).and_then(|mut to| to.write_all(&refusal));
                    if let Err(err) = written {
                        break Err(err);
                    }
                }
                continue;
            }
        }
        if let Err(err) = to_server.write_all(&frame) {
            break Err(err);
        }
    };
    _ = to_server.shutdown(Shutdown::Both);
    result
}

/// One frame (header and payload).
fn read_frame(stream: &mut UnixStream) -> io::Result<Vec<u8>> {
    let mut header = [0u8; HEADER];
    stream.read_exact(&mut header)?;
    let length = u32::from_be_bytes([header[0], header[1], header[2], header[3]]) as usize;
    if length > MAX_FRAME {
        return Err(io::Error::new(io::ErrorKind::InvalidData, "sound frame too large"));
    }
    let mut frame = Vec::with_capacity(HEADER + length);
    frame.extend_from_slice(&header);
    frame.resize(HEADER + length, 0);
    stream.read_exact(&mut frame[HEADER..])?;
    Ok(frame)
}

/// The `index`th value of a request when it's a u32 (0 is the command, 1 the tag, 2 AUTH's version).
fn packet_u32(frame: &[u8], index: usize) -> Option<u32> {
    let channel = u32::from_be_bytes(frame.get(4..8)?.try_into().ok()?);
    if channel != PACKET_CHANNEL {
        return None;
    }
    let start = HEADER + index * 5;
    if *frame.get(start)? != TAG_U32 {
        return None;
    }
    Some(u32::from_be_bytes(frame.get(start + 1..start + 5)?.try_into().ok()?))
}

/// PA_COMMAND_ERROR for the request `tag`, with PA_ERR_ACCESS.
fn error_packet(tag: u32) -> Vec<u8> {
    let mut packet = Vec::with_capacity(HEADER + 15);
    packet.extend_from_slice(&15u32.to_be_bytes());
    packet.extend_from_slice(&PACKET_CHANNEL.to_be_bytes());
    packet.extend_from_slice(&[0; 12]);
    for value in [0, tag, ERROR_ACCESS] {
        packet.push(TAG_U32);
        packet.extend_from_slice(&value.to_be_bytes());
    }
    packet
}

#[cfg(test)]
mod tests {
    use super::*;

    fn packet(values: &[u32]) -> Vec<u8> {
        let mut frame = Vec::new();
        frame.extend_from_slice(&((values.len() * 5) as u32).to_be_bytes());
        frame.extend_from_slice(&PACKET_CHANNEL.to_be_bytes());
        frame.extend_from_slice(&[0; 12]);
        for value in values {
            frame.push(TAG_U32);
            frame.extend_from_slice(&value.to_be_bytes());
        }
        frame
    }

    #[test]
    fn reads_requests() {
        let load = packet(&[51, 7]);
        assert_eq!(packet_u32(&load, 0), Some(51));
        assert_eq!(packet_u32(&load, 1), Some(7));
        let auth = packet(&[COMMAND_AUTH, 1, 35 | SHARED_MEMORY_FLAGS]);
        assert_eq!(packet_u32(&auth, 2), Some(35 | SHARED_MEMORY_FLAGS));
        let error = error_packet(9);
        assert_eq!(packet_u32(&error, 0), Some(0));
        assert_eq!(packet_u32(&error, 1), Some(9));
        assert_eq!(packet_u32(&error, 2), Some(ERROR_ACCESS));
    }
}
