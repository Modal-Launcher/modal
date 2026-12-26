using Modal.Core.Instances;
using Modal.Core.Net;
using Modal.Core.Security;
using Modal.Core.Util;

namespace Modal.Core.Mods;

/// <summary>An exact version of a project on a platform.</summary>
public sealed record ModKey(ModSource Source, string ProjectId, string VersionId);

/// <summary>What <see cref="ModMatch"/> asks of the mod platforms (tests answer it themselves).</summary>
public interface IModLookup
{
    /// <summary>A platform that can't be asked (CurseForge without its key).</summary>
    bool IsAvailable(ModSource source);

    /// <summary>The Modrinth version each of these files is, by SHA-1. Files it doesn't know are left out.</summary>
    Task<IReadOnlyDictionary<string, ModKey>> IdentifyAsync(IReadOnlyCollection<string> sha1s, CancellationToken ct);

    /// <summary>These versions' files. Ones the platform doesn't have, or that aren't of the project named, are left out.</summary>
    Task<IReadOnlyDictionary<ModKey, ModFile>> FilesAsync(IReadOnlyCollection<ModKey> mods, CancellationToken ct);

    Task<IReadOnlyDictionary<(ModSource, string), ModSearchHit>> ProjectsAsync(IReadOnlyCollection<(ModSource Source, string Id)> projects, CancellationToken ct);

    Task DownloadAsync(IReadOnlyList<DownloadItem> files, IProgress<DownloadProgress>? progress, CancellationToken ct);
}

/// <summary>Modrinth and CurseForge, a hundred or more at a time.</summary>
public sealed class ModLookup(ModrinthClient modrinth, CurseForgeClient curseForge) : IModLookup
{
    public bool IsAvailable(ModSource source) => source != ModSource.CurseForge || curseForge.IsAvailable;

    public async Task<IReadOnlyDictionary<string, ModKey>> IdentifyAsync(IReadOnlyCollection<string> sha1s, CancellationToken ct)
    {
        var result = new Dictionary<string, ModKey>(StringComparer.OrdinalIgnoreCase);
        foreach (var chunk in sha1s.Chunk(500))
            foreach (var (hash, found) in await modrinth.FindByFileHashesAsync(chunk, ct))
                if (found.VersionId.Length > 0) result[hash] = new ModKey(ModSource.Modrinth, found.Project.ProjectId, found.VersionId);
        return result;
    }

    public async Task<IReadOnlyDictionary<ModKey, ModFile>> FilesAsync(IReadOnlyCollection<ModKey> mods, CancellationToken ct)
    {
        var result = new Dictionary<ModKey, ModFile>();
        var wanted = mods.ToHashSet();
        var ofModrinth = wanted.Where(m => m.Source == ModSource.Modrinth).Select(m => m.VersionId).ToList();
        if (ofModrinth.Count > 0)
            foreach (var file in await modrinth.GetFilesAsync(ofModrinth, ct))
                if (new ModKey(file.Source, file.ProjectId, file.VersionId) is var key && wanted.Contains(key)) result[key] = file;
        var ofCurseForge = wanted.Where(m => m.Source == ModSource.CurseForge).Select(m => int.TryParse(m.VersionId, out var id) ? id : 0).Where(id => id > 0).ToList();
        if (ofCurseForge.Count > 0 && curseForge.IsAvailable)
            foreach (var f in await curseForge.GetFilesAsync(ofCurseForge, ct))
                if (new ModKey(ModSource.CurseForge, f.ProjectId, f.FileId) is var key && wanted.Contains(key))
                    result[key] = new ModFile(ModSource.CurseForge, f.ProjectId, f.FileId, f.DisplayName ?? f.FileName, f.FileName, f.DownloadUrl, f.Sha1, f.Size,
                        Array.Empty<ModDependency>(), $"https://www.curseforge.com/projects/{f.ProjectId}");
        return result;
    }

    public async Task<IReadOnlyDictionary<(ModSource, string), ModSearchHit>> ProjectsAsync(IReadOnlyCollection<(ModSource Source, string Id)> projects, CancellationToken ct)
    {
        var result = new Dictionary<(ModSource, string), ModSearchHit>();
        foreach (var group in projects.Distinct().GroupBy(p => p.Source))
        {
            if (!IsAvailable(group.Key)) continue;
            foreach (var ids in group.Select(p => p.Id).Chunk(100))
                foreach (var hit in group.Key == ModSource.CurseForge ? await curseForge.GetProjectsAsync(ids, ct) : await modrinth.GetProjectsAsync(ids, ct))
                    result[(hit.Source, hit.ProjectId)] = hit;
        }
        return result;
    }

    public Task DownloadAsync(IReadOnlyList<DownloadItem> files, IProgress<DownloadProgress>? progress, CancellationToken ct) =>
        Downloader.DownloadAsync(files, progress, ct);
}

/// <summary>One installed mod, with everything that tells what it is (<see cref="ModMatch.IdentifyAsync"/>).</summary>
/// <param name="Keys">
/// What it is on the platforms: what Modal installed it as, and what Modrinth says its file is. Both can be there (a
/// CurseForge pack's mod that's on Modrinth too), or neither (a file from somewhere else).
/// </param>
public sealed record KnownMod(InstalledMod Mod, ModTraits Traits, IReadOnlyList<ModKey> Keys);

/// <summary>A mod to put in, and the ones it takes the place of (another version of it).</summary>
public sealed record MatchAdd(ModFile File, ModSearchHit Project, IReadOnlyList<InstalledMod> Replaces);

/// <summary>A whole list of changes to an instance's mods, worked out and ready to show. Making one changes nothing.</summary>
public sealed class MatchPlan
{
    public required IReadOnlyList<MatchAdd> Add { get; init; }
    public required IReadOnlyList<InstalledMod> TurnOff { get; init; }
    public required IReadOnlyList<InstalledMod> TurnOn { get; init; }

    /// <summary>Their authors only let CurseForge's own site serve them: the player gets these there.</summary>
    public required IReadOnlyList<(string Title, string WebUrl)> ByHand { get; init; }

    /// <summary>Versions that can't be had: gone from the platform, or not a mod's jar.</summary>
    public required IReadOnlyList<string> Unavailable { get; init; }

    public int Count => Add.Count + TurnOff.Count + TurnOn.Count;
    public long DownloadSize => Add.Sum(a => a.File.Size);
}

/// <summary>
/// Changes many of an instance's mods in one go: exact versions put in, others turned off or on. All the files are fetched
/// beside the instance first, the mods as they are get kept, and only then do they change, all of them or none.
/// </summary>
public sealed class ModMatch(IModLookup lookup)
{
    public const int MaxChanges = 500;
    internal const string StagingPrefix = ".modal-match-";

    // A file's hash, and what a hash is on Modrinth, don't change: only looked at once while Modal is open. (That a hash
    // isn't there can: it's asked again after a while.)
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string Path, long Size, DateTime Changed), (string Sha1, ModTraits Traits)> Read = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, ModKey> _known = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> _unknown = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan AskAgain = TimeSpan.FromMinutes(10);

    /// <summary>A mod's hash and what its jar says about it. Null when the file isn't there any more.</summary>
    private static (InstalledMod Mod, string Sha1, ModTraits Traits)? ReadOne(InstalledMod mod)
    {
        try
        {
            var file = new FileInfo(mod.FilePath);
            var key = (mod.FilePath, file.Length, file.LastWriteTimeUtc);
            if (!Read.TryGetValue(key, out var found)) Read[key] = found = (Hashing.Sha1File(mod.FilePath), InstalledModsService.TraitsOf(mod.FilePath));
            return (mod, found.Sha1, found.Traits);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    /// <summary>
    /// What each of the instance's mods is, ones added by hand included, by their files. <c>Complete</c> is false when
    /// Modrinth couldn't be asked about some of them: those only have what Modal knew already.
    /// </summary>
    public async Task<(IReadOnlyList<KnownMod> Mods, bool Complete)> IdentifyAsync(Instance instance, CancellationToken ct = default)
    {
        var read = await Task.Run(() =>
        {
            for (var again = 3; ; again--)
            {
                var list = InstalledModsService.List(instance).AsParallel().AsOrdered().WithCancellation(ct).Select(ReadOne).ToList();
                // (One moved while they were read, by the player or by Modal itself: once more, then without it)
                if (again == 0 || list.All(r => r is not null)) return list.OfType<(InstalledMod Mod, string Sha1, ModTraits Traits)>().ToList();
                Thread.Sleep(50);
            }
        }, ct);

        var complete = true;
        var ask = read.Select(r => r.Sha1).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(h => !_known.ContainsKey(h) && !(_unknown.TryGetValue(h, out var when) && DateTime.UtcNow - when < AskAgain)).ToList();
        if (ask.Count > 0)
        {
            try
            {
                var found = await lookup.IdentifyAsync(ask, ct);
                foreach (var hash in ask)
                    if (found.TryGetValue(hash, out var key)) _known[hash] = key;
                    else _unknown[hash] = DateTime.UtcNow;
            }
            catch (Exception ex) when (ex is ModPlatformException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                complete = false;
            }
        }
        return (read.Select(r =>
        {
            var keys = new List<ModKey>();
            if (_known.TryGetValue(r.Sha1, out var known)) keys.Add(known);
            if (r.Mod.Record is { ProjectId.Length: > 0, VersionId.Length: > 0 } record)
            {
                // (Of the same project, the file says better which version it is than what was written down)
                var recorded = new ModKey(record.Source, record.ProjectId, record.VersionId);
                if (known is null || (known.Source, known.ProjectId) != (recorded.Source, recorded.ProjectId)) keys.Add(recorded);
            }
            return new KnownMod(r.Mod, r.Traits, keys);
        }).ToList(), complete);
    }

    /// <summary>
    /// Works out a list of changes: which files they are, what they replace. A platform that can't be reached makes it
    /// fail. Nothing is taken from the caller but ids and file names: titles, versions and addresses are the platforms'.
    /// </summary>
    /// <param name="add">Versions to put in, each with the file it takes the place of when the caller knows better than the project ids do.</param>
    /// <param name="off">Files of mods to turn off.</param>
    /// <param name="on">Files of mods to turn back on.</param>
    public async Task<MatchPlan> PlanAsync(Instance instance, IReadOnlyCollection<(ModKey Mod, string? Replaces)> add, IReadOnlyCollection<string> off,
        IReadOnlyCollection<string> on, CancellationToken ct = default)
    {
        if (!instance.SupportsMods) throw new ModPlatformException($"{instance.Config.Name} has no mod loader, so it can't have mods.");
        if (add.Count + off.Count + on.Count > MaxChanges) throw new ModPlatformException($"That's more than {MaxChanges} changes at once.");
        if (add.Any(a => !lookup.IsAvailable(a.Mod.Source))) throw new ModPlatformException("CurseForge needs an API key first (Settings › Mod platforms).");

        var wanted = add.GroupBy(a => (a.Mod.Source, a.Mod.ProjectId)).Select(g => g.First()).ToList(); // one version of a project
        var mine = (await IdentifyAsync(instance, ct)).Mods;
        InstalledMod Named(string file, bool enabled) => mine.FirstOrDefault(m => m.Mod.FileName == file && m.Mod.Enabled == enabled)?.Mod
            ?? mine.FirstOrDefault(m => m.Mod.FileName == file)?.Mod ?? throw new ModPlatformException($"{instance.Config.Name} has no mod {file}.");

        // One of them on Modgrade's malware list, and none go in: a list is followed whole or not at all
        await MalwareGuard.ReadyAsync(ct);
        Stop(wanted.Select(w => MalwareGuard.Find(w.Mod.Source, w.Mod.ProjectId)));
        static void Stop(IEnumerable<FlaggedProject?> flagged)
        {
            if (flagged.OfType<FlaggedProject>().ToList() is { Count: > 0 } found) throw new MalwareBlockedException(found, isItself: false);
        }

        var filesTask = lookup.FilesAsync(wanted.Select(w => w.Mod).ToList(), ct);
        var projectsTask = lookup.ProjectsAsync(wanted.Select(w => (w.Mod.Source, w.Mod.ProjectId)).ToList(), ct);
        var files = await filesTask;
        var projects = await projectsTask;
        Stop(files.Values.Select(MalwareGuard.Find));

        var adding = new List<MatchAdd>();
        var byHand = new List<(string, string)>();
        var unavailable = new List<string>();
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, replaces) in wanted)
        {
            var project = projects.GetValueOrDefault((key.Source, key.ProjectId));
            var name = project?.Title is { Length: > 0 } title ? title : key.ProjectId;
            // Only mods, and only as jars: a list can name anything the platforms have
            if (project is not { Type: ContentType.Mod } || !files.TryGetValue(key, out var file) || !file.FileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            {
                unavailable.Add(name);
                continue;
            }
            if (file.DownloadUrl is null)
            {
                byHand.Add((name, file.WebUrl.StartsWith("https://www.curseforge.com/projects/", StringComparison.Ordinal) ? project.WebUrl : file.WebUrl));
                continue;
            }
            var old = mine.Where(m => m.Keys.Any(k => (k.Source, k.ProjectId) == (key.Source, key.ProjectId)) || replaces is not null && m.Mod.FileName == replaces)
                .Select(m => m.Mod).Where(m => taken.Add(m.FilePath)).ToList();
            adding.Add(new MatchAdd(file, project, old));
        }
        return new MatchPlan
        {
            Add = adding,
            TurnOff = off.Distinct().Select(f => Named(f, true)).Where(m => m.Enabled && !taken.Contains(m.FilePath)).ToList(),
            TurnOn = on.Distinct().Select(f => Named(f, false)).Where(m => !m.Enabled && !taken.Contains(m.FilePath)).ToList(),
            ByHand = byHand,
            Unavailable = unavailable,
        };
    }

    /// <summary>
    /// Carries a plan out. Everything is downloaded and checked beside the instance first; <paramref name="keep"/> then
    /// keeps the mods as they are; then they change under the lock installs take, each step undone if a later one fails.
    /// </summary>
    /// <param name="keep">Called once, just before anything changes.</param>
    /// <returns>How many copies of a mod the plan didn't name were turned off, because the game stops when it finds two.</returns>
    public async Task<IReadOnlyList<string>> ApplyAsync(Instance instance, MatchPlan plan, Action keep, IProgress<(string Stage, double? Fraction)>? progress, CancellationToken ct)
    {
        SafeFiles.EnsureNoLink(instance.GameDirectory, instance.ModsDirectory);
        DiscardLeftovers(instance);
        var staging = Path.Combine(instance.Directory, StagingPrefix + Guid.NewGuid().ToString("N")[..8]);
        var fresh = Path.Combine(staging, "new");
        var old = Path.Combine(staging, "old");
        var journal = Path.Combine(staging, ModpackInstaller.UndoLogName);
        Directory.CreateDirectory(fresh);
        Directory.CreateDirectory(old);
        try
        {
            // The names they'll have: never one that a mod that stays has
            var leaving = plan.Add.SelectMany(a => a.Replaces).Select(m => m.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var names = InstalledModsService.List(instance).Where(m => !leaving.Contains(m.FilePath)).Select(m => m.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var arriving = new List<(string Name, MatchAdd Add)>();
            foreach (var add in plan.Add)
            {
                var plain = ModInstaller.SafeFileName(add.File.FileName);
                if (!plain.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) plain += ".jar";
                var name = plain;
                for (var n = 2; !names.Add(name); n++) name = $"{plain[..^4]}-{n}.jar";
                arriving.Add((name, add));
            }
            if (arriving.Count > 0)
            {
                var stage = arriving.Count == 1 ? $"Getting {arriving[0].Add.Project.Title}" : $"Getting {arriving.Count} mods";
                progress?.Report((stage, 0));
                await lookup.DownloadAsync(arriving.Select(a => new DownloadItem(a.Add.File.DownloadUrl!, Path.Combine(fresh, a.Name), a.Add.File.Sha1,
                    a.Add.File.Size > 0 ? a.Add.File.Size : null)).ToList(), new Report<DownloadProgress>(p => progress?.Report((stage, p.Fraction))), ct);
                foreach (var (name, add) in arriving)
                    // (Its hash, not only its size: what's put in is what the platform has)
                    if (!File.Exists(Path.Combine(fresh, name)) || add.File.Sha1 is { Length: > 0 } sha1 && !Hashing.Sha1Matches(Path.Combine(fresh, name), sha1))
                        throw new IOException($"{add.Project.Title} didn't download whole.");
            }

            progress?.Report(("Changing the mods", null));
            var arrivingIds = arriving.Select(a => InstalledModsService.ModIdOf(Path.Combine(fresh, a.Name))).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
            ct.ThrowIfCancellationRequested();
            await Task.Run(keep, CancellationToken.None);

            var doubles = new List<string>();
            await Task.Run(() => ModInstaller.UpdateIndexAsync(instance, index =>
            {
                // Each step is written down before it's taken, as in a modpack's update: whatever stops this half way (a
                // file held open, Modal closed), the mods set aside go back, now or before the next start.
                void Rename(string from, string to)
                {
                    ModpackInstaller.Note(journal, "renamed", to, from);
                    File.Move(from, to);
                }
                var asideCount = 0;
                void SetAside(string path, string place)
                {
                    ModpackInstaller.Note(journal, "move", place, path);
                    File.Move(path, place);
                }
                void Aside(string path)
                {
                    if (File.Exists(path)) SetAside(path, Path.Combine(old, $"{++asideCount}-{Path.GetFileName(path)}"));
                }
                void Off(string path)
                {
                    Aside(path + InstalledModsService.DisabledSuffix); // (an older copy that was off already)
                    Rename(path, path + InstalledModsService.DisabledSuffix);
                }
                try
                {
                    Directory.CreateDirectory(instance.ModsDirectory);
                    if (File.Exists(instance.ModIndexPath))
                    {
                        File.Copy(instance.ModIndexPath, Path.Combine(old, "mods.json"));
                        ModpackInstaller.Note(journal, "copy", Path.Combine(old, "mods.json"), instance.ModIndexPath);
                    }
                    else ModpackInstaller.Note(journal, "placed", instance.ModIndexPath);
                    foreach (var mod in plan.Add.SelectMany(a => a.Replaces)) Aside(mod.FilePath);
                    // (One goes off and another copy with the same file name comes on: they trade places)
                    var trading = plan.TurnOn.Where(m => plan.TurnOff.Any(o => o.FileName.Equals(m.FileName, StringComparison.OrdinalIgnoreCase))).ToList();
                    var waiting = trading.ToDictionary(m => m, m => Path.Combine(old, $"trade-{++asideCount}.jar"));
                    foreach (var (mod, place) in waiting) SetAside(mod.FilePath, place);
                    foreach (var mod in plan.TurnOff) Off(mod.FilePath);
                    foreach (var (mod, place) in waiting) Rename(place, Path.Combine(instance.ModsDirectory, mod.FileName));
                    foreach (var mod in plan.TurnOn.Except(trading))
                        if (!File.Exists(Path.Combine(instance.ModsDirectory, mod.FileName))) Rename(mod.FilePath, Path.Combine(instance.ModsDirectory, mod.FileName));
                    // The same mod under another project's name: two of one stop the game
                    if (arrivingIds.Count > 0)
                        foreach (var mod in InstalledModsService.List(instance).Where(m => m.Enabled))
                            if (InstalledModsService.ModIdOf(mod.FilePath) is { } id && arrivingIds.Contains(id))
                            {
                                Off(mod.FilePath);
                                doubles.Add(mod.DisplayName);
                            }
                    foreach (var (name, _) in arriving)
                    {
                        Aside(Path.Combine(instance.ModsDirectory, name)); // (one put there since the plan was made)
                        ModpackInstaller.Note(journal, "placed", Path.Combine(instance.ModsDirectory, name));
                        File.Move(Path.Combine(fresh, name), Path.Combine(instance.ModsDirectory, name));
                    }
                    foreach (var file in index.Keys.ToList())
                        if (!File.Exists(Path.Combine(instance.ModsDirectory, file)) && !File.Exists(Path.Combine(instance.ModsDirectory, file + InstalledModsService.DisabledSuffix))
                            && plan.Add.Any(a => a.Replaces.Any(m => m.FileName.Equals(file, StringComparison.OrdinalIgnoreCase)))) index.Remove(file);
                    foreach (var (name, add) in arriving)
                        index[name] = new ModRecord
                        {
                            Source = add.File.Source,
                            ProjectId = add.File.ProjectId,
                            VersionId = add.File.VersionId,
                            VersionName = add.File.VersionName,
                            Title = add.Project.Title,
                            IconUrl = add.Project.IconUrl,
                            WebUrl = add.Project.WebUrl,
                        };
                    ModInstaller.SaveIndex(instance, index); // (here as well: if it can't be written, the files go back)
                    File.Delete(journal); // done: nothing is put back from here on
                }
                catch (Exception ex)
                {
                    // A file can be held for a moment (an antivirus looking at a new jar): tried again for a few seconds.
                    // What still can't go back stays set aside, and goes back before the next try or start.
                    for (var attempt = 1; !ModpackInstaller.PutBack(instance, staging); attempt++)
                    {
                        if (attempt == 10) throw new ModPlatformException("This file is in use, most likely by Minecraft. Close the game and try again.", ex);
                        Thread.Sleep(400);
                    }
                    throw;
                }
            }, CancellationToken.None), CancellationToken.None);
            return doubles;
        }
        finally
        {
            if (!File.Exists(journal)) Delete(staging);
        }
    }

    /// <summary>What an attempt cut short (Modal closed while it ran) left beside the instance: mods it had set aside go back first.</summary>
    private static void DiscardLeftovers(Instance instance)
    {
        if (!ModpackInstaller.RecoverInterruptedUpdate(instance))
            throw new ModPlatformException("This file is in use, most likely by Minecraft. Close the game and try again.");
        foreach (var folder in Directory.EnumerateDirectories(instance.Directory, StagingPrefix + "*")) Delete(folder);
    }

    private static void Delete(string folder)
    {
        try
        {
            if (Directory.Exists(folder) && !SafeFiles.IsLink(folder)) Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Open in another program: the next time
        }
    }

    /// <summary>Progress passed straight on (the one it's passed to brings it to its own thread).</summary>
    private sealed class Report<T>(Action<T> report) : IProgress<T>
    {
        void IProgress<T>.Report(T value) => report(value);
    }
}
