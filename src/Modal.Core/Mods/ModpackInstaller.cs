using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Modal.Core.Instances;
using Modal.Core.Loaders;
using Modal.Core.Net;
using Modal.Core.Security;
using Modal.Core.Util;

namespace Modal.Core.Mods;

/// <summary>
/// One file of a modpack: where it goes in the game folder and where it comes from. CurseForge packs also say which
/// project and file it is (Modrinth's are read from the download address).
/// </summary>
public sealed record ModpackFile(string Path, string Url, string? Sha1, long Size, bool Optional,
    string? ProjectId = null, string? VersionId = null, string? Title = null, string? IconUrl = null, string? WebUrl = null);

/// <summary>A downloaded modpack, read and ready to become an instance.</summary>
/// <param name="Archive">The pack's archive on disk (deleted once installed).</param>
/// <param name="OverrideFolders">Folders in the archive copied over the game folder, in order (later ones win).</param>
/// <param name="Blocked">Files whose authors only allow downloads from CurseForge's site, so they couldn't be fetched.</param>
public sealed record ModpackPlan(
    string ProjectId,
    string VersionId,
    string VersionName,
    string Title,
    string Archive,
    string GameVersion,
    LoaderType Loader,
    string? LoaderVersion,
    IReadOnlyList<ModpackFile> Files,
    ModSource Source = ModSource.Modrinth,
    IReadOnlyList<string>? OverrideFolders = null,
    IReadOnlyList<BlockedModpackFile>? Blocked = null);

/// <summary>A pack's file Modal couldn't download: its CurseForge page, and the folder it belongs in.</summary>
public sealed record BlockedModpackFile(string Title, string WebUrl, string Folder, string? ProjectId = null, string? Sha1 = null);

/// <summary>
/// Installs modpacks as new instances, from Modrinth (<c>.mrpack</c>) or CurseForge (a zip with a <c>manifest.json</c>):
/// reads the pack's index (Minecraft version, loader and every file), downloads the files the client needs, and
/// unpacks the pack's own configs and other overrides. Mods are recorded like any other install, so they show up
/// (and update) in the instance.
/// </summary>
public sealed partial class ModpackInstaller
{
    private readonly ModrinthClient _modrinth;
    private readonly CurseForgeClient? _curseForge;
    private readonly string _downloads;

    public ModpackInstaller(ModrinthClient modrinth, string cacheDirectory, CurseForgeClient? curseForge = null)
    {
        _modrinth = modrinth;
        _curseForge = curseForge;
        _downloads = Path.Combine(cacheDirectory, "modpacks");
    }

    /// <summary>
    /// The version Install picks when none is given: the newest one made for the newest Minecraft version the pack
    /// supports. The newest upload isn't always that: many packs keep updating an older Minecraft version alongside a
    /// newer one, and a fix for the old one would otherwise win. Releases come first (betas and alphas only when a pack
    /// has no releases), and only full Minecraft releases count (snapshots only when a pack lists nothing else).
    /// Among the versions for that Minecraft version, the newest published wins.
    /// </summary>
    public static ProjectVersion? PickForInstall(IReadOnlyList<ProjectVersion> versions)
    {
        var pool = versions.Where(v => v.Channel == "release").ToList();
        if (pool.Count == 0) pool = versions.ToList();
        if (pool.Count == 0) return null;

        var listed = pool.SelectMany(v => v.GameVersions).Distinct().ToList();
        var releases = listed.Where(IsMinecraftRelease).ToList();
        var candidates = releases.Count > 0 ? releases : listed;
        if (candidates.Count == 0) return Newest(pool);
        var minecraft = candidates.Max(VersionComparer.Instance)!;
        return Newest(pool.Where(v => v.GameVersions.Contains(minecraft)));

        // (OrderBy is stable: versions without a date keep the list's own order, newest first.)
        static ProjectVersion Newest(IEnumerable<ProjectVersion> from) =>
            from.OrderByDescending(v => v.Published ?? DateTimeOffset.MinValue).First();
    }

    /// <summary>A full Minecraft release ("1.21.11", "26.1", "26.4.1"), not a snapshot or pre-release.</summary>
    public static bool IsMinecraftRelease(string version) =>
        Regex.IsMatch(version, @"^\d+\.\d+(\.\d+)?$");

    /// <summary>
    /// Picks a version (the given one, else <see cref="PickForInstall"/>), downloads the pack and reads what it needs.
    /// </summary>
    public async Task<ModpackPlan> PrepareAsync(string projectId, string title, string? versionId, IProgress<string>? status,
        CancellationToken ct)
    {
        status?.Report("Finding the newest version");
        ProjectVersion? version;
        if (versionId is not null)
        {
            version = (await _modrinth.GetVersionsAsync(projectId, ct)).FirstOrDefault(v => v.Id == versionId);
        }
        else
        {
            version = PickForInstall(await _modrinth.GetVersionsAsync(projectId, ct));
        }
        if (version is null) throw new ModPlatformException($"{title} has no versions to install.");

        var file = await _modrinth.GetFileAsync(projectId, version.Id, ct);
        if (file?.DownloadUrl is null || !file.FileName.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase))
            throw new ModPlatformException($"{title} isn't packaged as a Modrinth modpack, so it can't be installed here.");

        status?.Report($"Downloading {title}");
        Directory.CreateDirectory(_downloads);
        var archive = Path.Combine(_downloads, $"{projectId}-{version.Id}.mrpack");
        await Downloader.DownloadFileAsync(new DownloadItem(file.DownloadUrl, archive, file.Sha1), ct);

        try
        {
            return await Task.Run(() => Read(archive, projectId, version.Id, version.VersionNumber ?? version.Name, title), ct);
        }
        catch
        {
            TryDelete(archive);
            throw;
        }
    }

    // ------------------------------------------------------------ a .mrpack file on this PC

    /// <summary>
    /// Reads a <c>.mrpack</c> from this PC (a copy is made, so the original stays where it was). When Modrinth knows the
    /// file, the plan says which project and version it is, so the instance gets its icon, banner and "Installed" in
    /// Discover like a pack installed from there; otherwise it's a pack of its own (empty project id).
    /// </summary>
    public async Task<(ModpackPlan Plan, ModSearchHit? Project)> PrepareFileAsync(string path, IProgress<string>? status, CancellationToken ct)
    {
        if (!File.Exists(path)) throw new ModPlatformException("That file isn't there any more.");
        status?.Report("Reading the modpack");
        Directory.CreateDirectory(_downloads);
        var archive = Path.Combine(_downloads, $"import-{Guid.NewGuid():N}.mrpack");
        File.Copy(path, archive, overwrite: true);
        try
        {
            var (name, versionId) = await Task.Run(() => ReadName(archive), ct);
            var title = name ?? Path.GetFileNameWithoutExtension(path);

            // The same file on Modrinth tells which project (and version) it is.
            ModSearchHit? project = null;
            string? modrinthVersion = null;
            try
            {
                var sha1 = await Task.Run(() => Util.Hashing.Sha1File(archive), ct);
                if ((await _modrinth.FindByFileHashesAsync(new[] { sha1 }, ct)).TryGetValue(sha1, out var match)
                    && match.Project.Type == ContentType.Modpack)
                    (project, modrinthVersion) = (match.Project, match.VersionId);
            }
            catch (ModPlatformException)
            {
                // offline: it installs as a pack of its own
            }

            return (await Task.Run(() => Read(archive, project?.ProjectId ?? "", modrinthVersion ?? "", versionId ?? "", title), ct), project);
        }
        catch
        {
            TryDelete(archive);
            throw;
        }
    }

    /// <summary>The pack's own name and version from its index, if it says.</summary>
    private static (string? Name, string? Version) ReadName(string archive)
    {
        try
        {
            using var zip = ZipFile.OpenRead(archive);
            var entry = zip.GetEntry("modrinth.index.json") ?? throw new ModPlatformException("That file isn't a Modrinth modpack (.mrpack).");
            using var reader = new StreamReader(entry.Open());
            var index = JsonNode.Parse(reader.ReadToEnd());
            return (index?["name"]?.GetValue<string>() is { Length: > 0 } n ? n.Trim() : null, index?["versionId"]?.GetValue<string>());
        }
        catch (InvalidDataException)
        {
            throw new ModPlatformException("That file isn't a Modrinth modpack (.mrpack): it couldn't be opened.");
        }
    }

    // ------------------------------------------------------------ CurseForge

    /// <summary>
    /// The CurseForge side of <see cref="PrepareAsync"/>: downloads the pack, reads its <c>manifest.json</c> and looks up
    /// every file it lists (where it goes depends on what kind of project it is).
    /// </summary>
    public async Task<ModpackPlan> PrepareCurseForgeAsync(string projectId, string title, string? versionId, IProgress<string>? status,
        CancellationToken ct)
    {
        var cf = _curseForge ?? throw new ModPlatformException("Add a CurseForge API key to install CurseForge modpacks.");
        status?.Report("Finding the newest version");
        if (versionId is null)
        {
            versionId = PickForInstall(await cf.GetVersionsAsync(projectId, ct))?.Id;
        }
        var file = versionId is null ? null : await cf.GetFileAsync(projectId, versionId, ct);
        if (file is null) throw new ModPlatformException($"{title} has no versions to install.");
        if (file.DownloadUrl is null)
            throw new ModPlatformException($"{title}'s author only allows downloading it from CurseForge's website.");
        if (!file.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            throw new ModPlatformException($"{title} isn't packaged as a modpack, so it can't be installed here.");

        status?.Report($"Downloading {title}");
        Directory.CreateDirectory(_downloads);
        var archive = Path.Combine(_downloads, $"cf-{projectId}-{file.VersionId}.zip");
        await Downloader.DownloadFileAsync(new DownloadItem(file.DownloadUrl, archive, file.Sha1), ct);

        try
        {
            var manifest = await Task.Run(() => ReadManifest(archive, title), ct);
            status?.Report($"Looking up {manifest.FileIds.Count} files");
            var files = await cf.GetFilesAsync(manifest.FileIds, ct);
            // What each project is decides its folder (mods, resource packs, shaders); the names make the mod list nicer.
            var projects = new Dictionary<string, ModSearchHit>(StringComparer.Ordinal);
            foreach (var chunk in files.Select(f => f.ProjectId).Distinct().Chunk(500))
                foreach (var hit in await cf.GetProjectsAsync(chunk, ct))
                    projects[hit.ProjectId] = hit;

            var planned = new List<ModpackFile>();
            var blocked = new List<BlockedModpackFile>();
            foreach (var f in files)
            {
                projects.TryGetValue(f.ProjectId, out var project);
                var folder = project?.Type switch
                {
                    ContentType.ResourcePack => "resourcepacks",
                    ContentType.Shader => "shaderpacks",
                    ContentType.World => "saves",
                    ContentType.DataPack => "datapacks",
                    _ => "mods",
                };
                if (f.DownloadUrl is null || !IsSafeUrl(f.DownloadUrl))
                {
                    // The exact file the pack wants, like single installs link to; by project id when the lookup missed it.
                    var page = project?.WebUrl is { } projectUrl
                        ? $"{projectUrl}/files/{f.FileId}"
                        : $"https://www.curseforge.com/projects/{f.ProjectId}";
                    blocked.Add(new BlockedModpackFile(project?.Title ?? f.FileName, page, folder, f.ProjectId, f.Sha1));
                    continue;
                }
                if (!IsSafeRelativePath(f.FileName) || f.FileName.Contains('/') || f.FileName.Contains('\\')) continue;
                planned.Add(new ModpackFile($"{folder}/{f.FileName}", f.DownloadUrl, f.Sha1, f.Size, Optional: false,
                    f.ProjectId, f.FileId, project?.Title, project?.IconUrl, project?.WebUrl));
            }

            return new ModpackPlan(projectId, file.VersionId, file.VersionName, title, archive, manifest.GameVersion, manifest.Loader,
                manifest.LoaderVersion, planned, ModSource.CurseForge, new[] { manifest.Overrides.TrimEnd('/') + "/" }, blocked);
        }
        catch
        {
            TryDelete(archive);
            throw;
        }
    }

    private sealed record CurseForgeManifest(string GameVersion, LoaderType Loader, string? LoaderVersion, IReadOnlyList<int> FileIds, string Overrides);

    private static CurseForgeManifest ReadManifest(string archive, string title)
    {
        using var zip = ZipFile.OpenRead(archive);
        var entry = zip.GetEntry("manifest.json") ?? throw new ModPlatformException($"{title}'s download isn't a valid modpack.");
        JsonNode? manifest;
        using (var reader = new StreamReader(entry.Open())) manifest = JsonNode.Parse(reader.ReadToEnd());

        var minecraft = manifest?["minecraft"];
        var game = minecraft?["version"]?.GetValue<string>() ?? throw new ModPlatformException($"{title} doesn't say which Minecraft version it needs.");
        // "forge-47.2.0", "neoforge-21.1.72", "fabric-0.16.9", "quilt-0.27.1": the primary one counts.
        var loaders = minecraft?["modLoaders"]?.AsArray().Where(l => l?["id"] is not null).ToList() ?? new List<JsonNode?>();
        var id = (loaders.FirstOrDefault(l => l?["primary"]?.GetValue<bool>() == true) ?? loaders.FirstOrDefault())?["id"]?.GetValue<string>();
        var (loader, loaderVersion) = (LoaderType.Vanilla, (string?)null);
        if (id is not null && id.IndexOf('-') is var dash and > 0)
        {
            var name = id[..dash].ToLowerInvariant();
            loaderVersion = id[(dash + 1)..];
            loader = name switch
            {
                "forge" => LoaderType.Forge,
                "neoforge" => LoaderType.NeoForge,
                "fabric" => LoaderType.Fabric,
                "quilt" => LoaderType.Quilt,
                _ => throw new ModPlatformException($"{title} uses a mod loader Modal doesn't know ({name})."),
            };
        }

        var ids = manifest?["files"]?.AsArray()
            .Where(f => f?["fileID"] is not null && f["required"]?.GetValue<bool>() != false)
            .Select(f => f!["fileID"]!.GetValue<int>())
            .ToList() ?? new List<int>();
        var overrides = manifest?["overrides"]?.GetValue<string>() is { Length: > 0 } o && IsSafeRelativePath(o) ? o : "overrides";
        RequireVersions(title, game, loaderVersion);
        return new CurseForgeManifest(game, loader, loaderVersion, ids, overrides);
    }

    /// <summary>
    /// The pack's Minecraft and loader versions name folders and download addresses (a loader's installer, which is
    /// run): a pack that says anything but plain versions isn't installed.
    /// </summary>
    private static void RequireVersions(string title, string minecraft, string? loaderVersion)
    {
        if (!Security.SafePaths.IsSafeVersion(minecraft) || loaderVersion is not null && !Security.SafePaths.IsSafeVersion(loaderVersion))
            throw new ModPlatformException($"{title} names a Minecraft or mod loader version Modal can't read, so it can't be installed.");
    }

    // ------------------------------------------------------------ Modrinth

    private static ModpackPlan Read(string archive, string projectId, string versionId, string versionName, string title)
    {
        using var zip = ZipFile.OpenRead(archive);
        var entry = zip.GetEntry("modrinth.index.json") ?? throw new ModPlatformException($"{title}'s download isn't a valid modpack.");
        JsonNode? index;
        using (var reader = new StreamReader(entry.Open())) index = JsonNode.Parse(reader.ReadToEnd());
        if (index?["game"]?.GetValue<string>() is { } game && game != "minecraft")
            throw new ModPlatformException($"{title} isn't a Minecraft modpack.");

        var deps = index?["dependencies"]?.AsObject() ?? new JsonObject();
        var minecraft = deps["minecraft"]?.GetValue<string>() ?? throw new ModPlatformException($"{title} doesn't say which Minecraft version it needs.");
        var (loader, loaderVersion) = deps switch
        {
            _ when deps["fabric-loader"] is { } v => (LoaderType.Fabric, v.GetValue<string>()),
            _ when deps["quilt-loader"] is { } v => (LoaderType.Quilt, v.GetValue<string>()),
            _ when deps["neoforge"] is { } v => (LoaderType.NeoForge, v.GetValue<string>()),
            _ when deps["forge"] is { } v => (LoaderType.Forge, v.GetValue<string>()),
            _ => (LoaderType.Vanilla, (string?)null),
        };
        RequireVersions(title, minecraft, loaderVersion);

        var files = new List<ModpackFile>();
        foreach (var f in index?["files"]?.AsArray() ?? new JsonArray())
        {
            var path = f?["path"]?.GetValue<string>();
            var url = f?["downloads"]?.AsArray().Select(d => d?.GetValue<string>()).FirstOrDefault(IsSafeUrl);
            if (path is null || url is null || !IsSafeRelativePath(path)) continue;
            // Server-only files stay out of a game client; optional ones come along (packs ship them on purpose).
            var client = f?["env"]?["client"]?.GetValue<string>() ?? "required";
            if (client == "unsupported") continue;
            // Without its checksum, whatever the address hands out later (a different jar) would be installed and run.
            var sha1 = f?["hashes"]?["sha1"]?.GetValue<string>();
            if (sha1 is null || !Sha1Hex().IsMatch(sha1))
                throw new ModPlatformException($"{title} lists a file without a checksum ({Path.GetFileName(path)}), so it can't be installed safely.");
            files.Add(new ModpackFile(path.Replace('\\', '/'), url, sha1, f?["fileSize"]?.GetValue<long>() ?? 0, client == "optional"));
        }

        return new ModpackPlan(projectId, versionId, versionName, title, archive, minecraft, loader, loaderVersion, files);
    }

    /// <summary>
    /// Downloads the pack's files into <paramref name="instance"/> and unpacks its overrides (configs, resource
    /// packs, options…). Reports progress from 0 to 1.
    /// </summary>
    public async Task InstallAsync(ModpackPlan plan, Instance instance, IProgress<(string Stage, double? Fraction)>? progress,
        CancellationToken ct)
    {
        var root = Path.GetFullPath(instance.GameDirectory);
        Directory.CreateDirectory(root);
        try
        {
            await RequireCleanAsync(plan, ct);
            var items = plan.Files
                .Select(f => (File: f, Target: Path.GetFullPath(Path.Combine(root, f.Path))))
                .Where(x => IsInside(x.Target, root))
                .Select(x => new DownloadItem(x.File.Url, x.Target, x.File.Sha1, x.File.Size > 0 ? x.File.Size : null))
                .ToList();

            var total = items.Count;
            await Downloader.DownloadAsync(items, new Progress<DownloadProgress>(p => progress?.Report((
                $"Downloading {plan.Title}", total == 0 ? 1 : 0.95 * p.Fraction))), ct, parallelism: 8);

            progress?.Report(("Unpacking settings", 0.96));
            await Task.Run(() => ExtractOverrides(plan.Archive, root, plan.OverrideFolders), ct);

            progress?.Report(("Finishing up", 0.98));
            await RecordModsAsync(plan, instance, ct);
            progress?.Report(("Ready", 1));
        }
        finally
        {
            TryDelete(plan.Archive);
        }
    }

    /// <summary>The plans already looked through: they're asked about before the instance is made, and again as they go in.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ModpackPlan, object> Clean = new();

    /// <summary>
    /// Stops here if the pack, one of its files or a jar packed inside it is on Modgrade's malware list. Files the player
    /// would have to download by hand count too: Modal doesn't send anyone to malware.
    /// </summary>
    public static async Task RequireCleanAsync(ModpackPlan plan, CancellationToken ct)
    {
        if (Clean.TryGetValue(plan, out _)) return;
        if (plan.ProjectId.Length > 0) await MalwareGuard.RequireAsync(plan.Source, plan.ProjectId, ct);
        else await MalwareGuard.ReadyAsync(ct);
        if (MalwareGuard.List is null) return;
        var found = plan.Files.Select(f => MalwareGuard.Find(plan.Source, f.ProjectId, f.Sha1) ?? MalwareGuard.FindUrl(f.Url))
            .Concat((plan.Blocked ?? Array.Empty<BlockedModpackFile>()).Select(b => MalwareGuard.Find(plan.Source, b.ProjectId, b.Sha1)))
            .Concat(await Task.Run(() => InOverrides(plan, ct), ct))
            .OfType<FlaggedProject>().ToList();
        if (found.Count > 0) throw new MalwareBlockedException(found, isItself: false);
        Clean.AddOrUpdate(plan, plan);
    }

    private static List<FlaggedProject?> InOverrides(ModpackPlan plan, CancellationToken ct)
    {
        var found = new List<FlaggedProject?>();
        using var zip = ZipFile.OpenRead(plan.Archive);
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName.EndsWith(InstalledModsService.DisabledSuffix, StringComparison.OrdinalIgnoreCase) ? entry.FullName[..^InstalledModsService.DisabledSuffix.Length] : entry.FullName;
            if (!name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) && !name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;
            ct.ThrowIfCancellationRequested();
            using var content = entry.Open();
            found.Add(MalwareGuard.Find(plan.Source, null, Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(content))));
        }
        return found;
    }

    /// <summary><c>overrides/</c> first, then <c>client-overrides/</c> on top (they win for a client).</summary>
    private static void ExtractOverrides(string archive, string root, IReadOnlyList<string>? folders)
    {
        using var zip = ZipFile.OpenRead(archive);
        foreach (var prefix in folders ?? new[] { "overrides/", "client-overrides/" })
        {
            foreach (var entry in zip.Entries)
            {
                if (!entry.FullName.StartsWith(prefix, StringComparison.Ordinal) || entry.FullName.Length == prefix.Length) continue;
                var relative = entry.FullName[prefix.Length..];
                if (!IsSafeRelativePath(relative)) continue;
                var target = Path.GetFullPath(Path.Combine(root, relative));
                // Zip-slip guard: nothing may land outside the instance's game folder.
                if (!IsInside(target, root)) continue;
                if (entry.FullName.EndsWith('/'))
                {
                    Directory.CreateDirectory(target);
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target, overwrite: true);
            }
        }
    }

    [GeneratedRegex(@"cdn\.modrinth\.com/data/([A-Za-z0-9]+)/versions/([A-Za-z0-9]+)/")]
    private static partial Regex ModrinthCdn();

    [GeneratedRegex(@"^[0-9A-Fa-f]{40}\z")]
    private static partial Regex Sha1Hex();

    /// <summary>
    /// Notes the pack's mods in the instance's mod list, so the instance knows which projects they are (names,
    /// icons, "Installed" in Discover). The project ids come from the download addresses.
    /// </summary>
    private async Task RecordModsAsync(ModpackPlan plan, Instance instance, CancellationToken ct)
    {
        if (plan.Source == ModSource.CurseForge)
        {
            // The pack's manifest already said which project and file each one is.
            var known = plan.Files
                .Where(f => f.ProjectId is not null && f.Path.StartsWith("mods/", StringComparison.OrdinalIgnoreCase) && f.Path.Count(c => c == '/') == 1)
                .ToList();
            if (known.Count == 0) return;
            await ModInstaller.UpdateIndexAsync(instance, index =>
            {
                foreach (var f in known)
                    index[Path.GetFileName(f.Path)] = new ModRecord
                    {
                        Source = ModSource.CurseForge,
                        ProjectId = f.ProjectId!,
                        VersionId = f.VersionId ?? "",
                        Title = f.Title ?? Path.GetFileNameWithoutExtension(f.Path),
                        IconUrl = f.IconUrl,
                        WebUrl = f.WebUrl,
                    };
            }, ct);
            return;
        }

        var mods = plan.Files
            .Where(f => f.Path.StartsWith("mods/", StringComparison.OrdinalIgnoreCase) && f.Path.Count(c => c == '/') == 1)
            .Select(f => (File: f, Match: ModrinthCdn().Match(f.Url)))
            .Where(x => x.Match.Success)
            .ToList();
        if (mods.Count == 0) return;

        var titles = new Dictionary<string, ModSearchHit>(StringComparer.Ordinal);
        try
        {
            foreach (var chunk in mods.Select(m => m.Match.Groups[1].Value).Distinct().Chunk(100))
                foreach (var hit in await _modrinth.GetProjectsAsync(chunk, ct))
                    titles[hit.ProjectId] = hit;
        }
        catch (ModPlatformException)
        {
            // Names are a nicety: the jars carry their own.
        }

        await ModInstaller.UpdateIndexAsync(instance, index =>
        {
            foreach (var (file, match) in mods)
            {
                var projectId = match.Groups[1].Value;
                titles.TryGetValue(projectId, out var hit);
                index[Path.GetFileName(file.Path)] = new ModRecord
                {
                    Source = ModSource.Modrinth,
                    ProjectId = projectId,
                    VersionId = match.Groups[2].Value,
                    Title = hit?.Title ?? Path.GetFileNameWithoutExtension(file.Path),
                    IconUrl = hit?.IconUrl,
                    WebUrl = hit?.WebUrl,
                };
            }
        }, ct);
    }

    private static bool IsSafeUrl(string? url)
        => url is not null && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    /// <summary>A path inside the game folder: relative, no "..", no drive letters.</summary>
    private static bool IsSafeRelativePath(string path)
    {
        var p = path.Replace('\\', '/').TrimEnd('/');
        if (p.Length == 0 || p.StartsWith('/') || p.Contains(':')) return false;
        return p.Split('/').All(part => part.Length > 0 && part is not (".." or "."));
    }

    private static bool IsInside(string path, string root) => Security.SafePaths.IsInside(path, root);

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* best effort */ }
    }
}
