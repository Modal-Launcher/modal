using System.Net;
using System.Text.Json.Nodes;
using Modal.Core.Loaders;
using Modal.Core.Net;

namespace Modal.Core.Mods;

/// <summary>
/// CurseForge Core API (https://docs.curseforge.com). Every request needs a personal API key from
/// https://console.curseforge.com, which the player pastes into Modal.
/// </summary>
public sealed class CurseForgeClient : IModProvider, IProjectDetailsProvider
{
    private const string Api = "https://api.curseforge.com/v1";
    private const int MinecraftGameId = 432;

    /// <summary>CurseForge's classId (top-level category) for each content type in the Minecraft game.</summary>
    public static int ClassId(ContentType type) => type switch
    {
        ContentType.Mod => 6,
        ContentType.ResourcePack => 12,
        ContentType.World => 17,
        ContentType.Shader => 6552,
        ContentType.DataPack => 6945,
        ContentType.Modpack => 4471,
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    private static string WebSection(ContentType type) => type switch
    {
        ContentType.ResourcePack => "texture-packs",
        ContentType.World => "worlds",
        ContentType.Shader => "shaders",
        ContentType.DataPack => "data-packs",
        ContentType.Modpack => "modpacks",
        _ => "mc-mods",
    };

    private readonly Func<string?> _apiKey;

    public CurseForgeClient(Func<string?> apiKey)
    {
        _apiKey = apiKey;
    }

    public ModSource Source => ModSource.CurseForge;

    public bool IsAvailable => !string.IsNullOrWhiteSpace(_apiKey());

    /// <summary>
    /// CurseForge's modLoaderType. Quilt instances search Fabric mods because almost every Quilt-compatible
    /// mod is published as a Fabric mod on CurseForge.
    /// </summary>
    public static int? LoaderId(LoaderType loader) => loader switch
    {
        LoaderType.Forge => 1,
        LoaderType.Fabric or LoaderType.Quilt => 4,
        LoaderType.NeoForge => 6,
        _ => null,
    };

    /// <summary>Checks a key without saving it. Returns null when valid, otherwise a reason.</summary>
    public static async Task<string?> ValidateKeyAsync(string key, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{Api}/games/{MinecraftGameId}");
        request.Headers.Add("x-api-key", key.Trim());
        try
        {
            using var response = await ModalHttp.Client.SendAsync(request, ct);
            if (response.IsSuccessStatusCode) return null;
            return response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized
                ? "CurseForge didn't accept that key. Double-check you copied the whole thing."
                : $"CurseForge returned {(int)response.StatusCode}. Try again in a moment.";
        }
        catch (HttpRequestException)
        {
            return "Couldn't reach CurseForge. Check your internet connection.";
        }
    }

    public async Task<ModSearchPage> SearchAsync(ModSearchQuery query, CancellationToken ct = default)
    {
        var sortField = query.Sort switch
        {
            ModSort.Downloads => 6,  // TotalDownloads
            ModSort.Updated => 3,    // LastUpdated
            ModSort.Newest => 11,    // ReleasedDate
            _ => string.IsNullOrWhiteSpace(query.Text) ? 2 : 1, // Popularity, or Featured when searching
        };

        var url = $"{Api}/mods/search?gameId={MinecraftGameId}&classId={ClassId(query.Type)}" +
                  $"&searchFilter={Uri.EscapeDataString(query.Text ?? "")}" +
                  $"&sortField={sortField}&sortOrder=desc&index={query.Offset}&pageSize={query.Limit}";
        if (!string.IsNullOrEmpty(query.GameVersion)) url += "&gameVersion=" + Uri.EscapeDataString(query.GameVersion);
        var filters = query.Filters ?? new SearchFilters();
        if (query.Type == ContentType.Mod && query.Loader is { } loader && LoaderId(loader) is { } loaderId)
        {
            url += "&modLoaderType=" + loaderId;
        }
        else
        {
            var ids = filters.Loaders.Select(LoaderId).OfType<int>().Distinct().ToList();
            if (ids.Count == 1) url += "&modLoaderType=" + ids[0];
            else if (ids.Count > 1) url += "&modLoaderTypes=" + Uri.EscapeDataString("[" + string.Join(",", ids.Take(5)) + "]");
        }
        // CurseForge takes up to 10 categories, and returns projects in any of them.
        var categories = filters.Tags.SelectMany(g => g.Values).Distinct().Take(10).ToList();
        if (categories.Count == 1) url += "&categoryId=" + Uri.EscapeDataString(categories[0]);
        else if (categories.Count > 1) url += "&categoryIds=" + Uri.EscapeDataString("[" + string.Join(",", categories) + "]");

        var json = await GetAsync(url, ct);
        var hits = json?["data"]?.AsArray().Select(m => ToHit(m!, query.Type)).ToList() ?? new List<ModSearchHit>();
        var total = json?["pagination"]?["totalCount"]?.GetValue<int>() ?? hits.Count;
        return new ModSearchPage(hits, Math.Min(total, 10000)); // the API can't page past 10k results
    }

    private readonly Dictionary<int, Task<IReadOnlyList<CurseForgeCategory>>> _categories = new();

    /// <summary>The categories (and their sub-categories) of one kind of content. Fetched once per run.</summary>
    public Task<IReadOnlyList<CurseForgeCategory>> GetCategoriesAsync(ContentType type)
    {
        var classId = ClassId(type);
        lock (_categories)
        {
            if (!_categories.TryGetValue(classId, out var task) || task.IsFaulted)
                _categories[classId] = task = FetchCategoriesAsync(classId);
            return task;
        }
    }

    private async Task<IReadOnlyList<CurseForgeCategory>> FetchCategoriesAsync(int classId)
    {
        var json = await GetAsync($"{Api}/categories?gameId={MinecraftGameId}&classId={classId}", CancellationToken.None);
        return json?["data"]?.AsArray()
            .Where(c => c?["isClass"]?.GetValue<bool>() != true)
            .Select(c => new CurseForgeCategory(
                c!["id"]!.GetValue<int>(),
                c["name"]?.GetValue<string>() ?? "",
                c["iconUrl"]?.GetValue<string>(),
                c["parentCategoryId"]?.GetValue<int>() ?? classId,
                classId))
            .Where(c => c.Name.Length > 0)
            .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToList() ?? new List<CurseForgeCategory>();
    }

    public async Task<ModProject> GetProjectAsync(string projectId, CancellationToken ct = default)
    {
        var mod = (await GetAsync($"{Api}/mods/{projectId}", ct))?["data"]
                  ?? throw new ModPlatformException("That CurseForge project no longer exists.");
        return new ModProject(ModSource.CurseForge, projectId, mod["name"]?.GetValue<string>() ?? projectId,
            mod["logo"]?["thumbnailUrl"]?.GetValue<string>(), WebUrl(mod));
    }

    public async Task<ModFile?> GetBestFileAsync(string projectId, string gameVersion, LoaderType loader, ContentType type,
        CancellationToken ct = default)
    {
        // An empty game version means "any version" (used as a fallback for packs and worlds).
        var url = $"{Api}/mods/{projectId}/files?pageSize=50";
        if (!string.IsNullOrEmpty(gameVersion)) url += "&gameVersion=" + Uri.EscapeDataString(gameVersion);
        if (type == ContentType.Mod && LoaderId(loader) is { } loaderId) url += "&modLoaderType=" + loaderId;

        var files = (await GetAsync(url, ct))?["data"]?.AsArray().Where(f => f is not null).Select(f => f!).ToList();
        if (files is null || files.Count == 0) return null;

        var best = files
            .OrderBy(f => f["releaseType"]?.GetValue<int>() ?? 3) // 1 release, 2 beta, 3 alpha
            .ThenByDescending(f => DateTimeOffset.TryParse(f["fileDate"]?.GetValue<string>(), out var d) ? d : DateTimeOffset.MinValue)
            .First();

        var project = await GetProjectAsync(projectId, ct);
        return ToModFile(best, projectId, project.WebUrl);
    }

    public async Task<ModFile?> GetFileAsync(string projectId, string versionId, CancellationToken ct = default)
    {
        var file = (await GetAsync($"{Api}/mods/{projectId}/files/{versionId}", ct))?["data"];
        if (file is null) return null;
        var project = await GetProjectAsync(projectId, ct);
        return ToModFile(file, projectId, project.WebUrl);
    }

    public async Task<ProjectDetails> GetDetailsAsync(string projectId, ContentType type, CancellationToken ct = default)
    {
        var modTask = GetAsync($"{Api}/mods/{projectId}", ct);
        var descriptionTask = GetAsync($"{Api}/mods/{projectId}/description", ct);
        var mod = (await modTask)?["data"] ?? throw new ModPlatformException("That CurseForge project no longer exists.");
        string html;
        try { html = (await descriptionTask)?["data"]?.GetValue<string>() ?? ""; }
        catch (ModPlatformException) { html = ""; }

        var links = new List<ProjectLink>();
        void Link(string label, string? url)
        {
            if (!string.IsNullOrWhiteSpace(url)) links.Add(new ProjectLink(label, url));
        }
        Link("Source code", mod["links"]?["sourceUrl"]?.GetValue<string>());
        Link("Issues", mod["links"]?["issuesUrl"]?.GetValue<string>());
        Link("Wiki", mod["links"]?["wikiUrl"]?.GetValue<string>());

        var gallery = mod["screenshots"]?.AsArray()
            .Where(s => s?["url"] is not null)
            .Select(s => new GalleryImage(
                s!["url"]!.GetValue<string>(),
                s["thumbnailUrl"]?.GetValue<string>() ?? s["url"]!.GetValue<string>(),
                s["title"]?.GetValue<string>(),
                s["description"]?.GetValue<string>()))
            .ToList() ?? new List<GalleryImage>();

        var authors = mod["authors"]?.AsArray()
            .Select(a => new ProjectMember(a?["name"]?.GetValue<string>() ?? "", "Author", null))
            .Where(a => a.Name.Length > 0).ToList() ?? new List<ProjectMember>();

        // latestFilesIndexes says which versions and loaders the newest files target.
        var indexes = mod["latestFilesIndexes"]?.AsArray() ?? new JsonArray();
        var gameVersions = indexes.Select(i => i?["gameVersion"]?.GetValue<string>() ?? "").Where(v => v.Length > 0)
            .Distinct().OrderByDescending(v => v, VersionComparer).ToList();
        var loaders = indexes.Select(i => i?["modLoader"]?.GetValue<int>() switch
            {
                1 => "Forge", 4 => "Fabric", 5 => "Quilt", 6 => "NeoForge", _ => null,
            })
            .OfType<string>().Distinct().ToList();

        return new ProjectDetails(
            ModSource.CurseForge,
            type,
            projectId,
            mod["name"]?.GetValue<string>() ?? projectId,
            mod["summary"]?.GetValue<string>() ?? "",
            mod["logo"]?["thumbnailUrl"]?.GetValue<string>(),
            html,
            BodyIsHtml: true,
            authors.FirstOrDefault()?.Name ?? "",
            (long)(mod["downloadCount"]?.GetValue<double>() ?? 0),
            mod["thumbsUpCount"]?.GetValue<long>() ?? 0,
            DateTimeOffset.TryParse(mod["dateReleased"]?.GetValue<string>() ?? mod["dateCreated"]?.GetValue<string>(), out var created) ? created : null,
            DateTimeOffset.TryParse(mod["dateModified"]?.GetValue<string>(), out var modified) ? modified : null,
            mod["categories"]?.AsArray().Select(c => c?["name"]?.GetValue<string>() ?? "").Where(c => c.Length > 0).ToList() ?? new List<string>(),
            loaders,
            gameVersions,
            null,
            links,
            gallery,
            authors,
            WebUrl(mod, type),
            null);
    }

    public async Task<IReadOnlyList<ProjectVersion>> GetVersionsAsync(string projectId, CancellationToken ct = default)
    {
        // CurseForge pages its file list 50 at a time; take up to 500 files (the newest ones).
        const int page = 50, max = 500;
        var files = new List<JsonNode>();
        for (var index = 0; index < max; index += page)
        {
            var batch = (await GetAsync($"{Api}/mods/{projectId}/files?pageSize={page}&index={index}", ct))?["data"]?.AsArray();
            if (batch is null) break;
            files.AddRange(batch.Where(f => f is not null).Select(f => f!));
            if (batch.Count < page) break;
        }

        var loaderNames = new HashSet<string>(new[] { "Forge", "Fabric", "Quilt", "NeoForge" }, StringComparer.OrdinalIgnoreCase);
        return files.Select(f =>
        {
            var tags = f["gameVersions"]?.AsArray().Select(g => g?.GetValue<string>() ?? "").Where(g => g.Length > 0).ToList() ?? new List<string>();
            var dependencies = f["dependencies"]?.AsArray()
                .Where(d => d?["modId"] is not null)
                .Select(d => (Id: d!["modId"]!.GetValue<int>().ToString(), Relation: d["relationType"]?.GetValue<int>() ?? 0))
                .Where(d => d.Relation is 1 or 2 or 3 or 4 or 5 or 6)
                .Select(d => new VersionDependency(d.Id, d.Relation switch
                {
                    1 => DependencyKind.Embedded,
                    2 => DependencyKind.Optional,
                    4 => DependencyKind.Optional, // Tool: informational, not auto-installed
                    5 => DependencyKind.Incompatible,
                    6 => DependencyKind.Optional, // Include: informational, not auto-installed
                    _ => DependencyKind.Required,
                }))
                .DistinctBy(d => d.ProjectId)
                .ToList();
            return new ProjectVersion(
                f["id"]!.GetValue<int>().ToString(),
                f["displayName"]?.GetValue<string>() ?? f["fileName"]?.GetValue<string>() ?? "",
                (f["releaseType"]?.GetValue<int>() ?? 1) switch { 2 => "beta", 3 => "alpha", _ => "release" },
                tags.Where(t => char.IsDigit(t[0])).OrderByDescending(t => t, VersionComparer).ToList(),
                tags.Where(loaderNames.Contains).ToList(),
                DateTimeOffset.TryParse(f["fileDate"]?.GetValue<string>(), out var d) ? d : null,
                (long)(f["downloadCount"]?.GetValue<double>() ?? 0),
                f["fileName"]?.GetValue<string>(),
                f["fileLength"]?.GetValue<long>() ?? 0,
                null,
                null,
                dependencies);
        }).OrderByDescending(v => v.Published ?? DateTimeOffset.MinValue).ToList();
    }

    public async Task<string?> GetChangelogAsync(string projectId, string versionId, CancellationToken ct = default)
    {
        var html = (await GetAsync($"{Api}/mods/{projectId}/files/{versionId}/changelog", ct))?["data"]?.GetValue<string>();
        return string.IsNullOrWhiteSpace(html) ? null : html;
    }

    /// <summary>The project at a web address's slug ("jei" in curseforge.com/minecraft/mc-mods/jei), or null.</summary>
    public async Task<ModSearchHit?> FindBySlugAsync(string slug, ContentType type, CancellationToken ct = default)
    {
        var json = await GetAsync($"{Api}/mods/search?gameId={MinecraftGameId}&classId={ClassId(type)}&slug={Uri.EscapeDataString(slug)}", ct);
        return json?["data"]?.AsArray().Where(m => m is not null).Select(m => ToHit(m!, type)).FirstOrDefault();
    }

    public async Task<IReadOnlyList<ModSearchHit>> GetProjectsAsync(IReadOnlyList<string> projectIds, CancellationToken ct = default)
    {
        var ids = projectIds.Select(id => int.TryParse(id, out var n) ? n : (int?)null).OfType<int>().ToList();
        if (ids.Count == 0) return Array.Empty<ModSearchHit>();
        var json = await PostAsync($"{Api}/mods", new JsonObject { ["modIds"] = new JsonArray(ids.Select(i => (JsonNode)i).ToArray()) }, ct);
        return json?["data"]?.AsArray().Where(m => m is not null)
            .Select(m => ToHit(m!, (m!["classId"]?.GetValue<int>() ?? 6) switch
            {
                12 => ContentType.ResourcePack,
                17 => ContentType.World,
                6552 => ContentType.Shader,
                6945 => ContentType.DataPack,
                4471 => ContentType.Modpack,
                _ => ContentType.Mod,
            }))
            .ToList() ?? new List<ModSearchHit>();
    }

    /// <summary>
    /// Many files at once, by id (a modpack's manifest lists its mods this way). A file's download address is
    /// null when its author only allows downloads from CurseForge's own site.
    /// </summary>
    public async Task<IReadOnlyList<CurseForgeFile>> GetFilesAsync(IReadOnlyList<int> fileIds, CancellationToken ct = default)
    {
        var files = new List<CurseForgeFile>();
        foreach (var chunk in fileIds.Distinct().Chunk(500))
        {
            var json = await PostAsync($"{Api}/mods/files", new JsonObject { ["fileIds"] = new JsonArray(chunk.Select(i => (JsonNode)i).ToArray()) }, ct);
            foreach (var f in json?["data"]?.AsArray() ?? new JsonArray())
            {
                if (f?["id"] is null || f["modId"] is null || f["fileName"]?.GetValue<string>() is not { } name) continue;
                files.Add(new CurseForgeFile(
                    f["modId"]!.GetValue<int>().ToString(),
                    f["id"]!.GetValue<int>().ToString(),
                    name,
                    f["downloadUrl"]?.GetValue<string>(),
                    f["hashes"]?.AsArray().FirstOrDefault(h => h?["algo"]?.GetValue<int>() == 1)?["value"]?.GetValue<string>(),
                    f["fileLength"]?.GetValue<long>() ?? 0,
                    f["displayName"]?.GetValue<string>()));
            }
        }
        return files;
    }

    /// <summary>Orders "1.21.10" after "1.21.9" (numeric parts compared as numbers).</summary>
    private static readonly IComparer<string> VersionComparer = Comparer<string>.Create((a, b) =>
    {
        var pa = a.Split('.', '-');
        var pb = b.Split('.', '-');
        for (var i = 0; i < Math.Max(pa.Length, pb.Length); i++)
        {
            var sa = i < pa.Length ? pa[i] : "";
            var sb = i < pb.Length ? pb[i] : "";
            var c = int.TryParse(sa, out var na) && int.TryParse(sb, out var nb) ? na.CompareTo(nb) : string.CompareOrdinal(sa, sb);
            if (c != 0) return c;
        }
        return 0;
    });

    private static ModSearchHit ToHit(JsonNode m, ContentType type) => new(
        ModSource.CurseForge,
        m["id"]!.GetValue<int>().ToString(),
        m["slug"]?.GetValue<string>() ?? "",
        m["name"]?.GetValue<string>() ?? "",
        m["summary"]?.GetValue<string>() ?? "",
        m["authors"]?.AsArray().FirstOrDefault()?["name"]?.GetValue<string>() ?? "",
        m["logo"]?["thumbnailUrl"]?.GetValue<string>(),
        (long)(m["downloadCount"]?.GetValue<double>() ?? 0),
        DateTimeOffset.TryParse(m["dateModified"]?.GetValue<string>(), out var d) ? d : null,
        m["categories"]?.AsArray().Select(c => c?["name"]?.GetValue<string>() ?? "").Where(c => c.Length > 0).Take(3).ToList()
            ?? new List<string>(),
        WebUrl(m, type),
        type);

    private static ModFile ToModFile(JsonNode f, string projectId, string projectUrl)
    {
        var deps = f["dependencies"]?.AsArray()
            .Where(d => d?["relationType"]?.GetValue<int>() == 3) // RequiredDependency
            .Select(d => new ModDependency(d!["modId"]!.GetValue<int>().ToString(), null))
            .ToList() ?? new List<ModDependency>();

        var sha1 = f["hashes"]?.AsArray().FirstOrDefault(h => h?["algo"]?.GetValue<int>() == 1)?["value"]?.GetValue<string>();
        var fileId = f["id"]!.GetValue<int>().ToString();

        return new ModFile(
            ModSource.CurseForge,
            projectId,
            fileId,
            f["displayName"]?.GetValue<string>() ?? "",
            f["fileName"]!.GetValue<string>(),
            f["downloadUrl"]?.GetValue<string>(), // null when the author disabled third-party downloads
            sha1,
            f["fileLength"]?.GetValue<long>() ?? 0,
            deps,
            $"{projectUrl}/files/{fileId}");
    }

    private static string WebUrl(JsonNode mod, ContentType type = ContentType.Mod)
        => mod["links"]?["websiteUrl"]?.GetValue<string>()
           ?? $"https://www.curseforge.com/minecraft/{WebSection(type)}/{mod["slug"]?.GetValue<string>()}";

    private Task<JsonNode?> GetAsync(string url, CancellationToken ct) => SendAsync(HttpMethod.Get, url, null, ct);

    private Task<JsonNode?> PostAsync(string url, JsonNode body, CancellationToken ct) => SendAsync(HttpMethod.Post, url, body, ct);

    private async Task<JsonNode?> SendAsync(HttpMethod method, string url, JsonNode? body, CancellationToken ct)
    {
        var key = _apiKey();
        if (string.IsNullOrWhiteSpace(key))
            throw new ModPlatformException("Add a CurseForge API key to browse CurseForge.");

        using var request = new HttpRequestMessage(method, url);
        request.Headers.Add("x-api-key", key);
        if (body is not null)
            request.Content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json");
        try
        {
            using var response = await ModalHttp.Client.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
                throw new ModPlatformException("CurseForge rejected the API key. You can update it in Settings.");
            await ModalHttp.EnsureSuccessAsync(response, ct);
            return JsonNode.Parse(await response.Content.ReadAsStringAsync(ct));
        }
        catch (HttpRequestException ex)
        {
            throw new ModPlatformException("Couldn't reach CurseForge. Check your internet connection.", ex);
        }
    }
}
