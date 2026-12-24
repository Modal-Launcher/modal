using System.Runtime.InteropServices;
using System.Text.Json;
using Modal.Core.Security;
using Modal.Core.Util;

namespace Modal.Core.Import;

/// <summary>A folder of Prism Launcher's: where its settings say its instances and their icons are, and its groups.</summary>
public sealed class PrismFolder
{
    /// <summary>The folder, as the player knows it.</summary>
    public required string Path { get; init; }

    public required IReadOnlyList<string> InstanceFolders { get; init; }

    /// <summary>Where the pictures picked for its instances are, or null when that isn't known.</summary>
    internal string? Icons { get; init; }

    /// <summary>The one instance the player picked (its folder's name), when it wasn't the whole launcher.</summary>
    internal string? Only { get; init; }

    internal IReadOnlyDictionary<string, PrismGroup> Groups { get; init; } = new Dictionary<string, PrismGroup>();
}

/// <summary>A group in Prism Launcher's list of instances, and whether it's open there.</summary>
public sealed record PrismGroup(string Name, bool IsOpen);

/// <summary>What's in a <see cref="PrismFolder"/>, the instance played last first.</summary>
public sealed record PrismLibrary(PrismFolder Folder, IReadOnlyList<PrismInstance> Instances);

/// <summary>
/// Finds Prism Launcher's instances on this PC: in the folder it uses unless it's told otherwise, or in one the player picks
/// (a portable copy, another drive). Everything here only reads. Its accounts.json, which the player's sign-ins are in, is
/// never opened: signing in is done in Modal.
/// </summary>
public static class PrismLauncher
{
    /// <summary>The variable Prism Launcher takes its data folder from, when it's set.</summary>
    public const string FolderVariable = "PRISMLAUNCHER_DATA_DIR";

    private const string SettingsName = "prismlauncher.cfg";
    private const string InstanceSettings = "instance.cfg";
    private const long MaxFile = 16 * 1024 * 1024;

    /// <summary>The instances of the Prism Launcher on this PC, or null without one (or without any instances in it).</summary>
    public static PrismLibrary? Find()
    {
        foreach (var path in UsualFolders())
            if (Open(path) is { } folder && Read(folder) is { Instances.Count: > 0 } library) return library;
        return null;
    }

    private static IEnumerable<string> UsualFolders() => UsualFolders(
        OperatingSystem.IsWindows() ? OSPlatform.Windows : OperatingSystem.IsMacOS() ? OSPlatform.OSX : OSPlatform.Linux,
        Environment.GetEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));

    /// <summary>Where it keeps its data on a system: only there when it's told where, else in the usual places, the likeliest first.</summary>
    internal static IEnumerable<string> UsualFolders(OSPlatform system, Func<string, string?> variable, string home, string appData)
    {
        if (variable(FolderVariable) is { Length: > 0 } told)
        {
            yield return told;
            yield break;
        }
        if (system == OSPlatform.Windows) yield return Path.Combine(appData, "PrismLauncher");
        else if (system == OSPlatform.OSX) yield return Path.Combine(home, "Library", "Application Support", "PrismLauncher");
        else
        {
            var usual = Path.Combine(home, ".local", "share");
            if (variable("XDG_DATA_HOME") is { Length: > 0 } data && data != usual) yield return Path.Combine(data, "PrismLauncher");
            // (also when it's set: in a Flatpak it's Modal's own)
            yield return Path.Combine(usual, "PrismLauncher");
            // From Flathub it has a home of its own
            yield return Path.Combine(home, ".var", "app", "org.prismlauncher.PrismLauncher", "data", "PrismLauncher");
        }
    }

    // ------------------------------------------------------------ a folder

    /// <summary>
    /// Prism Launcher's folder at <paramref name="path"/>: its data folder, a portable copy of the program, its folder of
    /// instances, or one instance. Null when it's none of those.
    /// </summary>
    public static PrismFolder? Open(string path)
    {
        try
        {
            var picked = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (!Directory.Exists(picked)) return null;

            // One instance, or the game folder in it
            foreach (var instance in new[] { picked, Path.GetDirectoryName(picked) })
                if (instance is not null && File.Exists(Path.Combine(instance, InstanceSettings)) && Path.GetDirectoryName(instance) is { } around)
                    return Around(around, picked, Path.GetFileName(instance));

            // A portable copy keeps its data beside the program, or in a folder of its own there
            foreach (var data in new[] { Path.Combine(picked, "UserData"), picked })
                if (IsData(data)) return FromData(data, picked);

            return FoldersIn(picked).Any(f => File.Exists(Path.Combine(f, InstanceSettings))) ? Around(picked, picked, null) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static bool IsData(string folder) =>
        File.Exists(Path.Combine(folder, SettingsName)) || Directory.Exists(Path.Combine(folder, "instances"));

    private static PrismFolder FromData(string data, string shown)
    {
        var settings = File.Exists(Path.Combine(data, SettingsName)) && SafeFiles.ReadAllText(data, Path.Combine(data, SettingsName), MaxFile) is { } text
            ? QtSettings.Read(text, "InstanceDir", "AdditionalInstanceDirs", "IconsDir") : new();
        string In(string? folder, string usual) => Path.GetFullPath(folder is { Length: > 0 } ? folder : usual, data);
        var instances = new List<string> { In(settings.GetValueOrDefault("InstanceDir"), "instances") };
        foreach (var more in List(settings.GetValueOrDefault("AdditionalInstanceDirs")))
            if (more.Length > 0 && In(more, more) is var full && !instances.Any(i => SafePaths.SameFile(i, full))) instances.Add(full);
        return new PrismFolder
        {
            Path = shown,
            InstanceFolders = instances,
            Icons = In(settings.GetValueOrDefault("IconsDir"), "icons"),
            Groups = Groups(data, instances[0]),
        };
    }

    /// <summary>A folder of instances, with the icons and groups of the launcher it belongs to when that's the folder it's in.</summary>
    private static PrismFolder Around(string instances, string shown, string? only)
    {
        var data = Path.GetDirectoryName(instances) is { } above && File.Exists(Path.Combine(above, SettingsName)) ? FromData(above, above) : null;
        return new PrismFolder
        {
            Path = shown,
            InstanceFolders = new[] { instances },
            Icons = data?.Icons,
            Only = only,
            Groups = data?.Groups ?? Groups(instances, instances),
        };
    }

    /// <summary>A list written as JSON in one setting.</summary>
    private static IEnumerable<string> List(string? json)
    {
        try
        {
            return json is { Length: > 0 } && ModalJson.Deserialize<List<string?>>(json) is { } list ? list.OfType<string>().ToList() : Array.Empty<string>();
        }
        catch (JsonException)
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>Which group each instance is in, by its folder's name. An older Prism Launcher kept the list with the instances.</summary>
    private static Dictionary<string, PrismGroup> Groups(string data, string instances)
    {
        var groups = new Dictionary<string, PrismGroup>(StringComparer.Ordinal);
        const string name = "instgroups.json";
        var root = File.Exists(Path.Combine(data, name)) ? data : instances;
        try
        {
            if (SafeFiles.ReadAllText(root, Path.Combine(root, name), MaxFile) is not { } text) return groups;
            using var file = JsonDocument.Parse(text.TrimStart('\uFEFF'));
            if (file.RootElement.ValueKind != JsonValueKind.Object || !file.RootElement.TryGetProperty("groups", out var all) || all.ValueKind != JsonValueKind.Object) return groups;
            foreach (var entry in all.EnumerateObject())
            {
                if (entry.Value.ValueKind != JsonValueKind.Object || PrismInstance.Clean(entry.Name, 60) is not { Length: > 0 } title) continue;
                var group = new PrismGroup(title, !(entry.Value.TryGetProperty("hidden", out var hidden) && hidden.ValueKind == JsonValueKind.True));
                if (!entry.Value.TryGetProperty("instances", out var members) || members.ValueKind != JsonValueKind.Array) continue;
                foreach (var member in members.EnumerateArray())
                    if (member.ValueKind == JsonValueKind.String) groups.TryAdd(member.GetString()!, group);
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // Without its groups the instances are still all there
        }
        return groups;
    }

    // ------------------------------------------------------------ its instances

    /// <summary>Every instance in the folder, also the ones Modal can't take (each says why).</summary>
    public static PrismLibrary Read(PrismFolder folder)
    {
        var found = new Dictionary<string, PrismInstance>(StringComparer.Ordinal);
        foreach (var root in folder.InstanceFolders)
        {
            List<string> inside;
            try
            {
                inside = FoldersIn(root).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue; // a drive that isn't there now
            }
            foreach (var path in inside)
            {
                var id = Path.GetFileName(path);
                if (folder.Only is { } only && !string.Equals(id, only, SafePaths.PathComparison) || found.ContainsKey(id)) continue;
                // One that's a link into another of its instance folders is that one's
                if (SafeFiles.IsLink(path) && SafeFiles.RealPath(path) is { } real && folder.InstanceFolders.Any(i => SafePaths.IsInside(real, i))) continue;
                if (File.Exists(Path.Combine(path, InstanceSettings)) && PrismInstance.Read(path, folder) is { } instance) found[id] = instance;
            }
        }
        return new PrismLibrary(folder, found.Values
            .OrderByDescending(i => i.LastPlayed ?? DateTimeOffset.MinValue)
            .ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(i => i.Id, StringComparer.Ordinal)
            .ToList());
    }

    private static IEnumerable<string> FoldersIn(string folder) => Directory.Exists(folder)
        ? Directory.EnumerateDirectories(folder, "*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = true })
        : Array.Empty<string>();
}
