using System.Diagnostics;
using Modal.Core;
using Modal.Core.Auth;
using Modal.Core.Instances;
using Modal.Core.Loaders;
using Modal.Core.Modules;
using Modal.Core.Settings;
using Modal.Core.Skins;
using Modal.Core.Util;

namespace Modal.Smoke;

/// <summary>
/// Launcher-owned state never lost or damaged: JSON written whole even by writers at once, a damaged file kept (not
/// overwritten with defaults), skins found again, instances deleted and copied without reaching past links or leaving
/// half copies, and names from instance.json never pointing out of the instance. All in a temporary folder.
/// </summary>
internal static class IntegrityInstancesSmoke
{
    private static int _failures;

    public static int Run()
    {
        _failures = 0;
        var temp = Path.Combine(Path.GetTempPath(), "modal-integrity-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(temp);
        try
        {
            Section("JSON writes", () => JsonWrites(temp));
            Section("Damaged files are kept", () => DamagedFiles(temp));
            Section("Skins", () => Skins(temp));
            Section("Instance delete and links", () => DeleteAndLinks(temp));
            Section("Instance duplicate", () => Duplicate(temp));
            Section("Names from instance.json", () => ConfigNames(temp));
            Section("Version places", () => VersionPlaces(temp));
            Section("Synced files", () => SyncFiles(temp));
            Section("Modules", () => Modules(temp));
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

    private static bool HasDamagedCopy(string path, string content) =>
        Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + ".damaged*")
            .Any(f => File.ReadAllText(f) == content);

    /// <summary>A PNG header saying 64×64: all <see cref="SkinLibrary.Validate"/> reads.</summary>
    private static byte[] FakeSkin(byte fill)
    {
        var png = new byte[64];
        new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R', 0, 0, 0, 64, 0, 0, 0, 64 }
            .CopyTo(png, 0);
        for (var i = 24; i < png.Length; i++) png[i] = fill;
        return png;
    }

    // ------------------------------------------------------------

    private static void JsonWrites(string temp)
    {
        var path = Path.Combine(temp, "json", "state.json");
        var errors = 0;
        Parallel.For(0, 8, t =>
        {
            for (var i = 0; i < 40; i++)
            {
                try { ModalJson.WriteFile(path, new Dictionary<string, int> { ["thread"] = t, ["i"] = i }); }
                catch (Exception) { Interlocked.Increment(ref errors); }
            }
        });
        Check(errors == 0, $"writers at once never fail ({errors} failed)");
        Check(ModalJson.Deserialize<Dictionary<string, int>>(File.ReadAllText(path)) is { Count: 2 }, "the file is whole afterwards");

        errors = 0;
        Parallel.For(0, 8, t =>
        {
            for (var i = 0; i < 20; i++)
            {
                try { ModalJson.WriteFileAsync(path, new Dictionary<string, int> { ["thread"] = t, ["i"] = i }).GetAwaiter().GetResult(); }
                catch (Exception) { Interlocked.Increment(ref errors); }
            }
        });
        Check(errors == 0, $"async writers at once never fail ({errors} failed)");
        Check(Directory.GetFiles(Path.GetDirectoryName(path)!).Length == 1, "no temporary files left beside it");

        var bytes = Path.Combine(temp, "json", "picture.png");
        ModalJson.WriteBytes(bytes, new byte[] { 1, 2, 3 });
        ModalJson.WriteBytes(bytes, new byte[] { 4, 5 });
        Check(File.ReadAllBytes(bytes).SequenceEqual(new byte[] { 4, 5 }), "bytes written whole through a temporary file");
    }

    private static void DamagedFiles(string temp)
    {
        const string damaged = "{ \"theme\": \"Dark\", \"syncFrom\": { \"Worlds\": \"abc\" "; // cut off mid-write

        var paths = Home(temp, "damaged");
        Write(paths.SettingsFile, damaged);
        var settings = new SettingsStore(paths);
        settings.Save();
        Check(HasDamagedCopy(paths.SettingsFile, damaged), "settings.json: the damaged file is kept before defaults are saved over it");

        Write(paths.AccountsFile, damaged);
        var accounts = new AccountStore(paths, new MicrosoftAuthService(() => null));
        Check(accounts.Accounts.Count == 0, "accounts.json: starts with no accounts");
        Check(HasDamagedCopy(paths.AccountsFile, damaged), "accounts.json: the damaged file is kept for the next sign-in to not overwrite it");

        var themes = Path.Combine(paths.Root, "themes.json");
        Write(themes, damaged);
        var themeStore = new CustomThemeStore(paths);
        themeStore.Save(new CustomTheme());
        Check(HasDamagedCopy(themes, damaged), "themes.json: the damaged file is kept");

        var data = Path.Combine(paths.Root, "module-data", "demo.json");
        Write(data, damaged);
        var storage = new ModuleStorage(data);
        storage.Set("k", "1");
        Check(HasDamagedCopy(data, damaged), "module data: the damaged file is kept");

        // A good file is never copied aside
        var good = Home(temp, "good");
        new SettingsStore(good).Save();
        new SettingsStore(good).Save();
        Check(Directory.GetFiles(good.Root, "settings.json.damaged*").Length == 0, "a readable settings.json isn't copied aside");

        // One value a newer Modal wrote (or a hand edit) that this one can't read: only that one goes back to its default
        var newer = Home(temp, "newer");
        Write(newer.SettingsFile, "{ \"theme\": \"Sepia\", \"memoryMb\": 7777, \"syncFrom\": { \"Worlds\": \"abc\" }, \"clientId\": \"keep-me\" }");
        var kept = new SettingsStore(newer).Current;
        Check(kept.MemoryMb == 7777 && kept.ClientId == "keep-me" && kept.SyncFrom.GetValueOrDefault("Worlds") == "abc",
            "settings.json with one unreadable value keeps all the others");

        // One account entry that can't be read: the others stay
        Write(newer.AccountsFile, "{ \"activeUuid\": \"b\", \"accounts\": [ { \"uuid\": \"a\", \"username\": \"Alpha\", \"accessTokenExpiresAt\": \"not a date\" }, { \"uuid\": \"b\", \"username\": \"Beta\" } ] }");
        var some = new AccountStore(newer, new MicrosoftAuthService(() => null));
        Check(some.Accounts.Any(a => a.Username == "Beta"), "accounts.json with one unreadable account keeps the others");
        Check(some.Accounts.Any(a => a.Username == "Alpha"), "and the unreadable one is kept with what could be read of it");

        // An instance.json with one value this Modal can't read is still listed (not hidden, never overwritten)
        var manager = new InstanceManager(newer);
        var odd = manager.Create("Odd", "1.21.1", LoaderType.Fabric, "0.16.9");
        Write(odd.ConfigPath, File.ReadAllText(odd.ConfigPath).Replace("\"Fabric\"", "\"FutureLoader\""));
        Check(manager.LoadAll().Any(i => i.Config.Name == "Odd" && i.Config.GameVersion == "1.21.1"), "an instance.json with one unreadable value is still listed");
        manager.LoadAll();
        Check(Directory.GetFiles(odd.Directory, "instance.json.damaged*").Length == 1, "read again, it isn't copied aside again");
    }

    private static void Skins(string temp)
    {
        var paths = Home(temp, "skins");
        var library = new SkinLibrary(paths);
        var a = library.Add(FakeSkin(1), "Alpha", SkinModel.Classic);
        var b = library.Add(FakeSkin(2), "Beta", SkinModel.Slim);
        var index = Path.Combine(paths.Root, "skins", "skins.json");

        // The index cut off by a crash: the skins themselves are still there
        Write(index, "[ { \"id\": \"" + a.Id + "\"");
        var reread = new SkinLibrary(paths);
        Check(reread.Entries.Count == 2, $"a damaged skins.json: both skins found again ({reread.Entries.Count})");
        Check(HasDamagedCopy(index, "[ { \"id\": \"" + a.Id + "\""), "a damaged skins.json is kept");
        reread.Add(FakeSkin(3), "Gamma", SkinModel.Classic);
        Check(new SkinLibrary(paths).Entries.Count == 3, "adding one after that keeps the found ones");

        File.Delete(index);
        Check(new SkinLibrary(paths).Entries.Count == 3, "skins.json gone: the skins are found again");

        var fresh = new SkinLibrary(paths);
        var beta = fresh.Entries.First(e => e.Id == b.Id);
        fresh.UpdateTexture(beta, FakeSkin(9));
        Check(File.ReadAllBytes(fresh.PathOf(beta)).SequenceEqual(FakeSkin(9)), "an edited texture is saved");
        Check(Directory.GetFiles(Path.Combine(paths.Root, "skins")).All(f => f.EndsWith(".png") || f.EndsWith("skins.json") || f.Contains(".damaged")),
            "no temporary files left in skins/");

        // A file that isn't a skin isn't taken for one
        File.WriteAllText(Path.Combine(paths.Root, "skins", Guid.NewGuid().ToString("N") + ".png"), "not a png");
        File.Delete(index);
        Check(new SkinLibrary(paths).Entries.Count == 3, "a broken picture isn't listed as a skin");
    }

    // ------------------------------------------------------------

    private static bool Junction(string link, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(link, target);
            return true;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        using var p = Process.Start(psi)!;
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return p.ExitCode == 0;
    }

    private static void DeleteAndLinks(string temp)
    {
        var paths = Home(temp, "delete");
        var manager = new InstanceManager(paths);
        var outside = Path.Combine(temp, "users-documents");
        Write(Path.Combine(outside, "precious.txt"), "keep me");
        Write(Path.Combine(outside, "deep", "world", "level.dat"), "keep me too");

        // Links a player made by hand, deep inside an instance (not one of Sync's folders)
        var instance = manager.Create("Linked", "1.21.1", LoaderType.Fabric, "0.16.9");
        Write(Path.Combine(instance.ModsDirectory, "mod.jar"), "jar");
        Check(Junction(Path.Combine(instance.GameDirectory, "config", "shared-config"), outside), "made a junction deep inside");
        Check(Junction(Path.Combine(instance.GameDirectory, "screenshots"), outside), "made a junction for screenshots");
        Check(Junction(Path.Combine(instance.Directory, "versions", "pack-x", "minecraft", "saves"), outside), "made a junction in a waiting version");
        manager.Delete(instance);
        Check(!Directory.Exists(instance.Directory), "the instance is gone");
        Check(File.Exists(Path.Combine(outside, "precious.txt")) && File.Exists(Path.Combine(outside, "deep", "world", "level.dat")),
            "what the links pointed at is untouched");

        // The instance's folder itself a link (moved to another drive by hand)
        var moved = Path.Combine(temp, "other-drive", "Big pack");
        Write(Path.Combine(moved, "minecraft", "saves", "World", "level.dat"), "world");
        var linkedConfig = new InstanceConfig { Name = "Big pack", GameVersion = "1.21.1" };
        Write(Path.Combine(moved, "instance.json"), ModalJson.Serialize(linkedConfig));
        Check(Junction(Path.Combine(paths.Instances, "Big pack"), moved), "made the instance folder a junction");
        Check(Junction(Path.Combine(moved, "minecraft", "resourcepacks"), outside), "made a junction inside it");
        var big = manager.LoadAll().First(i => i.Config.Name == "Big pack");
        manager.Delete(big);
        Check(!Directory.Exists(big.Directory), "the linked instance is gone from instances/");
        Check(File.Exists(Path.Combine(outside, "precious.txt")), "what the inner link pointed at is untouched");
        Check(File.Exists(Path.Combine(moved, "minecraft", "saves", "World", "level.dat")), "the folder the instance linked to is left where it is");

        // Never a folder that isn't one of the instances
        var stray = new Instance(paths.Root, new InstanceConfig { Name = "Stray" });
        try { manager.Delete(stray); } catch (InvalidOperationException) { }
        Check(Directory.Exists(paths.Instances), "deleting an instance that points at Modal's own folder deletes nothing");

        // Names Windows keeps for devices
        foreach (var reserved in new[] { "CON", "nul", "Com1", "aux.txt" })
        {
            var r = manager.Create(reserved, "1.21.1", LoaderType.Vanilla, null);
            Check(File.Exists(r.ConfigPath) && manager.LoadAll().Any(i => i.Directory == r.Directory), $"an instance called {reserved} is saved and listed");
            manager.Delete(r);
        }

        // Names: case and characters Windows drops
        var one = manager.Create("Survival", "1.21.1", LoaderType.Vanilla, null);
        var two = manager.Create("survival", "1.21.1", LoaderType.Vanilla, null);
        var three = manager.Create("Survival.", "1.21.1", LoaderType.Vanilla, null);
        var four = manager.Create("   ", "1.21.1", LoaderType.Vanilla, null);
        Check(new[] { one, two, three, four }.Select(i => i.Directory.ToLowerInvariant()).Distinct().Count() == 4, "names differing only in case or a dot get folders of their own");
        manager.Delete(two);
        Check(File.Exists(one.ConfigPath) && File.Exists(three.ConfigPath), "deleting one leaves the others");
    }

    private static void Duplicate(string temp)
    {
        var paths = Home(temp, "duplicate");
        var manager = new InstanceManager(paths);
        var source = manager.Create("Original", "1.21.1", LoaderType.Fabric, "0.16.9");
        Write(Path.Combine(source.SavesDirectory, "World", "level.dat"), "world");
        Write(Path.Combine(source.GameDirectory, "logs", "latest.log"), "log");

        // The game running: a file held open with nothing shared
        var before = Directory.GetDirectories(paths.Instances).Length;
        using (new FileStream(Path.Combine(source.GameDirectory, "logs", "latest.log"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var threw = false;
            try { manager.Duplicate(source, "Original (copy)"); }
            catch (IOException) { threw = true; }
            Check(threw, "a copy that can't read a file fails");
        }
        Check(Directory.GetDirectories(paths.Instances).Length == before, "and leaves no half copy behind");
        Check(File.Exists(Path.Combine(source.SavesDirectory, "World", "level.dat")), "the original is untouched");

        var copy = manager.Duplicate(source, "Original (copy)");
        Check(File.Exists(Path.Combine(copy.SavesDirectory, "World", "level.dat")) && copy.Config.Name == "Original (copy)", "a copy otherwise has everything");
        Check(manager.LoadAll().Count == 2, "both are listed");
    }

    private static void ConfigNames(string temp)
    {
        var paths = Home(temp, "names");
        var manager = new InstanceManager(paths);
        var instance = manager.Create("Victim", "1.21.1", LoaderType.Vanilla, null);
        var victim = Path.Combine(paths.Root, "victim.txt");
        Write(victim, "keep");
        var victim2 = Path.Combine(paths.Root, "victim2.txt");
        Write(victim2, "keep");

        // A hand-edited (or copied in) instance.json naming files outside the instance
        instance.Config.IconFile = Path.Combine("..", "..", "victim.txt");
        instance.Config.BannerFile = Path.Combine("..", "..", "victim2.txt");
        Check(instance.IconPath is null, "an icon outside the instance isn't shown");
        Check(instance.BannerPath is null, "a banner outside the instance isn't shown");
        instance.SetIconImage(FakeSkin(1), ".png");
        instance.ClearBanner();
        Check(File.Exists(victim), "changing the icon never deletes a file outside the instance");
        Check(File.Exists(victim2), "clearing the banner never deletes a file outside the instance");
        Check(instance.IconPath is not null && File.ReadAllBytes(instance.IconPath).SequenceEqual(FakeSkin(1)), "the new icon is saved");

        instance.Config.IconFile = "instance.json";
        instance.ClearIconImage();
        Check(File.Exists(instance.ConfigPath), "an icon named instance.json never deletes the instance's own file");
    }

    private static void VersionPlaces(string temp)
    {
        var paths = Home(temp, "versions");
        var manager = new InstanceManager(paths);
        var instance = manager.Create("Pack", "1.21.1", LoaderType.Fabric, "0.16.9");
        instance.Config.ModpackVersionId = "AAAA1111";
        var prepared = InstanceVersions.Prepare(instance, InstanceVersions.KeyForPack("BbCcDdEe"), "1.21.1", LoaderType.Fabric, "0.16.9", "BbCcDdEe");
        Write(Path.Combine(prepared.GameDirectory, "saves", "World", "level.dat"), "the waiting version's world");
        InstanceVersions.Add(instance, prepared, InstanceVersions.KeyForPack("BbCcDdEe"), "v2");

        // Modrinth's ids tell upper from lower case; Windows' folders don't
        try
        {
            InstanceVersions.Prepare(instance, InstanceVersions.KeyForPack("bbccddee"), "1.21.1", LoaderType.Fabric, "0.16.9", "bbccddee");
        }
        catch (InvalidOperationException)
        {
        }
        Check(File.Exists(Path.Combine(prepared.GameDirectory, "saves", "World", "level.dat")),
            "preparing a version whose key differs only in case never empties another version's folder");
    }

    private static void SyncFiles(string temp)
    {
        var paths = Home(temp, "syncfiles");
        var manager = new InstanceManager(paths);
        var source = manager.Create("Source", "1.21.1", LoaderType.Vanilla, null);
        var other = manager.Create("Other", "1.21.1", LoaderType.Vanilla, null);
        Write(Path.Combine(source.GameDirectory, "servers.dat"), "source's servers");
        Write(Path.Combine(other.GameDirectory, "servers.dat"), "other's own servers");
        var targets = new Dictionary<SyncItem, SyncTarget> { [SyncItem.Servers] = new SyncTarget(source, null) };
        InstanceSync.Prepare(other, targets, new[] { paths.Instances });
        Check(File.ReadAllText(Path.Combine(other.GameDirectory, "servers.dat")) == "source's servers", "syncing servers brings the source's in");
        Check(File.Exists(Path.Combine(other.GameDirectory, "servers.dat.before-sync"))
              && File.ReadAllText(Path.Combine(other.GameDirectory, "servers.dat.before-sync")) == "other's own servers",
            "the instance's own server list is kept beside it the first time");
    }

    private static void Modules(string temp)
    {
        var paths = Home(temp, "modules");
        var store = new ModuleStore(paths);
        var manifest = ModuleManifest.Parse("{ \"id\": \"dev.smoke.demo\", \"name\": \"Demo\", \"version\": \"1.0.0\", \"api\": 1, \"main\": \"main.js\" }");
        store.Install(new ModuleSource(manifest, "// v1"));
        var main = Path.Combine(paths.Root, "modules", "dev.smoke.demo", "main.js");
        using (new FileStream(main, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            try { store.Install(new ModuleSource(manifest, "// v2")); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        var loaded = store.LoadAll().FirstOrDefault(m => m.Manifest.Id == "dev.smoke.demo");
        Check(loaded is not null, "an update that can't replace a module in use leaves the module working");
        store.Install(new ModuleSource(manifest, "// v3"));
        Check(store.LoadAll().FirstOrDefault(m => m.Manifest.Id == "dev.smoke.demo")?.Code == "// v3", "an update otherwise replaces it");
        Check(Directory.GetDirectories(Path.Combine(paths.Root, "modules")).Length == 1, "no temporary folders left in modules/");
    }
}
