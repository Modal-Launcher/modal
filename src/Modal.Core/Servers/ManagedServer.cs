using Modal.Core.Util;

namespace Modal.Core.Servers;

/// <summary>What runs the server.</summary>
public enum ServerSoftware
{
    /// <summary>Mojang's own server.</summary>
    Vanilla,

    /// <summary>Fast, with plugins (Bukkit/Spigot/Paper).</summary>
    Paper,

    /// <summary>Paper with extra settings.</summary>
    Purpur,

    /// <summary>Fabric mods.</summary>
    Fabric,

    /// <summary>Forge mods.</summary>
    Forge,

    /// <summary>NeoForge mods.</summary>
    NeoForge,
}

public static class ServerSoftwares
{
    public static string DisplayName(ServerSoftware software) => software switch
    {
        ServerSoftware.NeoForge => "NeoForge",
        _ => software.ToString(),
    };

    /// <summary>Plugins (Paper, Purpur) or mods (Fabric, Forge, NeoForge); vanilla has neither.</summary>
    public static bool HasPlugins(ServerSoftware software) => software is ServerSoftware.Paper or ServerSoftware.Purpur;

    public static bool HasMods(ServerSoftware software) => software is ServerSoftware.Fabric or ServerSoftware.Forge or ServerSoftware.NeoForge;

    public static string? AddonsFolder(ServerSoftware software)
        => HasPlugins(software) ? "plugins" : HasMods(software) ? "mods" : null;
}

/// <summary>What Modal keeps about a server (<c>.modal-server.json</c> in its folder).</summary>
public sealed class ServerConfig
{
    public string Name { get; set; } = "";
    public ServerSoftware Software { get; set; }
    public string GameVersion { get; set; } = "";

    /// <summary>The software's own build or loader version ("132" for Paper, "0.16.10" for Fabric…).</summary>
    public string? Build { get; set; }

    /// <summary>
    /// How it starts: a jar in the folder ("server.jar"), or for modern Forge/NeoForge the argument file the
    /// installer made ("@libraries/…/win_args.txt").
    /// </summary>
    public string? Launch { get; set; }

    public int MemoryMb { get; set; } = 4096;
    public string? JavaPath { get; set; }
    public string? JvmArguments { get; set; }

    /// <summary>Starts it again when it stops on its own (a crash), after a few seconds.</summary>
    public bool RestartOnCrash { get; set; }

    /// <summary>The picture chosen for it (a file in its folder); null shows its letter. See <see cref="ServerIcon"/>.</summary>
    public string? IconFile { get; set; }

    /// <summary>The server-icon.png Modal wrote (its SHA-256), so one made by somebody else is never replaced for good.</summary>
    public string? ListIconHash { get; set; }

    /// <summary>The server-icon.png that was there before Modal's, moved aside under this name.</summary>
    public string? ListIconAside { get; set; }

    public DateTimeOffset Created { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset? LastStarted { get; set; }

    /// <summary>
    /// The server.properties difficulty Modal last put into the world. The game only reads that setting when a world
    /// is created, so Modal applies a changed one with the difficulty command (an in-game /difficulty then sticks).
    /// </summary>
    public string? AppliedDifficulty { get; set; }
}

/// <summary>One server: its folder (where it runs, with worlds, configs and plugins) and its settings.</summary>
public sealed class ManagedServer
{
    public const string ConfigFileName = ".modal-server.json";

    public ManagedServer(string directory, ServerConfig config)
    {
        Directory = directory;
        Config = config;
    }

    public string Id => Path.GetFileName(Directory);
    public string Directory { get; }
    public ServerConfig Config { get; }
    public string ConfigPath => Path.Combine(Directory, ConfigFileName);
    public string PropertiesPath => Path.Combine(Directory, "server.properties");
    public string EulaPath => Path.Combine(Directory, "eula.txt");
    public string BackupsDirectory => Path.Combine(Directory, "backups");

    public bool EulaAccepted
    {
        get
        {
            try
            {
                return File.Exists(EulaPath) && File.ReadAllLines(EulaPath)
                    .Any(l => l.Trim().Replace(" ", "").Equals("eula=true", StringComparison.OrdinalIgnoreCase));
            }
            catch
            {
                return false;
            }
        }
    }

    public void AcceptEula() => File.WriteAllText(EulaPath,
        $"# Accepted in Modal on {DateTimeOffset.Now:yyyy-MM-dd HH:mm} (https://aka.ms/MinecraftEULA)\neula=true\n");

    /// <summary>The port players connect to (from server.properties; 25565 by default).</summary>
    public int Port => int.TryParse(ServerProperties.Load(PropertiesPath).Get("server-port"), out var port) ? port : 25565;

    /// <summary>The main world's folder name (server.properties "level-name").</summary>
    public string LevelName => ServerProperties.Load(PropertiesPath).Get("level-name") is { Length: > 0 } name ? name : "world";
}

/// <summary>Finds, creates and removes servers under <see cref="ModalPaths.Servers"/>.</summary>
public sealed class ServerManager
{
    private readonly ModalPaths _paths;

    public ServerManager(ModalPaths paths)
    {
        _paths = paths;
    }

    public IReadOnlyList<ManagedServer> LoadAll()
    {
        var list = new List<ManagedServer>();
        if (!System.IO.Directory.Exists(_paths.Servers)) return list;
        foreach (var dir in System.IO.Directory.GetDirectories(_paths.Servers))
        {
            try
            {
                var file = Path.Combine(dir, ManagedServer.ConfigFileName);
                if (!File.Exists(file)) continue;
                if (ModalJson.Deserialize<ServerConfig>(File.ReadAllText(file)) is { } config) list.Add(new ManagedServer(dir, config));
            }
            catch
            {
                // a damaged server folder is skipped, not fatal
            }
        }
        return list.OrderByDescending(s => s.Config.LastStarted ?? s.Config.Created).ToList();
    }

    public ManagedServer Create(string name, ServerSoftware software, string gameVersion, int memoryMb)
    {
        var dir = UniqueDirectory(name);
        System.IO.Directory.CreateDirectory(dir);
        var server = new ManagedServer(dir, new ServerConfig
        {
            Name = name,
            Software = software,
            GameVersion = gameVersion,
            MemoryMb = memoryMb,
        });
        // Sensible starting properties; the server fills in the rest the first time it runs.
        var properties = ServerProperties.Read(server.PropertiesPath);
        properties.Set("motd", $"{name} §7· Modal");
        properties.Set("server-port", "25565");
        properties.Save(server.PropertiesPath);
        Save(server);
        return server;
    }

    /// <summary>
    /// Brings in a server that already exists elsewhere: the folder is copied in and its jar becomes the way it
    /// starts. Software and version are guessed from the jar's name and can be corrected in Settings.
    /// </summary>
    public ManagedServer Import(string folder)
    {
        var name = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var dir = UniqueDirectory(name);
        try
        {
            FolderCopy.Copy(folder, dir);
        }
        catch
        {
            // Half a server (a file in use, a full disk) is no server
            try { ServerData.DeleteFolder(dir); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* without a config: not listed */ }
            throw;
        }
        var jar = System.IO.Directory.GetFiles(dir, "*.jar")
            .OrderByDescending(j => Path.GetFileName(j).Contains("server", StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault();
        var file = jar is null ? "" : Path.GetFileName(jar).ToLowerInvariant();
        var software = file.Contains("paper") ? ServerSoftware.Paper
            : file.Contains("purpur") ? ServerSoftware.Purpur
            : file.Contains("fabric") ? ServerSoftware.Fabric
            : file.Contains("neoforge") ? ServerSoftware.NeoForge
            : file.Contains("forge") ? ServerSoftware.Forge
            : ServerSoftware.Vanilla;
        var version = System.Text.RegularExpressions.Regex.Match(file, @"1\.\d+(\.\d+)?|\d{2}\.\d+(\.\d+)?").Value;
        var server = new ManagedServer(dir, new ServerConfig
        {
            Name = name,
            Software = software,
            GameVersion = version,
            Launch = jar is null ? null : Path.GetFileName(jar),
        });
        Save(server);
        return server;
    }

    public void Save(ManagedServer server) => ModalJson.WriteFile(server.ConfigPath, server.Config);

    public void Delete(ManagedServer server)
    {
        // Only the server's own files: a world linked in from elsewhere keeps its files.
        ServerData.DeleteFolder(server.Directory);
    }

    private string UniqueDirectory(string name)
    {
        var safe = new string(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c == ' ' ? '-' : char.ToLowerInvariant(c)).ToArray()).Trim('-');
        if (safe.Length == 0) safe = "server";
        var dir = Path.Combine(_paths.Servers, safe);
        for (var n = 2; System.IO.Directory.Exists(dir); n++) dir = Path.Combine(_paths.Servers, $"{safe}-{n}");
        return dir;
    }
}
