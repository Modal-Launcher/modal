using System.IO.Compression;
using System.Text.Json;
using Modal.Core.Instances;
using Modal.Core.Loaders;
using Modal.Core.Net;

namespace Modal.Core.Mods;

/// <summary>One project's part in a change between two versions of a modpack.</summary>
/// <param name="Folder">Where it goes ("mods", "resourcepacks", "shaderpacks"…).</param>
/// <param name="FromFile">Its file in the version installed (null: added).</param>
/// <param name="ToFile">Its file in the new version (null: removed).</param>
public sealed record ModpackFileChange(string Name, string? IconUrl, string Folder, string? FromFile, string? ToFile);

/// <summary>What changes from one version of a modpack to another.</summary>
public sealed record ModpackChanges(
    string FromVersion,
    string ToVersion,
    string FromGame,
    string ToGame,
    LoaderType FromLoader,
    string? FromLoaderVersion,
    LoaderType ToLoader,
    string? ToLoaderVersion,
    IReadOnlyList<ModpackFileChange> Updated,
    IReadOnlyList<ModpackFileChange> Added,
    IReadOnlyList<ModpackFileChange> Removed)
{
    public bool GameChanges => FromGame != ToGame;
    public bool LoaderChanges => FromLoader != ToLoader || FromLoaderVersion != ToLoaderVersion;
    public bool IsEmpty => Updated.Count == 0 && Added.Count == 0 && Removed.Count == 0 && !GameChanges && !LoaderChanges;
}

/// <summary>
/// Isolated modpacks: an instance made from a modpack can move to another version of it, and only the pack's own files
/// change. What the player added (mods, resource packs, worlds, their options) stays as it is. The pack's files are
/// remembered at install (<see cref="OwnedFilesName"/>); for packs installed before that, the installed version's own
/// list stands in.
/// </summary>
public sealed partial class ModpackInstaller
{
    /// <summary>The list of the pack's own files, in the instance's folder (beside instance.json).</summary>
    public const string OwnedFilesName = "modpack-files.json";

    /// <summary>The pack's files that are the player's to keep, even when the pack ships its own (their settings, servers).</summary>
    private static readonly HashSet<string> PlayersOwn = new(StringComparer.OrdinalIgnoreCase)
    {
        "options.txt", "optionsof.txt", "optionsshaders.txt", "servers.dat", "servers.dat_old", "usercache.json",
    };

    /// <summary>Prepares a version of an instance's pack (downloads and reads it), on its own platform.</summary>
    public Task<ModpackPlan> PrepareVersionAsync(ModSource source, string projectId, string title, string versionId, CancellationToken ct)
        => source == ModSource.CurseForge
            ? PrepareCurseForgeAsync(projectId, title, versionId, null, ct)
            : PrepareAsync(projectId, title, versionId, null, ct);

    /// <summary>Remembers which files are the pack's (after installing or updating it).</summary>
    public static void SaveOwnedFiles(Instance instance, ModpackPlan plan) => WriteOwnedFiles(instance, plan.Files.Select(f => f.Path));

    private static void WriteOwnedFiles(Instance instance, IEnumerable<string> paths)
    {
        try
        {
            File.WriteAllText(Path.Combine(instance.Directory, OwnedFilesName),
                JsonSerializer.Serialize(paths.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p, StringComparer.Ordinal).ToList()));
        }
        catch (IOException)
        {
            // the installed version's list stands in next time
        }
    }

    internal static HashSet<string> ReadOwnedFiles(Instance instance)
    {
        try
        {
            var path = Path.Combine(instance.Directory, OwnedFilesName);
            if (File.Exists(path) && JsonSerializer.Deserialize<List<string>>(File.ReadAllText(path)) is { } list)
                return new HashSet<string>(list, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            // as if there were none
        }
        return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>A file's project, the same in both versions: its project id, or (no id known) where it goes and its name.</summary>
    private static string KeyOf(ModpackFile file)
    {
        if (file.ProjectId is { } id) return "cf:" + id;
        if (ModrinthCdn().Match(file.Url) is { Success: true } m) return "mr:" + m.Groups[1].Value;
        return "path:" + file.Path.ToLowerInvariant();
    }

    private static string FolderOf(string path) => path.Contains('/') ? path[..path.IndexOf('/')] : "";

    /// <summary>What moving from <paramref name="from"/> to <paramref name="to"/> changes, project by project.</summary>
    public async Task<ModpackChanges> CompareAsync(ModpackPlan from, ModpackPlan to, CancellationToken ct)
    {
        var before = from.Files.GroupBy(KeyOf).ToDictionary(g => g.Key, g => g.First());
        var after = to.Files.GroupBy(KeyOf).ToDictionary(g => g.Key, g => g.First());

        // Names and icons: CurseForge packs carry them; Modrinth's come from the projects, asked for together.
        var names = new Dictionary<string, (string Title, string? Icon)>();
        var modrinthIds = before.Keys.Concat(after.Keys).Where(k => k.StartsWith("mr:", StringComparison.Ordinal)).Select(k => k[3..]).Distinct().ToList();
        try
        {
            foreach (var chunk in modrinthIds.Chunk(100))
                foreach (var hit in await _modrinth.GetProjectsAsync(chunk, ct))
                    names["mr:" + hit.ProjectId] = (hit.Title, hit.IconUrl);
        }
        catch (ModPlatformException)
        {
            // file names stand in
        }

        ModpackFileChange Change(string key, ModpackFile? old, ModpackFile? now)
        {
            var file = now ?? old!;
            var (name, icon) = names.TryGetValue(key, out var n) ? n
                : (file.Title ?? Path.GetFileNameWithoutExtension(file.Path), file.IconUrl);
            return new ModpackFileChange(name, icon, FolderOf(file.Path),
                old is null ? null : Path.GetFileName(old.Path), now is null ? null : Path.GetFileName(now.Path));
        }

        var updated = after.Where(a => before.TryGetValue(a.Key, out var b) && !SameFile(b, a.Value))
            .Select(a => Change(a.Key, before[a.Key], a.Value));
        var added = after.Where(a => !before.ContainsKey(a.Key)).Select(a => Change(a.Key, null, a.Value));
        var removed = before.Where(b => !after.ContainsKey(b.Key)).Select(b => Change(b.Key, b.Value, null));
        static List<ModpackFileChange> Sorted(IEnumerable<ModpackFileChange> list) =>
            list.OrderBy(c => c.Folder != "mods").ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

        return new ModpackChanges(from.VersionName, to.VersionName, from.GameVersion, to.GameVersion, from.Loader, from.LoaderVersion,
            to.Loader, to.LoaderVersion, Sorted(updated), Sorted(added), Sorted(removed));
    }

    private static bool SameFile(ModpackFile a, ModpackFile b) =>
        a.Sha1 is { Length: > 0 } x && b.Sha1 is { Length: > 0 } y
            ? string.Equals(x, y, StringComparison.OrdinalIgnoreCase)
            : string.Equals(a.Path, b.Path, StringComparison.OrdinalIgnoreCase) && a.Url == b.Url;

    /// <summary>
    /// Moves an instance from one version of its pack to another, touching only the pack's own files: the old version's
    /// files the new one doesn't have go (and an older copy of a project the new version ships, so there aren't two),
    /// the new ones come, the pack's configs are put back as it ships them (but never the player's options, servers or
    /// worlds), and the instance takes the new version's Minecraft and loader. Mods the player turned off stay off.
    /// All or nothing: it doesn't start while a game holds the files, the new files are downloaded to one side first,
    /// and if anything fails while they swap, the instance is put back as it was.
    /// Doesn't save the instance's config: the caller does (it also holds the version now installed).
    /// </summary>
    public async Task UpdateAsync(ModpackPlan? installed, ModpackPlan target, Instance instance,
        IProgress<(string Stage, double? Fraction)>? progress, CancellationToken ct)
    {
        var root = Path.GetFullPath(instance.GameDirectory);
        var staging = Path.Combine(instance.Directory, ".pack-update");
        var journal = Path.Combine(staging, UndoLogName);
        try
        {
            progress?.Report(("Comparing versions", 0.02));
            await RequireCleanAsync(target, ct);
            // An update that was stopped half way (Modal closed, the PC turned off) is put back first: its files wait in
            // the staging folder, and only its undo list says where they belong.
            if (!RecoverInterruptedUpdate(instance)) throw new ModPlatformException(FilesInUse);
            DeleteFolder(staging);
            var keep = new HashSet<string>(target.Files.Select(f => f.Path), StringComparer.OrdinalIgnoreCase);
            keep.UnionWith(OverrideMods(target));
            var owned = ReadOwnedFiles(instance);
            if (installed is not null)
            {
                owned.UnionWith(installed.Files.Select(f => f.Path)); // (unknown: only what was remembered goes)
                owned.UnionWith(OverrideMods(installed));
            }

            // What goes: the old version's files the new one doesn't keep, then a project the new version ships that's
            // here under another file name (the player updated it, it came with an older version some other way, or an
            // update that never finished left it), so the game doesn't load it twice.
            var leaving = new HashSet<string>(owned.Where(p => !keep.Contains(p) && IsInside(Path.GetFullPath(Path.Combine(root, p)), root)),
                StringComparer.OrdinalIgnoreCase);
            var shipped = target.Files.Select(KeyOf).ToHashSet();
            foreach (var (file, record) in ModInstaller.LoadIndex(instance))
                if (shipped.Contains((record.Source == ModSource.CurseForge ? "cf:" : "mr:") + record.ProjectId) && !keep.Contains("mods/" + file))
                    leaving.Add("mods/" + file);
            var shippedNames = keep.Where(p => FolderOf(p) == "mods" && p.Count(c => c == '/') == 1).Select(KeyName).Where(n => n.Length >= 3).ToHashSet();
            // Matched only by the start of their name: checked against the mod ids once the new files are here.
            var byName = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (Directory.Exists(instance.ModsDirectory))
            {
                foreach (var jar in Directory.GetFiles(instance.ModsDirectory))
                {
                    var name = Path.GetFileName(jar);
                    if (name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)) name = name[..^9];
                    if (!keep.Contains("mods/" + name) && shippedNames.Contains(KeyName(name)) && leaving.Add("mods/" + name)) byName.Add("mods/" + name);
                }
            }
            var disabledBefore = leaving.Where(p => File.Exists(Path.Combine(root, p) + ".disabled"))
                .Select(p => FolderOf(p) + "/" + KeyName(p)).ToHashSet(StringComparer.OrdinalIgnoreCase);

            // What comes (those already here, unchanged, aren't downloaded again).
            var incoming = new List<(ModpackFile File, string Final, string Staged)>();
            foreach (var f in target.Files)
            {
                var final = Path.GetFullPath(Path.Combine(root, f.Path));
                if (!IsInside(final, root)) continue;
                if (File.Exists(final + ".disabled")) continue; // turned off by the player: it stays off (and as it is)
                if (File.Exists(final) && f.Sha1 is { Length: > 0 } sha && string.Equals(Util.Hashing.Sha1File(final), sha, StringComparison.OrdinalIgnoreCase)) continue;
                incoming.Add((f, final, Path.GetFullPath(Path.Combine(staging, "new", f.Path))));
            }

            // A game still running (Modal may not know of it: one started before Modal was last restarted) holds the
            // files open, and Windows won't let them go. Nothing has changed yet: better to say so and stop here.
            var touched = leaving.SelectMany(p => new[] { Path.Combine(root, p), Path.Combine(root, p) + ".disabled" })
                .Concat(incoming.Select(i => i.Final))
                .Concat(PackOverrides(target.Archive, root, target.OverrideFolders)).ToList();
            RequireFree(touched);

            var total = incoming.Count;
            await Downloader.DownloadAsync(incoming.Select(i => new DownloadItem(i.File.Url, i.Staged, i.File.Sha1, i.File.Size > 0 ? i.File.Size : null)),
                new Progress<DownloadProgress>(p => progress?.Report((
                    $"Downloading {target.Title} {target.VersionName}", total == 0 ? 0.9 : 0.05 + 0.85 * p.Fraction))), ct, parallelism: 8);
            RequireFree(touched); // (the game may have been started during the download)
            ct.ThrowIfCancellationRequested();

            // A jar matched only by its name goes only when it's the same mod as one the new version ships (the same mod
            // id): "create-extras-1.0.jar" the player added isn't Create, whatever its name starts with.
            if (byName.Count > 0)
            {
                var ids = ShippedModIds(target, incoming.Select(i => (i.Final, i.Staged)), root, staging);
                foreach (var path in byName)
                {
                    var full = Path.Combine(root, path);
                    var id = InstalledModsService.ModIdOf(File.Exists(full) ? full : full + ".disabled");
                    if (id is not null && !ids.Contains(id)) leaving.Remove(path);
                }
            }

            progress?.Report(("Updating the pack's files", 0.91));
            try
            {
                // Everything that goes waits to one side until the end, so it can all come back. Each step is written
                // down before it's taken (the undo list), so even a crash or a power cut half way can be put back.
                var aside = Path.Combine(staging, "old");
                Directory.CreateDirectory(aside);
                // Never through a link the game made in its folder (it could lead to any file of the player's).
                var modalRoot = Path.GetDirectoryName(Path.GetDirectoryName(instance.Directory));
                void MoveAside(string full)
                {
                    if (!File.Exists(full)) return;
                    Util.SafeFiles.EnsureNoLink(root, full, modalRoot);
                    var saved = Path.Combine(aside, Guid.NewGuid().ToString("N"));
                    Note(journal, "move", saved, full);
                    File.Move(full, saved);
                }
                void Placing(string full) => Note(journal, "placed", full);
                void KeepCopy(string full)
                {
                    var saved = Path.Combine(aside, Guid.NewGuid().ToString("N"));
                    if (File.Exists(full) && !Util.SafeFiles.IsLink(full))
                    {
                        File.Copy(full, saved);
                        Note(journal, "copy", saved, full); // (after the copy: a half copy is never put back)
                    }
                    else
                    {
                        Placing(full);
                    }
                }

                // The list first: if Modal is closed half way, the next update still knows all of these are the pack's.
                KeepCopy(Path.Combine(instance.Directory, OwnedFilesName));
                KeepCopy(instance.ModIndexPath);
                WriteOwnedFiles(instance, owned.Concat(leaving).Concat(keep));

                foreach (var path in leaving)
                {
                    MoveAside(Path.Combine(root, path));
                    MoveAside(Path.Combine(root, path) + ".disabled");
                }
                foreach (var (file, final, staged) in incoming)
                {
                    // A mod turned off before the update stays off in its new version.
                    var place = disabledBefore.Contains(FolderOf(file.Path) + "/" + KeyName(file.Path)) ? final + ".disabled" : final;
                    MoveAside(place);
                    Util.SafeFiles.EnsureNoLink(root, Path.GetDirectoryName(place)!, modalRoot);
                    Directory.CreateDirectory(Path.GetDirectoryName(place)!);
                    Placing(place);
                    File.Move(staged, place);
                }

                progress?.Report(("Updating the pack's settings", 0.93));
                ExtractPackOverrides(target.Archive, root, target.OverrideFolders, replacing: full =>
                {
                    MoveAside(full);
                    Placing(full);
                });

                progress?.Report(("Finishing up", 0.97));
                await ModInstaller.UpdateIndexAsync(instance, idx =>
                {
                    foreach (var gone in idx.Keys.Where(k => !File.Exists(Path.Combine(instance.ModsDirectory, k))
                                                              && !File.Exists(Path.Combine(instance.ModsDirectory, k + ".disabled"))).ToList())
                        idx.Remove(gone);
                }, CancellationToken.None);
                await RecordModsAsync(target, instance, CancellationToken.None);
                WriteOwnedFiles(instance, keep);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new ModPlatformException(FilesInUse, ex);
            }

            instance.Config.GameVersion = target.GameVersion;
            instance.Config.Loader = target.Loader;
            instance.Config.LoaderVersion = target.LoaderVersion;
            instance.Config.InstalledVersionId = null; // the new loader is set up at the next Play
            instance.Config.ModpackVersionId = target.VersionId;
            // Done: the undo list goes first, then what was set aside (nothing is put back from here on).
            if (File.Exists(journal)) File.Delete(journal);
            progress?.Report(("Ready", 1));
        }
        catch
        {
            // Back as it was, newest change first. What can't be put back yet (a file held open) stays in the staging
            // folder with its undo list, and goes back before the next update.
            RecoverInterruptedUpdate(instance);
            throw;
        }
        finally
        {
            if (!File.Exists(journal)) DeleteFolder(staging);
            if (installed is not null) TryDelete(installed.Archive);
            TryDelete(target.Archive);
        }
    }

    /// <summary>The undo list of an update under way, in its staging folder.</summary>
    internal const string UndoLogName = "undo.log";

    /// <summary>
    /// Writes one step of the undo list to disk before the step is taken. Paths are kept relative to the instance's
    /// folder, so the list still holds if the instance is renamed or moved before it's read back.
    /// </summary>
    internal static void Note(string journal, params string[] parts)
    {
        var instanceFolder = Path.GetDirectoryName(Path.GetDirectoryName(journal)!)!;
        for (var i = 1; i < parts.Length; i++) parts[i] = Path.GetRelativePath(instanceFolder, parts[i]);
        Directory.CreateDirectory(Path.GetDirectoryName(journal)!);
        using var stream = new FileStream(journal, FileMode.Append, FileAccess.Write, FileShare.Read);
        stream.Write(System.Text.Encoding.UTF8.GetBytes(string.Join('\t', parts) + "\n"));
        stream.Flush(flushToDisk: true);
    }

    /// <summary>
    /// Puts back a modpack update, or a change of many mods (<see cref="ModMatch"/>), that didn't finish (Modal closed or
    /// crashed, the PC lost power, or a step failed): the files it set aside return to their places and the ones it
    /// brought in go, newest first. Returns false when some couldn't be put back yet (held open by a game); they stay set
    /// aside and are tried again next time. Safe to call any time: with nothing unfinished it does nothing.
    /// </summary>
    public static bool RecoverInterruptedUpdate(Instance instance)
    {
        var whole = PutBack(instance, Path.Combine(instance.Directory, ".pack-update"));
        if (!Directory.Exists(instance.Directory)) return whole;
        foreach (var staging in Directory.GetDirectories(instance.Directory, ModMatch.StagingPrefix + "*").Where(f => !Util.SafeFiles.IsLink(f)))
            whole &= PutBack(instance, staging);
        return whole;
    }

    /// <summary>What the undo list in one staging folder says (<see cref="RecoverInterruptedUpdate"/>).</summary>
    internal static bool PutBack(Instance instance, string staging)
    {
        var journal = Path.Combine(staging, UndoLogName);
        if (!File.Exists(journal)) return true;
        string[] lines;
        try
        {
            lines = File.ReadAllLines(journal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        // The list is Modal's, but it's read back from disk: only places inside the instance, and only files set aside
        // in its own staging folder.
        var root = Path.GetFullPath(instance.Directory);
        var left = new List<string>();
        // Places a step couldn't be undone at yet: the steps before it there wait too, or an old file would find the new
        // one still in its place.
        var waiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = lines.Length - 1; i >= 0; i--)
        {
            var parts = lines[i].Split('\t');
            for (var p = 1; p < parts.Length; p++) parts[p] = Path.GetFullPath(Path.Combine(root, parts[p]));
            if (parts.Skip(1).Any(waiting.Contains))
            {
                left.Insert(0, lines[i]);
                waiting.UnionWith(parts.Skip(1));
                continue;
            }
            try
            {
                switch (parts)
                {
                    case ["placed", var full] when IsInside(full, root):
                        if (File.Exists(full)) File.Delete(full);
                        break;
                    case ["move" or "copy", var saved, var full] when IsInside(full, root) && IsInside(saved, staging):
                        if (!File.Exists(saved)) break; // never set aside: it's still in its place
                        if (parts[0] == "copy" || !File.Exists(full))
                        {
                            File.Move(saved, full, overwrite: true);
                        }
                        else
                        {
                            // Both there: the move stopped half way (a copy to another drive), so the file in its place
                            // is whole. The other is kept beside it rather than lost.
                            File.Move(saved, full + ".modal-kept", overwrite: true);
                        }
                        break;
                    case ["renamed", var now, var before] when IsInside(now, root) && IsInside(before, root):
                        if (File.Exists(now) && !File.Exists(before)) File.Move(now, before);
                        break;
                    // The last line cut off by a power cut: its step was never taken (each is written down first).
                    case var _ when i == lines.Length - 1:
                        break;
                    default:
                        // A step this can't read: what it set aside stays where it is rather than being thrown away.
                        left.Insert(0, lines[i]);
                        break;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                left.Insert(0, lines[i]);
                waiting.UnionWith(parts.Skip(1));
            }
        }

        try
        {
            if (left.Count == 0)
            {
                File.Delete(journal);
                DeleteFolder(staging);
            }
            else
            {
                File.WriteAllLines(journal, left);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        return left.Count == 0;
    }

    /// <summary>
    /// The mod ids of the jars a version of the pack ships into mods: the downloaded ones (from where they wait or already
    /// are) and those it carries in its overrides.
    /// </summary>
    private static HashSet<string> ShippedModIds(ModpackPlan target, IEnumerable<(string Final, string Staged)> incoming, string root, string staging)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var staged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (final, wait) in incoming) staged[final] = wait;
        foreach (var f in target.Files.Where(f => FolderOf(f.Path) == "mods" && f.Path.Count(c => c == '/') == 1))
        {
            var final = Path.GetFullPath(Path.Combine(root, f.Path));
            var path = staged.TryGetValue(final, out var s) ? s : File.Exists(final) ? final : final + ".disabled";
            if (InstalledModsService.ModIdOf(path) is { } id) ids.Add(id);
        }
        if (!File.Exists(target.Archive)) return ids;
        var look = Path.Combine(staging, "ids");
        Directory.CreateDirectory(look);
        using var zip = ZipFile.OpenRead(target.Archive);
        foreach (var prefix in target.OverrideFolders ?? new[] { "overrides/", "client-overrides/" })
        {
            foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith(prefix + "mods/", StringComparison.Ordinal)
                                                         && e.FullName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)))
            {
                var copy = Path.Combine(look, Guid.NewGuid().ToString("N") + ".jar");
                entry.ExtractToFile(copy);
                if (InstalledModsService.ModIdOf(copy) is { } id) ids.Add(id);
                File.Delete(copy);
            }
        }
        return ids;
    }

    private const string FilesInUse = "The pack's files are in use, most likely by Minecraft. Close the game and try again. Nothing was changed.";

    private static void RequireFree(IEnumerable<string> paths)
    {
        if (paths.Any(Util.FileLock.IsInUse)) throw new ModPlatformException(FilesInUse);
    }

    private static void DeleteFolder(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* harmless; the next update tries again */ }
    }

    /// <summary>Mods a version of the pack carries inside it (its overrides) rather than downloading them.</summary>
    private static IEnumerable<string> OverrideMods(ModpackPlan plan)
    {
        var mods = new List<string>();
        if (!File.Exists(plan.Archive)) return mods;
        using var zip = ZipFile.OpenRead(plan.Archive);
        foreach (var prefix in plan.OverrideFolders ?? new[] { "overrides/", "client-overrides/" })
            foreach (var entry in zip.Entries)
                if (entry.FullName.StartsWith(prefix + "mods/", StringComparison.Ordinal) && !entry.FullName.EndsWith('/') && IsSafeRelativePath(entry.FullName[prefix.Length..]))
                    mods.Add(entry.FullName[prefix.Length..]);
        return mods;
    }

    /// <summary>A file's name without its version ("sodium-fabric-0.5.8.jar" → "sodium-fabric"), to match its next version.</summary>
    private static string KeyName(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase) ? path[..^9] : path);
        var cut = name.IndexOfAny("0123456789".ToCharArray());
        return (cut > 0 ? name[..cut] : name).TrimEnd('-', '_', '.', '+', ' ').ToLowerInvariant();
    }

    /// <summary>Where the pack's overrides go, as at install, except the player's own files (options, servers) and worlds already there.</summary>
    private static IEnumerable<string> PackOverrides(string archive, string root, IReadOnlyList<string>? folders)
    {
        var targets = new List<string>();
        ForEachOverride(archive, root, folders, (_, target) => targets.Add(target));
        return targets;
    }

    /// <summary>The pack's overrides, put in place. <paramref name="replacing"/> hears of each file just before it's written.</summary>
    private static void ExtractPackOverrides(string archive, string root, IReadOnlyList<string>? folders, Action<string> replacing)
    {
        ForEachOverride(archive, root, folders, (entry, target) =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            replacing(target);
            // A new file renamed into place: never written through a link the game left in its folder (and never into
            // a folder it linked elsewhere, which throws and so undoes the update).
            using var from = entry.Open();
            Util.SafeFiles.Write(root, target, to => from.CopyTo(to));
        });
    }

    private static void ForEachOverride(string archive, string root, IReadOnlyList<string>? folders, Action<ZipArchiveEntry, string> file)
    {
        using var zip = ZipFile.OpenRead(archive);
        // A world the player has is theirs whole: not even a chunk they never made is added from the pack's copy of it.
        var saves = Path.Combine(root, "saves");
        var worlds = Directory.Exists(saves)
            ? Directory.GetDirectories(saves).Where(d => File.Exists(Path.Combine(d, "level.dat")) || File.Exists(Path.Combine(d, "level.dat_old")))
                .Select(d => Path.GetFileName(d)).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>();
        foreach (var prefix in folders ?? new[] { "overrides/", "client-overrides/" })
        {
            foreach (var entry in zip.Entries)
            {
                if (!entry.FullName.StartsWith(prefix, StringComparison.Ordinal) || entry.FullName.Length == prefix.Length) continue;
                var relative = entry.FullName[prefix.Length..];
                if (!IsSafeRelativePath(relative)) continue;
                var target = Path.GetFullPath(Path.Combine(root, relative));
                if (!IsInside(target, root) || entry.FullName.EndsWith('/')) continue;
                var top = relative.Replace('\\', '/');
                if (PlayersOwn.Contains(top) || top.StartsWith("saves/", StringComparison.OrdinalIgnoreCase) && (File.Exists(target) || worlds.Contains(top.Split('/')[1]))) continue;
                file(entry, target);
            }
        }
    }
}
