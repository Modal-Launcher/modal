using System.Net;
using System.Net.Sockets;
using System.Text;
using Modal.Core;
using Modal.Core.Auth;
using Modal.Core.Files;
using Modal.Core.Instances;
using Modal.Core.Loaders;
using Modal.Core.Recommendations;
using Modal.Core.Servers;
using Modal.Core.Settings;
using Modal.Core.Skins;
using Modal.Core.Util;
using Modal.Core.Worlds;

namespace Modal.Smoke;

/// <summary>
/// What Modal keeps for the player survives the awkward moments: a file another program holds as Modal starts, sync
/// turned on or moved while a game runs, a switch of versions cut short and played on, a snapshot that can't go back,
/// and config files edited one value at a time. All in a temporary folder.
/// </summary>
internal static class AuditDataSmoke
{
    private static int _failures;

    public static int Run()
    {
        _failures = 0;
        var temp = Path.Combine(Path.GetTempPath(), "modal-audit-data-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(temp);
        try
        {
            Section("Files held open as Modal starts", () => HeldStores(temp));
            Section("Sync turned on, off and moved", () => SyncRecords(temp));
            Section("The source of synced things deleted", () => SyncHandOver(temp));
            Section("Version switches cut short", () => Switches(temp));
            Section("A snapshot that can't go back", () => Snapshots(temp));
            Section("An update cut short, then something else", () => UpdateCutShort(temp));
            Section("Deleted instances", () => Deleted(temp));
            Section("Folders copied in", () => Copies(temp));
            Section("JSON configs", JsonConfigs);
            Section("YAML configs", YamlConfigs);
            Section("Lists of every shape", AnyList);
            Section("Pinging a server at addresses already checked", () => PingChecked().GetAwaiter().GetResult());
        }
        finally
        {
            try
            {
                InstanceSync.RemoveLinks(temp);
                Directory.Delete(temp, recursive: true);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  (couldn't clean {temp}: {ex.Message})");
            }
        }
        Console.WriteLine(_failures == 0 ? "audit-data: all checks passed" : $"audit-data: {_failures} FAILED");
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

    private static void Same(string got, string wanted, string what)
    {
        Check(got == wanted, what);
        if (got != wanted) Console.WriteLine("       got:    " + Shown(got) + "\n       wanted: " + Shown(wanted));
    }

    private static string Shown(string text) => text.Replace("\r", "\\r").Replace("\n", "\\n");

    private static ModalPaths Home(string temp, string name)
    {
        var paths = new ModalPaths(Path.Combine(temp, name));
        paths.EnsureCreated();
        return paths;
    }

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    /// <summary>Written by the game, some seconds from now (so it's newer than any copy made meanwhile).</summary>
    private static void Play(string path, string text, int seconds)
    {
        Write(path, text);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(seconds));
    }

    private static string? Read(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

    private static FileStream Hold(string path, FileShare share = FileShare.None) => new(path, FileMode.Open, FileAccess.Read, share);

    private static bool Throws(Action action)
    {
        try
        {
            action();
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>Whether <paramref name="text"/> is still somewhere: in the file, or in a copy beside it.</summary>
    private static bool Kept(string path, string text) =>
        Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + "*").Any(f => File.ReadAllText(f) == text);

    // ------------------------------------------------------------ stores

    private static void HeldStores(string temp)
    {
        var paths = Home(temp, "held");

        void Held(string file, string text, string what, Action whileHeld, Action afterwards, bool copy = false)
        {
            Write(file, text);
            using (Hold(file)) whileHeld();
            afterwards();
            Check(File.ReadAllText(file) != text, $"{what}: a change afterwards is saved");
            if (copy) Check(Kept(file, text), $"{what}: what was in the file Modal couldn't read is kept beside it");
        }

        SettingsStore? settings = null;
        Held(paths.SettingsFile, "{ \"memoryMb\": 7777, \"clientId\": \"mine\" }", "settings.json",
            () => settings = new SettingsStore(paths), () => { settings!.Current.ShowSnapshots = true; settings.Save(); });
        var reread = new SettingsStore(paths).Current;
        Check(reread.MemoryMb == 7777 && reread.ClientId == "mine" && reread.ShowSnapshots && settings!.Current.MemoryMb == 7777, "settings.json: its settings are back once it can be read, with what was changed since");

        CustomThemeStore? themes = null;
        Held(Path.Combine(paths.Root, "themes.json"), "[ { \"id\": \"a\", \"name\": \"My theme\" } ]", "themes.json",
            () => themes = new CustomThemeStore(paths), () => themes!.Save(new CustomTheme()));
        Check(new CustomThemeStore(paths).Themes.Count == 2, "themes.json: the theme in it and the new one are both there");

        WearRuleStore? rules = null;
        Held(Path.Combine(paths.Root, "wear-rules.json"), "[ { \"id\": \"r\", \"itemName\": \"Mine\" } ]", "wear-rules.json",
            () => rules = new WearRuleStore(paths), () => rules!.Save(new WearRule()));
        Check(new WearRuleStore(paths).Rules.Count == 2, "wear-rules.json: the rule in it and the new one are both there");

        SkinLibrary? skins = null;
        var skin = new byte[32];
        new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G' }.CopyTo(skin, 0);
        skin[19] = skin[23] = 64;
        var id = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(Path.Combine(paths.Root, "skins"));
        File.WriteAllBytes(Path.Combine(paths.Root, "skins", id + ".png"), skin);
        Held(Path.Combine(paths.Root, "skins", "skins.json"), $"[ {{ \"id\": \"{id}\", \"name\": \"Knight\", \"model\": \"Slim\" }} ]", "skins.json",
            () => skins = new SkinLibrary(paths), () => skins!.Add(skin, "New", SkinModel.Classic));
        Check(new SkinLibrary(paths).Entries is { Count: 2 } all && all.Any(s => s.Name == "Knight" && s.Model == SkinModel.Slim), "skins.json: the skin keeps its name and model");

        WorldBannerStore? banners = null;
        var picture = Path.Combine(temp, "held", "banners", "x.png");
        Held(Path.Combine(paths.Root, "banners", "worlds.json"), "{ \"a/World\": { \"image\": \"w.png\" } }", "banners/worlds.json",
            () => (banners = new WorldBannerStore(paths)).Get("a", "World"),
            () => { Write(picture, "png"); banners!.Set("b", "Other", picture, null, 0, 0, 1, 1); });
        Check(new WorldBannerStore(paths).Get("a", "World") is not null && new WorldBannerStore(paths).Get("b", "Other") is not null, "banners/worlds.json: the banner in it and the new one are both there");

        ScreenshotCategories? shots = null;
        Held(Path.Combine(paths.Root, "screenshots.json"), "{ \"categories\": [ { \"id\": \"c\", \"name\": \"Castles\", \"shots\": [ \"a/1.png\" ] } ] }", "screenshots.json",
            () => _ = (shots = new ScreenshotCategories(paths)).All.Count, () => shots!.Remember(new ScreenshotsSeen { Size = 3 }));
        Check(new ScreenshotCategories(paths) is { Seen.Size: 3 } filed && filed.Of("a/1.png")?.Name == "Castles", "screenshots.json: the categories are there, with what the page remembered");

        TasteProfile? taste = null;
        var tasteFile = Path.Combine(paths.Root, "taste.json");
        Held(tasteFile, "{ \"dismissed\": { \"abc\": \"2026-01-01T00:00:00+00:00\" } }", "the taste profile",
            () => taste = TasteProfile.Load(tasteFile), () => taste!.Save(tasteFile), copy: true);

        var server = new ManagedServer(Path.Combine(paths.Root, "servers", "S"), new ServerConfig { Name = "S" });
        var plugins = Path.Combine(server.Directory, ServerPlugins.IndexFileName);
        Held(plugins, "{ \"a.jar\": { \"projectId\": \"p\" } }", "a server's plugin list",
            () => ServerPlugins.LoadIndex(server), () => ModalJson.WriteFile(plugins, new Dictionary<string, ServerPluginRecord>()), copy: true);

        // Held for a moment only (an antivirus looking at it): read as if nothing happened
        var brief = Home(temp, "brief");
        Write(brief.SettingsFile, "{ \"memoryMb\": 7777 }");
        var hold = Hold(brief.SettingsFile);
        var release = Task.Run(() => { Thread.Sleep(250); hold.Dispose(); });
        var read = new SettingsStore(brief);
        release.Wait();
        read.Save();
        Check(read.Current.MemoryMb == 7777 && Directory.GetFiles(brief.Root, "settings.json*").Length == 1, "held for a moment, it's read, and no copy is made");
    }

    // ------------------------------------------------------------ sync

    private static readonly Dictionary<SyncItem, SyncTarget> Nothing = new();

    private static Dictionary<SyncItem, SyncTarget> From(Instance source, params SyncItem[] items) => items.ToDictionary(i => i, _ => new SyncTarget(source, null));

    private static bool KeptBySync(Instance instance, string file, string text) =>
        Directory.GetFiles(instance.GameDirectory, file + ".before-sync*").Any(f => File.ReadAllText(f) == text);

    private static void SyncRecords(string temp)
    {
        var paths = Home(temp, "sync");
        var manager = new InstanceManager(paths);
        var roots = new[] { paths.Instances };
        const string file = "servers.dat";
        Instance New(string name, string? servers)
        {
            var made = manager.Create(name, "1.21.1", LoaderType.Vanilla, null);
            if (servers is not null) Write(Path.Combine(made.GameDirectory, file), servers);
            return made;
        }
        string? In(Instance i) => Read(Path.Combine(i.GameDirectory, file));

        // Turned on while the instance plays: its own list was never the source's
        var a = New("Main", "main's servers");
        var b = New("Playing", "playing's own servers");
        InstanceSync.Prepare(b, Nothing, roots);
        Play(Path.Combine(b.GameDirectory, file), "playing's own servers, played", 5);
        InstanceSync.Collect(b, From(a, SyncItem.Servers));
        Check(In(a) == "main's servers", "sync turned on while a game runs: closing it leaves the source's file alone");
        InstanceSync.Prepare(b, From(a, SyncItem.Servers), roots);
        Check(In(a) == "main's servers" && In(b) == "main's servers" && KeptBySync(b, file, "playing's own servers, played"),
            "its next start brings the source's in, and keeps its own beside it");

        // Off for a while, then on again
        InstanceSync.Prepare(b, Nothing, roots);
        Play(Path.Combine(b.GameDirectory, file), "made while off", 20);
        InstanceSync.Prepare(b, From(a, SyncItem.Servers), roots);
        Check(In(a) == "main's servers", "sync off, played, on again: the source's file isn't replaced by the other's");
        Check(KeptBySync(b, file, "made while off") && KeptBySync(b, file, "playing's own servers, played"), "and both of its own lists are kept beside it");

        // Another source
        var c = New("New source", "new source's servers");
        Play(Path.Combine(b.GameDirectory, file), "changed under main", 40);
        InstanceSync.Collect(b, From(c, SyncItem.Servers));
        Check(In(c) == "new source's servers", "the source changed while a game runs: closing it leaves the new source's file alone");
        InstanceSync.Prepare(b, From(c, SyncItem.Servers), roots);
        Check(In(c) == "new source's servers" && In(b) == "new source's servers" && KeptBySync(b, file, "changed under main"), "and its next start follows the new source, keeping its own");

        // What sync is for still works
        Play(Path.Combine(b.GameDirectory, file), "changed while synced", 60);
        InstanceSync.Collect(b, From(c, SyncItem.Servers));
        Check(In(c) == "changed while synced", "a change made while synced still goes to the source");
        Play(Path.Combine(b.GameDirectory, file), "Modal was closed", 80);
        InstanceSync.Prepare(b, From(c, SyncItem.Servers), roots);
        Check(In(c) == "Modal was closed", "also when Modal was closed as the game was");

        var d = New("Empty source", null);
        var e = New("Empty", null);
        InstanceSync.Prepare(e, From(d, SyncItem.Servers), roots);
        Play(Path.Combine(e.GameDirectory, file), "the first servers", 5);
        InstanceSync.Collect(e, From(d, SyncItem.Servers));
        Check(In(d) == "the first servers", "a file the game makes first goes to a source that has none");

        // A record an earlier Modal wrote (it didn't say which source)
        var f = New("Older", "older");
        Write(Path.Combine(f.Directory, "sync.json"), $"{{ \"{file}\": {File.GetLastWriteTimeUtc(Path.Combine(f.GameDirectory, file)).Ticks} }}");
        Play(Path.Combine(f.GameDirectory, file), "older, played", 100);
        InstanceSync.Prepare(f, From(a, SyncItem.Servers), roots);
        Check(In(a) == "older, played", "an earlier Modal's record still counts");
        Check(ModalJson.Deserialize<Dictionary<string, long>>(File.ReadAllText(Path.Combine(f.Directory, "sync.json"))) is not null, "and an earlier Modal can read what this one writes");
    }

    private static void SyncHandOver(string temp)
    {
        var paths = Home(temp, "handover");
        var manager = new InstanceManager(paths);
        var roots = new[] { paths.Instances };
        var source = manager.Create("Source", "1.21.1", LoaderType.Vanilla, null);
        var heir = manager.Create("Heir", "1.21.1", LoaderType.Vanilla, null);
        var world = Path.Combine(source.GameDirectory, "saves", "World", "level.dat");
        Write(world, "world");
        InstanceSync.Prepare(heir, From(source, SyncItem.Worlds), roots);
        var heirSaves = Path.Combine(heir.GameDirectory, "saves");
        using (Hold(world, FileShare.ReadWrite))
            Check(Throws(() => InstanceSync.HandOver(source, heir, new[] { SyncItem.Worlds })), "handing over worlds a game has open fails");
        Check(File.Exists(world) && InstanceSync.IsLink(heirSaves) && File.Exists(Path.Combine(heirSaves, "World", "level.dat")),
            "and the game playing in them still has its saves folder");
        InstanceSync.HandOver(source, heir, new[] { SyncItem.Worlds });
        Check(!InstanceSync.IsLink(heirSaves) && File.Exists(Path.Combine(heirSaves, "World", "level.dat")), "once closed, they're handed over");

        // The heir never synced: its own files are its own
        Write(Path.Combine(source.GameDirectory, "options.txt"), "source's options");
        Write(Path.Combine(heir.GameDirectory, "options.txt"), "heir's own options");
        InstanceSync.HandOver(source, heir, new[] { SyncItem.GameSettings });
        Check(Read(Path.Combine(heir.GameDirectory, "options.txt")) == "source's options" && KeptBySync(heir, "options.txt", "heir's own options"),
            "files handed over keep the heir's own beside them");

        // Many worlds at once: every one of them ends up in the shared folder
        var many = manager.Create("Many", "1.21.1", LoaderType.Vanilla, null);
        for (var i = 0; i < 1500; i++) Directory.CreateDirectory(Path.Combine(many.GameDirectory, "saves", $"A world with quite a long name, number {i}"));
        InstanceSync.Prepare(many, From(heir, SyncItem.Worlds), roots);
        Check(Directory.GetDirectories(heirSaves).Length == 1501, $"1500 worlds moved into the shared folder ({Directory.GetDirectories(heirSaves).Length - 1})");
    }

    // ------------------------------------------------------------ versions

    private static void Journal(Instance instance, string kept, params (string From, string To)[] moves) =>
        ModalJson.WriteFile(Path.Combine(instance.Directory, "version-switch.json"),
            new Dictionary<string, object> { ["kept"] = kept, ["moves"] = moves.Select(m => new[] { m.From, m.To }).ToList() });

    private static void Switches(string temp)
    {
        var paths = Home(temp, "switch");
        var manager = new InstanceManager(paths);
        var place = Path.Combine("versions", "mc-1.21.1", "minecraft");
        Instance New(string name)
        {
            var made = manager.Create(name, "1.21.1", LoaderType.Vanilla, null);
            var other = InstanceVersions.Prepare(made, "mc-1.20.1", "1.20.1", LoaderType.Vanilla, null, null);
            Write(Path.Combine(other.GameDirectory, "options.txt"), "other version");
            InstanceVersions.Add(made, other, "mc-1.20.1", "1.20.1");
            manager.Save(made);
            return made;
        }
        bool HasWorld(Instance i, string world) => File.Exists(Path.Combine(i.GameDirectory, "saves", world, "level.dat"));

        // A switch stopped half way, one of its files still open in another program: another switch waits for it
        var a = New("Pending");
        var moved = Path.Combine(a.Directory, place, "saves", "World", "level.dat");
        Write(moved, "world");
        Journal(a, "mc-1.21.1", (Path.Combine("minecraft", "saves"), Path.Combine(place, "saves")));
        using (Hold(moved, FileShare.ReadWrite))
            Check(Throws(() => InstanceVersions.Switch(a, "mc-1.20.1", "1.21.1", manager.Save)), "no other switch while an earlier one can't be undone yet");
        Check(a.Config.GameVersion == "1.21.1", "the instance stays on the version it's on");
        InstanceVersions.Repair(a);
        Check(HasWorld(a, "World"), "once the file is closed, the worlds come back");

        // Played meanwhile: the game made a new saves folder where the moved one goes back to
        var b = New("Played on");
        Write(Path.Combine(b.Directory, place, "saves", "World", "level.dat"), "world");
        Write(Path.Combine(b.Directory, place, "saves", "Both", "level.dat"), "the first Both");
        Write(Path.Combine(b.Directory, place, "saves", "Both", "region", "r.9.9.mca"), "chunks of the first Both");
        Write(Path.Combine(b.GameDirectory, "saves", "Newer", "level.dat"), "newer");
        Write(Path.Combine(b.GameDirectory, "saves", "Both", "level.dat"), "the newer Both");
        Journal(b, "mc-1.21.1", (Path.Combine("minecraft", "saves"), Path.Combine(place, "saves")));
        InstanceVersions.Repair(b);
        Check(HasWorld(b, "World") && HasWorld(b, "Newer"), "worlds moved by a switch cut short come back beside those made since");
        Check(Read(Path.Combine(b.GameDirectory, "saves", "Both", "level.dat")) == "the newer Both"
              && Directory.GetFiles(b.Directory, "level.dat", SearchOption.AllDirectories).Any(f => File.ReadAllText(f) == "the first Both"),
            "a world both have is never replaced, and the other one stays on the disk");
        Check(!File.Exists(Path.Combine(b.GameDirectory, "saves", "Both", "region", "r.9.9.mca")), "and the two are never mixed into one");

        // The other version's worlds can't go back yet: this one's wait for them, and end up apart
        var both = New("Both ways");
        var theirs = Path.Combine("versions", "mc-1.20.1", "minecraft", "saves");
        var open = Path.Combine(both.GameDirectory, "saves", "Theirs", "level.dat");
        Write(open, "theirs");
        Write(Path.Combine(both.Directory, place, "saves", "Ours", "level.dat"), "ours");
        Journal(both, "mc-1.21.1", (Path.Combine("minecraft", "saves"), Path.Combine(place, "saves")), (theirs, Path.Combine("minecraft", "saves")));
        using (Hold(open, FileShare.ReadWrite)) InstanceVersions.Repair(both);
        InstanceVersions.Repair(both);
        Check(HasWorld(both, "Ours") && !HasWorld(both, "Theirs") && File.Exists(Path.Combine(both.Directory, theirs, "Theirs", "level.dat")),
            "two versions' worlds half way through a switch each go back to their own version");

        // Cut short between writing a move down and making it, then played on
        var last = New("Last move");
        Write(Path.Combine(last.Directory, place, "saves", "Ours", "level.dat"), "ours");
        Write(Path.Combine(last.Directory, theirs, "Theirs", "level.dat"), "theirs");
        Write(Path.Combine(last.GameDirectory, "saves", "Newer", "level.dat"), "newer");
        Journal(last, "mc-1.21.1", (Path.Combine("minecraft", "saves"), Path.Combine(place, "saves")), (theirs, Path.Combine("minecraft", "saves")));
        InstanceVersions.Repair(last);
        Check(HasWorld(last, "Ours") && HasWorld(last, "Newer") && !HasWorld(last, "Theirs") && Directory.GetDirectories(Path.Combine(last.Directory, theirs)).Length == 1,
            "a move that was written down but never made takes nothing with it");

        // Started without Modal having been restarted since
        var c = New("Started");
        Write(Path.Combine(c.Directory, place, "saves", "World", "level.dat"), "world");
        Journal(c, "mc-1.21.1", (Path.Combine("minecraft", "saves"), Path.Combine(place, "saves")));
        InstanceSync.Prepare(c, Nothing, new[] { paths.Instances });
        Check(HasWorld(c, "World"), "a switch cut short is put right before the game starts");

        // The record can't be read for a moment: it isn't thrown away
        var d = New("Unreadable record");
        Write(Path.Combine(d.GameDirectory, "saves", "Newer", "level.dat"), "newer");
        Write(Path.Combine(d.Directory, place, "saves", "World", "level.dat"), "world");
        Journal(d, "mc-1.21.1", (Path.Combine("minecraft", "saves"), Path.Combine(place, "saves")));
        using (Hold(Path.Combine(d.Directory, "version-switch.json"), FileShare.Delete)) InstanceVersions.Repair(d);
        InstanceVersions.Repair(d);
        Check(HasWorld(d, "World"), "a record held open for a moment is used once it can be read");

        // A version's place with worlds nobody lists (left by a switch that failed in an earlier Modal)
        var e = New("Left over");
        Write(Path.Combine(e.Directory, "versions", "mc-1.19.4", "minecraft", "saves", "Old", "level.dat"), "old");
        var prepared = InstanceVersions.Prepare(e, "mc-1.19.4", "1.19.4", LoaderType.Vanilla, null, null);
        Check(!Directory.Exists(Path.Combine(prepared.GameDirectory, "saves"))
              && Directory.GetFiles(Path.Combine(e.Directory, "versions"), "level.dat", SearchOption.AllDirectories).Any(f => File.ReadAllText(f) == "old"),
            "setting up a version never deletes worlds found in its place");
    }

    // ------------------------------------------------------------ snapshots

    private static void Snapshots(string temp)
    {
        var paths = Home(temp, "snapshots");
        var instance = new InstanceManager(paths).Create("Snap", "1.21.1", LoaderType.Fabric, "0.16.9");
        var kept = Path.Combine(paths.Root, "kept");
        var mod = Path.Combine(instance.ModsDirectory, "then.jar");
        Write(mod, "then");
        Write(Path.Combine(instance.GameDirectory, "config", "a.txt"), "then");
        var snapshot = InstanceSnapshots.Create(instance, kept, null);
        File.Delete(mod);
        Write(Path.Combine(instance.ModsDirectory, "now.jar"), "now");

        // The config folder is held (the restore fails there), and the mods just put back are too (they can't go again)
        FileStream? second = null;
        var over = false;
        var watcher = Task.Run(() =>
        {
            while (!Volatile.Read(ref over) && second is null)
            {
                try { if (File.Exists(mod)) second = Hold(mod, FileShare.ReadWrite); } catch (IOException) { }
                Thread.Sleep(5);
            }
        });
        using (Hold(Path.Combine(instance.GameDirectory, "config", "a.txt"), FileShare.ReadWrite))
            Check(Throws(() => InstanceSnapshots.Restore(instance, InstanceSnapshots.Find(kept, snapshot.Name)!)), "a snapshot that can't be put back fails");
        Volatile.Write(ref over, true);
        watcher.Wait();
        Check(second is not null, "(the mods it had put back were held as they were to go again)");
        second?.Dispose();
        Check(Directory.GetFiles(instance.Directory, "now.jar", SearchOption.AllDirectories).Length == 1, "the mods the instance had are still on the disk");
    }

    /// <summary>A pack update that stopped after setting one mod aside and putting its new version in.</summary>
    private static void UpdateCutShort(string temp)
    {
        var paths = Home(temp, "update");
        var manager = new InstanceManager(paths);
        var kept = Path.Combine(paths.Root, "kept");
        Instance New(string name)
        {
            var made = manager.Create(name, "1.21.1", LoaderType.Fabric, "0.16.9");
            Cut(made);
            return made;
        }
        void Cut(Instance made)
        {
            Write(Path.Combine(made.ModsDirectory, "new.jar"), "new");
            Write(Path.Combine(made.Directory, ".pack-update", "old", "old.jar"), "old");
            Write(Path.Combine(made.Directory, ".pack-update", "undo.log"),
                string.Join('\t', "move", Path.Combine(".pack-update", "old", "old.jar"), Path.Combine("minecraft", "mods", "old.jar")) + "\n"
                + string.Join('\t', "placed", Path.Combine("minecraft", "mods", "new.jar")) + "\n");
        }
        string Jars(string folder) => string.Join(" ", Directory.Exists(folder) ? Directory.GetFiles(folder).Select(Path.GetFileName).Order() : []);

        var a = New("Versions");
        var other = InstanceVersions.Prepare(a, "mc-1.20.1", "1.20.1", LoaderType.Fabric, "0.16.9", null);
        Write(Path.Combine(other.ModsDirectory, "other.jar"), "other");
        InstanceVersions.Add(a, other, "mc-1.20.1", "1.20.1");
        using (Hold(Path.Combine(a.ModsDirectory, "new.jar"), FileShare.ReadWrite))
            Check(Throws(() => InstanceVersions.Switch(a, "mc-1.20.1", "1.21.1", manager.Save)) && a.Config.GameVersion == "1.21.1", "no switch of versions while it can't be put back");
        InstanceVersions.Switch(a, "mc-1.20.1", "1.21.1", manager.Save);
        Modal.Core.Mods.ModpackInstaller.RecoverInterruptedUpdate(a); // (as before every start)
        Check(Jars(a.ModsDirectory) == "other.jar", "the version switched to has its own mods only: " + Jars(a.ModsDirectory));
        Check(Jars(Path.Combine(a.Directory, "versions", "mc-1.21.1", "minecraft", "mods")) == "old.jar", "and the one it came from is as it was before the update");

        var b = New("Loaders");
        InstanceVersions.SwitchLoader(b, InstanceVersions.PrepareLoader(b, LoaderType.Quilt, "0.27.0"), manager.Save);
        Modal.Core.Mods.ModpackInstaller.RecoverInterruptedUpdate(b);
        Check(Jars(b.ModsDirectory) == "" && Directory.GetFiles(b.Directory, "old.jar", SearchOption.AllDirectories).Single().Contains("fabric"), "a loader switched to doesn't get the other loader's mods later");

        var c = New("Snapshots");
        InstanceSnapshots.Create(c, kept, null);
        Check(Jars(c.ModsDirectory) == "old.jar", "a snapshot is of the mods as they were before it, not of half of it: " + Jars(c.ModsDirectory));
        var d = manager.Create("Back", "1.21.1", LoaderType.Fabric, "0.16.9");
        Write(Path.Combine(d.ModsDirectory, "first.jar"), "first");
        var snapshot = InstanceSnapshots.Create(d, Path.Combine(paths.Root, "kept too"), null);
        File.Delete(Path.Combine(d.ModsDirectory, "first.jar"));
        Cut(d);
        InstanceSnapshots.Restore(d, InstanceSnapshots.Find(Path.Combine(paths.Root, "kept too"), snapshot.Name)!);
        Modal.Core.Mods.ModpackInstaller.RecoverInterruptedUpdate(d);
        Check(Jars(d.ModsDirectory) == "first.jar", "and after going back to one, nothing else comes in later: " + Jars(d.ModsDirectory));
    }

    private static void Deleted(string temp)
    {
        var paths = Home(temp, "deleted");
        var manager = new InstanceManager(paths);
        var instance = manager.Create("Gone", "1.21.1", LoaderType.Vanilla, null);
        manager.Delete(instance);
        manager.Save(instance); // (its playtime, its icon: something that was still going)
        Check(!Directory.Exists(instance.Directory) && manager.LoadAll().Count == 0, "saving a deleted instance doesn't bring it back empty");
    }

    // ------------------------------------------------------------ copies

    private static void Copies(string temp)
    {
        var paths = Home(temp, "copies");
        var servers = new ServerManager(paths);
        var original = Path.Combine(temp, "their server");
        Write(Path.Combine(original, "server.jar"), "jar");
        Write(Path.Combine(original, "server.properties"), "motd=hi");
        var region = Path.Combine(original, "world", "region", "r.0.0.mca");
        Write(region, "chunks");
        using (Hold(region))
            Check(Throws(() => servers.Import(original)), "a server with a file that can't be read isn't imported without it");
        Check(servers.LoadAll().Count == 0 && Read(region) == "chunks", "nothing is listed, and the original is as it was");
        var server = servers.Import(original);
        Check(Read(Path.Combine(server.Directory, "world", "region", "r.0.0.mca")) == "chunks", "once it can be, it comes in whole");
        Check(Directory.GetDirectories(Path.GetDirectoryName(server.Directory)!).Length == 1, "and no half copy is left beside it");
    }

    // ------------------------------------------------------------ configs

    private static ConfigEntry Entry(IConfigDocument doc, string path) => doc.Entries.First(e => e.Path == path);

    private static void ListEdit(string name, string text, string path, string[] items, string wanted, string what)
    {
        var doc = ConfigDocument.Parse(name, text);
        Same(doc.SetList(Entry(doc, path), items).ToText(), wanted, what);
    }

    private static void JsonConfigs()
    {
        ListEdit("a.json", "{ \"a\": [\"x\", 3, true, 0.10] }", "a", new[] { "x", "3", "true", "0.10", "y" }, "{ \"a\": [\"x\", 3, true, 0.10, \"y\"] }", "adding to a mixed list leaves the others as they are");
        ListEdit("a.json", "{ \"a\": [1, 2, 3] }", "a", new[] { "1", "3" }, "{ \"a\": [1, 3] }", "taking one out");
        ListEdit("a.json", "{ \"a\": [1, 2, 3] }", "a", new[] { "1", "2" }, "{ \"a\": [1, 2] }", "taking the last one out");
        ListEdit("a.json", "{ \"a\": [1,2] }", "a", new[] { "0", "1", "2" }, "{ \"a\": [0,1,2] }", "adding one before the first");
        ListEdit("a.json", "{ \"a\": [] }", "a", new[] { "x", "y" }, "{ \"a\": [\"x\", \"y\"] }", "adding to an empty list");
        ListEdit("a.json", "{ \"a\": [\"x\"] }", "a", Array.Empty<string>(), "{ \"a\": [] }", "emptying a list");
        ListEdit("a.json5", "{ a: [Infinity, 0x10] }", "a", new[] { "Infinity", "0x10", "5" }, "{ a: [Infinity, 0x10, 5] }", "JSON5's own numbers stay as they are");
        const string commented = "{\n  \"a\": [\n    // the first\n    \"one\", // said of one\n    /* the second */\n    \"two\" // said of two\n  ],\n  \"b\": 1\n}";
        ListEdit("a.json5", commented, "a", new[] { "one", "two", "three" },
            commented.Replace("\"two\" // said of two\n", "\"two\", // said of two\n    \"three\"\n"), "adding one keeps the comments between them");
        ListEdit("a.json5", commented, "a", new[] { "one" },
            "{\n  \"a\": [\n    // the first\n    \"one\" // said of one\n    /* the second */\n  ],\n  \"b\": 1\n}", "taking one out keeps the comments between the others");
        ListEdit("a.json5", commented, "a", new[] { "uno", "two" }, commented.Replace("\"one\"", "\"uno\""), "changing one changes that one");
        ListEdit("a.json", "{\r\n\t\"a\": [\r\n\t\t\"x\",\r\n\t\t\"y\"\r\n\t]\r\n}", "a", new[] { "x", "z", "y" }, "{\r\n\t\"a\": [\r\n\t\t\"x\",\r\n\t\t\"z\",\r\n\t\t\"y\"\r\n\t]\r\n}", "one in the middle, tabs and Windows line ends");
        var lines = ConfigDocument.Parse("a.json", "{ \"a\": [\"one\\ntwo\", \"b\"], \"c\": 1 }");
        Check(Entry(lines, "a").Type == ConfigEntryType.Raw && Entry(lines, "c").Value == "1", "text of several lines in a list isn't edited one item per line (it would come apart)");
    }

    private static void YamlConfigs()
    {
        const string list = "worlds:\n  - 1   # one\n  # about two\n  - 2\n  - name\nother: x\n";
        ListEdit("a.yml", list, "worlds", new[] { "1", "2", "name", "3" }, list.Replace("  - name\n", "  - name\n  - 3\n"), "adding to a list leaves numbers numbers and comments where they are");
        ListEdit("a.yml", list, "worlds", new[] { "1", "name" }, list.Replace("  - 2\n", ""), "taking one out");
        ListEdit("a.yml", list, "worlds", new[] { "5", "2", "name" }, list.Replace("- 1 ", "- 5 "), "changing one keeps its comment");
        ListEdit("a.yml", "a: [1, 'two', true]\n", "a", new[] { "1", "two", "true", "4" }, "a: [1, 'two', true, 4]\n", "a list on one line");
        ListEdit("a.yml", "a: [\"x, \\\"y\\\"\", b]\n", "a", new[] { "x, \"y\"", "b", "c" }, "a: [\"x, \\\"y\\\"\", b, c]\n", "a list on one line with quotes inside quotes");
        ListEdit("a.yml", "a: []\n", "a", new[] { "x" }, "a: [x]\n", "adding to an empty list");
        ListEdit("a.yml", "a:\n- x\n", "a", Array.Empty<string>(), "a: []\n", "emptying a list");
        ListEdit("a.yml", "a:\n  - \"\\u00a7aHi \"\n  - b\n", "a", new[] { "\u00a7aHi", "c" }, "a:\n  - \"\\u00a7aHi \"\n  - c\n", "one with escapes, untouched while another changes");

        void ValueEdit(string text, string path, string shown, string value, string wanted, string what)
        {
            var doc = ConfigDocument.Parse("a.yml", text);
            Same(Entry(doc, path).Value, shown, what + ": shown as it reads");
            Same(doc.SetValue(Entry(doc, path), value).ToText(), wanted, what + ": only that changes");
        }
        ValueEdit("motd: \"\\u00a7aHi\\tyou\\\\n\" # said\nb: 1\n", "motd", "\u00a7aHi\tyou\\n", "\u00a7aHey\tyou\\n", "motd: \"\\u00a7aHey\\tyou\\\\n\" # said\nb: 1\n", "text with escapes");
        ValueEdit("p: \"C:\\\\new\\\\table\"\n", "p", "C:\\new\\table", "D:\\new\\table", "p: \"D:\\\\new\\\\table\"\n", "a Windows path");
        ValueEdit("p: 'it''s'\n", "p", "it's", "it's on", "p: 'it''s on'\n", "single quotes");
        ValueEdit("p: 'a'\n", "p", "a", "a\nb", "p: \"a\\nb\"\n", "several lines in single quotes");

        const string going = "description: this text goes\n  on here\nlist:\n  - first\n    goes on\n  - b\nafter: 1\nquoted: \"one\n  two: three\"\nlast: 2\n";
        var read = ConfigDocument.Parse("a.yml", going);
        Check(Entry(read, "description").Type == ConfigEntryType.Raw && Entry(read, "list").Type == ConfigEntryType.Raw && Entry(read, "quoted").Type == ConfigEntryType.Raw,
            "text that goes on on the next line is left to the text view (only its first line would change)");
        Check(Entry(read, "after").Value == "1" && Entry(read, "last").Value == "2" && read.Entries.Count == 5, "and what follows it is still read");
    }

    /// <summary>Made-up lists in many layouts, changed in made-up ways: what's read back is what was set, and no comment is lost.</summary>
    private static void AnyList()
    {
        var random = new Random(20260729);
        string[] words = { "a", "b c", "5", "true", "0.10", "it's", "say \"hi\"", "x, y", "k: v", "#no", "C:\\dir", "\u00a7a", "null", "[z]", "-1" };
        string? json = null, yaml = null;
        for (var round = 0; round < 20000 && (json is null || yaml is null); round++)
        {
            var items = Enumerable.Range(0, random.Next(0, 6)).Select(_ => words[random.Next(words.Length)]).ToList();
            var values = items.ToList();
            for (var n = random.Next(1, 4); n > 0; n--)
            {
                var at = random.Next(values.Count + 1);
                if (random.Next(3) == 0 || at == values.Count) values.Insert(at, words[random.Next(words.Length)]);
                else if (random.Next(2) == 0) values.RemoveAt(at);
                else values[at] = words[random.Next(words.Length)];
            }

            // JSON: on one line, or one item a line, with or without comments and a comma after the last
            var newline = random.Next(2) == 0 ? "\n" : "\r\n";
            var apart = random.Next(2) == 0;
            var said = random.Next(2) == 0;
            var trailing = random.Next(4) == 0;
            var text = "{" + newline + "  \"before\": 1," + newline + "  \"list\": [";
            var comments = new List<string>();
            for (var i = 0; i < items.Count; i++)
            {
                var plain = random.Next(2) == 0 && (items[i] is "true" or "null" || ConfigDocument.IsJsonNumber(items[i]));
                if (apart) text += newline + "    ";
                if (said && apart && random.Next(3) == 0) { comments.Add($"// above {round}.{i}"); text += comments[^1] + newline + "    "; }
                text += plain ? items[i] : System.Text.Json.JsonSerializer.Serialize(items[i]);
                if (i < items.Count - 1 || trailing) text += apart || random.Next(2) == 0 ? "," : ", ";
                if (said && !apart && random.Next(3) == 0) { comments.Add($"/* in {round}.{i} */"); text += comments[^1]; }
                if (said && apart && random.Next(3) == 0 && i < values.Count && values[i] == items[i]) text += $" // beside {round}.{i}";
            }
            text += (apart && items.Count > 0 ? newline + "  " : "") + "]," + newline + "  \"after\": \"x\"" + newline + "}";
            var doc = ConfigDocument.Parse("a.json5", text);
            var changed = doc.SetList(Entry(doc, "list"), values);
            var result = changed.ToText();
            var valid = true;
            try { using var read = System.Text.Json.JsonDocument.Parse(result, new() { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = trailing }); }
            catch (System.Text.Json.JsonException) { valid = false; }
            if (json is null && (!valid || !Entry(changed, "list").Items.SequenceEqual(values) || Entry(changed, "after").Value != "x" || Entry(changed, "before").Value != "1"
                || comments.Any(c => !result.Contains(c)) || (newline == "\r\n" && result.Replace("\r\n", "").Contains('\n'))))
                json = $"{Shown(text)}  to [{string.Join(" | ", values)}]  gave  {Shown(result)}";

            // YAML: the same, in its two shapes (one on one line with brackets in its text is left to the text view)
            if ((!apart || items.Count == 0) && items.Concat(values).Contains("[z]")) continue;
            comments.Clear();
            text = "before: 1" + newline + "list:";
            string Yaml(string v) => random.Next(2) == 0 ? "'" + v.Replace("'", "''") + "'" : v is "a" or "b c" or "5" or "true" or "0.10" or "-1" ? v
                : "\"" + v.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\u00a7", "\\u00a7") + "\"";
            if (apart && items.Count > 0)
            {
                for (var i = 0; i < items.Count; i++)
                {
                    text += newline;
                    if (said && random.Next(3) == 0) { comments.Add($"# above {round}.{i}"); text += "  " + comments[^1] + newline; }
                    text += "  - " + Yaml(items[i]);
                    if (said && random.Next(3) == 0) text += $" # beside {round}.{i}";
                }
            }
            else text += " [" + string.Join(", ", items.Select(Yaml)) + "]";
            text += newline + "after: x" + newline;
            doc = ConfigDocument.Parse("a.yml", text);
            changed = doc.SetList(Entry(doc, "list"), values);
            result = changed.ToText();
            var again = ConfigDocument.Parse("a.yml", result);
            if (yaml is null && (Entry(again, "list").Type != ConfigEntryType.List || !Entry(again, "list").Items.SequenceEqual(values) || Entry(again, "after").Value != "x" || Entry(again, "before").Value != "1"
                || comments.Any(c => !result.Contains(c)) || (newline == "\r\n" && result.Replace("\r\n", "").Contains('\n'))))
                yaml = $"{Shown(text)}  to [{string.Join(" | ", values)}]  gave  {Shown(result)}";
        }
        Check(json is null, "JSON lists: read back as set, still JSON, comments kept" + (json is null ? "" : ": " + json));
        Check(yaml is null, "YAML lists: read back as set, comments kept" + (yaml is null ? "" : ": " + yaml));
    }

    /// <summary>A name that leads nowhere, pinged at an address given with it: it's never looked up again, and the server is still told the name.</summary>
    private static async Task PingChecked()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            var asked = new byte[512];
            var read = await stream.ReadAsync(asked);
            var json = Encoding.UTF8.GetBytes("{\"version\":{\"name\":\"Test\",\"protocol\":1},\"players\":{\"online\":3,\"max\":9}}");
            await stream.WriteAsync(new[] { (byte)(json.Length + 2), (byte)0, (byte)json.Length }.Concat(json).ToArray());
            var name = Encoding.UTF8.GetString(asked, 0, read);
            client.Client.Shutdown(SocketShutdown.Send);
            while (await stream.ReadAsync(asked) > 0) { } // (what else it asks is read before closing, or its connection breaks)
            return name;
        });
        var status = await ServerPinger.PingAsync("checked.invalid", port, new[] { IPAddress.Loopback });
        Check(status is { PlayersOnline: 3, PlayersMax: 9 }, "it's reached at the address given, without looking the name up");
        Check((await server).Contains("checked.invalid"), "and is told the name it was asked by");
    }
}
