using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Modal.Core.Loaders;
using Modal.Core.Mods;
using Modal.Core.Security;
using Modal.Core.Util;

namespace Modal.Core.Import;

/// <summary>
/// One of Prism Launcher's instances as Modal understands it: what it's called, which Minecraft and loader it's on, what
/// it has been played, and where its files are. What Modal has no place for is in <see cref="LeftOut"/>, and why it can't be
/// taken at all in <see cref="Problem"/>.
/// </summary>
public sealed partial class PrismInstance
{
    private const long MaxFile = 16 * 1024 * 1024;

    private PrismInstance(string directory)
    {
        Directory = directory;
        Name = Clean(Id, 120) is { Length: > 0 } id ? id : "Instance";
    }

    /// <summary>Its folder in Prism Launcher's.</summary>
    public string Directory { get; }

    /// <summary>Its folder's name, which sets two of the same name apart.</summary>
    public string Id => Path.GetFileName(Directory);

    public string Name { get; private set; }
    public string GameVersion { get; private set; } = "";
    public LoaderType Loader { get; private set; }
    public string? LoaderVersion { get; private set; }

    public DateTimeOffset? LastPlayed { get; private set; }
    public long PlaytimeSeconds { get; private set; }

    /// <summary>Set only when they were changed for this one instance.</summary>
    public int? MemoryMb { get; private set; }
    public string? JvmArguments { get; private set; }
    public int? WindowWidth { get; private set; }
    public int? WindowHeight { get; private set; }

    /// <summary>The modpack it was made from, when it came from one of the two sites Modal knows.</summary>
    public ModSource PackSource { get; private set; }
    public string? PackProjectId { get; private set; }
    public string? PackVersionId { get; private set; }
    public string? PackVersionName { get; private set; }

    public PrismGroup? Group { get; private set; }

    /// <summary>The picture picked for it. The ones that come with Prism Launcher are its own, and aren't taken.</summary>
    public string? IconPath { get; private set; }

    /// <summary>The folder the game runs in, or null when it has never been started.</summary>
    public string? GameFolder { get; private set; }

    /// <summary>What stays behind because Modal has nothing like it, or won't run it: "LiteLoader", "2 jar mods", "its notes".</summary>
    public IReadOnlyList<string> LeftOut { get; private set; } = Array.Empty<string>();

    /// <summary>Why Modal can't take it, in a sentence; null when it can.</summary>
    public string? Problem { get; private set; }

    // ------------------------------------------------------------ its files

    /// <summary>Counts its files, which takes a while when there are many: not on the UI thread. When some can't be got to, that's its <see cref="Problem"/>.</summary>
    public GameFolderSize Measure(CancellationToken ct = default)
    {
        try
        {
            if (GameFolder is { } folder) return GameFolderCopy.Measure(folder, ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Problem ??= "Part of its game folder can't be read.";
        }
        return new GameFolderSize(0, 0, 0, Array.Empty<string>());
    }

    /// <summary>The world a game has open in it now, if any.</summary>
    public string? OpenWorld() => GameFolder is { } folder ? GameFolderCopy.OpenWorld(folder) : null;

    /// <summary>What stays behind, in a sentence; null when it's nothing. What does of its game folder is known once it's been measured.</summary>
    /// <param name="say">Puts a text in Modal's language: each thing by itself, as they come in any number and order.</param>
    public string? NoteWith(GameFolderSize? size, Func<string, string>? say = null)
    {
        say ??= text => text;
        var all = LeftOut.Concat(size?.LeftOut ?? Array.Empty<string>()).Select(say).ToList();
        return all.Count switch
        {
            0 => null,
            1 => say($"Modal leaves out {all[0]}."),
            _ => say($"Modal leaves out {string.Join(", ", all.Take(all.Count - 1))}{say(" and ")}{all[^1]}."),
        };
    }

    // ------------------------------------------------------------ reading

    private static readonly Dictionary<string, LoaderType> Loaders = new(StringComparer.Ordinal)
    {
        ["net.fabricmc.fabric-loader"] = LoaderType.Fabric,
        ["org.quiltmc.quilt-loader"] = LoaderType.Quilt,
        ["net.minecraftforge"] = LoaderType.Forge,
        ["net.neoforged"] = LoaderType.NeoForge,
    };

    /// <summary>Parts Modal has its own way of getting.</summary>
    private static readonly HashSet<string> Usual = new(StringComparer.Ordinal)
    {
        "net.minecraft", "org.lwjgl", "org.lwjgl3", "net.fabricmc.intermediary", "org.quiltmc.hashed",
    };

    /// <summary>The instance in a folder with an instance.cfg; null for a kind of folder Prism Launcher doesn't list either.</summary>
    internal static PrismInstance? Read(string directory, PrismFolder folder)
    {
        var instance = new PrismInstance(directory);
        try
        {
            if (SafeFiles.ReadAllText(directory, Path.Combine(directory, "instance.cfg"), MaxFile) is not { } text)
            {
                instance.Problem = "Its settings can't be read.";
                return instance;
            }
            var settings = QtSettings.Read(text, "InstanceType", "name", "iconKey", "notes", "lastLaunchTime", "totalTimePlayed",
                "OverrideMemory", "MaxMemAlloc", "OverrideJavaArgs", "JvmArgs", "OverrideWindow", "LaunchMaximized", "MinecraftWinWidth", "MinecraftWinHeight",
                "OverrideCommands", "OverrideLaunchCmd", "PreLaunchCommand", "WrapperCommand", "PostExitCommand", "OverrideEnv", "Env",
                "ManagedPack", "ManagedPackType", "ManagedPackID", "ManagedPackVersionID", "ManagedPackVersionName");
            if (settings.GetValueOrDefault("InstanceType") is { Length: > 0 } type && type != "OneSix") return null;
            var arguments = instance.ReadSettings(settings);
            instance.Group = folder.Groups.GetValueOrDefault(instance.Id);
            instance.IconPath = Icon(folder, settings.GetValueOrDefault("iconKey"));
            var leftOut = new List<string>();
            instance.ReadParts(leftOut);
            if (arguments > 0) leftOut.Add(arguments == 1 ? "1 Java argument" : $"{arguments} Java arguments");
            instance.NoteSettings(settings, leftOut);
            instance.LeftOut = leftOut;
            instance.FindGameFolder();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            instance.Problem ??= "Its settings can't be read.";
        }
        return instance;
    }

    /// <summary>Its name, times and settings. Returns how many of its Java arguments stay behind.</summary>
    private int ReadSettings(Dictionary<string, string> settings)
    {
        string? Text(string name) => settings.GetValueOrDefault(name) is { } value && value.Trim() is { Length: > 0 } text ? text : null;
        bool Is(string name) => string.Equals(settings.GetValueOrDefault(name), "true", StringComparison.OrdinalIgnoreCase);
        long Number(string name) => long.TryParse(settings.GetValueOrDefault(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;

        if (Clean(Text("name"), 120) is { Length: > 0 } called) Name = called;
        var last = Number("lastLaunchTime");
        if (last > 0 && last <= DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeMilliseconds()) LastPlayed = DateTimeOffset.FromUnixTimeMilliseconds(last).ToLocalTime();
        PlaytimeSeconds = Math.Clamp(Number("totalTimePlayed"), 0, 100L * 365 * 24 * 3600);

        // Each setting has a switch beside it: off, the launcher's own is used, and here Modal's
        if (Is("OverrideMemory") && Number("MaxMemAlloc") is >= 512 and <= 1024 * 1024 and var memory) MemoryMb = (int)memory;
        var argumentsLeft = 0;
        if (Is("OverrideJavaArgs")) (JvmArguments, argumentsLeft) = JavaArguments.Take(Text("JvmArgs"));
        if (Is("OverrideWindow") && !Is("LaunchMaximized") && Number("MinecraftWinWidth") is >= 100 and <= 32768 and var width && Number("MinecraftWinHeight") is >= 100 and <= 32768 and var height)
            (WindowWidth, WindowHeight) = ((int)width, (int)height);

        // A pack added from a file has no project written down, only that it's a pack
        if (Is("ManagedPack") && Text("ManagedPackID") is { } project && Text("ManagedPackVersionID") is { } version)
        {
            var modrinth = Text("ManagedPackType") == "modrinth" && ModrinthId().IsMatch(project) && ModrinthId().IsMatch(version);
            var curseForge = Text("ManagedPackType") == "flame" && CurseForgeId().IsMatch(project) && CurseForgeId().IsMatch(version);
            if (modrinth || curseForge)
            {
                PackSource = modrinth ? ModSource.Modrinth : ModSource.CurseForge;
                (PackProjectId, PackVersionId, PackVersionName) = (project, version, Clean(Text("ManagedPackVersionName"), 80));
            }
        }
        return argumentsLeft;
    }

    /// <summary>What it's made of (mmc-pack.json): Minecraft, a loader, and whatever was added to them.</summary>
    private void ReadParts(List<string> leftOut)
    {
        if (Parts(Directory) is not { } parts || parts.FirstOrDefault(p => p.Uid == "net.minecraft") is not { Version: { } game } || !SafePaths.IsSafeVersion(game))
        {
            Problem = "Its Minecraft version can't be read.";
            return;
        }
        GameVersion = game;

        var changed = false;
        int jarMods = 0, agents = 0;
        var others = new List<string>();
        Part? loader = null;
        foreach (var part in parts)
        {
            var uid = part.Uid;
            if (Loaders.TryGetValue(uid, out var kind) && loader is not null) others.Add(LoaderInfo.DisplayName(kind));
            else if (Usual.Contains(uid) || Loaders.ContainsKey(uid))
            {
                if (Loaders.ContainsKey(uid)) loader = part;
                // Edited by hand: a file of its own takes the place of the launcher's
                changed |= File.Exists(Path.Combine(Directory, "patches", uid + ".json"));
            }
            else if (uid == "com.mumfrey.liteloader") others.Add("LiteLoader");
            else if (uid == "customjar") others.Add("a Minecraft jar of its own");
            else if (uid.StartsWith("custom.jarmod.", StringComparison.Ordinal) || uid.StartsWith("org.multimc.jarmod.", StringComparison.Ordinal)) jarMods++;
            else if (uid.StartsWith("custom.agent.", StringComparison.Ordinal)) agents++;
            else if (!part.IsOnlyNeeded) others.Add(Clean(part.Name ?? uid, 40) is { Length: > 0 } name ? name : "a part Modal doesn't know");
        }
        leftOut.AddRange(others.Distinct(StringComparer.Ordinal).Take(4));
        if (jarMods > 0) leftOut.Add(jarMods == 1 ? "1 jar mod" : $"{jarMods} jar mods");
        if (agents > 0) leftOut.Add(agents == 1 ? "1 Java agent" : $"{agents} Java agents");
        if (changed) leftOut.Add("changes to its version files");

        if (loader is null) return;
        Loader = Loaders[loader.Uid];
        if (!SafePaths.IsSafeVersion(loader.Version)) Problem = $"Its {LoaderInfo.DisplayName(Loader)} version can't be read.";
        else if (!IsSupported(Loader, game)) Problem = $"Modal doesn't have {LoaderInfo.DisplayName(Loader)} for Minecraft {game}.";
        else LoaderVersion = loader.Version;
    }

    private sealed record Part(string Uid, string? Version, string? Name, bool IsOnlyNeeded);

    /// <summary>The parts in use, or null when the file isn't there or isn't one Modal can read.</summary>
    private static List<Part>? Parts(string directory)
    {
        if (SafeFiles.ReadAllText(directory, Path.Combine(directory, "mmc-pack.json"), MaxFile) is not { } text) return null;
        try
        {
            using var file = JsonDocument.Parse(text.TrimStart('\uFEFF'), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            var root = file.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("components", out var all) || all.ValueKind != JsonValueKind.Array) return null;
            if (!root.TryGetProperty("formatVersion", out var format) || format.ValueKind != JsonValueKind.Number || !format.TryGetInt32(out var number) || number != 1) return null;
            var parts = new List<Part>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var part in all.EnumerateArray())
            {
                if (part.ValueKind != JsonValueKind.Object || Text(part, "uid") is not { } uid) continue;
                if (part.TryGetProperty("disabled", out var off) && off.ValueKind == JsonValueKind.True) continue;
                if (!seen.Add(uid)) continue;
                parts.Add(new Part(uid, Text(part, "version") ?? Text(part, "cachedVersion"), Text(part, "cachedName"),
                    part.TryGetProperty("dependencyOnly", out var needed) && needed.ValueKind == JsonValueKind.True));
            }
            return parts;
        }
        catch (JsonException)
        {
            return null;
        }

        static string? Text(JsonElement of, string name) =>
            of.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text ? text : null;
    }

    /// <summary>Settings Modal has none of its own for.</summary>
    private void NoteSettings(Dictionary<string, string> settings, List<string> leftOut)
    {
        bool Is(string name) => string.Equals(settings.GetValueOrDefault(name), "true", StringComparison.OrdinalIgnoreCase);
        bool Has(string name) => !string.IsNullOrWhiteSpace(settings.GetValueOrDefault(name));
        if ((Is("OverrideCommands") || Is("OverrideLaunchCmd")) && (Has("PreLaunchCommand") || Has("WrapperCommand") || Has("PostExitCommand"))) leftOut.Add("its launch commands");
        if (Is("OverrideEnv") && Has("Env") && settings["Env"].Trim() is not ("{}" or "null")) leftOut.Add("its environment variables");
        if (Has("notes")) leftOut.Add("its notes");
    }

    /// <summary>The older name of the game's folder is used only when there's none of the newer one, as in Prism Launcher.</summary>
    private void FindGameFolder()
    {
        foreach (var name in new[] { "minecraft", ".minecraft" })
        {
            var path = Path.Combine(Directory, name);
            if (!System.IO.Directory.Exists(path) && !SafeFiles.IsLink(path)) continue;
            // Where it leads can be anything, so it isn't followed (nor quietly taken for an empty folder)
            if (SafeFiles.IsLink(path)) Problem ??= "Its game folder is a link to another place.";
            else GameFolder = path;
            return;
        }
    }

    /// <summary>The picture with this name in the launcher's icons folder. A name with folders in it isn't one of those.</summary>
    private static string? Icon(PrismFolder folder, string? key)
    {
        if (folder.Icons is null || !SafePaths.IsSafeName(key)) return null;
        foreach (var kind in Pictures)
            if (Path.Combine(folder.Icons, key + kind) is var path && File.Exists(path) && !SafeFiles.PassesThroughLink(folder.Icons, path)) return path;
        return null;
    }

    private static readonly string[] Pictures = { ".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp" };

    /// <summary>Its picture's bytes and kind, or null when it has none (or it isn't a picture).</summary>
    public (byte[] Bytes, string Extension)? ReadIcon()
    {
        if (IconPath is not { } path || Path.GetDirectoryName(path) is not { } folder) return null;
        try
        {
            if (SafeFiles.ReadAllBytes(folder, path, MaxFile) is not { Length: > 16 } bytes || KindOf(bytes) is not { } kind) return null;
            return (bytes, kind);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>What kind of picture it is by how it starts, whatever its name says.</summary>
    private static string? KindOf(ReadOnlySpan<byte> bytes)
    {
        if (bytes[0] == 0x89 && bytes[1..].StartsWith("PNG\r\n"u8)) return ".png";
        if (bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF) return ".jpg";
        if (bytes.StartsWith("GIF8"u8)) return ".gif";
        if (bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8)) return ".webp";
        return bytes.StartsWith("BM"u8) ? ".bmp" : null;
    }

    // ------------------------------------------------------------ what Modal can start

    /// <summary>
    /// Whether Modal can install this loader for this Minecraft: NeoForge's first one (1.20.1) is made differently from the
    /// rest, and Forge has something to install from Minecraft 1.5.2 on.
    /// </summary>
    internal static bool IsSupported(LoaderType loader, string game) => loader switch
    {
        LoaderType.NeoForge => game != "1.20.1",
        LoaderType.Forge => System.Version.TryParse(game, out var version) && version >= new Version(1, 5, 2),
        _ => true,
    };

    /// <summary>Says so of an instance on a Minecraft that isn't in Mojang's list (a test version, one Prism Launcher adds).</summary>
    public void Check(IReadOnlySet<string> gameVersions)
    {
        if (Problem is null && gameVersions.Count > 0 && !gameVersions.Contains(GameVersion)) Problem = $"Modal doesn't have Minecraft {GameVersion}.";
    }

    // ------------------------------------------------------------ words

    /// <summary>A name as one line without anything that isn't shown (or that turns the text around it), cut to a length.</summary>
    internal static string Clean(string? text, int most)
    {
        if (text is null) return "";
        var clean = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value is >= 0x202A and <= 0x202E or >= 0x2066 and <= 0x2069 or 0xFFFD) continue;
            if (Rune.IsControl(rune) || Rune.IsWhiteSpace(rune))
            {
                if (clean.Length > 0 && clean[^1] != ' ') clean.Append(' ');
            }
            else clean.Append(rune.ToString());
        }
        var whole = clean.ToString().Trim();
        if (whole.Length <= most) return whole;
        // Never in the middle of a character made of several (an emoji, an accent)
        var cut = 0;
        foreach (var start in StringInfo.ParseCombiningCharacters(whole))
        {
            if (start > most) break;
            cut = start;
        }
        return whole[..cut].TrimEnd();
    }

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,64}\z")]
    private static partial Regex ModrinthId();

    [GeneratedRegex(@"^[0-9]{1,12}\z")]
    private static partial Regex CurseForgeId();
}
