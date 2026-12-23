using Modal.Core.Util;

namespace Modal.Core.Worlds;

/// <summary>
/// A world's banner: a picture cut from a screenshot (or any image). The cut is kept as its own file, so the banner
/// survives the screenshot being deleted; the source and the part chosen are remembered so it can be adjusted later.
/// </summary>
public sealed class WorldBanner
{
    /// <summary>The cropped picture's file name in the banners folder.</summary>
    public string Image { get; set; } = "";

    /// <summary>The picture it was cut from.</summary>
    public string? Source { get; set; }

    /// <summary>The part of the source used, as fractions of its width and height.</summary>
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; } = 1;
    public double Height { get; set; } = 1;

    public DateTimeOffset Updated { get; set; } = DateTimeOffset.Now;
}

/// <summary>World banners, kept in Modal's own folder (worlds are the game's, so nothing is added to them).</summary>
public sealed class WorldBannerStore
{
    private readonly string _directory;
    private readonly string _index;
    private readonly object _gate = new();
    private Dictionary<string, WorldBanner>? _banners;

    public WorldBannerStore(ModalPaths paths)
    {
        _directory = Path.Combine(paths.Root, "banners");
        _index = Path.Combine(_directory, "worlds.json");
    }

    /// <summary>A banner was set or removed (instance id, world folder).</summary>
    public event Action<string, string>? Changed;

    private static string Key(string instanceId, string worldFolder) => instanceId + "/" + worldFolder;

    private Dictionary<string, WorldBanner> All
    {
        get
        {
            if (_banners is not null) return _banners;
            try
            {
                _banners = File.Exists(_index)
                    ? ModalJson.Deserialize<Dictionary<string, WorldBanner>>(File.ReadAllText(_index)) ?? new()
                    : new();
            }
            catch
            {
                // Starting over would write the empty list over it at the next change: keep a copy of what was there.
                try { File.Copy(_index, _index + ".damaged", overwrite: true); } catch { /* nothing to keep */ }
                _banners = new();
            }
            return _banners;
        }
    }

    public WorldBanner? Get(string instanceId, string worldFolder)
    {
        lock (_gate) return All.TryGetValue(Key(instanceId, worldFolder), out var b) ? b : null;
    }

    /// <summary>The banner's picture, if the world has one and its file is there.</summary>
    public string? ImagePath(string instanceId, string worldFolder)
    {
        var banner = Get(instanceId, worldFolder);
        if (banner is null) return null;
        var path = Path.Combine(_directory, banner.Image);
        return File.Exists(path) ? path : null;
    }

    /// <summary>A fresh file to save a new banner into (new names each time, so pictures cached by name refresh).</summary>
    public string NewImagePath(string instanceId, string worldFolder)
    {
        Directory.CreateDirectory(_directory);
        return Path.Combine(_directory, $"{Hashing.Sha1(Key(instanceId, worldFolder))[..12]}-{DateTime.UtcNow.Ticks:x}.png");
    }

    /// <summary>Records a banner whose picture was written to <paramref name="imagePath"/> (from <see cref="NewImagePath"/>).</summary>
    public void Set(string instanceId, string worldFolder, string imagePath, string? source, double x, double y, double width, double height)
    {
        lock (_gate)
        {
            var key = Key(instanceId, worldFolder);
            if (All.TryGetValue(key, out var old)) DeleteImage(old);
            All[key] = new WorldBanner
            {
                Image = Path.GetFileName(imagePath),
                Source = source,
                X = x,
                Y = y,
                Width = width,
                Height = height,
            };
            Save();
        }
        Changed?.Invoke(instanceId, worldFolder);
    }

    public void Remove(string instanceId, string worldFolder)
    {
        lock (_gate)
        {
            var key = Key(instanceId, worldFolder);
            if (!All.Remove(key, out var old)) return;
            DeleteImage(old);
            Save();
        }
        Changed?.Invoke(instanceId, worldFolder);
    }

    private void DeleteImage(WorldBanner banner)
    {
        try
        {
            var path = Path.Combine(_directory, banner.Image);
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // an old picture left behind is harmless
        }
    }

    private void Save()
    {
        Directory.CreateDirectory(_directory);
        ModalJson.WriteFile(_index, All);
    }
}
