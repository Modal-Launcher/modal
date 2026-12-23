namespace Modal.Core;

/// <summary>
/// Locations of everything Modal stores on disk. Libraries, assets, versions and Java runtimes
/// are shared between instances; each instance gets its own folder under <see cref="Instances"/>.
/// </summary>
public sealed class ModalPaths
{
    public ModalPaths(string root)
    {
        Root = Path.GetFullPath(root);
    }

    public string Root { get; }

    public string Libraries => Path.Combine(Root, "libraries");
    public string Assets => Path.Combine(Root, "assets");
    public string AssetIndexes => Path.Combine(Assets, "indexes");
    public string AssetObjects => Path.Combine(Assets, "objects");
    public string LogConfigs => Path.Combine(Assets, "log_configs");
    public string Versions => Path.Combine(Root, "versions");
    public string Runtimes => Path.Combine(Root, "runtimes");
    public string Instances => Path.Combine(Root, "instances");

    /// <summary>Minecraft servers the player runs on this PC, one folder each.</summary>
    public string Servers => Path.Combine(Root, "servers");
    public string Natives => Path.Combine(Root, "natives");
    public string Cache => Path.Combine(Root, "cache");
    public string Logs => Path.Combine(Root, "logs");

    public string SettingsFile => Path.Combine(Root, "settings.json");
    public string AccountsFile => Path.Combine(Root, "accounts.json");

    /// <summary>Proof that a signed-in Microsoft account owns the game, which offline accounts need (Auth.OwnershipProof).</summary>
    public string OwnershipFile => Path.Combine(Root, "ownership.json");

    // Version ids come from loaders' servers and modpacks: one that isn't a plain version never names a folder.
    public string VersionDirectory(string id) => Path.Combine(Versions, Security.SafePaths.RequireVersion(id, "version id"));
    public string VersionJson(string id) => Path.Combine(VersionDirectory(id), id + ".json");
    public string VersionJar(string id) => Path.Combine(VersionDirectory(id), id + ".jar");

    /// <summary>
    /// The default data folder: %APPDATA%\Modal on Windows, ~/Library/Application Support/Modal on
    /// macOS and $XDG_DATA_HOME/modal on Linux. Set MODAL_HOME to override it.
    /// </summary>
    public static ModalPaths CreateDefault()
    {
        var overridePath = Environment.GetEnvironmentVariable("MODAL_HOME");
        if (!string.IsNullOrWhiteSpace(overridePath))
            return new ModalPaths(overridePath);

        string root;
        if (OperatingSystem.IsWindows())
        {
            root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Modal");
        }
        else if (OperatingSystem.IsMacOS())
        {
            root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Library", "Application Support", "Modal");
        }
        else
        {
            var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            if (string.IsNullOrWhiteSpace(xdg))
                xdg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
            root = Path.Combine(xdg, "modal");
        }

        return new ModalPaths(root);
    }

    public void EnsureCreated()
    {
        foreach (var dir in new[] { Root, Libraries, AssetIndexes, AssetObjects, Versions, Runtimes, Instances, Servers, Cache, Logs })
            Directory.CreateDirectory(dir);

        // On Linux and macOS a new folder is open to every user; Modal's holds sign-ins, so it's the owner's only (0700).
        // Windows keeps the profile's AppData to its user already.
        if (!OperatingSystem.IsWindows())
        {
            try { File.SetUnixFileMode(Root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a folder Modal doesn't own (MODAL_HOME) */ }
        }
    }
}
