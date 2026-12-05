using System.IO.Compression;
using Modal.Core.Net;
using Modal.Core.Util;

namespace Modal.Core.Minecraft;

/// <summary>A library selected for this machine: where it lives, where to fetch it, and how it's used.</summary>
public sealed record ResolvedLibrary(string Name, string Path, string? Url, string? Sha1, long? Size, bool IsNatives, ExtractRules? Extract);

/// <summary>Works out which files a resolved version needs and where they belong.</summary>
public sealed class GameFiles
{
    public const string MojangLibraries = "https://libraries.minecraft.net/";
    public const string ResourcesUrl = "https://resources.download.minecraft.net/";

    private readonly ModalPaths _paths;

    public GameFiles(ModalPaths paths)
    {
        _paths = paths;
    }

    /// <summary>
    /// Libraries that apply to this OS, de-duplicated so the first occurrence of each artifact wins
    /// (the merge puts loader libraries before vanilla ones).
    /// </summary>
    public IReadOnlyList<ResolvedLibrary> ResolveLibraries(VersionInfo version)
    {
        var result = new List<ResolvedLibrary>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var lib in version.Libraries)
        {
            if (string.IsNullOrWhiteSpace(lib.Name)) continue;
            if (lib.Clientreq == false) continue;
            if (!RuleEvaluator.IsAllowed(lib.Rules)) continue;

            // Regular (classpath) artifact.
            var hasLegacyNatives = lib.Natives is not null;
            var artifact = lib.Downloads?.Artifact;
            if (artifact is not null || !hasLegacyNatives)
            {
                var key = Maven.Key(lib.Name);
                if (seen.Add(key))
                {
                    var relPath = artifact?.Path ?? Maven.ToPath(lib.Name);
                    string? url = artifact is not null
                        ? artifact.Url
                        : Maven.CombineUrl(NormalizeRepository(lib.Url ?? MojangLibraries), relPath);
                    result.Add(new ResolvedLibrary(lib.Name, LibraryPath(relPath), string.IsNullOrWhiteSpace(url) ? null : url,
                        artifact?.Sha1 ?? lib.Sha1, artifact?.Size ?? lib.Size, IsNatives: false, null));
                }
            }

            // Legacy natives (pre-1.19): a classifier per OS whose contents must be extracted.
            if (hasLegacyNatives && lib.Natives!.TryGetValue(OsInfo.MojangName, out var classifier))
            {
                classifier = classifier.Replace("${arch}", OsInfo.NativesArch);
                var key = Maven.Key(lib.Name) + ":" + classifier;
                if (!seen.Add(key)) continue;

                if (lib.Downloads?.Classifiers?.TryGetValue(classifier, out var native) == true && native is not null)
                {
                    var relPath = native.Path ?? Maven.ToPath(lib.Name + ":" + classifier);
                    result.Add(new ResolvedLibrary(lib.Name, LibraryPath(relPath), native.Url, native.Sha1, native.Size, IsNatives: true, lib.Extract));
                }
                else
                {
                    var relPath = Maven.ToPath(lib.Name + ":" + classifier);
                    var url = Maven.CombineUrl(NormalizeRepository(lib.Url ?? MojangLibraries), relPath);
                    result.Add(new ResolvedLibrary(lib.Name, LibraryPath(relPath), url, null, null, IsNatives: true, lib.Extract));
                }
            }
        }

        return result;
    }

    public static IEnumerable<DownloadItem> LibraryDownloads(IEnumerable<ResolvedLibrary> libraries)
        => libraries.Where(l => l.Url is not null)
                    .Select(l => new DownloadItem(l.Url!, l.Path, l.Sha1, l.Size));

    /// <summary>Where a library goes; a path from a version file that would land outside libraries/ is refused.</summary>
    public string LibraryPath(string relativePath)
    {
        var path = Path.GetFullPath(Path.Combine(_paths.Libraries, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        return Security.SafePaths.IsInside(path, _paths.Libraries)
            ? path
            : throw new InvalidDataException($"A library path leads outside the libraries folder: {relativePath}");
    }

    /// <summary>Old Forge metadata still points at hosts that moved to HTTPS or new domains.</summary>
    public static string NormalizeRepository(string url)
    {
        if (url.StartsWith("http://files.minecraftforge.net/maven", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("https://files.minecraftforge.net/maven", StringComparison.OrdinalIgnoreCase))
            return "https://maven.minecraftforge.net/";
        if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            return "https://" + url["http://".Length..];
        return url;
    }

    /// <summary>Extracts legacy native libraries into <paramref name="nativesDir"/> (cleaned first).</summary>
    public static void ExtractNatives(IEnumerable<ResolvedLibrary> libraries, string nativesDir)
    {
        // Already there from the same jars: nothing to do (a start no longer unpacks them all again).
        var natives = libraries.Where(l => l.IsNatives && File.Exists(l.Path)).ToList();
        var stamp = string.Join("\n", natives.Select(l => $"{l.Path}|{new FileInfo(l.Path).Length}|{string.Join(",", l.Extract?.Exclude ?? new List<string>())}"));
        var stampFile = Path.Combine(nativesDir, ".modal-natives");
        try
        {
            if (File.Exists(stampFile))
            {
                var lines = File.ReadAllText(stampFile).Split("\n--\n");
                if (lines.Length == 2 && lines[0] == stamp
                    && lines[1].Split('\n', StringSplitOptions.RemoveEmptyEntries).All(name => File.Exists(Path.Combine(nativesDir, name))))
                    return;
            }
        }
        catch (IOException)
        {
            // unpacked again below
        }

        if (Directory.Exists(nativesDir))
        {
            try { Directory.Delete(nativesDir, recursive: true); } catch { /* files may be locked by a running game */ }
        }
        Directory.CreateDirectory(nativesDir);

        var extracted = new List<string>();
        var complete = true;
        foreach (var lib in natives)
        {
            using var zip = ZipFile.OpenRead(lib.Path);
            var excludes = lib.Extract?.Exclude ?? new List<string> { "META-INF/" };
            foreach (var entry in zip.Entries)
            {
                if (entry.FullName.EndsWith('/')) continue;
                if (excludes.Any(e => entry.FullName.StartsWith(e, StringComparison.OrdinalIgnoreCase))) continue;

                var target = Path.GetFullPath(Path.Combine(nativesDir, entry.FullName));
                if (!Security.SafePaths.IsInside(target, nativesDir)) continue; // zip-slip guard
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                try
                {
                    entry.ExtractToFile(target, overwrite: true);
                    extracted.Add(Path.GetRelativePath(nativesDir, target));
                }
                catch (IOException)
                {
                    complete = false; // in use by a running game
                }
            }
        }
        if (!complete) return;
        try { File.WriteAllText(stampFile, stamp + "\n--\n" + string.Join("\n", extracted)); }
        catch (IOException) { /* unpacked again next time */ }
    }

    /// <summary>Downloads the asset index and every asset object, then lays out legacy asset folders.</summary>
    public async Task<AssetIndexFile?> DownloadAssetsAsync(VersionInfo version, string gameDirectory,
        IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        var index = version.AssetIndex;
        if (index is null || string.IsNullOrEmpty(index.Url)) return null;

        var indexPath = Path.Combine(_paths.AssetIndexes, index.Id + ".json");
        if (!Downloader.IsValid(indexPath, index.Sha1, null))
            await Downloader.DownloadFileAsync(new DownloadItem(index.Url!, indexPath, index.Sha1), ct);

        var assets = await ModalJson.ReadFileAsync<AssetIndexFile>(indexPath, ct) ?? new AssetIndexFile();

        var items = assets.Objects.Values
            .DistinctBy(o => o.Hash)
            .Select(o => new DownloadItem(
                ResourcesUrl + o.Hash[..2] + "/" + o.Hash,
                Path.Combine(_paths.AssetObjects, o.Hash[..2], o.Hash),
                o.Hash,
                o.Size))
            .ToList();

        await Downloader.DownloadAsync(items, progress, ct);

        if (assets.Virtual || assets.MapToResources)
        {
            var targetRoot = assets.MapToResources
                ? Path.Combine(gameDirectory, "resources")
                : Path.Combine(_paths.Assets, "virtual", index.Id);

            foreach (var (name, obj) in assets.Objects)
            {
                var source = Path.Combine(_paths.AssetObjects, obj.Hash[..2], obj.Hash);
                var target = Path.Combine(targetRoot, name.Replace('/', Path.DirectorySeparatorChar));
                if (!Security.SafePaths.IsInside(target, targetRoot)) continue;
                // Not through a link the game made in its folder (it could aim one at any file of the player's).
                if (assets.MapToResources && Util.SafeFiles.PassesThroughLink(gameDirectory, target)) continue;
                if (File.Exists(target) && new FileInfo(target).Length == obj.Size) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                // In the game folder: a new file renamed into place, so a link swapped in meanwhile isn't written through.
                if (assets.MapToResources) Util.SafeFiles.CopyInto(gameDirectory, source, target);
                else File.Copy(source, target, overwrite: true);
            }
        }

        return assets;
    }

    public string VirtualAssetsDirectory(VersionInfo version)
        => Path.Combine(_paths.Assets, "virtual", version.AssetIndex?.Id ?? version.Assets ?? "legacy");

    /// <summary>Ensures <c>versions/&lt;baseId&gt;/&lt;baseId&gt;.jar</c> exists and returns its path.</summary>
    public async Task<string> EnsureClientJarAsync(VersionInfo vanilla, CancellationToken ct)
    {
        var path = _paths.VersionJar(vanilla.Id);
        if (vanilla.Downloads?.TryGetValue("client", out var client) == true && client.Url is not null)
            await Downloader.DownloadAsync(new[] { new DownloadItem(client.Url, path, client.Sha1, client.Size) }, null, ct);
        else if (!File.Exists(path))
            throw new FileNotFoundException($"Minecraft {vanilla.Id} has no client download.");
        return path;
    }

    /// <summary>
    /// Copies the vanilla jar next to a loader version as <c>&lt;id&gt;.jar</c>. Forge and NeoForge
    /// tell their bootstrapper to ignore a jar named after the launched version, so the name matters.
    /// </summary>
    public string EnsureVersionJar(string versionId, string baseId)
    {
        var basePath = _paths.VersionJar(baseId);
        if (versionId == baseId) return basePath;

        var target = _paths.VersionJar(versionId);
        var source = new FileInfo(basePath);
        var existing = new FileInfo(target);
        if (!existing.Exists || existing.Length != source.Length)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(basePath, target, overwrite: true);
        }
        return target;
    }

    /// <summary>Downloads Mojang's log4j configuration (which also neutralises Log4Shell on old versions).</summary>
    public async Task<string?> EnsureLoggingConfigAsync(VersionInfo version, CancellationToken ct)
    {
        var file = version.Logging?.Client?.File;
        if (file?.Url is null) return null;
        var path = Path.Combine(_paths.LogConfigs, file.Id);
        await Downloader.DownloadAsync(new[] { new DownloadItem(file.Url, path, file.Sha1, file.Size) }, null, ct);
        return path;
    }
}
