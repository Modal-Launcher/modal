using System.IO.Compression;
using System.Reflection;
using Modal.Core.Instances;
using Modal.Core.Loaders;
using Modal.Core.Mods;
using Modal.Core.Util;

namespace Modal.Smoke;

/// <summary>
/// Mods, packs and modpacks never lost: files added by hand don't empty what's there, old files queued for deleting
/// don't take a new file of the same name with them, a pack the player made isn't overwritten by a download of the same
/// name, and a modpack update stopped half way (a crash, a failed step) can always be put back. All offline, in a
/// temporary folder.
/// </summary>
internal static class IntegrityModsSmoke
{
    private static int _failures;

    public static int Run()
    {
        _failures = 0;
        var temp = Path.Combine(Path.GetTempPath(), "modal-integrity-mods-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(temp);
        try
        {
            Section("Adding files by hand", () => AddByHand(temp));
            Section("Delete later", () => DeleteLater(temp));
            Section("Download names", () => DownloadNames(temp));
            Section("Mod delete keeps the other copy's record", () => ModDelete(temp));
            Section("Modpack update", () => PackUpdate(temp, fail: false));
            Section("Modpack update that fails half way", () => PackUpdate(temp, fail: true));
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); }
            catch (Exception ex) { Console.WriteLine($"  (couldn't clean {temp}: {ex.Message})"); }
        }
        return _failures;
    }

    private static void Section(string name, Action body)
    {
        Console.WriteLine(name + ":");
        try { body(); }
        catch (Exception ex) { Check(false, $"threw {ex.GetType().Name}: {ex.Message}"); }
    }

    private static void Check(bool ok, string what)
    {
        Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {what}");
        if (!ok) _failures++;
    }

    private static Instance NewInstance(string temp, string name)
    {
        var instance = new Instance(Path.Combine(temp, name), new InstanceConfig { Name = name, GameVersion = "1.20.1", Loader = LoaderType.Fabric, LoaderVersion = "0.16.9" });
        Directory.CreateDirectory(instance.ModsDirectory);
        return instance;
    }

    /// <summary>A jar with a fabric.mod.json declaring <paramref name="id"/> (and some bytes of its own).</summary>
    private static void Jar(string path, string id, string salt)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (File.Exists(path)) File.Delete(path);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var w = new StreamWriter(zip.CreateEntry("fabric.mod.json").Open()))
            w.Write($"{{\"id\":\"{id}\",\"name\":\"{id}\",\"version\":\"{salt}\"}}");
        using (var w = new StreamWriter(zip.CreateEntry("salt.txt").Open())) w.Write(salt);
    }

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    // ------------------------------------------------------------

    private static void AddByHand(string temp)
    {
        var instance = NewInstance(temp, "add");
        var jar = Path.Combine(instance.ModsDirectory, "thing-1.0.jar");
        Jar(jar, "thing", "one");
        var before = Hashing.Sha1File(jar);

        // Dropped from its own folder: it must not be emptied by copying it onto itself.
        var result = ContentFiles.Add(instance, new[] { jar });
        Check(File.Exists(jar) && Hashing.Sha1File(jar) == before, "a mod dropped from its own folder stays whole");
        Check(result[0].Problem is null, "and counts as added");

        // A turned-off copy is there, and the dropped file can't be read: the turned-off one must not be lost.
        var disabled = jar + InstalledModsService.DisabledSuffix;
        File.Move(jar, disabled);
        var source = Path.Combine(temp, "drop", "thing-1.0.jar");
        Jar(source, "thing", "two");
        using (new FileStream(source, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            ContentFiles.Add(instance, new[] { source });
        }
        Check(File.Exists(disabled) && Hashing.Sha1File(disabled) == before, "a failed copy leaves the turned-off copy as it was");

        // A copy that works replaces it (turned on).
        ContentFiles.Add(instance, new[] { source });
        Check(File.Exists(jar) && Hashing.Sha1File(jar) == Hashing.Sha1File(source) && !File.Exists(disabled), "a copy that works replaces it, turned on");
        Check(!Directory.GetFiles(instance.ModsDirectory, "*.part").Any(), "no temporary files left");
    }

    private static void DeleteLater(string temp)
    {
        var instance = NewInstance(temp, "later");
        var deleteLater = typeof(ModInstaller).GetMethod("DeleteLater", BindingFlags.NonPublic | BindingFlags.Static)!;

        // An old version in use is queued; the player then installs that same file again (it's recorded once more).
        var old = Path.Combine(instance.ModsDirectory, "lib-1.0.jar");
        Jar(old, "lib", "old");
        deleteLater.Invoke(null, new object[] { instance, old });
        File.Delete(old);
        Jar(old, "lib", "again");
        ModInstaller.SaveIndex(instance, new Dictionary<string, ModRecord>(StringComparer.OrdinalIgnoreCase)
        {
            ["lib-1.0.jar"] = new ModRecord { Source = ModSource.Modrinth, ProjectId = "lib", Title = "Lib" },
        });

        // A pack in use is queued; the player then puts another file of that name there (not recorded).
        var pack = Path.Combine(instance.GameDirectory, "resourcepacks", "Pack.zip");
        Write(pack, "old pack");
        deleteLater.Invoke(null, new object[] { instance, pack });
        File.Delete(pack);
        Write(pack, "the player's new pack, a different file");

        // Still the file that was queued: it goes.
        var stale = Path.Combine(instance.GameDirectory, "shaderpacks", "Old.zip");
        Write(stale, "old shader");
        deleteLater.Invoke(null, new object[] { instance, stale });

        ModInstaller.DeleteLeftovers(instance);
        Check(File.Exists(old), "a file installed again under the queued name isn't deleted");
        Check(File.Exists(pack), "a different file under the queued name isn't deleted");
        Check(!File.Exists(stale), "the queued file itself is deleted");
    }

    private static void DownloadNames(string temp)
    {
        var instance = NewInstance(temp, "names");
        var method = typeof(ModInstaller).GetMethod("DownloadName", BindingFlags.NonPublic | BindingFlags.Static)!;
        var folder = Path.Combine(instance.GameDirectory, "resourcepacks");
        var mine = Path.Combine(folder, "Faithful 32x.zip");
        Write(mine, "the player's own edited copy");

        string Name(string projectId, string? sha1, bool isMod = false, string dir = "resourcepacks") =>
            (string)method.Invoke(null, new object?[]
            {
                instance, Path.Combine(instance.GameDirectory, dir), dir, "Faithful 32x.zip", ModSource.Modrinth, projectId,
                $"Modrinth|{projectId}|{sha1}|https://example.invalid/{Guid.NewGuid():N}", isMod, sha1,
            })!;

        Check(Name("faithful", "0000000000000000000000000000000000000000") != "Faithful 32x.zip",
            "a download doesn't take the name of a pack the player put there");
        Check(Name("faithful2", Hashing.Sha1File(mine)) == "Faithful 32x.zip", "the very same file keeps its name");
        Write(Path.Combine(instance.GameDirectory, "shaderpacks", "Faithful 32x.zip"), "x");
        Check(Name("faithful3", null, dir: "shaderpacks") != "Faithful 32x.zip", "without a checksum it's taken as the player's too");
    }

    private static void ModDelete(string temp)
    {
        var instance = NewInstance(temp, "delete");
        var on = Path.Combine(instance.ModsDirectory, "dup.jar");
        Jar(on, "dup", "on");
        Jar(on + ".disabled", "dup", "off");
        ModInstaller.SaveIndex(instance, new Dictionary<string, ModRecord>(StringComparer.OrdinalIgnoreCase)
        {
            ["dup.jar"] = new ModRecord { Source = ModSource.Modrinth, ProjectId = "dup", Title = "Dup" },
        });
        var listed = InstalledModsService.List(instance).First(m => !m.Enabled);
        InstalledModsService.Delete(instance, listed);
        Check(File.Exists(on) && !File.Exists(on + ".disabled"), "only the chosen copy is deleted");
        Check(ModInstaller.LoadIndex(instance).ContainsKey("dup.jar"), "the copy still there keeps its record");
    }

    // ------------------------------------------------------------ modpack updates

    private sealed class Watch(Action<string> onStage) : IProgress<(string Stage, double? Fraction)>
    {
        public void Report((string Stage, double? Fraction) value) => onStage(value.Stage);
    }

    private static string Archive(string temp, string name, Dictionary<string, string> overrides)
    {
        var path = Path.Combine(temp, "archives", name + "-" + Guid.NewGuid().ToString("N")[..6] + ".mrpack");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var w = new StreamWriter(zip.CreateEntry("modrinth.index.json").Open())) w.Write("{}");
        foreach (var (entry, text) in overrides)
            using (var w = new StreamWriter(zip.CreateEntry("overrides/" + entry).Open())) w.Write(text);
        return path;
    }

    private static void PackUpdate(string temp, bool fail)
    {
        var instance = NewInstance(temp, fail ? "pack-fail" : "pack");
        var mods = instance.ModsDirectory;
        var root = instance.GameDirectory;

        // Installed version: a-1.0 (the pack's), create-1.0 (the pack's, kept by the new version).
        Jar(Path.Combine(mods, "a-1.0.jar"), "alpha", "1.0");
        Jar(Path.Combine(mods, "create-1.0.jar"), "create", "1.0");
        // The player's own: a different mod whose name starts like Create's, and a real second copy of Create.
        Jar(Path.Combine(mods, "create-9.9-extras.jar"), "createextras", "x");
        Jar(Path.Combine(mods, "create-0.5.jar"), "create", "0.5");
        Write(Path.Combine(root, "config", "pack.toml"), "the player's tuned config");
        Write(Path.Combine(root, "options.txt"), "the player's options");
        ModInstaller.SaveIndex(instance, new Dictionary<string, ModRecord>(StringComparer.OrdinalIgnoreCase)
        {
            ["a-1.0.jar"] = new ModRecord { Source = ModSource.Modrinth, ProjectId = "alpha-x", Title = "Alpha" },
        });
        var snapshotBefore = Snapshot(instance.Directory);

        ModpackFile File_(string path) => new(path, "https://example.invalid/" + Path.GetFileName(path),
            Hashing.Sha1File(Path.Combine(root, path)), new FileInfo(Path.Combine(root, path)).Length, false);
        var installed = new ModpackPlan("p", "v1", "1", "Pack", Archive(temp, "v1", new()), "1.20.1", LoaderType.Fabric, "0.16.9",
            new[] { File_("mods/a-1.0.jar"), File_("mods/create-1.0.jar") });
        var target = new ModpackPlan("p", "v2", "2", "Pack", Archive(temp, "v2", new()
            {
                ["config/pack.toml"] = "the pack's config",
                ["options.txt"] = "the pack's options",
            }), "1.20.1", LoaderType.Fabric, "0.16.9",
            new[] { File_("mods/create-1.0.jar") });

        var crashCopy = Path.Combine(temp, (fail ? "pack-fail" : "pack") + "-crash");
        var installer = new ModpackInstaller(new ModrinthClient(), Path.Combine(temp, "cache"));
        var progress = new Watch(stage =>
        {
            if (stage != "Finishing up") return;
            // The PC turning off right here: the instance as it is on disk, mid-update.
            CopyFolder(instance.Directory, crashCopy);
            if (fail) throw new InvalidOperationException("a step fails");
        });
        Exception? thrown = null;
        try { installer.UpdateAsync(installed, target, instance, progress, CancellationToken.None).GetAwaiter().GetResult(); }
        catch (Exception ex) { thrown = ex; }

        string Text(string relative) => File.Exists(Path.Combine(root, relative)) ? File.ReadAllText(Path.Combine(root, relative)) : "(gone)";
        if (fail)
        {
            Check(thrown is InvalidOperationException, "the failure reaches the caller");
            Check(Same(snapshotBefore, Snapshot(instance.Directory)), "the instance is exactly as before the update");
        }
        else
        {
            Check(thrown is null, thrown is null ? "the update works" : $"the update works ({thrown.Message})");
            Check(!File.Exists(Path.Combine(mods, "a-1.0.jar")), "the old version's file is gone");
            Check(File.Exists(Path.Combine(mods, "create-9.9-extras.jar")), "the player's mod that only starts like a pack mod's name stays");
            Check(!File.Exists(Path.Combine(mods, "create-0.5.jar")), "a real second copy of a pack mod goes");
            Check(Text("config/pack.toml") == "the pack's config", "the pack's config is put back as it ships it");
            Check(Text("options.txt") == "the player's options", "the player's options stay");
            Check(!Directory.Exists(Path.Combine(instance.Directory, ".pack-update")), "nothing is left set aside");
        }

        // The crashed copy: as if Modal starts again after the power cut. Its update is put back whole.
        var crashed = new Instance(crashCopy, instance.Config);
        var recovered = ModpackInstaller.RecoverInterruptedUpdate(crashed);
        Check(recovered, "an update cut off half way can be put back");
        Check(Same(snapshotBefore, Snapshot(crashCopy)), "after the crash, every file is as before the update (nothing lost)");
    }

    private static Dictionary<string, string> Snapshot(string folder) =>
        Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(folder, f).Replace('\\', '/'), Hashing.Sha1File, StringComparer.OrdinalIgnoreCase);

    private static bool Same(Dictionary<string, string> a, Dictionary<string, string> b)
    {
        var ok = true;
        foreach (var (k, v) in a)
            if (!b.TryGetValue(k, out var w) || w != v) { Console.WriteLine($"       {k}: {(b.ContainsKey(k) ? "changed" : "missing")}"); ok = false; }
        foreach (var k in b.Keys.Where(k => !a.ContainsKey(k))) { Console.WriteLine($"       {k}: extra"); ok = false; }
        return ok;
    }

    private static void CopyFolder(string from, string to)
    {
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }
}
