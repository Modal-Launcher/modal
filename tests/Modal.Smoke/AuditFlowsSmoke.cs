using System.IO.Compression;
using System.Text;
using Modal.Core.Instances;
using Modal.Core.Loaders;
using Modal.Core.Mods;
using Modal.Core.Net;
using Modal.Core.Util;

namespace Modal.Smoke;

/// <summary>
/// Installs, updates and changes of an instance's mods that stop half way or meet something unexpected (no internet, a
/// file held open, a damaged list, a world the player has): nothing of the player's is lost and nothing half done is
/// left looking whole. All offline, in a temporary folder.
/// </summary>
internal static class AuditFlowsSmoke
{
    private static int _failures;

    public static async Task<int> RunAsync()
    {
        _failures = 0;
        var temp = Path.Combine(Path.GetTempPath(), "modal-audit-flows-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(temp);
        try
        {
            await SectionAsync("What a mod needs can't be downloaded", () => DependencyFailsAsync(temp));
            await SectionAsync("An update its author took off for other apps", () => UpdateByHandAsync(temp));
            await SectionAsync("The list of mods held open, or damaged", () => IndexAsync(temp));
            await SectionAsync("Second copies that are turned off", () => Run(() => LeftoverCopies(temp)));
            await SectionAsync("Turning a mod off over an older copy", () => Run(() => TurnOff(temp)));
            await SectionAsync("A world that can't be unpacked whole", () => Run(() => HalfWorld(temp)));
            await SectionAsync("A modpack update and the player's worlds", () => PackWorldsAsync(temp));
            await SectionAsync("Changing many mods, with files held open", () => MatchHeldOpenAsync(temp));
            await SectionAsync("An undo that has to wait", () => Run(() => UndoWaits(temp)));
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); }
            catch (Exception ex) { Console.WriteLine($"  (couldn't clean {temp}: {ex.Message})"); }
        }
        return _failures;
    }

    private static Task Run(Action body)
    {
        body();
        return Task.CompletedTask;
    }

    private static async Task SectionAsync(string name, Func<Task> body)
    {
        Console.WriteLine(name + ":");
        try { await body(); }
        catch (Exception ex) { Check(false, $"threw {ex.GetType().Name}: {ex.Message}"); }
    }

    private static void Check(bool ok, string what)
    {
        Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {what}");
        if (!ok) _failures++;
    }

    private static async Task<Exception?> ThrownAsync(Func<Task> work)
    {
        try { await work(); return null; }
        catch (Exception ex) { return ex; }
    }

    private static Instance NewInstance(string temp, string name)
    {
        var instance = new Instance(Path.Combine(temp, name), new InstanceConfig { Name = name, GameVersion = "1.20.1", Loader = LoaderType.Fabric, LoaderVersion = "0.16.9" });
        Directory.CreateDirectory(instance.ModsDirectory);
        return instance;
    }

    private static void Jar(string path, string id, string version)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using var w = new StreamWriter(zip.CreateEntry("fabric.mod.json").Open());
        w.Write($"{{\"id\":\"{id}\",\"name\":\"{id}\",\"version\":\"{version}\"}}");
    }

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static Dictionary<string, string> Look(string folder) =>
        Directory.GetFiles(folder, "*", SearchOption.AllDirectories).ToDictionary(f => Path.GetRelativePath(folder, f), Hashing.Sha1File);

    private static bool Same(Dictionary<string, string> a, Dictionary<string, string> b)
    {
        var differs = a.Keys.Union(b.Keys).Where(k => a.GetValueOrDefault(k) != b.GetValueOrDefault(k)).ToList();
        foreach (var k in differs.Take(6)) Console.WriteLine($"       {k}: {(!b.ContainsKey(k) ? "missing" : !a.ContainsKey(k) ? "extra" : "changed")}");
        return differs.Count == 0;
    }

    /// <summary>A platform made up for the test. (Its addresses aren't HTTPS, so Modal turns them down without going online.)</summary>
    private sealed class Platform(params ModFile[] files) : IModProvider
    {
        public ModSource Source => ModSource.Modrinth;
        public bool IsAvailable => true;
        public Task<ModSearchPage> SearchAsync(ModSearchQuery query, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ModProject> GetProjectAsync(string projectId, CancellationToken ct = default) =>
            Task.FromResult(new ModProject(Source, projectId, projectId, null, "https://example.invalid/" + projectId));
        public Task<ModFile?> GetBestFileAsync(string projectId, string gameVersion, LoaderType loader, ContentType type, CancellationToken ct = default) =>
            Task.FromResult(files.FirstOrDefault(f => f.ProjectId == projectId));
        public Task<ModFile?> GetFileAsync(string projectId, string versionId, CancellationToken ct = default) =>
            Task.FromResult(files.FirstOrDefault(f => f.ProjectId == projectId && f.VersionId == versionId));
    }

    private sealed class Heard : IProgress<string>
    {
        public readonly List<string> Said = new();
        public void Report(string value) => Said.Add(value);
    }

    private static async Task DependencyFailsAsync(string temp)
    {
        var instance = NewInstance(temp, "needs");
        Jar(Path.Combine(instance.ModsDirectory, "big-1.jar"), "big", "1");
        ModInstaller.SaveIndex(instance, new() { ["big-1.jar"] = new ModRecord { ProjectId = "big", VersionId = "1", Title = "big" } });
        var installer = new ModInstaller(new IModProvider[]
        {
            new Platform(new ModFile(ModSource.Modrinth, "big", "2", "2", "big-2.jar", "ftp://example.invalid/big-2.jar", null, 0, new[] { new ModDependency("library", null) }, ""),
                new ModFile(ModSource.Modrinth, "library", "1", "1", "library-1.jar", "ftp://example.invalid/library-1.jar", null, 0, Array.Empty<ModDependency>(), "")),
        });
        var heard = new Heard();
        var thrown = await ThrownAsync(() => installer.InstallAsync(ModSource.Modrinth, "big", instance, heard, default));
        Check(thrown is IOException, "the install says it failed");
        Check(heard.Said.Contains("Downloading library") && !heard.Said.Contains("Downloading big"), "the mod itself isn't fetched before what it needs is there");
        Check(Directory.GetFiles(instance.ModsDirectory).Select(Path.GetFileName).SequenceEqual(new[] { "big-1.jar" }) && ModInstaller.LoadIndex(instance)["big-1.jar"].VersionId == "1", "the old version is as it was");
    }

    private static async Task UpdateByHandAsync(string temp)
    {
        var instance = NewInstance(temp, "by-hand");
        var old = Path.Combine(instance.ModsDirectory, "tomb-1.jar");
        Jar(old, "tomb", "1");
        ModInstaller.SaveIndex(instance, new() { ["tomb-1.jar"] = new ModRecord { ProjectId = "tomb", VersionId = "1", Title = "tomb" } });
        var update = new ModFile(ModSource.Modrinth, "tomb", "2", "2", "tomb-2.jar", null, null, 0, Array.Empty<ModDependency>(), "https://example.invalid/tomb");
        var thrown = await ThrownAsync(() => new ModInstaller(new IModProvider[] { new Platform(update) }).UpdateFileAsync(update, ContentType.Mod, old, instance, default));
        Check(thrown is ModPlatformException, "the update says it couldn't");
        Check(File.Exists(old) && ModInstaller.LoadIndex(instance).ContainsKey("tomb-1.jar"), "the version that's there stays");
    }

    private static async Task IndexAsync(string temp)
    {
        var instance = NewInstance(temp, "index");
        void Fill() => ModInstaller.SaveIndex(instance, new() { ["a.jar"] = new ModRecord { ProjectId = "a" }, ["b.jar"] = new ModRecord { ProjectId = "b" } });
        Task Add() => ModInstaller.UpdateIndexAsync(instance, index => index["c.jar"] = new ModRecord { ProjectId = "c" });

        Fill();
        var held = new FileStream(instance.ModIndexPath, FileMode.Open, FileAccess.Read, FileShare.None);
        var adding = Task.Run(Add);
        await Task.Delay(250);
        held.Dispose();
        await adding;
        Check(ModInstaller.LoadIndex(instance).Count == 3, "held open for a moment by another program: every record is kept");

        Fill();
        Exception? thrown;
        using (new FileStream(instance.ModIndexPath, FileMode.Open, FileAccess.Read, FileShare.None)) thrown = await ThrownAsync(() => Task.Run(Add));
        Check(thrown is IOException && ModInstaller.LoadIndex(instance).Count == 2, "held open for good: the change fails, and the list stays");

        File.WriteAllText(instance.ModIndexPath, "{ \"a.jar\": { \"projectId\": \"a\" }, \"b.jar\"");
        await Add();
        Check(Directory.GetFiles(instance.Directory, "mods.json.damaged-*").Any(f => File.ReadAllText(f).Contains("a.jar")), "damaged: it's kept aside before a new one is saved");

        File.WriteAllText(instance.ModIndexPath, "{ \"a.jar\": { \"projectId\": \"a\" }, \"b.jar\": { \"source\": \"SomewhereNew\", \"projectId\": \"b\" } }");
        Check(ModInstaller.LoadIndex(instance).ContainsKey("A.jar"), "one record this Modal can't read doesn't take the others with it");
    }

    private static void LeftoverCopies(string temp)
    {
        // (Only what has to stay is tried here: what goes would go to the Recycle Bin)
        var instance = NewInstance(temp, "copies");
        Jar(Path.Combine(instance.ModsDirectory, "sodium-1.jar.disabled"), "sodium", "1");
        Jar(Path.Combine(instance.ModsDirectory, "sodium-2-mine.jar"), "sodium", "2");
        Jar(Path.Combine(instance.ModsDirectory, "lithium-1.jar"), "lithium", "1");
        Jar(Path.Combine(instance.ModsDirectory, "lithium-2-mine.jar.disabled"), "lithium", "2");
        ModInstaller.SaveIndex(instance, new() { ["sodium-1.jar"] = new ModRecord { ProjectId = "sodium" }, ["lithium-1.jar"] = new ModRecord { ProjectId = "lithium" } });
        var before = Look(instance.ModsDirectory);
        Check(InstalledModsService.RemoveLeftoverCopies(instance).Count == 0 && Same(before, Look(instance.ModsDirectory)),
            "the player's own version beside the pack's turned off one stays, and so does one they turned off");
    }

    private static void TurnOff(string temp)
    {
        var instance = NewInstance(temp, "off");
        var on = Path.Combine(instance.ModsDirectory, "alpha.jar");
        Jar(on, "alpha", "2");
        Jar(on + ".disabled", "alpha", "1");
        var (newer, older) = (Hashing.Sha1File(on), Hashing.Sha1File(on + ".disabled"));
        InstalledModsService.TurnOff(on);
        var now = Look(instance.ModsDirectory);
        Check(now.GetValueOrDefault("alpha.jar.disabled") == newer && now.Values.Contains(older), "both copies are still there");
        Check(now.Keys.All(k => k.EndsWith(".jar.disabled")), "and both are off");
        File.Copy(on + ".disabled", on);
        InstalledModsService.TurnOff(on);
        Check(Directory.GetFiles(instance.ModsDirectory).Length == 2, "the very same file isn't kept twice");
    }

    private static void HalfWorld(string temp)
    {
        var zip = Path.Combine(temp, "Castle.zip");
        using (var file = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(file.CreateEntry("Castle/level.dat").Open())) w.Write("level");
            using (var w = new StreamWriter(file.CreateEntry("Castle/region/r.0.0.mca").Open())) w.Write(new string('x', 5000));
        }
        // The second file's packed data damaged (its bytes come right after its name)
        var bytes = File.ReadAllBytes(zip);
        var name = Encoding.ASCII.GetBytes("Castle/region/r.0.0.mca");
        var at = bytes.AsSpan().IndexOf(name) + name.Length;
        for (var i = 0; i < 6; i++) bytes[at + i] = 0xFF;
        File.WriteAllBytes(zip, bytes);

        var instance = NewInstance(temp, "worlds");
        Write(Path.Combine(instance.SavesDirectory, "Castle", "level.dat"), "the player's own");
        Exception? thrown = null;
        try { ModInstaller.ExtractWorld(zip, instance.SavesDirectory, "Castle"); }
        catch (Exception ex) { thrown = ex; }
        Check(thrown is InvalidDataException && Directory.GetDirectories(instance.SavesDirectory).Length == 1, "downloaded: no half world is left among the player's");
        var added = ContentFiles.Add(instance, new[] { zip });
        Check(added.Single().Problem is not null && Directory.GetDirectories(instance.SavesDirectory).Length == 1, "dropped in: the same");
        Check(File.ReadAllText(Path.Combine(instance.SavesDirectory, "Castle", "level.dat")) == "the player's own", "the player's world of that name is as it was");
    }

    private static string Pack(string temp, string name, params (string Path, string Text)[] overrides)
    {
        var path = Path.Combine(temp, name + ".mrpack");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (entry, text) in overrides)
            using (var w = new StreamWriter(zip.CreateEntry("overrides/" + entry).Open())) w.Write(text);
        return path;
    }

    private static async Task PackWorldsAsync(string temp)
    {
        var instance = NewInstance(temp, "pack");
        var saves = instance.SavesDirectory;
        Write(Path.Combine(saves, "Skyblock", "level.dat"), "played for weeks");
        Write(Path.Combine(saves, "Skyblock", "region", "r.0.0.mca"), "their base");
        ModpackPlan Plan(string version, params (string, string)[] overrides) =>
            new("p", version, version, "Pack", Pack(temp, version, overrides), "1.20.1", LoaderType.Fabric, "0.16.9", Array.Empty<ModpackFile>());
        var target = Plan("v2", ("saves/Skyblock/level.dat", "fresh"), ("saves/Skyblock/region/r.0.0.mca", "fresh"), ("saves/Skyblock/region/r.5.5.mca", "fresh"),
            ("saves/New map/level.dat", "new"), ("saves/New map/region/r.0.0.mca", "new"));
        await new ModpackInstaller(new ModrinthClient(), Path.Combine(temp, "cache")).UpdateAsync(null, target, instance, null, default);
        Check(Same(new() { ["level.dat"] = Hashing.Sha1("played for weeks"), [Path.Combine("region", "r.0.0.mca")] = Hashing.Sha1("their base") }, Look(Path.Combine(saves, "Skyblock"))),
            "a world the player has gets nothing from the pack's copy of it");
        Check(Directory.GetFiles(Path.Combine(saves, "New map"), "*", SearchOption.AllDirectories).Length == 2, "a world that's new in the pack comes whole");
    }

    private sealed class NoLookup : IModLookup
    {
        public bool IsAvailable(ModSource source) => true;
        public Task<IReadOnlyDictionary<string, ModKey>> IdentifyAsync(IReadOnlyCollection<string> sha1s, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<ModKey, ModFile>> FilesAsync(IReadOnlyCollection<ModKey> mods, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<(ModSource, string), ModSearchHit>> ProjectsAsync(IReadOnlyCollection<(ModSource Source, string Id)> projects, CancellationToken ct) => throw new NotSupportedException();
        public Task DownloadAsync(IReadOnlyList<DownloadItem> files, IProgress<DownloadProgress>? progress, CancellationToken ct) => Task.CompletedTask;
    }

    private static async Task MatchHeldOpenAsync(string temp)
    {
        // Every mod has an older copy that's off, which is set aside when the mod itself is turned off
        const int count = 60;
        var instance = NewInstance(temp, "match");
        string Mod(int i) => Path.Combine(instance.ModsDirectory, $"m{i:00}.jar");
        for (var i = 0; i < count; i++)
        {
            Jar(Mod(i), "m" + i, "2");
            Jar(Mod(i) + ".disabled", "m" + i, "1");
        }
        ModInstaller.SaveIndex(instance, new() { ["m00.jar"] = new ModRecord { ProjectId = "m0" } });
        var before = Look(instance.Directory);
        var plan = new MatchPlan
        {
            Add = Array.Empty<MatchAdd>(), TurnOn = Array.Empty<InstalledMod>(), ByHand = Array.Empty<(string, string)>(), Unavailable = Array.Empty<string>(),
            TurnOff = InstalledModsService.List(instance).Where(m => m.Enabled).OrderBy(m => m.FileName, StringComparer.Ordinal).ToList(),
        };
        // The last one is held open, so the change stops there; and something takes the first one's place as soon as it's
        // free, so that one can't go back yet
        Exception? thrown;
        using (new FileStream(Mod(count - 1), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var inTheWay = Task.Run(() =>
            {
                while (File.Exists(Mod(0))) Thread.SpinWait(50);
                Directory.CreateDirectory(Mod(0));
            });
            thrown = await ThrownAsync(() => new ModMatch(new NoLookup()).ApplyAsync(instance, plan, () => { }, null, default));
            await inTheWay;
        }
        Check(thrown is not null, "a mod held open stops it");
        Check(Look(instance.Directory).Values.Intersect(before.Values).Count() == before.Values.Distinct().Count(), "what couldn't go back yet is still set aside, not deleted");
        Check(!ModpackInstaller.RecoverInterruptedUpdate(instance), "while its place is taken it keeps waiting");
        Directory.Delete(Mod(0));
        Check(ModpackInstaller.RecoverInterruptedUpdate(instance) && Same(before, Look(instance.Directory)), "and then everything goes back as it was");
    }

    private static void UndoWaits(string temp)
    {
        // An update cut short: the old jar set aside, the new one in its place and held open (a game that's still running)
        var instance = NewInstance(temp, "undo");
        var jar = Path.Combine(instance.ModsDirectory, "alpha.jar");
        Jar(jar, "alpha", "1");
        var before = Look(instance.Directory);
        var staging = Path.Combine(instance.Directory, ".pack-update");
        Directory.CreateDirectory(Path.Combine(staging, "old"));
        File.Move(jar, Path.Combine(staging, "old", "1"));
        Jar(jar, "alpha", "2");
        string In(params string[] parts) => Path.Combine(parts);
        File.WriteAllLines(Path.Combine(staging, "undo.log"), new[] { $"move\t{In(".pack-update", "old", "1")}\t{In("minecraft", "mods", "alpha.jar")}", $"placed\t{In("minecraft", "mods", "alpha.jar")}" });
        using (new FileStream(jar, FileMode.Open, FileAccess.Read, FileShare.Read))
            Check(!ModpackInstaller.RecoverInterruptedUpdate(instance), "it isn't put back while the new file is held open");
        Check(ModpackInstaller.RecoverInterruptedUpdate(instance) && Same(before, Look(instance.Directory)), "once it's free, the old file is back under its own name");
    }
}
