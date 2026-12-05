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
            try
            {
                var config = ModalJson.Deserialize<InstanceConfig>(File.ReadAllText(configPath));
                if (config is null) continue;
                var instance = new Instance(dir, config);
                list.Add(instance);
                // A switch between its versions that didn't finish (Modal closed during it, a file held open) is put right
                InstanceVersions.Repair(instance);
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

    public void Save(Instance instance)
    {
        ModalJson.WriteFile(instance.ConfigPath, instance.Config);
    }

    public void Delete(Instance instance)
    {
        if (!Directory.Exists(instance.Directory)) return;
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
        var dir = UniqueDirectory(newName);
        Launch.GameSandbox.DeleteHome(_paths, new Instance(dir, source.Config));
        CopyDirectory(source.Directory, dir);
        var config = ModalJson.Deserialize<InstanceConfig>(ModalJson.Serialize(source.Config))!;
        config.Name = newName;
        config.Created = DateTimeOffset.Now;
        config.LastPlayed = null;
        config.PlaytimeSeconds = 0;
        var copy = new Instance(dir, config);
        Save(copy);
        return copy;
    }

    private string UniqueDirectory(string name)
    {
        var safe = SafeFolderName(name);
        var dir = Path.Combine(_paths.Instances, safe);
        for (var i = 2; Directory.Exists(dir); i++)
            dir = Path.Combine(_paths.Instances, $"{safe} ({i})");
        return dir;
    }

    private static string SafeFolderName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder();
        foreach (var c in name.Trim())
            sb.Append(invalid.Contains(c) ? '_' : c);
        var result = sb.ToString().Trim('.', ' ');
        return string.IsNullOrEmpty(result) ? "instance" : result.Length > 60 ? result[..60] : result;
    }

    /// <summary>
    /// Copies a folder and everything in it, except folder links: a folder shared through Sync belongs to the instance
    /// it's synced from, and the copy shares it too once it starts (a copy of it would come back as duplicates).
    /// </summary>
    private static void CopyDirectory(string source, string target) => CopyDirectory(source, source, target, target);

    private static void CopyDirectory(string sourceRoot, string source, string targetRoot, string target)
    {
        Directory.CreateDirectory(target);
        // Never a link's target: the game can point one at a file of Modal's (Util.SafeFiles). Nor a pipe.
        foreach (var file in Util.SafeFiles.FilesIn(source, recursive: false))
            Util.SafeFiles.CopyBetween(sourceRoot, file, targetRoot, Path.Combine(target, Path.GetFileName(file)));
        foreach (var dir in Directory.EnumerateDirectories(source))
            if (!Util.SafeFiles.IsLink(dir)) CopyDirectory(sourceRoot, dir, targetRoot, Path.Combine(target, Path.GetFileName(dir)));
    }
}
