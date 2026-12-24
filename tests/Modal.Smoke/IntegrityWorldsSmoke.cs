using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using Modal.Core;
using Modal.Core.Files;
using Modal.Core.Instances;
using Modal.Core.Servers;
using Modal.Core.Util;
using Modal.Core.Worlds;

namespace Modal.Smoke;

/// <summary>
/// Worlds, servers and game configs never left damaged: config files written whole and in their own encoding,
/// servers.dat keeping everything Modal doesn't know, server backups that can't be half made or half restored, and
/// deletes that stay inside their folder. Everything in a temporary folder.
/// </summary>
internal static class IntegrityWorldsSmoke
{
    private static int _failures;

    public static int Run()
    {
        _failures = 0;
        var temp = Path.Combine(Path.GetTempPath(), "modal-integrity-worlds-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(temp);
        try
        {
            Section("Atomic writes", () => Atomic(temp));
            Section("Text files keep their encoding", () => TextFiles(temp));
            Section("server.properties", () => Properties(temp));
            Section("servers.dat", () => ServersDat(temp));
            Section("World level.dat is only read", () => LevelDat(temp));
            Section("Server player lists", () => PlayerLists(temp));
            Section("Server backups", () => Backups(temp));
            Section("Server delete", () => ServerDelete(temp));
            Section("World banners", () => Banners(temp));
        }
        finally
        {
            try
            {
                foreach (var link in Directory.EnumerateDirectories(temp, "*", SearchOption.AllDirectories).Where(d => new DirectoryInfo(d).LinkTarget is not null).ToList())
                    Directory.Delete(link);
                Directory.Delete(temp, recursive: true);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  (couldn't clean {temp}: {ex.Message})");
            }
        }
        Console.WriteLine(_failures == 0 ? "integrity-worlds: all passed" : $"integrity-worlds: {_failures} FAILED");
        return _failures;
    }

    private static void Section(string name, Action body)
    {
        Console.WriteLine(name + ":");
        try
        {
            body();
        }
        catch (Exception ex)
        {
            Check(false, $"threw {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static void Check(bool ok, string what)
    {
        Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {what}");
        if (!ok) _failures++;
    }

    private static bool Throws(Action action)
    {
        try
        {
            action();
            return false;
        }
        catch
        {
            return true;
        }
    }

    private static string Folder(string temp, string name)
    {
        var dir = Path.Combine(temp, name);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static bool NoLeftovers(string dir) =>
        !Directory.EnumerateFileSystemEntries(dir, "*", SearchOption.AllDirectories)
            .Any(p => p.Contains(".modal-saving") || p.EndsWith(".tmp") || p.EndsWith(".partial") || Path.GetFileName(p).StartsWith(".modal-re"));

    // ------------------------------------------------------------ atomic writes

    private static void Atomic(string temp)
    {
        var dir = Folder(temp, "atomic");
        var path = Path.Combine(dir, "level.dat");
        File.WriteAllBytes(path, new byte[] { 1, 2, 3 });
        Check(Throws(() => AtomicFile.Write(path, s => { s.Write(new byte[] { 9, 9 }); throw new IOException("disk full"); })),
            "a write that fails halfway throws");
        Check(File.ReadAllBytes(path).SequenceEqual(new byte[] { 1, 2, 3 }), "and the file is as it was");
        AtomicFile.WriteAllBytes(path, new byte[] { 4 });
        Check(File.ReadAllBytes(path).SequenceEqual(new byte[] { 4 }), "a write that finishes replaces it");
        Check(NoLeftovers(dir), "no temporary files left");
    }

    // ------------------------------------------------------------ text files

    private static void TextFiles(string temp)
    {
        var dir = Folder(temp, "text");
        var latin = Path.Combine(dir, "server.properties");
        var bytes = Encoding.Latin1.GetBytes("#Réglages\r\nmotd=Café crème\r\n");
        File.WriteAllBytes(latin, bytes);
        var file = TextFile.Read(dir, latin);
        Check(file.Text.Contains("Café crème"), "a Latin-1 file reads with its accents");
        file.Write(file.Text);
        Check(File.ReadAllBytes(latin).SequenceEqual(bytes), "and saves back byte for byte");
        TextFile.Read(dir, latin).Write(file.Text + "€\r\n");
        Check(TextFile.Read(dir, latin).Text.Contains("Café crème") && TextFile.Read(dir, latin).Text.Contains('€'),
            "a letter Latin-1 can't hold turns it into UTF-8 without losing the others");

        var utf = Path.Combine(dir, "options.txt");
        var utfBytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes("lastServer:mc.example.net\nlang:fr_fr\n§x\n")).ToArray();
        File.WriteAllBytes(utf, utfBytes);
        var u = TextFile.Read(dir, utf);
        u.Write(u.Text);
        Check(File.ReadAllBytes(utf).SequenceEqual(utfBytes), "a UTF-8 file with a BOM saves back byte for byte");
        Check(NoLeftovers(dir), "no temporary files left");
    }

    // ------------------------------------------------------------ server.properties

    private static void Properties(string temp)
    {
        var dir = Folder(temp, "properties");
        var path = Path.Combine(dir, "server.properties");

        // An older server's file, or one saved from Notepad as "ANSI": Latin-1, with Java's escapes.
        var original = "#Minecraft server properties\n#Mon Oct 13 18:04:11 CEST 2026\nmotd=Caf\u00e9 \\u00A7aOuvert\nlevel-name=monde\ncustom-plugin-key=gardé\n";
        File.WriteAllBytes(path, Encoding.Latin1.GetBytes(original));
        var props = ServerProperties.Read(path);
        Check(props.Get("motd") == "Café §aOuvert", $"Latin-1 and \\u escapes read as the server reads them ({props.Get("motd")})");
        props.Set("difficulty", "hard");
        props.Save(path);
        var after = File.ReadAllBytes(path);
        var replacement = new byte[] { 0xEF, 0xBF, 0xBD };
        Check(after.AsSpan().IndexOf(replacement) < 0 && Encoding.Latin1.GetString(after).Contains("motd=Café \\u00A7aOuvert\n"),
            "saving another setting leaves the accented motd as it was");
        Check(Encoding.Latin1.GetString(after) == original + "difficulty=hard\n", "comments, order, unknown keys and line ends are kept");

        // Values with Java's special characters come back exactly as set.
        var values = new[] { "§6Gold & §lbold", "a=b:c\\d", " leading space", "#not a comment", "tab\there", "emoji 😀", "C:\\Server\\world" };
        foreach (var value in values)
        {
            var p = ServerProperties.Read(path);
            p.Set("motd", value);
            p.Save(path);
            Check(ServerProperties.Read(path).Get("motd") == value, $"\"{value}\" saved and read back the same");
        }
        Check(Encoding.Latin1.GetString(File.ReadAllBytes(path)).Contains("custom-plugin-key=gardé"), "an untouched non-ASCII line is never rewritten");

        // A UTF-8 file without a final line end stays so.
        var utf = "motd=§aHi\r\nlevel-name=world";
        File.WriteAllText(path, utf, new UTF8Encoding(false));
        var q = ServerProperties.Read(path);
        q.Set("level-name", "world2");
        q.Save(path);
        Check(File.ReadAllText(path) == "motd=§aHi\r\nlevel-name=world2", "a UTF-8 file keeps its § and its CRLF line ends");

        // A running server (Java) holds it open without letting it be replaced, for a moment.
        var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var release = Task.Run(async () =>
        {
            await Task.Delay(300);
            held.Dispose();
        });
        var r = ServerProperties.Read(path);
        r.Set("pvp", "false");
        r.Save(path);
        release.Wait();
        Check(ServerProperties.Read(path).Get("pvp") == "false" && ServerProperties.Read(path).Get("motd") == "§aHi",
            "saving while the server holds the file waits for it instead of failing");
        Check(NoLeftovers(dir), "no temporary files left");
    }

    // ------------------------------------------------------------ servers.dat

    private static NbtCompound ServerList()
    {
        var unknown = new NbtCompound
        {
            new("longs", new long[] { long.MinValue, 0, long.MaxValue }),
            new("ints", new[] { 1, -1 }),
            new("bytes", new byte[] { 0, 255 }),
            new("f", 1.5f),
            new("d", double.Epsilon),
            new("s", (short)-2),
            new("nested", new NbtList(9) { new NbtList(8) { "a", "b" }, new NbtList(0) }),
        };
        var first = new NbtCompound
        {
            new("name", "Emoji 😀 and NUL \0 here"),
            new("ip", "first.example.net"),
            new("hidden", (byte)0),
            new("acceptTextures", (byte)1),
            new("preventsChatReports", (byte)1),
            new("icon", new string('A', 60000)),
            new("modded", unknown),
        };
        var second = new NbtCompound { new("ip", "second.example.net"), new("name", "Ünïcödé") };
        return new NbtCompound { new("servers", new NbtList(10) { first, second }), new("someModsData", (byte)7) };
    }

    private static byte[] Bytes(NbtCompound root)
    {
        using var ms = new MemoryStream();
        Nbt.Write(ms, root);
        return ms.ToArray();
    }

    private static void ServersDat(string temp)
    {
        var instance = new Instance(Folder(temp, "instance"), new InstanceConfig());
        Directory.CreateDirectory(instance.GameDirectory);
        var path = ServerDirectory.ServersFile(instance);
        var original = Bytes(ServerList());
        File.WriteAllBytes(path, original);

        using (var ms = new MemoryStream(original))
            Check(Bytes(Nbt.Read(ms)).SequenceEqual(original), "reading and writing servers.dat changes no byte");

        Check(ServerDirectory.Add(instance, "Added", "added.example.net"), "a server is added");
        NbtCompound root;
        using (var stream = File.OpenRead(path)) root = Nbt.Read(stream);
        var list = (NbtList)root["servers"]!;
        Check(list.Count == 3 && ((NbtCompound)list[0]).GetString("ip") == "added.example.net", "at the top of the list");
        list.RemoveAt(0);
        Check(Bytes(root).SequenceEqual(original), "everything else (unknown tags, emoji, long icon, mods' data) kept exactly");
        Check(!ServerDirectory.Add(instance, "Again", "ADDED.example.net"), "the same address isn't added twice");

        // A list the game is halfway through writing, or one cut short, is never replaced by a new one.
        var cut = original[..(original.Length / 2)];
        File.WriteAllBytes(path, cut);
        Check(Throws(() => ServerDirectory.Add(instance, "X", "x.example.net")), "an unreadable servers.dat makes Add fail");
        Check(File.ReadAllBytes(path).SequenceEqual(cut), "and leaves the file as it was");
        Check(NoLeftovers(instance.GameDirectory), "no temporary files left");
    }

    // ------------------------------------------------------------ level.dat

    private static void LevelDat(string temp)
    {
        var instance = new Instance(Folder(temp, "worlds"), new InstanceConfig());
        var world = Path.Combine(instance.SavesDirectory, "My World");
        Directory.CreateDirectory(world);
        var data = new NbtCompound
        {
            new("LevelName", "Mon monde 😀"),
            new("LastPlayed", 1760000000000L),
            new("GameType", 1),
            new("DayTime", 48000L),
            new("Version", new NbtCompound { new("Name", "1.21.4") }),
            new("UnknownModData", new long[] { 1, 2, 3 }),
        };
        var level = Path.Combine(world, "level.dat");
        using (var file = File.Create(level))
        using (var gzip = new GZipStream(file, CompressionLevel.Optimal))
            Nbt.Write(gzip, new NbtCompound { new("Data", data) });
        var before = File.ReadAllBytes(level);
        var stamp = File.GetLastWriteTimeUtc(level);
        var worlds = WorldReader.List(instance);
        Check(worlds.Count == 1 && worlds[0].Name == "Mon monde 😀" && worlds[0].Mode == WorldGameMode.Creative && worlds[0].Day == 3,
            "the world is read from level.dat");
        Check(File.ReadAllBytes(level).SequenceEqual(before) && File.GetLastWriteTimeUtc(level) == stamp, "and level.dat isn't touched");

        // Read while the game holds it open (it writes level.dat while playing).
        using (new FileStream(level, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            Check(WorldReader.Read(world)?.Name == "Mon monde 😀", "a world open in the game still reads");
    }

    // ------------------------------------------------------------ player lists

    private static void PlayerLists(string temp)
    {
        var server = new ManagedServer(Folder(temp, "players"), new ServerConfig { Name = "Players" });
        var ops = Path.Combine(server.Directory, "ops.json");
        File.WriteAllText(ops, """
            [
              { "uuid": "11111111-1111-1111-1111-111111111111", "name": "Alice", "level": 4, "bypassesPlayerLimit": false },
              { "uuid": "22222222-2222-2222-2222-222222222222", "name": "Bob", "level": 2, "bypassesPlayerLimit": true, "customField": "kept" }
            ]
            """);
        ServerData.RemoveFromList(server, PlayerList.Operators, "alice");
        var text = File.ReadAllText(ops);
        Check(!text.Contains("Alice") && text.Contains("Bob") && text.Contains("customField") && text.Contains("\"level\": 2"),
            "removing an operator keeps the others and their extra fields");

        File.WriteAllText(ops, "[ { \"name\": \"Broken\"");
        Check(Throws(() => ServerData.RemoveFromList(server, PlayerList.Operators, "Broken")), "a damaged list isn't rewritten");
        Check(File.ReadAllText(ops) == "[ { \"name\": \"Broken\"", "and stays as it was");
        Check(NoLeftovers(server.Directory), "no temporary files left");
    }

    // ------------------------------------------------------------ backups

    private static ManagedServer ServerWithWorld(string temp, string name)
    {
        var server = new ManagedServer(Folder(temp, name), new ServerConfig { Name = name });
        foreach (var w in new[] { "world", "world_nether" })
        {
            Directory.CreateDirectory(Path.Combine(server.Directory, w, "region"));
            File.WriteAllText(Path.Combine(server.Directory, w, "level.dat"), w + " backup");
            File.WriteAllText(Path.Combine(server.Directory, w, "region", "r.0.0.mca"), w + " region backup");
        }
        return server;
    }

    // The worlds only (not the backups folder).
    private static Dictionary<string, string> Snapshot(string dir) => Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
        .Where(f => !Path.GetRelativePath(dir, f).StartsWith("backups", StringComparison.OrdinalIgnoreCase))
        .ToDictionary(f => Path.GetRelativePath(dir, f), File.ReadAllText);

    private static bool Same(Dictionary<string, string> a, Dictionary<string, string> b) =>
        a.Count == b.Count && a.All(p => b.TryGetValue(p.Key, out var v) && v == p.Value);

    private static void Backups(string temp)
    {
        // A backup that can't be finished (a file another program won't share) leaves nothing that looks like a backup.
        var server = ServerWithWorld(temp, "backup-fails");
        using (new FileStream(Path.Combine(server.Directory, "world", "region", "r.0.0.mca"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Check(Throws(() => ServerData.CreateBackup(server)), "a backup that can't read a world file fails");
        Check(ServerData.Backups(server).Count == 0, "and no half-made backup is listed");
        Check(NoLeftovers(server.Directory), "nor left in the backups folder");

        server = ServerWithWorld(temp, "backup-restore");
        var backup = ServerData.CreateBackup(server);
        var backedUp = Snapshot(Path.Combine(server.Directory, "world"));

        // Played on since the backup.
        File.WriteAllText(Path.Combine(server.Directory, "world", "level.dat"), "world now");
        File.WriteAllText(Path.Combine(server.Directory, "world", "region", "r.1.0.mca"), "built since");
        var now = Snapshot(server.Directory);

        // A damaged backup: the second file's header in the zip is broken.
        var damaged = Path.Combine(server.BackupsDirectory, "damaged.zip");
        var zip = File.ReadAllBytes(backup.Path);
        var headers = Enumerable.Range(0, zip.Length - 4).Where(i => zip[i] == 'P' && zip[i + 1] == 'K' && zip[i + 2] == 3 && zip[i + 3] == 4).ToList();
        zip[headers[^1]] = (byte)'X';
        File.WriteAllBytes(damaged, zip);
        var damagedBackup = ServerData.Backups(server).First(b => b.Path == damaged);
        Check(Throws(() => ServerData.RestoreBackup(server, damagedBackup)), "restoring a damaged backup fails");
        Check(Same(Snapshot(server.Directory), now), "and the current worlds are all still there, unchanged");
        Check(NoLeftovers(server.Directory), "with nothing left over");

        // A world file open in another program: the swap can't happen, so nothing changes.
        using (new FileStream(Path.Combine(server.Directory, "world_nether", "region", "r.0.0.mca"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Check(Throws(() => ServerData.RestoreBackup(server, backup)), "restoring while a world file is held open fails");
        Check(Same(Snapshot(server.Directory), now), "and the current worlds are all still there, unchanged");
        Check(NoLeftovers(server.Directory), "with nothing left over");

        ServerData.RestoreBackup(server, backup);
        Check(Same(Snapshot(Path.Combine(server.Directory, "world")), backedUp), "a good backup restores the world as it was");
        Check(!File.Exists(Path.Combine(server.Directory, "world", "region", "r.1.0.mca")), "without what was built since");
        Check(File.Exists(backup.Path) && File.Exists(damaged), "the backups themselves are kept");
        Check(NoLeftovers(server.Directory), "with nothing left over");

        // A zip whose "world" is the backups folder itself would delete every backup.
        var evil = Path.Combine(server.BackupsDirectory, "evil.zip");
        using (var z = ZipFile.Open(evil, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(z.CreateEntry("backups/level.dat").Open())) w.Write("x");
        }
        var evilBackup = ServerData.Backups(server).First(b => b.Path == evil);
        Check(Throws(() => ServerData.RestoreBackup(server, evilBackup)), "a backup that would replace the backups folder is refused");
        Check(File.Exists(backup.Path) && File.Exists(damaged), "and every backup is still there");
    }

    // ------------------------------------------------------------ delete

    private static void ServerDelete(string temp)
    {
        var paths = new ModalPaths(Folder(temp, "home"));
        paths.EnsureCreated();
        var manager = new ServerManager(paths);
        var server = manager.Create("Linked Server", ServerSoftware.Paper, "1.21.4", 2048);
        var outside = Folder(temp, "outside-world");
        File.WriteAllText(Path.Combine(outside, "level.dat"), "not the server's");
        var link = Path.Combine(server.Directory, "world");
        var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{outside}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        if (!OperatingSystem.IsWindows()) Directory.CreateSymbolicLink(link, outside);
        else Process.Start(psi)!.WaitForExit();
        Check(Directory.Exists(link), "a world linked in from elsewhere");
        manager.Delete(server);
        Check(!Directory.Exists(server.Directory), "deleting the server removes its folder");
        Check(File.Exists(Path.Combine(outside, "level.dat")), "but not the linked world's files");
        Check(manager.LoadAll().Count == 0, "and it's gone from the list");
    }

    // ------------------------------------------------------------ banners

    private static void Banners(string temp)
    {
        var paths = new ModalPaths(Folder(temp, "banners-home"));
        paths.EnsureCreated();
        var index = Path.Combine(paths.Root, "banners", "worlds.json");
        Directory.CreateDirectory(Path.GetDirectoryName(index)!);
        File.WriteAllText(index, "{ \"inst/World\": { \"Image\": \"a.png\" ");
        var store = new WorldBannerStore(paths);
        var image = store.NewImagePath("inst", "Other");
        File.WriteAllBytes(image, new byte[] { 1 });
        store.Set("inst", "Other", image, null, 0, 0, 1, 1);
        Check(Directory.GetFiles(Path.GetDirectoryName(index)!, "worlds.json.damaged-*").Any(f => File.ReadAllText(f).Contains("inst/World")),
            "a damaged banner list is kept aside before a new one is written");
        Check(new WorldBannerStore(paths).Get("inst", "Other") is not null, "the new banner is saved");
    }
}
