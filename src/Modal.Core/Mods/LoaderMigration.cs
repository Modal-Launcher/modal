using Modal.Core.Instances;
using Modal.Core.Loaders;
using Modal.Core.Net;
using Modal.Core.Util;

namespace Modal.Core.Mods;

/// <summary>What happens to one of an instance's mods on another loader.</summary>
public enum LoaderMove
{
    /// <summary>The same jar runs on both loaders.</summary>
    Stays,

    /// <summary>The same project has a file for the other loader.</summary>
    Changes,

    /// <summary>The project has none, but another one does its job there (Embeddium for Sodium).</summary>
    Replaced,

    /// <summary>It only served the old loader or mods made for it (Fabric API on Forge).</summary>
    NotNeeded,

    /// <summary>The project has nothing for the other loader and this Minecraft.</summary>
    Unavailable,

    /// <summary>There is one, but its author only lets CurseForge's own site serve it.</summary>
    ByHand,

    /// <summary>Added by hand and unknown to Modrinth: Modal can't look for another file of it.</summary>
    Unknown,
}

/// <summary>One of the instance's mods and what happens to it.</summary>
public sealed record LoaderMoveItem(InstalledMod Mod, LoaderMove Move)
{
    /// <summary>The file it gets (<see cref="LoaderMove.Changes"/>, <see cref="LoaderMove.Replaced"/>), or the one to fetch by hand.</summary>
    public ModFile? File { get; init; }

    /// <summary>The project that file is of (its name and picture).</summary>
    public ModProject? Project { get; init; }

    /// <summary>What's known of a mod that has no record of its own yet, found by its file.</summary>
    public ModProject? Found { get; init; }

    public string Title => Mod.Record?.Title ?? Found?.Title ?? Mod.DisplayName;
    public string? IconUrl => Mod.IconUrl ?? Found?.IconUrl;
    public bool ComesAlong => Move is LoaderMove.Stays or LoaderMove.Changes or LoaderMove.Replaced;
}

/// <summary>A mod the instance didn't have, needed by ones that come along.</summary>
public sealed record LoaderAddition(ModFile File, ModProject Project, string NeededBy);

/// <summary>What moving an instance to another loader would do. Making one changes nothing.</summary>
public sealed class LoaderPlan
{
    public required LoaderType Loader { get; init; }
    public required string? LoaderVersion { get; init; }
    public required IReadOnlyList<LoaderMoveItem> Mods { get; init; }
    public required IReadOnlyList<LoaderAddition> Added { get; init; }

    /// <summary>Mods that need something with no file for this loader ("Waystones", "Balm").</summary>
    public required IReadOnlyList<(string Mod, string Needs)> Missing { get; init; }

    public IEnumerable<LoaderMoveItem> ComingAlong => Mods.Where(m => m.ComesAlong);

    /// <summary>Set aside although they were wanted: nothing on the other loader takes their place.</summary>
    public IEnumerable<LoaderMoveItem> LeftOut => Mods.Where(m => m.Move is LoaderMove.Unavailable or LoaderMove.ByHand or LoaderMove.Unknown);

    public IEnumerable<LoaderMoveItem> NotNeeded => Mods.Where(m => m.Move == LoaderMove.NotNeeded);

    public long DownloadSize => Mods.Where(m => m.Move is LoaderMove.Changes or LoaderMove.Replaced).Sum(m => m.File!.Size) + Added.Sum(a => a.File.Size);
}

/// <summary>What <see cref="LoaderMigration"/> asks of the mod platforms (tests answer it themselves).</summary>
public interface IModCatalog
{
    /// <summary>The Modrinth projects these files are of, by SHA-1.</summary>
    Task<IReadOnlyDictionary<string, ModSearchHit>> IdentifyAsync(IReadOnlyCollection<string> sha1s, CancellationToken ct);

    /// <summary>For these files, the same project's best file for a Minecraft version and loader.</summary>
    Task<IReadOnlyDictionary<string, ModFile>> BestByFileAsync(IReadOnlyCollection<string> sha1s, string gameVersion, LoaderType loader, CancellationToken ct);

    /// <summary>A project's best file, or null when it has none. A platform that can't be asked counts as none.</summary>
    Task<ModFile?> BestAsync(ModSource source, string projectId, string gameVersion, LoaderType loader, CancellationToken ct);

    Task<ModFile?> FileAsync(ModSource source, string projectId, string versionId, CancellationToken ct);

    Task<IReadOnlyDictionary<(ModSource, string), ModProject>> ProjectsAsync(IReadOnlyCollection<(ModSource Source, string Id)> projects, CancellationToken ct);

    Task DownloadAsync(IReadOnlyList<DownloadItem> files, IProgress<DownloadProgress>? progress, CancellationToken ct);
}

/// <summary>Modrinth and CurseForge.</summary>
public sealed class ModCatalog(ModrinthClient modrinth, CurseForgeClient curseForge) : IModCatalog
{
    private IModProvider Provider(ModSource source) => source == ModSource.CurseForge ? curseForge : modrinth;

    /// <summary>A file on Modgrade's malware list counts as none: the switch does without it.</summary>
    private static async Task<ModFile?> CleanAsync(ModFile? file, CancellationToken ct)
    {
        if (file is null) return null;
        await Security.MalwareGuard.ReadyAsync(ct);
        return Security.MalwareGuard.Find(file) is null ? file : null;
    }

    public async Task<IReadOnlyDictionary<string, ModSearchHit>> IdentifyAsync(IReadOnlyCollection<string> sha1s, CancellationToken ct) =>
        (await modrinth.FindByFileHashesAsync(sha1s, ct)).ToDictionary(p => p.Key, p => p.Value.Project, StringComparer.OrdinalIgnoreCase);

    public async Task<IReadOnlyDictionary<string, ModFile>> BestByFileAsync(IReadOnlyCollection<string> sha1s, string gameVersion, LoaderType loader, CancellationToken ct)
    {
        await Security.MalwareGuard.ReadyAsync(ct);
        return (await modrinth.GetBestFilesAsync(sha1s, gameVersion, loader, ct)).Where(f => Security.MalwareGuard.Find(f.Value) is null)
            .ToDictionary(f => f.Key, f => f.Value, StringComparer.OrdinalIgnoreCase);
    }

    public async Task<ModFile?> BestAsync(ModSource source, string projectId, string gameVersion, LoaderType loader, CancellationToken ct) =>
        Provider(source).IsAvailable ? await CleanAsync(await Provider(source).GetBestFileAsync(projectId, gameVersion, loader, ct), ct) : null;

    public async Task<ModFile?> FileAsync(ModSource source, string projectId, string versionId, CancellationToken ct) =>
        Provider(source).IsAvailable ? await CleanAsync(await Provider(source).GetFileAsync(projectId, versionId, ct), ct) : null;

    public async Task<IReadOnlyDictionary<(ModSource, string), ModProject>> ProjectsAsync(IReadOnlyCollection<(ModSource Source, string Id)> projects, CancellationToken ct)
    {
        var result = new Dictionary<(ModSource, string), ModProject>();
        foreach (var group in projects.Distinct().GroupBy(p => p.Source))
        {
            if (!Provider(group.Key).IsAvailable) continue;
            foreach (var ids in group.Select(p => p.Id).Chunk(100))
            {
                var hits = group.Key == ModSource.CurseForge ? await curseForge.GetProjectsAsync(ids, ct) : await modrinth.GetProjectsAsync(ids, ct);
                foreach (var hit in hits) result[(hit.Source, hit.ProjectId)] = new ModProject(hit.Source, hit.ProjectId, hit.Title, hit.IconUrl, hit.WebUrl);
            }
        }
        return result;
    }

    public Task DownloadAsync(IReadOnlyList<DownloadItem> files, IProgress<DownloadProgress>? progress, CancellationToken ct) =>
        Downloader.DownloadAsync(files, progress, ct);
}

/// <summary>
/// Moves an instance's mods to another loader: works out what each one becomes (<see cref="PlanAsync"/>, shown to the
/// player first), then gathers them beside the instance (<see cref="GatherAsync"/>), which it doesn't touch.
/// <see cref="InstanceVersions.SwitchLoader(Instance, Instance, Action{Instance})"/> then puts them in place.
/// </summary>
public sealed class LoaderMigration(IModCatalog catalog)
{
    private const string FabricApi = "P7dR8mSH";
    private const string ModMenu = "mOgUt4GM";
    private const string Library = "library";
    private const string Sodium = "AANobbMI", Embeddium = "sk9rgfiA", Rubidium = "4ZqxOvjD", Iris = "YL57xq9U", Oculus = "GchcoXML";

    /// <summary>Sodium and the ports of it. The game stops when it finds two of them.</summary>
    private static readonly HashSet<string> Renderers = new() { Sodium, Embeddium, Rubidium };

    /// <summary>
    /// Mods whose work another project does on the other loader (Modrinth ids). Only used when the mod itself has no file
    /// there: Sodium and Iris have their own for NeoForge now.
    /// </summary>
    private static readonly Dictionary<string, (string Project, LoaderType[] On)[]> Stand = new()
    {
        [Sodium] = new[] { (Embeddium, new[] { LoaderType.Forge, LoaderType.NeoForge }) },
        [Embeddium] = new[] { (Sodium, new[] { LoaderType.Fabric, LoaderType.Quilt, LoaderType.NeoForge }) },
        [Rubidium] = new[] { (Sodium, new[] { LoaderType.Fabric, LoaderType.Quilt, LoaderType.NeoForge }) },
        [Iris] = new[] { (Oculus, new[] { LoaderType.Forge, LoaderType.NeoForge }) },
        [Oculus] = new[] { (Iris, new[] { LoaderType.Fabric, LoaderType.Quilt, LoaderType.NeoForge }) },
    };

    private static bool IsFabricLike(LoaderType loader) => loader is LoaderType.Fabric or LoaderType.Quilt;

    /// <summary>
    /// What each mod of the instance becomes on <paramref name="loader"/>. Only reads. A platform that can't be reached
    /// makes it fail: a mod is never called unavailable because the connection was.
    /// </summary>
    public async Task<LoaderPlan> PlanAsync(Instance instance, LoaderType loader, string? loaderVersion, CancellationToken ct = default)
    {
        var game = instance.Config.GameVersion;
        var mods = await Task.Run(() => InstalledModsService.List(instance), ct);
        if (loader == LoaderType.Vanilla || mods.Count == 0)
            return new LoaderPlan
            {
                Loader = loader,
                LoaderVersion = loaderVersion,
                Mods = mods.Select(m => new LoaderMoveItem(m, LoaderMove.NotNeeded)).ToList(),
                Added = Array.Empty<LoaderAddition>(),
                Missing = Array.Empty<(string, string)>(),
            };

        // The jars that already run on the other loader keep their version: nothing to gain by changing them
        var read = await Task.Run(() => mods.AsParallel().AsOrdered().WithCancellation(ct)
            .Select(m => (Mod: m, Stays: InstalledModsService.LoadersOf(m.FilePath, game).Contains(loader), Hash: Hashing.Sha1File(m.FilePath))).ToList(), ct);
        var hashes = read.Where(r => !r.Stays).Select(r => r.Hash).Distinct().ToList();
        var bestTask = catalog.BestByFileAsync(hashes, game, loader, ct);
        var identifiedTask = catalog.IdentifyAsync(hashes, ct);
        var best = await bestTask;
        var identified = await identifiedTask;

        // The rest one at a time: a CurseForge mod, a changed jar whose record says what it is, a stand-in
        using var gate = new SemaphoreSlim(6);
        var items = await Task.WhenAll(read.Select(async r =>
        {
            var (mod, stays, hash) = r;
            if (stays) return new LoaderMoveItem(mod, LoaderMove.Stays);
            var hit = identified.GetValueOrDefault(hash);
            var found = hit is null ? null : new ModProject(hit.Source, hit.ProjectId, hit.Title, hit.IconUrl, hit.WebUrl);
            var modrinthId = hit?.ProjectId ?? (mod.Record is { Source: ModSource.Modrinth, ProjectId.Length: > 0 } own ? own.ProjectId : null);
            LoaderMoveItem Item(LoaderMove move, ModFile? file = null) => new(mod, move) { File = file, Found = found };

            if (best.TryGetValue(hash, out var file) && file.DownloadUrl is not null) return Item(LoaderMove.Changes, file);
            await gate.WaitAsync(ct);
            try
            {
                if (mod.Record is { ProjectId.Length: > 0 } record && !(record.Source == ModSource.Modrinth && hit?.ProjectId == record.ProjectId)
                    && await catalog.BestAsync(record.Source, record.ProjectId, game, loader, ct) is { } other)
                    return Item(other.DownloadUrl is null ? LoaderMove.ByHand : LoaderMove.Changes, other);
                if (modrinthId is not null && Stand.TryGetValue(modrinthId, out var stands))
                    foreach (var (project, on) in stands.Where(s => s.On.Contains(loader)))
                        if (await catalog.BestAsync(ModSource.Modrinth, project, game, loader, ct) is { DownloadUrl: not null } standIn)
                            return Item(LoaderMove.Replaced, standIn);
            }
            finally
            {
                gate.Release();
            }
            // A library serves mods made for the old loader; what the new files need is added below
            if (hit?.Categories.Contains(Library) == true || modrinthId == ModMenu && !IsFabricLike(loader) || modrinthId == FabricApi) return Item(LoaderMove.NotNeeded);
            return Item(mod.Record is null && hit is null ? LoaderMove.Unknown : LoaderMove.Unavailable);
        }));

        // One renderer, the one the others are made for: Iris runs on Sodium, Oculus on Embeddium. (Embeddium has old files for
        // Fabric, which don't go with Sodium: there it's always Sodium.)
        bool ComesWith(string project) => items.Any(i => i.ComesAlong && (i.File?.ProjectId ?? i.Mod.Record?.ProjectId) == project);
        var renderer = IsFabricLike(loader) || ComesWith(Iris) ? Sodium : ComesWith(Oculus) ? Embeddium : null;
        if (renderer is not null && items.Any(IsOther) && await catalog.BestAsync(ModSource.Modrinth, renderer, game, loader, ct) is { DownloadUrl: not null } right)
            for (var i = 0; i < items.Length; i++)
                if (IsOther(items[i])) items[i] = items[i] with { Move = LoaderMove.Replaced, File = right };
        bool IsOther(LoaderMoveItem item) => item.File is { Source: ModSource.Modrinth } file && item.ComesAlong && file.ProjectId != renderer && Renderers.Contains(file.ProjectId);

        // Two of the instance's mods can lead to the same project (Sodium's stand-in beside Embeddium itself): one file of it
        var have = new HashSet<(ModSource, string)>();
        foreach (var item in items.Where(i => i.Move == LoaderMove.Stays && i.Mod.Record is not null)) have.Add((item.Mod.Record!.Source, item.Mod.Record.ProjectId));
        for (var pass = 0; pass < 2; pass++) // the mods' own files first, then the stand-ins
            for (var i = 0; i < items.Length; i++)
                if (items[i].Move == (pass == 0 ? LoaderMove.Changes : LoaderMove.Replaced) && !have.Add((items[i].File!.Source, items[i].File!.ProjectId)))
                    items[i] = items[i] with { Move = LoaderMove.NotNeeded };

        // What the new files need that the instance doesn't have
        var added = new List<(ModFile File, string NeededBy)>();
        var missing = new List<(string Mod, ModSource Source, string Needs)>();
        var queue = new Queue<(ModSource Source, ModDependency Need, string NeededBy)>();
        void Need(ModFile file, string title)
        {
            foreach (var need in file.RequiredDependencies) queue.Enqueue((file.Source, need, title));
        }
        foreach (var item in items.Where(i => i.Move is LoaderMove.Changes or LoaderMove.Replaced)) Need(item.File!, item.Title);
        var moves = items.Any(i => i.Move is LoaderMove.Changes or LoaderMove.Replaced);
        // Nearly every Fabric mod needs Fabric API, and not all of them say so on their page
        if (moves && IsFabricLike(loader) && !IsFabricLike(instance.Config.Loader)) queue.Enqueue((ModSource.Modrinth, new ModDependency(FabricApi, null), ""));
        while (queue.Count > 0)
        {
            var (source, need, by) = queue.Dequeue();
            if (Renderers.Contains(need.ProjectId) && have.Any(h => Renderers.Contains(h.Item2))) continue; // (each does for the others)
            if (!have.Add((source, need.ProjectId))) continue;
            var file = need.VersionId is { Length: > 0 } version ? await catalog.FileAsync(source, need.ProjectId, version, ct) : null;
            file ??= await catalog.BestAsync(source, need.ProjectId, game, loader, ct);
            if (file?.DownloadUrl is null)
            {
                if (by.Length > 0) missing.Add((by, source, need.ProjectId));
                continue;
            }
            added.Add((file, by));
            Need(file, by);
        }

        // Names and pictures, all at once
        var wanted = items.Where(i => i.File is not null).Select(i => (i.File!.Source, i.File.ProjectId))
            .Concat(added.Select(a => (a.File.Source, a.File.ProjectId))).Concat(missing.Select(m => (m.Source, m.Needs))).Distinct().ToList();
        var projects = wanted.Count == 0 ? new Dictionary<(ModSource, string), ModProject>() : await catalog.ProjectsAsync(wanted, ct);
        ModProject Project(ModFile file) => projects.GetValueOrDefault((file.Source, file.ProjectId))
            ?? new ModProject(file.Source, file.ProjectId, Path.GetFileNameWithoutExtension(file.FileName), null, file.WebUrl);

        return new LoaderPlan
        {
            Loader = loader,
            LoaderVersion = loaderVersion,
            Mods = items.Select(i => i.File is null ? i : i with { Project = Project(i.File) }).ToList(),
            Added = added.Select(a => new LoaderAddition(a.File, Project(a.File), a.NeededBy)).ToList(),
            Missing = missing.Where(m => projects.ContainsKey((m.Source, m.Needs))).Select(m => (m.Mod, projects[(m.Source, m.Needs)].Title)).ToList(),
        };
    }

    /// <summary>
    /// Gathers a plan's mods beside the instance: the jars that stay are copied, the rest downloaded and checked. Mods that
    /// were turned off stay off. The instance itself isn't touched; on any failure what was gathered goes again.
    /// </summary>
    public async Task<Instance> GatherAsync(Instance instance, LoaderPlan plan, IProgress<(string Stage, double? Fraction)>? progress, CancellationToken ct)
    {
        var prepared = InstanceVersions.PrepareLoader(instance, plan.Loader, plan.LoaderVersion);
        try
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var index = new Dictionary<string, ModRecord>(StringComparer.OrdinalIgnoreCase);

            // The same jars, under the names they have
            foreach (var item in plan.Mods.Where(m => m.Move == LoaderMove.Stays))
            {
                ct.ThrowIfCancellationRequested();
                var name = Path.GetFileName(item.Mod.FilePath);
                names.Add(item.Mod.FileName);
                if (!SafeFiles.CopyBetween(instance.GameDirectory, item.Mod.FilePath, prepared.GameDirectory, Path.Combine(prepared.ModsDirectory, name)))
                    throw new IOException($"{name} couldn't be copied.");
                if (item.Mod.Record is not null) index[item.Mod.FileName] = item.Mod.Record;
            }

            // The new ones
            var downloads = new List<DownloadItem>();
            var additions = new List<(string Path, string Name)>();
            string Add(ModFile file, ModProject project, bool enabled)
            {
                var plain = ModInstaller.SafeFileName(file.FileName);
                if (!plain.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) plain += ".jar";
                var name = plain;
                for (var n = 2; !names.Add(name); n++) name = $"{plain[..^4]}-{n}.jar";
                downloads.Add(new DownloadItem(file.DownloadUrl!, Path.Combine(prepared.ModsDirectory, enabled ? name : name + InstalledModsService.DisabledSuffix), file.Sha1, file.Size > 0 ? file.Size : null));
                index[name] = new ModRecord
                {
                    Source = file.Source,
                    ProjectId = file.ProjectId,
                    VersionId = file.VersionId,
                    VersionName = file.VersionName,
                    Title = project.Title,
                    IconUrl = project.IconUrl,
                    WebUrl = project.WebUrl,
                };
                return name;
            }
            foreach (var item in plan.Mods.Where(m => m.Move is LoaderMove.Changes or LoaderMove.Replaced)) Add(item.File!, item.Project!, item.Mod.Enabled);
            foreach (var added in plan.Added)
            {
                var name = Add(added.File, added.Project, enabled: true);
                additions.Add((downloads[^1].Path, name));
            }
            if (downloads.Count > 0)
            {
                var name = LoaderInfo.DisplayName(plan.Loader);
                var stage = downloads.Count == 1 ? $"Getting a mod for {name}" : $"Getting {downloads.Count} mods for {name}";
                progress?.Report((stage, 0));
                await catalog.DownloadAsync(downloads, new Report<DownloadProgress>(p => progress?.Report((stage, p.Fraction))), ct);
                // (Checked here too: nothing half there is ever put in place)
                foreach (var download in downloads)
                    if (!File.Exists(download.Path)) throw new IOException($"{Path.GetFileName(download.Path)} didn't download.");
            }

            // Something added can already be there under another platform's id, or by hand: a second copy stops the game
            if (additions.Count > 0)
            {
                var paths = additions.Select(a => a.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var ids = Directory.EnumerateFiles(prepared.ModsDirectory).Where(p => !paths.Contains(p))
                    .Select(InstalledModsService.ModIdOf).Where(id => id is not null).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var (path, name) in additions)
                {
                    if (InstalledModsService.ModIdOf(path) is not { } id || ids.Add(id)) continue;
                    File.Delete(path);
                    index.Remove(name);
                }
            }
            if (index.Count > 0) ModInstaller.SaveIndex(prepared, index);
            ct.ThrowIfCancellationRequested();
            return prepared;
        }
        catch
        {
            InstanceVersions.DiscardPreparedLoader(instance);
            throw;
        }
    }

    /// <summary>Progress passed straight on (the one it's passed to brings it to its own thread).</summary>
    private sealed class Report<T>(Action<T> report) : IProgress<T>
    {
        void IProgress<T>.Report(T value) => report(value);
    }
}
