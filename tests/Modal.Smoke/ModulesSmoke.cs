using System.IO.Compression;
using System.Text;
using Modal.Core;
using Modal.Core.Modules;

namespace Modal.Smoke;

/// <summary>
/// Settings › Modules without a window: .modalmodule files read (and turned down, in words), added and removed, and
/// scripts in the sandbox: what they can reach, what they can't, and that one misbehaving is stopped.
/// </summary>
internal static class ModulesSmoke
{
    private static int _failures;

    public static int Run()
    {
        _failures = 0;
        var temp = Path.Combine(Path.GetTempPath(), "modal-modules-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(temp);
        try
        {
            Packages(temp);
            Sandbox(temp);
            Api2(temp);
            Api3(temp);
            Api4();
            ModulesReachSmoke.Run(temp, Check);
            Signatures(temp);
            Library();
            Consent();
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

    private const string GoodManifest = """
        { "id": "dev.test.sample", "name": "Sample", "version": "1.0.0", "author": "tester", "api": 1, "main": "main.js",
          "permissions": ["events", "notify", "storage", "home.card"],
          "options": [ { "key": "mode", "label": "Mode", "type": "choice", "choices": ["Calm", "Loud"], "default": "Loud" },
                       { "key": "on", "label": "On", "type": "toggle", "default": true } ] }
        """;

    private static string Zip(string dir, string name, params (string Name, string Text)[] entries)
    {
        var path = Path.Combine(dir, name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (entryName, text) in entries)
        {
            using var stream = zip.CreateEntry(entryName).Open();
            stream.Write(Encoding.UTF8.GetBytes(text));
        }
        return path;
    }

    /// <summary>
    /// Verified without a copy: a module signed with a key verifies, and stops verifying when one character of its code
    /// or its module.json changes or with another key; Modal keeps the module.json exactly as it came, so a signature
    /// holds through its own copy and through later Modals that read more out of the file.
    /// </summary>
    /// <summary>modules/library.json, which Discover reads: only as Modal signed it, and only what this Modal can run.</summary>
    private static void Library()
    {
        Console.WriteLine("the library");
        using var key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        using var other = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        var keys = new Dictionary<string, string> { ["test-1"] = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()) };
        static System.Text.Json.Nodes.JsonObject Item(string id, string version, int api = 4, string? file = null, string permission = "notify") => new()
        {
            ["module"] = System.Text.Json.Nodes.JsonNode.Parse($$"""{ "id": "{{id}}", "name": "É \"x\" 模", "version": "{{version}}", "api": {{api}}, "permissions": ["{{permission}}"] }"""),
            ["tags"] = new System.Text.Json.Nodes.JsonArray("One", "Two"),
            ["file"] = file ?? $"{id}-{version}.modalmodule",
            ["fingerprint"] = new string('a', 64),
        };
        System.Text.Json.Nodes.JsonObject Made(params System.Text.Json.Nodes.JsonObject[] items) => new()
        {
            ["modules"] = new System.Text.Json.Nodes.JsonArray(items), ["removed"] = new System.Text.Json.Nodes.JsonArray("app.modal.old"), ["later"] = 1.50,
        };
        var text = ModuleLibrary.Sign(Made(Item("dev.a.one", "1.2.0"), Item("dev.a.one", "1.10.0"), Item("dev.a.one", "2.0.0", api: 99), Item("dev.a.two", "1.0.0", file: "https://example.com/two.modalmodule"),
            Item("dev.a.bad", "1.0.0", file: "../x.modalmodule"), Item("dev.a.http", "1.0.0", file: "http://example.com/x.modalmodule"), Item("dev.a.new", "1.0.0", permission: "from.the.future")), key, "test-1");
        var read = ModuleLibrary.Read(text, keys);
        Check(read is { Modules.Count: 2 } && read.Removed.Contains("app.modal.old") && DateTimeOffset.UtcNow - read.Issued < TimeSpan.FromMinutes(1), "a signed library reads");
        Check(read!.Modules[0].Manifest.Version == "1.10.0", "the newest version this Modal can run, not one made for a newer Modal");
        Check(read.Modules.All(m => m.Manifest.Id is "dev.a.one" or "dev.a.two"), "a file outside its folder, http:// or an unknown permission: left out");
        var at = new Uri("https://raw.githubusercontent.com/a/b/main/modules/library.json");
        Check(read.Modules[0].Address(at).AbsoluteUri == "https://raw.githubusercontent.com/a/b/main/modules/dev.a.one-1.10.0.modalmodule"
            && read.Modules[1].Address(at).AbsoluteUri == "https://example.com/two.modalmodule", "files beside it, or at their author's");
        Check(ModuleLibrary.Read(text.Replace("\n", "\r\n"), keys) is not null && ModuleLibrary.Read("\uFEFF" + System.Text.Json.Nodes.JsonNode.Parse(text)!.ToJsonString(), keys) is not null, "line endings and spacing don't matter");
        foreach (var (what, changed) in new[]
        {
            ("a version", text.Replace("1.10.0", "1.11.0")), ("a fingerprint", text.Replace(new string('a', 64), new string('b', 64))), ("an address", text.Replace("example.com/two", "example.org/two")),
            ("the date", text.Replace("\"issued\": \"2", "\"issued\": \"3")), ("what this Modal doesn't know", text.Replace("1.5", "1.6")), ("a removed one", text.Replace("app.modal.old", "app.modal.gallery")),
            ("a name added twice", text.Replace("\"later\"", "\"removed\": [], \"later\"")), ("something added", text.Replace("\"later\"", "\"more\": 1, \"later\"")),
        })
            Check(changed != text && ModuleLibrary.Read(changed, keys) is null, $"{what} changed: not Modal's any more");
        Check(ModuleLibrary.Read(ModuleLibrary.Sign(Made(Item("dev.a.one", "1.0.0")), other, "test-1"), keys) is null
            && ModuleLibrary.Read(ModuleLibrary.Sign(Made(Item("dev.a.one", "1.0.0")), key, "test-2"), keys) is null, "signed with another key: refused");
        Check(new[] { "", "[]", "{}", "404: Not Found", "{\"key\":\"test-1\",\"signature\":\"zz\"}", "null" }.All(x => ModuleLibrary.Read(x, keys) is null), "anything else: refused, quietly");
    }

    private static void Signatures(string temp)
    {
        Console.WriteLine("signatures");
        using var key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        using var other = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        var keys = new Dictionary<string, string> { ["test-1"] = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()) };
        var code = "modal.log('hello');";
        // Written by hand, with a field this Modal doesn't know (as one made for a later Modal might have)
        var json = GoodManifest.Replace("\"api\": 1,", "\"api\": 1,  \"futureField\": { \"x\": 1 },");
        ModuleSource Made(string manifestJson, string main, string? signature = null, params (string Name, string Text)[] files) =>
            new(ModuleManifest.Parse(manifestJson), main, Signature: signature) { ManifestJson = manifestJson, Files = files.Select(x => new KeyValuePair<string, byte[]>(x.Name, Encoding.UTF8.GetBytes(x.Text))).ToList() };
        var sig = ModuleSignature.Sign(Made(json, code), key, "test-1");
        bool Fits(string manifestJson, string main, string? signature) => ModuleSignature.Verify(Made(manifestJson, main, signature), keys);
        Check(Fits(json, code, sig), "a signed module verifies");
        Check(!Fits(json, code + " ", sig), "one more character of code and it doesn't");
        Check(!Fits(json.Replace("\"home.card\"]", "\"home.card\", \"logs\"]"), code, sig), "a permission added to module.json and it doesn't");
        Check(!Fits(json.Replace("  ", " "), code, sig), "a space taken out of module.json and it doesn't (the file is signed as it is)");
        var forged = ModuleSignature.Sign(Made(json, code), other, "test-1");
        Check(!Fits(json, code, forged), "signed with a key Modal doesn't have: not verified");
        Check(!Fits(json, code, sig.Replace("test-1", "test-2")), "naming a key Modal doesn't have: not verified");
        Check(!Fits(json, code, "{ not json") && !Fits(json, code, null), "a broken or missing module.sig is simply unsigned");
        // What this Modal reads out of the file doesn't come into it: a later Modal reading more stays in agreement
        Check(!Fits(Modal.Core.Util.ModalJson.Serialize(ModuleManifest.Parse(json)), code, sig),
            "Modal's own reading of module.json isn't what's signed (so a later Modal can read it differently)");
        // Every file it brings is signed too
        var withFiles = json.Replace("\"api\": 1,", "\"api\": 1, \"files\": [\"lib/a.js\", \"notes.txt\"],");
        var filesSig = ModuleSignature.Sign(Made(withFiles, code, null, ("lib/a.js", "1"), ("notes.txt", "n")), key, "test-1");
        Check(ModuleSignature.Verify(Made(withFiles, code, filesSig, ("lib/a.js", "1"), ("notes.txt", "n")), keys), "a module with other files verifies");
        Check(!ModuleSignature.Verify(Made(withFiles, code, filesSig, ("lib/a.js", "2"), ("notes.txt", "n")), keys)
            && !ModuleSignature.Verify(Made(withFiles, code, filesSig, ("lib/a.js", "1")), keys), "one of them changed or left out, and it doesn't");

        // Through a package, and through Modal's own copy of it: the file kept exactly as it came
        var package = Zip(temp, "signed.modalmodule", ("module.json", json), ("main.js", code), (ModuleSignature.FileName, sig));
        var read = ModuleStore.ReadPackage(package);
        Check(read.Signature == sig && read.ManifestJson == json && ModuleSignature.Verify(read, keys), "module.json and module.sig read from a package, verified");
        var paths = new ModalPaths(Path.Combine(temp, "sig-store"));
        paths.EnsureCreated();
        var store = new ModuleStore(paths);
        store.Install(read);
        var kept = store.LoadAll().Single(m => m.Manifest.Id == read.Manifest.Id);
        var onDisk = File.ReadAllText(Path.Combine(paths.Root, "modules", read.Manifest.Id, "module.json"));
        Check(onDisk == json && onDisk.Contains("futureField"), "Modal's copy is the module.json as it came, its unknown field and spacing kept");
        Check(kept.Signature == sig && ModuleSignature.Verify(kept, keys) && kept.Fingerprint == read.Fingerprint,
            "Modal's copy keeps its signature, still verified, same fingerprint");
        Check(!ModuleSignature.Verify(new ModuleSource(read.Manifest, code, Signature: sig), keys), "a module made in code (no file) can't pass as signed");

        // Withdrawn: a genuine list counts, a changed one doesn't
        var list = new ModuleSignature.Revocations { Issued = DateTimeOffset.UtcNow, Fingerprints = { read.Fingerprint } };
        list.SignWith(key, "test-1");
        var back = Modal.Core.Util.ModalJson.Deserialize<ModuleSignature.Revocations>(Modal.Core.Util.ModalJson.Serialize(list))!;
        Check(back.IsGenuine(keys) && back.Fingerprints.Contains(read.Fingerprint), "a withdrawn list signed by Modal is genuine (after JSON)");
        back.Fingerprints.Clear();
        Check(!back.IsGenuine(keys), "a withdrawn list with a fingerprint taken off isn't");
    }

    /// <summary>What's on when the window asking about a module opens: nothing yellow or red, unless it comes with Modal.</summary>
    private static void Consent()
    {
        Console.WriteLine("consent");
        string On(string[] asks, bool builtIn = false, bool verified = false, string[]? asked = null, string[]? allowed = null) =>
            string.Join(",", ModuleConsent.StartsOn(asks, builtIn, verified, asked, allowed));
        var everything = ModuleManifest.KnownPermissions.ToArray();
        Check(!ModuleConsent.StartsOn(everything, false, false).Any(ModuleConsent.IsRisky) && On(["notify", "unsafe", "network"]) == "notify",
            "a stranger's module asking for everything: every yellow and red one starts off");
        Check(On(["notify", "network"], verified: true) == "notify", "signed by Modal: they still start off");
        Check(On(["notify", "worlds"], builtIn: true, verified: true) == "notify,worlds", "comes with Modal: what it needs starts on");
        Check(On(["notify", "home", "network"], asked: ["notify"], allowed: ["notify"]) == "notify,home", "an update asking for more: the new yellow one starts off");
        Check(On(["notify", "home"], asked: ["notify", "home"], allowed: ["home"]) == "home", "an update: what was turned off stays off");
        Check(On(["notify", "worlds"], asked: ["notify", "worlds"], allowed: ["notify", "worlds"]) == "notify",
            "an unsigned file with the same id doesn't inherit what the last one was allowed");
        Check(On(["worlds", "unsafe"], verified: true, asked: ["worlds", "unsafe"], allowed: ["worlds", "unsafe"]) == "worlds",
            "a signed update keeps yellow ones, and asks about the red one again");
    }

    private static string? Refused(Action read)
    {
        try
        {
            read();
            return null;
        }
        catch (ModuleException ex)
        {
            return ex.Message;
        }
    }

    private static void Packages(string temp)
    {
        Console.WriteLine("packages:");
        var good = Zip(temp, "good.modalmodule", ("module.json", GoodManifest), ("main.js", "modal.log('hi');"), ("../../escape.js", "nope"), ("folder/extra.txt", "x"));
        var source = ModuleStore.ReadPackage(good);
        Check(source.Manifest.Id == "dev.test.sample" && source.Manifest.IsSupported && source.Code.Contains("hi"), "a good module is read");
        Check(source.Manifest.Options[0].DefaultValue == "Loud" && source.Manifest.Options[1].DefaultValue == "true", "option defaults read");

        string Why(params (string, string)[] entries) => Refused(() => ModuleStore.ReadPackage(Zip(temp, Guid.NewGuid().ToString("N") + ".modalmodule", entries))) ?? "(accepted)";
        Check(Refused(() => ModuleStore.ReadPackage(Zip(temp, "notes.zip", ("module.json", GoodManifest)))) is { } zip && zip.Contains(".zip"), "a .zip is turned down, naming its type");
        var damaged = Path.Combine(temp, "damaged.modalmodule");
        File.WriteAllText(damaged, "not a zip at all");
        Check(Refused(() => ModuleStore.ReadPackage(damaged)) is { } d && d.Contains("damaged"), "a damaged file is turned down");
        Check(Why(("main.js", "")).Contains("no module.json"), "no module.json: turned down");
        Check(Why(("module.json", "{ nope")).Contains("isn't valid JSON"), "broken JSON: turned down");
        Check(Why(("module.json", GoodManifest)).Contains("main.js"), "missing main.js: turned down");
        Check(Why(("module.json", GoodManifest.Replace("dev.test.sample", "Has Spaces")), ("main.js", "")).Contains("id"), "a bad id: turned down");
        Check(Why(("module.json", GoodManifest.Replace("\"Sample\"", "\"" + new string('N', 41) + "\"")), ("main.js", "")).Contains("longer than 40"), "a 41-character name: turned down");
        Check(Why(("module.json", GoodManifest.Replace("\"main.js\"", "\"../../evil.js\"")), ("main.js", "")).Contains("main"), "a main outside the module: turned down");
        Check(Why(("module.json", GoodManifest.Replace("\"main.js\"", "\"x:stream.js\"")), ("main.js", "")).Contains("main"), "a main naming a stream: turned down");
        Check(Why(("module.json", GoodManifest), ("main.js", new string('x', 600 * 1024))).Contains("bigger than 512 KB"), "a 600 KB script: turned down");
        var unsupported = ModuleStore.ReadPackage(Zip(temp, "net.modalmodule", ("module.json", GoodManifest.Replace("\"api\": 1", "\"api\": 99").Replace("\"home.card\"", "\"home.card\", \"minecraft.chat\"")), ("main.js", "")));
        Check(!unsupported.Manifest.IsSupported && unsupported.Manifest.UnknownPermissions.Contains("minecraft.chat"), "a module for a newer Modal reads, but isn't supported");
        var spaced = ModuleStore.ReadPackage(Zip(temp, "s.modalmodule", ("module.json", GoodManifest.Replace("\"Sample\"", "\"  Two\\n lines\\t here \"")), ("main.js", "")));
        Check(spaced.Manifest.Name == "Two lines here", $"a name with line breaks is one line (\"{spaced.Manifest.Name}\")");

        var paths = new ModalPaths(Path.Combine(temp, "home"));
        var store = new ModuleStore(paths);
        store.Install(source);
        var dir = Path.Combine(paths.Root, "modules", "dev.test.sample");
        Check(Directory.GetFiles(dir).Select(Path.GetFileName).OrderBy(n => n).SequenceEqual(new[] { "main.js", "module.json" }), "only module.json and main.js are kept");
        Check(!File.Exists(Path.Combine(temp, "escape.js")) && !File.Exists(Path.Combine(paths.Root, "escape.js")), "an entry pointing outside is never written");
        Check(store.LoadAll().Single().Manifest.Name == "Sample", "it's there after a restart");
        var storage = new ModuleStorage(store.DataFile("dev.test.sample"));
        storage.Set("k", "1");
        store.Install(source);
        Check(new ModuleStorage(store.DataFile("dev.test.sample")).Get("k") == "1", "updating keeps its data");
        store.Remove("dev.test.sample");
        Check(!Directory.Exists(dir) && !File.Exists(store.DataFile("dev.test.sample")), "removing takes it and its data away");
    }

    private sealed class Bridge : IModuleBridge
    {
        public readonly List<string> Logs = new();
        public readonly List<string> Notes = new();
        public string? CardTitle;
        public string? CardText;
        public void Log(string line) => Logs.Add(line);
        public void Notify(string title, string message) => Notes.Add(title + "|" + message);
        public void Card(string title, string text, string icon) => (CardTitle, CardText) = (title, text);
    }

    private static (ModuleSandbox Box, Bridge Bridge) Run(string temp, string code, string permissions = "\"events\", \"notify\", \"storage\", \"home.card\"")
    {
        var manifest = ModuleManifest.Parse(GoodManifest.Replace("\"events\", \"notify\", \"storage\", \"home.card\"", permissions));
        var bridge = new Bridge();
        var box = new ModuleSandbox(new ModuleSource(manifest, code), bridge, new ModuleStorage(Path.Combine(temp, Guid.NewGuid().ToString("N") + ".json")),
            new Dictionary<string, string> { ["mode"] = "Calm" });
        box.Start();
        return (box, bridge);
    }

    private static string? Stopped(Action run)
    {
        try
        {
            run();
            return null;
        }
        catch (ModuleException ex)
        {
            return ex.Message;
        }
    }

    private static void Sandbox(string temp)
    {
        Console.WriteLine("sandbox:");
        var (box, bridge) = Run(temp, """
            modal.log("options", modal.options.mode, modal.options.on);
            modal.on("gameStopped", (g) => {
              modal.storage.set("last", { name: g.instance, minutes: g.minutes });
              modal.notify("Played " + g.instance, g.minutes + " min");
              modal.home.card({ title: "Last: " + modal.storage.get("last").name, text: "" });
            });
            """);
        Check(bridge.Logs.FirstOrDefault() == "options Calm true", $"options reach it, changed and default ({bridge.Logs.FirstOrDefault()})");
        box.Raise("gameStopped", new { instance = "Survival", minutes = 42 });
        Check(bridge.Notes.SingleOrDefault() == "Played Survival|42 min", "an event runs its handler, which notifies");
        Check(bridge.CardTitle == "Last: Survival", "storage keeps a value and the card shows it");
        box.Dispose();

        var probe = Run(temp, """
            const out = [];
            out.push(typeof System, typeof importNamespace, typeof __define, typeof process, typeof fetch, typeof XMLHttpRequest);
            out.push(typeof __h_log, typeof __h_notify, typeof __dispatch, typeof __h_set);
            try { eval("1"); out.push("eval ran"); } catch (e) { out.push("eval blocked"); }
            try { new Function("return 1")(); out.push("Function ran"); } catch (e) { out.push("Function blocked"); }
            try { modal.log.constructor("return this")(); out.push("constructor ran"); } catch (e) { out.push("constructor blocked"); }
            out.push(typeof modal.log.GetType, typeof modal.notify.Method);
            try { modal.extra = 1; out.push("modal changed"); } catch (e) { out.push("modal frozen"); }
            try { modal.storage.set("big", "x".repeat(5000000)); out.push("stored 5 MB"); } catch (e) { out.push("5 MB refused"); }
            modal.log(out.join(","));
            """).Bridge.Logs.Last();
        var parts = probe.Split(',');
        Check(parts.Take(6).All(p => p == "undefined"), $"no .NET, Node, or web APIs ({string.Join(",", parts.Take(6))})");
        Check(parts.Skip(6).Take(4).All(p => p == "undefined"), $"the host's own functions are out of reach ({string.Join(",", parts.Skip(6).Take(4))})");
        Check(parts[10] == "eval blocked" && parts[11] == "Function blocked" && parts[12] == "constructor blocked", $"no code from strings ({parts[10]}, {parts[11]}, {parts[12]})");
        Check(parts[13] == "undefined" && parts[14] == "undefined", "functions given to it show nothing of .NET");
        Check(parts[15] == "modal frozen", "modal can't be changed");
        Check(parts[16] == "5 MB refused", "storing more than 4 MB is refused, and it can catch that");

        var limited = Run(temp, """
            const out = [typeof modal.notify, typeof modal.storage, typeof modal.home];
            try { modal.on("gameStarted", () => {}); out.push("listened"); } catch (e) { out.push("on refused"); }
            modal.log(out.join(","));
            """, "").Bridge.Logs.Last();
        Check(limited == "undefined,object,undefined,on refused", $"asking for nothing, it gets nothing but its own data ({limited})");

        Check(Stopped(() => Run(temp, "while (true) {}")) is { } loop && loop.Contains("stopped"), "a loop at start is stopped");
        var (looper, _) = Run(temp, "modal.on('gameStarted', () => { for (;;) {} });");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Check(Stopped(() => looper.Raise("gameStarted", new { })) is { } handlerLoop && handlerLoop.Contains("stopped") && watch.Elapsed < TimeSpan.FromSeconds(3),
            $"a loop in a handler is stopped ({watch.ElapsedMilliseconds} ms)");
        Check(Stopped(() => Run(temp, "const a = []; for (;;) a.push('x'.repeat(10000));")) is { } memory && memory.Contains("stopped"), "using too much memory is stopped");
        Check(Stopped(() => Run(temp, "function f() { return f(); } f();")) is { } deep && deep.Contains("stopped"), "endless recursion is stopped");
        Check(Stopped(() => Run(temp, "this is not javascript")) is { } syntax && syntax.Length > 0, $"a syntax error says so ({Stopped(() => Run(temp, "this is not javascript"))})");
        Check(Stopped(() => Run(temp, "modal.on('gameStarted', () => { throw new Error('boom'); }); ")) is null, "a handler can be set up");
        var (thrower, tb) = Run(temp, "modal.on('gameStarted', () => { throw new Error('boom'); });");
        thrower.Raise("gameStarted", new { });
        Check(tb.Logs.LastOrDefault()?.Contains("boom") == true, "an error in a handler is logged, and the module keeps running");
    }

    private sealed class Bridge3 : IModuleBridge
    {
        public readonly List<string> Logs = new();
        public readonly List<(int Id, string Name, string Args)> Actions = new();
        public string? SettingsJson;
        public void Log(string line) => Logs.Add(line);
        public void Notify(string title, string message) { }
        public void Card(string title, string text, string icon) { }
        public void SettingsPage(string json) => SettingsJson = json;
        public void Action(int id, string name, string argsJson) => Actions.Add((id, name, argsJson));
    }

    private static void Api3(string temp)
    {
        Console.WriteLine("module API 3:");
        Check(ModuleManifest.DangerPermissions.Single() == "unsafe" && !ModuleManifest.WarningPermissions.Contains("unsafe"), "only \"unsafe\" is red");
        foreach (var p in new[] { "instances.edit", "instances.add", "instances.delete", "logs", "servers.read", "servers.control", "worlds", "screenshots", "account" })
            Check(ModuleManifest.WarningPermissions.Contains(p), $"\"{p}\" is yellow");
        foreach (var p in new[] { "sidebar.line", "settings", "instance.tab", "launch.check", "platforms", "clipboard", "links", "files.user" })
            Check(ModuleManifest.KnownPermissions.Contains(p) && !ModuleManifest.WarningPermissions.Contains(p), $"\"{p}\" stays in Modal, with no warning");
        Check(Refused(() => ModuleManifest.Parse("""{ "id": "a.b", "name": "N", "version": "1.0.0", "api": 3, "main": "main.js", "permissions": ["settings.tab"] }""")) is not null, "\"settings.tab\" without describing its tab: turned down");
        var old = ModuleManifest.Parse("""{ "id": "a.b", "name": "N", "version": "1.0.0", "api": 3, "main": "main.js", "permissions": ["storage", "home.card", "sidebar.edit", "instances.manage", "instances.launch", "console", "instances.unsafe"] }""");
        Check(string.Join(",", old.Permissions) == "home,sidebar.line,instances.edit,instances.play,servers.read,unsafe" && old.IsSupported,
            $"a module made for API 3 asks for the same things under their API 4 names ({string.Join(",", old.Permissions)})");

        const string Manifest = """{ "id": "dev.test.api3", "name": "Three", "version": "1.0.0", "api": 3, "main": "main.js", "permissions": [PERMS], "settings": { "title": "Three" } }""";
        const string Code = """
            const names = (o) => (o ? Object.keys(o).sort().join(",") : "none");
            modal.log("instances " + names(modal.instances));
            modal.log("logs " + names(modal.logs) + "; servers " + names(modal.servers) + "; unsafe " + names(modal.unsafe) + "; sidebar " + names(modal.sidebarEdit) + "; tab " + names(modal.settingsTab));
            globalThis.result = null;
            if (modal.instances && modal.instances.rename) modal.instances.rename("a", "New").then((r) => modal.log("renamed " + JSON.stringify(r)), (e) => modal.log("refused " + e.message));
            if (modal.settingsTab) modal.settingsTab.render(() => modal.ui.switch("On", true, (v) => modal.log("switched " + v)));
            """;
        ModuleSandbox Box(string perms, Bridge3 bridge)
        {
            var box = new ModuleSandbox(new ModuleSource(ModuleManifest.Parse(Manifest.Replace("PERMS", perms)), Code), bridge, null, new Dictionary<string, string>());
            box.Start();
            return box;
        }
        var nothing = new Bridge3();
        Box("\"settings.tab\"", nothing);
        Check(nothing.Logs[0] == "instances none" && nothing.Logs[1].StartsWith("logs none; servers none; unsafe none; sidebar none"), $"without the permissions those parts aren't there at all ({nothing.Logs[1]})");
        var manage = new Bridge3();
        var managed = Box("\"instances.manage\", \"settings.tab\"", manage);
        Check(!manage.Logs[0].Contains("delete") && !manage.Logs[0].Contains("addModpack"), $"managing can't delete or add instances ({manage.Logs[0]})");
        Check(manage.Actions.Single() is { Name: "instances.rename", Args: "[\"a\",\"New\"]" }, "what it does is asked for by name, for Modal to check");
        managed.CompleteAction(manage.Actions[0].Id, false, "too often");
        Check(manage.Logs.Last() == "refused too often", "Modal's refusal reaches it as an error it can read");
        var node = ModuleNode.Parse(manage.SettingsJson!);
        Check(node.Type == "switch" && node.OnPress is not null, "its tab in Settings can have a switch");
        managed.Press("settings", node.OnPress!.Value, "true");
        Check(manage.Logs.Last() == "switched true", "the switch says which way it went");
        var everything = new Bridge3();
        Box("\"instances.manage\", \"instances.add\", \"instances.delete\", \"logs\", \"console\", \"instances.unsafe\", \"sidebar.edit\", \"settings.tab\"", everything);
        Check(everything.Logs[0].Contains("addModpack") && everything.Logs[0].Contains("delete") && everything.Logs[1].Contains("setJavaPath"), $"each permission adds its own part ({everything.Logs[1]})");

        // How big a modpack may be
        const long GB = 1024L * 1024 * 1024;
        Check(ModuleModpackRule.Refusal(11 * GB, 20 * GB) is not null, "11 GB with 20 GB free: turned down (under 250%)");
        Check(ModuleModpackRule.Refusal(11 * GB, 28 * GB) is null, "11 GB with 28 GB free: asked about (over 250%)");
        Check(ModuleModpackRule.Refusal(10 * GB, 11 * GB) is null, "exactly 10 GB isn't \"bigger than 10 GB\"");
        Check(ModuleModpackRule.Refusal(2 * GB, 1 * GB) is not null, "a small one that wouldn't fit: turned down");

        // The red permission's paths
        var game = Path.Combine(temp, "game3");
        Directory.CreateDirectory(Path.Combine(game, "logs"));
        Directory.CreateDirectory(Path.Combine(game, "crash-reports"));
        Check(ModuleFiles.ResolveAny(game, "mods/thing.jar") == Path.GetFullPath(Path.Combine(game, "mods", "thing.jar")), "a JAR in mods/ is a path it can ask for");
        foreach (var bad in new[] { "../outside.jar", "mods/../../outside.jar", "C:/Windows/thing.jar", "mods/run.exe", "start.bat", "a.dll", "x.ps1", "run.sh", "mods/thing.jar:stream", "" })
            Check(Refused(() => ModuleFiles.ResolveAny(game, bad)) is not null, $"\"{bad}\": turned down");
        var fakeJava = Path.Combine(temp, "java.exe");
        File.WriteAllText(fakeJava, "");
        var notJava = Path.Combine(temp, "virus.exe");
        File.WriteAllText(notJava, "");
        Check(ModuleFiles.ResolveJava(fakeJava) == Path.GetFullPath(fakeJava), "a file called java can be Java");
        Check(Refused(() => ModuleFiles.ResolveJava(notJava)) is not null && Refused(() => ModuleFiles.ResolveJava(Path.Combine(temp, "nope", "java.exe"))) is not null && Refused(() => ModuleFiles.ResolveJava("java")) is not null, "another program, a missing file or a bare name: turned down");

        // Logs
        File.WriteAllText(Path.Combine(game, "logs", "latest.log"), new string('x', 600 * 1024) + "END");
        File.WriteAllText(Path.Combine(game, "crash-reports", "crash-1.txt"), "Description: boom");
        File.WriteAllText(Path.Combine(game, "logs", "secret.key"), "no");
        using (var gz = new System.IO.Compression.GZipStream(File.Create(Path.Combine(game, "logs", "old.log.gz")), CompressionLevel.Fastest)) gz.Write(Encoding.UTF8.GetBytes("old log"));
        var logs = ModuleFiles.ListLogs(game).Select(l => l.Name).ToList();
        Check(logs.Contains("logs/latest.log") && logs.Contains("logs/old.log.gz") && logs.Contains("crash-reports/crash-1.txt") && !logs.Contains("logs/secret.key"), $"its logs are listed, nothing else ({string.Join(", ", logs)})");
        var tail = ModuleFiles.ReadLog(game, "logs/latest.log");
        Check(tail.EndsWith("END") && tail.Length <= 512 * 1024, $"a long log reads as its newest part ({tail.Length})");
        Check(ModuleFiles.ReadLog(game, "logs/old.log.gz") == "old log", "a previous, packed log reads");
        foreach (var bad in new[] { "../options.txt", "logs/../../x.log", "saves/x.log", "logs/secret.key", "logs/sub/x.log", "latest.log" })
            Check(Refused(() => ModuleFiles.ReadLog(game, bad)) is not null, $"reading \"{bad}\": turned down");
    }

    private sealed class Bridge4 : IModuleBridge
    {
        public readonly List<string> Logs = new();
        public readonly Dictionary<int, bool> Timers = new();
        public readonly List<int> Cleared = new();
        public readonly List<(string Title, string Button, int Id, int Fn)> Notes = new();
        public readonly Dictionary<string, string> Tabs = new();
        public readonly Dictionary<int, string?> Answers = new();
        public readonly List<(int Id, string Name, string Args)> Actions = new();
        public string? PageJson;
        public void Log(string line) => Logs.Add(line);
        public void Notify(string title, string message) => Notes.Add((title, "", 0, 0));
        public void NotifyButton(string title, string message, string button, int id, int fn) => Notes.Add((title, button, id, fn));
        public void Card(string title, string text, string icon) { }
        public void Page(string json) => PageJson = json;
        public void InstanceTab(string instance, string json) => Tabs[instance] = json;
        public void LaunchAnswer(int token, string? json) => Answers[token] = json;
        public readonly Dictionary<string, string> Slots = new();
        public void Slot(string slot, string context, string json) => Slots[slot + "|" + context] = json;
        public void Action(int id, string name, string argsJson) => Actions.Add((id, name, argsJson));
        public void Timer(int id, double milliseconds, bool repeat) => Timers[id] = repeat;
        public void ClearTimer(int id) => Cleared.Add(id);
    }

    private static void Api4()
    {
        Console.WriteLine("module API 4:");
        const string Manifest = """
            { "id": "dev.test.api4", "name": "Four", "version": "1.0.0", "api": 4, "main": "main.js",
              "permissions": ["notify", "sidebar", "instance.tab", "launch.check", "events", "logs"],
              "sidebar": { "title": "Four" }, "instanceTab": { "title": "Four" } }
            """;
        const string Code = """
            modal.log("storage " + typeof modal.storage + " app " + modal.app.version);
            setTimeout(() => modal.log("timeout fired"), 5);
            let ticks = 0;
            const every = setInterval(() => { ticks++; modal.log("tick " + ticks); }, 10);
            modal.sidebar.render(() => Promise.resolve(modal.ui.text("later")));
            modal.instanceTab.render((i) => modal.ui.column(modal.ui.text(i.name), modal.ui.input("Note", "", (v) => modal.log("typed " + v)),
              modal.ui.button("Stop ticking", () => clearInterval(every))));
            modal.launchCheck((game) => game.instance === "Hardcore" ? { title: "Careful", text: "It's hardcore" } : null);
            modal.notify("Hi", "there", { button: "Go", onPress: () => modal.log("note pressed") });
            const stop = modal.logs.watch("a", (lines) => modal.log("lines " + lines.length));
            globalThis.stopWatching = stop;
            modal.on("instanceAdded", (e) => { modal.log("added " + e.instance); stop(); });
            let refused = "no";
            try { for (let n = 0; n < 60; n++) setTimeout(() => {}, 1000); } catch (e) { refused = "yes"; }
            modal.log("too many timers refused " + refused);
            """;
        var bridge = new Bridge4();
        var box = new ModuleSandbox(new ModuleSource(ModuleManifest.Parse(Manifest), Code), bridge, null, new Dictionary<string, string>(), null,
            new Dictionary<string, string> { ["version"] = "9.9" });
        box.Start();
        Check(bridge.Logs[0] == "storage object app 9.9", $"every module keeps its own data and knows Modal's version ({bridge.Logs[0]})");
        Check(bridge.Logs.Last() == "too many timers refused yes", "more than 50 timers at once: refused");
        var timeout = bridge.Timers.First(t => !t.Value).Key;
        var interval = bridge.Timers.First(t => t.Value).Key;
        box.FireTimer(timeout);
        box.FireTimer(timeout);
        Check(bridge.Logs.Count(l => l == "timeout fired") == 1, "a timeout runs once");
        box.FireTimer(interval);
        box.FireTimer(interval);
        Check(bridge.Logs.Contains("tick 2"), "an interval runs each time it's due");
        Check(ModuleNode.Parse(bridge.PageJson!).Text == "later", "a page can be drawn from a promise");

        box.RenderInstance("a", """{"id":"a","name":"Survival","version":"1.21.1","loader":"Fabric","running":false}""");
        var tab = ModuleNode.Parse(bridge.Tabs["a"]);
        var input = tab.Children.First(c => c.Type == "input");
        Check(tab.Children[0].Text == "Survival" && input.Title == "Note", "an instance's tab is drawn for that instance, with a box to type in");
        box.Press("instance:a", input.OnPress!.Value, "\"hello\"");
        Check(bridge.Logs.Last() == "typed hello", "what's typed reaches it");
        box.Press("instance:a", tab.Children.First(c => c.Type == "button").OnPress!.Value);
        Check(bridge.Cleared.Contains(interval), "clearInterval lets Modal forget the timer");

        box.LaunchCheck(1, """{"instance":"Survival"}""");
        box.LaunchCheck(2, """{"instance":"Hardcore"}""");
        Check(bridge.Answers[1] is null && bridge.Answers[2]?.Contains("Careful") == true, "before a game starts, it answers nothing or what to ask you");

        var note = bridge.Notes.Single();
        Check(note.Button == "Go", "a note can have a button");
        box.Press("notify:" + note.Id, note.Fn);
        Check(bridge.Logs.Last() == "note pressed", "pressing it runs the module's function");

        Check(bridge.Actions.Single() is { Name: "logs.watch", Args: "[\"a\",true]" }, "watching a log is asked of Modal, which checks it");
        box.Feed("logs:a", """["one","two"]""");
        Check(bridge.Logs.Last() == "lines 2", "new lines reach it");
        box.Raise("instanceAdded", new { id = "b", instance = "Creative" });
        Check(bridge.Logs.Contains("added Creative") && bridge.Actions.Last() is { Name: "logs.watch", Args: "[\"a\",false]" }, "it hears about new instances, and can stop watching");
        box.Dispose();

        var bare = new Bridge4();
        new ModuleSandbox(new ModuleSource(ModuleManifest.Parse("""{ "id": "dev.test.bare", "name": "Bare", "version": "1.0.0", "api": 4, "main": "main.js" }"""),
            "modal.log([typeof modal.instanceTab, typeof modal.launchCheck, typeof modal.worlds, typeof modal.platforms, typeof modal.clipboard, typeof setTimeout].join(','));"),
            bare, null, new Dictionary<string, string>()).Start();
        Check(bare.Logs.Single() == "undefined,undefined,undefined,undefined,undefined,function", $"without permissions, none of the new parts are there, but timers are ({bare.Logs.Single()})");
        Check(Refused(() => ModuleManifest.Parse("""{ "id": "a.b", "name": "N", "version": "1.0.0", "api": 4, "main": "main.js", "permissions": ["instance.tab"] }""")) is not null,
            "\"instance.tab\" without describing its tab: turned down");

        // Parts in Modal's own screens
        Check(Refused(() => ModuleManifest.Parse("""{ "id": "a.b", "name": "N", "version": "1.0.0", "api": 4, "main": "main.js", "permissions": ["screens"] }""")) is not null,
            "\"screens\" without listing where: turned down");
        Check(Refused(() => ModuleManifest.Parse("""{ "id": "a.b", "name": "N", "version": "1.0.0", "api": 4, "main": "main.js", "permissions": ["screens"], "slots": ["titlebar"] }""")) is { } unknown && unknown.Contains("isn't a place"),
            "a place that isn't one of Modal's: turned down");
        Check(Refused(() => ModuleManifest.Parse("""{ "id": "a.b", "name": "N", "version": "1.0.0", "api": 4, "main": "main.js", "slots": ["home"] }""")) is not null,
            "listing places without asking for \"screens\": turned down");
        var screens = new Bridge4();
        var screenBox = new ModuleSandbox(new ModuleSource(ModuleManifest.Parse("""
            { "id": "dev.test.screens", "name": "Screens", "version": "1.0.0", "api": 4, "main": "main.js", "permissions": ["screens"], "slots": ["home", "instance.content"] }
            """), """
            let count = 0;
            modal.screens.render("home", () => modal.ui.button("Pressed " + count, () => { count++; modal.screens.refresh("home"); }));
            modal.screens.render("instance.content", (i) => i.running ? null : modal.ui.text("Not running: " + i.name));
            """), screens, null, new Dictionary<string, string>());
        screenBox.Start();
        Check(screens.Slots.Count == 0, "nothing is drawn until a screen shows the place");
        screenBox.RenderSlot("home", "", "{}");
        var homePart = ModuleNode.Parse(screens.Slots["home|"]);
        screenBox.Press("slot:home|", homePart.OnPress!.Value);
        Check(ModuleNode.Parse(screens.Slots["home|"]).Text == "Pressed 1", "a part in a screen has working buttons, and draws again when it likes");
        screenBox.RenderSlot("instance.content", "a", """{"id":"a","name":"Survival","running":false}""");
        screenBox.RenderSlot("instance.content", "b", """{"id":"b","name":"Creative","running":true}""");
        Check(ModuleNode.Parse(screens.Slots["instance.content|a"]).Text == "Not running: Survival" && screens.Slots["instance.content|b"] == "null",
            "each screen's part is drawn for what it shows, and can be nothing");
        screenBox.Dispose();
        Pieces();
    }

    /// <summary>Changing and removing Modal's own parts: which ones, by whom, and what never can be.</summary>
    private static void Parts()
    {
        ModuleManifest Asking(string permissions, string components) => ModuleManifest.Parse(
            $"{{ \"id\": \"dev.test.parts\", \"name\": \"Parts\", \"version\": \"1.0.0\", \"api\": 4, \"main\": \"main.js\", \"permissions\": [{permissions}], \"components\": [{components}] }}");
        Check(ModuleManifest.WarningPermissions.Contains("components") && ModuleConsent.IsRisky("components"), "\"components\" is yellow, and off until the player turns it on");
        Check(Refused(() => Asking("\"components\"", "")) is not null && Refused(() => Asking("\"home\"", "\"home.recent\"")) is not null, "asking for it and naming the parts go together");
        foreach (var never in new[] { "sidebar", "sidebar.home", "settings", "settings.modules", "dialog.confirm", "instance.delete", "server.delete", "skins.delete", "instance.stop", "toasts", "window.close" })
            Check(Refused(() => Asking("\"components\"", $"\"{never}\"")) is { } why && why.Contains("sidebar, Settings"), $"\"{never}\": turned down, saying what never can be");
        Check(Refused(() => Asking("\"components\"", string.Join(", ", ModuleParts.All.Take(ModuleParts.MostPerModule + 1).Select(p => $"\"{p.Id}\"")))) is not null, $"more than {ModuleParts.MostPerModule} parts: turned down");
        Check(ModuleParts.All.Count > ModuleParts.MostPerModule * 2, $"so one module can't name even half of the {ModuleParts.All.Count}");
        Check(ModuleParts.All.Select(p => p.Id).Distinct().Count() == ModuleParts.All.Count && !ModuleParts.All.Any(p => System.Text.RegularExpressions.Regex.IsMatch(p.Id + " " + p.Page + " " + p.Name, "(?i)sidebar|setting|delete|dialog|confirm|warning|stop|remove")),
            "nothing in the list is in the sidebar or Settings, or deletes, stops or warns");

        ModulePartChange Change(string part, string json) { using var doc = System.Text.Json.JsonDocument.Parse(json); return ModulePartChange.Parse(ModuleParts.Find(part)!, doc.RootElement); }
        foreach (var part in ModuleParts.All)
            if (part.Stays) Check(Refused(() => Change(part.Id, "{\"hidden\":true}"))?.Contains("stays") == true, $"{part.Id} can't be removed");
            else if (!Change(part.Id, "{\"hidden\":true}").Hidden) Check(false, $"{part.Id} can be removed");
        Check(Change("instance.play", """{ "text": " Launch \n it ", "icon": "rocket", "background": "#7C3AED", "tip": "Good luck" }""") is { Text: "Launch it", Icon: "rocket", Background: "#7C3AED", Tip: "Good luck", Hidden: false }, "a button's words, icon, colour and tip");
        foreach (var (part, json, what) in new[]
        {
            ("instance.play", """{ "text": "A name far too long for it" }""", "words too long for a button"),
            ("instance.play", """{ "text": "\u200b\u202e" }""", "words nobody can see"),
            ("instance.play", """{ "background": "danger" }""", "Modal's red"),
            ("instance.play", """{ "background": "#DC2626" }""", "a red of its own"),
            ("home.greeting", """{ "color": "#ff5050" }""", "red words"),
            ("instance.play", """{ "icon": "trash-2" }""", "the trash icon"),
            ("instance.play", """{ "background": "red; x" }""", "something that isn't a colour"),
            ("instance.play", """{ "onPress": "x" }""", "what it does when pressed"),
            ("home.greeting", """{ "icon": "x" }""", "an icon where there's none"),
            ("project.like", """{ "tip": "x" }""", "a tip that says something of its own"),
            ("home.featured", """{ "text": "x" }""", "a heading where there's none"),
            ("home.recent", "{}", "nothing at all"),
        }) Check(Refused(() => Change(part, json)) is not null, $"{part}: {what} is turned down");

        Check(new[] { "#DC2626", "#F87171", "#FF0000", "#B91C1C", "#E11D2E" }.All(ModulePartChange.IsRed) && !new[] { "#7C3AED", "#F59E0B", "#EC4899", "#111827", "#78350F", "#FFFFFF", "#F97316", "#5CC8FF" }.Any(ModulePartChange.IsRed),
            "reds are red; purple, orange, pink, brown, white and black aren't");

        var bridge = new Bridge4();
        var box = new ModuleSandbox(new ModuleSource(Asking("\"components\"", "\"home.recent\", \"instance.play\""), """
            modal.components.remove("home.recent");
            modal.components.change("instance.play", { text: "Launch" });
            modal.components.restore("instance.play");
            modal.components.restore();
            modal.log(typeof modal.screens + " " + Object.isFrozen(modal.components));
            """), bridge, null, new Dictionary<string, string>());
        box.Start();
        Check(string.Join(" ", bridge.Actions.Select(a => a.Name + a.Args)) == """components.change["home.recent",{"hidden":true}] components.change["instance.play",{"text":"Launch"}] components.restore["instance.play"] components.restore[""]"""
            && bridge.Logs.Single() == "undefined true", $"each is asked for by name, for Modal to check ({string.Join(" ", bridge.Actions.Select(a => a.Name + a.Args))})");
        box.Dispose();
        var without = new Bridge4();
        var none = new ModuleSandbox(new ModuleSource(ModuleManifest.Parse("""{ "id": "a.b", "name": "N", "version": "1.0.0", "api": 4, "main": "main.js", "permissions": ["home"] }"""), "modal.log(typeof modal.components)"), without, null, new Dictionary<string, string>());
        none.Start();
        Check(without.Logs.Single() == "undefined", "without the permission it isn't there");
        none.Dispose();
    }

    /// <summary>Buttons beside Modal's own and labels on rows, and what keeps modules from being in the way.</summary>
    private static void Pieces()
    {
        ModuleManifest Asking(string permissions, string slots) => ModuleManifest.Parse(
            $"{{ \"id\": \"dev.test.pieces\", \"name\": \"Pieces\", \"version\": \"1.0.0\", \"api\": 4, \"main\": \"main.js\", \"permissions\": [{permissions}], \"slots\": [{slots}] }}");
        foreach (var row in ModuleManifest.KnownSlots.Where(ModuleManifest.IsRow))
        {
            var needed = ModuleManifest.NeededFor(row);
            Check(Refused(() => Asking("\"screens\"", $"\"{row}\"")) is { } why && why.Contains(needed[0]), $"{row} without a permission to see that list: turned down, saying which");
            Check(needed.All(n => Asking($"\"screens\", \"{n}\"", $"\"{row}\"").Slots.Single() == row), $"{row} with any one of {string.Join(", ", needed)}: fine");
        }
        Check(ModuleManifest.KnownSlots.Where(s => !ModuleManifest.IsRow(s)).All(s => ModuleManifest.NeededFor(s).Count == 0), "every other place needs only \"screens\"");

        var bridge = new Bridge4();
        var box = new ModuleSandbox(new ModuleSource(Asking("\"screens\", \"instances.read\"", "\"instance.buttons\", \"mod.row\", \"home\""), """
            let drawn = 0;
            modal.screens.render("instance.buttons", (i) => modal.ui.button("Back up", (about) => modal.log("pressed " + about.name), null, { icon: "archive", tip: "Every world" }));
            modal.screens.render("mod.row", (m) => {
              if (m.file === "odd.jar") throw new Error("odd one");
              drawn++;
              return m.enabled ? modal.ui.badge("Note " + drawn, { icon: "pencil", color: "accent", tip: "Yours", onPress: () => modal.log("label " + m.file) }) : null;
            });
            modal.screens.render("home", () => modal.ui.text("Home"));
            """), bridge, null, new Dictionary<string, string>());
        box.Start();
        const string about = """{"id":"a","name":"Survival"}""";
        box.RenderSlot("instance.buttons", "a", about);
        var button = ModuleNode.Parse(bridge.Slots["instance.buttons|a"]);
        Check(button is { Type: "button", Text: "Back up", Icon: "archive", Tip: "Every world" }, "a button beside Modal's: its words, icon and tip");
        box.Press("slot:instance.buttons|a", button.OnPress!.Value, about);
        Check(bridge.Logs.Last() == "pressed Survival", "pressing it says which instance it was on");
        string Row(string file, bool on = true) => $"{{\"instance\":\"a\",\"file\":\"{file}\",\"enabled\":{(on ? "true" : "false")}}}";
        box.RenderSlot("mod.row", "a/one.jar", Row("one.jar"));
        box.RenderSlot("mod.row", "a/off.jar", Row("off.jar", on: false));
        box.RenderSlot("mod.row", "a/odd.jar", Row("odd.jar"));
        box.RenderSlot("mod.row", "a/odd.jar", Row("odd.jar"));
        box.RenderSlot("mod.row", "a/two.jar", Row("two.jar"));
        var one = ModuleNode.Parse(bridge.Slots["mod.row|a/one.jar"]);
        Check(one is { Type: "badge", Text: "Note 1", Color: "accent" } && bridge.Slots["mod.row|a/off.jar"] == "null", "a label is drawn for each row, or nothing is");
        Check(bridge.Slots["mod.row|a/odd.jar"] == "null" && ModuleNode.Parse(bridge.Slots["mod.row|a/two.jar"]).Text == "Note 3" && bridge.Logs.Count(l => l.Contains("odd one")) == 1,
            "a row it fails on is left out, the others go on, and it's logged once");
        box.Press("slot:mod.row|a/one.jar", one.OnPress!.Value, Row("one.jar"));
        Check(bridge.Logs.Last() == "label one.jar", "a label can be pressed");
        box.RenderSlot("home", "", "{}");
        for (var i = 0; i < 700; i++) box.RenderSlot("mod.row", $"a/{i}.jar", Row(i + ".jar"));
        bridge.Slots.Clear();
        box.Press("slot:mod.row|a/699.jar", 0);
        box.RenderSlot("home", "", "{}");
        Check(ModuleNode.Parse(bridge.Slots["home|"]).Text == "Home", "hundreds of rows don't push out its part on a page");
        box.Dispose();

        Parts();

        // Without "components", nothing a module is given takes anything of Modal's away
        var names = new Bridge4();
        var every = new ModuleSandbox(new ModuleSource(Asking("\"screens\", \"sidebar.line\", \"menus\", \"themes\", \"home\"", "\"home\", \"instance.buttons\""), """
            for (const part of ["screens", "ui", "menus", "sidebarLine", "themes", "home"]) for (const name of Object.keys(modal[part])) modal.log(part + "." + name);
            """), names, null, new Dictionary<string, string>());
        every.Start();
        every.Dispose();
        var taking = names.Logs.Where(n => System.Text.RegularExpressions.Regex.IsMatch(n, "(?i)hide|remove|replace|cover|disable|move")).ToList();
        Check(names.Logs.Count > 30 && taking.Count == 0, $"of the {names.Logs.Count} things that touch Modal's screens, none hides, removes or replaces ({string.Join(", ", taking)})");

        // Cut off while starting, twice: the third start leaves modules off, until they're turned back on
        var file = Path.Combine(Path.GetTempPath(), "modal-guard-" + Guid.NewGuid().ToString("N"), "modules-starting.txt");
        var guard = new ModuleStartGuard(file);
        Check(guard.MayStart, "the first start has its modules");
        guard.Begin();
        guard.Settle();
        guard.Begin();
        Check(new ModuleStartGuard(file).MayStart, "after a good start and one that was cut off, they still start");
        new ModuleStartGuard(file).Begin();
        Check(!new ModuleStartGuard(file).MayStart, "after two in a row that were cut off, they don't");
        new ModuleStartGuard(file).Settle();
        Check(new ModuleStartGuard(file).MayStart && !File.Exists(file), "turned back on, counting starts over");
        File.WriteAllText(file, "not a number");
        Check(new ModuleStartGuard(file).MayStart, "a damaged count doesn't keep modules off");
        Directory.Delete(Path.GetDirectoryName(file)!, true);
    }

    private const string Api2Manifest = """
        { "id": "dev.test.api2", "name": "Api Two", "version": "2.0.0", "api": 2, "main": "main.js",
          "permissions": ["popup", "sidebar", "discover", "network", "instances.read", "instances.files", "storage"],
          "network": ["api.example.com"],
          "sidebar": { "title": "Stats", "icon": "chart" },
          "discover": { "title": "Hangar", "placeholder": "Search plugins" } }
        """;

    private sealed class Bridge2 : IModuleBridge
    {
        public readonly List<string> Logs = new();
        public readonly List<(int Id, string Json)> Popups = new();
        public readonly List<(int Id, string Url)> Requests = new();
        public string? PageJson;
        public string? Answer;
        public string? Failure;
        public void Log(string line) => Logs.Add(line);
        public void Notify(string title, string message) { }
        public void Card(string title, string text, string icon) { }
        public void Popup(int id, string json) => Popups.Add((id, json));
        public void Page(string json) => PageJson = json;
        public void Results(int token, string json) => Answer = json;
        public void ResultsFailed(int token, string message) => Failure = message;
        public void Http(int id, string method, string url, string headersJson, string? body) => Requests.Add((id, url));
        public string Instances() => """[{"id":"a","name":"Survival","mods":["sodium.jar"]}]""";
    }

    private static void Api2(string temp)
    {
        Console.WriteLine("module API 2:");
        Check(Refused(() => ModuleManifest.Parse(Api2Manifest.Replace("\"network\": [\"api.example.com\"],", ""))) is { } noHosts && noHosts.Contains("go together"),
            "\"network\" without its sites: turned down");
        foreach (var host in new[] { "localhost", "192.168.1.1", "router.lan", "printer.local", "10.0.0.5" })
            Check(Refused(() => ModuleManifest.Parse(Api2Manifest.Replace("api.example.com", host))) is not null, $"a site of \"{host}\": turned down");
        Check(Refused(() => ModuleManifest.Parse(Api2Manifest.Replace("\"sidebar\": { \"title\": \"Stats\", \"icon\": \"chart\" },", ""))) is not null,
            "\"sidebar\" without describing its page: turned down");
        var manifest = ModuleManifest.Parse(Api2Manifest);
        Check(manifest.IsSupported && manifest.Sidebar?.Title == "Stats" && manifest.Discover?.Placeholder == "Search plugins", "an API 2 module reads");

        const string Code = """
            const out = [typeof modal.popup, typeof modal.sidebar, typeof modal.discover, typeof modal.http, typeof modal.instances, typeof modal.notify];
            modal.log("has " + out.join(","));
            let clicks = 0;
            modal.sidebar.render(() => modal.ui.column(
              modal.ui.heading("Stats"),
              modal.ui.text("Clicked " + clicks),
              modal.ui.button("More", () => { clicks++; modal.sidebar.refresh(); }, "primary")));
            modal.discover.search(async (query) => {
              const r = await modal.http.get("https://api.example.com/search?q=" + query);
              return r.json().hits.map((h) => ({ title: h.name, text: h.about, actions: [{ text: "Open", onPress: () => modal.popup({ title: h.name, buttons: [{ text: "OK" }] }) }] }));
            });
            modal.log("instances " + modal.instances.list().length + " " + modal.instances.list()[0].mods[0]);
            """;
        var bridge = new Bridge2();
        var all = new ModuleSandbox(new ModuleSource(manifest, Code), bridge, new ModuleStorage(Path.Combine(temp, "api2.json")), new Dictionary<string, string>());
        all.Start();
        Check(bridge.Logs[0] == "has function,object,object,object,object,undefined", $"allowed everything it asks: it has those, and not what it didn't ask for ({bridge.Logs[0]})");
        Check(bridge.Logs.Contains("instances 1 sodium.jar"), "instances.read: it sees the instances Modal hands it");

        var page = ModuleNode.Parse(bridge.PageJson!);
        var button = page.Children.Single(c => c.Type == "button");
        Check(page.Children.Count == 3 && page.Children[1].Text == "Clicked 0" && button.OnPress is not null, "its page arrives as parts, its button as a number");
        all.Press("page", button.OnPress!.Value);
        Check(ModuleNode.Parse(bridge.PageJson!).Children[1].Text == "Clicked 1", "pressing the button runs its function, which draws the page again");
        all.Press("page", 99999);
        Check(bridge.Logs.All(l => !l.StartsWith("Error")), "a number that isn't one of its functions does nothing");

        all.Search("lamps", 7);
        Check(bridge.Requests.Count == 1 && bridge.Requests[0].Url.EndsWith("q=lamps") && bridge.Answer is null, "a search asks the internet (through Modal) and waits");
        all.CompleteHttp(bridge.Requests[0].Id, true, """{"status":200,"text":"{\"hits\":[{\"name\":\"Lamp Plus\",\"about\":\"Lamps\"}]}"}""");
        var results = ModuleResult.ParseList(bridge.Answer ?? "{}");
        Check(results.Count == 1 && results[0].Title == "Lamp Plus" && results[0].Actions[0].OnPress is not null, "the answer settles its promise and its results arrive");
        all.Press("discover", results[0].Actions[0].OnPress!.Value);
        Check(bridge.Popups.Count == 1 && ModulePopup.Parse(bridge.Popups[0].Json).Title == "Lamp Plus", "a result's button opens its pop-up");
        all.Search("x", 8);
        all.CompleteHttp(bridge.Requests[1].Id, false, "It took longer than 15 seconds.");
        Check(bridge.Failure?.Contains("15 seconds") == true, $"a failed request reaches its search as an error ({bridge.Failure})");
        all.Dispose();

        var some = new Bridge2();
        var partial = new ModuleSandbox(new ModuleSource(manifest, Code.Replace("modal.log(\"instances", "// ")), some, null, new Dictionary<string, string>(),
            granted: new[] { "sidebar", "discover" });
        Check(Stopped(() => partial.Start()) is null, "with the internet switched off it still starts");
        partial.Search("x", 1);
        Check(some.Requests.Count == 0 && some.Failure is not null, $"and its search can't reach the internet ({some.Failure})");
        Check(some.Logs.FirstOrDefault() == "has undefined,object,object,undefined,undefined,undefined", $"switched off, a permission isn't there at all ({some.Logs.FirstOrDefault()})");

        var tree = ModuleNode.Parse("{\"type\":\"column\",\"children\":[" + string.Join(",", Enumerable.Repeat("{\"type\":\"text\",\"text\":\"x\"}", 2000)) + "]}");
        Check(tree.Children.Count < ModuleNode.MaxNodes, $"a page of 2000 parts is cut short ({tree.Children.Count})");
        var deep = "{\"type\":\"text\",\"text\":\"bottom\"}";
        for (var i = 0; i < 30; i++) deep = "{\"type\":\"column\",\"children\":[" + deep + "]}";
        var depth = 0;
        for (var n = ModuleNode.Parse(deep); n.Children.Count > 0; n = n.Children[0]) depth++;
        Check(depth <= ModuleNode.MaxDepth, $"parts 30 deep are cut at {ModuleNode.MaxDepth} ({depth})");
        Check(ModuleNode.Parse("{\"type\":\"script\",\"text\":\"x\"}").Type == "column", "a kind of part Modal doesn't know draws nothing");

        Console.WriteLine("instance files:");
        var game = Path.Combine(temp, "instances", "one", "minecraft");
        Directory.CreateDirectory(Path.Combine(game, "config"));
        Directory.CreateDirectory(Path.Combine(game, "mods"));
        ModuleFiles.Write(game, "config/sodium-options.json", "{\"quality\":2}");
        Check(ModuleFiles.Read(game, "config/sodium-options.json") == "{\"quality\":2}", "a config file is written and read back");
        foreach (var (path, why) in new[]
        {
            ("mods/evil.jar", "mods/"), ("mods/notes.txt", "mods/"), ("kubejs/server_scripts/a.json", "kubejs"), ("config/run.exe", "text files"),
            ("config/x.jar", "text files"), ("config/script.js", "text files"), ("../../escape.txt", "path"), ("C:/Windows/win.ini", "path"),
            ("config/../../../outside.txt", "path"), ("options.txt:stream", "path"),
        })
            Check(Refused(() => ModuleFiles.Write(game, path, "x")) is not null, $"writing {path}: refused");
        Check(!File.Exists(Path.Combine(temp, "instances", "escape.txt")) && !Directory.GetFiles(Path.Combine(game, "mods")).Any(), "nothing got outside, or into mods");
        Check(ModuleFiles.List(game, "").SequenceEqual(new[] { "config/" }), $"listing the top leaves out mods/ ({string.Join(", ", ModuleFiles.List(game, ""))})");

        Console.WriteLine("where requests may go:");
        foreach (var ip in new[] { "127.0.0.1", "10.1.2.3", "172.20.0.1", "192.168.0.10", "169.254.169.254", "100.64.1.1", "0.0.0.0", "::1", "fe80::1", "fd00::1", "::ffff:192.168.1.1" })
            Check(!ModuleNetwork.IsPublic(System.Net.IPAddress.Parse(ip)), $"{ip}: not the public internet");
        foreach (var ip in new[] { "93.184.216.34", "1.1.1.1", "2606:4700:4700::1111" })
            Check(ModuleNetwork.IsPublic(System.Net.IPAddress.Parse(ip)), $"{ip}: the public internet");
    }}

internal static class SandboxExtensions
{
    public static T Also<T>(this T value, Action<T> action)
    {
        action(value);
        return value;
    }
}