using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Modal.Core.Instances;
using Modal.Core.Security;

namespace Modal.Core.Mods;

public sealed class InstalledMod
{
    public required string FileName { get; init; }
    public required string FilePath { get; init; }
    public required bool Enabled { get; init; }
    public required long Size { get; init; }
    public string DisplayName { get; init; } = "";
    public string? Version { get; init; }
    public string? Description { get; init; }
    public string? Authors { get; init; }

    /// <summary>Icon image bytes read from the jar (fabric.mod.json / mods.toml), if any.</summary>
    public byte[]? IconBytes { get; set; }

    public string? IconUrl { get; init; }
    public ModRecord? Record { get; init; }
}

/// <summary>Lists, enables/disables and removes the jars in an instance's mods folder.</summary>
public static class InstalledModsService
{
    public const string DisabledSuffix = ".disabled";

    public static IReadOnlyList<InstalledMod> List(Instance instance)
    {
        if (!Directory.Exists(instance.ModsDirectory)) return Array.Empty<InstalledMod>();
        var index = ModInstaller.LoadIndex(instance);
        var result = new List<InstalledMod>();

        foreach (var path in Directory.EnumerateFiles(instance.ModsDirectory))
        {
            var name = Path.GetFileName(path);
            var enabled = name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase);
            var disabled = name.EndsWith(".jar" + DisabledSuffix, StringComparison.OrdinalIgnoreCase);
            if (!enabled && !disabled) continue;

            var baseName = disabled ? name[..^DisabledSuffix.Length] : name;
            index.TryGetValue(baseName, out var record);
            var meta = ReadMetadata(path);

            result.Add(new InstalledMod
            {
                FileName = baseName,
                FilePath = path,
                Enabled = enabled,
                Size = new FileInfo(path).Length,
                DisplayName = record?.Title ?? meta.Name ?? Path.GetFileNameWithoutExtension(baseName),
                Version = meta.Version ?? record?.VersionName,
                Description = meta.Description,
                Authors = meta.Authors,
                IconBytes = meta.Icon,
                IconUrl = record?.IconUrl,
                Record = record,
            });
        }

        return result.OrderBy(m => m.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static string SetEnabled(InstalledMod mod, bool enabled)
    {
        if (mod.Enabled == enabled) return mod.FilePath;
        var dir = Path.GetDirectoryName(mod.FilePath)!;
        var target = Path.Combine(dir, enabled ? mod.FileName : mod.FileName + DisabledSuffix);
        // foo.jar and foo.jar.disabled can both be listed as foo.jar: don't destroy the other jar on a toggle.
        var sameFile = SafePaths.SameFile(mod.FilePath, target);
        if (!sameFile && File.Exists(target))
            throw new IOException($"A file named {Path.GetFileName(target)} already exists; rename one of the two mods first.");
        File.Move(mod.FilePath, target, overwrite: false);
        return target;
    }

    public static void Delete(Instance instance, InstalledMod mod)
    {
        if (File.Exists(mod.FilePath)) File.Delete(mod.FilePath);
        var index = ModInstaller.LoadIndex(instance);
        if (index.Remove(mod.FileName)) ModInstaller.SaveIndex(instance, index);
    }

    /// <summary>
    /// Another copy of a mod that's already here, left in the mods folder (an update that never finished, before
    /// updates went all or nothing): the loader would find the same mod twice and stop. A jar goes only when its mod id
    /// is shared with one Modal installed or the pack ships, and it is neither of those itself; it goes to the Recycle
    /// Bin. Returns the copies removed.
    /// </summary>
    public static IReadOnlyList<InstalledMod> RemoveLeftoverCopies(Instance instance)
    {
        if (!Directory.Exists(instance.ModsDirectory)) return Array.Empty<InstalledMod>();
        var index = ModInstaller.LoadIndex(instance);
        var owned = ModpackInstaller.ReadOwnedFiles(instance);
        bool Known(string fileName) => index.ContainsKey(fileName) || owned.Contains("mods/" + fileName);

        var jars = Directory.EnumerateFiles(instance.ModsDirectory)
            .Select(path => (Path: path, Name: Path.GetFileName(path)))
            .Where(j => j.Name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) || j.Name.EndsWith(".jar" + DisabledSuffix, StringComparison.OrdinalIgnoreCase))
            .Select(j => (j.Path, File: j.Name.EndsWith(DisabledSuffix, StringComparison.OrdinalIgnoreCase) ? j.Name[..^DisabledSuffix.Length] : j.Name))
            .Select(j => (j.Path, j.File, Meta: ReadMetadata(j.Path)))
            .Where(j => j.Meta.Id is { Length: > 0 })
            .ToList();

        var removed = new List<InstalledMod>();
        foreach (var copies in jars.GroupBy(j => j.Meta.Id!, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            if (!copies.Any(c => Known(c.File))) continue; // which one is wanted isn't Modal's to guess
            foreach (var (path, file, meta) in copies.Where(c => !Known(c.File)))
            {
                try
                {
                    if (OperatingSystem.IsWindows())
                        Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path,
                            Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                    else
                        File.Delete(path);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
                {
                    continue; // in use: the next time
                }
                removed.Add(new InstalledMod
                {
                    FileName = file,
                    FilePath = path,
                    Enabled = !path.EndsWith(DisabledSuffix, StringComparison.OrdinalIgnoreCase),
                    Size = 0,
                    DisplayName = meta.Name ?? Path.GetFileNameWithoutExtension(file),
                    Version = meta.Version,
                });
            }
        }
        return removed;
    }

    private sealed record Metadata(string? Name, string? Version, string? Description, string? Authors, byte[]? Icon, string? Id = null);

    /// <summary>The mod id a jar declares (fabric.mod.json, quilt.mod.json, mods.toml), or null when it has none.</summary>
    public static string? ModIdOf(string jarPath) => ReadMetadata(jarPath).Id is { Length: > 0 } id ? id : null;

    /// <summary>The mod ids of the jars in <paramref name="modsDirectory"/> (turned off ones too), each with its file path.</summary>
    public static Dictionary<string, string> ModIds(string modsDirectory)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(modsDirectory)) return result;
        foreach (var path in Directory.EnumerateFiles(modsDirectory))
        {
            var name = Path.GetFileName(path);
            if (!name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) && !name.EndsWith(".jar" + DisabledSuffix, StringComparison.OrdinalIgnoreCase)) continue;
            if (ModIdOf(path) is { } id) result.TryAdd(id, path);
        }
        return result;
    }

    private static Metadata ReadMetadata(string jarPath)
    {
        try
        {
            // A plain file only: a pipe named like a jar would keep Modal waiting forever.
            using var zip = new ZipArchive(Util.SafeFiles.OpenRead(Path.GetDirectoryName(Path.GetFullPath(jarPath))!, jarPath)
                ?? throw new IOException("Not a plain file."), ZipArchiveMode.Read);

            if (zip.GetEntry("fabric.mod.json") is { } fabric)
            {
                var json = JsonNode.Parse(ReadText(fabric));
                var icon = IconPath(json?["icon"]);
                var authors = json?["authors"]?.AsArray().Select(a => a is JsonValue ? a.GetValue<string>() : a?["name"]?.GetValue<string>())
                    .Where(a => !string.IsNullOrEmpty(a));
                return new Metadata(json?["name"]?.GetValue<string>(), json?["version"]?.GetValue<string>(),
                    json?["description"]?.GetValue<string>(), authors is null ? null : string.Join(", ", authors),
                    ReadBytes(zip, icon), json?["id"]?.GetValue<string>());
            }

            if (zip.GetEntry("quilt.mod.json") is { } quilt)
            {
                var loader = JsonNode.Parse(ReadText(quilt))?["quilt_loader"];
                var meta = loader?["metadata"];
                return new Metadata(meta?["name"]?.GetValue<string>(), loader?["version"]?.GetValue<string>(),
                    meta?["description"]?.GetValue<string>(), null, ReadBytes(zip, IconPath(meta?["icon"])),
                    loader?["id"]?.GetValue<string>());
            }

            var toml = zip.GetEntry("META-INF/neoforge.mods.toml") ?? zip.GetEntry("META-INF/mods.toml");
            if (toml is not null)
            {
                var text = ReadText(toml);
                var version = TomlValue(text, "version");
                if (version is null || version.Contains("${", StringComparison.Ordinal))
                    version = ManifestVersion(zip) ?? version;
                return new Metadata(TomlValue(text, "displayName"), version, TomlValue(text, "description"),
                    TomlValue(text, "authors"), ReadBytes(zip, TomlValue(text, "logoFile")), TomlValue(text, "modId"));
            }
        }
        catch
        {
            // Not a valid jar or unreadable metadata: show the file name.
        }
        return new Metadata(null, null, null, null, null);
    }

    /// <summary>Fabric and Quilt both allow an icon object mapping resolutions to paths (as well as a single path).</summary>
    private static string? IconPath(JsonNode? icon)
    {
        try
        {
            return icon is JsonObject resolutions ? resolutions.LastOrDefault().Value?.GetValue<string>() : icon?.GetValue<string>();
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException)
        {
            return null; // a broken icon must not cost the mod its name, version or id
        }
    }

    private static string? TomlValue(string toml, string key)
    {
        var match = Regex.Match(toml, $@"(?m)^\s*{Regex.Escape(key)}\s*=\s*(?:'''([\s\S]*?)'''|""""""([\s\S]*?)""""""|""([^""]*)""|'([^']*)')");
        if (!match.Success) return null;
        for (var g = 1; g <= 4; g++)
            if (match.Groups[g].Success) return match.Groups[g].Value.Trim();
        return null;
    }

    private static string? ManifestVersion(ZipArchive zip)
    {
        var manifest = zip.GetEntry("META-INF/MANIFEST.MF");
        if (manifest is null) return null;
        foreach (var line in ReadText(manifest).Split('\n'))
        {
            if (line.StartsWith("Implementation-Version:", StringComparison.OrdinalIgnoreCase))
                return line["Implementation-Version:".Length..].Trim();
        }
        return null;
    }

    private static byte[]? ReadBytes(ZipArchive zip, string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var entry = zip.GetEntry(path.TrimStart('/'));
        if (entry is null || entry.Length > 2_000_000) return null;
        using var stream = entry.Open();
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    /// <summary>A text file in a jar, at most 1 MB unpacked (metadata is a few KB; more is a zip bomb).</summary>
    private static string ReadText(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var reader = new StreamReader(new MemoryStream(Util.SafeFiles.ReadCapped(stream, 1024 * 1024)));
        return reader.ReadToEnd();
    }
}
