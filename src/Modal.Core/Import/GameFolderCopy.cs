using System.Collections.Concurrent;
using System.IO.Enumeration;
using System.Runtime.ExceptionServices;
using Modal.Core.Security;
using Modal.Core.Util;

namespace Modal.Core.Import;

/// <summary>What there is to copy of a game folder, and what stays behind.</summary>
/// <param name="Bytes">The files' own sizes.</param>
/// <param name="OnDisk">The room they take: a disk hands it out in blocks, which counts with many small files.</param>
/// <param name="LeftOut">Its links and sign-ins, as parts of a sentence ("the linked folder saves", "2 files with sign-ins").</param>
public sealed record GameFolderSize(long Bytes, long OnDisk, int Files, IReadOnlyList<string> LeftOut);

/// <summary>
/// Copies another launcher's game folder, which only gets read. Everything in it could be written by a mod, so links aren't
/// followed (one could lead to any file of the player's) and only plain files are opened. What the game makes again by
/// itself stays behind, and so does anything named like a launcher's sign-ins. One file at a time goes through a small
/// buffer, however big it is.
/// </summary>
internal sealed class GameFolderCopy
{
    /// <summary>Logs, reports, caches and unpacked natives: straight in the game folder, made again when they're needed.</summary>
    private static readonly string[] MadeAgain =
    {
        "logs", "crash-reports", "debug", ".fabric", ".quilt", ".cache", ".mixin.out", "server-resource-packs", "downloads", "bin", "natives",
    };

    /// <summary>
    /// How the names start of what a launcher signs in with, or a mod that can switch accounts (Essential, Meteor, In-Game
    /// Account Switcher). Modal signs in by itself, and these are for nobody else to have.
    /// </summary>
    private static readonly string[] SignIns =
    {
        "accounts.json", "launcher_accounts", "launcher_msa_credentials", "microsoft_accounts.json", "accounts.nbt", "_IAS_ACCOUNTS",
    };

    /// <summary>
    /// More than one file at once, as most of the time goes to opening small ones. Big ones take turns: a hard disk would
    /// be going back and forth between them.
    /// </summary>
    private const int AtOnce = 4;
    private const long Big = 4 * 1024 * 1024;
    private const int Buffer = 256 * 1024;
    private const int Block = 4096;

    private readonly string _from, _to;
    private readonly object _bigOne = new();

    public GameFolderCopy(string from, string to)
    {
        _from = Full(from);
        _to = Full(to);
    }

    /// <summary>Makes a file of the copy that's going to be a given length (a test has it fail the way a full disk does).</summary>
    internal Func<string, long, Stream> Create { get; init; } = (path, length) => new FileStream(path, new FileStreamOptions
    {
        // New, so never one that's there already
        Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, BufferSize = 0, PreallocationSize = length,
    });

    private static string Full(string folder) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));

    // ------------------------------------------------------------ what's in it

    private readonly record struct Found(string Relative, bool IsFolder, bool IsLink, bool IsSignIn, long Length, DateTime Written)
    {
        /// <summary>It's only named, never opened or followed.</summary>
        public bool StaysBehind => IsLink || IsSignIn;
    }

    /// <summary>What's in a game folder (or in one folder of it) that isn't made again, each folder before what's in it.</summary>
    private static IEnumerable<Found> Walk(string root, string under = "") => new FileSystemEnumerable<Found>(Path.Combine(root, under),
        (ref FileSystemEntry e) =>
        {
            var folder = e.IsDirectory;
            var found = new Found(Path.Join(e.Directory[root.Length..].TrimStart(Path.DirectorySeparatorChar), e.FileName), folder,
                SafeFiles.IsLinkEntry(ref e), IsSignIn(e.FileName), 0, default);
            return folder || found.StaysBehind ? found : found with { Length = e.Length, Written = e.LastWriteTimeUtc.UtcDateTime };
        },
        // A folder that can't be read fails it: a copy with a part missing isn't one
        new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false })
    {
        ShouldIncludePredicate = (ref FileSystemEntry e) => IsWorthTaking(root, ref e),
        ShouldRecursePredicate = (ref FileSystemEntry e) => IsWorthTaking(root, ref e) && !SafeFiles.IsLinkEntry(ref e) && !IsSignIn(e.FileName),
    };

    private static bool IsSignIn(ReadOnlySpan<char> name)
    {
        foreach (var start in SignIns)
            if (name.StartsWith(start, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static bool IsWorthTaking(string root, ref FileSystemEntry e)
    {
        var name = e.FileName;
        var parent = e.Directory[root.Length..].TrimStart(Path.DirectorySeparatorChar);
        if (e.IsDirectory)
        {
            // Prism Launcher's own notes on the mods (or packs) of a folder
            if (name.SequenceEqual(".index") && !parent.IsEmpty && !parent.Contains(Path.DirectorySeparatorChar)) return false;
            if (!parent.IsEmpty) return true;
            foreach (var folder in MadeAgain)
                if (name.Equals(folder, SafePaths.PathComparison)) return false;
            return true;
        }
        // The game's mark on a world it has open, written each time
        if (name.SequenceEqual("session.lock")) return false;
        // (The picture is Prism Launcher's, for the game's window; the other is what installers of mods look for the usual launcher by)
        return !parent.IsEmpty || !IsReport(name) && !name.SequenceEqual("icon.png") && !name.StartsWith("launcher_profiles.json", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A log, or what Java leaves when it crashes.</summary>
    private static bool IsReport(ReadOnlySpan<char> name) =>
        name.EndsWith(".log", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".log.gz", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".hprof", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".mdmp", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("hs_err_pid", StringComparison.Ordinal) || name.StartsWith("replay_pid", StringComparison.Ordinal);

    /// <summary>Counts what there is to copy.</summary>
    public static GameFolderSize Measure(string folder, CancellationToken ct = default)
    {
        long bytes = 0, onDisk = 0;
        int files = 0, links = 0, linkedFolders = 0, signIns = 0;
        Found link = default, signIn = default;
        foreach (var found in Walk(Full(folder)))
        {
            ct.ThrowIfCancellationRequested();
            if (found.IsLink)
            {
                if (links++ == 0) link = found;
                if (found.IsFolder) linkedFolders++;
            }
            else if (found.IsSignIn)
            {
                if (signIns++ == 0) signIn = found;
            }
            if (found.StaysBehind) continue;
            onDisk += (found.Length / Block + 1) * Block;
            if (found.IsFolder) continue;
            files++;
            bytes += found.Length;
        }

        var leftOut = new List<string>();
        static string Shown(Found found) => PrismInstance.Clean(found.Relative.Replace('\\', '/'), 60);
        if (links == 1) leftOut.Add($"the linked {(link.IsFolder ? "folder" : "file")} {Shown(link)}");
        else if (links > 1) leftOut.Add($"{links} linked {(linkedFolders == links ? "folders" : linkedFolders == 0 ? "files" : "folders and files")}");
        if (signIns > 0) leftOut.Add(signIns == 1 ? $"the sign-ins in {Shown(signIn)}" : $"{signIns} files with sign-ins");
        return new GameFolderSize(bytes, onDisk, files, leftOut);
    }

    // ------------------------------------------------------------ copying it

    /// <summary>Copies it, telling how many bytes went over each time (from more than one thread).</summary>
    public void Run(Action<long> copied, CancellationToken ct)
    {
        // A copy of a folder into itself would never end, and a link can lead there under another name
        var (from, to) = (SafeFiles.RealPath(_from) ?? _from, SafeFiles.RealPath(_to) ?? _to);
        if (SafePaths.SameFile(from, to) || SafePaths.IsInside(from, to) || SafePaths.IsInside(to, from))
            throw new IOException($"{_from} and Modal's folder are inside each other.");
        Directory.CreateDirectory(_to);
        try
        {
            Parallel.ForEach(Partitioner.Create(Files(ct), EnumerablePartitionerOptions.NoBuffering),
                new ParallelOptions { MaxDegreeOfParallelism = AtOnce, CancellationToken = ct }, () => new byte[Buffer],
                (file, _, buffer) =>
                {
                    if (file.Length < Big) CopyFile(file.Relative, buffer, copied, ct);
                    else
                        lock (_bigOne) CopyFile(file.Relative, buffer, copied, ct);
                    return buffer;
                }, _ => { });
        }
        catch (AggregateException ex)
        {
            ct.ThrowIfCancellationRequested();
            ExceptionDispatchInfo.Capture(ex.Flatten().InnerExceptions[0]).Throw();
        }
        ct.ThrowIfCancellationRequested();
        if (WorldsChanged(ct)) throw new IOException("A world changed while it was being copied. Close the game, then try again.");
    }

    /// <summary>The files to copy. Their folders are made on the way, so each is there before what goes in it.</summary>
    private IEnumerable<Found> Files(CancellationToken ct)
    {
        foreach (var found in Walk(_from))
        {
            ct.ThrowIfCancellationRequested();
            if (found.StaysBehind) continue;
            if (found.IsFolder) Directory.CreateDirectory(Path.Combine(_to, found.Relative));
            else yield return found;
        }
    }

    private void CopyFile(string relative, byte[] buffer, Action<long> copied, CancellationToken ct)
    {
        using var from = Open(relative, ct);
        if (from is null) return;
        var written = File.GetLastWriteTimeUtc(from.SafeFileHandle);
        // As long as it is now: one that's being written to meanwhile has an end this way
        var left = from.Length;
        using var to = Create(Path.Combine(_to, relative), left);
        while (left > 0)
        {
            ct.ThrowIfCancellationRequested();
            int read;
            try
            {
                read = from.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw Unreadable(relative, ex);
            }
            if (read == 0) throw Unreadable(relative); // it got shorter
            to.Write(buffer, 0, read);
            left -= read;
            copied(read);
        }
        if (to is not FileStream file) return;
        if (!OperatingSystem.IsWindows())
        {
            // A program some mod brought stays one
            const UnixFileMode all = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                                     | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
            File.SetUnixFileMode(file.SafeFileHandle, File.GetUnixFileMode(from.SafeFileHandle) & all | UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        File.SetLastWriteTimeUtc(file.SafeFileHandle, written);
    }

    /// <summary>A file to read, waiting a moment for one that's busy. Null when there's nothing to take: it's gone, or a link by now.</summary>
    private FileStream? Open(string relative, CancellationToken ct)
    {
        var path = Path.Combine(_from, relative);
        for (var attempt = 1;; attempt++)
        {
            if (SafeFiles.OpenRead(_from, path) is { } stream) return stream;
            // Something without a length that can't be opened is a pipe or the like, not a file with anything in it
            var now = new FileInfo(path);
            if (!now.Exists || now.Length == 0 || SafeFiles.PassesThroughLink(_from, path)) return null;
            if (attempt == 4) throw Unreadable(relative);
            ct.WaitHandle.WaitOne(100 * attempt);
            ct.ThrowIfCancellationRequested();
        }
    }

    private static IOException Unreadable(string relative, Exception? why = null) =>
        new($"{relative} couldn't be read. Close the game, then try again.", why);

    /// <summary>
    /// Whether a world is different from its copy by now. Its files belong together, so one that was played while it was
    /// copied could be broken in ways that only show later.
    /// </summary>
    private bool WorldsChanged(CancellationToken ct)
    {
        const string worlds = "saves";
        if (!Directory.Exists(Path.Combine(_from, worlds)) || SafeFiles.IsLink(Path.Combine(_from, worlds))) return false;
        foreach (var found in Walk(_from, worlds))
        {
            ct.ThrowIfCancellationRequested();
            if (found.IsFolder || found.StaysBehind || found.Length == 0) continue;
            var copy = new FileInfo(Path.Combine(_to, found.Relative));
            // (some disks keep times to two seconds)
            if (!copy.Exists || copy.Length != found.Length || (copy.LastWriteTimeUtc - found.Written).Duration() > TimeSpan.FromSeconds(3)) return true;
        }
        return false;
    }

    // ------------------------------------------------------------ is it being played

    /// <summary>
    /// The world in a game folder that a game has open now, or null. The game holds its session.lock (from Minecraft 1.16 on);
    /// where that can't be asked, <see cref="WorldsChanged"/> notices.
    /// </summary>
    public static string? OpenWorld(string folder)
    {
        var root = Full(folder);
        foreach (var world in SafeFiles.FoldersIn(Path.Combine(root, "saves"), recursive: false, ignoreInaccessible: true))
        {
            using var file = SafeFiles.OpenRead(root, Path.Combine(world, "session.lock"));
            if (file is null) continue;
            try
            {
                // Windows doesn't let what another program has locked be read; Linux has to be asked for a lock of one's own
                if (OperatingSystem.IsWindows()) file.ReadByte();
                else if (OperatingSystem.IsLinux())
                {
                    file.Lock(0, 0);
                    file.Unlock(0, 0);
                }
            }
            catch (IOException)
            {
                return Path.GetFileName(world);
            }
        }
        return null;
    }
}
