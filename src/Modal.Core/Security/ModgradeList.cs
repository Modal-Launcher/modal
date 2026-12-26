using System.Collections.Concurrent;
using System.Net;
using System.Text.Json.Nodes;
using Modal.Core.Files;
using Modal.Core.Instances;
using Modal.Core.Mods;
using Modal.Core.Net;
using Modal.Core.Util;

namespace Modal.Core.Security;

/// <summary>A file in an instance that Modgrade found malware in.</summary>
/// <param name="Path">The file on disk.</param>
/// <param name="Title">The project's name, as Modgrade lists it.</param>
/// <param name="Url">The project's page on Modgrade (its terms ask for a visible link wherever this is shown).</param>
public sealed record MalwareMatch(string Path, string Title, string Url);

/// <summary>
/// Modgrade's list of Minecraft projects with confirmed malware (https://modgrade.com/api), kept as a file on this PC
/// and checked against an instance's files before every start, and before anything is installed (<see cref="MalwareGuard"/>).
/// </summary>
/// <remarks>
/// The whole list is downloaded, never a question about one file, so Modgrade doesn't learn which mods anyone has: the
/// only request it sees is the same one from everyone. It's downloaded again when the copy here is more than
/// <see cref="RefreshAfter"/> old, as a game starts (with its ETag: an unchanged list isn't sent twice). Without a
/// connection, the copy here is used however old it is.
/// A file matches when its SHA-1 is one of the files Modgrade found malware in, or when it came from a project
/// (Modrinth or CurseForge, as Modal installed it) whose every file is malware on that site.
/// </remarks>
public sealed class ModgradeList
{
    public const string FeedUrl = "https://modgrade.com/api/v1/malware.json";

    /// <summary>How old the copy here may get before a start downloads it again.</summary>
    public static readonly TimeSpan RefreshAfter = TimeSpan.FromDays(3);

    private readonly string _folder;
    private readonly object _gate = new();
    private Parsed? _parsed;

    public ModgradeList(ModalPaths paths)
    {
        _folder = Path.Combine(paths.Root, "modgrade");
    }

    /// <summary>The list as downloaded: Modgrade's own JSON, unchanged.</summary>
    public string ListFile => Path.Combine(_folder, "malware.json");

    /// <summary>When the list was last asked for (and its ETag), one per line.</summary>
    private string StampFile => Path.Combine(_folder, "checked.txt");

    /// <summary>When the copy here was last brought up to date, or null if there's none.</summary>
    public DateTimeOffset? LastChecked
    {
        get
        {
            try
            {
                if (!File.Exists(ListFile) || !File.Exists(StampFile)) return null;
                var line = File.ReadLines(StampFile).FirstOrDefault();
                return DateTimeOffset.TryParse(line, out var at) ? at : null;
            }
            catch (IOException) { return null; }
        }
    }

    /// <summary>
    /// Downloads the list if the copy here is missing or older than <see cref="RefreshAfter"/>. Returns a line for the
    /// game's log about what happened, or null when nothing needed doing. Never throws for a network problem: the copy
    /// here (if any) stays in use.
    /// </summary>
    /// <param name="patience">How long to wait for Modgrade (a game's start waits 15 seconds at most).</param>
    public async Task<string?> RefreshIfStaleAsync(CancellationToken ct, TimeSpan? patience = null)
    {
        var last = LastChecked;
        if (last is { } at && DateTimeOffset.Now - at < RefreshAfter) return null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(patience ?? TimeSpan.FromSeconds(15));
            using var request = new HttpRequestMessage(HttpMethod.Get, FeedUrl);
            var etag = last is null ? null : ReadEtag();
            if (etag is not null && EntityTagHeaderValue(etag) is { } tag) request.Headers.IfNoneMatch.Add(tag);
            using var response = await ModalHttp.Client.SendAsync(request, timeout.Token);
            if (response.StatusCode == HttpStatusCode.NotModified)
            {
                WriteStamp(etag);
                return "Modgrade's malware list is up to date";
            }
            response.EnsureSuccessStatusCode();
            var text = await response.Content.ReadAsStringAsync(timeout.Token);
            var parsed = Parse(text) ?? throw new InvalidDataException("Modgrade's list wasn't the expected JSON");
            Directory.CreateDirectory(_folder);
            AtomicFile.WriteAllBytes(ListFile, System.Text.Encoding.UTF8.GetBytes(text));
            WriteStamp(response.Headers.ETag?.ToString());
            lock (_gate) _parsed = parsed;
            return $"Downloaded Modgrade's malware list ({parsed.Projects} projects)";
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return File.Exists(ListFile) ? "Couldn't reach Modgrade in time; using the malware list from before" : "Couldn't reach Modgrade in time to get its malware list";
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return (File.Exists(ListFile) ? "Couldn't update Modgrade's malware list; using the one from before: " : "Couldn't get Modgrade's malware list: ") + ex.Message;
        }
    }

    private Task? _refreshing;
    private DateTimeOffset _triedAt = DateTimeOffset.MinValue;

    /// <summary>How long installs go by the copy here after Modgrade couldn't be reached, instead of waiting for it each time.</summary>
    private static readonly TimeSpan TryAgainAfter = TimeSpan.FromMinutes(5);

    /// <summary>How long the first download may take, when there's no copy here to go by: Modgrade can take 15 seconds to answer.</summary>
    private static readonly TimeSpan FirstPatience = TimeSpan.FromSeconds(45);

    /// <summary>
    /// <see cref="RefreshIfStaleAsync"/> for installs, of which many can run at once: they wait for the same download.
    /// Discover asks for it as it opens, so it's usually there by the time something is installed.
    /// </summary>
    public Task EnsureFreshAsync(CancellationToken ct)
    {
        Task refreshing;
        lock (_gate)
        {
            if (_refreshing is not { IsCompleted: false })
            {
                if (LastChecked is { } at && DateTimeOffset.Now - at < RefreshAfter) return Task.CompletedTask;
                if (DateTimeOffset.Now - _triedAt < TryAgainAfter) return Task.CompletedTask;
                _triedAt = DateTimeOffset.Now;
                var patience = File.Exists(ListFile) ? (TimeSpan?)null : FirstPatience;
                _refreshing = Task.Run(() => RefreshIfStaleAsync(CancellationToken.None, patience), CancellationToken.None);
            }
            refreshing = _refreshing;
        }
        return refreshing.WaitAsync(ct);
    }

    /// <summary>What the list says about a project on a platform, or about a file by its SHA-1. Null when it's on neither.</summary>
    public FlaggedProject? Find(ModSource source, string? projectId, string? sha1)
    {
        if (Load() is not { } list) return null;
        if (projectId is { Length: > 0 } && list.WholeProjects.TryGetValue((source, projectId), out var project)
            || sha1 is { Length: > 0 } && list.Files.TryGetValue(sha1, out project))
            return new FlaggedProject(project.Title, project.Url, project.Does);
        return null;
    }

    /// <summary>Whether there's a list here to check against.</summary>
    public bool IsAvailable => Load() is not null;

    /// <summary>
    /// The instance's files with malware: its mods (on or off), resource packs, shaders and worlds' data packs. Only
    /// the file here is read; nothing is sent anywhere.
    /// </summary>
    public IReadOnlyList<MalwareMatch> Check(Instance instance, CancellationToken ct = default)
    {
        if (Load() is not { } list) return Array.Empty<MalwareMatch>();
        var matches = new List<MalwareMatch>();
        var mods = ModInstaller.LoadIndex(instance);
        var content = ModInstaller.LoadContentIndex(instance);

        foreach (var path in Files(instance))
        {
            ct.ThrowIfCancellationRequested();
            var record = RecordOf(instance, path, mods, content);
            if (record is not null && list.WholeProjects.TryGetValue((record.Source, record.ProjectId), out var project))
            {
                matches.Add(new MalwareMatch(path, project.Title, project.Url));
                continue;
            }
            string sha1;
            try { sha1 = HashOf(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            if (list.Files.TryGetValue(sha1, out project)) matches.Add(new MalwareMatch(path, project.Title, project.Url));
        }
        return matches;
    }

    /// <summary>Deletes the files found, and Modal's records of them.</summary>
    public static async Task RemoveAsync(Instance instance, IEnumerable<MalwareMatch> matches)
    {
        var game = Path.GetFullPath(instance.GameDirectory);
        var mods = Path.GetFullPath(instance.ModsDirectory);
        var modNames = new List<string>();
        var contentKeys = new List<string>();
        foreach (var match in matches)
        {
            var full = Path.GetFullPath(match.Path);
            if (!full.StartsWith(game + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue; // only the instance's own
            if (File.Exists(full)) File.Delete(full);
            if (Path.GetDirectoryName(full) is { } dir && string.Equals(dir, mods, StringComparison.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(full);
                modNames.Add(name.EndsWith(InstalledModsService.DisabledSuffix, StringComparison.OrdinalIgnoreCase) ? name[..^InstalledModsService.DisabledSuffix.Length] : name);
            }
            else contentKeys.Add(Path.GetRelativePath(game, full).Replace('\\', '/'));
        }
        if (modNames.Count > 0) await ModInstaller.UpdateIndexAsync(instance, index => { foreach (var n in modNames) index.Remove(n); });
        if (contentKeys.Count > 0)
            await ModInstaller.UpdateContentIndexAsync(instance, index =>
            {
                foreach (var key in contentKeys)
                    foreach (var k in index.Keys.Where(k => string.Equals(k.Replace('\\', '/'), key, StringComparison.OrdinalIgnoreCase)).ToList())
                        index.Remove(k);
            });
    }

    // ------------------------------------------------------------------ the instance's files

    private static IEnumerable<string> Files(Instance instance)
    {
        var game = instance.GameDirectory;
        foreach (var path in FilesIn(instance.ModsDirectory))
            if (path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".jar" + InstalledModsService.DisabledSuffix, StringComparison.OrdinalIgnoreCase))
                yield return path;
        foreach (var folder in new[] { "resourcepacks", "shaderpacks", "datapacks", "plugins" })
            foreach (var path in FilesIn(Path.Combine(game, folder))) yield return path;
        if (Directory.Exists(instance.SavesDirectory))
        {
            string[] worlds;
            try { worlds = Directory.GetDirectories(instance.SavesDirectory); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { yield break; }
            foreach (var world in worlds)
                foreach (var path in FilesIn(Path.Combine(world, "datapacks"))) yield return path;
        }
    }

    private static IEnumerable<string> FilesIn(string folder)
    {
        if (!Directory.Exists(folder)) return Array.Empty<string>();
        try { return Directory.GetFiles(folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
    }

    private static ModRecord? RecordOf(Instance instance, string path, Dictionary<string, ModRecord> mods, Dictionary<string, ModRecord> content)
    {
        var name = Path.GetFileName(path);
        if (string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), Path.GetFullPath(instance.ModsDirectory), StringComparison.OrdinalIgnoreCase))
        {
            if (name.EndsWith(InstalledModsService.DisabledSuffix, StringComparison.OrdinalIgnoreCase)) name = name[..^InstalledModsService.DisabledSuffix.Length];
            return mods.TryGetValue(name, out var mod) ? mod : null;
        }
        var key = Path.GetRelativePath(instance.GameDirectory, path).Replace('\\', '/');
        foreach (var (k, record) in content)
            if (string.Equals(k.Replace('\\', '/'), key, StringComparison.OrdinalIgnoreCase)) return record;
        return null;
    }

    /// <summary>Files already hashed, by path, while their size and time stay the same (a start reads hundreds).</summary>
    private static readonly ConcurrentDictionary<string, (long Length, DateTime Written, string Sha1)> Hashes = new(StringComparer.OrdinalIgnoreCase);

    private static string HashOf(string path)
    {
        var info = new FileInfo(path);
        if (Hashes.TryGetValue(path, out var known) && known.Length == info.Length && known.Written == info.LastWriteTimeUtc) return known.Sha1;
        var sha1 = Hashing.Sha1File(path);
        Hashes[path] = (info.Length, info.LastWriteTimeUtc, sha1);
        return sha1;
    }

    // ------------------------------------------------------------------ the list

    private sealed record Project(string Title, string Url, string? Does);

    private sealed record Parsed(Dictionary<string, Project> Files, Dictionary<(ModSource, string), Project> WholeProjects, int Projects);

    private Parsed? Load()
    {
        lock (_gate)
        {
            if (_parsed is not null) return _parsed;
            try
            {
                if (File.Exists(ListFile)) _parsed = Parse(File.ReadAllText(ListFile));
            }
            catch (IOException) { }
            return _parsed;
        }
    }

    private static Parsed? Parse(string json)
    {
        JsonNode? root;
        try { root = JsonNode.Parse(json); }
        catch (System.Text.Json.JsonException) { return null; }
        if (root?["projects"] is not JsonArray projects) return null;

        var files = new Dictionary<string, Project>(StringComparer.OrdinalIgnoreCase);
        var whole = new Dictionary<(ModSource, string), Project>();
        foreach (var node in projects)
        {
            if (node is null) continue;
            var title = Text(node["title"]) ?? Text(node["slug"]) ?? "A project";
            var url = Text(node["url"]) ?? "https://modgrade.com/";
            if (!url.StartsWith("https://modgrade.com/", StringComparison.OrdinalIgnoreCase)) url = "https://modgrade.com/"; // only ever a link to Modgrade
            var project = new Project(title, url, Brief(Text(node["does"])));

            if (node["affected_files"] is JsonArray affected)
                foreach (var file in affected)
                    if (Text(file?["sha1"]) is { Length: 40 } sha1) files[sha1] = project;

            // A project that is malware as a whole: every file of it, on each site it has malware on. And a modpack with
            // malware in it, which the list has no files of (its own are in the entry of the mod it ships).
            if (Text(node["malware_scope"]) != "project" && Text(node["type"]) != "modpack") continue;
            foreach (var (site, source) in new[] { ("modrinth", ModSource.Modrinth), ("curseforge", ModSource.CurseForge) })
                if (node["platforms"]?[site] is JsonObject platform && platform["has_malware"]?.GetValue<bool>() == true && Text(platform["id"]) is { Length: > 0 } id)
                    whole[(source, id)] = project;
        }
        return new Parsed(files, whole, projects.Count);
    }

    /// <summary>
    /// Modgrade's words on what it does, as one short sentence: they start in the middle of one ("downloads and runs
    /// hidden code"). Longer accounts of how it was found out are left to its page.
    /// </summary>
    private static string? Brief(string? does)
    {
        does = does?.Trim();
        if (does is not { Length: > 0 } || !char.IsLower(does[0])) return null;
        var end = does.IndexOf(". ", StringComparison.Ordinal);
        if (end > 0) does = does[..end];
        return does.Length > 240 ? null : char.ToUpperInvariant(does[0]) + does[1..].TrimEnd('.') + ".";
    }

    /// <summary>A JSON value as text: a string, or a number (CurseForge's ids are numbers).</summary>
    private static string? Text(JsonNode? node) => node is JsonValue value
        ? value.TryGetValue<string>(out var s) ? s : value.TryGetValue<long>(out var n) ? n.ToString(System.Globalization.CultureInfo.InvariantCulture) : null
        : null;

    private string? ReadEtag()
    {
        try { return File.Exists(StampFile) ? File.ReadLines(StampFile).Skip(1).FirstOrDefault() : null; }
        catch (IOException) { return null; }
    }

    private static System.Net.Http.Headers.EntityTagHeaderValue? EntityTagHeaderValue(string etag) =>
        System.Net.Http.Headers.EntityTagHeaderValue.TryParse(etag, out var tag) ? tag : null;

    private void WriteStamp(string? etag)
    {
        Directory.CreateDirectory(_folder);
        AtomicFile.WriteAllBytes(StampFile, System.Text.Encoding.UTF8.GetBytes(DateTimeOffset.Now.ToString("o") + "\n" + (etag ?? "")));
    }
}
