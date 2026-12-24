using System.Text;
using Modal.Core.Loaders;
using Modal.Core.Util;

namespace Modal.Core.Instances;

public sealed class InstanceManager
{
    private readonly ModalPaths _paths;

    public InstanceManager(ModalPaths paths)
    {
        _paths = paths;
    }

    public IReadOnlyList<Instance> LoadAll()
    {
        var list = new List<Instance>();
        if (!Directory.Exists(_paths.Instances)) return list;

        foreach (var dir in Directory.EnumerateDirectories(_paths.Instances))
        {
            var configPath = Path.Combine(dir, "instance.json");
            if (!File.Exists(configPath)) continue;
            // Still being filled, or left half full when Modal closed (ClearUnfinished takes those away)
            if (InstanceDraft.IsUnfinished(dir)) continue;
            try
            {
                // A value this Modal can't read (a newer Modal's loader, a hand edit) only goes back to its default, so
                // the instance is still listed; a damaged file is copied aside before anything is saved over it
                var config = ModalJson.ReadKept<InstanceConfig>(configPath);
                if (config is null) continue;
                config.OtherVersions ??= new();
                config.KeptLoaders ??= new();
                var instance = new Instance(dir, config);
                list.Add(instance);
                // A switch between its versions that didn't finish (Modal closed during it, a file held open) is put right
                InstanceVersions.Repair(instance);
                // Mods gathered for another loader when Modal closed: the switch never happened
                InstanceVersions.DiscardPreparedLoader(instance);
            }
            catch
            {
                // A corrupt instance file shouldn't hide every other instance.
            }
        }

        return list
            .OrderByDescending(i => i.Config.LastPlayed ?? DateTimeOffset.MinValue)
            .ThenByDescending(i => i.Config.Created)
            .ToList();
    }

    public Instance Create(string name, string gameVersion, LoaderType loader, string? loaderVersion, string? icon = null)
    {
        var config = new InstanceConfig
        {
            Name = string.IsNullOrWhiteSpace(name) ? gameVersion : name.Trim(),
            GameVersion = gameVersion,
            Loader = loader,
            LoaderVersion = loader == LoaderType.Vanilla ? null : loaderVersion,
            Icon = icon,
            Created = DateTimeOffset.Now,
        };

        var dir = UniqueDirectory(config.Name);
        var instance = new Instance(dir, config);
        // A sandbox home left by an instance of the same folder name (one deleted while its home couldn't be) isn't
        // this one's: what a mod left there would carry over.
        Launch.GameSandbox.DeleteHome(_paths, instance);
        Directory.CreateDirectory(instance.GameDirectory);
        if (instance.SupportsMods) Directory.CreateDirectory(instance.ModsDirectory);
        Save(instance);
        return instance;
    }

    /// <summary>A new instance to be filled with files that take a while to copy: it isn't one until it's whole.</summary>
    public InstanceDraft Draft(InstanceConfig config)
    {
        if (string.IsNullOrWhiteSpace(config.Name)) config.Name = config.GameVersion;
        var instance = new Instance(UniqueDirectory(config.Name), config);
        Launch.GameSandbox.DeleteHome(_paths, instance); // (as Create)
        Directory.CreateDirectory(instance.Directory);
        return new InstanceDraft(this, instance);
    }

    /// <summary>
    /// Takes away instances that were being filled when Modal closed. They can be big: not on the UI thread.
    /// </summary>
    public void ClearUnfinished()
    {
        try
        {
            foreach (var dir in Directory.GetDirectories(_paths.Instances))
                if (!InstanceSync.IsLink(dir) && InstanceDraft.IsUnfinished(dir))
                    InstanceDraft.ClearAbandoned(this, new Instance(dir, new InstanceConfig()));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Tried again the next time; until then they aren't listed
        }
    }

    public void Save(Instance instance)
    {
        // Deleted meanwhile (its game's playtime, a change still going): saving would bring it back as an empty one
        if (!Directory.Exists(instance.Directory)) return;
        ModalJson.WriteFile(instance.ConfigPath, instance.Config);
    }

    public void Delete(Instance instance)
    {
        if (!Directory.Exists(instance.Directory)) return;
        // Only ever a folder straight inside instances/ (never instances/ itself, Modal's folder or anything else)
        if (!IsInstanceFolder(instance.Directory))
            throw new InvalidOperationException($"{instance.Directory} isn't one of Modal's instance folders, so it was left as it is.");
        // An instance folder that is itself a link (moved to another drive by hand): only the link goes, never what
        // it points at
        if (InstanceSync.IsLink(instance.Directory))
        {
            var link = new DirectoryInfo(instance.Directory);
            link.Attributes &= ~(FileAttributes.ReadOnly | FileAttributes.System | FileAttributes.Hidden);
            link.Delete(recursive: false);
            return;
        }
        // Folders shared through Sync are links into another instance: those go first, on their own, so only the link
        // is removed (and Windows refuses to delete a junction as part of a whole folder).
        InstanceSync.RemoveLinks(instance.Directory);
        Directory.Delete(instance.Directory, recursive: true);
        // Its home folder in the game sandbox goes with it (and if it can't now, a new instance of the same name
        // clears it before use).
        Launch.GameSandbox.DeleteHome(_paths, instance);
    }

    /// <summary>Copies an instance (worlds, mods, config and all) under a new name.</summary>
    public Instance Duplicate(Instance source, string newName)
    {
        if (InstanceDraft.IsUnfinished(source.Directory)) throw new IOException($"{source.Config.Name} is still being copied. Try again when it's done.");
        var dir = UniqueDirectory(newName);
        Launch.GameSandbox.DeleteHome(_paths, new Instance(dir, source.Config));
        var config = ModalJson.Deserialize<InstanceConfig>(ModalJson.Serialize(source.Config))!;
        config.Name = newName;
        config.Created = DateTimeOffset.Now;
        config.LastPlayed = null;
        config.PlaytimeSeconds = 0;
        var copy = new Instance(dir, config);
        try
        {
            // instance.json is written last: until the copy is whole it isn't an instance, so a copy that stops half
            // way (a file in use, a full disk) is never listed beside the original as if it were one
            CopyDirectory(source.Directory, dir, skip: source.ConfigPath);
            Save(copy);
        }
        catch
        {
            try
            {
                InstanceSync.RemoveLinks(dir);
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // left without an instance.json: not listed, harmless
            }
            throw;
        }
        return copy;
    }

    private bool IsInstanceFolder(string dir)
    {
        var full = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var root = Path.GetFullPath(_paths.Instances).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return Path.GetFileName(full).Length > 0 && Path.GetDirectoryName(full) is { } parent
            && string.Equals(parent, root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private string UniqueDirectory(string name)
    {
        var safe = SafeFolderName(name);
        var dir = Path.Combine(_paths.Instances, safe);
        for (var i = 2; Directory.Exists(dir) || File.Exists(dir); i++)
            dir = Path.Combine(_paths.Instances, $"{safe} ({i})");
        return dir;
    }

    /// <summary>Names Windows keeps for devices ("CON", "NUL.txt"): never a folder's name there.</summary>
    private static readonly HashSet<string> DeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    private static string SafeFolderName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder();
        foreach (var c in name.Trim())
            sb.Append(invalid.Contains(c) ? '_' : c);
        var result = sb.ToString().Trim('.', ' ');
        result = string.IsNullOrEmpty(result) ? "instance" : result.Length > 60 ? result[..60].TrimEnd('.', ' ') : result;
        return DeviceNames.Contains(result.Split('.')[0].TrimEnd(' ')) ? "_" + result : result;
    }

    /// <summary>
    /// Copies a folder and everything in it, except folder links: a folder shared through Sync belongs to the instance
    /// it's synced from, and the copy shares it too once it starts (a copy of it would come back as duplicates).
    /// </summary>
    private static void CopyDirectory(string source, string target, string? skip = null) =>
        CopyDirectory(source, source, target, target, skip);

    private static void CopyDirectory(string sourceRoot, string source, string targetRoot, string target, string? skip = null)
    {
        Directory.CreateDirectory(target);
        // Never a link's target: the game can point one at a file of Modal's (Util.SafeFiles). Nor a pipe.
        foreach (var file in Util.SafeFiles.FilesIn(source, recursive: false))
            if (skip is null || !string.Equals(Path.GetFullPath(file), Path.GetFullPath(skip), StringComparison.OrdinalIgnoreCase))
                // A link or a pipe is left out. A plain file that can't be read (the game holds it open, on Windows) fails
                // the copy: half an instance is never kept as if it were a whole one.
                if (!Util.SafeFiles.CopyBetween(sourceRoot, file, targetRoot, Path.Combine(target, Path.GetFileName(file)))
                    && OperatingSystem.IsWindows() && !Util.SafeFiles.IsLink(file))
                    throw new IOException($"{Path.GetFileName(file)} couldn't be read. Close the game, then try again.");
        foreach (var dir in Directory.EnumerateDirectories(source))
            if (!Util.SafeFiles.IsLink(dir)) CopyDirectory(sourceRoot, dir, targetRoot, Path.Combine(target, Path.GetFileName(dir)));
    }
}
