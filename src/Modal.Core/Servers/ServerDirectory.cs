using Modal.Core.Instances;
using Modal.Core.Util;

namespace Modal.Core.Servers;

/// <summary>A server in Modal's own list.</summary>
public sealed record FeaturedServer(string Name, string Address, string Description, IReadOnlyList<string> Tags);

/// <summary>
/// Modal's curated server list, plus reading and writing an instance's servers.dat so a server also
/// appears in the game's multiplayer menu.
/// </summary>
public static class ServerDirectory
{
    public static IReadOnlyList<FeaturedServer> Featured { get; } = new[]
    {
        new FeaturedServer("Hypixel", "mc.hypixel.net",
            "The biggest minigame network: Bed Wars, SkyBlock, SkyWars, Murder Mystery and many more.",
            new[] { "Minigames", "SkyBlock" }),
        new FeaturedServer("CubeCraft", "play.cubecraft.net",
            "Fast-paced minigames such as EggWars, SkyWars, Lucky Islands and parkour.",
            new[] { "Minigames", "Parkour" }),
        new FeaturedServer("Wynncraft", "play.wynncraft.com",
            "A full MMORPG inside Minecraft, with a huge hand-built world, quests, classes and dungeons.",
            new[] { "RPG", "Adventure" }),
        new FeaturedServer("ManaCube", "play.manacube.com",
            "Skyblock, parkour, prison and survival game modes for every play style.",
            new[] { "Skyblock", "Survival" }),
        new FeaturedServer("Complex Gaming", "hub.mc-complex.com",
            "Pixelmon, survival, skyblock and factions servers in one network.",
            new[] { "Pixelmon", "Survival" }),
        new FeaturedServer("JartexNetwork", "play.jartexnetwork.com",
            "Factions, skyblock, prison and Bed Wars, with new seasons throughout the year.",
            new[] { "Factions", "Minigames" }),

        // ---------------------------------------------------------------- minigames and PvP
        new FeaturedServer("MCC Island", "play.mccisland.net",
            "The official Minecraft Championship server: party games, parkour, battle boxes and more, all year round.",
            new[] { "Minigames", "Parkour" }),
        new FeaturedServer("Pika Network", "play.pika-network.net",
            "Bed Wars, SkyWars and practice PvP, plus survival, skyblock and prison realms.",
            new[] { "Minigames", "Survival" }),
        new FeaturedServer("BlocksMC", "blocksmc.com",
            "A big minigame network: Bed Wars, SkyWars, Egg Wars, Murder Mystery and more.",
            new[] { "Minigames" }),
        new FeaturedServer("Hoplite", "hoplite.gg",
            "Battle royale: drop in, loot up and be the last player standing.",
            new[] { "Minigames", "PvP" }),
        new FeaturedServer("Minemen Club", "minemen.club",
            "Competitive practice PvP with ranked duels and tournaments.",
            new[] { "PvP" }),
        new FeaturedServer("Mineplex", "mc.mineplex.com",
            "The classic minigame network, back again: Block Hunt, Survival Games, Super Smash Mobs and more.",
            new[] { "Minigames" }),
        new FeaturedServer("PvP Land", "pvp.land",
            "Practice PvP with duels, ranked queues and both old and new combat.",
            new[] { "PvP" }),
        new FeaturedServer("Minehut", "minehut.com",
            "Thousands of player-run servers in one place, from survival worlds to minigames; you can start your own for free.",
            new[] { "Creative", "Minigames" }),

        // ---------------------------------------------------------------- survival, towns and SMPs
        new FeaturedServer("Lifesteal SMP", "lifesteal.net",
            "Survival where killing a player takes one of their hearts, and dying costs one of yours.",
            new[] { "Survival", "PvP" }),
        new FeaturedServer("EarthMC", "play.earthmc.net",
            "Towny on a map of the real Earth: found a town, build a nation and trade with players worldwide.",
            new[] { "Survival" }),
        new FeaturedServer("CraftYourTown", "play.craftyourtown.com",
            "Friendly towny survival with player shops, jobs and a calm community.",
            new[] { "Survival" }),
        new FeaturedServer("Mineberry", "play.mineberry.org",
            "Survival, anarchy, Bed Wars, SkyWars and KitPvP on one busy network.",
            new[] { "Survival", "Anarchy", "Minigames" }),
        new FeaturedServer("MCCentral", "mccentral.org",
            "Skyblock, survival and prison, with regular resets and events.",
            new[] { "SkyBlock", "Survival" }),
        new FeaturedServer("Advancius", "mc.advancius.net",
            "Survival with land claims, an economy and a long-running community.",
            new[] { "Survival" }),
        new FeaturedServer("InsanityCraft", "mc.insanitycraft.net",
            "Survival, factions and skyblock with custom enchants and free ranks.",
            new[] { "Survival", "Factions", "SkyBlock" }),
        new FeaturedServer("AppleMC", "play.applemc.fun",
            "Survival, skyblock and lifesteal with seasonal updates and a friendly community.",
            new[] { "Survival", "SkyBlock" }),
        new FeaturedServer("MunchyMC", "mc.munchymc.com",
            "Prison and survival with custom avatars, fishing and seasonal events.",
            new[] { "Prison", "Survival" }),
        new FeaturedServer("GrieferGames", "griefergames.net",
            "A large German survival server with plots, an economy and freebuild worlds.",
            new[] { "Survival" }),

        // ---------------------------------------------------------------- skyblock, prison and factions
        new FeaturedServer("Skyblock.net", "skyblock.net",
            "One of the original skyblock servers: start on a tiny island and grow it into an empire.",
            new[] { "SkyBlock" }),
        new FeaturedServer("Vortex Network", "play.vortexnetwork.net",
            "Skyblock with custom islands, items and regular new realms.",
            new[] { "SkyBlock" }),
        new FeaturedServer("LemonCloud", "play.lemoncloud.net",
            "Skyblock, factions, survival, prison and creative, all on one network.",
            new[] { "SkyBlock", "Factions", "Creative" }),
        new FeaturedServer("Purple Prison", "play.purpleprison.org",
            "One of the longest-running prison servers: mine, rank up and fight in the PvP warp.",
            new[] { "Prison", "PvP" }),
        new FeaturedServer("OPBlocks", "opblocks.com",
            "Prison and skyblock with overpowered tools, mines and seasonal resets.",
            new[] { "Prison", "SkyBlock" }),
        new FeaturedServer("Minecadia", "play.minecadia.com",
            "Factions, prison and skyblock with frequent seasons and events.",
            new[] { "Factions", "Prison" }),
        new FeaturedServer("MineSuperior", "minesuperior.com",
            "Survival, skyblock and prison with custom enchants and crates.",
            new[] { "Prison", "Survival" }),
        new FeaturedServer("FadeCloud", "play.fadecloud.com",
            "Survival, skyblock and prison realms with custom features.",
            new[] { "Prison", "Survival" }),
        new FeaturedServer("ExtremeCraft", "play.extremecraft.net",
            "Survival, prison and skyblock with custom enchants and events.",
            new[] { "Prison", "Survival" }),
        new FeaturedServer("AkumaMC", "play.akumamc.net",
            "Factions and survival with custom weapons, bosses and events.",
            new[] { "Factions", "Survival" }),

        // ---------------------------------------------------------------- RPG and adventure
        new FeaturedServer("Origin Realms", "originrealms.com",
            "A survival RPG with custom creatures, items and worlds, all without mods.",
            new[] { "RPG", "Survival" }),
        new FeaturedServer("Grand Theft Minecart", "mc.gtm.network",
            "A Grand Theft Auto style city with cars, guns, jobs and gangs.",
            new[] { "RPG", "Adventure" }),

        // ---------------------------------------------------------------- anarchy
        new FeaturedServer("2b2t", "2b2t.org",
            "The oldest anarchy server: no rules, no resets since 2010, and a world full of history.",
            new[] { "Anarchy", "Survival" }),
        new FeaturedServer("Minewind", "minewind.com",
            "Anarchy survival with custom items, bosses and a long-running world.",
            new[] { "Anarchy", "Survival" }),
        new FeaturedServer("Constantiam", "constantiam.net",
            "A long-running anarchy server with no resets.",
            new[] { "Anarchy", "Survival" }),
        new FeaturedServer("6b6t", "6b6t.org",
            "Anarchy survival without rules or resets, with a large, busy world.",
            new[] { "Anarchy", "Survival" }),
        new FeaturedServer("9b9t", "9b9t.com",
            "Anarchy survival: no rules, no bans for gameplay, and an old world to explore.",
            new[] { "Anarchy", "Survival" }),

        // ---------------------------------------------------------------- in other languages
        new FeaturedServer("GommeHD", "gommehd.net",
            "Germany's biggest minigame network: Bed Wars, SkyWars, Cores and more (German).",
            new[] { "Minigames" }),
        new FeaturedServer("Rinaorc", "play.rinaorc.com",
            "French minigames and survival with frequent new modes (French).",
            new[] { "Minigames", "Survival" }),
        new FeaturedServer("Universocraft", "mc.universocraft.com",
            "The largest Spanish-speaking minigame network: SkyWars, Bed Wars and more (Spanish).",
            new[] { "Minigames" }),
        new FeaturedServer("Mush", "mush.com.br",
            "Brazilian PvP and minigames: Bed Wars, HG and duels (Portuguese).",
            new[] { "Minigames", "PvP" }),
        new FeaturedServer("CoralMC", "play.coralmc.it",
            "Italy's biggest network: Bed Wars, SkyWars and survival (Italian).",
            new[] { "Minigames", "Survival" }),
    };

    /// <summary>A server list larger than this is broken or hostile (thousands of servers with icons stay well under).</summary>
    private const long MaxServersFile = 16 * 1024 * 1024;

    public static string ServersFile(Instance instance) => Path.Combine(instance.GameDirectory, "servers.dat");

    /// <summary>Server addresses already in the instance's multiplayer list.</summary>
    public static IReadOnlyList<(string Name, string Address)> List(Instance instance)
    {
        var path = ServersFile(instance);
        if (!File.Exists(path)) return Array.Empty<(string, string)>();
        try
        {
            var bytes = Util.SafeFiles.ReadAllBytes(instance.GameDirectory, path, MaxServersFile);
            if (bytes is null) return Array.Empty<(string, string)>();
            using var stream = new MemoryStream(bytes);
            var root = Nbt.Read(stream);
            return (root["servers"] as NbtList ?? new NbtList(10))
                .OfType<NbtCompound>()
                .Select(s => (s.GetString("name") ?? "", s.GetString("ip") ?? ""))
                .Where(s => s.Item2.Length > 0)
                .ToList();
        }
        catch
        {
            return Array.Empty<(string, string)>();
        }
    }

    /// <summary>
    /// Adds the server to the instance's multiplayer list (at the top) unless it's already there.
    /// Returns false when it was already listed.
    /// </summary>
    public static bool Add(Instance instance, string name, string address, byte[]? icon = null)
    {
        Directory.CreateDirectory(instance.GameDirectory);
        var path = ServersFile(instance);
        // A new list only when there's none yet. One that can't be read just now (the game is writing it, or it's in a
        // form Modal doesn't know) is left alone: writing a fresh list over it would lose every server saved in it.
        NbtCompound root;
        if (!File.Exists(path))
        {
            root = new NbtCompound();
        }
        else
        {
            // The game writes this file: a plain one in its folder only, and not a huge one.
            var bytes = Util.SafeFiles.ReadAllBytes(instance.GameDirectory, path, MaxServersFile)
                ?? throw new IOException("The server list is behind a link or isn't a plain file, so Modal leaves it alone.");
            using var stream = new MemoryStream(bytes);
            root = Nbt.Read(stream);
        }

        if (root["servers"] is not NbtList servers)
        {
            servers = new NbtList(10);
            root["servers"] = servers;
        }

        if (servers.OfType<NbtCompound>().Any(s => string.Equals(s.GetString("ip"), address, StringComparison.OrdinalIgnoreCase)))
            return false;

        var entry = new NbtCompound
        {
            new("name", name),
            new("ip", address),
        };
        if (icon is { Length: > 0 }) entry.Add(new("icon", Convert.ToBase64String(icon)));
        servers.ElementType = 10;
        servers.Insert(0, entry);

        // Through a new file of its own that then replaces the list: a crash can't leave the player with a broken one,
        // and a link the game left in its place (or at a temporary name) is replaced, never written through.
        Util.SafeFiles.Write(instance.GameDirectory, path, stream => Nbt.Write(stream, root));
        return true;
    }
}
