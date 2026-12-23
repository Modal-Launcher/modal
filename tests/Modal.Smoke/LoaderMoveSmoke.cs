using System.IO.Compression;
using Modal.Core;
using Modal.Core.Instances;
using Modal.Core.Loaders;
using Modal.Core.Mods;
using Modal.Core.Net;
using Modal.Core.Servers;
using Modal.Core.Util;

namespace Modal.Smoke;

/// <summary>
/// Moving an instance to another mod loader, on real folders with made-up platforms: what each mod becomes, that nothing in
/// the instance changes before the swap (or when a download fails), that a swap which can't finish is undone, that one cut
/// off half way is put right at the next start, and that going back gives the very same files.
/// </summary>
internal static class LoaderMoveSmoke
{
    private static int _failures;

    public static async Task<int> RunAsync()
    {
        _failures = 0;
        var temp = Path.Combine(Path.GetTempPath(), "modal-loader-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            await ScenarioAsync(temp);
            Icons(Path.Combine(temp, "server"));
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
        return _failures;
    }

    /// <summary>The same with Modrinth itself: real mods put in a Fabric instance, then moved to Forge, NeoForge and Quilt.</summary>
    public static async Task<int> LiveAsync()
    {
        _failures = 0;
        var temp = Path.Combine(Path.GetTempPath(), "modal-loader-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var paths = new ModalPaths(temp);
            paths.EnsureCreated();
            var manager = new InstanceManager(paths);
            var modrinth = new ModrinthClient();
            var catalog = new ModCatalog(modrinth, new CurseForgeClient(() => null));
            var installer = new ModInstaller(new IModProvider[] { modrinth });
            var instance = manager.Create("Live", "1.20.1", LoaderType.Fabric, "0.16.10");
            // Sodium, Iris, Mod Menu (Fabric only there), JEI, Cloth Config, AppleSkin
            foreach (var id in new[] { "AANobbMI", "YL57xq9U", "mOgUt4GM", "u6dRKJwZ", "9s6osm5g", "EsAfCjCV" })
                await installer.InstallAsync(ModSource.Modrinth, id, instance, null, default);
            // (Last: back to Fabric with what it has on Forge)
            foreach (var loader in new[] { LoaderType.Quilt, LoaderType.Forge, LoaderType.Fabric })
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var plan = await new LoaderMigration(catalog).PlanAsync(instance, loader, "x");
                Console.WriteLine($"{loader}: planned in {watch.ElapsedMilliseconds} ms, {plan.DownloadSize / 1024} KB to download");
                foreach (var m in plan.Mods) Console.WriteLine($"    {m.Move,-12} {m.Title} {m.Mod.Version} {(m.File is null ? "" : $"→ {m.Project!.Title} {m.File.VersionName}")}");
                foreach (var a in plan.Added) Console.WriteLine($"    added        {a.Project.Title} {a.File.VersionName} (for {a.NeededBy})");
                foreach (var m in plan.Missing) Console.WriteLine($"    missing      {m.Mod} needs {m.Needs}");
                var gathered = await new LoaderMigration(catalog).GatherAsync(instance, plan, null, default);
                var jars = Directory.GetFiles(gathered.ModsDirectory);
                Check(jars.Length > 0 && jars.All(j => InstalledModsService.LoadersOf(j, "1.20.1").Contains(loader)), $"every one of the {jars.Length} jars runs on {loader}");
                Check(plan.Mods.Count == InstalledModsService.List(instance).Count, "every mod is accounted for");
                var ids = jars.Select(InstalledModsService.ModIdOf).ToList();
                Check(ids.Count(i => i is "sodium" or "embeddium" or "rubidium") == 1 && ids.Distinct().Count() == ids.Count, "one renderer, and nothing twice");
                if (loader == LoaderType.Forge) InstanceVersions.SwitchLoader(instance, gathered, manager.Save);
            }
        }
        finally
        {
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

    /// <summary>A mod's jar: its id, and the files that say which loaders it's for.</summary>
    private static byte[] Jar(string id, params string[] loaders)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var loader in loaders)
            {
                var (name, text) = loader switch
                {
                    "fabric" => ("fabric.mod.json", $$"""{ "id": "{{id}}", "name": "{{id}}", "version": "1.0" }"""),
                    "forge" => ("META-INF/mods.toml", $"[[mods]]\nmodId=\"{id}\"\ndisplayName=\"{id}\"\nversion=\"1.0\"\n"),
                    _ => ("META-INF/neoforge.mods.toml", $"[[mods]]\nmodId=\"{id}\"\n"),
                };
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(text);
            }
        return memory.ToArray();
    }

    private static string Snapshot(string folder, params string[] except) => !Directory.Exists(folder) ? "(none)" : string.Join("\n",
        Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/'))
            .Where(f => !except.Any(e => f.StartsWith(e, StringComparison.Ordinal))).Order().Select(f => $"{f}={Hashing.Sha1File(Path.Combine(folder, f))}"));

    private static void CopyAll(string from, string to)
    {
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    /// <summary>Platforms made up for the test: projects with a file per loader.</summary>
    private sealed class FakeCatalog : IModCatalog
    {
        public readonly Dictionary<(string Project, LoaderType Loader), (ModFile File, byte[] Bytes)> Files = new();
        public readonly Dictionary<string, (string Project, string[] Categories)> Known = new(StringComparer.OrdinalIgnoreCase);
        public bool Offline;
        public string? FailsOn;
        public int Downloads;

        public void Add(string project, LoaderType loader, byte[] bytes, params string[] needs) =>
            Files[(project, loader)] = (new ModFile(ModSource.Modrinth, project, $"{project}-{loader}", "2.0", $"{project}-{loader.ToString().ToLowerInvariant()}.jar",
                $"https://example.com/{project}/{loader}", Hashing.Sha1Bytes(bytes), bytes.Length, needs.Select(n => new ModDependency(n, null)).ToList(), "https://example.com/" + project), bytes);

        private void Reach()
        {
            if (Offline) throw new ModPlatformException("Couldn't reach Modrinth.");
        }

        public Task<IReadOnlyDictionary<string, ModSearchHit>> IdentifyAsync(IReadOnlyCollection<string> sha1s, CancellationToken ct)
        {
            Reach();
            return Task.FromResult<IReadOnlyDictionary<string, ModSearchHit>>(sha1s.Where(Known.ContainsKey).ToDictionary(h => h, h =>
                new ModSearchHit(ModSource.Modrinth, Known[h].Project, Known[h].Project, Known[h].Project + " title", "", "", null, 0, null, Known[h].Categories, "")));
        }

        public Task<IReadOnlyDictionary<string, ModFile>> BestByFileAsync(IReadOnlyCollection<string> sha1s, string gameVersion, LoaderType loader, CancellationToken ct)
        {
            Reach();
            return Task.FromResult<IReadOnlyDictionary<string, ModFile>>(sha1s.Where(h => Known.TryGetValue(h, out var k) && Files.ContainsKey((k.Project, loader)))
                .ToDictionary(h => h, h => Files[(Known[h].Project, loader)].File));
        }

        public Task<ModFile?> BestAsync(ModSource source, string projectId, string gameVersion, LoaderType loader, CancellationToken ct)
        {
            Reach();
            return Task.FromResult(Files.TryGetValue((projectId, loader), out var f) ? f.File : null);
        }

        public Task<ModFile?> FileAsync(ModSource source, string projectId, string versionId, CancellationToken ct) => Task.FromResult<ModFile?>(null);

        public Task<IReadOnlyDictionary<(ModSource, string), ModProject>> ProjectsAsync(IReadOnlyCollection<(ModSource Source, string Id)> projects, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<(ModSource, string), ModProject>>(projects.ToDictionary(p => (p.Source, p.Id), p => new ModProject(p.Source, p.Id, p.Id + " title", null, "")));

        public Task DownloadAsync(IReadOnlyList<DownloadItem> files, IProgress<DownloadProgress>? progress, CancellationToken ct)
        {
            foreach (var item in files)
            {
                ct.ThrowIfCancellationRequested();
                if (FailsOn is not null && item.Url.Contains(FailsOn)) throw new HttpRequestException("connection lost");
                File.WriteAllBytes(item.Path, Files.Values.Single(f => f.File.DownloadUrl == item.Url).Bytes);
                Downloads++;
            }
            return Task.CompletedTask;
        }
    }

    private static async Task ScenarioAsync(string temp)
    {
        var paths = new ModalPaths(temp);
        paths.EnsureCreated();
        var manager = new InstanceManager(paths);
        var save = (Action<Instance>)manager.Save;
        var catalog = new FakeCatalog();
        var migration = new LoaderMigration(catalog);

        // A Fabric instance with one of everything
        var instance = manager.Create("Survival", "1.20.1", LoaderType.Fabric, "0.16.10");
        instance.Config.InstalledVersionId = "fabric-loader-0.16.10-1.20.1";
        var index = new Dictionary<string, ModRecord>();
        void Mod(string file, byte[] bytes, string? project, bool record = true, string[]? categories = null)
        {
            File.WriteAllBytes(Path.Combine(instance.ModsDirectory, file), bytes);
            if (project is null) return;
            catalog.Known[Hashing.Sha1Bytes(bytes)] = (project, categories ?? Array.Empty<string>());
            if (record) index[file.Replace(".disabled", "")] = new ModRecord { ProjectId = project, Title = project + " title", VersionName = "1.0" };
        }
        Mod("both.jar", Jar("both", "fabric", "forge"), "both");
        Mod("moves.jar", Jar("moves", "fabric"), "moves");
        Mod("off.jar.disabled", Jar("off", "fabric"), "off");
        Mod("norecord.jar", Jar("norecord", "fabric"), "norecord", record: false);
        Mod("sodium.jar", Jar("sodium", "fabric"), "AANobbMI");
        Mod("fabric-api.jar", Jar("fabric-api", "fabric"), "P7dR8mSH", categories: new[] { "library" });
        Mod("onlyfabric.jar", Jar("onlyfabric", "fabric"), "onlyfabric");
        Mod("mine.jar", Jar("mine", "fabric"), null);
        Mod("needy.jar", Jar("needy", "fabric"), "needy");
        ModInstaller.SaveIndex(instance, index);
        Write(Path.Combine(instance.ModsDirectory, "sub", "notes.txt"), "a folder in mods");
        Write(Path.Combine(instance.SavesDirectory, "World", "level.dat"), "a world");
        Write(Path.Combine(instance.GameDirectory, "config", "sodium.json"), "{}");
        Write(Path.Combine(instance.GameDirectory, "options.txt"), "fov:90");
        Write(Path.Combine(instance.GameDirectory, "resourcepacks", "pack.zip"), "pack");
        Write(Path.Combine(instance.Directory, "content.json"), "{}");
        manager.Save(instance);
        catalog.Add("moves", LoaderType.Forge, Jar("moves", "forge"), "helper", "present");
        catalog.Add("off", LoaderType.Forge, Jar("off", "forge"));
        catalog.Add("norecord", LoaderType.Forge, Jar("norecord", "forge"));
        catalog.Add("sk9rgfiA", LoaderType.Forge, Jar("embeddium", "forge"));
        catalog.Add("needy", LoaderType.Forge, Jar("needy", "forge"), "nowhere");
        catalog.Add("helper", LoaderType.Forge, Jar("helper", "forge"), "deeper");
        catalog.Add("deeper", LoaderType.Forge, Jar("deeper", "forge"));
        catalog.Add("present", LoaderType.Forge, Jar("both", "forge")); // the mod "both" under another project's id
        var original = Snapshot(instance.Directory, "loaders/");
        var worlds = Snapshot(instance.GameDirectory, "mods/");

        Console.WriteLine("What each mod becomes on Forge:");
        var plan = await migration.PlanAsync(instance, LoaderType.Forge, "47.3.0");
        LoaderMoveItem Of(string file) => plan.Mods.Single(m => m.Mod.FileName == file);
        Check(Of("both.jar").Move == LoaderMove.Stays, "a jar for both loaders stays");
        Check(Of("moves.jar") is { Move: LoaderMove.Changes, File.VersionId: "moves-Forge" }, "a project with a Forge file changes to it");
        Check(Of("off.jar").Move == LoaderMove.Changes && !Of("off.jar").Mod.Enabled, "so does one that's turned off");
        Check(Of("norecord.jar") is { Move: LoaderMove.Changes, Title: "norecord title" }, "one added by hand is recognised by its file");
        Check(Of("sodium.jar") is { Move: LoaderMove.Replaced, File.ProjectId: "sk9rgfiA" }, "Sodium is replaced by Embeddium");
        Check(Of("fabric-api.jar").Move == LoaderMove.NotNeeded, "Fabric API isn't needed");
        Check(Of("onlyfabric.jar").Move == LoaderMove.Unavailable, "one without a Forge file is left out");
        Check(Of("mine.jar").Move == LoaderMove.Unknown, "one nobody knows is left out");
        Check(string.Join(",", plan.Added.Select(a => a.File.ProjectId).Order()) == "deeper,helper,present", "what they need is added, and what that needs");
        Check(plan.Missing.Single() == ("needy title", "nowhere title"), "a need with no file is named");
        Check(Snapshot(instance.Directory) == original, "nothing was touched");

        Console.WriteLine("Without a connection:");
        catalog.Offline = true;
        Exception? error = null;
        try { await migration.PlanAsync(instance, LoaderType.Forge, "47.3.0"); } catch (Exception ex) { error = ex; }
        Check(error is ModPlatformException, "it fails, rather than calling mods unavailable");
        catalog.Offline = false;

        Console.WriteLine("A download that fails, and a stop half way:");
        catalog.FailsOn = "helper";
        try { await migration.GatherAsync(instance, plan, null, default); error = null; } catch (Exception ex) { error = ex; }
        Check(error is HttpRequestException && Snapshot(instance.Directory) == original, "nothing left, nothing changed");
        catalog.FailsOn = null;
        using (var stop = new CancellationTokenSource())
        {
            stop.Cancel();
            try { await migration.GatherAsync(instance, plan, null, stop.Token); error = null; } catch (Exception ex) { error = ex; }
            Check(error is OperationCanceledException && Snapshot(instance.Directory) == original, "stopped: the same");
        }

        Console.WriteLine("Gathering the mods:");
        var prepared = await migration.GatherAsync(instance, plan, null, default);
        Check(Snapshot(instance.Directory, "loaders/") == original, "the instance is as it was");
        Check(File.Exists(Path.Combine(prepared.ModsDirectory, "off-forge.jar.disabled")) && !File.Exists(Path.Combine(prepared.ModsDirectory, "off-forge.jar")), "the one turned off stays off");
        Check(!File.Exists(Path.Combine(prepared.ModsDirectory, "present-forge.jar")), "an added mod that was there under another id isn't there twice");
        Check(ModInstaller.LoadIndex(prepared).Keys.Order().SequenceEqual(new[] { "both.jar", "deeper-forge.jar", "helper-forge.jar", "moves-forge.jar", "needy-forge.jar", "norecord-forge.jar", "off-forge.jar", "sk9rgfiA-forge.jar" }.Order()),
            "each is in the list, with its project");

        Console.WriteLine("Embeddium and Oculus from Forge to Fabric, where Embeddium has a file too:");
        var shaders = manager.Create("Shaders", "1.20.1", LoaderType.Forge, "47.3.0");
        void ForgeMod(string project, string id)
        {
            var bytes = Jar(id, "forge");
            File.WriteAllBytes(Path.Combine(shaders.ModsDirectory, id + ".jar"), bytes);
            catalog.Known[Hashing.Sha1Bytes(bytes)] = (project, Array.Empty<string>());
        }
        ForgeMod("sk9rgfiA", "embeddium");
        ForgeMod("GchcoXML", "oculus");
        catalog.Add("sk9rgfiA", LoaderType.Fabric, Jar("embeddium", "fabric"));
        catalog.Add("AANobbMI", LoaderType.Fabric, Jar("sodium", "fabric"));
        catalog.Add("YL57xq9U", LoaderType.Fabric, Jar("iris", "fabric"), "AANobbMI");
        catalog.Add("P7dR8mSH", LoaderType.Fabric, Jar("fabric-api", "fabric"));
        var toFabric = await migration.PlanAsync(shaders, LoaderType.Fabric, "0.16.10");
        Check(string.Join(",", toFabric.ComingAlong.Select(m => m.File!.ProjectId).Order()) == "AANobbMI,YL57xq9U", "they become Sodium and Iris, never two renderers");
        Check(toFabric.Added.Select(a => a.File.ProjectId).SequenceEqual(new[] { "P7dR8mSH" }), "and only Fabric API is added");
        Console.WriteLine("Oculus made for Rubidium, beside Sodium's stand-in:");
        var old = manager.Create("Old", "1.19.2", LoaderType.Fabric, "0.16.10");
        var (sodium, iris) = (Jar("sodium", "fabric"), Jar("iris", "fabric")); // (made once: a jar has the time in it, so a second one can have another hash)
        catalog.Known[Hashing.Sha1Bytes(sodium)] = ("AANobbMI", Array.Empty<string>());
        File.WriteAllBytes(Path.Combine(old.ModsDirectory, "sodium.jar"), sodium);
        catalog.Known[Hashing.Sha1Bytes(iris)] = ("YL57xq9U", Array.Empty<string>());
        File.WriteAllBytes(Path.Combine(old.ModsDirectory, "iris.jar"), iris);
        catalog.Add("GchcoXML", LoaderType.Forge, Jar("oculus", "forge"), "4ZqxOvjD");
        catalog.Add("4ZqxOvjD", LoaderType.Forge, Jar("rubidium", "forge"));
        var there = await migration.PlanAsync(old, LoaderType.Forge, "43.4.0");
        Check(string.Join(",", there.ComingAlong.Select(m => m.File!.ProjectId).Order()) == "GchcoXML,sk9rgfiA" && there.Added.Count == 0, "Embeddium does for it, Rubidium isn't added");

        if (OperatingSystem.IsWindows())
        {
            Console.WriteLine("A jar another program holds:");
            using (File.Open(Path.Combine(instance.ModsDirectory, "sodium.jar"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                try { InstanceVersions.SwitchLoader(instance, prepared, save); error = null; } catch (Exception ex) { error = ex; }
                Check(error is VersionFilesInUseException { PutBack: true, Item: "mods/sodium.jar" }, $"it says which ({(error as VersionFilesInUseException)?.Item ?? error?.Message})");
            }
            Check(Snapshot(instance.Directory, "loaders/") == original && instance.Config.Loader == LoaderType.Fabric && instance.Config.KeptLoaders.Count == 0, "every file and the config are as they were");
        }

        Console.WriteLine("Saving fails after the files moved:");
        try { InstanceVersions.SwitchLoader(instance, prepared, _ => throw new IOException("disk full")); error = null; } catch (Exception ex) { error = ex; }
        Check(error is IOException && Snapshot(instance.Directory, "loaders/") == original && instance.Config.InstalledVersionId is not null, "everything went back");

        Console.WriteLine("Modal cut off at every point of the swap:");
        // The instance's folder as it is on disk at each step, copied to an instance of its own
        var cut = 0;
        var points = new List<string>();
        void CutHere()
        {
            var copy = Path.Combine(paths.Instances, "cut-" + cut++);
            CopyAll(instance.Directory, copy);
            points.Add(copy);
        }
        var journal = Path.Combine(instance.Directory, "version-switch.json");
        InstanceVersions.SwitchLoader(instance, prepared, i =>
        {
            CutHere(); // all moved, not saved
            save(i);
            CutHere(); // saved, record still there
        });
        Check(!File.Exists(journal), "the switch itself finished");
        // Half of the moves: what the record names last hasn't happened yet
        var half = points[0] + "-half";
        CopyAll(points[0], half);
        var moves = ModalJson.Deserialize<System.Text.Json.Nodes.JsonObject>(File.ReadAllText(Path.Combine(half, "version-switch.json")))!["moves"]!.AsArray();
        foreach (var move in moves.Skip(moves.Count / 2).Reverse())
        {
            var (from, to) = (Path.Combine(half, move![0]!.GetValue<string>()), Path.Combine(half, move[1]!.GetValue<string>()));
            Directory.CreateDirectory(Path.GetDirectoryName(from)!);
            if (Directory.Exists(to)) Directory.Move(to, from); else File.Move(to, from);
        }
        var after = manager.LoadAll();
        Instance At(string folder) => after.Single(i => i.Directory == folder);
        Check(Snapshot(points[0]) == original && At(points[0]).Config.Loader == LoaderType.Fabric, "not saved yet: it's all put back, on Fabric");
        Check(Snapshot(half) == original && At(half).Config.Loader == LoaderType.Fabric, "half way: the same");
        Check(At(points[1]).Config.Loader == LoaderType.Forge && Snapshot(points[1], "loaders/", "version-switch", "instance.json") == Snapshot(instance.Directory, "loaders/", "instance.json")
              && !File.Exists(Path.Combine(points[1], "version-switch.json")), "saved: it stays on Forge");

        Console.WriteLine("On Forge:");
        Check(instance.Config is { Loader: LoaderType.Forge, LoaderVersion: "47.3.0", InstalledVersionId: null }, "the loader, to install at the next start");
        Check(string.Join(",", InstalledModsService.List(instance).Select(m => m.FileName).Order()) == "both.jar,deeper-forge.jar,helper-forge.jar,moves-forge.jar,needy-forge.jar,norecord-forge.jar,off-forge.jar,sk9rgfiA-forge.jar", "its mods are the Forge ones");
        Check(Snapshot(instance.GameDirectory, "mods/") == worlds, "worlds, configs, options and packs didn't move");
        var kept = instance.Config.KeptLoaders.Single();
        Check(kept is { Loader: LoaderType.Fabric, LoaderVersion: "0.16.10", GameVersion: "1.20.1" } && InstanceVersions.Measure(instance, kept).Mods == 9, "the 9 Fabric mods are kept");
        Check(Directory.GetDirectories(Path.Combine(instance.Directory, "loaders")).Length == 1, "and nothing else");
        var reloaded = manager.LoadAll().Single(i => i.Id == instance.Id);
        Check(reloaded.Config.Loader == LoaderType.Forge && reloaded.Config.KeptLoaders.Single().Key == kept.Key, "it's what instance.json says");

        Console.WriteLine("Back to Fabric, without a connection:");
        catalog.Offline = true;
        InstanceVersions.SwitchLoader(instance, kept, save);
        Check(Snapshot(instance.Directory, "loaders/", "instance.json") == string.Join("\n", original.Split('\n').Where(l => !l.StartsWith("instance.json"))), "every file as it was, the list too");
        Check(instance.Config is { Loader: LoaderType.Fabric, LoaderVersion: "0.16.10", InstalledVersionId: "fabric-loader-0.16.10-1.20.1" }, "with the Fabric it had, installed");
        var forge = instance.Config.KeptLoaders.Single();
        Check(forge.Loader == LoaderType.Forge, "the Forge mods are kept now");
        catalog.Offline = false;

        Console.WriteLine("Vanilla, there and back:");
        var none = await migration.PlanAsync(instance, LoaderType.Vanilla, null);
        InstanceVersions.SwitchLoader(instance, await migration.GatherAsync(instance, none, null, default), save);
        Check(instance.Config is { Loader: LoaderType.Vanilla, LoaderVersion: null } && !Directory.EnumerateFileSystemEntries(instance.ModsDirectory).Any() && !File.Exists(instance.ModIndexPath), "no mods, no list");
        InstanceVersions.SwitchLoader(instance, instance.Config.KeptLoaders.Single(k => k.Loader == LoaderType.Fabric), save);
        Check(InstalledModsService.List(instance).Count == 9 && instance.Config.KeptLoaders.Single().Loader == LoaderType.Forge, "Fabric again, and nothing kept from vanilla");

        Console.WriteLine("What isn't allowed:");
        instance.Config.GameVersion = "1.21.1";
        try { InstanceVersions.SwitchLoader(instance, forge, save); error = null; } catch (Exception ex) { error = ex; }
        Check(error is InvalidOperationException, "mods for another Minecraft version aren't put back");
        instance.Config.GameVersion = "1.20.1";
        var outside = new KeptLoader { Key = @"..\..\..\outside", GameVersion = "1.20.1" };
        Check(Path.GetDirectoryName(InstanceVersions.Folder(instance, outside)) == Path.Combine(instance.Directory, "loaders"), "a key from a changed instance.json can't lead out of the folder");

        Console.WriteLine("Deleting what's kept:");
        InstanceVersions.DeleteKept(instance, forge);
        save(instance);
        Check(instance.Config.KeptLoaders.Count == 0 && !Directory.Exists(Path.Combine(instance.Directory, "loaders")) && InstalledModsService.List(instance).Count == 9, "they're gone, the ones in use aren't");
    }

    /// <summary>A server's picture, and the one beside its message of the day (with one that was there before).</summary>
    private static void Icons(string temp)
    {
        Console.WriteLine("A server's icon:");
        var paths = new ModalPaths(temp);
        paths.EnsureCreated();
        var manager = new ServerManager(paths);
        var server = manager.Create("Friends", ServerSoftware.Paper, "1.21.1", 2048);
        var list = Path.Combine(server.Directory, "server-icon.png");
        var png = new byte[] { 1, 2, 3 };
        File.WriteAllText(list, "somebody's own");
        Check(ServerIcon.PathOf(server) is null && !ServerIcon.IsListed(server) && ServerIcon.HasOther(server), "none to start with, and the server's own is seen");
        ServerIcon.Set(server, png, ".PNG");
        Check(ServerIcon.PathOf(server) is { } own && File.ReadAllBytes(own).SequenceEqual(png), "chosen");
        ServerIcon.Set(server, png, ".jpg");
        Check(Directory.GetFiles(server.Directory, "modal-icon*").Length == 1, "another replaces it");
        ServerIcon.SetListIcon(server, png);
        manager.Save(server);
        server = manager.LoadAll().Single();
        Check(ServerIcon.IsListed(server) && File.ReadAllBytes(list).SequenceEqual(png), "beside the message of the day, also after a restart of Modal");
        ServerIcon.SetListIcon(server, new byte[] { 4 });
        ServerIcon.ClearListIcon(server);
        Check(File.ReadAllText(list) == "somebody's own" && !ServerIcon.IsListed(server), "turned off: the one from before is back");
        ServerIcon.SetListIcon(server, png);
        File.WriteAllText(list, "put there since");
        ServerIcon.ClearListIcon(server);
        Check(File.ReadAllText(list) == "put there since" && Directory.GetFiles(server.Directory, "server-icon-before*").Length == 1, "one put there since stays, and the first isn't lost");
        server.Config.IconFile = "server.properties";
        ServerIcon.Clear(server);
        Check(File.Exists(server.PropertiesPath), "a changed config can't have another file deleted");
    }
}
