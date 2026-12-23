using System.IO.Compression;
using System.Text.Json.Nodes;
using Modal.Core.Files;
using Modal.Core.Net;
using Modal.Core.Security;

namespace Modal.Core.Servers;

/// <summary>Which of the server's player lists.</summary>
public enum PlayerList
{
    Operators,
    Whitelist,
    Banned,
}

public sealed record ServerPlayerEntry(string Name, string? Uuid, string? Detail);

public sealed record ServerWorld(string Name, string Path, long Size, DateTime Modified, bool IsMain, string? Dimension);

public sealed record ServerBackup(string Name, string Path, long Size, DateTime Created);

public sealed record ServerAddon(string Name, string Path, long Size, bool Enabled);

public sealed record ServerFileEntry(string Name, string Path, bool IsFolder, long Size, DateTime Modified);

/// <summary>Reading and changing what's in a server's folder: player lists, worlds, backups, plugins and mods.</summary>
public static class ServerData
{
    // ---------------------------------------------------------------- player lists

    public static string ListFile(PlayerList list) => list switch
    {
        PlayerList.Operators => "ops.json",
        PlayerList.Whitelist => "whitelist.json",
        _ => "banned-players.json",
    };

    public static IReadOnlyList<ServerPlayerEntry> ReadList(ManagedServer server, PlayerList list)
    {
        var path = Path.Combine(server.Directory, ListFile(list));
        try
        {
            if (!File.Exists(path)) return Array.Empty<ServerPlayerEntry>();
            return (JsonNode.Parse(File.ReadAllText(path))?.AsArray() ?? new JsonArray())
                .Select(n => new ServerPlayerEntry(
                    n?["name"]?.GetValue<string>() ?? "?",
                    n?["uuid"]?.GetValue<string>(),
                    list switch
                    {
                        PlayerList.Operators => n?["level"] is { } level ? $"Level {level}" : null,
                        PlayerList.Banned => n?["reason"]?.GetValue<string>(),
                        _ => null,
                    }))
                .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch
        {
            return Array.Empty<ServerPlayerEntry>();
        }
    }

    /// <summary>
    /// Adds a player to a list while the server is stopped (a running server is told with a command instead, since it
    /// rewrites these files itself). The UUID comes from Mojang, as the server would look it up.
    /// </summary>
    public static async Task AddToListAsync(ManagedServer server, PlayerList list, string name, CancellationToken ct = default)
    {
        var profile = JsonNode.Parse(await ModalHttp.GetStringAsync($"https://api.mojang.com/users/profiles/minecraft/{Uri.EscapeDataString(name)}", ct));
        var id = profile?["id"]?.GetValue<string>() ?? throw new InvalidOperationException($"There's no Minecraft player called {name}.");
        var realName = profile?["name"]?.GetValue<string>() ?? name;
        var uuid = $"{id[..8]}-{id[8..12]}-{id[12..16]}-{id[16..20]}-{id[20..]}";

        var path = Path.Combine(server.Directory, ListFile(list));
        var array = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path))?.AsArray() ?? new JsonArray() : new JsonArray();
        if (array.Any(n => string.Equals(n?["uuid"]?.GetValue<string>(), uuid, StringComparison.OrdinalIgnoreCase))) return;
        var entry = new JsonObject { ["uuid"] = uuid, ["name"] = realName };
        if (list == PlayerList.Operators)
        {
            entry["level"] = 4;
            entry["bypassesPlayerLimit"] = false;
        }
        else if (list == PlayerList.Banned)
        {
            var now = DateTimeOffset.Now; // the server's own format: "2026-10-12 18:04:11 +0200"
            entry["created"] = $"{now:yyyy-MM-dd HH:mm:ss} {(now.Offset < TimeSpan.Zero ? "-" : "+")}{now.Offset:hhmm}";
            entry["source"] = "Modal";
            entry["expires"] = "forever";
            entry["reason"] = "Banned by an operator.";
        }
        array.Add(entry);
        await AtomicFile.WriteAllBytesAsync(path, ListBytes(array), ct);
    }

    public static void RemoveFromList(ManagedServer server, PlayerList list, string name)
    {
        var path = Path.Combine(server.Directory, ListFile(list));
        if (!File.Exists(path)) return;
        var array = JsonNode.Parse(File.ReadAllText(path))?.AsArray() ?? new JsonArray();
        foreach (var node in array.Where(n => string.Equals(n?["name"]?.GetValue<string>(), name, StringComparison.OrdinalIgnoreCase)).ToList())
            array.Remove(node);
        AtomicFile.WriteAllBytes(path, ListBytes(array));
    }

    // Written whole or not at all: a list cut off halfway is one the server can't read, and it starts over empty.
    private static byte[] ListBytes(JsonArray array) =>
        System.Text.Encoding.UTF8.GetBytes(array.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));

    // ---------------------------------------------------------------- worlds

    /// <summary>World folders (anything with a level.dat), the main one first.</summary>
    public static IReadOnlyList<ServerWorld> Worlds(ManagedServer server)
    {
        var main = server.LevelName;
        return Directory.GetDirectories(server.Directory)
            .Where(d => File.Exists(Path.Combine(d, "level.dat")))
            .Select(d =>
            {
                var name = Path.GetFileName(d);
                // Paper and Purpur keep the Nether and End in their own folders next to the main world.
                var dimension = name.EndsWith("_nether", StringComparison.OrdinalIgnoreCase) ? "Nether"
                    : name.EndsWith("_the_end", StringComparison.OrdinalIgnoreCase) ? "The End" : null;
                return new ServerWorld(name, d, FolderSize(d), Directory.GetLastWriteTime(d), name == main, dimension);
            })
            .OrderByDescending(w => w.IsMain)
            .ThenBy(w => w.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// The main world and, on Paper/Purpur, its Nether and End folders. Only plain folder names in the server's own
    /// folder: level-name comes from server.properties, and an imported server's could say "..".
    /// </summary>
    public static IEnumerable<string> WorldFolders(ManagedServer server)
    {
        var main = server.LevelName;
        if (!SafePaths.IsSafeName(main)) yield break;
        foreach (var name in new[] { main, main + "_nether", main + "_the_end" })
        {
            var dir = Path.Combine(server.Directory, name);
            if (Directory.Exists(dir)) yield return dir;
        }
    }

    // ---------------------------------------------------------------- backups

    public static IReadOnlyList<ServerBackup> Backups(ManagedServer server)
    {
        if (!Directory.Exists(server.BackupsDirectory)) return Array.Empty<ServerBackup>();
        return Directory.GetFiles(server.BackupsDirectory, "*.zip")
            .Select(f => new FileInfo(f))
            .OrderByDescending(f => f.CreationTime)
            .Select(f => new ServerBackup(Path.GetFileNameWithoutExtension(f.Name), f.FullName, f.Length, f.CreationTime))
            .ToList();
    }

    /// <summary>
    /// Zips the worlds (main, Nether, End) into backups/. Tell a running server to save first. The zip is made under
    /// another name and only becomes a backup once it's complete: one cut short (a file that couldn't be read, a full
    /// disk) would otherwise sit in the list looking like a good backup, and restoring it would lose the rest.
    /// </summary>
    public static ServerBackup CreateBackup(ManagedServer server)
    {
        Directory.CreateDirectory(server.BackupsDirectory);
        var name = $"{server.LevelName} {DateTime.Now:yyyy-MM-dd HH-mm-ss}";
        var path = Path.Combine(server.BackupsDirectory, name + ".zip");
        var folders = WorldFolders(server).ToList();
        if (folders.Count == 0) throw new InvalidOperationException("There's no world yet. Start the server once to create it.");
        if (File.Exists(path)) throw new IOException($"There's already a backup called {name}.");
        var partial = path + ".partial";
        try
        {
            using (var file = new FileStream(partial, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
                {
                    foreach (var folder in folders)
                    {
                        foreach (var item in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                        {
                            if (Path.GetFileName(item) == "session.lock") continue; // held open by a running server
                            var entry = Path.GetRelativePath(server.Directory, item).Replace('\\', '/');
                            using var source = new FileStream(item, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                            using var target = zip.CreateEntry(entry, CompressionLevel.Fastest).Open();
                            source.CopyTo(target);
                        }
                    }
                }
                file.Flush(flushToDisk: true);
            }
            File.Move(partial, path);
        }
        catch
        {
            try { File.Delete(partial); } catch { /* left over; never listed as a backup */ }
            throw;
        }
        var info = new FileInfo(path);
        return new ServerBackup(name, path, info.Length, info.CreationTime);
    }

    /// <summary>
    /// Replaces the worlds with the ones in the backup (the server must be stopped). Each top folder in the backup is
    /// a world, and only that: any zip can sit in backups/, so one whose entries aren't all inside plain folders
    /// ("../", "/", "C:", files at the top) is refused before anything is deleted.
    /// The backup is unpacked in full first, and the worlds swapped only then: a damaged backup (or a full disk) found
    /// halfway leaves the current worlds as they are, instead of deleted with only part of the backup in their place.
    /// </summary>
    public static void RestoreBackup(ManagedServer server, ServerBackup backup)
    {
        using var zip = ZipFile.OpenRead(backup.Path);
        var root = Path.GetFullPath(server.Directory);
        var entries = zip.Entries.Select(e => (Entry: e, Name: e.FullName.Replace('\\', '/'))).ToList();
        if (entries.Count == 0 || entries.Any(e => !IsWorldEntry(e.Name) || !SafePaths.IsInside(Path.Combine(root, e.Name), root)))
            throw new InvalidDataException("This backup has files outside its world folders, so Modal won't restore it.");
        // A world has its level.dat: a "mods" or "backups" folder in the zip isn't one, and isn't replaced.
        var worlds = entries.Select(e => e.Name.Split('/')[0]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (worlds.Any(w => !entries.Any(e => e.Name.Equals(w + "/level.dat", StringComparison.OrdinalIgnoreCase))))
            throw new InvalidDataException("This backup has folders that aren't worlds, so Modal won't restore it.");
        // Replacing the folder the backups are in would delete every other backup with it.
        if (worlds.Any(w => w.Equals(Path.GetFileName(server.BackupsDirectory), StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("This backup would replace the backups folder, so Modal won't restore it.");

        var id = Guid.NewGuid().ToString("N")[..8];
        var staging = Path.Combine(root, ".modal-restore-" + id);
        var aside = Path.Combine(root, ".modal-replaced-" + id);
        try
        {
            foreach (var (entry, name) in entries)
            {
                var target = Path.GetFullPath(Path.Combine(staging, name));
                if (name.EndsWith('/'))
                {
                    Directory.CreateDirectory(target);
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target, overwrite: true);
            }
        }
        catch
        {
            TryDeleteFolder(staging);
            throw;
        }

        // Each world in turn: the current one moved aside, the restored one moved in. A folder that can't be moved
        // (a file in it open in another program) puts back everything done so far.
        var done = new List<(string Live, string? Old)>();
        try
        {
            foreach (var world in worlds)
            {
                var live = Path.Combine(root, world);
                string? old = null;
                if (Directory.Exists(live))
                {
                    Directory.CreateDirectory(aside);
                    old = Path.Combine(aside, world);
                    Directory.Move(live, old);
                }
                done.Add((live, old));
                Directory.Move(Path.Combine(staging, world), live);
            }
        }
        catch
        {
            foreach (var (live, old) in Enumerable.Reverse(done))
            {
                try
                {
                    if (old is null || !Directory.Exists(old)) continue;
                    if (Directory.Exists(live)) Directory.Delete(live, recursive: true);
                    Directory.Move(old, live);
                }
                catch
                {
                    // still in the .modal-replaced folder, not lost
                }
            }
            TryDeleteFolder(staging);
            if (Directory.Exists(aside) && !Directory.EnumerateFileSystemEntries(aside).Any()) TryDeleteFolder(aside);
            throw;
        }
        TryDeleteFolder(staging);
        TryDeleteFolder(aside);
    }

    /// <summary>
    /// Deletes a folder (a server, a world) and what's in it, but only the links in it: a world or folder linked in
    /// from elsewhere (a junction, a symbolic link) loses its link, never its files. Windows refuses to delete a
    /// junction partway through a recursive delete, which left the folder half deleted with an error.
    /// </summary>
    public static void DeleteFolder(string path)
    {
        var info = new DirectoryInfo(path);
        if (!info.Exists) return;
        if (info.LinkTarget is not null)
        {
            info.Delete();
            return;
        }
        foreach (var sub in info.EnumerateDirectories())
        {
            if (sub.LinkTarget is not null) sub.Delete(); // the link only
            else DeleteFolder(sub.FullName);
        }
        info.Delete(recursive: true);
    }

    private static void TryDeleteFolder(string path)
    {
        try
        {
            if (Directory.Exists(path)) DeleteFolder(path);
        }
        catch
        {
            // a hidden leftover in the server's folder, harmless
        }
    }

    /// <summary>"world/region/r.0.0.mca": inside a plain top folder, with no "..", "." or empty parts on the way.</summary>
    private static bool IsWorldEntry(string name)
    {
        var parts = name.TrimEnd('/').Split('/');
        return parts.Length >= 2 && parts.All(SafePaths.IsSafeName);
    }

    // ---------------------------------------------------------------- plugins and mods

    public static IReadOnlyList<ServerAddon> Addons(ManagedServer server)
    {
        if (ServerSoftwares.AddonsFolder(server.Config.Software) is not { } folder) return Array.Empty<ServerAddon>();
        var dir = Path.Combine(server.Directory, folder);
        if (!Directory.Exists(dir)) return Array.Empty<ServerAddon>();
        return Directory.GetFiles(dir)
            .Where(f => f.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase))
            .Select(f => new FileInfo(f))
            .Select(f => new ServerAddon(AddonName(f.Name), f.FullName, f.Length, f.Name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)))
            .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static string SetAddonEnabled(ServerAddon addon, bool enabled)
    {
        var target = enabled
            ? addon.Path.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase) ? addon.Path[..^".disabled".Length] : addon.Path
            : addon.Path.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase) ? addon.Path : addon.Path + ".disabled";
        if (target != addon.Path) File.Move(addon.Path, target);
        return target;
    }

    private static string AddonName(string file)
    {
        var name = file.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase) ? file[..^".disabled".Length] : file;
        return Path.GetFileNameWithoutExtension(name);
    }

    // ---------------------------------------------------------------- files

    public static IReadOnlyList<ServerFileEntry> Files(string folder)
    {
        if (!Directory.Exists(folder)) return Array.Empty<ServerFileEntry>();
        var dirs = new DirectoryInfo(folder).GetDirectories()
            .Where(d => !d.Name.StartsWith('.'))
            .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .Select(d => new ServerFileEntry(d.Name, d.FullName, true, 0, d.LastWriteTime));
        var files = new DirectoryInfo(folder).GetFiles()
            .Where(f => f.Name != ManagedServer.ConfigFileName && f.Name != ServerPlugins.IndexFileName)
            .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .Select(f => new ServerFileEntry(f.Name, f.FullName, false, f.Length, f.LastWriteTime));
        return dirs.Concat(files).ToList();
    }

    public static long FolderSize(string folder)
    {
        try
        {
            return new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        }
        catch
        {
            return 0;
        }
    }

    public static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)), overwrite: true);
        foreach (var dir in Directory.GetDirectories(from)) CopyFolder(dir, Path.Combine(to, Path.GetFileName(dir)));
    }
}
