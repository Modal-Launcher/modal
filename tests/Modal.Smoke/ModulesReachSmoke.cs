using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Modal.Core;
using Modal.Core.Instances;
using Modal.Core.Loaders;
using Modal.Core.Modules;

namespace Modal.Smoke;

/// <summary>
/// The rest of module API 4 without a window: files a module brings, asking for more while it runs, messages, what it
/// does before a game, forms, schedules, secrets, the richer parts, options, and the setups kept of an instance.
/// </summary>
internal static class ModulesReachSmoke
{
    private sealed class Bridge : IModuleBridge
    {
        public readonly List<string> Logs = new();
        public readonly List<(int Id, string Name, string Args)> Actions = new();
        public readonly List<(int Id, string Json)> Popups = new();
        public readonly Dictionary<int, (double Ms, bool Repeat)> Timers = new();
        public readonly List<(int Token, bool Done, string Text)> Steps = new();
        public readonly Dictionary<int, (bool Ok, string Payload)> Answers = new();
        public readonly Dictionary<string, string?> Kept = new();
        public string? PageJson;
        public void Log(string line) => Logs.Add(line);
        public void Notify(string title, string message) => Logs.Add("note " + title);
        public void Card(string title, string text, string icon) { }
        public void Page(string json) => PageJson = json;
        public void Popup(int id, string json) => Popups.Add((id, json));
        public void Action(int id, string name, string argsJson) => Actions.Add((id, name, argsJson));
        public void Timer(int id, double milliseconds, bool repeat) => Timers[id] = (milliseconds, repeat);
        public void ClearTimer(int id) => Timers.Remove(id);
        public void LaunchStep(int token, bool done, string text) => Steps.Add((token, done, text));
        public void MessageAnswer(int token, bool ok, string payload) => Answers[token] = (ok, payload);
        public string? Secret(string name) => Kept.GetValueOrDefault(name);
        public void SetSecret(string name, string? value) => Kept[name] = value;
        public string Format(string kind, string value) => kind + ":" + value;
    }

    private static string Manifest(string more) => "{ \"id\": \"dev.test.reach\", \"name\": \"Reach\", \"version\": \"1.0.0\", \"api\": 4, \"main\": \"main.js\"" + (more.Length > 0 ? ", " + more : "") + " }";

    private static string? Refused(string more)
    {
        try { ModuleManifest.Parse(Manifest(more)); return null; }
        catch (ModuleException ex) { return ex.Message; }
    }

    private static (ModuleSandbox Box, Bridge Bridge) Start(string more, string code, string[]? granted = null, ModuleStorage? storage = null, Dictionary<string, string>? options = null,
        string language = "de-DE", params (string Name, string Text)[] files)
    {
        var json = Manifest(more);
        var bridge = new Bridge();
        var source = new ModuleSource(ModuleManifest.Parse(json), code) { ManifestJson = json, Files = files.Select(f => new KeyValuePair<string, byte[]>(f.Name, Encoding.UTF8.GetBytes(f.Text))).ToList() };
        var box = new ModuleSandbox(source, bridge, storage, options ?? new(), granted, new Dictionary<string, string> { ["version"] = "9.9", ["language"] = language });
        box.Start();
        return (box, bridge);
    }

    public static void Run(string temp, Action<bool, string> check)
    {
        Files(temp, check);
        Icons(temp, check);
        Asking(check);
        Talking(check);
        Time(temp, check);
        Parts(check);
        Options(check);
        SignIn(check);
        Snapshots(temp, check);
    }

    private static void Icons(string temp, Action<bool, string> check)
    {
        const string surface = "\"permissions\": [\"sidebar\"], \"files\": [\"img/bell.json\", \"img/x.png\"], \"sidebar\": { \"title\": \"Bell\", \"icon\": \"NAME\" }";
        check(ModuleManifest.Parse(Manifest(surface.Replace("NAME", "img/bell.json"))).Sidebar?.Icon == "img/bell.json", "the sidebar's icon can be one of its files");
        check(ModuleManifest.Parse(Manifest(surface.Replace("NAME", "book-open"))).Sidebar?.Icon == "book-open", "or one of Modal's, as before");
        check(Refused(surface.Replace("NAME", "img/other.json"))?.Contains("files") == true, "one it doesn't list: turned down");
        check(Refused(surface.Replace("NAME", "img/x.png"))?.Contains(".json") == true, "a picture: turned down, saying what it can be");
        check(Refused("\"icon\": \"img/bell.json\", \"files\": [\"img/bell.json\"]") is not null, "an icon file anywhere but the sidebar: turned down");

        string? Bad(string parts) { try { ModuleIcon.Parse("{ \"parts\": [" + parts + "] }"); return null; } catch (ModuleException ex) { return ex.Message; } }
        string Part(string more, string path = "M4 12h16") => $"{{ \"path\": \"{path}\"{(more.Length > 0 ? ", " + more : "")} }}";
        var icon = ModuleIcon.Parse("{ \"parts\": [" + Part("\"origin\": [12, 3], \"hover\": { \"turn\": [[0, 0], [0.1, 12, \"out\"], [0.5, 0, \"spring\"]] }") + ", " + Part("\"fill\": \"evenodd\", \"opacity\": 0, \"click\": { \"opacity\": [[0, 0], [1, 1], [2, 0]] }") + "] }");
        check(icon.Parts.Count == 2 && icon.Parts[0].OriginY == 3 && icon.Parts[0].Click is null && icon.Parts[0].Hover!.Tracks["turn"][1] == new ModuleIconKey(0.1, 12, ModuleIconEase.Out)
            && icon.Parts[1] is { Fill: true, EvenOdd: true, Opacity: 0 }, "an icon's parts and steps read");
        foreach (var path in new[] { "M4 12h16", "m4,12 l1-1.5.5-.5z", "M12 3a6 6 0 0 0-6 6c0 7-3 9-3 9h18", "M12 3a6 6 0 013 5", "M1e1 2E-1L3,4 5,6", "M2 2H20V20H2Z M6 6 18 18", "M3 3Q6 6 9 3T15 3S18 6 21 3" })
            check(Bad(Part("", path)) is null, $"the path {path} reads");
        foreach (var (path, what) in new[] { ("L4 4", "one that doesn't start with M"), ("M4", "one missing a number"), ("M4 4X9", "a letter paths don't have"), ("M4 4L", "a command with nothing after it"),
            ("M4 4a6 6 0 2 0 1 1", "an arc's flag that isn't 0 or 1"), ("M4 4L9999 4", "one that goes far off"), ("M4 4 url(x)", "something that isn't a path"), (new string(' ', 3), "an empty one") })
            check(Bad(Part("", path)) is not null, $"{what}: turned down");
        foreach (var (more, what) in new[]
        {
            ("\"fill\": \"#ff0000\"", "a colour"), ("\"opacity\": 2", "an opacity of 2"), ("\"origin\": [1]", "half a point"),
            ("\"hover\": { \"spin\": [[0, 0], [1, 0]] }", "a movement Modal doesn't know"), ("\"hover\": { \"x\": [[0, 0]] }", "a single step"),
            ("\"hover\": { \"x\": [[0, 0], [0.4, 3]] }", "one that doesn't end where it rests"), ("\"hover\": { \"x\": [[0, 0], [2, 0]] }", "a hover of 2 seconds"),
            ("\"click\": { \"x\": [[0, 0], [9, 0]] }", "a click of 9 seconds"), ("\"click\": { \"x\": [[0.5, 0], [0.2, 1], [1, 0]] }", "steps out of order"),
            ("\"click\": { \"scale\": [[0, 1], [0.2, 40], [1, 1]] }", "40 times as big"), ("\"click\": { \"x\": [[0, 0], [1, 0, \"wobble\"]] }", "an ease Modal doesn't know"),
            ("\"fill\": true, \"click\": { \"draw\": [[0, 0], [1, 1]] }", "drawing the line of a filled part"),
        })
            check(Bad(Part(more)) is not null, $"{what}: turned down ({Bad(Part(more))})");
        check(Bad(string.Join(", ", Enumerable.Repeat(Part(""), 17))) is not null && Bad("") is not null && Bad(Part("\"opacity\": 0")) is not null, "17 parts, none, or none that shows: turned down");

        // It's read with the module, so a broken one can't be added
        string Zip(string name, string bell)
        {
            var path = Path.Combine(temp, name + ".modalmodule");
            using var zip = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create);
            foreach (var (entry, text) in new[] { ("module.json", Manifest(surface.Replace("NAME", "img/bell.json"))), ("main.js", ""), ("img/bell.json", bell), ("img/x.png", "x") })
            {
                using var to = zip.CreateEntry(entry).Open();
                to.Write(Encoding.UTF8.GetBytes(text));
            }
            return path;
        }
        string? Why(string file) { try { ModuleStore.ReadPackage(file); return null; } catch (ModuleException ex) { return ex.Message; } }
        check(Why(Zip("bell", "{ \"parts\": [" + Part("") + "] }")) is null, "a module with an icon of its own reads");
        check(Why(Zip("bell-bad", "{ \"parts\": [" + Part("", "M4") + "] }")) is { } why && why.Contains("img/bell.json") && why.Contains("part 1"), "with a broken one it's turned down, saying where");

        var (box, bridge) = Start("\"permissions\": [\"sidebar\"], \"sidebar\": { \"title\": \"T\" }", "modal.sidebar.icon('flame'); modal.sidebar.icon(null); modal.sidebar.play();");
        check(bridge.Actions.Select(a => (a.Name, a.Args)).SequenceEqual(new[] { ("sidebar.icon", "[\"flame\"]"), ("sidebar.icon", "[null]"), ("sidebar.play", "[]") }), "a script can change its icon, put it back and play it");
        box.Dispose();
    }

    private static void Files(string temp, Action<bool, string> check)
    {
        Console.WriteLine("files a module brings:");
        const string listed = "\"files\": [\"lib/a.js\", \"lib/b.js\", \"data.json\", \"lang/de.json\", \"lang/en.json\", \"img/x.png\"]";
        var (box, bridge) = Start(listed, """
            const a = require("./lib/a.js");
            modal.log("a " + a.name + " " + a.both() + " same " + (require("lib/a") === a));
            modal.log("data " + require("./data.json").n + " " + modal.assets.json("data.json").n + " " + modal.assets.image("img/x.png"));
            modal.log(modal.t("hello", { who: "Alex" }) + "|" + modal.t("only") + "|" + modal.t("missing"));
            try { require("./nope.js"); } catch (e) { modal.log("no " + e.message.slice(0, 20)); }
            try { require("../../escape.js"); } catch (e) { modal.log("out " + e.message.slice(0, 13)); }
            try { modal.assets.text("img/x.png"); } catch (e) { modal.log("picture refused"); }
            """, files: new[]
        {
            ("lib/a.js", "const b = require('./b.js'); exports.name = 'A'; exports.both = () => exports.name + b.name;"), ("lib/b.js", "module.exports = { name: 'B', back: () => require('./a') };"),
            ("data.json", "{\"n\": 7}"), ("lang/de.json", "{\"hello\": \"Hallo {who}\"}"), ("lang/en.json", "{\"hello\": \"Hello {who}\", \"only\": \"Only English\"}"), ("img/x.png", "\u0001"),
        });
        check(bridge.Logs[0] == "a A AB same true", $"require runs its other files, once, and they can require each other ({bridge.Logs[0]})");
        check(bridge.Logs[1] == "data 7 7 asset:img/x.png", $"and reads its data and names its pictures ({bridge.Logs[1]})");
        check(bridge.Logs[2] == "Hallo Alex|Only English|missing", $"texts in the player's language, else English, else the key ({bridge.Logs[2]})");
        check(bridge.Logs[3].StartsWith("no There's no file") && bridge.Logs[4].StartsWith("out There's no") && bridge.Logs[5] == "picture refused", "a file it doesn't have, or outside it, isn't there");
        box.Dispose();

        foreach (var (name, why) in new[] { ("../x.js", "path"), ("/x.js", "path"), ("C:/x.js", "path"), ("a\\\\b.js", "path"), (".hidden.js", "path"), ("x.exe", "kind"), ("x.dll", "kind"), ("con.js", "device"), ("a/nul.txt", "device"), ("module.json", "twice"), ("MAIN.js", "twice"), ("x.js:y.txt", "stream"), ("a./b.js", "dot") })
            check(Refused($"\"files\": [\"{name}\"]") is not null, $"a file called {name}: turned down ({why})");
        check(Refused("\"files\": [\"a.js\", \"a.js/b.js\"]") is not null, "a file and a folder of the same name: turned down");

        // Through a package and Modal's own copy
        var json = Manifest("\"files\": [\"lib/a.js\", \"img/x.png\"]");
        string Zip(string name, params (string, byte[])[] entries)
        {
            var path = Path.Combine(temp, name + ".modalmodule");
            using var zip = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create);
            foreach (var (entry, bytes) in entries) { using var to = zip.CreateEntry(entry).Open(); to.Write(bytes); }
            return path;
        }
        var picture = new byte[] { 0x89, 0x50, 0, 255, 13, 10 };
        var read = ModuleStore.ReadPackage(Zip("files", ("module.json", Encoding.UTF8.GetBytes(json)), ("main.js", Array.Empty<byte>()), ("lib/a.js", "1"u8.ToArray()), ("img/x.png", picture), ("extra.js", "2"u8.ToArray())));
        var paths = new ModalPaths(Path.Combine(temp, "reach"));
        paths.EnsureCreated();
        var store = new ModuleStore(paths);
        store.Install(read);
        var kept = store.LoadAll().Single();
        check(kept.File("img/x.png")!.SequenceEqual(picture) && kept.Files.Count == 2 && kept.Fingerprint == read.Fingerprint && kept.IsSameAs(read), "its files go through a package and Modal's copy unchanged, byte for byte");
        check(!File.Exists(Path.Combine(paths.Root, "modules", "dev.test.reach", "extra.js")), "one its module.json doesn't list is never unpacked");
        string? Why(Action run) { try { run(); return null; } catch (ModuleException ex) { return ex.Message; } }
        check(Why(() => ModuleStore.ReadPackage(Zip("missing", ("module.json", Encoding.UTF8.GetBytes(json)), ("main.js", Array.Empty<byte>())))) is { } missing && missing.Contains("lib/a.js"), "a file it lists but doesn't have: turned down, naming it");
        check(Why(() => ModuleStore.ReadPackage(Zip("huge", ("module.json", Encoding.UTF8.GetBytes(json)), ("main.js", Array.Empty<byte>()), ("lib/a.js", "1"u8.ToArray()), ("img/x.png", new byte[3 * 1024 * 1024])))) is { } huge && huge.Contains("bigger"), "a 3 MB picture: turned down");

        var secrets = new ModuleSecrets(store.SecretsFile("dev.test.reach"));
        secrets.Set("token", "very-secret-value");
        check(new ModuleSecrets(store.SecretsFile("dev.test.reach")).Get("token") == "very-secret-value", "a secret is there after a restart");
        check(!OperatingSystem.IsWindows() || !File.ReadAllText(store.SecretsFile("dev.test.reach")).Contains("very-secret-value"), "and isn't on the disk in the open");
        check(Why(() => secrets.Set("big", new string('x', 9000))) is not null, "a 9 KB secret: refused");
        store.Remove("dev.test.reach");
        check(!File.Exists(store.SecretsFile("dev.test.reach")), "removing the module takes its secrets too");
    }

    private static void Asking(Action<bool, string> check)
    {
        Console.WriteLine("asking for more later:");
        var (box, bridge) = Start("\"permissions\": [\"events\"], \"optional\": [\"notify\", \"worlds\"], \"reasons\": {\"worlds\": \"To back them up\"}", """
            modal.log([typeof modal.notify, typeof modal.worlds, modal.has("worlds"), modal.permissions.join("+")].join(" "));
            const later = () => [typeof modal.notify, typeof modal.worlds, modal.has("worlds"), modal.permissions.join("+")].join(" ");
            modal.on("permissionGranted", (e) => modal.log("got " + e.permission));
            modal.on("gameStarted", () => modal.request("worlds", "To back them up").then((yes) => modal.log("answer " + yes + " " + later())));
            """, granted: new[] { "events" });
        check(bridge.Logs[0] == "undefined undefined false events", $"what's optional isn't there at first ({bridge.Logs[0]})");
        box.Raise("gameStarted", new { });
        var ask = bridge.Actions.Single();
        check(ask.Name == "permissions.request" && ask.Args == "[\"worlds\",\"To back them up\"]", "it asks Modal, with its reason");
        box.Grant("worlds");
        box.CompleteAction(ask.Id, true, "true");
        check(bridge.Logs.Contains("got worlds") && bridge.Logs.Last() == "answer true undefined object true events+worlds", $"allowed, it's there at once, without starting again ({bridge.Logs.Last()})");
        box.Grant("unsafe");
        box.Raise("gameStarted", new { });
        check(!box.Permissions.Contains("unsafe"), "one it never named can't be given, whoever asks");
        box.Dispose();
        var all = Start("\"permissions\": [\"notify\"], \"optional\": [\"worlds\"]", "modal.log(typeof modal.notify + typeof modal.worlds)").Bridge.Logs.Single();
        check(all == "functionundefined", "with everything it asks for allowed, what's optional still isn't");
        check(ModuleConsent.StartsOn(ModuleManifest.KnownPermissions, false, false).SequenceEqual(new[]
            { "notify", "popup", "home", "sidebar", "sidebar.line", "discover", "settings", "instance.tab", "screens", "menus", "themes", "events", "launch.check", "platforms", "clipboard", "links", "files.user" }),
            "of everything a module can ask for, only what stays inside Modal starts on");
        check(ModuleManifest.KnownPermissions.Where(ModuleConsent.IsRisky).All(p => ModuleManifest.WarningPermissions.Contains(p) || p == "unsafe"), "every other one is yellow or red");
    }

    private static void Talking(Action<bool, string> check)
    {
        Console.WriteLine("talking:");
        check(Refused("\"permissions\": [\"modules\"]") is not null && Refused("\"talksTo\": [\"dev.other.one\"]") is not null, "\"modules\" and the modules it talks to go together");
        check(Refused("\"permissions\": [\"signin\"]") is not null, "\"signin\" without the internet: turned down");
        check(Refused("\"updates\": \"http://example.com/x.json\"") is not null && Refused("\"updates\": \"https://192.168.1.1/x.json\"") is not null && Refused("\"updates\": \"https://example.com/x.json\"") is null, "\"updates\" is an https site, or turned down");

        var (box, bridge) = Start("\"permissions\": [\"modules\", \"network\", \"launch.check\", \"popup\", \"menus\"], \"talksTo\": [\"dev.other.one\"], \"network\": [\"example.com\"]", """
            modal.modules.onMessage((m) => m.data.n > 5 ? Promise.reject(new Error("too big")) : { from: m.from, twice: m.data.n * 2 });
            modal.beforeLaunch(async (game, step) => { step.status("Backing up " + game.instance); await new Promise((r) => setTimeout(r, 20)); });
            modal.menus.add("instance", { title: "Back up now", icon: "save" }, (i) => modal.log("menu " + i.name));
            modal.shortcuts.add("Ctrl+Shift+B", "Back up", () => modal.log("key"));
            const s = modal.socket("wss://example.com/live", { onOpen: () => { modal.log("open"); s.send({ hi: 1 }); }, onMessage: (t) => modal.log("got " + t), onClose: (why) => modal.log("closed " + why) });
            modal.ask({ title: "Who?", fields: [{ name: "who", label: "Name", value: "Alex" }, { name: "n", label: "How many", type: "number", value: 3 }, { name: "ok", label: "Sure", type: "toggle" }] }).then((v) => modal.log("form " + JSON.stringify(v)));
            """);
        box.Message(1, "dev.other.one", "{\"n\":4}");
        box.Message(2, "dev.other.one", "{\"n\":9}");
        check(bridge.Answers[1] == (true, "{\"from\":\"dev.other.one\",\"twice\":8}") && bridge.Answers[2] is { Ok: false, Payload: "too big" }, "a message is answered with what its handler gives back, or why not");

        box.BeforeLaunch(5, "{\"instance\":\"Survival\"}");
        check(bridge.Steps.Single() == (5, false, "Backing up Survival"), "before a game starts it says what it's doing, and the game waits");
        box.FireTimer(bridge.Timers.Last(t => !t.Value.Repeat).Key);
        check(bridge.Steps.Last() == (5, true, ""), "and goes on once it's done");

        var menu = bridge.Actions.First(a => a.Name == "menus.set");
        using (var args = JsonDocument.Parse(menu.Args))
        using (var rows = JsonDocument.Parse(args.RootElement[1].GetString()!))
            box.Press("menus:instance", rows.RootElement[0].GetProperty("onPress").GetProperty("__fn").GetInt32(), "{\"name\":\"Creative\"}");
        check(bridge.Logs.Last() == "menu Creative", "a row in a menu runs with what the menu was about");

        var socket = bridge.Actions.First(a => a.Name == "socket.open");
        box.CompleteAction(socket.Id, true, "{\"open\":true}");
        box.Socket(1, "open", "");
        box.Socket(1, "message", "hello");
        box.Socket(1, "close", "bye");
        box.Socket(1, "message", "late");
        check(bridge.Logs.TakeLast(3).SequenceEqual(new[] { "open", "got hello", "closed bye" }) && bridge.Actions.Last() is { Name: "socket.send" }, "a live connection opens, hears, sends and closes, and nothing comes after");

        var popup = ModulePopup.Parse(bridge.Popups.Single().Json);
        box.Press("popup:" + bridge.Popups[0].Id, popup.Body!.Children[0].OnPress!.Value, "\"Sam\"");
        box.Press("popup:" + bridge.Popups[0].Id, popup.Buttons[1].OnPress!.Value);
        check(bridge.Logs.Last() == "form {\"who\":\"Sam\",\"n\":3,\"ok\":false}", $"a form gives back what was filled in ({bridge.Logs.Last()})");
        box.PopupClosed(bridge.Popups[0].Id);
        check(bridge.Logs.Count(l => l.StartsWith("form")) == 1, "closing it afterwards changes nothing");
        box.Dispose();

        var (quiet, qb) = Start("\"permissions\": [\"launch.check\", \"popup\"]", "modal.ask({ title: \"x\" }).then((v) => modal.log(\"closed \" + v));");
        quiet.PopupClosed(qb.Popups[0].Id);
        check(qb.Logs.Last() == "closed null", "a form closed with its X gives back nothing");
        quiet.BeforeLaunch(1, "{}");
        check(qb.Steps.Single().Done, "a module with nothing to do before a game lets it start at once");
        quiet.Dispose();
    }

    private static void Time(string temp, Action<bool, string> check)
    {
        Console.WriteLine("schedules and helpers:");
        var storage = new ModuleStorage(Path.Combine(temp, "schedule.json"));
        var (box, bridge) = Start("", """
            modal.schedule.daily("00:00", () => modal.log("ran"), { catchUp: "nightly" });
            modal.schedule.every(30, () => modal.log("half hour"));
            try { modal.schedule.daily("25:00", () => {}); } catch (e) { modal.log("bad time"); }
            const one = modal.storage.in("one"), two = modal.storage.in("two");
            one.set("k", 1); two.set("k", 2);
            modal.log(one.get("k") + "" + two.get("k") + modal.storage.get("one/k"));
            modal.log(modal.util.sha256("abc").slice(0, 8) + " " + modal.util.fromBase64(modal.util.toBase64("Zoë")) + " " + /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/.test(modal.util.uuid()));
            modal.log(modal.format.bytes(1024));
            modal.secrets.set("t", "v"); modal.log("secret " + modal.secrets.get("t") + " " + modal.secrets.get("none"));
            """, storage: storage);
        check(bridge.Logs[0] == "bad time" && bridge.Logs[1] == "121", $"storage can be kept apart by name ({bridge.Logs[1]})");
        check(bridge.Logs[2] == "ba7816bf Zoë true" && bridge.Logs[3] == "bytes:1024" && bridge.Logs[4] == "secret v null", $"hashes, base64, ids, sizes and secrets ({bridge.Logs[2]})");
        check(bridge.Timers.Values.Any(t => t is { Repeat: true, Ms: 1_800_000 }) && bridge.Timers.Values.Where(t => !t.Repeat).All(t => t.Ms <= 6 * 3600 * 1000), "a schedule waits in steps of a few hours at most");
        box.Dispose();
        storage.Set("schedule/nightly", DateTimeOffset.Now.AddDays(-3).ToUnixTimeMilliseconds().ToString());
        var (late, lb) = Start("", "modal.schedule.daily(\"00:00\", () => modal.log(\"ran\"), { catchUp: \"nightly\" });", storage: storage);
        var due = lb.Timers.Single();
        late.FireTimer(due.Key);
        check(due.Value.Ms <= 10 && lb.Logs.SequenceEqual(new[] { "ran" }) && lb.Timers.Count == 2, "a daily one missed while Modal was closed runs once, then waits for tomorrow");
        late.Dispose();

        foreach (var (a, b, newer) in new[] { ("1.10.0", "1.9.2", true), ("1.0.0", "1.0.0", false), ("1.0", "1.0.1", false), ("v2.0", "1.9", true), ("1.0.0", "1.0.0-beta", true), ("1.0.0-beta", "1.0.0", false), ("latest", "1.0.0", false), ("1.0.0.1", "1.0.0", true) })
            check(ModuleVersions.IsNewer(a, b) == newer, $"{a} is {(newer ? "" : "not ")}newer than {b}");
    }

    private static void Parts(Action<bool, string> check)
    {
        Console.WriteLine("richer parts:");
        var (box, bridge) = Start("\"permissions\": [\"sidebar\"], \"sidebar\": { \"title\": \"Parts\" }", """
            const ui = modal.ui;
            modal.sidebar.render(() => ui.column(
              ui.table(["Mod", "Size"], [["Sodium", 1.5], ["Lithium"], ["A", "B", "too many"]], (row) => modal.log("row " + row)),
              ui.slider("Memory", 4, (v) => modal.log("slid " + v), { min: 1, max: 16, step: 0.5, aside: " GB" }),
              ui.color("Accent", "#ff0000", () => {}),
              ui.lines([{ text: "Players", values: [1, 2, "x", 4] }], ["Mon", "Thu"]),
              ui.sortable([Object.assign(ui.text("One"), { id: "one" }), Object.assign(ui.text("Two"), { id: "two" })], (ids) => modal.log("order " + ids.join(","))),
              ui.markdown("# Title\n\n**bold**"), ui.code("a\n\tb"), ui.details("More", {}, ui.text("inside")), ui.spinner("Wait"), ui.drop("Drop it", () => {}, { choices: ["json"] }), ui.number("N", 5, () => {})));
            """);
        var page = ModuleNode.Parse(bridge.PageJson!);
        ModuleNode Part(string type) => page.Children.Single(c => c.Type == type);
        check(Part("table") is { Columns.Count: 2, Cells.Count: 3 } table && table.Cells[0][1] == "1.5" && table.Cells[1][1] == "" && table.Cells[2].Count == 2, "a table's rows are as wide as its headings");
        box.Press("page", Part("table").OnPress!.Value, "2");
        box.Press("page", Part("slider").OnPress!.Value, "8.5");
        box.Press("page", Part("sortable").OnPress!.Value, "[\"two\",\"one\"]");
        check(bridge.Logs.SequenceEqual(new[] { "row 2", "slid 8.5", "order two,one" }), $"pressing a row, sliding and ordering reach it ({string.Join("; ", bridge.Logs)})");
        check(Part("slider") is { Min: 1, Max: 16, Step: 0.5 } && Part("lines").Children[0].Numbers.SequenceEqual(new[] { 1, 2, 0, 4.0 }) && Part("code").Text == "a\n\tb" && Part("details").Children.Count == 1
            && Part("sortable").Children[1].Id == "two" && Part("drop").Choices.Single() == "json", "the others arrive as they were made");
        box.Dispose();
        var rows = string.Join(",", Enumerable.Repeat("[\"a\"]", 3000));
        check(ModuleNode.Parse("{\"type\":\"table\",\"columns\":[\"x\"],\"rows\":[" + rows + "]}").Cells.Count == ModuleNode.MaxRows, "3000 rows are cut at 500");
        check(ModuleNode.Parse("{\"type\":\"table\",\"columns\":[\"x\"],\"rows\":[" + rows + "]}", 200).Cells.Count < 200, "and fewer inside another screen");
    }

    private static void Options(Action<bool, string> check)
    {
        Console.WriteLine("options:");
        const string options = "\"options\": [ { \"key\": \"n\", \"label\": \"N\", \"type\": \"number\", \"min\": 1, \"max\": 10, \"default\": 5 }, { \"key\": \"t\", \"label\": \"T\", \"type\": \"text\" }, { \"key\": \"c\", \"label\": \"C\", \"type\": \"color\", \"default\": \"#112233\" } ]";
        string Read(Dictionary<string, string>? saved) => Start(options, "modal.log(JSON.stringify(modal.options))", options: saved).Bridge.Logs.Single();
        check(Read(null) == "{\"n\":5,\"t\":\"\",\"c\":\"#112233\"}", $"numbers, texts and colours start at their defaults ({Read(null)})");
        check(Read(new() { ["n"] = "99", ["t"] = "hi", ["c"] = "red" }) == "{\"n\":10,\"t\":\"hi\",\"c\":\"#112233\"}", "a saved one that can't be is brought back to one that can");
        check(Refused("\"options\": [ { \"key\": \"n\", \"type\": \"number\", \"min\": 5, \"max\": 1 } ]") is not null && Refused("\"options\": [ { \"key\": \"c\", \"type\": \"color\", \"default\": \"red\" } ]") is not null, "a number that can't be anything, a colour that isn't one: turned down");
        check(Refused("\"options\": [" + string.Join(",", Enumerable.Range(0, 17).Select(i => $"{{ \"key\": \"k{i}\", \"type\": \"toggle\" }}")) + "]") is not null, "17 options: turned down");
    }

    private static void SignIn(Action<bool, string> check)
    {
        Console.WriteLine("signing in:");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var at = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var code = ModuleSignIn.WaitForCodeAsync(listener, "the-state", limit.Token);
        using var http = new HttpClient();
        var guess = http.GetAsync(at + "/callback?code=stolen&state=wrong").GetAwaiter().GetResult();
        var other = http.GetAsync(at + "/favicon.ico").GetAwaiter().GetResult();
        check(guess.StatusCode == HttpStatusCode.NotFound && other.StatusCode == HttpStatusCode.NotFound && !code.IsCompleted, "an answer to another request, or anything else that knocks, is told no");
        var real = http.GetAsync(at + "/callback?state=the-state&code=a%2Fb").GetAwaiter().GetResult();
        check(real.IsSuccessStatusCode && code.GetAwaiter().GetResult() == "a/b", "the real one is taken, once");
        var refused = ModuleSignIn.WaitForCodeAsync(listener, "s2", limit.Token);
        http.GetAsync(at + "/callback?state=s2&error=access_denied").GetAwaiter().GetResult();
        string? why = null;
        try { refused.GetAwaiter().GetResult(); } catch (ModuleException ex) { why = ex.Message; }
        check(why?.Contains("access_denied") == true, "saying no on the site is heard as a no");
    }

    private static void Snapshots(string temp, Action<bool, string> check)
    {
        Console.WriteLine("setups to go back to:");
        var instance = new Instance(Path.Combine(temp, "snap", "one"), new InstanceConfig { Name = "One", GameVersion = "1.20.1", Loader = LoaderType.Fabric, LoaderVersion = "0.15" });
        var kept = Path.Combine(temp, "snap-kept");
        var game = instance.GameDirectory;
        void Put(string path, string text) { Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(game, path))!); File.WriteAllText(Path.Combine(game, path), text); }
        string? Get(string path) => File.Exists(Path.Combine(game, path)) ? File.ReadAllText(Path.Combine(game, path)) : null;
        Put("mods/sodium.jar", "old"); Put("config/a/b.json", "1"); Put("options.txt", "fov:1"); Put("saves/World/level.dat", "day 1");
        File.WriteAllText(instance.ModIndexPath, "{\"old\":true}");
        var made = InstanceSnapshots.Create(instance, kept, "Before the update");
        check(InstanceSnapshots.List(kept).Single() is { Note: "Before the update" } && made.Size > 0, "it's kept, with its note");

        File.Delete(Path.Combine(game, "mods/sodium.jar"));
        Put("mods/new.jar", "new"); Put("config/a/b.json", "2"); Put("kubejs/x.js", "added since"); Put("saves/World/level.dat", "day 90");
        File.WriteAllText(instance.ModIndexPath, "{\"old\":false}");
        (instance.Config.GameVersion, instance.Config.LoaderVersion) = ("1.21.1", "0.16");
        InstanceSnapshots.Restore(instance, InstanceSnapshots.Find(kept, made.Name)!);
        check(Get("mods/sodium.jar") == "old" && Get("mods/new.jar") is null && Get("config/a/b.json") == "1" && Get("options.txt") == "fov:1" && Get("kubejs/x.js") is null, "going back: mods, configs and options as they were, and what came since gone");
        check(Get("saves/World/level.dat") == "day 90", "worlds stay as they are now");
        check(instance.Config is { GameVersion: "1.20.1", LoaderVersion: "0.15" } && File.ReadAllText(instance.ModIndexPath).Contains("true"), "the game and loader version go back with the mods made for them");
        check(!Directory.EnumerateFileSystemEntries(instance.Directory).Any(e => Path.GetFileName(e).StartsWith(".modal-back")), "nothing is left behind");

        // A file the game holds open: all of it goes back to how it was
        if (OperatingSystem.IsWindows())
        {
            Put("mods/new.jar", "new"); Put("config/a/b.json", "3");
            var failed = false;
            using (File.Open(Path.Combine(game, "options.txt"), FileMode.Open, FileAccess.Read, FileShare.None))
                try { InstanceSnapshots.Restore(instance, InstanceSnapshots.Find(kept, made.Name)!); } catch (IOException) { failed = true; }
            check(failed && Get("mods/new.jar") == "new" && Get("config/a/b.json") == "3" && Get("options.txt") == "fov:1", "one file in use and nothing changes: never half and half");
        }
        check(InstanceSnapshots.Find(kept, "../snap/one/instance.json") is null && InstanceSnapshots.Find(kept, "x.zip") is null, "only a name Modal gave finds one");
    }
}
