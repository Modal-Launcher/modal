using System.Text.Json;
using System.Text.Json.Nodes;
using Modal.Core.Loaders;
using Modal.Core.Net;

namespace Modal.Core.Mods;

/// <summary>Modrinth API v2 (https://docs.modrinth.com). No key required.</summary>
public sealed class ModrinthClient : IModProvider, IProjectDetailsProvider
{
    private const string Api = "https://api.modrinth.com/v2";

    public ModSource Source => ModSource.Modrinth;

    public bool IsAvailable => true;

    /// <summary>Quilt runs Fabric mods, so Quilt instances accept both.</summary>
    public static string[] LoaderNames(LoaderType loader) => loader switch
    {
        LoaderType.Fabric => new[] { "fabric" },
        LoaderType.Quilt => new[] { "quilt", "fabric" },
        LoaderType.Forge => new[] { "forge" },
        LoaderType.NeoForge => new[] { "neoforge" },
        _ => Array.Empty<string>(),
    };

    /// <summary>Modrinth's project_type for each content type. Modrinth has no worlds.</summary>
    public static string? ProjectType(ContentType type) => type switch
    {
        ContentType.Mod => "mod",
        ContentType.ResourcePack => "resourcepack",
        ContentType.DataPack => "datapack",
        ContentType.Shader => "shader",
        ContentType.Modpack => "modpack",
        ContentType.Plugin => "plugin",
        _ => null,
    };

    public static bool Supports(ContentType type) => ProjectType(type) is not null;

    /// <summary>The content type for Modrinth's project_type (plugins and anything unknown count as mods).</summary>
    public static ContentType TypeOf(string? projectType) => projectType switch
    {
        "resourcepack" => ContentType.ResourcePack,
        "datapack" => ContentType.DataPack,
        "shader" => ContentType.Shader,
        "modpack" => ContentType.Modpack,
        "plugin" => ContentType.Plugin,
        _ => ContentType.Mod,
    };

    /// <summary>
    /// The "loaders" a file must list to fit an instance: the mod loader for mods, "minecraft" for resource
    /// packs and "datapack" for data packs. Shaders are tagged with their shader mod (Iris, OptiFine…), which
    /// Modal doesn't track, so they aren't filtered.
    /// </summary>
    private static string[] FileLoaders(ContentType type, LoaderType loader) => type switch
    {
        ContentType.Mod => LoaderNames(loader),
        ContentType.ResourcePack => new[] { "minecraft" },
        ContentType.DataPack => new[] { "datapack" },
        _ => Array.Empty<string>(),
    };

    /// <summary>
    /// Whether a search hit belongs in the listing of <paramref name="requestedType"/>. Modrinth's project_type filter
    /// matches every kind of file a project has, so Performized (a modpack that also has a mod file) turns up among
    /// mods, and a modpack listing can hold a mod. Modpacks never mix with the rest: one becomes a new instance, the
    /// others go into one. Other overlaps are real (Aurora Enhanced is a mod, a resource pack and a shader) and stay.
    /// The hit's project_type is its main kind, the one Modrinth files it under.
    /// </summary>
    private static bool Belongs(JsonNode? hit, string requestedType)
        => hit?["project_type"]?.GetValue<string>() is not { } reported || (reported == "modpack") == (requestedType == "modpack");

    public async Task<ModSearchPage> SearchAsync(ModSearchQuery query, CancellationToken ct = default)
    {
        var projectType = ProjectType(query.Type)
                          ?? throw new ModPlatformException($"Modrinth doesn't host {ContentTypes.Noun(query.Type, 2)}. Try CurseForge.");
        var facets = new List<string[]> { new[] { "project_type:" + projectType } };
        var filters = query.Filters ?? new SearchFilters();
        var loaders = query.Type == ContentType.Plugin ? query.Platforms?.ToArray() ?? PluginPlatforms
            : query.Type == ContentType.Mod && query.Loader is { } loader
            ? LoaderNames(loader)
            : filters.Loaders.SelectMany(LoaderNames).Distinct().ToArray();
        if (loaders.Length > 0) facets.Add(loaders.Select(l => "categories:" + l).ToArray());
        if (!string.IsNullOrEmpty(query.GameVersion)) facets.Add(new[] { "versions:" + query.GameVersion });

        // Each group is one facet (any of its tags), or one facet per tag when all of them must apply.
        foreach (var group in filters.Tags.Where(g => g.Values.Count > 0))
        {
            if (group.MatchAll) facets.AddRange(group.Values.Select(v => new[] { "categories:" + v }));
            else facets.Add(group.Values.Select(v => "categories:" + v).ToArray());
        }
        if (filters.ClientSide) facets.Add(new[] { "client_side:required", "client_side:optional" });
        if (filters.ServerSide) facets.Add(new[] { "server_side:required", "server_side:optional" });
        if (filters.OpenSource) facets.Add(new[] { "open_source:true" });
        // Excluding: none of them (a facet each). Including: any one of them (one facet).
        if (filters.Disclosures.Count > 0)
        {
            if (filters.ExcludeDisclosures) facets.AddRange(filters.Disclosures.Select(d => new[] { "disclosure_types!=" + d }));
            else facets.Add(filters.Disclosures.Select(d => "disclosure_types:" + d).ToArray());
        }

        var index = query.Sort switch
        {
            ModSort.Downloads => "downloads",
            ModSort.Updated => "updated",
            ModSort.Newest => "newest",
            _ => "relevance",
        };

        var url = $"{Api}/search?query={Uri.EscapeDataString(query.Text ?? "")}" +
                  $"&facets={Uri.EscapeDataString(JsonSerializer.Serialize(facets))}" +
                  $"&index={index}&offset={query.Offset}&limit={query.Limit}";

        var json = await GetAsync(url, ct);
        var all = json?["hits"]?.AsArray();
        var hits = all?.Where(h => Belongs(h, projectType)).Select(h => new ModSearchHit(
            ModSource.Modrinth,
            h!["project_id"]!.GetValue<string>(),
            h["slug"]?.GetValue<string>() ?? "",
            h["title"]?.GetValue<string>() ?? "",
            h["description"]?.GetValue<string>() ?? "",
            h["author"]?.GetValue<string>() ?? "",
            NullIfEmpty(h["icon_url"]?.GetValue<string>()),
            h["downloads"]?.GetValue<long>() ?? 0,
            ParseDate(h["date_modified"]),
            h["display_categories"]?.AsArray().Select(c => c!.GetValue<string>())
                .Where(c => !IsLoaderTag(c)).ToList() ?? new List<string>(),
            $"https://modrinth.com/{projectType}/{h["slug"]?.GetValue<string>()}",
            query.Type
        )).ToList() ?? new List<ModSearchHit>();

        return new ModSearchPage(hits, json?["total_hits"]?.GetValue<int>() ?? hits.Count, all?.Count);
    }

    private static Task<IReadOnlyList<ModrinthTag>>? _tags;

    /// <summary>
    /// Modrinth's tags (categories, features, resolutions, performance impact) for every project type. Fetched once
    /// per run; a failed fetch is retried on the next call.
    /// </summary>
    public Task<IReadOnlyList<ModrinthTag>> GetTagsAsync()
    {
        var task = _tags ??= FetchTagsAsync();
        if (task.IsFaulted) task = _tags = FetchTagsAsync();
        return task;
    }

    private async Task<IReadOnlyList<ModrinthTag>> FetchTagsAsync()
    {
        var json = await GetAsync($"{Api}/tag/category", CancellationToken.None);
        return json?.AsArray()
            .Select(t => new ModrinthTag(t?["name"]?.GetValue<string>() ?? "", t?["project_type"]?.GetValue<string>() ?? "",
                t?["header"]?.GetValue<string>() ?? ""))
            .Where(t => t.Name.Length > 0)
            .ToList() ?? new List<ModrinthTag>();
    }

    public async Task<ModProject> GetProjectAsync(string projectId, CancellationToken ct = default)
    {
        var json = await GetAsync($"{Api}/project/{Uri.EscapeDataString(projectId)}", ct);
        if (json is null) throw new ModPlatformException("That Modrinth project no longer exists.");
        var type = json["project_type"]?.GetValue<string>() ?? "mod";
        return new ModProject(ModSource.Modrinth,
            json["id"]!.GetValue<string>(),
            json["title"]?.GetValue<string>() ?? projectId,
            NullIfEmpty(json["icon_url"]?.GetValue<string>()),
            $"https://modrinth.com/{type}/{json["slug"]?.GetValue<string>()}");
    }

    public Task<ModFile?> GetBestFileAsync(string projectId, string gameVersion, LoaderType loader, ContentType type,
        CancellationToken ct = default)
        => GetBestFileAsync(projectId, gameVersion, FileLoaders(type, loader), ct);

    /// <summary>
    /// The server software Modal runs takes plugins made for any of these (Paper runs Bukkit and Spigot plugins too).
    /// Without a server picked, Discover lists the plugins that work on one of them.
    /// </summary>
    public static readonly string[] PluginPlatforms = { "paper", "purpur", "spigot", "bukkit" };

    /// <summary>
    /// The newest file made for one of <paramref name="fileLoaders"/> (the first preferred) and the game version, releases
    /// preferred. No loaders: any file.
    /// </summary>
    public async Task<ModFile?> GetBestFileAsync(string projectId, string gameVersion, IReadOnlyList<string> fileLoaders,
        CancellationToken ct = default)
    {
        // An empty game version means "any version" (used as a fallback for packs and worlds).
        var url = $"{Api}/project/{Uri.EscapeDataString(projectId)}/version?include_changelog=false";
        if (!string.IsNullOrEmpty(gameVersion))
            url += $"&game_versions={Uri.EscapeDataString(JsonSerializer.Serialize(new[] { gameVersion }))}";
        if (fileLoaders.Count > 0) url += $"&loaders={Uri.EscapeDataString(JsonSerializer.Serialize(fileLoaders))}";

        var list = (await GetAsync(url, ct))?.AsArray().Where(v => v is not null).Select(v => v!).ToList() ?? new();
        if (list.Count == 0) return null;

        // Prefer the instance's own loader over a compatible one (quilt before fabric), then releases, then newest.
        var preferredLoader = fileLoaders.FirstOrDefault();
        var best = list
            .OrderByDescending(v => v["loaders"]?.AsArray().Any(l => l?.GetValue<string>() == preferredLoader) == true)
            .ThenBy(v => VersionTypeRank(v["version_type"]?.GetValue<string>()))
            .ThenByDescending(v => ParseDate(v["date_published"]) ?? DateTimeOffset.MinValue)
            .First();
        return ToModFile(best);
    }

    public async Task<ModFile?> GetFileAsync(string projectId, string versionId, CancellationToken ct = default)
    {
        var json = await GetAsync($"{Api}/version/{Uri.EscapeDataString(versionId)}", ct);
        if (json is null) return null;
        var fileProjectId = json["project_id"]?.GetValue<string>();
        if (fileProjectId is not null && !string.Equals(fileProjectId, projectId, StringComparison.Ordinal))
            return null;
        return ToModFile(json);
    }

    /// <summary>Many exact versions at once, by their ids. Ones Modrinth doesn't have (any more) are left out.</summary>
    public async Task<IReadOnlyList<ModFile>> GetFilesAsync(IReadOnlyCollection<string> versionIds, CancellationToken ct = default)
    {
        var files = new List<ModFile>();
        foreach (var ids in versionIds.Distinct().Chunk(100))
        {
            var json = await GetAsync($"{Api}/versions?ids={Uri.EscapeDataString(JsonSerializer.Serialize(ids))}", ct);
            foreach (var version in json as JsonArray ?? new JsonArray())
                if (version is not null && ToModFile(version) is { } file) files.Add(file);
        }
        return files;
    }

    private static ModFile? ToModFile(JsonNode version)
    {
        var files = version["files"]?.AsArray();
        var file = files?.FirstOrDefault(f => f?["primary"]?.GetValue<bool>() == true) ?? files?.FirstOrDefault();
        if (file is null) return null;

        var deps = version["dependencies"]?.AsArray()
            .Where(d => d?["dependency_type"]?.GetValue<string>() == "required" && d["project_id"] is not null)
            .Select(d => new ModDependency(d!["project_id"]!.GetValue<string>(), d["version_id"]?.GetValue<string>()))
            .ToList() ?? new List<ModDependency>();

        var projectId = version["project_id"]!.GetValue<string>();
        return new ModFile(
            ModSource.Modrinth,
            projectId,
            version["id"]!.GetValue<string>(),
            version["version_number"]?.GetValue<string>() ?? version["name"]?.GetValue<string>() ?? "",
            file["filename"]!.GetValue<string>(),
            file["url"]?.GetValue<string>(),
            file["hashes"]?["sha1"]?.GetValue<string>(),
            file["size"]?.GetValue<long>() ?? 0,
            deps,
            $"https://modrinth.com/project/{projectId}");
    }

    public async Task<ProjectDetails> GetDetailsAsync(string projectId, ContentType type, CancellationToken ct = default)
    {
        var projectTask = GetAsync($"{Api}/project/{Uri.EscapeDataString(projectId)}", ct);
        var membersTask = GetAsync($"{Api}/project/{Uri.EscapeDataString(projectId)}/members", ct);
        var json = await projectTask ?? throw new ModPlatformException("That Modrinth project no longer exists.");
        JsonNode? membersJson = null;
        try { membersJson = await membersTask; } catch (ModPlatformException) { /* the page works without the team */ }

        static IReadOnlyList<string> Strings(JsonNode? node)
            => node?.AsArray().Select(n => n?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToList() ?? new List<string>();

        var links = new List<ProjectLink>();
        void Link(string label, string? url)
        {
            if (!string.IsNullOrWhiteSpace(url)) links.Add(new ProjectLink(label, url));
        }
        Link("Source code", json["source_url"]?.GetValue<string>());
        Link("Issues", json["issues_url"]?.GetValue<string>());
        Link("Wiki", json["wiki_url"]?.GetValue<string>());
        Link("Discord", json["discord_url"]?.GetValue<string>());
        foreach (var d in json["donation_urls"]?.AsArray() ?? new JsonArray())
            Link(d?["platform"]?.GetValue<string>() is { Length: > 0 } p ? $"Donate ({p})" : "Donate", d?["url"]?.GetValue<string>());

        var gallery = json["gallery"]?.AsArray()
            .Where(g => g?["url"] is not null)
            .OrderByDescending(g => g!["featured"]?.GetValue<bool>() == true)
            .ThenBy(g => g!["ordering"]?.GetValue<long>() ?? 0)
            .Select(g => new GalleryImage(
                g!["raw_url"]?.GetValue<string>() ?? g["url"]!.GetValue<string>(),
                g["url"]!.GetValue<string>(),
                NullIfEmpty(g["title"]?.GetValue<string>()),
                NullIfEmpty(g["description"]?.GetValue<string>())))
            .ToList() ?? new List<GalleryImage>();

        var members = membersJson?.AsArray()
            .Select(m => new ProjectMember(
                m?["user"]?["username"]?.GetValue<string>() ?? "",
                m?["role"]?.GetValue<string>() ?? "",
                NullIfEmpty(m?["user"]?["avatar_url"]?.GetValue<string>()),
                m?["user"]?["id"]?.GetValue<string>()))
            .Where(m => m.Name.Length > 0)
            .ToList() ?? new List<ProjectMember>();

        var projectType = json["project_type"]?.GetValue<string>() ?? ProjectType(type) ?? "mod";
        var client = json["client_side"]?.GetValue<string>();
        var server = json["server_side"]?.GetValue<string>();
        var environment = type != ContentType.Mod ? null : (client, server) switch
        {
            ("required", "required") => "Client and server",
            ("required", "unsupported") or ("required", "optional") => "Client side",
            ("unsupported", "required") or ("optional", "required") => "Server side",
            ("optional", "optional") => "Client or server",
            _ => null,
        };

        return new ProjectDetails(
            ModSource.Modrinth,
            type,
            json["id"]!.GetValue<string>(),
            json["title"]?.GetValue<string>() ?? projectId,
            json["description"]?.GetValue<string>() ?? "",
            NullIfEmpty(json["icon_url"]?.GetValue<string>()),
            json["body"]?.GetValue<string>() ?? "",
            BodyIsHtml: false,
            members.FirstOrDefault(m => m.Role.Contains("owner", StringComparison.OrdinalIgnoreCase))?.Name ?? members.FirstOrDefault()?.Name ?? "",
            json["downloads"]?.GetValue<long>() ?? 0,
            json["followers"]?.GetValue<long>() ?? 0,
            ParseDate(json["published"]),
            ParseDate(json["updated"]),
            Strings(json["categories"]).Concat(Strings(json["additional_categories"])).Where(c => !IsLoaderTag(c)).Distinct().ToList(),
            Strings(json["loaders"]).Where(l => !IsLoaderTag(l)).ToList(),
            Strings(json["game_versions"]),
            LicenseName(json["license"]),
            links,
            gallery,
            members,
            $"https://modrinth.com/{projectType}/{json["slug"]?.GetValue<string>()}",
            environment,
            LicenseUrl(json["license"]));
    }

    /// <summary>"MIT License"; for one without a name, its id in words ("LicenseRef-All-Rights-Reserved": "All Rights Reserved").</summary>
    private static string? LicenseName(JsonNode? license)
    {
        if (NullIfEmpty(license?["name"]?.GetValue<string>()) is { } name) return name;
        const string custom = "LicenseRef-";
        var id = NullIfEmpty(license?["id"]?.GetValue<string>());
        if (id is null || !id.StartsWith(custom, StringComparison.OrdinalIgnoreCase)) return id;
        var words = id[custom.Length..].Replace('-', ' ').Trim();
        return words.Length == 0 || words.Equals("Unknown", StringComparison.OrdinalIgnoreCase) ? null : words;
    }

    /// <summary>The license's own page: the one the project gives, else the SPDX entry for a standard license.</summary>
    private static string? LicenseUrl(JsonNode? license)
    {
        if (NullIfEmpty(license?["url"]?.GetValue<string>()) is { } url && url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return url;
        var id = license?["id"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(id) || id.StartsWith("LicenseRef", StringComparison.OrdinalIgnoreCase)) return null;
        return $"https://spdx.org/licenses/{Uri.EscapeDataString(id)}.html";
    }

    public async Task<IReadOnlyList<ProjectVersion>> GetVersionsAsync(string projectId, CancellationToken ct = default)
    {
        // Changelogs come along so the versions tab can search them ("added sheep").
        var json = await GetAsync($"{Api}/project/{Uri.EscapeDataString(projectId)}/version?include_changelog=true", ct);
        return json?.AsArray().Where(v => v is not null).Select(v =>
        {
            var files = v!["files"]?.AsArray();
            var file = files?.FirstOrDefault(f => f?["primary"]?.GetValue<bool>() == true) ?? files?.FirstOrDefault();
            var dependencies = v["dependencies"]?.AsArray()
                .Where(d => d?["project_id"] is not null)
                .Select(d => new VersionDependency(d!["project_id"]!.GetValue<string>(), d["dependency_type"]?.GetValue<string>() switch
                {
                    "optional" => DependencyKind.Optional,
                    "incompatible" => DependencyKind.Incompatible,
                    "embedded" => DependencyKind.Embedded,
                    _ => DependencyKind.Required,
                }))
                .DistinctBy(d => d.ProjectId)
                .ToList();
            return new ProjectVersion(
                v["id"]!.GetValue<string>(),
                v["name"]?.GetValue<string>() is { Length: > 0 } n ? n : v["version_number"]?.GetValue<string>() ?? "",
                v["version_type"]?.GetValue<string>() ?? "release",
                v["game_versions"]?.AsArray().Select(g => g!.GetValue<string>()).ToList() ?? new List<string>(),
                v["loaders"]?.AsArray().Select(l => l!.GetValue<string>()).Where(l => !IsLoaderTag(l)).ToList() ?? new List<string>(),
                ParseDate(v["date_published"]),
                v["downloads"]?.GetValue<long>() ?? 0,
                file?["filename"]?.GetValue<string>(),
                file?["size"]?.GetValue<long>() ?? 0,
                v["version_number"]?.GetValue<string>(),
                NullIfEmpty(v["changelog"]?.GetValue<string>()),
                dependencies);
        }).ToList() ?? new List<ProjectVersion>();
    }

    public async Task<string?> GetChangelogAsync(string projectId, string versionId, CancellationToken ct = default)
    {
        var json = await GetAsync($"{Api}/version/{Uri.EscapeDataString(versionId)}", ct);
        return NullIfEmpty(json?["changelog"]?.GetValue<string>());
    }

    public async Task<IReadOnlyList<ModSearchHit>> GetProjectsAsync(IReadOnlyList<string> projectIds, CancellationToken ct = default)
    {
        if (projectIds.Count == 0) return Array.Empty<ModSearchHit>();
        var json = await GetAsync($"{Api}/projects?ids={Uri.EscapeDataString(JsonSerializer.Serialize(projectIds))}", ct);
        return json?.AsArray().Where(p => p is not null).Select(p =>
        {
            var projectType = p!["project_type"]?.GetValue<string>() ?? "mod";
            return new ModSearchHit(
                ModSource.Modrinth,
                p["id"]!.GetValue<string>(),
                p["slug"]?.GetValue<string>() ?? "",
                p["title"]?.GetValue<string>() ?? "",
                p["description"]?.GetValue<string>() ?? "",
                "",
                NullIfEmpty(p["icon_url"]?.GetValue<string>()),
                p["downloads"]?.GetValue<long>() ?? 0,
                ParseDate(p["updated"]),
                p["categories"]?.AsArray().Select(c => c!.GetValue<string>()).Where(c => !IsLoaderTag(c)).ToList() ?? new List<string>(),
                $"https://modrinth.com/{projectType}/{p["slug"]?.GetValue<string>()}",
                TypeOf(projectType));
        }).ToList() ?? new List<ModSearchHit>();
    }

    /// <summary>Avatars for several users at once (by username or id), keyed by username, case-insensitively.</summary>
    public async Task<IReadOnlyDictionary<string, string>> GetAvatarsAsync(IEnumerable<string> usernames, CancellationToken ct = default)
    {
        var names = usernames.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase).Take(100).ToList();
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (names.Count == 0) return result;
        var json = await GetAsync($"{Api}/users?ids={Uri.EscapeDataString(JsonSerializer.Serialize(names))}", ct);
        foreach (var user in json?.AsArray() ?? new JsonArray())
        {
            if (user?["username"]?.GetValue<string>() is { } name && NullIfEmpty(user["avatar_url"]?.GetValue<string>()) is { } avatar)
                result[name] = avatar;
        }
        return result;
    }

    /// <summary>A Modrinth account by username or id, or null when it doesn't exist.</summary>
    public async Task<ModrinthUser?> GetUserAsync(string usernameOrId, CancellationToken ct = default)
    {
        var json = await GetAsync($"{Api}/user/{Uri.EscapeDataString(usernameOrId)}", ct);
        if (json is null) return null;
        return new ModrinthUser(
            json["id"]!.GetValue<string>(),
            json["username"]?.GetValue<string>() ?? usernameOrId,
            NullIfEmpty(json["name"]?.GetValue<string>()),
            NullIfEmpty(json["avatar_url"]?.GetValue<string>()),
            NullIfEmpty(json["bio"]?.GetValue<string>()),
            ParseDate(json["created"]),
            json["role"]?.GetValue<string>() ?? "developer");
    }

    /// <summary>
    /// What a project is. Modrinth's v2 API calls plugins and data packs "mod" as well, so for those its loaders decide:
    /// on server software only it's a plugin (its files don't go into an instance), on "datapack" only a data pack.
    /// </summary>
    internal static string KindOf(string? projectType, IReadOnlyCollection<string> loaders)
    {
        if (projectType is not ("mod" or null)) return projectType;
        if (loaders.Count == 0) return "mod";
        if (loaders.All(l => l.Equals("datapack", StringComparison.OrdinalIgnoreCase))) return "datapack";
        return loaders.All(l => ServerPlatforms.Contains(l)) ? "plugin" : "mod";
    }

    /// <summary>Everything on Modrinth that runs plugins (<see cref="PluginPlatforms"/>: the ones Modal's servers run).</summary>
    private static readonly HashSet<string> ServerPlatforms = new(StringComparer.OrdinalIgnoreCase)
        { "bukkit", "spigot", "paper", "purpur", "folia", "velocity", "waterfall", "bungeecord", "sponge" };

    private static string KindOf(JsonNode project) => KindOf(project["project_type"]?.GetValue<string>(),
        project["loaders"]?.AsArray().Select(l => l?.GetValue<string>() ?? "").Where(l => l.Length > 0).ToList() ?? new List<string>());

    /// <summary>Every project a user is a member of, most downloaded first.</summary>
    public async Task<IReadOnlyList<CreatorProject>> GetUserProjectsAsync(string userId, CancellationToken ct = default)
    {
        var json = await GetAsync($"{Api}/user/{Uri.EscapeDataString(userId)}/projects", ct);
        return json?.AsArray().Where(p => p is not null).Select(p =>
        {
            var projectType = KindOf(p!);
            var hit = new ModSearchHit(
                ModSource.Modrinth,
                p["id"]!.GetValue<string>(),
                p["slug"]?.GetValue<string>() ?? "",
                p["title"]?.GetValue<string>() ?? "",
                p["description"]?.GetValue<string>() ?? "",
                "",
                NullIfEmpty(p["icon_url"]?.GetValue<string>()),
                p["downloads"]?.GetValue<long>() ?? 0,
                ParseDate(p["updated"]),
                p["categories"]?.AsArray().Select(c => c!.GetValue<string>()).Where(c => !IsLoaderTag(c)).ToList() ?? new List<string>(),
                $"https://modrinth.com/{projectType}/{p["slug"]?.GetValue<string>()}",
                TypeOf(projectType));
            return new CreatorProject(hit, p["followers"]?.GetValue<long>() ?? 0, projectType)
            {
                RunsAsPlugin = p["loaders"]?.AsArray().Any(l => l is not null && ServerPlatforms.Contains(l.GetValue<string>())) == true,
            };
        }).OrderByDescending(p => p.Hit.Downloads).ToList() ?? new List<CreatorProject>();
    }

    /// <summary>
    /// One page of a public listing: every project of a type, in one of Modrinth's orders ("downloads", "follows",
    /// "updated", "newest"). No search text and no filters, so the request says nothing about who's asking; the
    /// recommendations ask for the same pages on every PC and pick from them locally.
    /// </summary>
    public async Task<IReadOnlyList<BrowsedProject>> BrowseAsync(string projectType, string order, int offset, int limit,
        CancellationToken ct = default)
    {
        var facets = JsonSerializer.Serialize(new[] { new[] { "project_type:" + projectType } });
        var url = $"{Api}/search?facets={Uri.EscapeDataString(facets)}&index={order}&offset={offset}&limit={limit}";
        var json = await GetAsync(url, ct);

        static IReadOnlyList<string> Strings(JsonNode? node)
            => node?.AsArray().Select(n => n?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToList() ?? new List<string>();

        return json?["hits"]?.AsArray().Where(h => h?["project_id"] is not null && Belongs(h, projectType)).Select(h =>
        {
            var slug = h!["slug"]?.GetValue<string>() ?? "";
            var all = Strings(h["categories"]);
            var hit = new ModSearchHit(
                ModSource.Modrinth,
                h["project_id"]!.GetValue<string>(),
                slug,
                h["title"]?.GetValue<string>() ?? "",
                h["description"]?.GetValue<string>() ?? "",
                h["author"]?.GetValue<string>() ?? "",
                NullIfEmpty(h["icon_url"]?.GetValue<string>()),
                h["downloads"]?.GetValue<long>() ?? 0,
                ParseDate(h["date_modified"]),
                Strings(h["display_categories"]).Where(c => !IsLoaderTag(c)).ToList(),
                $"https://modrinth.com/{projectType}/{slug}",
                TypeOf(projectType));
            return new BrowsedProject(
                hit,
                h["follows"]?.GetValue<long>() ?? 0,
                all,
                Strings(h["versions"]),
                ParseDate(h["date_created"]),
                h["client_side"]?.GetValue<string>() ?? "unknown",
                h["color"] is JsonValue color && color.TryGetValue<int>(out var rgb) ? rgb : null,
                NullIfEmpty(h["featured_gallery"] is JsonValue featured && featured.TryGetValue<string>(out var url) ? url : null));
        }).ToList() ?? new List<BrowsedProject>();
    }

    /// <summary>
    /// The project a file belongs to, found by the file's SHA-1, or null when Modrinth doesn't know it.
    /// Lets Modal open the page of a mod that was copied into the folder by hand.
    /// </summary>
    public async Task<ModSearchHit?> FindByFileHashAsync(string sha1, CancellationToken ct = default)
    {
        var version = await GetAsync($"{Api}/version_file/{sha1}?algorithm=sha1", ct);
        if (version?["project_id"]?.GetValue<string>() is not { } projectId) return null;
        return (await GetProjectsAsync(new[] { projectId }, ct)).FirstOrDefault();
    }

    /// <summary>
    /// Many files at once: their projects (and versions) by SHA-1, for the ones Modrinth knows. Two requests in all,
    /// however many files.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, (ModSearchHit Project, string VersionId, string? VersionName)>> FindByFileHashesAsync(
        IReadOnlyCollection<string> sha1s, CancellationToken ct = default)
    {
        var result = new Dictionary<string, (ModSearchHit, string, string?)>(StringComparer.OrdinalIgnoreCase);
        if (sha1s.Count == 0) return result;
        var body = JsonSerializer.Serialize(new { hashes = sha1s.Distinct().ToArray(), algorithm = "sha1" });
        JsonNode? versions;
        try
        {
            using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
            using var response = await ModalHttp.Client.PostAsync($"{Api}/version_files", content, ct);
            await ModalHttp.EnsureSuccessAsync(response, ct);
            versions = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct));
        }
        catch (HttpRequestException ex)
        {
            throw new ModPlatformException("Couldn't reach Modrinth. Check your internet connection.", ex);
        }
        if (versions is not JsonObject byHash || byHash.Count == 0) return result;

        var found = byHash
            .Where(p => p.Value?["project_id"] is not null)
            .Select(p => (Hash: p.Key, ProjectId: p.Value!["project_id"]!.GetValue<string>(),
                VersionId: p.Value["id"]?.GetValue<string>() ?? "", VersionName: p.Value["name"]?.GetValue<string>()))
            .ToList();
        var projects = new Dictionary<string, ModSearchHit>();
        foreach (var chunk in found.Select(f => f.ProjectId).Distinct().Chunk(100))
            foreach (var project in await GetProjectsAsync(chunk, ct))
                projects[project.ProjectId] = project;
        foreach (var f in found)
            if (projects.TryGetValue(f.ProjectId, out var project))
                result[f.Hash] = (project, f.VersionId, f.VersionName);
        return result;
    }

    /// <summary>
    /// Where Modrinth serves each of these files (by SHA-1): its download address, SHA-512 and size, for a modpack's
    /// index. Files Modrinth doesn't have are left out.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, (string Url, string Sha512, long Size)>> GetFileLinksAsync(
        IReadOnlyCollection<string> sha1s, CancellationToken ct = default)
    {
        var result = new Dictionary<string, (string, string, long)>(StringComparer.OrdinalIgnoreCase);
        foreach (var chunk in sha1s.Distinct(StringComparer.OrdinalIgnoreCase).Chunk(500))
        {
            JsonNode? versions;
            try
            {
                var body = JsonSerializer.Serialize(new { hashes = chunk, algorithm = "sha1" });
                using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
                using var response = await ModalHttp.Client.PostAsync($"{Api}/version_files", content, ct);
                await ModalHttp.EnsureSuccessAsync(response, ct);
                versions = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct));
            }
            catch (HttpRequestException ex)
            {
                throw new ModPlatformException("Couldn't reach Modrinth. Check your internet connection.", ex);
            }
            if (versions is not JsonObject byHash) continue;
            foreach (var (hash, version) in byHash)
            {
                var file = version?["files"]?.AsArray().FirstOrDefault(f =>
                    string.Equals(f?["hashes"]?["sha1"]?.GetValue<string>(), hash, StringComparison.OrdinalIgnoreCase));
                if (file?["url"]?.GetValue<string>() is { } url && file["hashes"]?["sha512"]?.GetValue<string>() is { } sha512)
                    result[hash] = (url, sha512, file["size"]?.GetValue<long>() ?? 0);
            }
        }
        return result;
    }

    /// <summary>The Java servers listed on Modrinth (they're only in its newer search).</summary>
    public async Task<ModrinthServerPage> SearchServersAsync(ModrinthServerQuery query, CancellationToken ct = default)
    {
        const string server = "minecraft_java_server";
        var filter = new List<string> { $"project_types={server}" };
        foreach (var group in query.Tags.Where(g => g.Count > 0))
            filter.Add($"categories IN [{string.Join(",", group)}]");
        if (query.OnlineOnly) filter.Add($"{server}.ping.data.players_online>0");
        if (query.Content is { } content) filter.Add($"{server}.content.kind={content}");
        // Words: the best matches first, unless another order was picked on purpose.
        var index = query.Sort switch
        {
            "players" => $"{server}.ping.data.players_online",
            "newest" => "newest",
            "updated" => "updated",
            _ => query.Text.Length > 0 ? "relevance" : $"{server}.verified_plays_2w",
        };
        var url = $"https://api.modrinth.com/v3/search?limit={query.Limit}&offset={query.Offset}&index={Uri.EscapeDataString(index)}"
                  + $"&new_filters={Uri.EscapeDataString(string.Join(" AND ", filter))}";
        if (query.Text.Length > 0) url += "&query=" + Uri.EscapeDataString(query.Text);

        var json = await GetAsync(url, ct);
        var servers = new List<ModrinthServer>();
        foreach (var hit in json?["hits"]?.AsArray() ?? new JsonArray())
        {
            var info = hit?[server];
            var address = info?["address"]?.GetValue<string>();
            if (hit is null || string.IsNullOrWhiteSpace(address)) continue;
            var ping = info?["ping"]?["data"];
            var contentInfo = info?["content"];
            var isPack = contentInfo?["kind"]?.GetValue<string>() == "modpack";
            servers.Add(new ModrinthServer(
                hit["project_id"]!.GetValue<string>(),
                hit["slug"]?.GetValue<string>() ?? hit["project_id"]!.GetValue<string>(),
                hit["name"]?.GetValue<string>() ?? address,
                hit["summary"]?.GetValue<string>() ?? "",
                NullIfEmpty(hit["icon_url"]?.GetValue<string>()),
                address,
                hit["display_categories"]?.AsArray().Select(c => c?.GetValue<string>() ?? "").Where(c => c.Length > 0).Distinct().ToList() ?? new List<string>(),
                ping?["players_online"]?.GetValue<int>(),
                ping?["players_max"]?.GetValue<int>(),
                ping?["version_name"]?.GetValue<string>(),
                info?["verified_plays_2w"]?.GetValue<int>() ?? 0,
                isPack ? contentInfo?["project_id"]?.GetValue<string>() : null,
                isPack ? contentInfo?["version_id"]?.GetValue<string>() : null,
                isPack ? contentInfo?["project_name"]?.GetValue<string>() : null,
                isPack ? null : contentInfo?["recommended_game_version"]?.GetValue<string>()));
        }
        return new ModrinthServerPage(servers, json?["total_hits"]?.GetValue<int>() ?? servers.Count);
    }

    /// <summary>
    /// Many files at once: for each SHA-1 Modrinth knows, its project's newest file for this Minecraft and loader, when
    /// that's newer than the file itself. A release only moves on to another release; a beta or alpha to anything newer.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, ModFile>> GetNewerFilesAsync(IReadOnlyCollection<string> sha1s, ContentType type, LoaderType loader,
        string gameVersion, CancellationToken ct = default)
    {
        var result = new Dictionary<string, ModFile>(StringComparer.OrdinalIgnoreCase);
        if (sha1s.Count == 0) return result;
        var hashes = sha1s.Distinct().ToArray();
        if (await PostAsync($"{Api}/version_files", new { hashes, algorithm = "sha1" }, ct) is not JsonObject installed) return result;

        bool IsRelease(string hash) => installed[hash]?["version_type"]?.GetValue<string>() is "release";
        var known = hashes.Where(h => installed[h] is not null).ToList();
        foreach (var (group, types) in new[]
                 {
                     (known.Where(IsRelease).ToArray(), new[] { "release" }),
                     (known.Where(h => !IsRelease(h)).ToArray(), new[] { "release", "beta", "alpha" }),
                 })
        {
            if (group.Length == 0) continue;
            var body = new Dictionary<string, object>
            {
                ["hashes"] = group,
                ["algorithm"] = "sha1",
                ["game_versions"] = new[] { gameVersion },
                ["version_types"] = types,
            };
            if (FileLoaders(type, loader) is { Length: > 0 } loaders) body["loaders"] = loaders;
            if (await PostAsync($"{Api}/version_files/update", body, ct) is not JsonObject latest) continue;
            foreach (var hash in group)
            {
                if (latest[hash] is not { } version) continue;
                // Older than what's installed: the file is newer than anything tagged for this Minecraft and loader.
                if ((ParseDate(version["date_published"]) ?? DateTimeOffset.MinValue) <= (ParseDate(installed[hash]!["date_published"]) ?? DateTimeOffset.MaxValue)) continue;
                if (ToModFile(version) is { DownloadUrl: not null } file && !string.Equals(file.Sha1, hash, StringComparison.OrdinalIgnoreCase)) result[hash] = file;
            }
        }
        return result;
    }

    /// <summary>
    /// For mod files (by SHA-1), the file of the same project for a Minecraft version and loader, with the same choice as
    /// <see cref="GetBestFileAsync(string, string, IReadOnlyList{string}, CancellationToken)"/> makes: the loader's own
    /// file before one it can also run, then releases, then the newest. A few requests however many files there are.
    /// Files Modrinth doesn't know, and projects without such a file, are left out.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, ModFile>> GetBestFilesAsync(IReadOnlyCollection<string> sha1s, string gameVersion, LoaderType loader,
        CancellationToken ct = default)
    {
        var result = new Dictionary<string, ModFile>(StringComparer.OrdinalIgnoreCase);
        var names = LoaderNames(loader);
        if (names.Length == 0) return result;
        var left = sha1s.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var loaders in names.Length == 1 ? new[] { names } : new[] { new[] { names[0] }, names })
            foreach (var types in new[] { new[] { "release" }, new[] { "release", "beta", "alpha" } })
            {
                foreach (var hashes in left.Chunk(400))
                {
                    var body = new { hashes, algorithm = "sha1", loaders, game_versions = new[] { gameVersion }, version_types = types };
                    if (await PostAsync($"{Api}/version_files/update", body, ct) is not JsonObject found) continue;
                    foreach (var hash in hashes)
                        if (found[hash] is { } version && ToModFile(version) is { } file) result[hash] = file;
                }
                left.RemoveAll(result.ContainsKey);
                if (left.Count == 0) return result;
            }
        return result;
    }

    private static async Task<JsonNode?> PostAsync(string url, object body, CancellationToken ct)
    {
        try
        {
            using var content = new StringContent(JsonSerializer.Serialize(body), System.Text.Encoding.UTF8, "application/json");
            using var response = await ModalHttp.Client.PostAsync(url, content, ct);
            await ModalHttp.EnsureSuccessAsync(response, ct);
            return JsonNode.Parse(await response.Content.ReadAsStringAsync(ct));
        }
        catch (HttpRequestException ex)
        {
            throw new ModPlatformException("Couldn't reach Modrinth. Check your internet connection.", ex);
        }
    }

    private static int VersionTypeRank(string? type) => type switch { "release" => 0, "beta" => 1, _ => 2 };

    /// <summary>
    /// Pseudo-loaders every resource pack or data pack carries; they say nothing, so the UI hides them.
    /// Mod loaders and shader mods (Iris, OptiFine) stay visible because they tell players what's needed.
    /// </summary>
    private static bool IsLoaderTag(string category) => category is "minecraft" or "datapack";

    private static async Task<JsonNode?> GetAsync(string url, CancellationToken ct)
    {
        try
        {
            return JsonNode.Parse(await ModalHttp.GetStringAsync(url, ct));
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
        {
            throw new ModPlatformException("Modrinth is rate limiting requests. Please wait a moment.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new ModPlatformException("Couldn't reach Modrinth. Check your internet connection.", ex);
        }
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    private static DateTimeOffset? ParseDate(JsonNode? node)
        => node is not null && DateTimeOffset.TryParse(node.GetValue<string>(), out var d) ? d : null;
}
