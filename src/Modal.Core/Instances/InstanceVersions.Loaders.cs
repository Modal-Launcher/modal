using Modal.Core.Loaders;
using Modal.Core.Util;

namespace Modal.Core.Instances;

/// <summary>
/// Moving an instance to another mod loader, on the same Minecraft version. Only what belongs to the loader changes
/// places: the mods folder and the list of its mods. Worlds, configs, options, packs and screenshots stay where they are.
/// The mods it had wait in <c>loaders/&lt;key&gt;/</c>, laid out as an instance is, until they're wanted again or deleted.
/// </summary>
public static partial class InstanceVersions
{
    /// <summary>The lists that belong with the mods folder.</summary>
    private static readonly string[] LoaderLists = { "mods.json", "modpack-files.json" };

    /// <summary>In a switch's record: what was in use is kept under this loader key (and not as another version).</summary>
    private const string LoaderMark = "loader:";

    private const string Staging = ".new";

    private static string LoadersFolder(Instance instance) => Path.Combine(instance.Directory, "loaders");

    /// <summary>Where the mods of a loader the instance was on wait.</summary>
    public static string Folder(Instance instance, KeptLoader kept) => Path.Combine(LoadersFolder(instance), SafeKey(kept.Key));

    /// <summary>The mods waiting with a kept loader, as an instance of its own (to list them).</summary>
    public static Instance AsInstance(Instance instance, KeptLoader kept) => new(Folder(instance, kept), new InstanceConfig
    {
        Name = instance.Config.Name,
        GameVersion = kept.GameVersion,
        Loader = kept.Loader,
        LoaderVersion = kept.LoaderVersion,
    });

    /// <summary>
    /// An empty place to gather the mods for another loader in, as an instance of its own. The instance isn't touched
    /// until <see cref="SwitchLoader"/>. Anything left there by an earlier attempt goes.
    /// </summary>
    public static Instance PrepareLoader(Instance instance, LoaderType loader, string? loaderVersion)
    {
        DiscardPreparedLoader(instance);
        var folder = Path.Combine(LoadersFolder(instance), Staging);
        if (Directory.Exists(folder)) throw new IOException("Files of an earlier attempt are open in another program. Close it and try again.");
        SafeFiles.EnsureNoLink(instance.Directory, folder);
        Directory.CreateDirectory(Path.Combine(folder, "minecraft", "mods"));
        return new Instance(folder, new InstanceConfig
        {
            Name = instance.Config.Name,
            GameVersion = instance.Config.GameVersion,
            Loader = loader,
            LoaderVersion = loader == LoaderType.Vanilla ? null : loaderVersion,
        });
    }

    /// <summary>Gives up what <see cref="PrepareLoader"/> gathered (the switch was stopped, or failed).</summary>
    public static void DiscardPreparedLoader(Instance instance)
    {
        // A switch that couldn't be undone yet may still need what's there: its record says where each file goes
        if (File.Exists(JournalPath(instance))) return;
        var folder = Path.Combine(LoadersFolder(instance), Staging);
        try
        {
            if (Directory.Exists(folder) && !IsLink(LoadersFolder(instance)) && !IsLink(folder)) Directory.Delete(folder, recursive: true);
            DeleteEmpty(LoadersFolder(instance));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // open in another program: looked at again at the next start
        }
    }

    /// <summary>
    /// Puts the instance on another loader with the mods gathered in <paramref name="prepared"/>, and keeps the ones it
    /// has. All or nothing: each move is written down first, and if anything fails (a file held open, a full disk) every
    /// file goes back and the config is as it was; Modal closed half way is put right by <see cref="Repair"/>.
    /// </summary>
    /// <exception cref="VersionFilesInUseException">A file couldn't move: another program has it open.</exception>
    public static void SwitchLoader(Instance instance, Instance prepared, Action<Instance> save) =>
        SwitchLoader(instance, prepared.Directory, prepared.Config.Loader, prepared.Config.LoaderVersion, null, null, save);

    /// <summary>Puts the instance back on a loader it was on, with the mods it had then.</summary>
    /// <inheritdoc cref="SwitchLoader(Instance, Instance, Action{Instance})"/>
    public static void SwitchLoader(Instance instance, KeptLoader kept, Action<Instance> save)
    {
        if (!instance.Config.KeptLoaders.Contains(kept)) throw new InvalidOperationException("Those mods aren't kept any more.");
        if (kept.GameVersion != instance.Config.GameVersion)
            throw new InvalidOperationException($"Those mods are for Minecraft {kept.GameVersion}, and this instance is on {instance.Config.GameVersion}.");
        SwitchLoader(instance, Folder(instance, kept), kept.Loader, kept.LoaderVersion, kept.InstalledVersionId, kept, save);
    }

    private static void SwitchLoader(Instance instance, string incoming, LoaderType loader, string? loaderVersion, string? installedVersionId,
        KeptLoader? restored, Action<Instance> save)
    {
        Repair(instance);
        if (File.Exists(JournalPath(instance)))
            throw new IOException("An earlier switch of this instance couldn't be undone yet, because one of its files is open in another program. Close it and try again.");
        FinishUpdate(instance);
        // A mods folder that's a link leads to somebody else's files: they aren't this instance's to move
        if (Directory.Exists(instance.ModsDirectory) && SafeFiles.IsLink(instance.ModsDirectory))
            throw new IOException("This instance's mods folder is a link to another folder, so Modal leaves it alone.");
        SafeFiles.EnsureNoLink(instance.Directory, incoming);

        var config = instance.Config;
        var kept = new KeptLoader
        {
            Key = NewKey(instance, config.Loader, config.GameVersion),
            GameVersion = config.GameVersion,
            Loader = config.Loader,
            LoaderVersion = config.LoaderVersion,
            InstalledVersionId = config.InstalledVersionId,
            Kept = DateTimeOffset.Now,
        };
        var keptFolder = Folder(instance, kept);
        var journal = new Journal { Kept = LoaderMark + kept.Key };
        var before = (config.Loader, config.LoaderVersion, config.InstalledVersionId, Kept: config.KeptLoaders.ToList());
        try
        {
            Directory.CreateDirectory(Path.Combine(keptFolder, "minecraft", "mods"));
            MoveContents(instance, journal, instance.ModsDirectory, Path.Combine(keptFolder, "minecraft", "mods"));
            foreach (var list in LoaderLists) MoveItem(instance, journal, Path.Combine(instance.Directory, list), Path.Combine(keptFolder, list));
            MoveContents(instance, journal, Path.Combine(incoming, "minecraft", "mods"), instance.ModsDirectory);
            foreach (var list in LoaderLists) MoveItem(instance, journal, Path.Combine(incoming, list), Path.Combine(instance.Directory, list));

            config.Loader = loader;
            config.LoaderVersion = loader == LoaderType.Vanilla ? null : loaderVersion;
            config.InstalledVersionId = installedVersionId;
            if (restored is not null) config.KeptLoaders.Remove(restored);
            config.KeptLoaders.Add(kept);
            save(instance);
        }
        catch (Exception ex)
        {
            (config.Loader, config.LoaderVersion, config.InstalledVersionId, var others) = before;
            config.KeptLoaders = others;
            var putBack = Undo(instance, journal);
            DeleteEmpty(keptFolder);
            if (ex is VersionFilesInUseException inUse) inUse.PutBack = putBack;
            throw;
        }
        TryDelete(JournalPath(instance));
        DeleteEmpty(incoming);

        // Nothing was in the mods folder (a vanilla instance): there's nothing to go back to
        if (!HasFiles(keptFolder))
        {
            config.KeptLoaders.Remove(kept);
            DeleteEmpty(keptFolder);
            try { save(instance); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* an empty entry, never shown */ }
        }
    }

    /// <summary>Deletes the mods kept from a loader the instance was on. Save the config afterwards.</summary>
    /// <exception cref="IOException">One of them is open in another program: what's left stays listed.</exception>
    public static void DeleteKept(Instance instance, KeptLoader kept)
    {
        var folder = Folder(instance, kept);
        if (Directory.Exists(folder))
        {
            SafeFiles.EnsureNoLink(instance.Directory, folder);
            Directory.Delete(folder, recursive: true);
        }
        instance.Config.KeptLoaders.Remove(kept);
        DeleteEmpty(LoadersFolder(instance));
    }

    /// <summary>What the kept mods are, for showing them: how many jars, and how much room they take.</summary>
    public static (int Mods, long Bytes) Measure(Instance instance, KeptLoader kept)
    {
        var mods = 0;
        var bytes = 0L;
        var folder = Folder(instance, kept);
        if (!Directory.Exists(folder) || IsLink(folder)) return (0, 0);
        foreach (var file in SafeFiles.FilesIn(folder, recursive: true, ignoreInaccessible: true))
        {
            bytes += new FileInfo(file).Length;
            var name = Path.GetFileName(file);
            if (name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase)) mods++;
        }
        return (mods, bytes);
    }

    private static string NewKey(Instance instance, LoaderType loader, string gameVersion)
    {
        var plain = $"{loader.ToString().ToLowerInvariant()}-{gameVersion}-{DateTime.UtcNow:yyyyMMddHHmmss}";
        var key = plain;
        for (var n = 2; instance.Config.KeptLoaders.Any(k => k.Key == key) || Directory.Exists(Path.Combine(LoadersFolder(instance), SafeKey(key))); n++) key = $"{plain}-{n}";
        return key;
    }

    /// <summary>A key as a folder's name (instance.json can be edited by hand: nothing in it leads out of the loaders folder).</summary>
    private static string SafeKey(string key)
    {
        var name = string.Concat(key.Select(c => char.IsLetterOrDigit(c) || c is '-' or '.' or '_' ? c : '_')).Trim('.');
        return name.Length == 0 ? "_" : name;
    }

    private static bool HasFiles(string folder) =>
        Directory.Exists(folder) && !IsLink(folder) && SafeFiles.FilesIn(folder, recursive: true).Any();
}
