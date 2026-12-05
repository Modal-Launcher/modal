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
//   dotnet run --project tests/Modal.Smoke -- leftovers <instance folder>   second copies of a mod that would go (on a copy)
//   dotnet run --project tests/Modal.Smoke -- switch x                      switching versions with files held open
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

if (command is "security")
{
    // `security x`: the checks on what comes from outside (modpacks, archives, servers, links). No network needed.
    var failures = SecuritySmoke.Run();
    Console.WriteLine(failures == 0 ? "security: all checks passed" : $"security: {failures} FAILED");
    return failures == 0 ? 0 : 1;
}

if (command is "modules")
{
    // `modules x`: reading .modalmodule files, adding and removing them, and the sandbox holding (in a temporary folder).
    var failures = ModulesSmoke.Run();
    Console.WriteLine(failures == 0 ? "modules: all checks passed" : $"modules: {failures} FAILED");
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

if (command is "switch")
{
    // `switch x`: moving between an instance's versions with its folder held open, a file locked, Modal closed half way,
    // and what an older Modal left after a failed switch (in a temporary folder). No network needed.
    var failures = VersionsSmoke.Run();
    Console.WriteLine(failures == 0 ? "switch: all checks passed" : $"switch: {failures} FAILED");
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

if (command is "authwindow")
{
    // `authwindow <client-id> [rejectCount]`: runs the sign-in-window flow with a simulated window.
    // The first <rejectCount> attempts show Microsoft's "redirect_uri is not valid" page; the next
    // returns a fake code, which Microsoft then rejects during the token exchange.
    var auth = new Modal.Core.Auth.MicrosoftAuthService(() => mc);
    var rejects = args.Length > 2 ? int.Parse(args[2]) : 1;
    Console.WriteLine($"kind: {Modal.Core.Auth.MicrosoftClientIds.GetKind(mc)}");
    try
    {
        var (_, used) = await auth.SignInWithWindowAsync(new FakeWindow(rejects), null, CancellationToken.None);
        Console.WriteLine("worked with " + used);
    }
    catch (Modal.Core.Auth.AuthException ex)
    {
        Console.WriteLine("result: " + ex.Message);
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
    var prepared = await launcher.PrepareAsync(instance, defaults, progress, line => { }, CancellationToken.None);
    instances.Save(instance);
    Console.WriteLine($"Prepared {prepared.Version.Id} in {sw.Elapsed:mm\\:ss}; java {prepared.Java.ExecutablePath} ({prepared.Java.MajorVersion}); {prepared.Classpath.Count} classpath entries");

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

/// <summary>Pretends to be the sign-in window: rejects the first N redirect addresses, then "signs in".</summary>
sealed class FakeWindow(int rejects) : Modal.Core.Auth.IAuthWindow
{
    private int _attempt;

    public Task<Modal.Core.Auth.AuthWindowResult> NavigateAsync(Uri request, Uri redirect, CancellationToken ct)
    {
        _attempt++;
        var query = System.Web.HttpUtility.ParseQueryString(request.Query);
        Console.WriteLine($"  attempt {_attempt}: {request.GetLeftPart(UriPartial.Path)} redirect={query["redirect_uri"]} scope='{query["scope"]}' pkce={query["code_challenge"] is not null}");
        if (_attempt <= rejects)
        {
            var page = "We're unable to complete your request\ninvalid_request: The provided value for the input parameter 'redirect_uri' is not valid. The expected value is a URI which matches a redirect URI registered for this client application.";
            Console.WriteLine($"    page recognised as redirect rejection: {Modal.Core.Auth.MicrosoftAuthService.IsRedirectRejectedPage(page)}");
            return Task.FromResult(new Modal.Core.Auth.AuthWindowResult(Modal.Core.Auth.AuthWindowOutcome.RedirectRejected, PageText: page));
        }
        var callback = new Uri($"{redirect.ToString().TrimEnd('/')}/?code=fake-code&state={query["state"]}");
        return Task.FromResult(new Modal.Core.Auth.AuthWindowResult(Modal.Core.Auth.AuthWindowOutcome.Callback, callback));
    }
}

/// <summary>IProgress that runs inline (console apps have no synchronization context).</summary>
sealed class SyncProgress<T>(Action<T> action) : IProgress<T>
{
    public void Report(T value) => action(value);
}
