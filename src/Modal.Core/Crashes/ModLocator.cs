using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Modal.Core.Instances;
using Modal.Core.Loaders;
using Modal.Core.Mods;

namespace Modal.Core.Crashes;

/// <summary>A jar in an instance's mods folder, as far as a crash needs to know it.</summary>
public sealed class ModJar
{
    public required string FilePath { get; init; }
    public required string FileName { get; init; }
    public required bool Enabled { get; init; }
    public string Name { get; init; } = "";
    public string? Version { get; init; }

    /// <summary>Every mod id the jar answers to: its own, what it provides, and the ids of the jars bundled in it.</summary>
    public HashSet<string> Ids { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Its mixin configs ("sodium.mixins.json"), which mixin errors name.</summary>
    public HashSet<string> MixinConfigs { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The loaders it's made for (from which metadata files it has).</summary>
    public HashSet<LoaderType> Loaders { get; } = new();

    /// <summary>The id players know it by (the first one).</summary>
    public string? MainId { get; init; }

    /// <summary>The project it was installed from, for updating it.</summary>
    public ModRecord? Record { get; init; }

    public string DisplayName => Name.Length > 0 ? Name : Path.GetFileNameWithoutExtension(FileName);
}

/// <summary>
/// Finds the jar behind the names a crash mentions: a mod id ("sodium"), a bundled module ("fabric-rendering-v1"
/// is Fabric API), a mixin config, a class in a stack trace, or a file name. Reads each jar's metadata once.
/// </summary>
public sealed partial class ModLocator
{
    private readonly List<ModJar> _jars;

    private ModLocator(List<ModJar> jars) => _jars = jars;

    public IReadOnlyList<ModJar> Jars => _jars;

    public IEnumerable<ModJar> Enabled => _jars.Where(j => j.Enabled);

    public static ModLocator Load(Instance instance)
    {
        var jars = new List<ModJar>();
        if (!Directory.Exists(instance.ModsDirectory)) return new ModLocator(jars);
        var index = SafeIndex(instance);
        foreach (var path in Directory.EnumerateFiles(instance.ModsDirectory))
        {
            var name = Path.GetFileName(path);
            var enabled = name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase);
            var disabled = name.EndsWith(".jar" + InstalledModsService.DisabledSuffix, StringComparison.OrdinalIgnoreCase);
            if (!enabled && !disabled) continue;
            var baseName = disabled ? name[..^InstalledModsService.DisabledSuffix.Length] : name;
            index.TryGetValue(baseName, out var record);
            jars.Add(Read(path, baseName, enabled, record));
        }
        return new ModLocator(jars);
    }

    private static Dictionary<string, ModRecord> SafeIndex(Instance instance)
    {
        try { return ModInstaller.LoadIndex(instance); }
        catch { return new Dictionary<string, ModRecord>(); }
    }

    /// <summary>Ids that are the game or the loader itself, never a mod to blame.</summary>
    public static bool IsPlatformId(string id) => id.ToLowerInvariant() is "minecraft" or "java" or "fabricloader" or "fabric-loader"
        or "forge" or "neoforge" or "quilt_loader" or "quilt-loader" or "mixinextras" or "mcp" or "fml";

    public ModJar? ById(string? id)
    {
        if (string.IsNullOrWhiteSpace(id) || IsPlatformId(id)) return null;
        id = id.Trim().Trim('\'', '"');
        return _jars.FirstOrDefault(j => j.Enabled && j.MainId is { } main && main.Equals(id, StringComparison.OrdinalIgnoreCase))
               ?? _jars.FirstOrDefault(j => j.Enabled && j.Ids.Contains(id))
               ?? _jars.FirstOrDefault(j => j.Ids.Contains(id));
    }

    /// <summary>A jar that would provide <paramref name="id"/> but is turned off (and none that's on does).</summary>
    public ModJar? TurnedOff(string? id)
    {
        if (string.IsNullOrWhiteSpace(id) || IsPlatformId(id)) return null;
        id = id.Trim().Trim('\'', '"');
        if (_jars.Any(j => j.Enabled && j.Ids.Contains(id))) return null;
        return _jars.Where(j => !j.Enabled && j.Ids.Contains(id))
            .OrderByDescending(j => j.MainId?.Equals(id, StringComparison.OrdinalIgnoreCase) == true)
            .ThenByDescending(j => File.GetLastWriteTimeUtc(j.FilePath)) // the newest of several old copies
            .FirstOrDefault();
    }

    /// <summary>By the name players see ("Sodium"), as some messages use it.</summary>
    public ModJar? ByName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        name = name.Trim().Trim('\'', '"');
        return _jars.FirstOrDefault(j => j.Enabled && j.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
               ?? ById(name);
    }

    public ModJar? ByMixinConfig(string? config)
    {
        if (string.IsNullOrWhiteSpace(config)) return null;
        config = Path.GetFileName(config.Trim());
        return _jars.FirstOrDefault(j => j.Enabled && j.MixinConfigs.Contains(config));
    }

    public ModJar? ByFile(string? file)
    {
        if (string.IsNullOrWhiteSpace(file)) return null;
        var name = Path.GetFileName(file.Trim().Trim('\'', '"'));
        return _jars.FirstOrDefault(j => j.FileName.Equals(name, StringComparison.OrdinalIgnoreCase)
                                         || Path.GetFileName(j.FilePath).Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The jar that has a class ("me.jellysquid.mods.sodium.client.SodiumClientMod"), by looking inside.</summary>
    public ModJar? ByClass(string? className)
    {
        if (string.IsNullOrWhiteSpace(className)) return null;
        var entry = className.Split('$')[0].Replace('.', '/') + ".class";
        if (entry.StartsWith("net/minecraft/", StringComparison.Ordinal) || entry.StartsWith("java/", StringComparison.Ordinal)
            || entry.StartsWith("com/mojang/", StringComparison.Ordinal) || entry.StartsWith("org/spongepowered/", StringComparison.Ordinal)
            || entry.StartsWith("net/fabricmc/loader/", StringComparison.Ordinal) || entry.StartsWith("sun/", StringComparison.Ordinal)
            || entry.StartsWith("jdk/", StringComparison.Ordinal) || entry.StartsWith("net/minecraftforge/fml/", StringComparison.Ordinal)
            || entry.StartsWith("net/neoforged/fml/", StringComparison.Ordinal) || entry.StartsWith("cpw/mods/", StringComparison.Ordinal))
            return null;
        foreach (var jar in _jars.Where(j => j.Enabled))
        {
            try
            {
                // A plain file only: a pipe named like a jar would keep Modal waiting forever.
                using var zip = new ZipArchive(Util.SafeFiles.OpenRead(Path.GetDirectoryName(Path.GetFullPath(jar.FilePath))!, jar.FilePath)
                    ?? throw new IOException("Not a plain file."), ZipArchiveMode.Read);
                if (zip.GetEntry(entry) is not null) return jar;
            }
            catch
            {
                // Unreadable jar: not this one.
            }
        }
        return null;
    }

    /// <summary>
    /// The first mod named in a stack trace: the frames' classes, top to bottom, skipping the game, Java and loaders.
    /// </summary>
    public ModJar? FirstInStackTrace(string text, int maxFrames = 40)
    {
        var tried = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match frame in StackFrame().Matches(text))
        {
            var cls = frame.Groups[1].Value;
            var lastDot = cls.LastIndexOf('.');
            if (lastDot <= 0) continue;
            cls = cls[..lastDot]; // drop the method
            if (!tried.Add(cls)) continue;
            if (tried.Count > maxFrames) break;
            // Mixin-merged methods name their mod: "handler$zza000$sodium$onRender".
            var merged = MixinMergedMethod().Match(frame.Value);
            if (merged.Success && ById(merged.Groups[1].Value) is { } byMixin) return byMixin;
            if (ByClass(cls) is { } jar) return jar;
        }
        return null;
    }

    [GeneratedRegex(@"\bat\s+(?:[\w.\-]+(?:@[\w.\-]+)?/)?([\w$.]+)\(")]
    private static partial Regex StackFrame();

    [GeneratedRegex(@"\$[a-z]{3}\d{3}\$([a-z0-9_]+)\$")]
    private static partial Regex MixinMergedMethod();

    // ------------------------------------------------------------ reading jars

    private static ModJar Read(string path, string fileName, bool enabled, ModRecord? record)
    {
        string? name = null, version = null, mainId = null;
        var ids = new List<string>();
        var mixins = new List<string>();
        var loaders = new HashSet<LoaderType>();
        try
        {
            // A plain file only: a pipe named like a jar would keep Modal waiting forever.
            using var zip = new ZipArchive(Util.SafeFiles.OpenRead(Path.GetDirectoryName(Path.GetFullPath(path))!, path)
                ?? throw new IOException("Not a plain file."), ZipArchiveMode.Read);
            if (zip.GetEntry("fabric.mod.json") is { } fabric)
            {
                loaders.Add(LoaderType.Fabric);
                var json = ParseJson(fabric);
                mainId = json?["id"]?.GetValue<string>();
                name = json?["name"]?.GetValue<string>();
                version = json?["version"]?.GetValue<string>();
                if (mainId is not null) ids.Add(mainId);
                if (json?["provides"] is JsonArray provides) ids.AddRange(provides.Select(p => p?.GetValue<string>()).OfType<string>());
                if (json?["mixins"] is JsonArray mixinList)
                    mixins.AddRange(mixinList.Select(m => m is JsonValue ? m.GetValue<string>() : m?["config"]?.GetValue<string>()).OfType<string>());
                // Bundled jars (Fabric API's modules, libraries): their ids are this mod's too.
                foreach (var nested in zip.Entries.Where(e => e.FullName.StartsWith("META-INF/jars/", StringComparison.Ordinal)
                                                              && e.FullName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)
                                                              && e.Length < 20_000_000))
                    ids.AddRange(NestedIds(nested));
            }
            if (zip.GetEntry("quilt.mod.json") is { } quilt)
            {
                loaders.Add(LoaderType.Quilt);
                var loader = ParseJson(quilt)?["quilt_loader"];
                var id = loader?["id"]?.GetValue<string>();
                mainId ??= id;
                if (id is not null) ids.Add(id);
                name ??= loader?["metadata"]?["name"]?.GetValue<string>();
                version ??= loader?["version"]?.GetValue<string>();
            }
            foreach (var (tomlPath, loader) in new[] { ("META-INF/neoforge.mods.toml", LoaderType.NeoForge), ("META-INF/mods.toml", LoaderType.Forge) })
            {
                if (zip.GetEntry(tomlPath) is not { } toml) continue;
                loaders.Add(loader);
                // NeoForge also loads the older mods.toml format.
                if (loader == LoaderType.Forge) loaders.Add(LoaderType.NeoForge);
                var text = ReadText(toml);
                foreach (Match m in TomlModId().Matches(text))
                {
                    ids.Add(m.Groups[1].Value);
                    mainId ??= m.Groups[1].Value;
                }
                name ??= TomlDisplayName().Match(text) is { Success: true } dn ? dn.Groups[1].Value : null;
                foreach (Match m in TomlMixinConfig().Matches(text)) mixins.Add(m.Groups[1].Value);
            }
            if (zip.GetEntry("META-INF/MANIFEST.MF") is { } manifest
                && ManifestMixins().Match(ReadText(manifest)) is { Success: true } mm)
                mixins.AddRange(mm.Groups[1].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
            // Any mixin config at the top level counts (some jars don't list theirs).
            mixins.AddRange(zip.Entries.Where(e => !e.FullName.Contains('/') && e.FullName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                                                   && e.FullName.Contains("mixin", StringComparison.OrdinalIgnoreCase))
                .Select(e => e.FullName));
        }
        catch
        {
            // Unreadable (or not a jar at all): known by its file name only.
        }

        var jar = new ModJar
        {
            FilePath = path,
            FileName = fileName,
            Enabled = enabled,
            // (OptiFine's jar has no mod metadata.)
            Name = record?.Title is { Length: > 0 } title ? title
                : name ?? (fileName.Contains("optifine", StringComparison.OrdinalIgnoreCase) ? "OptiFine" : ""),
            Version = version ?? record?.VersionName,
            MainId = mainId,
            Record = record,
        };
        foreach (var id in ids) jar.Ids.Add(id);
        foreach (var m in mixins) jar.MixinConfigs.Add(Path.GetFileName(m));
        foreach (var l in loaders) jar.Loaders.Add(l);
        return jar;
    }

    private static IEnumerable<string> NestedIds(ZipArchiveEntry nested)
    {
        try
        {
            using var stream = nested.Open();
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            copy.Position = 0;
            using var inner = new ZipArchive(copy, ZipArchiveMode.Read);
            if (inner.GetEntry("fabric.mod.json") is not { } meta) return Array.Empty<string>();
            var json = ParseJson(meta);
            var list = new List<string>();
            if (json?["id"]?.GetValue<string>() is { } id) list.Add(id);
            if (json?["provides"] is JsonArray provides) list.AddRange(provides.Select(p => p?.GetValue<string>()).OfType<string>());
            return list;
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    private static JsonNode? ParseJson(ZipArchiveEntry entry)
    {
        try { return JsonNode.Parse(ReadText(entry), documentOptions: new System.Text.Json.JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = System.Text.Json.JsonCommentHandling.Skip }); }
        catch { return null; }
    }

    /// <summary>A text file in a jar, at most 1 MB unpacked (metadata is a few KB; more is a zip bomb).</summary>
    private static string ReadText(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var reader = new StreamReader(new MemoryStream(Util.SafeFiles.ReadCapped(stream, 1024 * 1024)));
        return reader.ReadToEnd();
    }

    [GeneratedRegex(@"(?m)^\s*modId\s*=\s*[""']([^""']+)[""']")]
    private static partial Regex TomlModId();

    [GeneratedRegex(@"(?m)^\s*displayName\s*=\s*[""']([^""']+)[""']")]
    private static partial Regex TomlDisplayName();

    [GeneratedRegex(@"(?m)^\s*config\s*=\s*[""']([^""']+\.json)[""']")]
    private static partial Regex TomlMixinConfig();

    [GeneratedRegex(@"(?m)^MixinConfigs:\s*(.+)$")]
    private static partial Regex ManifestMixins();
}
