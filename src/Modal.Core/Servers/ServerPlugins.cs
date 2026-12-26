using System.Collections.Concurrent;
using Modal.Core.Mods;
using Modal.Core.Net;
using Modal.Core.Security;
using Modal.Core.Util;

namespace Modal.Core.Servers;

/// <summary>A plugin Modal downloaded into a server (kept in <see cref="ServerPlugins.IndexFileName"/>, by file name).</summary>
public sealed class ServerPluginRecord
{
    public ModSource Source { get; set; } = ModSource.Modrinth;
    public string ProjectId { get; set; } = "";
    public string VersionId { get; set; } = "";
    public string? VersionName { get; set; }
    public string Title { get; set; } = "";
    public string? IconUrl { get; set; }
    public string? WebUrl { get; set; }
    public DateTimeOffset InstalledAt { get; set; } = DateTimeOffset.Now;
}

/// <param name="Installed">The plugin first, then the plugins it needs that weren't on the server yet.</param>
/// <param name="Missing">Plugins it needs that have no file for this server (the player has to find them).</param>
/// <param name="MadeForOtherVersion">No file says it's for the server's Minecraft version; the newest one went in.</param>
public sealed record ServerPluginResult(
    IReadOnlyList<ServerPluginRecord> Installed,
    IReadOnlyList<string> Missing,
    IReadOnlyList<(string Title, string WebUrl)> NeedsManualDownload,
    bool MadeForOtherVersion);

/// <summary>
/// Puts plugins from Modrinth into a Paper or Purpur server's plugins folder: the file made for the server's software and
/// Minecraft version, and the plugins it needs. Which project each file came from is kept beside the server's settings, so
/// Discover knows what's on a server and an update replaces the old file.
/// </summary>
public static class ServerPlugins
{
    public const string IndexFileName = ".modal-plugins.json";

    private const int MaxDependencies = 32;

    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Locks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Modrinth's names for what the server runs, its own first (Purpur also runs Paper, Spigot and Bukkit plugins).</summary>
    public static IReadOnlyList<string> Platforms(ServerSoftware software) => software switch
    {
        ServerSoftware.Purpur => new[] { "purpur", "paper", "spigot", "bukkit" },
        ServerSoftware.Paper => new[] { "paper", "spigot", "bukkit" },
        _ => Array.Empty<string>(),
    };

    private static string IndexPath(ManagedServer server) => Path.Combine(server.Directory, IndexFileName);

    private static string PluginsDirectory(ManagedServer server) => Path.Combine(server.Directory, "plugins");

    public static Dictionary<string, ServerPluginRecord> LoadIndex(ManagedServer server)
    {
        try
        {
            return ReadIndex(server);
        }
        catch
        {
            return new(StringComparer.OrdinalIgnoreCase); // unreadable: as if Modal had put nothing there
        }
    }

    /// <summary><see cref="LoadIndex"/> for changing it: throws when another program holds it, so it's never written without what's in it.</summary>
    private static Dictionary<string, ServerPluginRecord> ReadIndex(ManagedServer server)
    {
        var read = ModalJson.ReadKept<Dictionary<string, ServerPluginRecord>>(IndexPath(server));
        // Only plain names count: an edited index can't point Modal at files outside the plugins folder.
        return read is null
            ? new(StringComparer.OrdinalIgnoreCase)
            : new(read.Where(e => SafePaths.IsSafeName(e.Key) && e.Value is not null), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The projects whose file is still in the plugins folder (turned off counts too).</summary>
    public static HashSet<(ModSource, string)> InstalledProjects(ManagedServer server)
    {
        var dir = PluginsDirectory(server);
        return LoadIndex(server)
            .Where(e => File.Exists(Path.Combine(dir, e.Key)) || File.Exists(Path.Combine(dir, e.Key + ".disabled")))
            .Select(e => (e.Value.Source, e.Value.ProjectId))
            .ToHashSet();
    }

    /// <summary>Installs a plugin (the best file for the server, or <paramref name="versionId"/>) and the plugins it needs.</summary>
    public static async Task<ServerPluginResult> InstallAsync(ModrinthClient modrinth, string projectId, ManagedServer server,
        string? versionId, IProgress<string>? status, CancellationToken ct)
    {
        var platforms = Platforms(server.Config.Software);
        if (platforms.Count == 0) throw new ModPlatformException($"{ServerSoftwares.DisplayName(server.Config.Software)} servers don't run plugins.");
        await MalwareGuard.RequireAsync(ModSource.Modrinth, projectId, ct);

        var gate = Locks.GetOrAdd(Path.GetFullPath(server.Directory), _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            var index = ReadIndex(server);
            var dir = PluginsDirectory(server);
            Directory.CreateDirectory(dir);
            var present = index
                .Where(e => File.Exists(Path.Combine(dir, e.Key)) || File.Exists(Path.Combine(dir, e.Key + ".disabled")))
                .Select(e => e.Value.ProjectId).ToHashSet(StringComparer.Ordinal);

            var installed = new List<ServerPluginRecord>();
            var missing = new List<string>();
            var manual = new List<(string, string)>();
            var otherVersion = false;
            var queue = new Queue<(string ProjectId, string? VersionId, bool IsMain)>();
            var seen = new HashSet<string>(StringComparer.Ordinal) { projectId };
            queue.Enqueue((projectId, versionId, true));
            var malware = new List<FlaggedProject>(); // in what it needs
            var toInstall = new List<(string Id, ModProject Project, ModFile File)>();

            while (queue.Count > 0 && seen.Count <= MaxDependencies + 1)
            {
                var (id, wanted, isMain) = queue.Dequeue();
                // What it needs and is already there stays as it is; the plugin itself is installed again (an update).
                if (!isMain && present.Contains(id)) continue;
                if (!isMain && MalwareGuard.Find(ModSource.Modrinth, id) is { } flagged)
                {
                    malware.Add(flagged);
                    continue;
                }

                status?.Report(isMain ? "Finding a compatible version" : "Finding what it needs");
                var file = wanted is not null
                    ? await modrinth.GetFileAsync(id, wanted, ct)
                    : await modrinth.GetBestFileAsync(id, server.Config.GameVersion, platforms, ct);
                var forOther = false;
                if (file is null && wanted is null)
                {
                    // Plugins are often not tagged with every Minecraft version they run on (most keep working).
                    file = await modrinth.GetBestFileAsync(id, "", platforms, ct);
                    forOther = file is not null;
                }

                var project = await modrinth.GetProjectAsync(id, ct);
                if (file is null)
                {
                    if (isMain) throw new ModPlatformException($"{project.Title} has no files for {ServerSoftwares.DisplayName(server.Config.Software)}.");
                    missing.Add(project.Title);
                    continue;
                }
                if (isMain) MalwareGuard.Require(file);
                else if (MalwareGuard.Find(file) is { } bad)
                {
                    malware.Add(bad);
                    continue;
                }
                if (file.DownloadUrl is null)
                {
                    manual.Add((project.Title, file.WebUrl));
                    continue;
                }
                if (isMain) otherVersion = forOther;
                toInstall.Add((id, project, file));
                foreach (var dep in file.RequiredDependencies)
                    if (seen.Add(dep.ProjectId)) queue.Enqueue((dep.ProjectId, dep.VersionId, false));
            }
            if (malware.Count > 0) throw new MalwareBlockedException(malware, isItself: false);

            foreach (var (id, project, file) in toInstall)
            {
                status?.Report($"Downloading {project.Title}");
                var name = FileName(index, dir, file.FileName, id);
                await Downloader.DownloadFileAsync(new DownloadItem(file.DownloadUrl!, Path.Combine(dir, name), file.Sha1), ct);

                // An update replaces the project's old file (turned off or not).
                foreach (var old in index.Where(e => e.Value.ProjectId == id && !string.Equals(e.Key, name, StringComparison.OrdinalIgnoreCase)).ToList())
                {
                    TryDelete(Path.Combine(dir, old.Key));
                    TryDelete(Path.Combine(dir, old.Key + ".disabled"));
                    index.Remove(old.Key);
                }
                var record = new ServerPluginRecord
                {
                    Source = ModSource.Modrinth,
                    ProjectId = id,
                    VersionId = file.VersionId,
                    VersionName = file.VersionName,
                    Title = project.Title,
                    IconUrl = project.IconUrl,
                    WebUrl = project.WebUrl,
                };
                index[name] = record;
                installed.Add(record);
            }

            ModalJson.WriteFile(IndexPath(server), index);
            return new ServerPluginResult(installed, missing, manual, otherVersion);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// The platform's file name, made plain. A jar of that name the player put there themselves, or another project's,
    /// isn't overwritten: the download gets a short suffix instead.
    /// </summary>
    private static string FileName(Dictionary<string, ServerPluginRecord> index, string dir, string fileName, string projectId)
    {
        var invalid = Path.GetInvalidFileNameChars().Concat(new[] { '/', '\\', ':' }).ToArray();
        var plain = new string(fileName.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        if (!SafePaths.IsSafeName(plain)) plain = "plugin_" + Hashing.Sha1(fileName)[..8];
        if (!plain.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) plain += ".jar"; // the server only loads jars
        var stem = plain[..^4];
        for (var n = 0; ; n++)
        {
            var name = n == 0 ? plain : $"{stem}-{Hashing.Sha1($"{projectId}#{n}")[..8]}.jar";
            var ours = index.TryGetValue(name, out var record) && record.ProjectId == projectId;
            var taken = !ours && (index.ContainsKey(name) || File.Exists(Path.Combine(dir, name)) || File.Exists(Path.Combine(dir, name + ".disabled")));
            if (!taken) return name;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // a running server holds its plugin jars open on Windows: it stays until removed by hand
        }
    }
}
