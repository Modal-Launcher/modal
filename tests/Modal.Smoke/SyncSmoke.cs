using Modal.Core;
using Modal.Core.Instances;

namespace Modal.Smoke;

/// <summary>
/// Settings › Sync on real folders: linking (and merging what was there), copying files both ways, turning items and
/// sync off, duplicating and deleting a synced instance, and handing over when the source is deleted.
/// </summary>
internal static class SyncSmoke
{
    private static int _failures;

    public static int Run()
    {
        _failures = 0;
        var temp = Path.Combine(Path.GetTempPath(), "modal-sync-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Scenario(temp);
        }
        finally
        {
            InstanceSync.RemoveLinks(temp);
            Directory.Delete(temp, recursive: true);
        }
        return _failures;
    }

    private static void Check(bool ok, string what)
    {
        Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {what}");
        if (!ok) _failures++;
    }

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static void Scenario(string temp)
    {
        var paths = new ModalPaths(temp);
        paths.EnsureCreated();
        var manager = new InstanceManager(paths);
        var a = manager.Create("Main & Co", "1.21.1", Core.Loaders.LoaderType.Fabric, "0.16.0", null);
        var b = manager.Create("Second", "1.21.1", Core.Loaders.LoaderType.Fabric, "0.16.0", null);
        var all = Enum.GetValues<SyncItem>();
        var pools = Path.Combine(temp, "shared");
        var roots = new[] { paths.Instances, pools };

        // The source's things, and some of B's own (one world and one pack with the same names as the source's)
        Write(Path.Combine(a.GameDirectory, "saves", "Survival", "level.dat"), "A survival");
        Write(Path.Combine(a.GameDirectory, "resourcepacks", "Faithful.zip"), "faithful");
        Write(Path.Combine(a.GameDirectory, "options.txt"), "fov:90");
        Write(Path.Combine(a.GameDirectory, "servers.dat"), "a servers");
        Write(Path.Combine(b.GameDirectory, "saves", "Survival", "level.dat"), "B survival");
        Write(Path.Combine(b.GameDirectory, "saves", "Creative", "level.dat"), "B creative");
        Write(Path.Combine(b.GameDirectory, "resourcepacks", "Faithful.zip"), "faithful"); // the very same pack
        Write(Path.Combine(b.GameDirectory, "resourcepacks", "Other.zip"), "other");
        Write(Path.Combine(b.GameDirectory, "options.txt"), "fov:70");
        Write(Path.Combine(b.GameDirectory, "hotbar.nbt"), "b hotbars");

        Console.WriteLine("prepare B (syncing with A):");
        foreach (var line in InstanceSync.Prepare(b, From(a, all), roots)) Console.WriteLine("    " + line);
        var bSaves = Path.Combine(b.GameDirectory, "saves");
        var aSaves = Path.Combine(a.GameDirectory, "saves");
        Check(InstanceSync.IsLink(bSaves), "B's saves is a link");
        Check(File.ReadAllText(Path.Combine(bSaves, "Survival", "level.dat")) == "A survival", "B sees A's Survival through it");
        Check(File.Exists(Path.Combine(aSaves, "Survival (Main & Co)", "level.dat")) is false
              && File.ReadAllText(Path.Combine(aSaves, "Survival (Second)", "level.dat")) == "B survival", "B's own Survival kept, renamed with B's name");
        Check(File.ReadAllText(Path.Combine(aSaves, "Creative", "level.dat")) == "B creative", "B's Creative moved into the shared saves");
        var packs = Directory.GetFiles(Path.Combine(a.GameDirectory, "resourcepacks")).Select(Path.GetFileName).OrderBy(n => n).ToArray();
        Check(packs.SequenceEqual(new[] { "Faithful.zip", "Other.zip" }), $"identical pack kept once, other pack moved ({string.Join(", ", packs)})");
        Check(File.ReadAllText(Path.Combine(b.GameDirectory, "options.txt")) == "fov:90", "A's options copied into B");
        Check(File.ReadAllText(Path.Combine(b.GameDirectory, "servers.dat")) == "a servers", "A's servers copied into B");
        Check(File.ReadAllText(Path.Combine(a.GameDirectory, "hotbar.nbt")) == "b hotbars", "B's hotbars start A's (A had none)");
        Check(InstanceSync.Prepare(b, From(a, all), roots).Count == 0, "preparing again changes nothing");

        Console.WriteLine("B plays: a new world, a changed option:");
        Write(Path.Combine(bSaves, "New world", "level.dat"), "new");
        Thread.Sleep(20);
        Write(Path.Combine(b.GameDirectory, "options.txt"), "fov:100");
        File.SetLastWriteTimeUtc(Path.Combine(b.GameDirectory, "options.txt"), DateTime.UtcNow.AddSeconds(5));
        foreach (var line in InstanceSync.Collect(b, From(a, all))) Console.WriteLine("    " + line);
        Check(File.Exists(Path.Combine(aSaves, "New world", "level.dat")), "the new world is in A's saves");
        Check(File.ReadAllText(Path.Combine(a.GameDirectory, "options.txt")) == "fov:100", "B's changed options went back to A");
        Check(InstanceSync.Collect(b, From(a, all)).Count == 0, "collecting again changes nothing");

        Console.WriteLine("A changes its options; B starts again:");
        Write(Path.Combine(a.GameDirectory, "options.txt"), "fov:110");
        File.SetLastWriteTimeUtc(Path.Combine(a.GameDirectory, "options.txt"), DateTime.UtcNow.AddSeconds(10));
        InstanceSync.Prepare(b, From(a, all), roots);
        Check(File.ReadAllText(Path.Combine(b.GameDirectory, "options.txt")) == "fov:110", "A's newer options reach B");

        Console.WriteLine("duplicating B:");
        var copy = manager.Duplicate(b, "Second copy");
        Check(!Directory.Exists(Path.Combine(copy.GameDirectory, "saves")), "the copy has no copy of the shared worlds");
        InstanceSync.Prepare(copy, From(a, all), roots);
        Check(Directory.GetDirectories(aSaves).Length == 4, $"after the copy starts, still 4 shared worlds ({Directory.GetDirectories(aSaves).Length})");

        Console.WriteLine("worlds no longer synced:");
        InstanceSync.Prepare(b, From(a, all.Where(i => i != SyncItem.Worlds)), roots);
        Check(!InstanceSync.IsLink(bSaves) && Directory.Exists(bSaves) && Directory.GetFileSystemEntries(bSaves).Length == 0, "B has its own empty saves again");
        Check(Directory.GetDirectories(aSaves).Length == 4, "A's worlds are untouched");
        InstanceSync.Prepare(b, From(a, all), roots);

        Console.WriteLine("deleting B (synced):");
        manager.Delete(b);
        Check(!Directory.Exists(b.Directory), "B is gone");
        Check(Directory.GetDirectories(aSaves).Length == 4 && File.Exists(Path.Combine(a.GameDirectory, "resourcepacks", "Other.zip")),
            "A's shared worlds and packs survive B being deleted");

        Console.WriteLine("deleting A (the source), handing over to the copy:");
        InstanceSync.HandOver(a, copy, all);
        manager.Delete(a);
        var copySaves = Path.Combine(copy.GameDirectory, "saves");
        Check(!InstanceSync.IsLink(copySaves) && Directory.GetDirectories(copySaves).Length == 4, "the copy now holds the 4 worlds itself");
        Check(File.ReadAllText(Path.Combine(copy.GameDirectory, "options.txt")) == "fov:110", "and the options");

        Console.WriteLine("sync turned off:");
        var c = manager.Create("Third", "1.21.1", Core.Loaders.LoaderType.Fabric, "0.16.0", null);
        InstanceSync.Prepare(c, From(copy, all), roots);
        Check(InstanceSync.IsLink(Path.Combine(c.GameDirectory, "saves")), "a new instance links to the new source");
        InstanceSync.Prepare(c, new Dictionary<SyncItem, SyncTarget>(), roots);
        Check(!InstanceSync.IsLink(Path.Combine(c.GameDirectory, "saves")), "with sync off its link is taken away");
        Check(Directory.GetDirectories(copySaves).Length == 4, "and the source keeps its worlds");

        Console.WriteLine("worlds combined from all instances:");
        var pool = Path.Combine(pools, "saves");
        var combined = new Dictionary<SyncItem, SyncTarget> { [SyncItem.Worlds] = new SyncTarget(null, pool) };
        Write(Path.Combine(c.GameDirectory, "saves", "Third world", "level.dat"), "third");
        InstanceSync.Prepare(copy, combined, roots);
        InstanceSync.Prepare(c, combined, roots);
        Check(InstanceSync.IsLink(copySaves) && InstanceSync.IsLink(Path.Combine(c.GameDirectory, "saves")), "both instances link to the pool");
        Check(Directory.GetDirectories(pool).Length == 5, $"the pool holds every world from both ({Directory.GetDirectories(pool).Length})");
        Write(Path.Combine(c.GameDirectory, "saves", "Made in Third", "level.dat"), "x");
        Check(File.Exists(Path.Combine(copySaves, "Made in Third", "level.dat")), "a world made in one shows up in the other");
        InstanceSync.Prepare(c, new Dictionary<SyncItem, SyncTarget>(), roots);
        Check(!InstanceSync.IsLink(Path.Combine(c.GameDirectory, "saves")) && Directory.GetDirectories(pool).Length == 6, "leaving the pool keeps its worlds there");

        // A source whose folder its game swapped for a link out of Modal (a mod pointing it at the player's home):
        // nobody gets linked there, nothing moves into it, and the sandbox isn't handed it.
        Console.WriteLine("a source folder that's a link out of Modal:");
        var d = manager.Create("Linked source", "1.21.1", Core.Loaders.LoaderType.Fabric, "0.16.0", null);
        var e = manager.Create("Victim", "1.21.1", Core.Loaders.LoaderType.Fabric, "0.16.0", null);
        var outside = Path.Combine(temp, "outside-home");
        Write(Path.Combine(outside, "precious.txt"), "x");
        Write(Path.Combine(e.GameDirectory, "resourcepacks", "Mine.zip"), "mine");
        Directory.CreateDirectory(d.GameDirectory);
        MakeLink(Path.Combine(d.GameDirectory, "resourcepacks"), outside);
        var packsOnly = From(d, new[] { SyncItem.ResourcePacks });
        var lines = InstanceSync.Prepare(e, packsOnly, roots);
        foreach (var line in lines) Console.WriteLine("    " + line);
        var ePacks = Path.Combine(e.GameDirectory, "resourcepacks");
        Check(!InstanceSync.IsLink(ePacks) && File.Exists(Path.Combine(ePacks, "Mine.zip")), "the other instance isn't linked there, and keeps its packs");
        Check(Directory.GetFiles(outside).Select(Path.GetFileName).SequenceEqual(new[] { "precious.txt" }), "nothing was moved into the outside folder");
        Check(lines.Any(l => l.StartsWith("Couldn't sync")), "the log says it couldn't sync");
        Check(InstanceSync.SharedFolders(e, packsOnly, roots).Count == 0, "the sandbox isn't handed the linked folder");

        // What the sandbox is handed when sharing is sound: the source's real folder, or the pool.
        Directory.CreateDirectory(Path.Combine(d.GameDirectory, "saves"));
        var shared = InstanceSync.SharedFolders(e, From(d, new[] { SyncItem.Worlds }), roots);
        Check(shared.Count == 1 && shared[0] == Path.GetFullPath(Path.Combine(d.GameDirectory, "saves")), "the source's real saves folder is handed to the sandbox");
        var pooled = InstanceSync.SharedFolders(e, new Dictionary<SyncItem, SyncTarget> { [SyncItem.Worlds] = new(null, pool) }, roots);
        Check(pooled.Count == 1 && pooled[0] == Path.GetFullPath(pool), "a pool is handed to the sandbox");
        Check(InstanceSync.SharedFolders(d, From(d, new[] { SyncItem.Worlds }), roots).Count == 0, "a source's own folder isn't listed (it's its instance folder)");
    }

    /// <summary>A folder link made the way a game could (a junction on Windows, a symbolic link elsewhere).</summary>
    private static void MakeLink(string path, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(path, target);
            return;
        }
        var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{path}\" \"{target}\"")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
        };
        using var process = System.Diagnostics.Process.Start(psi)!;
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
    }

    private static Dictionary<SyncItem, SyncTarget> From(Instance source, IEnumerable<SyncItem> items) =>
        items.ToDictionary(i => i, _ => new SyncTarget(source, null));
}
