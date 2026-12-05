using System.IO.Compression;
using Modal.Core.Instances;
using Modal.Core.Util;

namespace Modal.Core.Worlds;

public enum WorldGameMode
{
    Survival,
    Creative,
    Adventure,
    Spectator,
}

/// <summary>A singleplayer world, as its level.dat describes it.</summary>
/// <param name="Path">The world's folder.</param>
/// <param name="Name">The name shown in the game's world list (LevelName), or the folder's name.</param>
/// <param name="Day">The in-game day it's on (day 1 is the first).</param>
/// <param name="IconPath">The world's icon.png (the picture in the game's world list), if it has one.</param>
public sealed record WorldInfo(
    string Path,
    string Name,
    DateTimeOffset LastPlayed,
    WorldGameMode Mode,
    bool Hardcore,
    bool Cheats,
    string? Version,
    long Day,
    string? IconPath)
{
    /// <summary>The folder's name: what Quick Play and the game's files call the world.</summary>
    public string Folder => System.IO.Path.GetFileName(Path);
}

/// <summary>Reads worlds' level.dat files (gzip-compressed NBT).</summary>
public static class WorldReader
{
    /// <summary>The instance's worlds, most recently played first.</summary>
    public static IReadOnlyList<WorldInfo> List(Instance instance)
    {
        if (!Directory.Exists(instance.SavesDirectory)) return Array.Empty<WorldInfo>();
        return Directory.GetDirectories(instance.SavesDirectory)
            .Select(Read)
            .OfType<WorldInfo>()
            .OrderByDescending(w => w.LastPlayed)
            .ToList();
    }

    /// <summary>The world in <paramref name="directory"/>, or null when it isn't one (no level.dat).</summary>
    public static WorldInfo? Read(string directory)
    {
        var levelDat = Path.Combine(directory, "level.dat");
        if (!File.Exists(levelDat)) return null;
        var icon = Path.Combine(directory, "icon.png");
        var iconPath = File.Exists(icon) && Util.SafeFiles.IsPlainFile(directory, icon) ? icon : null;
        var fallbackTime = new DateTimeOffset(File.GetLastWriteTime(levelDat));
        try
        {
            NbtCompound root;
            // A plain file in the world's folder: not through a link, and not a pipe (which would never end).
            using (var file = Util.SafeFiles.OpenRead(directory, levelDat) ?? throw new IOException("level.dat isn't a plain file."))
            using (var gzip = new GZipStream(file, CompressionMode.Decompress))
            using (var buffer = new MemoryStream())
            {
                // A world's level.dat is a few KB: one that unpacks to more is broken or made to fill memory.
                const int maxUnpacked = 16 * 1024 * 1024;
                var chunk = new byte[81920];
                int read;
                while ((read = gzip.Read(chunk, 0, chunk.Length)) > 0)
                {
                    if (buffer.Length + read > maxUnpacked) throw new InvalidDataException("level.dat is too big.");
                    buffer.Write(chunk, 0, read);
                }
                buffer.Position = 0;
                root = Nbt.Read(buffer);
            }
            var data = root["Data"] as NbtCompound ?? root;

            var name = data.GetString("LevelName");
            var lastPlayed = data["LastPlayed"] is long ms && ms > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime() : fallbackTime;
            var mode = Number(data["GameType"]) switch
            {
                1 => WorldGameMode.Creative,
                2 => WorldGameMode.Adventure,
                3 => WorldGameMode.Spectator,
                _ => WorldGameMode.Survival,
            };
            var version = (data["Version"] as NbtCompound)?.GetString("Name");
            var time = Number(data["DayTime"]) ?? Number(data["Time"]) ?? 0;
            return new WorldInfo(directory, string.IsNullOrWhiteSpace(name) ? Path.GetFileName(directory) : name, lastPlayed, mode,
                Number(data["hardcore"]) == 1, Number(data["allowCommands"]) == 1, version, time / 24000 + 1, iconPath);
        }
        catch (Exception)
        {
            // A damaged or unusual level.dat still lists the world, with what the folder can tell.
            return new WorldInfo(directory, Path.GetFileName(directory), fallbackTime, WorldGameMode.Survival, false, false, null, 1, iconPath);
        }
    }

    private static long? Number(object? value) => value switch
    {
        byte b => b,
        short s => s,
        int i => i,
        long l => l,
        _ => null,
    };
}
