using System.Text.Json;
using Modal.Core.Loaders;
using Modal.Core.Util;

namespace Modal.Core.Instances;

/// <summary>
/// One instance, several versions of it (the version picker beside Play): a modpack's versions, or the same mods on
/// another Minecraft version. The version in use lives where an instance's files always do (<c>minecraft/</c> and its
/// lists of what's installed); every other one waits in <c>versions/&lt;key&gt;/</c> with its own. Switching moves the two
/// (renames on the same drive, so it's instant), and each version keeps its own mods, packs, configs and worlds.
/// </summary>
public static partial class InstanceVersions
{
    /// <summary>The lists that belong with a version's files (beside instance.json).</summary>
    private static readonly string[] Lists = { "mods.json", "content.json", "modpack-files.json" };

    /// <summary>
    /// The record of a switch under way, beside instance.json: each move is written down before it's made, so a switch
    /// that stopped half way (Modal closed, the PC turned off, a move back that failed) is put back by <see cref="Repair"/>.
    /// </summary>
    private const string JournalName = "version-switch.json";

    private sealed class Journal
    {
        /// <summary>
        /// The key the version (or, with <see cref="LoaderMark"/>, the loader's mods) that was in use is kept under: once
        /// it's among the waiting ones, the switch finished.
        /// </summary>
        public string Kept { get; set; } = "";

        /// <summary>Each move as [from, to], from the instance's folder.</summary>
        public List<string[]> Moves { get; set; } = new();
    }

    /// <summary>The key of the version in use: its modpack version, or (no modpack) its Minecraft version.</summary>
    public static string ActiveKey(InstanceConfig config) =>
        config.ModpackVersionId is { Length: > 0 } pack ? "pack-" + pack : "mc-" + config.GameVersion;

    public static string KeyForPack(string versionId) => "pack-" + versionId;
    public static string KeyForGame(string gameVersion) => "mc-" + gameVersion;

    /// <summary>Whether the instance has (in use, or waiting) a version with this key.</summary>
    public static bool Has(Instance instance, string key) =>
        ActiveKey(instance.Config) == key || instance.Config.OtherVersions.Any(v => v.Key == key);

    /// <summary>Where a waiting version's files are.</summary>
    public static string Folder(Instance instance, string key) =>
        Path.Combine(instance.Directory, "versions", string.Concat(key.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)));

    /// <summary>
    /// A new version's own place, empty, as an instance of its own (its game folder and lists inside it), for installing
    /// into before it's added with <see cref="Add"/>. Anything left there by an earlier attempt goes.
    /// </summary>
    public static Instance Prepare(Instance instance, string key, string gameVersion, LoaderType loader, string? loaderVersion, string? modpackVersionId)
    {
        if (Has(instance, key)) throw new InvalidOperationException("That version is already one of this instance's.");
        var folder = Folder(instance, key);
        // Keys tell upper from lower case (Modrinth's ids do), folders on Windows don't: a folder another version
        // waits in is never emptied for this one
        if (Claimed(instance, folder, exceptKey: null))
            throw new InvalidOperationException("Another of this instance's versions keeps its files where this one would go.");
        if (Directory.Exists(folder))
        {
            // Worlds there were played (a switch that failed left them): kept beside it
            if (HasAny(Path.Combine(folder, "minecraft", "saves"))) Directory.Move(folder, folder + "~" + DateTime.UtcNow.ToString("yyyyMMddHHmmss"));
            else Directory.Delete(folder, recursive: true);
        }
        Directory.CreateDirectory(Path.Combine(folder, "minecraft"));
        var config = new InstanceConfig
        {
            Name = instance.Config.Name,
            GameVersion = gameVersion,
            Loader = loader,
            LoaderVersion = loaderVersion,
            ModpackProjectId = instance.Config.ModpackProjectId,
            ModpackSource = instance.Config.ModpackSource,
            ModpackVersionId = modpackVersionId,
        };
        return new Instance(folder, config);
    }

    /// <summary>A version prepared with <see cref="Prepare"/>, now among the instance's (not in use yet). Save after.</summary>
    public static void Add(Instance instance, Instance prepared, string key, string label)
    {
        instance.Config.OtherVersions.RemoveAll(v => v.Key == key);
        instance.Config.OtherVersions.Add(new InstanceVersion
        {
            Key = key,
            Label = label,
            GameVersion = prepared.Config.GameVersion,
            Loader = prepared.Config.Loader,
            LoaderVersion = prepared.Config.LoaderVersion,
            ModpackVersionId = prepared.Config.ModpackVersionId,
        });
    }

    /// <summary>A waiting version's place, given up (a version that failed to install). Not one in use.</summary>
    public static void Discard(Instance instance, string key)
    {
        instance.Config.OtherVersions.RemoveAll(v => v.Key == key);
        try
        {
            var folder = Folder(instance, key);
            if (Directory.Exists(folder) && !Claimed(instance, folder, exceptKey: key)) Directory.Delete(folder, recursive: true);
        }
        catch (IOException)
        {
            // in use: harmless where it is
        }
    }

    /// <summary>
    /// Puts the version with <paramref name="key"/> in use, and the one that was in its place among the waiting ones
    /// (called <paramref name="currentLabel"/>), then saves the config with <paramref name="save"/>.
    /// <para>
    /// What's in the game folder moves item by item, never the folder itself: another program (a picture viewer showing a
    /// screenshot, a File Explorer window) can hold the folder open, and Windows then won't move or delete it, but what's
    /// inside still moves. If anything fails, every move is undone and the config is as it was; what can't go back yet
    /// stays written down for <see cref="Repair"/>.
    /// </para>
    /// </summary>
    /// <exception cref="VersionFilesInUseException">A file or folder couldn't move: another program has it open.</exception>
    public static void Switch(Instance instance, string key, string currentLabel, Action<Instance> save)
    {
        Repair(instance);
        // (Its record is all that says where those files go: a new switch would write its own over it)
        if (File.Exists(JournalPath(instance)))
            throw new IOException("An earlier switch of this instance couldn't be undone yet, because one of its files is open in another program. Close it and try again.");
        FinishUpdate(instance);
        var config = instance.Config;
        var target = config.OtherVersions.FirstOrDefault(v => v.Key == key)
                     ?? throw new InvalidOperationException("That version isn't one of this instance's.");
        var targetFolder = Folder(instance, key);

        // The version in use, to its place among the waiting ones (a key of its own if one is already taken).
        var currentKey = ActiveKey(config);
        if (currentKey == key || config.OtherVersions.Any(v => v.Key == currentKey) || Directory.Exists(Folder(instance, currentKey)))
            currentKey += "~" + DateTime.UtcNow.ToString("yyyyMMddHHmmss");
        var currentFolder = Folder(instance, currentKey);

        var journal = new Journal { Kept = currentKey };
        var before = (config.GameVersion, config.Loader, config.LoaderVersion, config.InstalledVersionId, config.ModpackVersionId,
            config.VersionLabel, Others: config.OtherVersions.ToList());
        try
        {
            Directory.CreateDirectory(instance.GameDirectory);
            Directory.CreateDirectory(Path.Combine(currentFolder, "minecraft"));
            MoveContents(instance, journal, instance.GameDirectory, Path.Combine(currentFolder, "minecraft"));
            foreach (var list in Lists) MoveItem(instance, journal, Path.Combine(instance.Directory, list), Path.Combine(currentFolder, list));
            MoveContents(instance, journal, Path.Combine(targetFolder, "minecraft"), instance.GameDirectory);
            foreach (var list in Lists) MoveItem(instance, journal, Path.Combine(targetFolder, list), Path.Combine(instance.Directory, list));

            config.OtherVersions.Remove(target);
            config.OtherVersions.Add(new InstanceVersion
            {
                Key = currentKey,
                Label = currentLabel,
                GameVersion = config.GameVersion,
                Loader = config.Loader,
                LoaderVersion = config.LoaderVersion,
                InstalledVersionId = config.InstalledVersionId,
                ModpackVersionId = config.ModpackVersionId,
            });
            config.GameVersion = target.GameVersion;
            config.Loader = target.Loader;
            config.LoaderVersion = target.LoaderVersion;
            config.InstalledVersionId = target.InstalledVersionId;
            config.ModpackVersionId = target.ModpackVersionId;
            config.VersionLabel = target.Label;
            save(instance);
        }
        catch (Exception ex)
        {
            (config.GameVersion, config.Loader, config.LoaderVersion, config.InstalledVersionId, config.ModpackVersionId,
                config.VersionLabel, var others) = before;
            config.OtherVersions = others;
            var putBack = Undo(instance, journal);
            DeleteEmpty(currentFolder);
            if (ex is VersionFilesInUseException inUse) inUse.PutBack = putBack;
            throw;
        }
        TryDelete(JournalPath(instance));
        DeleteEmpty(targetFolder);
    }

    /// <summary>
    /// Puts right what a switch that didn't finish left: one stopped half way is undone (its record says how), and the
    /// files of the version in use that an older Modal left waiting under the version's own key (a failed switch whose
    /// moves back failed too) come back to the game folder. Empty places failed switches left behind go. Runs as
    /// instances are read, and before every switch.
    /// </summary>
    public static void Repair(Instance instance)
    {
        var journalPath = JournalPath(instance);
        if (File.Exists(journalPath))
        {
            Journal? journal = null;
            try
            {
                journal = ModalJson.Deserialize<Journal>(File.ReadAllText(journalPath));
            }
            catch (JsonException)
            {
                // damaged: as if there were none
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return; // held by another program: it still says where files go, so it waits for the next time
            }
            if (journal is null || Finished(instance, journal)) TryDelete(journalPath);
            else Undo(instance, journal);
        }

        var versions = Path.Combine(instance.Directory, "versions");
        if (!Directory.Exists(versions)) return;
        var waiting = instance.Config.OtherVersions.Select(v => Path.GetFileName(Folder(instance, v.Key))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var active = Path.GetFileName(Folder(instance, ActiveKey(instance.Config)));
        foreach (var folder in Directory.GetDirectories(versions))
        {
            var name = Path.GetFileName(folder);
            if (waiting.Contains(name)) continue;
            // (Only into a game folder that lost its content: never mixed into one that has mods or worlds of its own)
            if ((name.Equals(active, StringComparison.OrdinalIgnoreCase) || name.StartsWith(active + "~", StringComparison.OrdinalIgnoreCase))
                && !HasAny(Path.Combine(instance.GameDirectory, "mods")) && !HasAny(Path.Combine(instance.GameDirectory, "saves")))
            {
                Merge(Path.Combine(folder, "minecraft"), instance.GameDirectory);
                foreach (var list in Lists)
                {
                    var from = Path.Combine(folder, list);
                    var to = Path.Combine(instance.Directory, list);
                    if (File.Exists(from) && !File.Exists(to)) TryMove(from, to);
                }
            }
            DeleteEmpty(folder);
        }
    }

    /// <summary>
    /// A pack update (or a change of many mods) cut short is put back before the instance's files are moved, kept or
    /// replaced: its undo list names places in the game folder, and followed later it would put this version's files into
    /// another. Throws when it can't be yet.
    /// </summary>
    internal static void FinishUpdate(Instance instance)
    {
        if (!Mods.ModpackInstaller.RecoverInterruptedUpdate(instance))
            throw new IOException("A file of the instance is open in another program. Close it and try again.");
    }

    private static bool Finished(Instance instance, Journal journal) => journal.Kept.StartsWith(LoaderMark, StringComparison.Ordinal)
        ? instance.Config.KeptLoaders.Any(k => k.Key == journal.Kept[LoaderMark.Length..])
        : instance.Config.OtherVersions.Any(v => v.Key == journal.Kept);

    private static string JournalPath(Instance instance) => Path.Combine(instance.Directory, JournalName);

    /// <summary>Whether another version (waiting, or the one in use) has <paramref name="folder"/> as its place, whatever the case of its key.</summary>
    private static bool Claimed(Instance instance, string folder, string? exceptKey) =>
        instance.Config.OtherVersions.Select(v => v.Key).Append(ActiveKey(instance.Config))
            .Where(k => k != exceptKey)
            .Any(k => string.Equals(Path.GetFullPath(Folder(instance, k)), Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase));

    private static void MoveContents(Instance instance, Journal journal, string from, string to)
    {
        if (!Directory.Exists(from)) return;
        Directory.CreateDirectory(to);
        foreach (var entry in Directory.EnumerateFileSystemEntries(from).ToList())
            MoveItem(instance, journal, entry, Path.Combine(to, Path.GetFileName(entry)));
    }

    /// <summary>One file or folder (a folder link moves as the link), written down first.</summary>
    private static void MoveItem(Instance instance, Journal journal, string from, string to)
    {
        var folder = Directory.Exists(from);
        if (!folder && !File.Exists(from)) return;
        if (Exists(to)) throw new IOException($"{to} is in the way.");
        journal.Moves.Add(new[] { Path.GetRelativePath(instance.Directory, from), Path.GetRelativePath(instance.Directory, to) });
        ModalJson.WriteFile(JournalPath(instance), journal);
        try
        {
            if (folder) Directory.Move(from, to);
            else File.Move(from, to);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Named as the player knows it: from the game folder ("screenshots"), or the instance's for its lists
            var shown = from.StartsWith(instance.GameDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                ? Path.GetRelativePath(instance.GameDirectory, from)
                : Path.GetRelativePath(instance.Directory, from);
            throw new VersionFilesInUseException(shown.Replace('\\', '/'), ex);
        }
    }

    /// <summary>
    /// Where a switch moves things: inside the game folder, inside a version's (or a kept loader's) own folder, or one of
    /// the instance's lists (mods.json, …) at the top of the instance folder.
    /// </summary>
    private static bool IsSwitchPlace(Instance instance, string path) =>
        IsInside(path, instance.GameDirectory)
        || IsInside(path, Path.Combine(instance.Directory, "versions"))
        || IsInside(path, LoadersFolder(instance))
        || Lists.Any(list => string.Equals(path, Path.GetFullPath(Path.Combine(instance.Directory, list)), StringComparison.OrdinalIgnoreCase));

    /// <summary>Takes back the moves written down, newest first. Returns whether all of them went back.</summary>
    private static bool Undo(Instance instance, Journal journal)
    {
        var left = new List<string[]>();
        for (var i = journal.Moves.Count - 1; i >= 0; i--)
        {
            var from = Path.GetFullPath(Path.Combine(instance.Directory, journal.Moves[i][0]));
            var to = Path.GetFullPath(Path.Combine(instance.Directory, journal.Moves[i][1]));
            // Only the places a switch moves things between: anything else in a record wasn't written by Modal (a file a
            // game got into the instance folder could otherwise be moved over instance.json, say).
            if (!IsSwitchPlace(instance, from) || !IsSwitchPlace(instance, to)) continue;
            if (!Exists(to)) continue; // never made (or already back)
            if (left.Any(m => m[1].Equals(journal.Moves[i][0], StringComparison.OrdinalIgnoreCase)))
            {
                left.Insert(0, journal.Moves[i]); // the other version's is still in its place: that one goes back first
                continue;
            }
            if (Exists(from))
            {
                // Played since: the game made the folder (its worlds) again, and what was moved goes back into it. (A
                // waiting version's folder isn't made again by anything: that move was written down, but never made.)
                if (IsInside(from, instance.GameDirectory) && Directory.Exists(to) && Directory.Exists(from) && !IsLink(from) && !IsLink(to) && !Merge(to, from)) left.Insert(0, journal.Moves[i]);
                continue;
            }
            if (!TryMove(to, from)) left.Insert(0, journal.Moves[i]);
        }
        journal.Moves = left;
        if (left.Count == 0)
        {
            TryDelete(JournalPath(instance));
        }
        else
        {
            try { ModalJson.WriteFile(JournalPath(instance), journal); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* the old record still says more */ }
        }
        return left.Count == 0;
    }

    /// <summary>
    /// What's in <paramref name="from"/> into <paramref name="to"/>, where the same name isn't there already. False when
    /// something couldn't move (another program has it open). Two worlds of one name stay two: never one made of both.
    /// </summary>
    private static bool Merge(string from, string to)
    {
        if (!Directory.Exists(from) || IsLink(from)) return true;
        var all = true;
        Directory.CreateDirectory(to);
        foreach (var entry in Directory.EnumerateFileSystemEntries(from).ToList())
        {
            var there = Path.Combine(to, Path.GetFileName(entry));
            if (!Exists(there)) all &= TryMove(entry, there);
            else if (Directory.Exists(entry) && Directory.Exists(there) && !IsLink(there) && !File.Exists(Path.Combine(there, "level.dat"))) all &= Merge(entry, there);
        }
        return all;
    }

    private static bool TryMove(string from, string to)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            if (Directory.Exists(from)) Directory.Move(from, to);
            else File.Move(from, to);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Deletes the folder if there's no file in it (folders in it that are empty go too). Links are never followed.</summary>
    private static bool DeleteEmpty(string folder)
    {
        if (!Directory.Exists(folder)) return true;
        if (IsLink(folder)) return false;
        var empty = Directory.GetDirectories(folder).Select(DeleteEmpty).ToList().All(gone => gone) && !Directory.EnumerateFiles(folder).Any();
        if (!empty) return false;
        try
        {
            Directory.Delete(folder);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* harmless */ }
    }

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    private static bool HasAny(string folder) => Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any();

    private static bool IsLink(string folder) => new DirectoryInfo(folder).LinkTarget is not null;

    private static bool IsInside(string path, string folder) =>
        path.StartsWith(Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}

/// <summary>A switch between an instance's versions couldn't move one of its files: another program has it open.</summary>
public sealed class VersionFilesInUseException(string item, Exception inner)
    : IOException($"Another program is using {item}.", inner)
{
    /// <summary>The file or folder, from the game folder ("screenshots", "logs/latest.log").</summary>
    public string Item { get; } = item;

    /// <summary>False when some of what had moved couldn't go back yet (it's written down: the next switch or start puts it back).</summary>
    public bool PutBack { get; internal set; } = true;
}
