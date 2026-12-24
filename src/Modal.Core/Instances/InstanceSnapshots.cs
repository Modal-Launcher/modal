using System.IO.Compression;
using System.Text.RegularExpressions;
using Modal.Core.Loaders;
using Modal.Core.Util;

namespace Modal.Core.Instances;

/// <summary>One kept state of an instance's setup: its zip's name, when it was made, how big it is, a note, and whether it's only of its mods.</summary>
public sealed record InstanceSnapshot(string Name, DateTimeOffset Created, long Size, string? Note, bool ModsOnly = false);

/// <summary>
/// An instance's setup kept as it is now, to go back to after a change that didn't work out: its mods, configs, options
/// and server list, what Modal knows about its mods, and the game and loader version it runs. Worlds, screenshots and
/// logs aren't part of it (going back must never lose what was played since). Folders shared with other instances
/// through Sync are left out both ways, or going back would change the others too.
/// </summary>
public static class InstanceSnapshots
{
    public const int MaxKept = 10;

    private static readonly string[] Folders = { "mods", "config", "defaultconfigs", "kubejs", "scripts" };
    private static readonly string[] Files = { "options.txt", "optionsof.txt", "servers.dat" };
    private static readonly Regex NamePattern = new(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}_[0-9]{2}-[0-9]{2}-[0-9]{2}(-before)?\.zip$", RegexOptions.CultureInvariant);

    /// <summary>What it runs: put back with the mods, which were made for it.</summary>
    private sealed class Setup
    {
        public string GameVersion { get; set; } = "";
        public LoaderType Loader { get; set; }
        public string? LoaderVersion { get; set; }
        public string? InstalledVersionId { get; set; }
        public string? ModpackVersionId { get; set; }
        public string? VersionLabel { get; set; }
        public string? Note { get; set; }

        /// <summary>What was looked at (a folder that wasn't there then goes again when going back; one that was shared stays).</summary>
        public List<string> Covers { get; set; } = new();

        /// <summary>Only its mods were kept (made before a whole list of them changed): nothing else goes back with them.</summary>
        public bool ModsOnly { get; set; }
    }

    private static IEnumerable<string> Covered(Instance instance, bool modsOnly = false) =>
        (modsOnly ? Folders.Take(1) : Folders.Concat(Files)).Where(name => !SafeFiles.IsLink(Path.Combine(instance.GameDirectory, name)));

    private static (string Entry, string Path)[] Indexes(Instance instance, bool modsOnly) =>
        modsOnly ? new[] { ("modal/mods", instance.ModIndexPath) } : new[] { ("modal/mods", instance.ModIndexPath), ("modal/content", instance.ContentIndexPath) };

    public static IReadOnlyList<InstanceSnapshot> List(string folder)
    {
        if (!Directory.Exists(folder)) return Array.Empty<InstanceSnapshot>();
        return new DirectoryInfo(folder).EnumerateFiles("*.zip").Where(f => NamePattern.IsMatch(f.Name)).OrderByDescending(f => f.Name)
            .Select(f => (File: f, Setup: SetupOf(f.FullName)))
            .Select(f => new InstanceSnapshot(f.File.Name, f.File.LastWriteTime, f.File.Length, f.Setup?.Note, f.Setup?.ModsOnly == true)).ToList();
    }

    /// <summary>Whether a kept state is only of the mods.</summary>
    public static bool IsModsOnly(string path) => SetupOf(path)?.ModsOnly == true;

    private static Setup? SetupOf(string path)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            return Read(zip);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private static Setup? Read(ZipArchive zip)
    {
        if (zip.GetEntry("modal/setup.json") is not { Length: < 64 * 1024 } entry) return null;
        using var reader = new StreamReader(entry.Open());
        return ModalJson.Deserialize<Setup>(reader.ReadToEnd());
    }

    /// <summary>The kept state's zip by its name, or null (a name can only be one Modal gave).</summary>
    public static string? Find(string folder, string name)
    {
        if (!NamePattern.IsMatch(name)) return null;
        var path = Path.Combine(folder, name);
        return File.Exists(path) ? path : null;
    }

    /// <summary>How big one would be, before it's made.</summary>
    public static long SizeOf(Instance instance, bool modsOnly = false) => Covered(instance, modsOnly).Sum(name =>
    {
        var path = Path.Combine(instance.GameDirectory, name);
        return File.Exists(path) ? new FileInfo(path).Length
            : Directory.Exists(path) ? SafeFiles.FilesIn(path, recursive: true, ignoreInaccessible: true).Sum(f => new FileInfo(f).Length) : 0;
    });

    /// <summary>Keeps the instance as it is now (written aside first, so one that's listed is whole).</summary>
    public static InstanceSnapshot Create(Instance instance, string folder, string? note, bool before = false, bool modsOnly = false)
    {
        InstanceVersions.FinishUpdate(instance); // (half of an update is nothing to go back to)
        Directory.CreateDirectory(folder);
        string name, target;
        for (var tries = 0; ; tries++)
        {
            name = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + (before ? "-before" : "") + ".zip";
            target = Path.Combine(folder, name);
            if (!File.Exists(target)) break;
            if (tries == 6) throw new IOException("One was made this very second: try again in a moment.");
            Thread.Sleep(250); // (made a moment ago: the next second has a name of its own)
        }
        var temp = target + ".part";
        var covers = Covered(instance, modsOnly).ToList();
        try
        {
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                void Add(string path, string entry)
                {
                    // (Jars and zips are packed already: stored as they are, which is far quicker)
                    var packed = Path.GetExtension(path).ToLowerInvariant() is ".jar" or ".zip" or ".disabled" or ".png";
                    using var from = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var to = zip.CreateEntry(entry, packed ? CompressionLevel.NoCompression : CompressionLevel.Fastest).Open();
                    from.CopyTo(to);
                }
                foreach (var item in covers)
                {
                    var path = Path.Combine(instance.GameDirectory, item);
                    if (File.Exists(path)) Add(path, "game/" + item);
                    else if (Directory.Exists(path))
                        foreach (var file in SafeFiles.FilesIn(path, recursive: true))
                            Add(file, "game/" + Path.GetRelativePath(instance.GameDirectory, file).Replace('\\', '/'));
                }
                foreach (var (entry, path) in Indexes(instance, modsOnly))
                    if (File.Exists(path)) Add(path, entry);
                var c = instance.Config;
                using var writer = new StreamWriter(zip.CreateEntry("modal/setup.json").Open());
                writer.Write(ModalJson.Serialize(new Setup
                {
                    GameVersion = c.GameVersion, Loader = c.Loader, LoaderVersion = c.LoaderVersion, InstalledVersionId = c.InstalledVersionId,
                    ModpackVersionId = c.ModpackVersionId, VersionLabel = c.VersionLabel, Note = note, Covers = covers, ModsOnly = modsOnly,
                }));
            }
            File.Move(temp, target);
        }
        catch
        {
            try { File.Delete(temp); } catch (IOException) { /* never listed */ }
            throw;
        }
        var info = new FileInfo(target);
        return new InstanceSnapshot(name, info.LastWriteTime, info.Length, note, modsOnly);
    }

    /// <summary>
    /// Moves a file or a folder, if it's there. Windows doesn't move a folder while anything in it is being read (by
    /// Modal's own look at the mods, or an antivirus), which is over in a moment: it's tried for a few seconds.
    /// </summary>
    private static bool Move(string from, string to)
    {
        for (var until = DateTime.UtcNow.AddSeconds(4); ; Thread.Sleep(100))
        {
            try
            {
                if (Directory.Exists(from)) Directory.Move(from, to);
                else if (File.Exists(from)) File.Move(from, to);
                else return false;
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && DateTime.UtcNow < until)
            {
            }
        }
    }

    /// <summary>
    /// Puts the setup back as it was. It's unpacked whole beside the instance first; then each folder and file is swapped,
    /// and if one can't be (the game holds it), those already swapped go back: the instance is never left half and half.
    /// The caller saves the instance's config afterwards.
    /// </summary>
    public static void Restore(Instance instance, string path)
    {
        InstanceVersions.FinishUpdate(instance);
        var work = Path.Combine(instance.Directory, ".modal-back-" + Guid.NewGuid().ToString("N")[..8]);
        var fresh = Path.Combine(work, "new");
        var old = Path.Combine(work, "old");
        Directory.CreateDirectory(old);
        var undo = new Stack<Action>();
        var stuck = false;
        try
        {
            Setup setup;
            using (var zip = ZipFile.OpenRead(path)) setup = Read(zip) ?? throw new InvalidDataException("That snapshot is damaged.");
            var now = instance.Config;
            // Mods are made for a Minecraft version and a loader: alone, they only go back to the ones they came from
            if (setup.ModsOnly && (setup.GameVersion != now.GameVersion || setup.Loader != now.Loader || setup.ModpackVersionId != now.ModpackVersionId))
                throw new InvalidOperationException($"{now.Name} was moved to another Minecraft, loader or modpack version since, so the mods it had then no longer fit it.");
            ZipFile.ExtractToDirectory(path, fresh); // (.NET refuses entries that would land outside the folder)

            var allowed = Covered(instance).ToHashSet(StringComparer.Ordinal);
            void Swap(string from, string to, string aside)
            {
                if (Move(to, aside)) undo.Push(() => Move(aside, to));
                if (Move(from, to)) undo.Push(() => Move(to, from));
            }
            try
            {
                foreach (var item in setup.Covers.Where(allowed.Contains))
                    Swap(Path.Combine(fresh, "game", item), Path.Combine(instance.GameDirectory, item), Path.Combine(old, item));
                foreach (var (entry, index) in Indexes(instance, setup.ModsOnly))
                    Swap(Path.Combine(fresh, entry.Replace('/', Path.DirectorySeparatorChar)), index, Path.Combine(old, entry.Replace('/', '-')));
            }
            catch
            {
                while (undo.TryPop(out var back))
                    try { back(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { stuck = true; /* the rest still goes back */ }
                throw;
            }
            if (setup.GameVersion.Length > 0 && !setup.ModsOnly)
            {
                var c = instance.Config;
                (c.GameVersion, c.Loader, c.LoaderVersion, c.InstalledVersionId) = (setup.GameVersion, setup.Loader, setup.LoaderVersion, setup.InstalledVersionId);
                (c.ModpackVersionId, c.VersionLabel) = (setup.ModpackVersionId, setup.VersionLabel);
            }
        }
        finally
        {
            // What couldn't go back is only in "old" now: it stays there, for the player to find
            try { Directory.Delete(stuck ? fresh : work, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* left over, harmless */ }
        }
    }
}
