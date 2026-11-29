using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Modal.Core.Security;

/// <summary>One font found in a pack, with where it is and whether it's built the way a font file should be.</summary>
public sealed record PackFont(string Path, long Size, bool IsMalformed, string? Problem, bool IsUsedByFontSettings);

/// <summary>What a pack holds that the "minecraft2shell" font exploit needs.</summary>
public sealed record PackScanResult(
    string Name,
    IReadOnlyList<PackFont> Fonts,
    int FontSettings,
    int ArchivesOpened,
    IReadOnlyList<string> Skipped)
{
    public bool HasFonts => Fonts.Count > 0;
    public int MalformedCount => Fonts.Count(f => f.IsMalformed);
}

/// <summary>
/// Looks through a resource pack, modpack or mod for what the "minecraft2shell" exploit (November 2026) needs: a
/// TrueType/OpenType font, loaded by a font setting of type "ttf". Without one a pack can't carry it. Every font is
/// also checked for being built the way a font file is (its header and table directory inside the file); a crafted
/// font often isn't. This can't prove a font is safe: it says where the fonts are and which look wrong.
/// Packs inside packs (a modpack's resource packs, mods) are opened too, a few levels deep.
/// </summary>
public static partial class PackScanner
{
    private const int MaxDepth = 4;
    private const long MaxNestedBytes = 256L * 1024 * 1024;
    private const long MaxFontBytes = 64L * 1024 * 1024;

    private static readonly string[] FontExtensions = { ".ttf", ".otf", ".ttc", ".otc" };
    private static readonly string[] ArchiveExtensions = { ".zip", ".jar", ".mrpack" };

    /// <summary>A file the scanner can open: an archive, or a folder (a resource pack not zipped).</summary>
    public static bool CanScan(string path) =>
        Directory.Exists(path) || ArchiveExtensions.Contains(Path.GetExtension(path).ToLowerInvariant())
                               || FontExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    public static PackScanResult Scan(string path, CancellationToken ct = default)
    {
        var scan = new Walker(ct);
        var name = Path.GetFileName(path.TrimEnd('/', '\\'));
        if (Directory.Exists(path))
        {
            scan.Folder(path);
        }
        else if (FontExtensions.Contains(Path.GetExtension(path).ToLowerInvariant()))
        {
            using var file = File.OpenRead(path);
            scan.Font(name, file, file.Length);
        }
        else
        {
            using var file = File.OpenRead(path);
            using var zip = new ZipArchive(file, ZipArchiveMode.Read);
            scan.Archive(zip, "", 0);
        }
        return scan.Result(name);
    }

    private sealed class Walker(CancellationToken ct)
    {
        private readonly List<PackFont> _fonts = new();
        private readonly HashSet<string> _referenced = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _skipped = new();
        private int _settings, _archives;

        public PackScanResult Result(string name)
        {
            // A font a "ttf" setting names is the kind the game actually loads.
            var fonts = _fonts.Select(f => f with { IsUsedByFontSettings = _referenced.Contains(ResourceKey(f.Path) ?? "") }).ToList();
            return new PackScanResult(name, fonts, _settings, _archives, _skipped);
        }

        public void Folder(string root)
        {
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                ct.ThrowIfCancellationRequested();
                var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                using var stream = File.OpenRead(file);
                Entry(relative, stream, stream.Length, 0);
            }
        }

        public void Archive(ZipArchive zip, string prefix, int depth)
        {
            _archives++;
            foreach (var entry in zip.Entries)
            {
                ct.ThrowIfCancellationRequested();
                if (entry.FullName.EndsWith('/')) continue;
                using var stream = entry.Open();
                Entry(prefix + entry.FullName.Replace('\\', '/'), stream, entry.Length, depth);
            }
        }

        private void Entry(string path, Stream stream, long length, int depth)
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ArchiveExtensions.Contains(ext))
            {
                if (depth + 1 >= MaxDepth || length > MaxNestedBytes)
                {
                    _skipped.Add(path);
                    return;
                }
                var copy = Buffer(stream, length);
                try
                {
                    using var nested = new ZipArchive(copy, ZipArchiveMode.Read);
                    Archive(nested, path + "!/", depth + 1);
                }
                catch (InvalidDataException)
                {
                    _skipped.Add(path); // not a zip after all
                }
                return;
            }

            if (ext == ".json")
            {
                if (IsFontSettingsFile(path)) FontSettings(stream);
                return;
            }

            var named = FontExtensions.Contains(ext);
            if (!named && !IsFontFolder(path)) return;
            if (length > MaxFontBytes)
            {
                if (named) _fonts.Add(new PackFont(path, length, true, "Far bigger than any font", false));
                return;
            }
            var data = Buffer(stream, length);
            // In a font folder a file counts by what it is, not its name (a setting can give the game any name).
            if (!named && !LooksLikeFont(data)) return;
            Font(path, data, data.Length);
        }

        public void Font(string path, Stream stream, long length)
        {
            var data = stream is MemoryStream m ? m : Buffer(stream, length);
            var problem = FontProblem(data.ToArray());
            _fonts.Add(new PackFont(path, length, problem is not null, problem, false));
        }

        /// <summary>A font setting (assets/ns/font/*.json): each "ttf" provider names a font file the game loads.</summary>
        private void FontSettings(Stream stream)
        {
            try
            {
                using var doc = JsonDocument.Parse(stream);
                if (!doc.RootElement.TryGetProperty("providers", out var providers) || providers.ValueKind != JsonValueKind.Array) return;
                _settings++;
                foreach (var provider in providers.EnumerateArray())
                {
                    if (provider.ValueKind != JsonValueKind.Object) continue;
                    if (!provider.TryGetProperty("type", out var type) || type.GetString() is not { } kind) continue;
                    if (!kind.EndsWith("ttf", StringComparison.OrdinalIgnoreCase)) continue;
                    if (provider.TryGetProperty("file", out var file) && file.GetString() is { } reference)
                        _referenced.Add(Normalise(reference));
                }
            }
            catch (JsonException)
            {
                // not a font setting the game could read either
            }
        }

        private static MemoryStream Buffer(Stream stream, long length)
        {
            var copy = new MemoryStream(length is > 0 and < int.MaxValue ? (int)length : 0);
            stream.CopyTo(copy);
            copy.Position = 0;
            return copy;
        }
    }

    // ------------------------------------------------------------ where fonts live

    [GeneratedRegex(@"(^|/)assets/[^/]+/font/", RegexOptions.IgnoreCase)]
    private static partial Regex FontFolder();

    private static bool IsFontFolder(string path) => FontFolder().IsMatch(path) && !path.EndsWith(".json", StringComparison.OrdinalIgnoreCase);

    private static bool IsFontSettingsFile(string path) => FontFolder().IsMatch(path);

    /// <summary>"minecraft:arial.ttf" for a file at assets/minecraft/font/arial.ttf (how a setting names it).</summary>
    private static string? ResourceKey(string path)
    {
        var inner = path.Contains("!/") ? path[(path.LastIndexOf("!/", StringComparison.Ordinal) + 2)..] : path;
        var match = Regex.Match(inner, @"(?:^|/)assets/([^/]+)/font/(.+)$", RegexOptions.IgnoreCase);
        return match.Success ? $"{match.Groups[1].Value}:{match.Groups[2].Value}".ToLowerInvariant() : null;
    }

    private static string Normalise(string reference)
    {
        var key = reference.Contains(':') ? reference : "minecraft:" + reference;
        return key.ToLowerInvariant();
    }

    // ------------------------------------------------------------ is it built like a font?

    private static bool LooksLikeFont(MemoryStream data)
    {
        if (data.Length < 4) return false;
        var bytes = data.GetBuffer();
        var tag = ReadUInt32(bytes, 0);
        return tag is 0x00010000 or 0x4F54544F /* OTTO */ or 0x74727565 /* true */ or 0x74746366 /* ttcf */;
    }

    /// <summary>
    /// Why a font isn't built like one, or null when it is: a known header, a table directory that fits in the
    /// file, and every table inside the file, none repeated. (Collections: each font in it, the same way.)
    /// </summary>
    public static string? FontProblem(byte[] data)
    {
        if (data.Length < 12) return "Too small to be a font";
        var tag = ReadUInt32(data, 0);
        if (tag == 0x74746366) // ttcf: a collection of fonts
        {
            var count = ReadUInt32(data, 8);
            if (count is 0 or > 256) return "A font collection with an impossible number of fonts";
            if (12 + count * 4 > data.Length) return "A font collection whose list runs past the end of the file";
            for (var i = 0u; i < count; i++)
            {
                var offset = ReadUInt32(data, 12 + (int)i * 4);
                if (offset >= data.Length) return "A font collection pointing past the end of the file";
                if (SfntProblem(data, (int)offset) is { } problem) return problem;
            }
            return null;
        }
        return SfntProblem(data, 0);
    }

    private static string? SfntProblem(byte[] data, int start)
    {
        if (start + 12 > data.Length) return "The font's header runs past the end of the file";
        var version = ReadUInt32(data, start);
        if (version is not (0x00010000 or 0x4F54544F or 0x74727565)) return "Not a TrueType or OpenType font inside";
        var tables = ReadUInt16(data, start + 4);
        if (tables is 0 or > 128) return "An impossible number of tables";
        var directoryEnd = start + 12L + tables * 16L;
        if (directoryEnd > data.Length) return "Its table list runs past the end of the file";

        var seen = new HashSet<uint>();
        for (var i = 0; i < tables; i++)
        {
            var at = start + 12 + i * 16;
            var tableTag = ReadUInt32(data, at);
            var offset = ReadUInt32(data, at + 8);
            var length = ReadUInt32(data, at + 12);
            if (!seen.Add(tableTag)) return $"The \"{TagName(tableTag)}\" table is listed twice";
            if ((long)offset + length > data.Length) return $"The \"{TagName(tableTag)}\" table runs past the end of the file";
            if (offset >= start && offset < directoryEnd && length > 0) return $"The \"{TagName(tableTag)}\" table overlaps the table list";
        }
        // Every font the game can draw has these; one without them is unusual at best.
        foreach (var required in new[] { "cmap", "head", "maxp" })
            if (!seen.Contains(Tag(required))) return $"No \"{required}\" table, which every usable font has";
        return null;
    }

    private static uint Tag(string s) => (uint)(s[0] << 24 | s[1] << 16 | s[2] << 8 | s[3]);

    private static string TagName(uint tag) =>
        new(new[] { (char)(tag >> 24), (char)(tag >> 16 & 0xFF), (char)(tag >> 8 & 0xFF), (char)(tag & 0xFF) }.Select(c => c is >= ' ' and <= '~' ? c : '?').ToArray());

    private static uint ReadUInt32(byte[] b, int at) => (uint)(b[at] << 24 | b[at + 1] << 16 | b[at + 2] << 8 | b[at + 3]);
    private static ushort ReadUInt16(byte[] b, int at) => (ushort)(b[at] << 8 | b[at + 1]);
}
