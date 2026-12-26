using System.IO.Compression;
using Modal.Core.Instances;
using Modal.Core.Net;
using Modal.Core.Security;
using Modal.Core.Util;

namespace Modal.Core.Mods;

/// <summary>What Modal remembers about a mod it installed (stored in the instance's mods.json).</summary>
public sealed class ModRecord
{
    public ContentType Type { get; set; } = ContentType.Mod;
    public ModSource Source { get; set; }
    public string ProjectId { get; set; } = "";
    public string VersionId { get; set; } = "";
    public string Title { get; set; } = "";
    public string? VersionName { get; set; }
    public string? IconUrl { get; set; }
    public string? WebUrl { get; set; }
    public DateTimeOffset InstalledAt { get; set; } = DateTimeOffset.Now;
}

/// <param name="MadeForOtherVersion">
/// True when no file targets the instance's Minecraft version and Modal fell back to the newest one
/// (packs and worlds usually still work, but it's worth telling the player).
/// </param>
/// <param name="InstalledPath">Where packs, shaders and worlds ended up (null for mods).</param>
public sealed record ModInstallResult(
    IReadOnlyList<ModRecord> Installed,
    IReadOnlyList<(string Title, string WebUrl)> NeedsManualDownload,
    bool MadeForOtherVersion = false,
    string? InstalledPath = null);

/// <summary>
/// Installs content into instances. Any number of installs can run at once, into the same instance too: the
/// downloads run side by side, the same file wanted by two installs (a shared dependency) is fetched once, and
/// each instance's install records are updated one install at a time so none get lost.
/// </summary>
public sealed class ModInstaller
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> IndexLocks =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Downloads running now, by target path, with how many installs wait for each.</summary>
    private static readonly Dictionary<string, SharedDownload> Downloads = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Who owns each destination name, so two projects can never sanitize to the same file.</summary>
    private static readonly object NameGate = new();
    private static readonly Dictionary<string, string> DestinationOwners = new(StringComparer.OrdinalIgnoreCase);

    private sealed class SharedDownload(CancellationTokenSource cancel, Task task)
    {
        public CancellationTokenSource Cancel { get; } = cancel;
        public Task Task { get; } = task;
        public int Waiting { get; set; }
    }

    private readonly IReadOnlyDictionary<ModSource, IModProvider> _providers;

    public ModInstaller(IEnumerable<IModProvider> providers)
    {
        _providers = providers.ToDictionary(p => p.Source);
    }

    private static SemaphoreSlim IndexLock(Instance instance)
        => IndexLocks.GetOrAdd(Path.GetFullPath(instance.Directory), _ => new SemaphoreSlim(1, 1));

    /// <summary>Changes the instance's mod records safely while other installs may be doing the same.</summary>
    public static async Task UpdateIndexAsync(Instance instance, Action<Dictionary<string, ModRecord>> change, CancellationToken ct = default)
    {
        var gate = IndexLock(instance);
        await gate.WaitAsync(ct);
        try
        {
            var index = ReadIndex(instance.ModIndexPath);
            change(index);
            SaveIndex(instance, index);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Like <see cref="UpdateIndexAsync"/>, for resource packs, shaders, data packs and worlds.</summary>
    public static async Task UpdateContentIndexAsync(Instance instance, Action<Dictionary<string, ModRecord>> change,
        CancellationToken ct = default)
    {
        var gate = IndexLock(instance);
        await gate.WaitAsync(ct);
        try
        {
            var index = ReadIndex(instance.ContentIndexPath);
            change(index);
            SaveContentIndex(instance, index);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// A destination for a download that can't be shared with a different project. Two projects can sanitize to the
    /// same jar name; the first keeps it, later ones get a short suffix, so two installs never write the same file.
    /// The same project keeps its current name, so an existing install or an update isn't duplicated.
    /// </summary>
    private static string DownloadName(Instance instance, string directory, string relativeFolder, string fileName,
        ModSource source, string projectId, string identity, bool isMod, string? sha1)
    {
        var plain = SafeFileName(fileName);
        var ext = Path.GetExtension(plain);
        var stem = plain[..^ext.Length];
        var project = $"{source}|{projectId}";
        lock (NameGate)
        {
            var index = isMod ? LoadIndex(instance) : LoadContentIndex(instance);
            for (var n = 0; ; n++)
            {
                var name = n == 0 ? plain : $"{stem}-{Util.Hashing.Sha1($"{identity}#{n}")[..8]}{ext}";
                var path = Path.GetFullPath(Path.Combine(directory, name));
                var key = isMod ? name : Path.Combine(relativeFolder, name);
                var reserved = DestinationOwners.TryGetValue(path, out var inFlight) ? inFlight : null;
                var recorded = index.TryGetValue(key, out var record) ? $"{record.Source}|{record.ProjectId}" : null;
                // The same project keeps its name across versions (an update replaces the file); only a different
                // project is moved to another name.
                var reservedOk = reserved is null || reserved == identity || reserved.StartsWith(project + "|", StringComparison.Ordinal);
                var recordedOk = recorded is null || recorded == project;
                // A pack, shader or data pack the player put there themselves (say, a copy they edited) under the same
                // name isn't overwritten: the download takes another name. Mods aren't held back like this, since two
                // copies of a mod stop the game, and a jar of the same name is that same mod.
                var playersOwn = !isMod && reserved is null && recorded is null && File.Exists(path)
                                 && !(sha1 is { Length: > 0 } && Util.Hashing.Sha1Matches(path, sha1));
                if (reservedOk && recordedOk && !playersOwn)
                {
                    DestinationOwners[path] = identity;
                    return name;
                }
            }
        }
    }

    /// <summary>
    /// Downloads a file, or waits for the download already running for the same path. Different projects now get
    /// different paths (see <see cref="DownloadName"/>), so a shared path always means the same file. Once every
    /// install waiting for it has been cancelled, the download stops too (it doesn't land in the folder unrecorded).
    /// </summary>
    private static async Task DownloadOnceAsync(DownloadItem item, CancellationToken ct)
    {
        var key = Path.GetFullPath(item.Path);
        SharedDownload shared;
        lock (Downloads)
        {
            if (!Downloads.TryGetValue(key, out shared!) || shared.Task.IsCompleted)
            {
                var cancel = new CancellationTokenSource();
                shared = new SharedDownload(cancel, Task.Run(() => Downloader.DownloadFileAsync(item, cancel.Token)));
                Downloads[key] = shared;
            }
            shared.Waiting++;
        }
        try
        {
            await shared.Task.WaitAsync(ct);
        }
        finally
        {
            lock (Downloads)
            {
                if (--shared.Waiting == 0)
                {
                    if (!shared.Task.IsCompleted) shared.Cancel.Cancel();
                    if (Downloads.TryGetValue(key, out var current) && current == shared) Downloads.Remove(key);
                }
            }
        }
    }

    public static Dictionary<string, ModRecord> LoadIndex(Instance instance) => TryReadIndex(instance.ModIndexPath);

    private static Dictionary<string, ModRecord> TryReadIndex(string path)
    {
        try
        {
            return ReadIndex(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new Dictionary<string, ModRecord>(StringComparer.OrdinalIgnoreCase); // (only looked at: nothing is saved over it)
        }
    }

    /// <summary>
    /// The records in one of the instance's lists, empty when there's none. One that's damaged is kept aside before
    /// anything is saved over it; one that can't be opened throws, so a change never saves an empty list in its place.
    /// </summary>
    private static Dictionary<string, ModRecord> ReadIndex(string path)
    {
        var index = new Dictionary<string, ModRecord>(StringComparer.OrdinalIgnoreCase);
        foreach (var (file, record) in ModalJson.ReadKept<Dictionary<string, ModRecord?>>(path) ?? new())
            if (record is not null) index[file] = record;
        return index;
    }

    public static void SaveIndex(Instance instance, Dictionary<string, ModRecord> index)
        => ModalJson.WriteFile(instance.ModIndexPath, index);

    /// <summary>Project ids of mods already in the instance, keyed by source.</summary>
    public static HashSet<(ModSource, string)> InstalledProjects(Instance instance)
    {
        var index = LoadIndex(instance);
        var result = new HashSet<(ModSource, string)>();
        foreach (var (file, record) in index)
        {
            var path = Path.Combine(instance.ModsDirectory, file);
            if (File.Exists(path) || File.Exists(path + ".disabled"))
                result.Add((record.Source, record.ProjectId));
        }
        return result;
    }

    /// <summary>
    /// Installs the best file of <paramref name="projectId"/> for the instance plus every required
    /// dependency that isn't installed yet. Updating a mod replaces its previous file.
    /// </summary>
    public async Task<ModInstallResult> InstallAsync(ModSource source, string projectId, Instance instance,
        IProgress<string>? status, CancellationToken ct, string? versionId = null)
    {
        if (!instance.SupportsMods)
            throw new ModPlatformException("Vanilla instances can't load mods. Create a Fabric, Forge, NeoForge or Quilt instance.");

        await MalwareGuard.RequireAsync(source, projectId, ct);
        var provider = _providers[source];
        var config = instance.Config;
        var installed = InstalledProjects(instance);

        var toInstall = new List<ModFile>();
        var malware = new List<FlaggedProject>(); // in what it needs
        var manual = new List<(string, string)>();
        var queued = new HashSet<string>();
        var queue = new Queue<(string ProjectId, string? VersionId, bool IsRoot)>();
        queue.Enqueue((projectId, versionId, true));

        while (queue.Count > 0)
        {
            var (id, wantedVersion, isRoot) = queue.Dequeue();
            if (!queued.Add(id)) continue;
            if (!isRoot && installed.Contains((source, id))) continue;
            if (!isRoot && MalwareGuard.Find(source, id) is { } flagged)
            {
                malware.Add(flagged);
                continue;
            }

            status?.Report(isRoot ? "Finding a compatible version" : "Resolving dependencies");
            var file = wantedVersion is not null
                ? await provider.GetFileAsync(id, wantedVersion, ct)
                : await provider.GetBestFileAsync(id, config.GameVersion, config.Loader, ct);

            if (file is null && wantedVersion is not null)
            {
                var project = await provider.GetProjectAsync(id, ct);
                if (isRoot)
                    throw new ModPlatformException($"{project.Title} version {wantedVersion} is no longer available.");
                manual.Add(($"{project.Title} (requested version unavailable)", project.WebUrl));
                continue;
            }

            if (file is null)
            {
                var project = await provider.GetProjectAsync(id, ct);
                if (isRoot)
                    throw new ModPlatformException($"{project.Title} has no version for Minecraft {config.GameVersion} with {Loaders.LoaderInfo.DisplayName(config.Loader)}.");
                manual.Add(($"{project.Title} (no compatible version)", project.WebUrl));
                continue;
            }

            if (isRoot) MalwareGuard.Require(file);
            else if (MalwareGuard.Find(file) is { } bad)
            {
                malware.Add(bad);
                continue;
            }

            if (file.DownloadUrl is null)
            {
                var project = await provider.GetProjectAsync(id, ct);
                manual.Add((project.Title, file.WebUrl));
                continue;
            }

            toInstall.Add(file);
            foreach (var dep in file.RequiredDependencies)
                queue.Enqueue((dep.ProjectId, dep.VersionId, false));
        }
        if (malware.Count > 0) throw new MalwareBlockedException(malware, isItself: false);

        // Not into a mods folder the game turned into a link (it could lead anywhere). Downloads land under a random
        // name and are renamed into place, so a file link at a mod's name is replaced, not written through.
        Util.SafeFiles.EnsureNoLink(instance.GameDirectory, instance.ModsDirectory);
        Directory.CreateDirectory(instance.ModsDirectory);
        // A dependency can already be there under another platform's project id (a CurseForge pack's mod, needed by a
        // Modrinth one) or added by hand, with no record Modal knows it by: its jar's mod id tells. A second copy would
        // stop the game at launch.
        var presentIds = toInstall.Any(f => f.ProjectId != projectId)
            ? InstalledModsService.ModIds(instance.ModsDirectory)
            : new Dictionary<string, string>();
        var downloaded = new List<(string FileName, ModRecord Record)>();
        // What it needs first and the mod itself last: an update cut short (no internet, a full disk) then leaves the old
        // version as it was, not a new one beside it that the game would load as well.
        try
        {
            foreach (var file in Enumerable.Reverse(toInstall)) await DownloadAsync(file);
        }
        finally
        {
            // Record them (other installs may be finishing into the same instance right now).
            if (downloaded.Count > 0) await RecordAsync();
        }
        downloaded.Reverse();
        return new ModInstallResult(downloaded.Select(d => d.Record).ToList(), manual);

        async Task DownloadAsync(ModFile file)
        {
            var project = await provider.GetProjectAsync(file.ProjectId, ct);
            status?.Report($"Downloading {project.Title}");

            var identity = $"{file.Source}|{file.ProjectId}|{file.Sha1}|{file.DownloadUrl}";
            var name = DownloadName(instance, instance.ModsDirectory, "", file.FileName, file.Source, file.ProjectId, identity, isMod: true, file.Sha1);
            var target = Path.Combine(instance.ModsDirectory, name);
            var existed = File.Exists(target);
            var download = DownloadOnceAsync(new DownloadItem(file.DownloadUrl!, target, file.Sha1), ct);
            await (file.ProjectId == projectId ? MalwareGuard.ItselfAsync(download) : download);
            if (file.ProjectId != projectId && !existed && InstalledModsService.ModIdOf(target) is { } modId
                && presentIds.TryGetValue(modId, out var present)
                && !string.Equals(Path.GetFullPath(present), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
            {
                TryDelete(target);
                return;
            }
            downloaded.Add((Path.GetFileName(target), new ModRecord
            {
                Source = file.Source,
                ProjectId = file.ProjectId,
                VersionId = file.VersionId,
                VersionName = file.VersionName,
                Title = project.Title,
                IconUrl = project.IconUrl,
                WebUrl = project.WebUrl,
            }));
        }

        Task RecordAsync() => UpdateIndexAsync(instance, index =>
        {
            foreach (var (fileName, record) in downloaded)
            {
                // An update replaces the project's older file.
                foreach (var (oldFile, oldRecord) in index.ToList())
                {
                    if (oldRecord.Source != record.Source || oldRecord.ProjectId != record.ProjectId) continue;
                    if (string.Equals(oldFile, fileName, StringComparison.OrdinalIgnoreCase)) continue;
                    // A running game holds its jars: those go once it has closed, not left behind as a second copy.
                    foreach (var old in new[] { Path.Combine(instance.ModsDirectory, oldFile), Path.Combine(instance.ModsDirectory, oldFile + ".disabled") })
                        if (File.Exists(old) && !TryDelete(old)) DeleteLater(instance, old);
                    index.Remove(oldFile);
                }
                index[fileName] = record;
            }
        }, CancellationToken.None);
    }

    /// <summary>
    /// One file's update (the button on its row): the new version comes in and <paramref name="oldPath"/> goes, whether
    /// Modal installed it or not, so the instance never has both. A mod that was turned off stays off.
    /// </summary>
    public async Task UpdateFileAsync(ModFile update, ContentType type, string oldPath, Instance instance, CancellationToken ct)
    {
        // A game still running holds its files, and they couldn't go afterwards: better not to start.
        if (Util.FileLock.IsInUse(oldPath))
            throw new ModPlatformException("This file is in use, most likely by Minecraft. Close the game and try again.");

        var folder = Path.GetDirectoryName(oldPath)!;
        var wasOff = oldPath.EndsWith(InstalledModsService.DisabledSuffix, StringComparison.OrdinalIgnoreCase);
        var world = type == ContentType.DataPack ? Path.GetFileName(Path.GetDirectoryName(folder)) : null;
        var result = await InstallAsync(update.Source, update.ProjectId, instance, type, world, null, ct, update.VersionId);
        // Its author took it off for other apps meanwhile: nothing came in, so the old one stays.
        if (!result.Installed.Any(r => r.ProjectId == update.ProjectId))
            throw new ModPlatformException("Its author only allows downloads from CurseForge's own site");

        var identity = $"{update.Source}|{update.ProjectId}|{update.Sha1}|{update.DownloadUrl}";
        var isMod = type == ContentType.Mod;
        // Content index keys use the platform's separator, so leave GetRelativePath's native spelling alone.
        var relativeFolder = isMod ? "" : Path.GetRelativePath(instance.GameDirectory, folder);
        var newPath = Path.Combine(folder, DownloadName(instance, folder, relativeFolder, update.FileName,
            update.Source, update.ProjectId, identity, isMod, update.Sha1));
        if (!string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(oldPath);
            var oldName = wasOff ? Path.GetFileName(oldPath)[..^InstalledModsService.DisabledSuffix.Length] : Path.GetFileName(oldPath);
            if (type == ContentType.Mod) await UpdateIndexAsync(instance, index => { if (oldName != Path.GetFileName(newPath)) index.Remove(oldName); }, CancellationToken.None);
            else await UpdateContentIndexAsync(instance, index => { if (oldName != Path.GetFileName(newPath)) index.Remove(Path.GetRelativePath(instance.GameDirectory, Path.Combine(folder, oldName))); }, CancellationToken.None);
        }
        // Turned off again, unless another file already has that name (it isn't overwritten: the new one stays on).
        if (wasOff && File.Exists(newPath) && !File.Exists(newPath + InstalledModsService.DisabledSuffix))
            File.Move(newPath, newPath + InstalledModsService.DisabledSuffix);
    }

    // ------------------------------------------------------------------ packs, shaders, worlds

    public static Dictionary<string, ModRecord> LoadContentIndex(Instance instance) => TryReadIndex(instance.ContentIndexPath);

    public static void SaveContentIndex(Instance instance, Dictionary<string, ModRecord> index)
        => ModalJson.WriteFile(instance.ContentIndexPath, index);

    /// <summary>Every project installed through Modal that's still in the instance, of any type.</summary>
    public static IReadOnlyList<ModRecord> InstalledRecords(Instance instance)
    {
        var result = new List<ModRecord>();
        foreach (var (file, record) in LoadIndex(instance))
        {
            var path = Path.Combine(instance.ModsDirectory, file);
            if (File.Exists(path) || File.Exists(path + InstalledModsService.DisabledSuffix)) result.Add(record);
        }
        foreach (var (relative, record) in LoadContentIndex(instance))
        {
            var path = Path.Combine(instance.GameDirectory, relative);
            if (File.Exists(path) || Directory.Exists(path)) result.Add(record);
        }
        return result;
    }

    /// <summary>Projects of <paramref name="type"/> already in the instance (any world, for data packs).</summary>
    public static HashSet<(ModSource, string)> InstalledProjects(Instance instance, ContentType type)
    {
        if (type == ContentType.Mod) return InstalledProjects(instance);
        var result = new HashSet<(ModSource, string)>();
        foreach (var (relative, record) in LoadContentIndex(instance))
        {
            if (record.Type != type) continue;
            var path = Path.Combine(instance.GameDirectory, relative);
            if (File.Exists(path) || Directory.Exists(path)) result.Add((record.Source, record.ProjectId));
        }
        return result;
    }

    /// <summary>
    /// Installs any kind of content. Mods resolve dependencies (see the other overload); resource packs and
    /// shaders go into their folders, data packs into <paramref name="worldFolder"/>'s datapacks folder, and
    /// worlds are unpacked into saves.
    /// </summary>
    /// <param name="versionId">A specific version to install (from the project's Versions tab), or null for the best match.</param>
    public async Task<ModInstallResult> InstallAsync(ModSource source, string projectId, Instance instance, ContentType type,
        string? worldFolder, IProgress<string>? status, CancellationToken ct, string? versionId = null)
    {
        if (type == ContentType.Mod) return await InstallAsync(source, projectId, instance, status, ct, versionId);
        if (type == ContentType.DataPack && string.IsNullOrEmpty(worldFolder))
            throw new ModPlatformException("Choose the world the data pack should go into.");
        if (ContentTypes.NeedsLoader(type) && !instance.SupportsMods)
            throw new ModPlatformException("Vanilla instances can't load shaders. Use a Fabric, Forge, NeoForge or Quilt instance.");

        await MalwareGuard.RequireAsync(source, projectId, ct);
        var provider = _providers[source];
        var config = instance.Config;

        status?.Report("Finding a compatible version");
        var file = versionId is not null
            ? await provider.GetFileAsync(projectId, versionId, ct)
            : await provider.GetBestFileAsync(projectId, config.GameVersion, config.Loader, type, ct);
        var otherVersion = false;
        if (file is null)
        {
            // Packs and worlds are rarely tagged with every version they work on; take the newest file.
            file = await provider.GetBestFileAsync(projectId, "", config.Loader, type, ct);
            otherVersion = file is not null;
        }

        var project = await provider.GetProjectAsync(projectId, ct);
        if (file is null)
            throw new ModPlatformException($"{project.Title} has no files to download.");
        MalwareGuard.Require(file);
        if (file.DownloadUrl is null)
            return new ModInstallResult(Array.Empty<ModRecord>(), new[] { (project.Title, file.WebUrl) });

        var record = new ModRecord
        {
            Type = type,
            Source = file.Source,
            ProjectId = file.ProjectId,
            VersionId = file.VersionId,
            VersionName = file.VersionName,
            Title = project.Title,
            IconUrl = project.IconUrl,
            WebUrl = project.WebUrl,
        };

        status?.Report($"Downloading {project.Title}");
        string relative;
        string? folderForUpdate = null;

        if (type == ContentType.World)
        {
            Directory.CreateDirectory(instance.SavesDirectory);
            var archive = Path.Combine(instance.Directory, ".download-" + Guid.NewGuid().ToString("N")[..8] + ".zip");
            try
            {
                await MalwareGuard.ItselfAsync(Downloader.DownloadFileAsync(new DownloadItem(file.DownloadUrl, archive, file.Sha1), ct));
                status?.Report($"Unpacking {project.Title}");
                var folder = await Task.Run(() => ExtractWorld(archive, instance.SavesDirectory, project.Title), ct);
                relative = Path.Combine("saves", folder);
            }
            finally
            {
                TryDelete(archive);
            }
        }
        else
        {
            var folder = type == ContentType.DataPack
                ? Path.Combine("saves", worldFolder!, "datapacks")
                : ContentTypes.Folder(type);
            var directory = Path.Combine(instance.GameDirectory, folder);
            // Not into a folder the game linked elsewhere (Sync's own links to shared folders are fine).
            Util.SafeFiles.EnsureNoLink(instance.GameDirectory, directory, Path.GetDirectoryName(Path.GetDirectoryName(instance.Directory)));
            Directory.CreateDirectory(directory);
            var identity = $"{file.Source}|{file.ProjectId}|{file.Sha1}|{file.DownloadUrl}";
            var name = DownloadName(instance, directory, folder, file.FileName, file.Source, file.ProjectId, identity, isMod: false, file.Sha1);
            var target = Path.Combine(directory, name);
            await MalwareGuard.ItselfAsync(DownloadOnceAsync(new DownloadItem(file.DownloadUrl, target, file.Sha1), ct));
            relative = Path.Combine(folder, name);
            folderForUpdate = folder;
        }

        await UpdateContentIndexAsync(instance, index =>
        {
            // Updating replaces the previous file of the same project in the same folder.
            if (folderForUpdate is not null)
            {
                foreach (var (oldRelative, oldRecord) in index.ToList())
                {
                    if (oldRecord.Source != record.Source || oldRecord.ProjectId != record.ProjectId) continue;
                    if (!string.Equals(Path.GetDirectoryName(oldRelative), folderForUpdate, StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.Equals(oldRelative, relative, StringComparison.OrdinalIgnoreCase)) continue;
                    // A running game can hold its packs open; the old file then goes once the game has closed.
                    var oldPath = Path.Combine(instance.GameDirectory, oldRelative);
                    if (!TryDelete(oldPath)) DeleteLater(instance, oldPath);
                    index.Remove(oldRelative);
                }
            }
            index[relative] = record;
        }, CancellationToken.None);
        return new ModInstallResult(new[] { record }, Array.Empty<(string, string)>(), otherVersion,
            Path.Combine(instance.GameDirectory, relative));
    }

    /// <summary>
    /// Unpacks a world archive into <paramref name="savesDirectory"/>. The world is the folder holding
    /// level.dat (archives often wrap it in an extra folder). Returns the new world's folder name.
    /// </summary>
    public static string ExtractWorld(string archivePath, string savesDirectory, string fallbackName)
    {
        using var zip = ZipFile.OpenRead(archivePath);
        var levels = zip.Entries
            .Where(e => e.Name.Equals("level.dat", StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => e.FullName.Count(c => c == '/'))
            .ToList();
        if (levels.Count == 0)
            throw new ModPlatformException("That download doesn't contain a Minecraft world (no level.dat).");

        var prefix = levels[0].FullName[..^levels[0].Name.Length];
        var suggested = prefix.Length > 0 ? prefix.TrimEnd('/').Split('/')[^1] : fallbackName;
        var name = SafeFileName(string.IsNullOrWhiteSpace(suggested) ? fallbackName : suggested).Trim();
        var folder = name;
        for (var n = 2; Directory.Exists(Path.Combine(savesDirectory, folder)); n++) folder = $"{name} ({n})";

        var root = Path.GetFullPath(Path.Combine(savesDirectory, folder));
        try
        {
            Unpack(zip, prefix, root);
        }
        catch
        {
            ContentFiles.DiscardHalf(root);
            throw;
        }
        return folder;
    }

    private static void Unpack(ZipArchive zip, string prefix, string root)
    {
        foreach (var entry in zip.Entries)
        {
            if (!entry.FullName.StartsWith(prefix, StringComparison.Ordinal) || entry.FullName.Length == prefix.Length) continue;
            var target = Path.GetFullPath(Path.Combine(root, entry.FullName[prefix.Length..]));
            // Zip-slip guard: never write outside the new world folder.
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (!target.StartsWith(root + Path.DirectorySeparatorChar, comparison)) continue;
            if (entry.FullName.EndsWith('/'))
            {
                Directory.CreateDirectory(target);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
        }
    }

    /// <summary>A platform's file name as one plain name in its folder (no separators, and never "." or "..").</summary>
    internal static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars().Concat(new[] { '/', '\\', ':' }).ToArray();
        var safe = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        return Security.SafePaths.IsSafeName(safe) ? safe : "download_" + Util.Hashing.Sha1(name)[..8];
    }

    private static string LeftoversFile(Instance instance) => Path.Combine(instance.Directory, ".delete-later");

    /// <summary>
    /// Notes a file to delete once the game has let go of it, with its size and time, so only that same file goes: by
    /// then a new file can have taken its name (the old version installed again, another version of the instance).
    /// </summary>
    internal static void DeleteLater(Instance instance, string path)
    {
        try
        {
            var info = new FileInfo(path);
            var line = info.Exists ? $"{path}\t{info.Length}\t{info.LastWriteTimeUtc.Ticks}" : path;
            File.AppendAllLines(LeftoversFile(instance), new[] { line });
        }
        catch { /* best effort */ }
    }

    /// <summary>Deletes old files that were still in use when they were replaced (call once the game has closed).</summary>
    public static void DeleteLeftovers(Instance instance)
    {
        var list = LeftoversFile(instance);
        if (!File.Exists(list)) return;
        try
        {
            var root = Path.GetFullPath(instance.GameDirectory) + Path.DirectorySeparatorChar;
            // Files the instance's lists say are installed are wanted again (the same name came back since): never these.
            var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in LoadIndex(instance).Keys)
            {
                var path = Path.GetFullPath(Path.Combine(instance.ModsDirectory, file));
                wanted.Add(path);
                wanted.Add(path + InstalledModsService.DisabledSuffix);
            }
            foreach (var relative in LoadContentIndex(instance).Keys)
                wanted.Add(Path.GetFullPath(Path.Combine(instance.GameDirectory, relative)));

            var stillThere = new List<string>();
            foreach (var line in File.ReadAllLines(list).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var parts = line.Split('\t');
                var path = parts[0];
                if (path.Length == 0 || !Path.GetFullPath(path).StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                if (wanted.Contains(Path.GetFullPath(path))) continue;
                var info = new FileInfo(path);
                if (!info.Exists) continue;
                // Not the file that was noted (it was replaced since): it stays.
                if (parts.Length == 3 && (parts[1] != info.Length.ToString() || parts[2] != info.LastWriteTimeUtc.Ticks.ToString())) continue;
                if (!TryDelete(path)) stillThere.Add(line);
            }
            if (stillThere.Count == 0) File.Delete(list);
            else File.WriteAllLines(list, stillThere);
        }
        catch { /* next time */ }
    }

    private static bool TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); return true; } catch { return false; /* in use */ }
    }
}
