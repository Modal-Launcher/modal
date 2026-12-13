//! Modal: keeping the game away from the host's abstract Unix sockets (Linux).
//!
//! The game shares the host's network namespace (it needs the network), and abstract Unix sockets belong to the
//! network namespace, not the file system: a mod can list them in `/proc/net/unix` and connect to any of them. Some
//! are a way out, the session bus above all when it listens on one (`unix:abstract=...`, as `dbus-launch` sets up):
//! through the real bus, not the filtered proxy, a mod could have a desktop service start a program outside the
//! sandbox.
//!
//! With Landlock's abstract socket scoping (ABI 6, Linux 6.12) the game is started through Modal's helper, which
//! restricts itself and then runs Java: nothing in the sandbox can connect to an abstract socket made outside it.
//! X11 clients (libxcb up to 1.17) try X's abstract socket first and only fall back to its file socket when the
//! abstract one doesn't exist, so the game is given X under a display number with no abstract socket on the host,
//! and the X authority cookies are rewritten to that number. On older kernels the sandbox refuses to start when the
//! session bus is abstract.

/// The helper's argument for "block abstract sockets, then run the rest".
pub const WRAPPER_ARGUMENT: &str = "--modal-block-abstract-sockets";

/// Whether this kernel's Landlock can keep a process from abstract sockets made outside its domain (ABI 6).
#[cfg(target_os = "linux")]
pub fn supported() -> bool {
    const LANDLOCK_CREATE_RULESET_VERSION: u32 = 1;
    let abi = unsafe {
        libc::syscall(
            libc::SYS_landlock_create_ruleset,
            std::ptr::null::<u8>(),
            0usize,
            LANDLOCK_CREATE_RULESET_VERSION,
        )
    };
    abi >= 6
}

#[cfg(not(target_os = "linux"))]
pub fn supported() -> bool {
    false
}

/// Keeps this process and everything it starts from abstract sockets made outside it. Also sets no_new_privs,
/// which Landlock needs.
#[cfg(target_os = "linux")]
pub fn restrict_self() -> std::io::Result<()> {
    #[repr(C)]
    struct RulesetAttr {
        handled_access_fs: u64,
        handled_access_net: u64,
        scoped: u64,
    }
    const LANDLOCK_SCOPE_ABSTRACT_UNIX_SOCKET: u64 = 1 << 0;

    if unsafe { libc::prctl(libc::PR_SET_NO_NEW_PRIVS, 1, 0, 0, 0) } != 0 {
        return Err(std::io::Error::last_os_error());
    }
    let attr = RulesetAttr {
        handled_access_fs: 0,
        handled_access_net: 0,
        scoped: LANDLOCK_SCOPE_ABSTRACT_UNIX_SOCKET,
    };
    let fd = unsafe {
        libc::syscall(
            libc::SYS_landlock_create_ruleset,
            &attr as *const RulesetAttr,
            std::mem::size_of::<RulesetAttr>(),
            0u32,
        )
    };
    if fd < 0 {
        return Err(std::io::Error::last_os_error());
    }
    let fd = fd as libc::c_int;
    let result = unsafe { libc::syscall(libc::SYS_landlock_restrict_self, fd, 0u32) };
    let error = std::io::Error::last_os_error();
    unsafe { libc::close(fd) };
    if result != 0 {
        return Err(error);
    }
    Ok(())
}

/// The abstract socket names in `/proc/net/unix`, each with its leading `@`.
pub fn abstract_names(proc_net_unix: &str) -> Vec<String> {
    proc_net_unix
        .lines()
        .skip(1)
        .filter_map(|line| line.split_whitespace().nth(7))
        .filter(|path| path.starts_with('@'))
        .map(str::to_owned)
        .collect()
}

/// The host's abstract socket names (empty when `/proc/net/unix` can't be read).
#[cfg(target_os = "linux")]
pub fn host_abstract_names() -> Vec<String> {
    std::fs::read_to_string("/proc/net/unix")
        .map(|text| abstract_names(&text))
        .unwrap_or_default()
}

/// Whether the session bus is on an abstract socket: by its address when known, otherwise (inside Flatpak, where the
/// address is Flatpak's own proxy) by `dbus-daemon`'s usual abstract names, `@/tmp/dbus-...`.
pub fn session_bus_is_abstract(address: Option<&str>, abstract_names: &[String]) -> bool {
    let named = abstract_names.iter().any(|name| name.starts_with("@/tmp/dbus-"));
    match address {
        Some(address) if address.contains("abstract=") => true,
        // dbus-daemon picks an abstract socket for a tmpdir address on Linux, unless it's a newer one.
        Some(address) if address.contains("tmpdir=") => named,
        // Flatpak's own proxy: what's behind it can't be told from here.
        Some(address) if address.starts_with("unix:path=/run/flatpak/") => named,
        Some(_) => false,
        None => named,
    }
}

/// A local X display (`:0`, `:0.0`, `unix:0`): its number and what follows it (the screen).
pub fn parse_local_display(display: &str) -> Option<(u32, &str)> {
    let rest = display.strip_prefix("unix:").or_else(|| display.strip_prefix(':'))?;
    let end = rest.find('.').unwrap_or(rest.len());
    let number = rest[..end].parse().ok()?;
    Some((number, &rest[end..]))
}

/// A display number for the game with neither an abstract X socket on the host (which the game couldn't reach,
/// making X fail rather than fall back) nor the host's own number.
pub fn free_display(host_display: u32, abstract_names: &[String]) -> Option<u32> {
    // Picked at random from a wide range: a game could claim (bind) a run of numbers to make another instance's start
    // fail, but not tens of thousands of them.
    (0..256)
        .map(|_| rand::random_range(1000..60000u32))
        .find(|number| {
            *number != host_display && !abstract_names.iter().any(|name| name == &format!("@/tmp/.X11-unix/X{number}"))
        })
}

/// The host's abstract sockets a game could reach without Landlock's scoping, besides X's own (which the game is
/// given anyway): input methods (ibus), other buses, desktop services. Any of them can be a way out of the sandbox.
pub fn reachable_without_landlock(abstract_names: &[String]) -> Vec<&str> {
    abstract_names
        .iter()
        .map(String::as_str)
        .filter(|name| !name.starts_with("@/tmp/.X11-unix/X"))
        .collect()
}

/// Why the sandbox won't start on a kernel without Landlock's abstract socket scoping, or None when nothing could be
/// reached that way.
pub fn refusal_without_landlock(abstract_names: &[String]) -> Option<String> {
    let reachable = reachable_without_landlock(abstract_names);
    if reachable.is_empty() {
        return None;
    }
    let shown: Vec<&str> = reachable.iter().take(3).copied().collect();
    Some(format!(
        "this computer has abstract Unix sockets a sandboxed game could reach ({}{}), and keeping it out of them needs          Linux 6.12 or newer (Landlock's abstract socket scoping)",
        shown.join(", "),
        if reachable.len() > shown.len() { ", …" } else { "" }
    ))
}

const FAMILY_LOCAL: u16 = 256;
const FAMILY_WILD: u16 = 0xFFFF;

/// An X authority file's entries for this computer's display `from`, renumbered to `to` (as Flatpak does). Entries
/// for other computers or displays are left out.
pub fn rewrite_xauthority(data: &[u8], hostname: &[u8], from: u32, to: u32) -> Vec<u8> {
    fn field<'a>(data: &'a [u8], at: &mut usize) -> Option<&'a [u8]> {
        let length = u16::from_be_bytes(data.get(*at..*at + 2)?.try_into().ok()?) as usize;
        let value = data.get(*at + 2..*at + 2 + length)?;
        *at += 2 + length;
        Some(value)
    }
    fn write_field(out: &mut Vec<u8>, value: &[u8]) {
        out.extend((value.len() as u16).to_be_bytes());
        out.extend(value);
    }

    let from = from.to_string();
    let to = to.to_string();
    let mut out = Vec::new();
    let mut at = 0;
    while at + 2 <= data.len() {
        let family = u16::from_be_bytes([data[at], data[at + 1]]);
        at += 2;
        let (Some(address), Some(number), Some(name), Some(cookie)) =
            (field(data, &mut at), field(data, &mut at), field(data, &mut at), field(data, &mut at))
        else {
            break;
        };
        let this_computer = family == FAMILY_WILD || (family == FAMILY_LOCAL && address == hostname);
        if !this_computer || !(number.is_empty() || number == from.as_bytes()) {
            continue;
        }
        out.extend(family.to_be_bytes());
        write_field(&mut out, address);
        write_field(&mut out, if number.is_empty() { b"" } else { to.as_bytes() });
        write_field(&mut out, name);
        write_field(&mut out, cookie);
    }
    out
}

#[cfg(test)]
mod modal_tests {
    use super::*;

    fn entry(family: u16, address: &[u8], number: &[u8], cookie: &[u8]) -> Vec<u8> {
        let mut out = family.to_be_bytes().to_vec();
        for value in [address, number, b"MIT-MAGIC-COOKIE-1".as_slice(), cookie] {
            out.extend((value.len() as u16).to_be_bytes());
            out.extend(value);
        }
        out
    }

    #[test]
    fn xauthority_keeps_this_display_renumbered() {
        let mut file = entry(FAMILY_LOCAL, b"box", b"0", b"mine");
        file.extend(entry(FAMILY_LOCAL, b"box", b"1", b"other display"));
        file.extend(entry(FAMILY_LOCAL, b"elsewhere", b"0", b"other computer"));
        file.extend(entry(FAMILY_WILD, b"", b"0", b"wild"));
        file.extend([0, 1, 0]); // a cut-off entry at the end is ignored
        let rewritten = rewrite_xauthority(&file, b"box", 0, 99);
        let mut expected = entry(FAMILY_LOCAL, b"box", b"99", b"mine");
        expected.extend(entry(FAMILY_WILD, b"", b"99", b"wild"));
        assert_eq!(rewritten, expected);
    }

    #[test]
    fn abstract_sockets_are_read_from_proc() {
        let proc = "Num       RefCount Protocol Flags    Type St Inode Path\n\
            0000000000000000: 00000002 00000000 00010000 0001 01 21111 @/tmp/.X11-unix/X0\n\
            0000000000000000: 00000002 00000000 00010000 0001 01 21112 /tmp/.X11-unix/X0\n\
            0000000000000000: 00000002 00000000 00010000 0001 01 21113 @/tmp/dbus-AbCdEf1234\n\
            0000000000000000: 00000003 00000000 00000000 0001 03 21114\n";
        let names = abstract_names(proc);
        assert_eq!(names, vec!["@/tmp/.X11-unix/X0".to_owned(), "@/tmp/dbus-AbCdEf1234".to_owned()]);
        // A number no one has, picked at random, never the host's.
        for _ in 0..100 {
            let number = free_display(1500, &names).unwrap();
            assert!((1000..60000).contains(&number) && number != 1500);
        }
        // Claiming a run of numbers doesn't stop it.
        let taken: Vec<String> = (99..1000).chain(1000..1100).map(|n| format!("@/tmp/.X11-unix/X{n}")).collect();
        let number = free_display(0, &taken).unwrap();
        assert!(!taken.contains(&format!("@/tmp/.X11-unix/X{number}")));
        // Without Landlock: only X's own sockets are fine.
        assert!(refusal_without_landlock(&names).is_some());
        assert!(refusal_without_landlock(&["@/tmp/.X11-unix/X0".to_owned()]).is_none());
    }

    #[test]
    fn the_session_bus_address_decides() {
        let ibus_only = vec!["@/home/me/.cache/ibus/dbus-Xyz".to_owned()];
        let dbus_launch = vec!["@/tmp/dbus-AbCdEf1234".to_owned()];
        assert!(session_bus_is_abstract(Some("unix:abstract=/tmp/dbus-AbCdEf1234,guid=1"), &[]));
        assert!(!session_bus_is_abstract(Some("unix:path=/run/user/1000/bus"), &dbus_launch));
        assert!(session_bus_is_abstract(Some("unix:tmpdir=/tmp"), &dbus_launch));
        assert!(!session_bus_is_abstract(Some("unix:tmpdir=/tmp"), &ibus_only));
        // Inside Flatpak the address is Flatpak's proxy: the names decide.
        assert!(session_bus_is_abstract(Some("unix:path=/run/flatpak/bus"), &dbus_launch));
        assert!(!session_bus_is_abstract(None, &ibus_only));
    }

    #[test]
    fn local_displays_are_parsed() {
        assert_eq!(parse_local_display(":0"), Some((0, "")));
        assert_eq!(parse_local_display(":12.1"), Some((12, ".1")));
        assert_eq!(parse_local_display("unix:3"), Some((3, "")));
        assert_eq!(parse_local_display("localhost:10.0"), None);
        assert_eq!(parse_local_display("/tmp/.X11-unix/X0"), None);
    }
}
