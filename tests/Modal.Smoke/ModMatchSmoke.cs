using System.IO.Compression;
using Modal.Core;
using Modal.Core.Instances;
using Modal.Core.Loaders;
using Modal.Core.Mods;
using Modal.Core.Net;
using Modal.Core.Util;

namespace Modal.Smoke;

/// <summary>
/// Changing many mods at once, on real folders with made-up platforms: what each mod is, exact versions put in, that a
/// failed download, a wrong file or one held open leaves everything as it was, and that the kept mods come back the same.
/// </summary>
internal static class ModMatchSmoke
{
    private static int _failures;

    private static void Check(bool ok, string what)
    {
        Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {what}");
        if (!ok) _failures++;
    }

    private static byte[] Jar(string id, string version, string more = "")
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var writer = new StreamWriter(zip.CreateEntry("fabric.mod.json").Open());
            writer.Write($$"""{ "schemaVersion": 1, "id": "{{id}}", "name": "{{id}} mod", "version": "{{version}}"{{more}} }""");
        }
        return memory.ToArray();
    }

    private static string Look(Instance instance) => string.Join("\n", Directory.GetFiles(instance.ModsDirectory).Order(StringComparer.Ordinal).Select(f => Path.GetFileName(f) + "=" + Hashing.Sha1File(f)))
        + "\n" + string.Join("\n", InstalledModsService.List(instance).Select(m => $"{m.FileName}:{m.Record?.ProjectId}/{m.Record?.VersionId}").Order(StringComparer.Ordinal));

    private static bool Clean(Instance instance) => Directory.GetDirectories(instance.Directory, ".modal-match-*").Length == 0;

    /// <summary>Platforms made up for the test.</summary>
    private sealed class Platforms : IModLookup
    {
        public readonly Dictionary<ModKey, (ModFile File, byte[] Bytes)> Files = new();
        public readonly Dictionary<string, ModKey> Known = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, ContentType> Types = new();
        public string? FailsOn, WrongOn;
        public bool Offline, HasKey = true;
        public int Asked;

        public ModKey Add(ModSource source, string project, string version, byte[] bytes, string? file = null, bool byHand = false)
        {
            var key = new ModKey(source, project, version);
            Files[key] = (new ModFile(source, project, version, "v" + version, file ?? $"{project}-{version}.jar", byHand ? null : $"https://example.com/{project}/{version}", Hashing.Sha1Bytes(bytes), bytes.Length,
                Array.Empty<ModDependency>(), "https://example.com/" + project), bytes);
            if (source == ModSource.Modrinth) Known[Hashing.Sha1Bytes(bytes)] = key;
            return key;
        }

        public bool IsAvailable(ModSource source) => source == ModSource.Modrinth || HasKey;

        public Task<IReadOnlyDictionary<string, ModKey>> IdentifyAsync(IReadOnlyCollection<string> sha1s, CancellationToken ct)
        {
            Asked += sha1s.Count;
            if (Offline) throw new ModPlatformException("Couldn't reach Modrinth.");
            return Task.FromResult<IReadOnlyDictionary<string, ModKey>>(sha1s.Where(Known.ContainsKey).ToDictionary(h => h, h => Known[h], StringComparer.OrdinalIgnoreCase));
        }

        public Task<IReadOnlyDictionary<ModKey, ModFile>> FilesAsync(IReadOnlyCollection<ModKey> mods, CancellationToken ct) => Offline ? throw new ModPlatformException("Couldn't reach Modrinth.") :
            Task.FromResult<IReadOnlyDictionary<ModKey, ModFile>>(mods.Where(Files.ContainsKey).ToDictionary(m => m, m => Files[m].File));

        public Task<IReadOnlyDictionary<(ModSource, string), ModSearchHit>> ProjectsAsync(IReadOnlyCollection<(ModSource Source, string Id)> projects, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<(ModSource, string), ModSearchHit>>(projects.Where(p => Files.Keys.Any(k => (k.Source, k.ProjectId) == p)).Distinct().ToDictionary(p => p, p =>
                new ModSearchHit(p.Source, p.Id, p.Id, p.Id + " title", "", "", null, 0, null, Array.Empty<string>(), "https://example.com/p/" + p.Id, Types.GetValueOrDefault(p.Id, ContentType.Mod))));

        public Task DownloadAsync(IReadOnlyList<DownloadItem> files, IProgress<DownloadProgress>? progress, CancellationToken ct)
        {
            foreach (var item in files)
            {
                ct.ThrowIfCancellationRequested();
                if (FailsOn is not null && item.Url.Contains(FailsOn)) throw new HttpRequestException("connection lost");
                File.WriteAllBytes(item.Path, WrongOn is not null && item.Url.Contains(WrongOn) ? new byte[] { 1, 2, 3 } : Files.Values.First(f => f.File.DownloadUrl == item.Url).Bytes);
            }
            return Task.CompletedTask;
        }
    }

    public static async Task<int> RunAsync()
    {
        _failures = 0;
        var temp = Path.Combine(Path.GetTempPath(), "modal-match-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var paths = new ModalPaths(temp);
            paths.EnsureCreated();
            var manager = new InstanceManager(paths);
            await ScenarioAsync(temp, manager);
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
        return _failures;
    }

    private static async Task<string?> Fails(Func<Task> work)
    {
        try { await work(); return null; }
        catch (Exception ex) { return ex.GetType().Name + ": " + ex.Message; }
    }

    private static async Task ScenarioAsync(string temp, InstanceManager manager)
    {
        var instance = manager.Create("Survival", "1.21.1", LoaderType.Fabric, "0.16.10");
        var platforms = new Platforms();
        var match = new ModMatch(platforms);
        var snapshots = Path.Combine(temp, "kept");
        var none = Array.Empty<string>();
        void Put(string file, byte[] bytes) => File.WriteAllBytes(Path.Combine(instance.ModsDirectory, file), bytes);
        bool Is(string file, byte[] bytes) => File.Exists(Path.Combine(instance.ModsDirectory, file)) && File.ReadAllBytes(Path.Combine(instance.ModsDirectory, file)).SequenceEqual(bytes);
        string? kept = null;
        Action Keep(Instance of) => () => kept = Path.Combine(snapshots, InstanceSnapshots.Create(of, snapshots, "Before", before: true, modsOnly: true).Name);

        var alpha1 = Jar("alpha", "1"); var alpha2 = Jar("alpha", "2");
        var beta = Jar("beta", "1"); var gamma = Jar("gamma", "1"); var delta = Jar("delta", "1", """, "depends": { "beta": "*", "minecraft": "*" }, "environment": "client" """);
        var home = Jar("home", "1"); var epsilon = Jar("epsilon", "1"); var jeiC = Jar("jei", "18"); var jeiM = Jar("jei", "19");
        var a1 = platforms.Add(ModSource.Modrinth, "alpha", "1", alpha1);
        var a2 = platforms.Add(ModSource.Modrinth, "alpha", "2", alpha2);
        var b1 = platforms.Add(ModSource.Modrinth, "beta", "1", beta);
        platforms.Add(ModSource.Modrinth, "gamma", "1", gamma);
        var e1 = platforms.Add(ModSource.Modrinth, "epsilon", "1", epsilon, "../../evil\\epsilon.jar");
        var j19 = platforms.Add(ModSource.Modrinth, "jei", "19", jeiM);
        var tomb = platforms.Add(ModSource.CurseForge, "999", "111", Jar("tomb", "1"), byHand: true);
        var pack = platforms.Add(ModSource.Modrinth, "pack", "1", new byte[] { 9 }, "pack.mrpack");
        platforms.Types["pack"] = ContentType.Modpack;
        var zip = platforms.Add(ModSource.Modrinth, "zip", "1", new byte[] { 8 }, "thing.exe");
        Put("alpha-1.jar", alpha1); Put("beta-1.jar", beta); Put("gamma-1.jar.disabled", gamma); Put("delta.jar", delta); Put("home.jar", home); Put("jei-curse.jar", jeiC);
        await ModInstaller.UpdateIndexAsync(instance, index =>
        {
            index["jei-curse.jar"] = new ModRecord { Source = ModSource.CurseForge, ProjectId = "238222", VersionId = "5000000", Title = "JEI" };
            index["alpha-1.jar"] = new ModRecord { ProjectId = "alpha", VersionId = "old", Title = "Alpha" };
        }, default);

        Console.WriteLine("versions as people say them:");
        foreach (var (written, shown) in new[] { ("mc1.21.1-0.15.4-fabric", "0.15.4"), ("0.8.13+mc1.21.1", "0.8.13"), ("3.0.6+mc1.21", "3.0.6"), ("15.0.166+fabric", "15.0.166"), ("1.21.1", "1.21.1"), ("fabric", "fabric"),
                     ("1.21.x-2.0-beta+build.3", "2.0-beta+build.3"), ("0.116.19+1.21.1", "0.116.19"), ("[1.21.1] 4.2", "[1.21.1] 4.2"), ("v2.1-forge-1.21.1", "v2.1"), ("", "") })
            Check(ModVersionText.Short(written, "1.21.1") == shown, $"{written} is {ModVersionText.Short(written, "1.21.1")}");
        Check(ModVersionText.Pair("1.0+mc1.21", "1.0+mc1.21.1", "1.21.1") == ("1.0+mc1.21", "1.0+mc1.21.1"), "but whole when only the rest differs");

        Console.WriteLine("what each mod is:");
        platforms.Offline = true;
        var (blind, whole) = await match.IdentifyAsync(instance);
        Check(!whole && blind.Single(m => m.Mod.FileName == "jei-curse.jar").Keys.Single().ProjectId == "238222", "without a connection: what Modal knew, and it says it isn't everything");
        platforms.Offline = false;
        var (mods, complete) = await match.IdentifyAsync(instance);
        KnownMod Of(string file) => mods.Single(m => m.Mod.FileName == file);
        Check(complete && mods.Count == 6, "all of them are looked at");
        Check(Of("alpha-1.jar").Keys.Single() == a1, "the file says better which version it is than the record");
        Check(Of("beta-1.jar").Keys.Single() == b1 && Of("home.jar").Keys.Count == 0, "one put in by hand is recognised; one nobody has isn't");
        Check(Of("gamma-1.jar") is { Mod.Enabled: false, Keys.Count: 1 }, "one that's off as well");
        Check(Of("delta.jar").Traits is { ClientOnly: true } t && t.Needs.Contains("beta"), "what it needs, and that it's for your own game");
        var asked = platforms.Asked;
        await match.IdentifyAsync(instance);
        Check(platforms.Asked == asked, "a second look doesn't ask Modrinth again");

        Console.WriteLine("the plan:");
        var before = Look(instance);
        var plan = await match.PlanAsync(instance, new (ModKey, string?)[] { (a2, null), (e1, null), (j19, "jei-curse.jar"), (tomb, null), (pack, null), (zip, null), (new ModKey(ModSource.Modrinth, "nobody", "1"), null) },
            new[] { "beta-1.jar", "alpha-1.jar" }, new[] { "gamma-1.jar" });
        Check(plan.Add.Count == 3 && plan.Add[0].Replaces.Single().FileName == "alpha-1.jar" && plan.Add[1].Replaces.Count == 0 && plan.Add[2].Replaces.Single().FileName == "jei-curse.jar", "each knows what it takes the place of, on the other platform too");
        Check(plan.TurnOff.Single().FileName == "beta-1.jar" && plan.TurnOn.Single().FileName == "gamma-1.jar", "one that's replaced isn't turned off as well");
        Check(plan.ByHand.Single().Title == "999 title", "one only CurseForge's site serves is by hand");
        Check(plan.Unavailable.Count == 3, $"a modpack, a program and one that's gone are left out ({string.Join(", ", plan.Unavailable)})");
        Check((await Fails(() => match.PlanAsync(instance, Array.Empty<(ModKey, string?)>(), new[] { "../../options.txt" }, none)))?.Contains("has no mod") == true, "a file that isn't one of its mods is turned down");
        platforms.HasKey = false;
        Check((await Fails(() => match.PlanAsync(instance, new (ModKey, string?)[] { (tomb, null) }, none, none)))?.Contains("API key") == true, "CurseForge without its key says so");
        platforms.HasKey = true;
        Check(before == Look(instance), "planning changes nothing");

        Console.WriteLine("when something goes wrong:");
        platforms.FailsOn = "epsilon";
        Check((await Fails(() => match.ApplyAsync(instance, plan, Keep(instance), null, default)))?.Contains("connection lost") == true && before == Look(instance) && kept is null && Clean(instance), "a download that fails: nothing changed, nothing kept or left behind");
        platforms.FailsOn = null;
        platforms.WrongOn = "epsilon";
        Check((await Fails(() => match.ApplyAsync(instance, plan, Keep(instance), null, default)))?.Contains("didn't download whole") == true && before == Look(instance) && Clean(instance), "a file that isn't the platform's: the same");
        platforms.WrongOn = null;
        using (var stop = new CancellationTokenSource())
        {
            stop.Cancel();
            Check((await Fails(() => match.ApplyAsync(instance, plan, Keep(instance), null, stop.Token)))?.Contains("Cancel") == true && before == Look(instance) && Clean(instance), "stopped: the same");
        }
        Check(await Fails(() => match.ApplyAsync(instance, plan, () => throw new IOException("disk full"), null, default)) is not null && before == Look(instance) && Clean(instance), "the old mods can't be kept: the same");
        if (OperatingSystem.IsWindows())
        {
            using (File.Open(Path.Combine(instance.ModsDirectory, "beta-1.jar"), FileMode.Open, FileAccess.Read, FileShare.Read))
                Check(await Fails(() => match.ApplyAsync(instance, plan, Keep(instance), null, default)) is not null, "a mod held open by another program stops it");
            Check(before == Look(instance) && Clean(instance), "and the ones that had moved already are back");
            if (kept is not null) File.Delete(kept);
        }

        Console.WriteLine("carried out:");
        kept = null;
        var twice = await match.ApplyAsync(instance, plan, Keep(instance), null, default);
        Check(Is("alpha-2.jar", alpha2) && !File.Exists(Path.Combine(instance.ModsDirectory, "alpha-1.jar")), "the new version is in, the old one out");
        Check(Is("jei-19.jar", jeiM) && !Is("jei-curse.jar", jeiC), "the Modrinth file took the CurseForge one's place");
        Check(Is("beta-1.jar.disabled", beta) && Is("gamma-1.jar", gamma) && Is("home.jar", home) && Is("delta.jar", delta), "off, on, and the rest untouched");
        Check(Directory.GetFiles(temp, "*epsilon*", SearchOption.AllDirectories).All(f => Path.GetDirectoryName(f) == instance.ModsDirectory), "a file name with a path in it stays in the mods folder");
        var listed = InstalledModsService.List(instance);
        Check(listed.Single(m => m.FileName == "alpha-2.jar").Record is { ProjectId: "alpha", VersionId: "2", Title: "alpha title" } && !listed.Any(m => m.FileName == "jei-curse.jar") && twice.Count == 0, "Modal knows what they are, for updates");
        Check(Clean(instance), "nothing is left beside the instance");
        var changed = Look(instance);

        Console.WriteLine("put back:");
        Check(kept is not null && InstanceSnapshots.IsModsOnly(kept) && InstanceSnapshots.List(snapshots).First(s => s.Name == Path.GetFileName(kept)).ModsOnly, "the old mods were kept");
        Directory.CreateDirectory(instance.ConfigDirectoryOf());
        File.WriteAllText(Path.Combine(instance.ConfigDirectoryOf(), "since.json"), "made since");
        InstanceSnapshots.Restore(instance, kept!);
        Check(before == Look(instance), "they come back the very same, records too");
        // Modal's own look at the mods, or an antivirus, has one open for a moment
        using (var busy = new FileStream(Directory.GetFiles(instance.ModsDirectory)[0], FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            var going = Task.Run(() => InstanceSnapshots.Restore(instance, kept!));
            await Task.Delay(700);
            busy.Dispose();
            var why = await Fails(() => going);
            Check(why is null && before == Look(instance), $"also when one was being read just then {why}");
        }
        var names = new[] { 1, 2 }.Select(_ => InstanceSnapshots.Create(instance, snapshots, "Twice", modsOnly: true).Name).Distinct().Count();
        Check(names == 2, "two kept in the same second");
        Check(File.Exists(Path.Combine(instance.ConfigDirectoryOf(), "since.json")), "settings made since stay");
        instance.Config.GameVersion = "1.21.4";
        var no = await Fails(() => { InstanceSnapshots.Restore(instance, kept!); return Task.CompletedTask; });
        Check(no is not null && before == Look(instance), $"not in an instance that moved to another Minecraft since ({no})");
        instance.Config.GameVersion = "1.21.1";

        Console.WriteLine("the same mod twice:");
        var other = manager.Create("Doubles", "1.21.1", LoaderType.Fabric, "0.16.10");
        File.WriteAllBytes(Path.Combine(other.ModsDirectory, "alpha-fork.jar"), Jar("alpha", "9"));
        File.WriteAllBytes(Path.Combine(other.ModsDirectory, "beta-1.jar"), home); // another mod with the name the new one has
        var second = await match.PlanAsync(other, new (ModKey, string?)[] { (a2, null), (b1, null), (a1, null) }, none, none);
        Check(second.Add.Count == 2, "a list naming two versions of one mod gets one");
        var off = await match.ApplyAsync(other, second, () => { }, null, default);
        Check(off.Count == 1 && File.Exists(Path.Combine(other.ModsDirectory, "alpha-fork.jar.disabled")), "a copy from elsewhere is turned off, and named");
        Check(File.ReadAllBytes(Path.Combine(other.ModsDirectory, "beta-1.jar")).SequenceEqual(home) && File.ReadAllBytes(Path.Combine(other.ModsDirectory, "beta-1-2.jar")).SequenceEqual(beta), "a file of another mod with the same name stays");
        var pair = manager.Create("Pair", "1.21.1", LoaderType.Fabric, "0.16.10");
        File.WriteAllBytes(Path.Combine(pair.ModsDirectory, "alpha.jar"), alpha1);
        File.WriteAllBytes(Path.Combine(pair.ModsDirectory, "alpha.jar.disabled"), alpha2);
        await match.ApplyAsync(pair, await match.PlanAsync(pair, Array.Empty<(ModKey, string?)>(), new[] { "alpha.jar" }, new[] { "alpha.jar" }), () => { }, null, default);
        Check(File.ReadAllBytes(Path.Combine(pair.ModsDirectory, "alpha.jar")).SequenceEqual(alpha2) && File.ReadAllBytes(Path.Combine(pair.ModsDirectory, "alpha.jar.disabled")).SequenceEqual(alpha1) && Clean(pair), "two copies with one file name trade places");
        using (var enough = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
        {
            var (one, two) = (Path.Combine(pair.ModsDirectory, "moving.jar"), Path.Combine(pair.ModsDirectory, "moving.jar.disabled"));
            var n = 0;
            File.WriteAllBytes(one, Jar("moving", "0"));
            var moving = Task.Run(() => { while (!enough.IsCancellationRequested) try { File.Move(one, two); File.WriteAllBytes(two, Jar("moving", (++n).ToString())); File.Move(two, one); } catch (IOException) { if (File.Exists(two)) File.Move(two, one, true); } });
            string? wrong = null;
            var looks = 0;
            while (!enough.IsCancellationRequested) { wrong ??= await Fails(() => match.IdentifyAsync(pair)) is { } e && e.StartsWith("FileNotFound") ? e : null; looks++; }
            try { await moving; } catch (IOException) { }
            Check(wrong is null, $"a mod that moves while they're looked at doesn't stop the look ({looks} looks, {n} moves; {wrong})");
        }
        var plain = manager.Create("Plain", "1.21.1", LoaderType.Vanilla, null);
        Check((await Fails(() => match.PlanAsync(plain, new (ModKey, string?)[] { (a2, null) }, none, none)))?.Contains("no mod loader") == true, "an instance without a loader is turned down");
    }

    private static string ConfigDirectoryOf(this Instance instance) => Path.Combine(instance.GameDirectory, "config");

    /// <summary>With Modrinth itself: two instances with real mods, one brought to what the other has.</summary>
    public static async Task<int> LiveAsync()
    {
        _failures = 0;
        var temp = Path.Combine(Path.GetTempPath(), "modal-match-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var paths = new ModalPaths(temp);
            paths.EnsureCreated();
            var manager = new InstanceManager(paths);
            var modrinth = new ModrinthClient();
            var installer = new ModInstaller(new IModProvider[] { modrinth });
            var ana = manager.Create("Ana", "1.21.1", LoaderType.Fabric, "0.16.10");
            var ben = manager.Create("Ben", "1.21.1", LoaderType.Fabric, "0.16.10");
            foreach (var id in new[] { "AANobbMI", "gvQqBUqZ", "u6dRKJwZ", "EsAfCjCV" }) await installer.InstallAsync(ModSource.Modrinth, id, ana, null, default);
            foreach (var id in new[] { "gvQqBUqZ", "mOgUt4GM" }) await installer.InstallAsync(ModSource.Modrinth, id, ben, null, default);
            // As if put in by hand: Modal has no record of them
            await ModInstaller.UpdateIndexAsync(ana, index => index.Clear(), default);
            var match = new ModMatch(new ModLookup(modrinth, new CurseForgeClient(() => null)));
            var (theirs, whole) = await match.IdentifyAsync(ana);
            Check(whole && theirs.All(m => m.Keys.Count == 1), $"Modrinth knows every file by its hash ({string.Join(", ", theirs.Select(m => $"{m.Mod.DisplayName} {m.Mod.Version}"))})");
            var mine = (await match.IdentifyAsync(ben)).Mods;
            var want = theirs.Select(m => m.Keys[0]).Where(k => !mine.Any(m => m.Keys.Contains(k))).ToList();
            var plan = await match.PlanAsync(ben, want.Select(k => (k, (string?)null)).ToList(), Array.Empty<string>(), Array.Empty<string>());
            foreach (var a in plan.Add) Console.WriteLine($"    {a.Project.Title} {a.File.VersionName} ({a.File.Size / 1024} KB)");
            Check(plan.Add.Count == want.Count && plan.Unavailable.Count == 0, $"{want.Count} are missing, and all can be had");
            await match.ApplyAsync(ben, plan, () => { }, null, default);
            var after = Directory.GetFiles(ben.ModsDirectory, "*.jar").Select(Hashing.Sha1File).ToHashSet();
            Check(Directory.GetFiles(ana.ModsDirectory, "*.jar").All(f => after.Contains(Hashing.Sha1File(f))), "Ben has the very same files Ana has");
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
        return _failures;
    }
}
