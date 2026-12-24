using System.Diagnostics;
using Modal.Core.Util;

namespace Modal.Core.Instances;

/// <summary>What instances can share (Settings › Sync), each from its own source.</summary>
public enum SyncItem
{
    Worlds,
    GameSettings,
    Servers,
    CommandHistory,
    CreativeHotbars,
    ResourcePacks,
    ShaderPacks,
}

/// <summary>Where one synced item comes from: an instance's own, or (folders only) a pool every instance shares.</summary>
public sealed record SyncTarget(Instance? Source, string? Pool)
{
    public string Describe => Source?.Config.Name ?? "every instance";
}

/// <summary>
/// Keeps Minecraft's own things the same across instances, each item on its own: an item can come from one instance (its
/// source), or, for folders, from a pool all instances add to (worlds made in one show up in every other).
/// <list type="bullet">
/// <item>Folders (worlds, resource packs, shader packs) are shared outright: the instance's folder becomes a link to the
///   source's, or to the pool (a junction on Windows, a symbolic link elsewhere). What the instance had in it first is
///   moved into the shared folder, so nothing is lost; a name both have gets the instance's name added.</item>
/// <item>Files (options.txt, servers.dat, command_history.txt, hotbar.nbt) are copied: the source's into the instance just
///   before it starts, and the instance's back to the source when it closes, if the game changed it.</item>
/// </list>
/// Nothing happens while the game runs: <see cref="Prepare"/> before a start, <see cref="Collect"/> after the game closes.
/// </summary>
public static class InstanceSync
{
    private static readonly Dictionary<SyncItem, string> Folders = new()
    {
        [SyncItem.Worlds] = "saves",
        [SyncItem.ResourcePacks] = "resourcepacks",
        [SyncItem.ShaderPacks] = "shaderpacks",
    };

    private static readonly Dictionary<SyncItem, string> Files = new()
    {
        [SyncItem.GameSettings] = "options.txt",
        [SyncItem.Servers] = "servers.dat",
        [SyncItem.CommandHistory] = "command_history.txt",
        [SyncItem.CreativeHotbars] = "hotbar.nbt",
    };

    public static bool IsFolder(SyncItem item) => Folders.ContainsKey(item);

    /// <summary>The folder an item uses in the game's folder (worlds: "saves"), also the name of its shared pool.</summary>
    public static string FolderOf(SyncItem item) => Folders[item];

    private static bool IsSourceOf(SyncTarget target, Instance instance) =>
        target.Source is not null && SamePath(target.Source.Directory, instance.Directory);

    /// <summary>
    /// <paramref name="instance"/>'s shared folders put right: linked to their item's source folder or pool, or (no longer
    /// synced) a link Modal made taken away again. Safe whenever the instance isn't running. Lines for its log.
    /// </summary>
    /// <param name="modalRoots">Where Modal's links may point (the instances and the shared pools): only those are undone.</param>
    public static List<string> PrepareFolders(Instance instance, IReadOnlyDictionary<SyncItem, SyncTarget> targets, IReadOnlyList<string> modalRoots)
    {
        var log = new List<string>();
        foreach (var (item, folder) in Folders)
        {
            var path = Path.Combine(instance.GameDirectory, folder);
            try
            {
                if (targets.TryGetValue(item, out var target))
                {
                    if (IsSourceOf(target, instance)) continue; // it holds them
                    var shared = target.Pool ?? Path.Combine(target.Source!.GameDirectory, folder);
                    if (Link(path, shared, instance.Config.Name, log, modalRoots)) log.Add($"Shares {Describe(item)} with {target.Describe}");
                }
                else if (Unlink(path, modalRoots))
                {
                    log.Add($"Stopped sharing {Describe(item)} (they stay where they were shared from)");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log.Add($"Couldn't sync {Describe(item)}: {ex.Message}");
            }
        }
        return log;
    }

    /// <summary>
    /// Just before <paramref name="instance"/> starts: its folders put right (<see cref="PrepareFolders"/>), and each synced
    /// file copied in from its source. Returns lines for the instance's log.
    /// </summary>
    public static List<string> Prepare(Instance instance, IReadOnlyDictionary<SyncItem, SyncTarget> targets, IReadOnlyList<string> modalRoots)
    {
        try
        {
            InstanceVersions.Repair(instance); // a switch cut short: its worlds and settings back before the game looks for them
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // tried again at the next start
        }
        var log = PrepareFolders(instance, targets, modalRoots);
        var state = LoadState(instance);
        foreach (var (item, file) in Files)
        {
            if (!targets.TryGetValue(item, out var target) || target.Source is not { } source || IsSourceOf(target, instance))
            {
                Forget(state, file); // what the game changes from here on is the instance's own
                continue;
            }
            try
            {
                var mine = Path.Combine(instance.GameDirectory, file);
                var theirs = Path.Combine(source.GameDirectory, file);
                var recorded = Recorded(state, file, source);
                // Changed by the game after the last copy, and never brought back (Modal was closed while it ran):
                // newer than the source's, so it goes back first instead of being overwritten.
                if (File.Exists(mine) && recorded != 0 && Stamp(mine) > recorded && (!File.Exists(theirs) || Stamp(mine) > Stamp(theirs)))
                {
                    CopyOver(mine, theirs);
                    log.Add($"Brought {Describe(item)} back to {source.Config.Name}");
                }
                else if (File.Exists(theirs))
                {
                    // The first time (or with the record lost), the instance's own file (its server list, its key
                    // binds) is kept beside it before the source's takes its place: it was never copied anywhere
                    if (recorded == 0 && File.Exists(mine) && !SameFile(mine, theirs))
                        KeepOwn(mine);
                    CopyOver(theirs, mine);
                }
                else if (File.Exists(mine))
                {
                    CopyOver(mine, theirs); // the source has none yet: this instance's start it off
                }
                // (With no file on either side, one the game makes now goes to the source)
                Record(state, file, source, File.Exists(mine) ? Stamp(mine) : 1);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log.Add($"Couldn't sync {Describe(item)}: {ex.Message}");
            }
        }
        SaveState(instance, state);
        return log;
    }

    /// <summary>
    /// After <paramref name="instance"/> closes: files the game changed go back to each one's source. Only those that came
    /// from it at the start (<see cref="Prepare"/>): with sync turned on or another source chosen while the game ran,
    /// the instance's own file was never the new source's, and mustn't take its place.
    /// </summary>
    public static List<string> Collect(Instance instance, IReadOnlyDictionary<SyncItem, SyncTarget> targets)
    {
        var log = new List<string>();
        var state = LoadState(instance);
        foreach (var (item, file) in Files)
        {
            if (!targets.TryGetValue(item, out var target) || target.Source is not { } source || IsSourceOf(target, instance)) continue;
            try
            {
                var mine = Path.Combine(instance.GameDirectory, file);
                var recorded = Recorded(state, file, source);
                if (recorded == 0 || !File.Exists(mine) || Stamp(mine) <= recorded) continue;
                CopyOver(mine, Path.Combine(source.GameDirectory, file));
                Record(state, file, source, Stamp(mine));
                log.Add($"Saved {Describe(item)} to {source.Config.Name}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log.Add($"Couldn't save {Describe(item)} to {source.Config.Name}: {ex.Message}");
            }
        }
        SaveState(instance, state);
        return log;
    }

    /// <summary>
    /// <paramref name="leaving"/> is about to be deleted while it's the source of <paramref name="items"/>: what it holds
    /// for them (its real folders, and its files) moves to <paramref name="heir"/>, the new source. Instances linked to
    /// the old one follow at their next start.
    /// </summary>
    public static void HandOver(Instance leaving, Instance heir, IEnumerable<SyncItem> items)
    {
        foreach (var item in items)
        {
            if (Folders.TryGetValue(item, out var folder))
            {
                var from = Path.Combine(leaving.GameDirectory, folder);
                if (!Directory.Exists(from) || IsLink(from)) continue;
                var to = Path.Combine(heir.GameDirectory, folder);
                Directory.CreateDirectory(heir.GameDirectory);
                if (!IsLink(to) && Directory.Exists(to))
                {
                    Merge(to, from, heir.Config.Name); // the heir's own first, so it keeps them too
                    Directory.Delete(to);
                }
                // The heir may be playing in it right now, through its link: moving it fails then, and the link has to
                // be there still. So it's moved beside the link first, which only goes once that worked.
                var beside = to + ".modal-moving";
                Directory.Move(from, beside);
                try
                {
                    if (IsLink(to)) DeleteLink(to);
                    Directory.Move(beside, to);
                }
                catch
                {
                    Directory.Move(beside, from);
                    throw;
                }
            }
            else if (Files.TryGetValue(item, out var file))
            {
                var from = Path.Combine(leaving.GameDirectory, file);
                var to = Path.Combine(heir.GameDirectory, file);
                if (!File.Exists(from)) continue;
                // The heir's own, when it never came from here
                if (File.Exists(to) && Recorded(LoadState(heir), file, leaving) == 0 && !SameFile(to, from)) KeepOwn(to);
                CopyOver(from, to);
            }
        }
    }

    /// <summary>
    /// The folders <paramref name="instance"/> shares with others right now, for the sandbox to let its game change: each
    /// item's pool or source folder, only when that's a real folder inside Modal (not a link a game left there). Read from
    /// the settings, never from the links in the game's folder, which the game can change.
    /// </summary>
    public static List<string> SharedFolders(Instance instance, IReadOnlyDictionary<SyncItem, SyncTarget> targets, IReadOnlyList<string> modalRoots)
    {
        var shared = new List<string>();
        foreach (var (item, folder) in Folders)
        {
            if (!targets.TryGetValue(item, out var target) || IsSourceOf(target, instance)) continue;
            var path = Path.GetFullPath(target.Pool ?? Path.Combine(target.Source!.GameDirectory, folder));
            if (!Directory.Exists(path) || TrustedSharedFolder(path, modalRoots) is not { } real) continue;
            shared.Add(real);
        }
        return shared;
    }

    /// <summary>
    /// <paramref name="target"/> (a source's folder or a pool) where it really is, when nothing on the way to it from
    /// Modal's folders is a link: then it's the folder Modal means, not one a game pointed somewhere else. Null otherwise.
    /// </summary>
    public static string? TrustedSharedFolder(string target, IReadOnlyList<string> modalRoots)
    {
        var full = Path.GetFullPath(target);
        var root = modalRoots.FirstOrDefault(r => Security.SafePaths.IsInside(full, r));
        if (root is null) return null;
        var real = Util.SafeFiles.RealPath(full);
        var realRoot = Util.SafeFiles.RealPath(root);
        if (real is null || realRoot is null) return null;
        var expected = Path.GetFullPath(Path.Combine(realRoot, Path.GetRelativePath(root, full)));
        return SamePath(real, expected) ? real : null;
    }

    /// <summary>Whether an instance's folder for <paramref name="item"/> is a link (shared with its source or the pool).</summary>
    public static bool IsShared(Instance instance, SyncItem item) =>
        Folders.TryGetValue(item, out var folder) && IsLink(Path.Combine(instance.GameDirectory, folder));

    public static string Describe(SyncItem item) => item switch
    {
        SyncItem.Worlds => "worlds",
        SyncItem.GameSettings => "game settings",
        SyncItem.Servers => "servers",
        SyncItem.CommandHistory => "command history",
        SyncItem.CreativeHotbars => "creative hotbars",
        SyncItem.ResourcePacks => "resource packs",
        SyncItem.ShaderPacks => "shader packs",
        _ => item.ToString(),
    };

    // ------------------------------------------------------------ folders

    /// <summary>
    /// Makes <paramref name="path"/> a link to the folder behind <paramref name="target"/> (followed to its end, so a
    /// source that is itself linked somewhere shares that). True when something changed.
    /// </summary>
    private static bool Link(string path, string target, string instanceName, List<string> log, IReadOnlyList<string> modalRoots)
    {
        Directory.CreateDirectory(target);
        // The source's folder is its game's to change: a link a mod left there (to the player's home, or into another
        // instance's own folder) mustn't become what every other instance shares, nor get their worlds moved into it. Only
        // the source's real folder, or the pool, with no link anywhere on the way, counts.
        if (TrustedSharedFolder(target, modalRoots) is not { } real)
        {
            if (IsLink(path) && SamePath(RealPath(path), RealPath(target)))
            {
                DeleteLink(path);
                Directory.CreateDirectory(path);
            }
            throw new IOException($"the folder it's shared from ({target}) is a link a game made, not Modal's own folder");
        }
        if (IsLink(path))
        {
            if (SamePath(RealPath(path), real)) return false;
            DeleteLink(path); // the link only; what it pointed at stays
        }
        else if (Directory.Exists(path))
        {
            if (SamePath(Path.GetFullPath(path), real)) return false; // this is the shared folder itself
            var moved = Merge(path, real, instanceName);
            if (moved > 0) log.Add($"Moved {moved} {(moved == 1 ? "item" : "items")} from {Path.GetFileName(path)} into the shared folder");
            Directory.Delete(path); // (empty now: something that appeared meanwhile isn't deleted with it)
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        CreateLink(path, real);
        return true;
    }

    /// <summary>
    /// Takes away a link Modal made (one into another instance's folder or a shared pool, inside one of
    /// <paramref name="modalRoots"/>) and leaves an empty folder. True when it did.
    /// </summary>
    private static bool Unlink(string path, IReadOnlyList<string> modalRoots)
    {
        if (!IsLink(path)) return false;
        var target = RealPath(path);
        if (!modalRoots.Any(root => Security.SafePaths.IsInside(target, root)) && Directory.Exists(target)) return false; // the player's own link
        DeleteLink(path);
        Directory.CreateDirectory(path);
        return true;
    }

    /// <summary>Moves what's in <paramref name="from"/> into <paramref name="into"/>; a name both have gets " (name)" added (or is dropped if it's the same file). How many moved.</summary>
    private static int Merge(string from, string into, string name)
    {
        var moved = 0;
        foreach (var entry in new DirectoryInfo(from).EnumerateFileSystemInfos().ToList())
        {
            var to = Path.Combine(into, entry.Name);
            if (entry is FileInfo file)
            {
                if (File.Exists(to) && new FileInfo(to).Length == file.Length && Hashing.Sha1File(to) == Hashing.Sha1File(file.FullName))
                {
                    file.Delete(); // the very same pack: one copy is enough
                    continue;
                }
                file.MoveTo(Unique(to, name));
            }
            else
            {
                ((DirectoryInfo)entry).MoveTo(Unique(to, name));
            }
            moved++;
        }
        return moved;
    }

    private static string Unique(string path, string name)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path)!;
        var stem = Directory.Exists(path) ? Path.GetFileName(path) : Path.GetFileNameWithoutExtension(path);
        var ext = Directory.Exists(path) ? "" : Path.GetExtension(path);
        var safe = string.Concat(name.Where(c => !Path.GetInvalidFileNameChars().Contains(c))).Trim();
        for (var i = 1; ; i++)
        {
            var candidate = Path.Combine(dir, $"{stem} ({safe}{(i > 1 ? " " + i : "")}){ext}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
    }

    /// <summary>
    /// Takes away every folder link under <paramref name="root"/> (the links only: what they point at stays), without
    /// following them. Before deleting a folder: Windows refuses to delete a junction as part of a whole folder.
    /// </summary>
    public static void RemoveLinks(string root)
    {
        if (!Directory.Exists(root)) return;
        foreach (var dir in Directory.EnumerateDirectories(root))
        {
            if (IsLink(dir)) DeleteLink(dir);
            else RemoveLinks(dir);
        }
    }

    /// <summary>Deletes a folder link itself (never what's in the folder it points at).</summary>
    private static void DeleteLink(string path)
    {
        var info = new DirectoryInfo(path);
        info.Attributes &= ~(FileAttributes.ReadOnly | FileAttributes.System | FileAttributes.Hidden);
        info.Delete(recursive: false);
    }

    /// <summary>A link (junction or symbolic link), also one whose folder is gone.</summary>
    public static bool IsLink(string path) => new DirectoryInfo(path).LinkTarget is not null;

    /// <summary>Where a folder really is: links followed to the end.</summary>
    private static string RealPath(string path)
    {
        var info = new DirectoryInfo(path);
        var target = info.LinkTarget is null ? null : info.ResolveLinkTarget(returnFinalTarget: true);
        var full = target?.FullName ?? info.FullName;
        return Path.GetFullPath(full.StartsWith(@"\\?\", StringComparison.Ordinal) ? full[4..] : full);
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>
    /// A folder link. On Windows a junction (mklink /J needs no administrator rights, unlike a symbolic link); the paths
    /// go to cmd through the environment, so no name can break out of its quotes.
    /// </summary>
    internal static void CreateLink(string path, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(path, target);
            return;
        }
        var psi = new ProcessStartInfo("cmd.exe")
        {
            Arguments = "/c mklink /J \"%MODAL_LINK%\" \"%MODAL_TARGET%\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.Environment["MODAL_LINK"] = path;
        psi.Environment["MODAL_TARGET"] = target;
        using var process = Process.Start(psi) ?? throw new IOException("Couldn't start cmd to link the folder.");
        var error = process.StandardError.ReadToEnd();
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0 || !IsLink(path))
            throw new IOException(string.IsNullOrWhiteSpace(error) ? "Windows didn't make the folder link." : error.Trim());
    }

    // ------------------------------------------------------------ files

    private static long Stamp(string file) => File.GetLastWriteTimeUtc(file).Ticks;

    /// <summary>
    /// Copies over a file through a temporary one, so a reader never sees half of it. Never from a link: the game can
    /// point one at a file of Modal's (Util.SafeFiles). One at <paramref name="to"/> is replaced, not written through.
    /// </summary>
    private static void CopyOver(string from, string to)
    {
        // Synced files sit at the top of a game folder: read only as a plain file there (not a link, nor a pipe that
        // would never end), written as a new file renamed into place.
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        Util.SafeFiles.CopyBetween(Path.GetDirectoryName(from)!, from, Path.GetDirectoryName(to)!, to);
    }

    private static bool SameFile(string a, string b) =>
        new FileInfo(a).Length == new FileInfo(b).Length && Hashing.Sha1File(a) == Hashing.Sha1File(b);

    /// <summary>A copy of <paramref name="file"/> as "name.before-sync" beside it (with a number when there's another one already).</summary>
    private static void KeepOwn(string file)
    {
        var copy = file + ".before-sync";
        for (var i = 2; File.Exists(copy); i++)
        {
            if (SameFile(file, copy)) return;
            copy = $"{file}.before-sync-{i}";
        }
        File.Copy(file, copy);
    }

    // A record is the time of the file as it was last copied, and beside it the source it was copied from or to
    // ("servers.dat from Main": 1, a number too, so an earlier Modal still reads the list). One of another source says
    // nothing about this one's file; an earlier Modal's, without a source, counts as this one's.

    private static string FromKey(string file, Instance source) => $"{file} from {source.Id}";

    /// <summary>When <paramref name="file"/> was last copied from or to <paramref name="source"/>, or 0 for never.</summary>
    private static long Recorded(Dictionary<string, long> state, string file, Instance source) =>
        state.ContainsKey(FromKey(file, source)) || !state.Keys.Any(k => k.StartsWith(file + " from ", StringComparison.Ordinal)) ? state.GetValueOrDefault(file) : 0;

    private static void Record(Dictionary<string, long> state, string file, Instance source, long stamp)
    {
        Forget(state, file);
        state[file] = stamp;
        state[FromKey(file, source)] = 1;
    }

    private static void Forget(Dictionary<string, long> state, string file)
    {
        foreach (var key in state.Keys.Where(k => k == file || k.StartsWith(file + " from ", StringComparison.Ordinal)).ToList()) state.Remove(key);
    }

    /// <summary>When each synced file was last copied, per instance (beside its instance.json, not in the game's folder).</summary>
    private static Dictionary<string, long> LoadState(Instance instance)
    {
        try
        {
            var path = StatePath(instance);
            return File.Exists(path) ? ModalJson.Deserialize<Dictionary<string, long>>(File.ReadAllText(path)) ?? new() : new();
        }
        catch
        {
            return new();
        }
    }

    private static void SaveState(Instance instance, Dictionary<string, long> state)
    {
        try
        {
            ModalJson.WriteFile(StatePath(instance), state);
        }
        catch (IOException)
        {
            // only a record: next time the source's copy simply wins
        }
    }

    private static string StatePath(Instance instance) => Path.Combine(instance.Directory, "sync.json");
}
