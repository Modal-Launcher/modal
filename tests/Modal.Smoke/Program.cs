// End-to-end checks for Modal.Core against the real Mojang / loader services.
//
//   dotnet run --project tests/Modal.Smoke -- versions <mc>                 list loader versions for every loader
//   dotnet run --project tests/Modal.Smoke -- install <mc> <loader> [ver]   create + fully prepare an instance
//   dotnet run --project tests/Modal.Smoke -- boot <mc> <loader> [ver]      prepare, start with a dummy offline
//                                                                            profile, wait for the game to finish
//                                                                            loading, then close it
//   dotnet run --project tests/Modal.Smoke -- mods <mc> <loader> <query>    search Modrinth and install the top hit
//   dotnet run --project tests/Modal.Smoke -- content <mc> <type> <query>   same for ResourcePack / DataPack / Shader
//   dotnet run --project tests/Modal.Smoke -- ping <address|all|parallel>   Server List Ping (featured servers with all)
//   dotnet run --project tests/Modal.Smoke -- worldzip x                    world archive extraction (incl. zip-slip)
//   dotnet run --project tests/Modal.Smoke -- serversdat x                  write and read back servers.dat
//   dotnet run --project tests/Modal.Smoke -- security x                    path, version, backup and download checks
//   dotnet run --project tests/Modal.Smoke -- season x                      when Modal dresses up for Halloween and Christmas
//   dotnet run --project tests/Modal.Smoke -- prism x                       importing instances from Prism Launcher, on made-up ones
//   dotnet run --project tests/Modal.Smoke -- buttons x                     every view against the button rules (DESIGN-GUIDELINES.md)
//   dotnet run --project tests/Modal.Smoke -- popups x                      every pop-up against the pop-up rules (DESIGN-GUIDELINES.md)
//   dotnet run --project tests/Modal.Smoke -- leftovers <instance folder>   second copies of a mod that would go (on a copy)
//   dotnet run --project tests/Modal.Smoke -- fabricgui <mc> fabric [ver] [on|off]  Fabric's error window, blocked when Modal knows the problem
//   dotnet run --project tests/Modal.Smoke -- switch x                      switching versions with files held open
//   dotnet run --project tests/Modal.Smoke -- loadermove <x|live>           moving an instance to another mod loader, and server icons
//   dotnet run --project tests/Modal.Smoke -- linux x                       starting games on Linux, on made-up computers
//   dotnet run --project tests/Modal.Smoke -- mac x                         starting games on a Mac, on made-up ones (needs a connection)
//   dotnet run --project tests/Modal.Smoke -- match <x|live>                changing many mods of an instance at once
//   dotnet run --project tests/Modal.Smoke -- loaderswitch <mc> <loader> <from> [to]  change the loader version, prepare again
//   dotnet run --project tests/Modal.Smoke -- plugins <mc> <paper|purpur> <query>  Discover's plugin search, installed into a server folder
//
// Smoke instances are created with a "smoke-" prefix and removed afterwards.

using System.Diagnostics;
using Modal.Core;
using Modal.Core.Instances;
using Modal.Core.Java;
using Modal.Core.Launch;
using Modal.Core.Loaders;
using Modal.Core.Minecraft;
using Modal.Smoke;

var paths = ModalPaths.CreateDefault();
paths.EnsureCreated();
var manifest = new VersionManifestService(paths);
var versions = new VersionRepository(paths, manifest);
var java = new JavaRuntimeService(paths);
ILoaderProvider[] loaders =
{
    FabricLikeProvider.Fabric(), FabricLikeProvider.Quilt(), ForgeProvider.Forge(), ForgeProvider.NeoForge(),
};
var launcher = new GameLauncher(paths, versions, java, loaders);
var instances = new InstanceManager(paths);

if (args.Length < 2)
{
    Console.WriteLine("usage: versions <mc> | install <mc> <loader> [version] | boot <mc> <loader> [version]");
    return 1;
}

var command = args[0];
var mc = args[1];

if (command is "ping")
{
    // `ping <address|all>`: Server List Ping, as the Servers tab does.
    var targets = mc is "all" or "parallel" ? Modal.Core.Servers.ServerDirectory.Featured.Select(s => s.Address).ToArray() : new[] { mc };
    if (mc == "parallel")
    {
        var results = await Task.WhenAll(targets.Select(async a =>
        {
            try { var s = await Modal.Core.Servers.ServerPinger.PingAsync(a); return $"{a}: ok {s.PlayersOnline}"; }
            catch (Exception ex) { return $"{a}: FAILED {ex.GetType().Name}"; }
        }));
        foreach (var r in results) Console.WriteLine(r);
        return 0;
    }
    foreach (var address in targets)
    {
        try
        {
            var s = await Modal.Core.Servers.ServerPinger.PingAsync(address);
            Console.WriteLine($"{address,-26} {s.PlayersOnline,7}/{s.PlayersMax,-7} {s.LatencyMs,4} ms  {s.VersionName}  icon:{s.Favicon?.Length ?? 0}  motd: {s.Motd.Replace('\n', '|')}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"{address,-26} FAILED {ex.GetType().Name}: {ex.Message}");
        }
    }
    return 0;
}

if (command is "plugins")
{
    // `plugins <mc> <paper|purpur> <query>`: Discover's Plugins tab for a server, installing the top hit twice (the second
    // replaces the first, as an update does), in a throwaway server folder.
    var software = Enum.Parse<Modal.Core.Servers.ServerSoftware>(args[2], ignoreCase: true);
    var text = string.Join(' ', args.Skip(3));
    var modrinth = new Modal.Core.Mods.ModrinthClient();
    var platforms = Modal.Core.Servers.ServerPlugins.Platforms(software);
    var page = await modrinth.SearchAsync(new Modal.Core.Mods.ModSearchQuery(text, mc, null, Modal.Core.Mods.ModSort.Relevance, 0, 5,
        Modal.Core.Mods.ContentType.Plugin, null, platforms));
    Console.WriteLine($"{page.TotalHits} plugins for {software} {mc}: {string.Join(", ", page.Hits.Select(h => h.Title))}");
    if (page.Hits.Count == 0) return 3;
    var dir = Path.Combine(Path.GetTempPath(), "smoke-plugins-" + Guid.NewGuid().ToString("N")[..6]);
    Directory.CreateDirectory(dir);
    try
    {
        var server = new Modal.Core.Servers.ManagedServer(dir, new Modal.Core.Servers.ServerConfig { Name = "smoke", Software = software, GameVersion = mc });
        // The player's own jar of the same name stays as it is.
        Directory.CreateDirectory(Path.Combine(dir, "plugins"));
        var hit = page.Hits[0];
        for (var round = 1; round <= 2; round++)
        {
            var result = await Modal.Core.Servers.ServerPlugins.InstallAsync(modrinth, hit.ProjectId, server, null,
                new Progress<string>(s => Console.WriteLine("  " + s)), CancellationToken.None);
            Console.WriteLine($"round {round}: installed {string.Join(", ", result.Installed.Select(r => $"{r.Title} {r.VersionName}"))}" +
                              (result.Missing.Count > 0 ? $"; missing {string.Join(", ", result.Missing)}" : "") +
                              (result.MadeForOtherVersion ? "; made for another version" : ""));
        }
        var jars = Directory.GetFiles(Path.Combine(dir, "plugins"), "*.jar");
        Console.WriteLine($"plugins folder: {string.Join(", ", jars.Select(Path.GetFileName))}");
        var installed = Modal.Core.Servers.ServerPlugins.InstalledProjects(server);
        var ok = installed.Contains((Modal.Core.Mods.ModSource.Modrinth, hit.ProjectId))
                 && jars.Length == installed.Count; // the second round replaced, it didn't add a copy
        Console.WriteLine(ok ? "plugins: ok" : "plugins: FAILED");
        return ok ? 0 : 3;
    }
    finally
    {
        Directory.Delete(dir, recursive: true);
    }
}

if (command is "leftovers")
{
    // `leftovers <instance folder>`: on a copy of its mods and lists, which second copies of a mod would go.
    var copy = Path.Combine(Path.GetTempPath(), "smoke-leftovers");
    if (Directory.Exists(copy)) Directory.Delete(copy, recursive: true);
    Directory.CreateDirectory(Path.Combine(copy, "minecraft", "mods"));
    foreach (var list in new[] { "mods.json", "modpack-files.json" })
        if (File.Exists(Path.Combine(mc, list))) File.Copy(Path.Combine(mc, list), Path.Combine(copy, list));
    foreach (var jar in Directory.GetFiles(Path.Combine(mc, "minecraft", "mods")))
        File.Copy(jar, Path.Combine(copy, "minecraft", "mods", Path.GetFileName(jar)));
    var copied = new Instance(copy, new InstanceConfig { Name = "smoke-leftovers", GameVersion = "x" });
    var before = Directory.GetFiles(copied.ModsDirectory).Length;
    foreach (var mod in Modal.Core.Mods.InstalledModsService.RemoveLeftoverCopies(copied))
        Console.WriteLine($"removed: {mod.FileName} ({mod.DisplayName} {mod.Version})");
    Console.WriteLine($"{before} files before, {Directory.GetFiles(copied.ModsDirectory).Length} after");
    Directory.Delete(copy, recursive: true);
    return 0;
}

if (command is "terms")
{
    // `terms x`: the Terms of Use that ship with Modal, and when it asks for them. No network needed.
    var failures = TermsSmoke.Run();
    Console.WriteLine(failures == 0 ? "terms: all checks passed" : $"terms: {failures} FAILED");
    return failures == 0 ? 0 : 1;
}

if (command is "season")
{
    // `season x`: when Modal dresses up for Halloween and Christmas. No network needed.
    var failures = SeasonSmoke.Run();
    Console.WriteLine(failures == 0 ? "season: all checks passed" : $"season: {failures} FAILED");
    return failures == 0 ? 0 : 1;
}

if (command is "prism")
{
    // `prism x`: importing instances from Prism Launcher (on made-up folders in a temporary place). No network needed.
    var failures = PrismSmoke.Run();
    Console.WriteLine(failures == 0 ? "prism: all checks passed" : $"prism: {failures} FAILED");
    return failures == 0 ? 0 : 1;
}

if (command is "audit-data") return AuditDataSmoke.Run() == 0 ? 0 : 1; // `audit-data x`: what Modal keeps, at awkward moments

if (command is "audit-flows")
    return await AuditFlowsSmoke.RunAsync() == 0 ? 0 : 1; // installs, updates and undos stopped half way (offline, in a temporary folder)

if (command is "buttons")
    return Modal.Smoke.ButtonRulesSmoke.Run();

if (command is "popups")
    return Modal.Smoke.PopupRulesSmoke.Run();

if (command is "malware")
{
    // `malware x`: nothing on Modgrade's list can be downloaded, whichever way it comes in (made-up platforms and files, in
    // a temporary folder). No network needed.
    var failures = await Modal.Smoke.MalwareSmoke.RunAsync();
    Console.WriteLine(failures == 0 ? "malware: all checks passed" : $"malware: {failures} FAILED");
    return failures == 0 ? 0 : 1;
}

if (command is "screenshots")
{
    // `screenshots x`: the Screenshots page's categories. No network needed.
    var failures = ScreenshotsSmoke.Run();
    Console.WriteLine(failures == 0 ? "screenshots: all checks passed" : $"screenshots: {failures} FAILED");
    return failures == 0 ? 0 : 1;
}

if (command is "security")
{
    // `security x`: the checks on what comes from outside (modpacks, archives, servers, links). No network needed.
    var failures = SecuritySmoke.Run();
    Console.WriteLine(failures == 0 ? "security: all checks passed" : $"security: {failures} FAILED");
    return failures == 0 ? 0 : 1;
}

// `audit-security x`: the holes found in the audit before 2.0 stay closed (in a temporary folder). No network needed.
if (command is "audit-security") return AuditSecuritySmoke.Run() == 0 ? 0 : 1;

if (command is "integrity-instances")
{
    // `integrity-instances x`: instances, skins, accounts and Modal's own files never lost or damaged (in a temporary folder).
    var failures = IntegrityInstancesSmoke.Run();
    Console.WriteLine(failures == 0 ? "integrity-instances: all checks passed" : $"integrity-instances: {failures} FAILED");
    return failures == 0 ? 0 : 1;
}

if (command is "integrity-worlds")
{
    // `integrity-worlds x`: worlds, servers.dat, server.properties, server backups and game configs never damaged (in a temporary folder).
    return IntegrityWorldsSmoke.Run() == 0 ? 0 : 1;
}

if (command is "integrity-mods")
{
    // `integrity-mods x`: mods, packs and modpack updates never lost or damaged (offline, in a temporary folder).
    var failures = IntegrityModsSmoke.Run();
    Console.WriteLine(failures == 0 ? "integrity-mods: all checks passed" : $"integrity-mods: {failures} FAILED");
    return failures == 0 ? 0 : 1;
}

if (command is "modules")
{
    // `modules x`: reading .modalmodule files, adding and removing them, and the sandbox holding (in a temporary folder).
    var failures = ModulesSmoke.Run();
    Console.WriteLine(failures == 0 ? "modules: all checks passed" : $"modules: {failures} FAILED");
    return failures == 0 ? 0 : 1;
}

if (command is "compare")
{
    // `compare x`: what differs between a friend's list and an instance's own mods. No network needed.
    var failures = ListCompareSmoke.Run();
    Console.WriteLine(failures == 0 ? "compare: all checks passed" : $"compare: {failures} FAILED");
    return failures == 0 ? 0 : 1;
}

if (command is "sync")
{
    // `sync x`: Settings › Sync on real folders and links (in a temporary folder). No network needed.
    var failures = SyncSmoke.Run();
    Console.WriteLine(failures == 0 ? "sync: all checks passed" : $"sync: {failures} FAILED");
    return failures == 0 ? 0 : 1;
}

if (command is "repair")
{
    // `repair <instance folder>`: what the next start puts right in it (InstanceVersions.Repair). Changes the folder:
    // point it at a copy.
    var config = Modal.Core.Util.ModalJson.Deserialize<InstanceConfig>(File.ReadAllText(Path.Combine(mc, "instance.json")))!;
    var repaired = new Instance(mc, config);
    string Count(string folder) => Directory.Exists(folder) ? $"{Directory.GetFileSystemEntries(folder).Length}" : "none";
    void Show(string when)
    {
        Console.WriteLine($"{when}: game folder {Count(repaired.GameDirectory)} items, mods {Count(repaired.ModsDirectory)}, saves {Count(Path.Combine(repaired.GameDirectory, "saves"))}");
        foreach (var folder in Directory.Exists(Path.Combine(mc, "versions")) ? Directory.GetDirectories(Path.Combine(mc, "versions")) : Array.Empty<string>())
            Console.WriteLine($"  versions/{Path.GetFileName(folder)}: {Count(Path.Combine(folder, "minecraft"))} items");
    }
    Show("before");
    InstanceVersions.Repair(repaired);
    Show("after");
    return 0;
}

if (command is "loadermove")
{
    // `loadermove x`: moving an instance to another loader, with made-up platforms; `loadermove live` with Modrinth itself
    var failures = mc == "live" ? await LoaderMoveSmoke.LiveAsync() : await LoaderMoveSmoke.RunAsync();
    Console.WriteLine(failures == 0 ? "LOADERMOVE OK" : $"LOADERMOVE FAILED ({failures})");
    return failures == 0 ? 0 : 1;
}

if (command is "sync-server")
{
    // `sync-server http://127.0.0.1:8787`: the sync server itself ("npm run dev" in sync/)
    return await SyncServerSmoke.RunAsync(mc);
}

if (command is "share")
{
    // `share x`: sharing a list of mods, against tampering, junk and a server that isn't honest. No network needed.
    // `share vectors`: makes the launcher's fixed example in sync/test/vectors.json anew
    if (mc == "vectors") { ShareSmoke.WriteVectors(); return 0; }
    var failures = await ShareSmoke.RunAsync();
    Console.WriteLine(failures == 0 ? "share: all checks passed" : $"share: {failures} FAILED");
    return failures == 0 ? 0 : 1;
}

if (command is "mac")
{
    // `mac x`: how games are started on a Mac, on made-up ones (runs on any system), with Mojang's real files.
    var failures = await Modal.Smoke.MacSmoke.RunAsync();
    Console.WriteLine(failures == 0 ? "mac: all checks passed" : $"mac: {failures} FAILED");
    return failures == 0 ? 0 : 1;
}

if (command is "linux")
{
    // `linux x`: how games are started on Linux, on made-up computers (runs on any system). No network needed.
    var failures = await LinuxSmoke.RunAsync();
    Console.WriteLine(failures == 0 ? "linux: all checks passed" : $"linux: {failures} FAILED");
    return failures == 0 ? 0 : 1;
}

if (command is "match")
{
    // `match x`: changing many mods at once, with made-up platforms; `match live` with Modrinth itself
    var failures = mc == "live" ? await ModMatchSmoke.LiveAsync() : await ModMatchSmoke.RunAsync();
    Console.WriteLine(failures == 0 ? "match: all checks passed" : $"match: {failures} FAILED");
    return failures == 0 ? 0 : 1;
}

if (command is "switch")
{
    // `switch x`: moving between an instance's versions with its folder held open, a file locked, Modal closed half way,
    // and what an older Modal left after a failed switch (in a temporary folder). No network needed.
    var failures = VersionsSmoke.Run();
    Console.WriteLine(failures == 0 ? "switch: all checks passed" : $"switch: {failures} FAILED");
    return failures == 0 ? 0 : 1;
}

if (command is "modpick")
{
    // `modpick x`: which version Install picks for a modpack (ModpackInstaller.PickForInstall). No network needed.
    var failures = 0;
    Modal.Core.Mods.ProjectVersion V(string id, string channel, int day, params string[] minecraft) =>
        new(id, id, channel, minecraft, new[] { "fabric" }, new DateTimeOffset(2026, 12, day, 12, 0, 0, TimeSpan.Zero), 0, id + ".mrpack", 0);
    void Expect(string what, string? want, params Modal.Core.Mods.ProjectVersion[] versions)
    {
        var got = Modal.Core.Mods.ModpackInstaller.PickForInstall(versions)?.Id;
        var ok = got == want;
        if (!ok) failures++;
        Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {what}: {got ?? "(none)"}{(ok ? "" : $", wanted {want ?? "(none)"}")}");
    }
    Expect("a fix for an older Minecraft, uploaded last, doesn't win", "b",
        V("a", "release", 18, "1.20.1"), V("b", "release", 10, "1.21.1"), V("c", "release", 5, "1.21.1"));
    Expect("26.1 counts as newer than 1.21.11", "new",
        V("old", "release", 18, "1.21.11"), V("new", "release", 12, "26.1"));
    Expect("1.21.10 counts as newer than 1.21.9", "ten",
        V("nine", "release", 18, "1.21.9"), V("ten", "release", 3, "1.21.10"));
    Expect("a beta for a newer Minecraft doesn't beat the releases", "rel",
        V("beta", "beta", 18, "26.2"), V("rel", "release", 2, "26.1"));
    Expect("a pack with only betas still installs", "b2",
        V("b1", "beta", 1, "26.1"), V("b2", "beta", 9, "26.1"));
    Expect("a snapshot doesn't count as the newest Minecraft", "rel",
        V("snap", "release", 18, "26.2-snapshot-3"), V("rel", "release", 2, "26.1.2"));
    Expect("a version for several Minecraft versions counts for its newest", "multi",
        V("only", "release", 18, "1.21.4"), V("multi", "release", 1, "1.21.1", "1.21.5"));
    Expect("no versions, nothing to install", null);
    Console.WriteLine(failures == 0 ? "modpick: all checks passed" : $"modpick: {failures} FAILED");
    return failures == 0 ? 0 : 1;
}

if (command is "content")
{
    // `content <mc> <ResourcePack|DataPack|Shader> <query>`: searches Modrinth for the type and installs the
    // top hit into a throwaway vanilla instance (data packs into a fake world), then lists and removes it.
    var type = Enum.Parse<Modal.Core.Mods.ContentType>(args[2], ignoreCase: true);
    var modrinth = new Modal.Core.Mods.ModrinthClient();
    var installer = new Modal.Core.Mods.ModInstaller(new Modal.Core.Mods.IModProvider[] { modrinth });
    var page = await modrinth.SearchAsync(new Modal.Core.Mods.ModSearchQuery(args.Length > 3 ? args[3] : "", mc, null,
        Modal.Core.Mods.ModSort.Relevance, 0, 5, type));
    Console.WriteLine($"{page.TotalHits} {type} hits for {mc}: " + string.Join(", ", page.Hits.Select(h => h.Title)));
    var hit = page.Hits.First();
    var contentInstance = instances.Create("smoke-content", mc, LoaderType.Vanilla, null);
    try
    {
        string? world = null;
        if (type == Modal.Core.Mods.ContentType.DataPack)
        {
            world = "Smoke World";
            Directory.CreateDirectory(Path.Combine(contentInstance.SavesDirectory, world));
            File.WriteAllBytes(Path.Combine(contentInstance.SavesDirectory, world, "level.dat"), new byte[] { 0 });
        }
        var result = await installer.InstallAsync(hit.Source, hit.ProjectId, contentInstance, type, world,
            new Progress<string>(s => Console.WriteLine("  " + s)), CancellationToken.None);
        Console.WriteLine($"installed {hit.Title} -> {result.InstalledPath} (other version: {result.MadeForOtherVersion})");
        var listed = Modal.Core.Mods.InstanceContentService.List(contentInstance, type);
        Console.WriteLine("listed: " + string.Join(", ", listed.Select(c => $"{c.Name} [{c.Record?.Source}]")));
        Console.WriteLine("known installed: " + Modal.Core.Mods.ModInstaller.InstalledProjects(contentInstance, type).Contains((hit.Source, hit.ProjectId)));
        Modal.Core.Mods.InstanceContentService.Delete(contentInstance, listed[0]);
        Console.WriteLine("after delete: " + Modal.Core.Mods.InstanceContentService.List(contentInstance, type).Count);
    }
    finally
    {
        instances.Delete(contentInstance);
    }
    return 0;
}

if (command is "worldzip")
{
    // `worldzip x`: world archive extraction, including a wrapping folder and a zip-slip entry.
    var temp = Path.Combine(Path.GetTempPath(), "modal-worldzip-" + Guid.NewGuid().ToString("N")[..6]);
    Directory.CreateDirectory(temp);
    var zipPath = Path.Combine(temp, "w.zip");
    using (var zip = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Create))
    {
        void Entry(string name, string text)
        {
            using var w = new StreamWriter(zip.CreateEntry(name).Open());
            w.Write(text);
        }
        Entry("Skyblock Classic/level.dat", "x");
        Entry("Skyblock Classic/region/r.0.0.mca", "x");
        Entry("Skyblock Classic/../../evil.txt", "x");
        Entry("readme.txt", "x");
    }
    var saves = Path.Combine(temp, "saves");
    Directory.CreateDirectory(saves);
    var first = Modal.Core.Mods.ModInstaller.ExtractWorld(zipPath, saves, "Fallback");
    var second = Modal.Core.Mods.ModInstaller.ExtractWorld(zipPath, saves, "Fallback");
    Console.WriteLine($"extracted: '{first}', '{second}'");
    Console.WriteLine("files: " + string.Join(", ", Directory.EnumerateFiles(temp, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(temp, f))));
    Directory.Delete(temp, true);
    return 0;
}

if (command is "serversdat")
{
    // `serversdat x`: adds servers to an instance's servers.dat and reads them back.
    var serversInstance = instances.Create("smoke-servers", "1.21.1", LoaderType.Vanilla, null);
    try
    {
        Console.WriteLine("add hypixel: " + Modal.Core.Servers.ServerDirectory.Add(serversInstance, "Hypixel", "mc.hypixel.net", new byte[] { 1, 2, 3 }));
        Console.WriteLine("add cubecraft: " + Modal.Core.Servers.ServerDirectory.Add(serversInstance, "CubeCraft", "play.cubecraft.net"));
        Console.WriteLine("add hypixel again: " + Modal.Core.Servers.ServerDirectory.Add(serversInstance, "Hypixel", "MC.HYPIXEL.NET"));
        Console.WriteLine("list: " + string.Join(", ", Modal.Core.Servers.ServerDirectory.List(serversInstance).Select(s => $"{s.Name}={s.Address}")));
        Console.WriteLine("bytes: " + Convert.ToHexString(File.ReadAllBytes(Modal.Core.Servers.ServerDirectory.ServersFile(serversInstance)))[..80]);
    }
    finally
    {
        instances.Delete(serversInstance);
    }
    return 0;
}

if (command == "versions")
{
    foreach (var l in loaders)
    {
        var list = await l.GetVersionsAsync(mc);
        Console.WriteLine($"{l.Type,-9} {list.Count,4} versions; recommended: {list.FirstOrDefault(v => v.Recommended)?.Version ?? "-"}; newest: {list.FirstOrDefault()?.Version ?? "-"}");
    }
    return 0;
}

if (command is "auth")
{
    // `auth <client-id>`: starts a device-code sign-in and prints the code (or the friendly error).
    var auth = new Modal.Core.Auth.MicrosoftAuthService(() => mc);
    try
    {
        var info = await auth.StartDeviceCodeAsync(CancellationToken.None);
        Console.WriteLine($"Go to {info.VerificationUri} and enter {info.UserCode}");
    }
    catch (Modal.Core.Auth.AuthException ex)
    {
        Console.WriteLine("AuthException: " + ex.Message);
    }
    return 0;
}

if (command is "authloop")
{
    // `authloop <client-id>`: runs the browser flow, but instead of a browser we call the loopback
    // redirect ourselves (as Microsoft would after sign-in) and check what the listener returns.
    var auth = new Modal.Core.Auth.MicrosoftAuthService(() => mc);
    try
    {
        await auth.SignInWithBrowserAsync(uri =>
        {
            var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
            var redirect = query["redirect_uri"]!;
            var state = query["state"]!;
            _ = Task.Run(async () =>
            {
                using var http = new HttpClient();
                Console.WriteLine($"favicon: {(int)(await http.GetAsync(redirect + "/favicon.ico")).StatusCode}");
                var page = await http.GetStringAsync($"{redirect}/?code=fake-code&state={state}");
                Console.WriteLine("callback page title: " + System.Text.RegularExpressions.Regex.Match(page, "<title>(.*?)</title>").Groups[1].Value);
            });
        }, new CancellationTokenSource(TimeSpan.FromSeconds(30)).Token);
    }
    catch (Modal.Core.Auth.AuthException ex)
    {
        Console.WriteLine("token exchange (expected to fail with a fake code): " + ex.Message);
    }
    return 0;
}

if (command is "skin")
{
    // `skin <username>`: fetches a player's public skin the way the Skins tab's import does.
    try
    {
        var skin = await Modal.Core.Skins.SkinService.GetPlayerSkinAsync(mc, CancellationToken.None);
        Console.WriteLine($"{skin.Name}: {skin.Png.Length} bytes, model {skin.Model}, valid: {Modal.Core.Skins.SkinLibrary.Validate(skin.Png) ?? "yes"}");
    }
    catch (Exception ex)
    {
        Console.WriteLine($"{ex.GetType().Name}: {ex.Message}");
    }
    return 0;
}

if (command is "mods")
{
    return await ModsSmoke.RunAsync(paths, instances, mc, Enum.Parse<LoaderType>(args[2], true), args[3]);
}

var loader = Enum.Parse<LoaderType>(args[2], ignoreCase: true);
string? loaderVersion = args.Length > 3 ? args[3] : null;
if (loader != LoaderType.Vanilla && loaderVersion is null)
{
    var list = await loaders.First(l => l.Type == loader).GetVersionsAsync(mc);
    loaderVersion = (list.FirstOrDefault(v => v.Recommended) ?? list.FirstOrDefault())?.Version
                    ?? throw new InvalidOperationException($"No {loader} versions for {mc}");
}

var instance = instances.Create($"smoke-{mc}-{loader}", mc, loader, loaderVersion);
Console.WriteLine($"Instance {instance.Id}: {mc} {loader} {loaderVersion}");
// MODAL_SMOKE_SANDBOX: the modal-sandbox helper to start the game through (Settings › Game › Sandbox the game).
var defaults = new LaunchDefaults
{
    MemoryMb = 3072, ClientId = Guid.NewGuid().ToString("N"),
    Sandbox = Environment.GetEnvironmentVariable("MODAL_SMOKE_SANDBOX") is { Length: > 0 },
    SandboxHelper = Environment.GetEnvironmentVariable("MODAL_SMOKE_SANDBOX") is { Length: > 0 } helper ? helper : null,
    // MODAL_SMOKE_LINUX: Settings › Linux, as settings.json has it ({"Zink":true}).
    Linux = Environment.GetEnvironmentVariable("MODAL_SMOKE_LINUX") is { Length: > 0 } linux
        ? System.Text.Json.JsonSerializer.Deserialize<Modal.Core.Linux.LinuxOptions>(linux,
            new System.Text.Json.JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } })!
        : new(),
};

try
{
    var sw = Stopwatch.StartNew();
    string lastStage = "";
    var progress = new SyncProgress<LaunchProgress>(p =>
    {
        if (p.Stage != lastStage)
        {
            Console.WriteLine($"  [{sw.Elapsed:mm\\:ss}] {p.Stage} {p.Detail}");
            lastStage = p.Stage;
        }
    });
    if (command == "fabricgui") Modal.Smoke.FabricGuiSmoke.AddModNeedingFabricApi(instance);
    var prepared = await launcher.PrepareAsync(instance, defaults, progress, line => { }, CancellationToken.None);
    instances.Save(instance);
    Console.WriteLine($"Prepared {prepared.Version.Id} in {sw.Elapsed:mm\\:ss}; java {prepared.Java.ExecutablePath} ({prepared.Java.MajorVersion}); {prepared.Classpath.Count} classpath entries");

    if (command == "fabricgui")
        return await Modal.Smoke.FabricGuiSmoke.RunAsync(launcher, prepared, instance, defaults, on: args.Length < 5 || args[4] != "off");
    if (command == "loaderswitch")
    {
        // What the instance's Settings › loader version does: another version, installed by the next prepare.
        var to = args.Length > 4 ? args[4]
            : (await loaders.First(l => l.Type == loader).GetVersionsAsync(mc)).FirstOrDefault(v => v.Stable && v.Version != loaderVersion)?.Version
              ?? throw new InvalidOperationException($"No other {loader} version for {mc}");
        var before = instance.Config.InstalledVersionId;
        instance.Config.LoaderVersion = to;
        instance.Config.InstalledVersionId = null;
        instances.Save(instance);
        var again = await launcher.PrepareAsync(instance, defaults, progress, line => { }, CancellationToken.None);
        var ok = again.Version.Id.Contains(to, StringComparison.Ordinal) && again.Version.Id != before
                 && again.Classpath.Any(c => c.Contains(to, StringComparison.Ordinal));
        Console.WriteLine($"Switched {before} -> {again.Version.Id}: {(ok ? "ok" : "FAILED")}");
        return ok ? 0 : 3;
    }
    if (command != "boot") return 0;

    var account = new LaunchAccount("ModalSmoke", Guid.NewGuid().ToString("N"), "0", "0", "legacy");
    var session = launcher.Start(prepared, account, defaults);
    var ready = new TaskCompletionSource<string>();
    var tail = new Queue<string>();
    var dump = Environment.GetEnvironmentVariable("MODAL_SMOKE_LOG");
    // MODAL_SMOKE_UNTIL: wait for this line instead (to get further into loading, e.g. "Sound engine started").
    var until = Environment.GetEnvironmentVariable("MODAL_SMOKE_UNTIL");
    session.LogReceived += line =>
    {
        if (dump is not null) lock (tail) File.AppendAllText(dump, $"{line.Level}|{line.Text}{Environment.NewLine}");
        lock (tail) { tail.Enqueue(line.Text); if (tail.Count > 40) tail.Dequeue(); }
        // These appear once the game window is up and resources are loading.
        if (until is { Length: > 0 } ? line.Text.Contains(until) :
            line.Text.Contains("Backend library:") || line.Text.Contains("Sound engine started") ||
            line.Text.Contains("Created: ") || line.Text.Contains("Reloading ResourceManager"))
            ready.TrySetResult(line.Text);
    };
    session.Exited += s => ready.TrySetResult($"EXITED with code {s.ExitCode}");

    var finished = await Task.WhenAny(ready.Task, Task.Delay(TimeSpan.FromMinutes(4)));
    var result = finished == ready.Task ? ready.Task.Result : "TIMEOUT";
    // MODAL_SMOKE_HOLD: seconds to leave the game open, to look at it from outside.
    if (int.TryParse(Environment.GetEnvironmentVariable("MODAL_SMOKE_HOLD"), out var hold) && !result.StartsWith("EXITED"))
    {
        Console.WriteLine("Up: " + result);
        await Task.Delay(TimeSpan.FromSeconds(hold));
    }
    session.Kill();
    Console.WriteLine($"Boot result after {sw.Elapsed:mm\\:ss}: {result}");
    if (!result.StartsWith("EXITED") && result != "TIMEOUT") return 0;

    Console.WriteLine("---- last log lines ----");
    lock (tail) foreach (var l in tail) Console.WriteLine(l);
    return 2;
}
finally
{
    await Task.Delay(1500);
    try { instances.Delete(instance); } catch (Exception ex) { Console.WriteLine("cleanup: " + ex.Message); }
}

/// <summary>IProgress that runs inline (console apps have no synchronization context).</summary>
sealed class SyncProgress<T>(Action<T> action) : IProgress<T>
{
    public void Report(T value) => action(value);
}
