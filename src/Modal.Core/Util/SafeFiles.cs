using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Modal.Core.Util;

/// <summary>
/// Reading and writing what's in a game folder without following links the game made. The game (sandboxed or not)
/// can put a link anywhere in its folder, pointing at any file of the player's or of Modal's (its logins): copying,
/// exporting or reading through one would hand that file to the game or to whoever gets the copy, and writing through
/// one would change a file outside the game's reach. Modal makes no file links itself; its only folder links are
/// Sync's (<see cref="IsSyncLink"/>), which stay usable.
/// </summary>
/// <remarks>
/// A check before opening isn't enough on its own while the game runs: it can swap a file for a link in between. So
/// <see cref="OpenRead"/> also asks the system where the opened file really is, and <see cref="Write"/> writes a new
/// file of its own and then renames it into place (a rename replaces a link instead of writing through it).
/// </remarks>
public static class SafeFiles
{
    /// <summary>The game folders Sync links (to another instance's same folder or to the shared pool).</summary>
    private static readonly string[] SyncFolders = { "saves", "resourcepacks", "shaderpacks" };

    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>A symbolic link or junction (also one whose target is gone). When it can't be told, it counts as one.</summary>
    public static bool IsLink(string path)
    {
        try
        {
            return LinkTargetOf(path) is not null;
        }
        catch
        {
            return true;
        }
    }

    /// <summary>What a link points at, or null when <paramref name="path"/> isn't a link (or doesn't exist).</summary>
    private static string? LinkTargetOf(string path)
    {
        // Attributes don't follow a link, and are -1 when nothing is there.
        var attributes = new FileInfo(path).Attributes;
        if ((int)attributes == -1 || (attributes & FileAttributes.ReparsePoint) == 0) return null;
        return new FileInfo(path).LinkTarget ?? new DirectoryInfo(path).LinkTarget;
    }

    private static string StripDevicePrefix(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) return @"\\" + path[8..];
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\??\", StringComparison.Ordinal)) return path[4..];
        return path;
    }

    /// <summary>
    /// Where <paramref name="path"/> really is, with every link on the way followed (not only the last one); null when
    /// that can't be worked out (a loop, a broken link in the middle, no access).
    /// </summary>
    public static string? RealPath(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var root = Path.GetPathRoot(full) ?? "";
            var pending = new Stack<string>(Enumerable.Reverse(Split(full[root.Length..])));
            var current = root;
            var hops = 0;
            while (pending.Count > 0)
            {
                var part = pending.Pop();
                if (part == ".") continue;
                if (part == "..")
                {
                    current = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(current)) ?? current;
                    continue;
                }
                var next = Path.Combine(current, part);
                var target = LinkTargetOf(next);
                if (target is null)
                {
                    current = next;
                    continue;
                }
                if (++hops > 40) return null;
                target = StripDevicePrefix(target);
                var resolved = Path.GetFullPath(Path.IsPathRooted(target) ? target : Path.Combine(current, target));
                var resolvedRoot = Path.GetPathRoot(resolved) ?? "";
                foreach (var rest in Enumerable.Reverse(Split(resolved[resolvedRoot.Length..]))) pending.Push(rest);
                current = resolvedRoot;
            }
            return current;
        }
        catch
        {
            return null;
        }
    }

    private static string[] Split(string relative) =>
        relative.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);

    private static bool Inside(string path, string folder) => Security.SafePaths.IsInside(path, folder);

    /// <summary>
    /// A folder link of Sync's: a game folder Sync shares (worlds, resource packs, shader packs) linked, through
    /// however many links, to that same folder of another instance or to the shared pool under
    /// <paramref name="modalRoot"/> (Modal's data folder).
    /// </summary>
    public static bool IsSyncLink(string path, string modalRoot)
    {
        try
        {
            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
            if (!SyncFolders.Contains(name, StringComparer.Ordinal) || new DirectoryInfo(path).LinkTarget is null) return false;
            var target = RealPath(path);
            var root = RealPath(modalRoot);
            if (target is null || root is null) return false;
            if (string.Equals(target, Path.Combine(root, "shared", name), PathComparison)) return true;
            var instances = Path.Combine(root, "instances");
            if (!Inside(target, instances)) return false;
            var parts = Split(Path.GetRelativePath(instances, target));
            return parts.Length == 3 && parts[1] == "minecraft" && parts[2] == name;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Whether <paramref name="path"/>, or a folder on the way to it from <paramref name="root"/>, is a link (Sync's
    /// own folder links aside, when <paramref name="modalRoot"/> is given). A path outside the root counts as one.
    /// </summary>
    public static bool PassesThroughLink(string root, string path, string? modalRoot = null)
    {
        var from = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var relative = Path.GetRelativePath(from, Path.GetFullPath(path));
        if (relative == ".") return false;
        if (relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) || Path.IsPathRooted(relative)) return true;
        var current = from;
        foreach (var part in Split(relative))
        {
            current = Path.Combine(current, part);
            if (!IsLink(current)) continue;
            if (modalRoot is not null && IsSyncLink(current, modalRoot)) continue;
            return true;
        }
        return false;
    }

    /// <summary>Throws when <see cref="PassesThroughLink"/>: Modal won't write, move or delete through a game's link.</summary>
    public static void EnsureNoLink(string root, string path, string? modalRoot = null)
    {
        if (PassesThroughLink(root, path, modalRoot))
            throw new IOException($"{path} is reached through a link the game made, so Modal leaves it alone.");
    }

    /// <summary>
    /// Whether a file Modal opened really is where it may be: inside <paramref name="root"/>, or (with
    /// <paramref name="modalRoot"/>) in an instance's or Sync's shared folders, where Sync's links lead.
    /// </summary>
    private static bool AllowedPlace(string real, string root, string? modalRoot)
    {
        if (Places(root).Any(place => Inside(real, place))) return true;
        if (modalRoot is null) return false;
        return Places(modalRoot).Any(place =>
            Inside(real, Path.Combine(place, "instances")) || Inside(real, Path.Combine(place, "shared")));
    }

    /// <summary>
    /// Where a folder really is, the way <see cref="FinalPath"/> puts it: on Windows also as the system names it
    /// (a substituted drive or a junction above Modal's folder is named by where it leads).
    /// </summary>
    private static IEnumerable<string> Places(string folder)
    {
        if (RealPath(folder) is { } real) yield return real;
        if (OperatingSystem.IsWindows() && FolderFinalPath(folder) is { } final) yield return final;
    }

    /// <summary>
    /// Opens a file the game may have written, for reading: only a plain file (not a pipe or device, which could make
    /// Modal wait forever), reached without links (Sync's aside), and checked again once open. Null when it isn't one.
    /// </summary>
    public static FileStream? OpenRead(string root, string path, string? modalRoot = null)
    {
        if (PassesThroughLink(root, path, modalRoot)) return null;
        FileStream? stream = null;
        try
        {
            stream = OperatingSystem.IsWindows()
                ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)
                : OpenUnix(path);
            if (stream is null || !stream.CanSeek) throw new IOException("not a plain file");
            var real = FinalPath(stream.SafeFileHandle);
            if (real is not null && !AllowedPlace(real, root, modalRoot)) throw new IOException("moved behind a link");
            if (real is null && PassesThroughLink(root, path, modalRoot)) throw new IOException("moved behind a link");
            return stream;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            stream?.Dispose();
            return null;
        }
    }

    /// <summary>Whether <see cref="OpenRead"/> would open it: a plain file, not reached through a link.</summary>
    public static bool IsPlainFile(string root, string path, string? modalRoot = null)
    {
        using var stream = OpenRead(root, path, modalRoot);
        return stream is not null;
    }

    /// <summary>
    /// A game file's bytes, through <see cref="OpenRead"/>; at most <paramref name="maxBytes"/> (counted as read, not as
    /// the size the file claims), else <see cref="InvalidDataException"/>. Null when it can't be opened safely.
    /// </summary>
    public static byte[]? ReadAllBytes(string root, string path, long maxBytes, string? modalRoot = null)
    {
        using var stream = OpenRead(root, path, modalRoot);
        if (stream is null) return null;
        return ReadCapped(stream, maxBytes);
    }

    /// <summary>A game file's text (UTF-8), as <see cref="ReadAllBytes"/>.</summary>
    public static string? ReadAllText(string root, string path, long maxBytes, string? modalRoot = null) =>
        ReadAllBytes(root, path, maxBytes, modalRoot) is { } bytes ? Encoding.UTF8.GetString(bytes) : null;

    /// <summary>Everything in <paramref name="stream"/>, if it's no more than <paramref name="maxBytes"/>.</summary>
    public static byte[] ReadCapped(Stream stream, long maxBytes)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
        {
            if (buffer.Length + read > maxBytes) throw new InvalidDataException($"Larger than {maxBytes} bytes.");
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    /// <summary>
    /// Writes a file in a game folder: into a new file of its own next to it (never an existing one, so never through
    /// a link), checked to be where it should be, then renamed over <paramref name="path"/>, which replaces a link
    /// there rather than writing through it. Throws when the folder is reached through a link.
    /// </summary>
    public static void Write(string root, string path, Action<Stream> write, string? modalRoot = null)
    {
        var full = Path.GetFullPath(path);
        var folder = Path.GetDirectoryName(full)!;
        EnsureNoLink(root, folder, modalRoot);
        Directory.CreateDirectory(folder);
        var temp = Path.Combine(folder, $".{Path.GetFileName(full)}.{Guid.NewGuid():N}.modal-tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (FinalPath(stream.SafeFileHandle) is { } real && !AllowedPlace(real, root, modalRoot))
                    throw new IOException($"{folder} was moved behind a link, so Modal didn't write there.");
                write(stream);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, full, overwrite: true);
        }
        catch
        {
            try { File.Delete(temp); } catch { /* already gone */ }
            throw;
        }
    }

    public static void WriteAllBytes(string root, string path, byte[] bytes, string? modalRoot = null) =>
        Write(root, path, stream => stream.Write(bytes), modalRoot);

    public static void WriteAllText(string root, string path, string text, Encoding? encoding = null, string? modalRoot = null) =>
        WriteAllBytes(root, path, (encoding ?? new UTF8Encoding(false)).GetPreamble().Concat((encoding ?? new UTF8Encoding(false)).GetBytes(text)).ToArray(), modalRoot);

    public static void WriteAllLines(string root, string path, IEnumerable<string> lines, string? modalRoot = null) =>
        WriteAllText(root, path, string.Concat(lines.Select(line => line + Environment.NewLine)), null, modalRoot);

    /// <summary>Copies <paramref name="source"/> to <paramref name="target"/> in a game folder, as <see cref="Write"/>.</summary>
    public static void CopyInto(string root, string source, string target, string? modalRoot = null)
    {
        using var from = File.OpenRead(source);
        Write(root, target, to => from.CopyTo(to), modalRoot);
        File.SetLastWriteTimeUtc(target, File.GetLastWriteTimeUtc(source));
    }

    /// <summary>
    /// Copies a game file to another game folder: read as <see cref="OpenRead"/> (a link or a pipe is skipped, false),
    /// written as <see cref="Write"/>.
    /// </summary>
    public static bool CopyBetween(string fromRoot, string source, string toRoot, string target, string? modalRoot = null)
    {
        using var from = OpenRead(fromRoot, source, modalRoot);
        if (from is null) return false;
        var stamp = File.GetLastWriteTimeUtc(source);
        Write(toRoot, target, to => from.CopyTo(to), modalRoot);
        File.SetLastWriteTimeUtc(target, stamp);
        return true;
    }

    /// <summary>The files in a folder (and its subfolders), leaving out links and never going into a linked folder.</summary>
    /// <param name="ignoreInaccessible">Skip folders that can't be read instead of failing (for listings shown, not copies).</param>
    public static IEnumerable<string> FilesIn(string folder, bool recursive, bool ignoreInaccessible = false)
    {
        if (!Directory.Exists(folder)) return Array.Empty<string>();
        var options = new EnumerationOptions { RecurseSubdirectories = recursive, AttributesToSkip = 0, IgnoreInaccessible = ignoreInaccessible };
        return new FileSystemEnumerable<string>(folder, (ref FileSystemEntry e) => e.ToFullPath(), options)
        {
            ShouldIncludePredicate = (ref FileSystemEntry e) => !e.IsDirectory && !IsLinkEntry(ref e),
            ShouldRecursePredicate = (ref FileSystemEntry e) => !IsLinkEntry(ref e),
        };
    }

    /// <summary>The folders in a folder (and its subfolders), leaving out linked ones and what's inside them.</summary>
    public static IEnumerable<string> FoldersIn(string folder, bool recursive, bool ignoreInaccessible = false)
    {
        if (!Directory.Exists(folder)) return Array.Empty<string>();
        var options = new EnumerationOptions { RecurseSubdirectories = recursive, AttributesToSkip = 0, IgnoreInaccessible = ignoreInaccessible };
        return new FileSystemEnumerable<string>(folder, (ref FileSystemEntry e) => e.ToFullPath(), options)
        {
            ShouldIncludePredicate = (ref FileSystemEntry e) => e.IsDirectory && !IsLinkEntry(ref e),
            ShouldRecursePredicate = (ref FileSystemEntry e) => !IsLinkEntry(ref e),
        };
    }

    internal static bool IsLinkEntry(ref FileSystemEntry entry)
    {
        if ((entry.Attributes & FileAttributes.ReparsePoint) == 0) return false;
        try
        {
            return entry.ToFileSystemInfo().LinkTarget is not null;
        }
        catch
        {
            return true;
        }
    }

    // ------------------------------------------------------------ the system's side

    /// <summary>Where an open file really is, as the system tracks it; null where that can't be asked.</summary>
    private static string? FinalPath(SafeFileHandle handle)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var buffer = new StringBuilder(1024);
                var length = GetFinalPathNameByHandle(handle, buffer, buffer.Capacity, 0);
                if (length > buffer.Capacity)
                {
                    buffer = new StringBuilder((int)length + 1);
                    length = GetFinalPathNameByHandle(handle, buffer, buffer.Capacity, 0);
                }
                return length == 0 ? null : StripDevicePrefix(buffer.ToString(0, (int)length));
            }
            if (OperatingSystem.IsLinux())
                return new FileInfo($"/proc/self/fd/{handle.DangerousGetHandle()}").LinkTarget;
            return null;
        }
        catch
        {
            return null;
        }
    }

    private static string? FolderFinalPath(string folder)
    {
        try
        {
            // FILE_FLAG_BACKUP_SEMANTICS opens a folder; FILE_READ_ATTRIBUTES is all it needs.
            using var handle = CreateFile(folder, 0x80, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, FileMode.Open, 0x02000000, IntPtr.Zero);
            return handle.IsInvalid ? null : FinalPath(handle);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Opens without following a link at the end (O_NOFOLLOW) and without waiting on a pipe (O_NONBLOCK); null when the
    /// system refuses (a link, a socket, no access).
    /// </summary>
    private static FileStream? OpenUnix(string path)
    {
        int flags;
        if (OperatingSystem.IsMacOS()) flags = 0x4 | 0x100 | 0x1000000; // O_NONBLOCK | O_NOFOLLOW | O_CLOEXEC
        else if (RuntimeInformation.ProcessArchitecture is Architecture.Arm64 or Architecture.Arm)
            flags = 0x800 | 0x8000 | 0x80000;
        else flags = 0x800 | 0x20000 | 0x80000;
        var fd = open(path, flags);
        if (fd < 0) return null;
        var handle = new SafeFileHandle((IntPtr)fd, ownsHandle: true);
        try
        {
            return new FileStream(handle, FileAccess.Read);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    [DllImport("libc", SetLastError = true, CharSet = CharSet.Ansi)]
    private static extern int open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateFileW")]
    private static extern SafeFileHandle CreateFile(string name, uint access, FileShare share, IntPtr security, FileMode mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "GetFinalPathNameByHandleW")]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, int length, uint flags);
}
