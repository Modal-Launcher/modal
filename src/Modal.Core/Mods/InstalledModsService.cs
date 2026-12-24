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

/// <summary>What a mod's jar says about itself: see <see cref="InstalledModsService.TraitsOf"/>.</summary>
public sealed record ModTraits(IReadOnlyList<string> Ids, IReadOnlyList<string> Needs, bool ClientOnly)
{
    public static readonly ModTraits None = new(Array.Empty<string>(), Array.Empty<string>(), false);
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
            var file = new FileInfo(path);
            if (!file.Exists) continue; // (moved or deleted since the folder was read)

            result.Add(new InstalledMod
            {
                FileName = baseName,
                FilePath = path,
                Enabled = enabled,
                Size = file.Length,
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

    /// <summary>
    /// Turns a jar off by its path. Another jar that's off under that name already isn't written over: it stays, off, under
    /// a name of its own.
    /// </summary>
    public static void TurnOff(string path)
    {
        var off = path + DisabledSuffix;
        if (File.Exists(off) && !Util.Hashing.Sha1File(off).Equals(Util.Hashing.Sha1File(path), StringComparison.OrdinalIgnoreCase))
        {
            var plain = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path));
            var free = $"{plain}-2.jar{DisabledSuffix}";
            for (var n = 3; File.Exists(free) || File.Exists(free[..^DisabledSuffix.Length]); n++) free = $"{plain}-{n}.jar{DisabledSuffix}";
            File.Move(off, free);
        }
        File.Move(path, off, overwrite: true);
    }

    public static void Delete(Instance instance, InstalledMod mod)
    {
        if (File.Exists(mod.FilePath)) File.Delete(mod.FilePath);
        // Through the index's lock, so an install finishing at the same moment doesn't lose its record (or this change).
        // The record stays while the other copy (on or off) is still there.
        var other = mod.Enabled ? mod.FilePath + DisabledSuffix : Path.Combine(Path.GetDirectoryName(mod.FilePath)!, mod.FileName);
        if (File.Exists(other)) return;
        // (Off the calling thread: the UI thread waiting here must not be the one the wait comes back on.)
        Task.Run(() => ModInstaller.UpdateIndexAsync(instance, index => index.Remove(mod.FileName))).GetAwaiter().GetResult();
    }

    /// <summary>
    /// Another copy of a mod that's already here, left in the mods folder (an update that never finished, before
    /// updates went all or nothing): the loader would find the same mod twice and stop. A jar goes only when its mod id
    /// is shared with one Modal installed or the pack ships, and it is neither of those itself; it goes to the Recycle
    /// Bin. Jars that are turned off aren't loaded, so they neither go nor make another go. Returns the copies removed.
    /// </summary>
    public static IReadOnlyList<InstalledMod> RemoveLeftoverCopies(Instance instance)
    {
        if (!Directory.Exists(instance.ModsDirectory)) return Array.Empty<InstalledMod>();
        var index = ModInstaller.LoadIndex(instance);
        var owned = ModpackInstaller.ReadOwnedFiles(instance);
        bool Known(string fileName) => index.ContainsKey(fileName) || owned.Contains("mods/" + fileName);

        var jars = Directory.EnumerateFiles(instance.ModsDirectory)
            .Select(path => (Path: path, Name: Path.GetFileName(path)))
            .Where(j => j.Name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            .Select(j => (j.Path, File: j.Name, Meta: ReadMetadata(j.Path)))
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
                    else if (OperatingSystem.IsMacOS())
                        Mac.MacTrash.Move(path);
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
                    Enabled = true,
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

    /// <summary>
    /// What a jar says about itself that decides whether two people's mods go together: its mod ids (its own first, then
    /// the ones it stands in for), the ids of the mods it can't run without, and whether it only runs on the player's own
    /// side. Nothing is known (<see cref="ModTraits.None"/>) of a jar that doesn't say.
    /// </summary>
    public static ModTraits TraitsOf(string jarPath)
    {
        try
        {
            using var zip = new ZipArchive(Util.SafeFiles.OpenRead(Path.GetDirectoryName(Path.GetFullPath(jarPath))!, jarPath)
                ?? throw new IOException("Not a plain file."), ZipArchiveMode.Read);

            if (zip.GetEntry("fabric.mod.json") is { } fabric)
            {
                var json = JsonNode.Parse(ReadText(fabric));
                return Traits(new[] { Word(json?["id"]) }.Concat(Words(json?["provides"])),
                    json?["depends"] is JsonObject depends ? depends.Select(d => (string?)d.Key) : Array.Empty<string?>(), Word(json?["environment"]) == "client");
            }
            if (zip.GetEntry("quilt.mod.json") is { } quilt)
            {
                var json = JsonNode.Parse(ReadText(quilt));
                var loader = json?["quilt_loader"];
                // (Each is an id, or { "id": ..., "optional": true })
                var needs = (loader?["depends"] as JsonArray ?? new JsonArray())
                    .Where(d => d is not JsonObject o || o["optional"] is not JsonValue v || !v.TryGetValue<bool>(out var optional) || !optional);
                return Traits(new[] { Word(loader?["id"]) }.Concat(Words(loader?["provides"])), needs.Select(d => d is JsonObject o ? Word(o["id"]) : Word(d)),
                    Word(json?["minecraft"]?["environment"]) == "client");
            }
            if ((zip.GetEntry("META-INF/neoforge.mods.toml") ?? zip.GetEntry("META-INF/mods.toml")) is { } toml) return TomlTraits(ReadText(toml));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException
                                       or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            // It says nothing Modal can read
        }
        return ModTraits.None;
    }

    private static string? Word(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static IEnumerable<string?> Words(JsonNode? list) =>
        (list as JsonArray ?? new JsonArray()).Select(n => n is JsonObject o ? Word(o["id"]) : Word(n));

    private static ModTraits Traits(IEnumerable<string?> ids, IEnumerable<string?> needs, bool clientOnly)
    {
        static List<string> Clean(IEnumerable<string?> words) =>
            words.Where(w => w is { Length: > 0 and <= 80 }).Select(w => w!).Distinct(StringComparer.OrdinalIgnoreCase).Take(100).ToList();
        var own = Clean(ids);
        return new ModTraits(own, Clean(needs).Where(n => !own.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList(), clientOnly);
    }

    /// <summary>Forge's and NeoForge's file: its [[mods]], and which of its [[dependencies.*]] the mod can't do without.</summary>
    private static ModTraits TomlTraits(string text)
    {
        var ids = new List<string?>();
        var needs = new List<string?>();
        var clientOnly = false;
        var section = "";
        string? id = null, type = null;
        bool? mandatory = null;
        void End()
        {
            if (section == "mods") ids.Add(id);
            // Forge: mandatory=true. NeoForge: type="required", which is also what it means to leave it out
            else if (section.StartsWith("dependencies", StringComparison.Ordinal) && (type is null ? mandatory ?? true : type.Equals("required", StringComparison.OrdinalIgnoreCase))) needs.Add(id);
            (id, type, mandatory) = (null, null, null);
        }
        foreach (Match line in Regex.Matches(text, @"(?m)^[ \t]*(?:\[\[?[ \t]*(?<section>[^\]\r\n]+?)[ \t]*\]\]?|(?<key>modId|type|mandatory|clientSideOnly)[ \t]*=[ \t]*[""']?(?<value>[^""'\s#]+))"))
        {
            if (line.Groups["section"].Success)
            {
                End();
                section = line.Groups["section"].Value;
                continue;
            }
            var value = line.Groups["value"].Value;
            switch (line.Groups["key"].Value)
            {
                case "modId": id = value; break;
                case "type": type = value; break;
                case "mandatory": mandatory = value == "true"; break;
                default: clientOnly |= value == "true"; break;
            }
        }
        End();
        return Traits(ids, needs, clientOnly);
    }

    /// <summary>
    /// The loaders a jar says it's for, by the file each of them looks for in it (a jar made for several has one for
    /// each). Quilt runs Fabric mods. Empty when it isn't a mod, or can't be read.
    /// </summary>
    public static IReadOnlySet<Loaders.LoaderType> LoadersOf(string jarPath, string gameVersion)
    {
        var result = new HashSet<Loaders.LoaderType>();
        try
        {
            using var zip = new ZipArchive(Util.SafeFiles.OpenRead(Path.GetDirectoryName(Path.GetFullPath(jarPath))!, jarPath)
                ?? throw new IOException("Not a plain file."), ZipArchiveMode.Read);
            if (zip.GetEntry("fabric.mod.json") is not null)
            {
                result.Add(Loaders.LoaderType.Fabric);
                result.Add(Loaders.LoaderType.Quilt);
            }
            if (zip.GetEntry("quilt.mod.json") is not null) result.Add(Loaders.LoaderType.Quilt);
            if (zip.GetEntry("META-INF/neoforge.mods.toml") is not null) result.Add(Loaders.LoaderType.NeoForge);
            if (zip.GetEntry("META-INF/mods.toml") is not null)
            {
                // NeoForge kept Forge's file name until Minecraft 1.20.5: on those versions it doesn't say which of the two
                // the jar is for
                var shared = Util.VersionComparer.Instance.Compare(gameVersion, "1.20.2") >= 0 && Util.VersionComparer.Instance.Compare(gameVersion, "1.20.5") < 0;
                if (!shared) result.Add(Loaders.LoaderType.Forge);
            }
            else if (zip.GetEntry("mcmod.info") is not null && Util.VersionComparer.Instance.Compare(gameVersion, "1.13") < 0) result.Add(Loaders.LoaderType.Forge);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            // not a jar Modal can read: it says nothing
        }
        return result;
    }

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
