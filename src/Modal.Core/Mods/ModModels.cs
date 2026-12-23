using Modal.Core.Loaders;

namespace Modal.Core.Mods;

public enum ModSource
{
    Modrinth,
    CurseForge,
}

public enum ModSort
{
    Relevance,
    Downloads,
    Updated,
    Newest,
}

/// <summary>The kinds of downloadable content Modal installs into an instance.</summary>
public enum ContentType
{
    Mod,
    ResourcePack,
    DataPack,
    Shader,
    World,

    /// <summary>A whole instance's worth of content; installing one creates a new instance.</summary>
    Modpack,

    /// <summary>A Bukkit/Spigot/Paper plugin. Goes into a server's plugins folder, never into an instance.</summary>
    Plugin,
}

public static class ContentTypes
{
    public static string DisplayName(ContentType type) => type switch
    {
        ContentType.Mod => "Mods",
        ContentType.ResourcePack => "Resource packs",
        ContentType.DataPack => "Data packs",
        ContentType.Shader => "Shaders",
        ContentType.World => "Worlds",
        ContentType.Modpack => "Modpacks",
        ContentType.Plugin => "Plugins",
        _ => type.ToString(),
    };

    /// <summary>Singular, lower-case noun for sentences ("Installed 3 resource packs").</summary>
    public static string Noun(ContentType type, int count = 1) => (type, count == 1) switch
    {
        (ContentType.Mod, true) => "mod",
        (ContentType.Mod, false) => "mods",
        (ContentType.ResourcePack, true) => "resource pack",
        (ContentType.ResourcePack, false) => "resource packs",
        (ContentType.DataPack, true) => "data pack",
        (ContentType.DataPack, false) => "data packs",
        (ContentType.Shader, true) => "shader",
        (ContentType.Shader, false) => "shaders",
        (ContentType.World, true) => "world",
        (ContentType.Modpack, true) => "modpack",
        (ContentType.Modpack, false) => "modpacks",
        (ContentType.Plugin, true) => "plugin",
        (ContentType.Plugin, false) => "plugins",
        _ => "worlds",
    };

    /// <summary>
    /// Mods need a mod loader, and so do shaders (Iris or OptiFine, a mod, is what loads them): neither is offered for a
    /// vanilla instance. Packs and worlds work in any.
    /// </summary>
    public static bool NeedsLoader(ContentType type) => type is ContentType.Mod or ContentType.Shader;

    /// <summary>Folder inside the game directory the content goes into (data packs go inside a world).</summary>
    public static string Folder(ContentType type) => type switch
    {
        ContentType.Mod => "mods",
        ContentType.ResourcePack => "resourcepacks",
        ContentType.Shader => "shaderpacks",
        ContentType.World => "saves",
        ContentType.DataPack => "datapacks",
        ContentType.Plugin => "plugins",
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };
}

/// <param name="GameVersion">Minecraft version to filter by, or null to browse everything.</param>
/// <param name="Loader">Mod loader to filter mods by, or null for any.</param>
/// <param name="Filters">What the player picked in Discover's filters (null: nothing).</param>
/// <param name="Platforms">Plugins: the server software a file has to be made for (Modrinth's loader names, "paper"…).</param>
public sealed record ModSearchQuery(string Text, string? GameVersion, LoaderType? Loader, ModSort Sort, int Offset, int Limit,
    ContentType Type = ContentType.Mod, SearchFilters? Filters = null, IReadOnlyList<string>? Platforms = null);

/// <summary>
/// Tags of one filter group: results need any of them, or every one with <paramref name="MatchAll"/>. Values are the
/// platform's own: Modrinth tag names ("magic", "16x", "iris"), CurseForge category ids.
/// </summary>
public sealed record FacetGroup(IReadOnlyList<string> Values, bool MatchAll = false);

/// <summary>A Modrinth tag: its name, the project type it's for and the group it's shown under ("categories", "features"…).</summary>
public sealed record ModrinthTag(string Name, string ProjectType, string Header);

/// <summary>A CurseForge category; <paramref name="ParentId"/> is the class id for top-level ones.</summary>
public sealed record CurseForgeCategory(int Id, string Name, string? IconUrl, int ParentId, int ClassId);

/// <summary>Discover's filters. Groups combine with "and": a result has to satisfy each of them.</summary>
public sealed record SearchFilters
{
    public IReadOnlyList<FacetGroup> Tags { get; init; } = Array.Empty<FacetGroup>();

    /// <summary>Any of these loaders (used when no instance decides the loader).</summary>
    public IReadOnlyList<LoaderType> Loaders { get; init; } = Array.Empty<LoaderType>();

    /// <summary>Works on the client (required or optional there). Modrinth only.</summary>
    public bool ClientSide { get; init; }

    /// <summary>Works on a server. Modrinth only.</summary>
    public bool ServerSide { get; init; }

    /// <summary>Only projects with an open-source licence. Modrinth only.</summary>
    public bool OpenSource { get; init; }

    /// <summary>
    /// Modrinth's content disclosures ("ai_content", "advertisements"…). With <see cref="ExcludeDisclosures"/>, results
    /// have none of them; otherwise they have at least one. Modrinth only.
    /// </summary>
    public IReadOnlyList<string> Disclosures { get; init; } = Array.Empty<string>();

    public bool ExcludeDisclosures { get; init; } = true;
}

public sealed record ModSearchHit(
    ModSource Source,
    string ProjectId,
    string Slug,
    string Title,
    string Description,
    string Author,
    string? IconUrl,
    long Downloads,
    DateTimeOffset? Updated,
    IReadOnlyList<string> Categories,
    string WebUrl,
    ContentType Type = ContentType.Mod);

/// <summary>A CurseForge file looked up by id. <paramref name="DownloadUrl"/> is null when only CurseForge's site may serve it.</summary>
public sealed record CurseForgeFile(string ProjectId, string FileId, string FileName, string? DownloadUrl, string? Sha1, long Size, string? DisplayName = null);

/// <param name="Scanned">
/// How many of the platform's results this page went through, when some were left out (Modrinth: a modpack among mods,
/// see ModrinthClient.Belongs); the next page starts that many further on. Null: as many as there are hits.
/// </param>
public sealed record ModSearchPage(IReadOnlyList<ModSearchHit> Hits, int TotalHits, int? Scanned = null)
{
    public int Consumed => Scanned ?? Hits.Count;
}

public sealed record ModDependency(string ProjectId, string? VersionId);

/// <summary>A specific downloadable file of a project, compatible with the requested version and loader.</summary>
public sealed record ModFile(
    ModSource Source,
    string ProjectId,
    string VersionId,
    string VersionName,
    string FileName,
    string? DownloadUrl,
    string? Sha1,
    long Size,
    IReadOnlyList<ModDependency> RequiredDependencies,
    string WebUrl);

public sealed record ModProject(ModSource Source, string ProjectId, string Title, string? IconUrl, string WebUrl);

public sealed record ProjectLink(string Label, string Url);

public sealed record GalleryImage(string Url, string ThumbnailUrl, string? Title, string? Description);

/// <param name="UserId">Modrinth's user id (its profile can be opened); null on CurseForge.</param>
public sealed record ProjectMember(string Name, string Role, string? AvatarUrl, string? UserId = null)
{
    public string ProfileTip => $"Open {Name}'s profile";
}

/// <summary>A Modrinth account, as shown on its profile page.</summary>
public sealed record ModrinthUser(
    string Id,
    string Username,
    string? DisplayName,
    string? AvatarUrl,
    string? Bio,
    DateTimeOffset? Joined,
    string Role);

/// <summary>A project from a public Modrinth listing, with what the recommendations weigh beyond the card's data.</summary>
/// <param name="AllCategories">Every tag, loaders included (fabric, forge, paper…), unlike the card's display list.</param>
/// <param name="GameVersions">Minecraft versions it has files for.</param>
/// <param name="ClientSide">"required", "optional", "unsupported" or "unknown".</param>
/// <param name="Color">The icon's main colour (0xRRGGBB), for a tinted card when there's no picture.</param>
/// <param name="Banner">The project's featured gallery picture, if it has one.</param>
public sealed record BrowsedProject(
    ModSearchHit Hit,
    long Follows,
    IReadOnlyList<string> AllCategories,
    IReadOnlyList<string> GameVersions,
    DateTimeOffset? Created,
    string ClientSide,
    int? Color,
    string? Banner = null);

/// <summary>A project on a creator's profile.</summary>
/// <param name="ProjectType">Modrinth's type: mod, resourcepack, shader, datapack, modpack, plugin…</param>
public sealed record CreatorProject(ModSearchHit Hit, long Followers, string ProjectType)
{
    /// <summary>It has files for server software too, besides a mod loader's (TAB: Paper and Fabric).</summary>
    public bool RunsAsPlugin { get; init; }
}

public enum DependencyKind
{
    Required,
    Optional,
    Incompatible,
    Embedded,
}

public sealed record VersionDependency(string ProjectId, DependencyKind Kind);

/// <summary>One downloadable version (file) of a project, as listed on its versions page.</summary>
/// <param name="Changelog">
/// Markdown on Modrinth (included with the list). Null on CurseForge, which serves it per file: see
/// <see cref="IProjectDetailsProvider.GetChangelogAsync"/>.
/// </param>
public sealed record ProjectVersion(
    string Id,
    string Name,
    string Channel,
    IReadOnlyList<string> GameVersions,
    IReadOnlyList<string> Loaders,
    DateTimeOffset? Published,
    long Downloads,
    string? FileName,
    long Size,
    string? VersionNumber = null,
    string? Changelog = null,
    IReadOnlyList<VersionDependency>? Dependencies = null);

/// <summary>Everything a project's page shows.</summary>
/// <param name="Body">The long description: Markdown (Modrinth) or HTML (CurseForge), see <paramref name="BodyIsHtml"/>.</param>
public sealed record ProjectDetails(
    ModSource Source,
    ContentType Type,
    string ProjectId,
    string Title,
    string Summary,
    string? IconUrl,
    string Body,
    bool BodyIsHtml,
    string Author,
    long Downloads,
    long Followers,
    DateTimeOffset? Published,
    DateTimeOffset? Updated,
    IReadOnlyList<string> Categories,
    IReadOnlyList<string> Loaders,
    IReadOnlyList<string> GameVersions,
    string? License,
    IReadOnlyList<ProjectLink> Links,
    IReadOnlyList<GalleryImage> Gallery,
    IReadOnlyList<ProjectMember> Members,
    string WebUrl,
    string? Environment,
    string? LicenseUrl = null);

/// <summary>Optional richer data for project pages (both Modrinth and CurseForge implement it).</summary>
public interface IProjectDetailsProvider
{
    Task<ProjectDetails> GetDetailsAsync(string projectId, ContentType type, CancellationToken ct = default);

    Task<IReadOnlyList<ProjectVersion>> GetVersionsAsync(string projectId, CancellationToken ct = default);

    /// <summary>One version's changelog: Markdown on Modrinth, HTML on CurseForge. Null when there is none.</summary>
    Task<string?> GetChangelogAsync(string projectId, string versionId, CancellationToken ct = default);

    /// <summary>Several projects at once (names and icons for a version's dependencies).</summary>
    Task<IReadOnlyList<ModSearchHit>> GetProjectsAsync(IReadOnlyList<string> projectIds, CancellationToken ct = default);
}

public interface IModProvider
{
    ModSource Source { get; }

    /// <summary>False when the provider can't be used yet (e.g. CurseForge without an API key).</summary>
    bool IsAvailable { get; }

    Task<ModSearchPage> SearchAsync(ModSearchQuery query, CancellationToken ct = default);

    Task<ModProject> GetProjectAsync(string projectId, CancellationToken ct = default);

    /// <summary>The newest file for this game version and loader (releases preferred), or null if none.</summary>
    Task<ModFile?> GetBestFileAsync(string projectId, string gameVersion, LoaderType loader, CancellationToken ct = default)
        => GetBestFileAsync(projectId, gameVersion, loader, ContentType.Mod, ct);

    /// <summary>
    /// The newest file of a project for this game version, releases preferred. The loader only narrows the
    /// choice for mods; packs, shaders and worlds don't depend on it.
    /// </summary>
    Task<ModFile?> GetBestFileAsync(string projectId, string gameVersion, LoaderType loader, ContentType type, CancellationToken ct = default);

    Task<ModFile?> GetFileAsync(string projectId, string versionId, CancellationToken ct = default);
}

public sealed class ModPlatformException : Exception
{
    public ModPlatformException(string message, Exception? inner = null) : base(message, inner) { }
}
