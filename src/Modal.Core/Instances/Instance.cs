using Modal.Core.Loaders;

namespace Modal.Core.Instances;

/// <summary>What's saved in each instance's <c>instance.json</c>.</summary>
public sealed class InstanceConfig
{
    public string Name { get; set; } = "";
    public string GameVersion { get; set; } = "";
    public LoaderType Loader { get; set; } = LoaderType.Vanilla;
    public string? LoaderVersion { get; set; }

    /// <summary>Id of the installed version file (e.g. "fabric-loader-0.16.10-1.21.1"); null until first launch.</summary>
    public string? InstalledVersionId { get; set; }

    /// <summary>A built-in icon name (see the UI's icon picker) or null for the loader default.</summary>
    public string? Icon { get; set; }

    /// <summary>A picture in the instance's folder used instead of <see cref="Icon"/> (e.g. "icon.png"), if any.</summary>
    public string? IconFile { get; set; }

    /// <summary>A picture in the instance's folder chosen as its banner, used instead of its modpack's, if any.</summary>
    public string? BannerFile { get; set; }

    public DateTimeOffset Created { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset? LastPlayed { get; set; }
    public long PlaytimeSeconds { get; set; }

    /// <summary>The modpack this instance was installed from (project and version), if any.</summary>
    public string? ModpackProjectId { get; set; }
    public string? ModpackVersionId { get; set; }

    /// <summary>Where that modpack came from; null (older instances) means Modrinth.</summary>
    public Mods.ModSource? ModpackSource { get; set; }

    /// <summary>
    /// The modpack project's banner (its featured gallery picture, as on its Modrinth page), the instance's banner until
    /// one is chosen (<see cref="BannerFile"/>). Empty once looked up and found to have none; null if never looked up.
    /// </summary>
    public string? ModpackBannerUrl { get; set; }

    // Per-instance overrides; null means "use the launcher default".
    public int? MemoryMb { get; set; }
    public string? JvmArguments { get; set; }
    public string? JavaPath { get; set; }

    /// <summary>Whether this instance's game runs in the sandbox; null follows Settings › Game › Sandbox the game.</summary>
    public bool? Sandbox { get; set; }
    public int? WindowWidth { get; set; }
    public int? WindowHeight { get; set; }

    /// <summary>What the version in use is called in the version picker ("14.1.1 for 26.2"); null: worked out from the rest.</summary>
    public string? VersionLabel { get; set; }

    /// <summary>The instance's other versions, kept beside the one in use (see <see cref="InstanceVersions"/>).</summary>
    public List<InstanceVersion> OtherVersions { get; set; } = new();
}

/// <summary>A version of an instance that isn't the one in use: what it is, and (by its key) where its files wait.</summary>
public sealed class InstanceVersion
{
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    public string GameVersion { get; set; } = "";
    public LoaderType Loader { get; set; }
    public string? LoaderVersion { get; set; }
    public string? InstalledVersionId { get; set; }
    public string? ModpackVersionId { get; set; }
}

public sealed class Instance
{
    public Instance(string directory, InstanceConfig config)
    {
        Directory = directory;
        Config = config;
    }

    /// <summary>Folder name under instances/, stable even when the instance is renamed.</summary>
    public string Id => Path.GetFileName(Directory);

    public string Directory { get; }

    public InstanceConfig Config { get; }

    public string ConfigPath => Path.Combine(Directory, "instance.json");

    /// <summary>The .minecraft-style folder the game runs in (mods, saves, config, ...).</summary>
    public string GameDirectory => Path.Combine(Directory, "minecraft");

    public string ModsDirectory => Path.Combine(GameDirectory, "mods");

    public string ModIndexPath => Path.Combine(Directory, "mods.json");

    /// <summary>What Modal installed besides mods (resource packs, shaders, worlds, data packs), keyed by relative path.</summary>
    public string ContentIndexPath => Path.Combine(Directory, "content.json");

    public string SavesDirectory => Path.Combine(GameDirectory, "saves");

    public bool SupportsMods => Config.Loader != LoaderType.Vanilla;

    /// <summary>The instance's own picture on disk, or null when it uses a built-in icon.</summary>
    public string? IconPath => Config.IconFile is { Length: > 0 } file && File.Exists(Path.Combine(Directory, file))
        ? Path.Combine(Directory, file)
        : null;

    /// <summary>Makes a picture the instance's icon (replacing any previous one). Save the config afterwards.</summary>
    public void SetIconImage(byte[] image, string extension)
    {
        ClearIconImage();
        var ext = extension.StartsWith('.') ? extension.ToLowerInvariant() : "." + extension.ToLowerInvariant();
        var file = "icon" + ext;
        File.WriteAllBytes(Path.Combine(Directory, file), image);
        Config.IconFile = file;
    }

    /// <summary>Goes back to a built-in icon. Save the config afterwards.</summary>
    public void ClearIconImage()
    {
        if (Config.IconFile is { Length: > 0 } old)
        {
            try { File.Delete(Path.Combine(Directory, old)); } catch { /* in use: harmless leftover */ }
        }
        Config.IconFile = null;
    }

    /// <summary>The banner chosen for the instance on disk, or null when none was.</summary>
    public string? BannerPath => Config.BannerFile is { Length: > 0 } file && File.Exists(Path.Combine(Directory, file))
        ? Path.Combine(Directory, file)
        : null;

    /// <summary>A fresh file to save a new banner into (new names each time, so pictures cached by name refresh).</summary>
    public string NewBannerPath() => Path.Combine(Directory, $"banner-{DateTime.UtcNow.Ticks:x}.png");

    /// <summary>Makes a picture written to <see cref="NewBannerPath"/> the banner (replacing any previous one). Save the config afterwards.</summary>
    public void SetBanner(string path)
    {
        ClearBanner();
        Config.BannerFile = Path.GetFileName(path);
    }

    /// <summary>Forgets the chosen banner. Save the config afterwards.</summary>
    public void ClearBanner()
    {
        if (Config.BannerFile is { Length: > 0 } old)
        {
            try { File.Delete(Path.Combine(Directory, old)); } catch { /* in use: harmless leftover */ }
        }
        Config.BannerFile = null;
    }
}
