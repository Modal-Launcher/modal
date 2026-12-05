using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Modal.Core.Instances;
using Modal.Core.Loaders;

namespace Modal.Core.Mods;

/// <summary>What an export put in the pack: files linked to Modrinth, and files included as they are.</summary>
public sealed record ModpackExport(int Linked, int Included);

/// <summary>
/// Saves an instance as a Modrinth modpack (.mrpack), the format Modal (and other launchers) install from. Mods,
/// resource packs and shaders that Modrinth has are linked by address, so the pack stays small; anything else of
/// theirs, and the settings that make the instance what it is (config, options, server list), go in as files.
/// Worlds, screenshots and logs stay out: the pack is the setup, not someone's saves.
/// </summary>
public static class ModpackExporter
{
    /// <summary>Folders whose files are looked up on Modrinth.</summary>
    private static readonly string[] Linkable = { "mods", "resourcepacks", "shaderpacks" };

    /// <summary>What else comes along: files and folders at the top of the game folder.</summary>
    private static readonly string[] Along =
        { "config", "defaultconfigs", "kubejs", "scripts", "global_packs", "options.txt", "optionsof.txt", "optionsshaders.txt", "servers.dat" };

    public static async Task<ModpackExport> ExportAsync(Instance instance, string name, string version, ModrinthClient modrinth,
        string target, IProgress<(string Stage, double Fraction)>? progress = null, CancellationToken ct = default)
    {
        var root = instance.GameDirectory;
        var config = instance.Config;
        // Nothing through a link the game made: it could aim one at Modal's logins, which would then be in the pack
        // (Util.SafeFiles). Sync's own folder links are followed.
        var modalRoot = Path.GetDirectoryName(Path.GetDirectoryName(instance.Directory)) ?? root;

        progress?.Report(("Looking up files", 0));
        var candidates = Linkable
            .Select(folder => Path.Combine(root, folder))
            .Where(folder => Directory.Exists(folder) && !Util.SafeFiles.PassesThroughLink(root, folder, modalRoot))
            .SelectMany(folder => Util.SafeFiles.FilesIn(folder, recursive: false))
            .Where(path => path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var hashes = new Dictionary<string, string>();
        foreach (var path in candidates)
        {
            ct.ThrowIfCancellationRequested();
            if (await Sha1Async(root, path, modalRoot, ct) is { } hash) hashes[path] = hash;
        }
        var links = await modrinth.GetFileLinksAsync(hashes.Values.ToList(), ct);

        var files = new JsonArray();
        var included = new List<string>();
        foreach (var path in candidates)
        {
            if (!hashes.ContainsKey(path)) continue; // not a plain file, or behind a link
            var relative = Relative(root, path);
            if (links.TryGetValue(hashes[path], out var link))
            {
                files.Add(new JsonObject
                {
                    ["path"] = relative,
                    ["hashes"] = new JsonObject { ["sha1"] = hashes[path], ["sha512"] = link.Sha512 },
                    ["downloads"] = new JsonArray(link.Url),
                    ["fileSize"] = link.Size > 0 ? link.Size : new FileInfo(path).Length,
                });
            }
            else included.Add(path);
        }
        foreach (var item in Along.Select(a => Path.Combine(root, a)))
        {
            if (Util.SafeFiles.PassesThroughLink(root, item, modalRoot)) continue;
            if (File.Exists(item)) included.Add(item);
            else if (Directory.Exists(item)) included.AddRange(Util.SafeFiles.FilesIn(item, recursive: true));
        }

        var dependencies = new JsonObject { ["minecraft"] = config.GameVersion };
        if (config.LoaderVersion is { Length: > 0 } loaderVersion && LoaderKey(config.Loader) is { } key)
            dependencies[key] = loaderVersion;
        var index = new JsonObject
        {
            ["formatVersion"] = 1,
            ["game"] = "minecraft",
            ["versionId"] = version,
            ["name"] = name,
            ["summary"] = $"Exported from Modal",
            ["files"] = files,
            ["dependencies"] = dependencies,
        };

        // Written next to the target first, then put in its place: a failed export leaves no half a pack behind
        var temp = target + ".part";
        try
        {
            await using (var stream = File.Create(temp))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry("modrinth.index.json", CompressionLevel.Optimal);
                await using (var writer = entry.Open())
                    await JsonSerializer.SerializeAsync(writer, index, new JsonSerializerOptions { WriteIndented = true }, ct);
                for (var i = 0; i < included.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    progress?.Report(("Packing files", (double)i / Math.Max(1, included.Count)));
                    var file = included[i];
                    try
                    {
                        // Checked again as it's opened: the game may be running, and swap a file for a link meanwhile.
                        await using var source = Util.SafeFiles.OpenRead(root, file, modalRoot);
                        if (source is null) continue;
                        var packed = zip.CreateEntry("overrides/" + Relative(root, file), CompressionLevel.Optimal);
                        await using var into = packed.Open();
                        await source.CopyToAsync(into, ct);
                    }
                    catch (IOException) when (!ct.IsCancellationRequested)
                    {
                        // A file the game holds shut (a lock file): the pack does without it
                    }
                }
            }
            File.Move(temp, target, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
        progress?.Report(("Done", 1));
        return new ModpackExport(files.Count, included.Count);
    }

    private static string? LoaderKey(LoaderType loader) => loader switch
    {
        LoaderType.Fabric => "fabric-loader",
        LoaderType.Quilt => "quilt-loader",
        LoaderType.Forge => "forge",
        LoaderType.NeoForge => "neoforge",
        _ => null,
    };

    private static string Relative(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');

    private static async Task<string?> Sha1Async(string root, string path, string modalRoot, CancellationToken ct)
    {
        await using var stream = Util.SafeFiles.OpenRead(root, path, modalRoot);
        if (stream is null) return null;
        return Convert.ToHexString(await SHA1.HashDataAsync(stream, ct)).ToLowerInvariant();
    }
}
