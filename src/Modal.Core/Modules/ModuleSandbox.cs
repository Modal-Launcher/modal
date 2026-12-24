using System.Text.Json;
using Jint;
using Jint.Native;
using Jint.Runtime;

namespace Modal.Core.Modules;

/// <summary>
/// What a running module reaches outside its sandbox: Modal decides what each of these does (and the ones a bridge
/// doesn't offer refuse, in words).
/// </summary>
public interface IModuleBridge
{
    void Log(string line);
    void Notify(string title, string message);

    /// <summary>The module's card on Home; an empty title takes it away.</summary>
    void Card(string title, string text, string icon);

    /// <summary>"popup": a pop-up of its own (<see cref="ModulePopup"/> as JSON), numbered so its buttons find it.</summary>
    void Popup(int id, string json) => throw new ModuleException("Pop-ups aren't available here.");

    /// <summary>"popup": one that's open, drawn again, or closed (<paramref name="json"/> null).</summary>
    void PopupAgain(int id, string? json) { }

    /// <summary>"sidebar": its page, drawn again (<see cref="ModuleNode"/> as JSON).</summary>
    void Page(string json) { }

    /// <summary>"discover": the results of search number <paramref name="token"/> ({"items": [...]}).</summary>
    void Results(int token, string json) { }

    void ResultsFailed(int token, string message) { }

    /// <summary>"network": a request, answered later through <see cref="ModuleSandbox.CompleteHttp"/>. Throws when it isn't allowed.</summary>
    void Http(int id, string method, string url, string headersJson, string? body) => throw new ModuleException("The internet isn't available here.");

    /// <summary>"instances.read": the instances, as JSON.</summary>
    string Instances() => "[]";

    string ReadFile(string instance, string path) => throw new ModuleException("Instance files aren't available here.");
    void WriteFile(string instance, string path, string text) => throw new ModuleException("Instance files aren't available here.");
    string ListFiles(string instance, string folder) => "[]";

    /// <summary>"settings.tab": its section in Settings, drawn again.</summary>
    void SettingsPage(string json) { }

    /// <summary>
    /// API 3: something done in Modal (adding a mod, reading a log…), by name, answered later through
    /// <see cref="ModuleSandbox.CompleteAction"/>. Modal checks the permission and limits for each, there.
    /// </summary>
    void Action(int id, string name, string argsJson) => throw new ModuleException($"{name} isn't available here.");

    /// <summary>"instances.play".</summary>
    void Launch(string instance) => throw new ModuleException("Starting games isn't available here.");
    void SetMemory(string instance, double megabytes) => throw new ModuleException("Changing memory isn't available here.");

    /// <summary>
    /// API 4: a timer (setTimeout, setInterval), fired later through <see cref="ModuleSandbox.FireTimer"/>. Every module
    /// has them; Modal decides how soon and how often.
    /// </summary>
    void Timer(int id, double milliseconds, bool repeat) { }

    void ClearTimer(int id) { }

    /// <summary>"notify" with a button: pressing it runs function <paramref name="fn"/> on surface "notify:<paramref name="id"/>".</summary>
    void NotifyButton(string title, string message, string button, int id, int fn) => Notify(title, message);

    /// <summary>"instance.tab": its tab on <paramref name="instance"/>'s page, drawn again.</summary>
    void InstanceTab(string instance, string json) { }

    /// <summary>"launch.check": its answer to check <paramref name="token"/> (null: nothing to say, play on).</summary>
    void LaunchAnswer(int token, string? json) { }

    /// <summary>"launch.check": what it did before game <paramref name="token"/> starts is done (<paramref name="done"/>), or what it's doing now.</summary>
    void LaunchStep(int token, bool done, string text) { }

    /// <summary>"modules": its answer to another module's message (<paramref name="ok"/>: the answer as JSON; otherwise why not).</summary>
    void MessageAnswer(int token, bool ok, string payload) { }

    /// <summary>Its own secrets, kept encrypted (null: there's none by that name).</summary>
    string? Secret(string name) => null;
    void SetSecret(string name, string? value) => throw new ModuleException("Secrets aren't available here.");

    /// <summary>A size, length of time, date or number written the way Modal writes them.</summary>
    string Format(string kind, string value) => value;

    /// <summary>"screens": its part in <paramref name="slot"/> of a screen, for <paramref name="context"/> (an instance, a server, a project; "" for none).</summary>
    void Slot(string slot, string context, string json) { }
}

/// <summary>
/// One module's script, running in a JavaScript engine of its own. Nothing of .NET is reachable from it: no files, no
/// processes, no eval. The only way out is the <c>modal</c> object, which has only what the module asked for and was
/// allowed. Its functions stay inside: Modal knows them by number (a button's press, a search), and calls in by that.
/// Every call into it is limited in time, memory, statements and depth, so a module that loops forever is stopped
/// instead of stopping Modal.
/// </summary>
public sealed class ModuleSandbox : IDisposable
{
    /// <summary>
    /// How long one call may run. Endless loops are stopped well before by the statement limit; this is for slow calls
    /// (and leaves room for the engine's first start after Modal opens, which is slow on a slow PC).
    /// </summary>
    public static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(2);
    private const long MemoryLimit = 64 * 1024 * 1024;

    private readonly ModuleSource _source;
    private readonly IModuleBridge _bridge;
    private readonly ModuleStorage? _storage;
    private readonly Dictionary<string, object> _options;
    private readonly string _appJson;
    private volatile string[] _permissions;
    private readonly object _lock = new();
    private Engine? _engine;
    private JsValue? _exports;

    /// <param name="granted">What the player left on when adding it (null: everything it asks for that Modal offers).</param>
    /// <param name="app">What it may know about Modal itself (its version, its language), as <c>modal.app</c>.</param>
    public ModuleSandbox(ModuleSource source, IModuleBridge bridge, ModuleStorage? storage, IReadOnlyDictionary<string, string> options,
        IReadOnlyCollection<string>? granted = null, IReadOnlyDictionary<string, string>? app = null)
    {
        _appJson = JsonSerializer.Serialize(app ?? new Dictionary<string, string>());
        _source = source;
        _bridge = bridge;
        var allowed = granted?.Select(ModuleManifest.Current).OfType<string>().ToHashSet();
        _permissions = source.Manifest.Permissions.Where(p => allowed is null || allowed.Contains(p))
            .Concat(source.Manifest.Optional.Where(p => allowed?.Contains(p) == true)) // asked for later: only what was said yes to
            .Where(ModuleManifest.KnownPermissions.Contains).ToArray();
        _storage = storage; // its own data: every module has it
        _options = source.Manifest.Options.ToDictionary(o => o.Key!, o =>
        {
            return o.Read(options.TryGetValue(o.Key!, out var v) ? v : o.DefaultValue);
        });
    }

    /// <summary>What it may do, as it runs (asked for, offered by this Modal, and allowed).</summary>
    public IReadOnlyList<string> Permissions => _permissions;

    /// <summary>Runs the module's script once, as it's turned on. A script that fails throws, saying why in words.</summary>
    public void Start()
    {
        lock (_lock)
        {
            var engine = new Engine(o =>
            {
                o.LimitMemory(MemoryLimit);
                o.TimeoutInterval(TimeLimit);
                o.MaxStatements(2_000_000);
                o.LimitRecursion(256);
                o.Strict();
                o.DisableStringCompilation(); // no eval or new Function: a module's code is what's in its file
                o.CatchClrExceptions(e => e is ModuleException); // "not allowed", "too much to store" reach the script as errors
            });
            var host = new Dictionary<string, Delegate>
            {
                ["log"] = new Action<string>(line => _bridge.Log(line)),
                ["notify"] = new Action<string, string>((title, message) => { Need("notify"); _bridge.Notify(title, message); }),
                ["card"] = new Action<string, string, string>((title, text, icon) => { Need("home"); _bridge.Card(title, text, icon); }),
                ["get"] = new Func<string, string?>(key => _storage?.Get(key)),
                ["set"] = new Action<string, string?>((key, json) => _storage?.Set(key, json)),
                ["popup"] = new Action<double, string>((id, json) => _bridge.Popup((int)id, json)),
                ["popupAgain"] = new Action<double, string?>((id, json) => _bridge.PopupAgain((int)id, json)),
                ["page"] = new Action<string>(json => _bridge.Page(json)),
                ["results"] = new Action<double, string>((token, json) => _bridge.Results((int)token, json)),
                ["resultsFailed"] = new Action<double, string>((token, message) => _bridge.ResultsFailed((int)token, message)),
                ["http"] = new Action<double, string, string, string, string?>((id, method, url, headers, body) => _bridge.Http((int)id, method, url, headers, body)),
                ["instances"] = new Func<string>(() => _bridge.Instances()),
                ["readFile"] = new Func<string, string, string>((instance, path) => _bridge.ReadFile(instance, path)),
                ["writeFile"] = new Action<string, string, string>((instance, path, text) => _bridge.WriteFile(instance, path, text)),
                ["listFiles"] = new Func<string, string, string>((instance, folder) => _bridge.ListFiles(instance, folder)),
                ["launch"] = new Action<string>(instance => _bridge.Launch(instance)),
                ["memory"] = new Action<string, double>((instance, mb) => _bridge.SetMemory(instance, mb)),
                ["settingsPage"] = new Action<string>(json => _bridge.SettingsPage(json)),
                ["action"] = new Action<double, string, string>((id, name, args) => _bridge.Action((int)id, name, args)),
                ["timer"] = new Action<double, double, bool>((id, ms, repeat) => _bridge.Timer((int)id, ms, repeat)),
                ["clearTimer"] = new Action<double>(id => _bridge.ClearTimer((int)id)),
                ["notifyButton"] = new Action<string, string, string, double, double>((title, message, button, id, fn) => { Need("notify"); _bridge.NotifyButton(title, message, button, (int)id, (int)fn); }),
                ["instanceTab"] = new Action<string, string>((instance, json) => _bridge.InstanceTab(instance, json)),
                ["launchAnswer"] = new Action<double, string?>((token, json) => _bridge.LaunchAnswer((int)token, json)),
                ["slot"] = new Action<string, string, string>((slot, context, json) => _bridge.Slot(slot, context, json)),
                ["launchStep"] = new Action<double, bool, string>((token, done, text) => _bridge.LaunchStep((int)token, done, text)),
                ["messageAnswer"] = new Action<double, bool, string>((token, ok, payload) => _bridge.MessageAnswer((int)token, ok, payload)),
                ["secret"] = new Func<string, string?>(name => _bridge.Secret(name)),
                ["setSecret"] = new Action<string, string?>((name, value) => _bridge.SetSecret(name, value)),
                ["format"] = new Func<string, string, string>((kind, value) => _bridge.Format(kind, value)),
                ["file"] = new Func<string, string?>(name => _source.File(name) is { } bytes && !IsPicture(name) ? new System.Text.UTF8Encoding(false).GetString(bytes).TrimStart('\uFEFF') : null),
                ["sha256"] = new Func<string, string>(text => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))).ToLowerInvariant()),
                ["random"] = new Func<double, string>(count => Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes((int)Math.Clamp(double.IsFinite(count) ? count : 16, 1, 1024))).ToLowerInvariant()),
                ["base64"] = new Func<string, bool, string>(Base64),
            };
            foreach (var (name, fn) in host) engine.SetValue("__h_" + name, fn);
            engine.SetValue("__h_perms", JsonSerializer.Serialize(_permissions));
            engine.SetValue("__h_options", JsonSerializer.Serialize(_options));
            engine.SetValue("__h_app", _appJson);
            engine.SetValue("__h_files", JsonSerializer.Serialize(_source.Manifest.Files));
            Guard(engine, () =>
            {
                engine.Execute(Prelude, "modal");
                _exports = engine.GetValue("__exports");
                foreach (var name in host.Keys.Select(k => "__h_" + k).Concat(new[] { "__h_perms", "__h_options", "__h_app", "__h_files", "__exports" }))
                    engine.Global.Delete(name);
                _engine = engine;
                // Its other code, each file a function of its own that runs the first time it's required
                foreach (var (name, bytes) in _source.Files.Where(x => x.Key.EndsWith(".js", StringComparison.OrdinalIgnoreCase)))
                    engine.Execute($"__define({JsonSerializer.Serialize(name)}, function (module, exports, require) {{ "
                        + new System.Text.UTF8Encoding(false).GetString(bytes).TrimStart('\uFEFF') + "\n});", name);
                engine.Global.Delete("__define");
                engine.Execute(_source.Code, _source.Manifest.Main);
            });
        }
    }

    /// <summary>Checked here too: the script can change what the prelude's own check relies on (Array.prototype.indexOf).</summary>
    private void Need(string permission)
    {
        if (!_permissions.Contains(permission)) throw new ModuleException($"That needs the \"{permission}\" permission");
    }

    private static bool IsPicture(string name) => Path.GetExtension(name).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".webp" or ".gif";

    private static string Base64(string text, bool decode)
    {
        if (!decode) return Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(text));
        try
        {
            return System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(text));
        }
        catch (FormatException)
        {
            throw new ModuleException("That isn't base64.");
        }
    }

    /// <summary>
    /// The player said yes to something it asked for while running: it's there from now on, without starting again (what
    /// it's in the middle of goes on).
    /// </summary>
    public void Grant(string permission)
    {
        if (_permissions.Contains(permission) || !_source.Manifest.Everything.Contains(permission) || !ModuleManifest.KnownPermissions.Contains(permission)) return;
        _permissions = _permissions.Append(permission).ToArray();
        Call("granted", permission);
    }

    /// <summary>"launch.check": a game is about to start and can wait a little; it says through the bridge when it's done.</summary>
    public void BeforeLaunch(int token, string gameJson) => Call("beforeLaunch", token, gameJson);

    /// <summary>"modules": a message from another module, answered through the bridge with <paramref name="token"/>.</summary>
    public void Message(int token, string from, string json) => Call("message", token, from, json);

    /// <summary>"network": something on one of its live connections (open, message, close).</summary>
    public void Socket(int id, string kind, string data) => Call("socket", id, kind, data);

    /// <summary>Tells the module something happened (if it listens for it). Failing, it throws, saying why.</summary>
    public void Raise(string name, object payload)
    {
        if (!_permissions.Contains("events")) return;
        Call("dispatch", name, JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    /// <summary>One of its parts was pressed: the function it gave for that (by its number), on the surface it was drawn for.</summary>
    public void Press(string surface, int function, string? valueJson = null) => Call("press", surface, function, valueJson);

    /// <summary>"discover": its search for <paramref name="query"/>; the answer comes through the bridge with <paramref name="token"/>.</summary>
    public void Search(string query, int token) => Call("search", query, token);

    /// <summary>"sidebar": its page drawn again (shown, or asked for after a change).</summary>
    public void RenderPage() => Call("renderPage");

    /// <summary>The answer to request <paramref name="id"/>: {"status", "text"} as JSON, or why it failed.</summary>
    public void CompleteHttp(int id, bool ok, string payload) => Call("httpDone", id, ok, payload);

    /// <summary>"settings.tab": its section drawn again (shown, or asked for after a change).</summary>
    public void RenderSettings() => Call("renderSettings");

    /// <summary>The answer to action <paramref name="id"/>: what it returned as JSON, or why it failed.</summary>
    public void CompleteAction(int id, bool ok, string payload) => Call("actionDone", id, ok, payload);

    /// <summary>Its pop-up was closed: its functions can go.</summary>
    public void PopupClosed(int id) => Call("popupClosed", id);

    /// <summary>Timer <paramref name="id"/> is due.</summary>
    public void FireTimer(int id) => Call("timer", id);

    /// <summary>"instance.tab": its tab on an instance's page ({id, name, version, loader} as JSON), drawn.</summary>
    public void RenderInstance(string instance, string infoJson) => Call("renderInstance", instance, infoJson);

    /// <summary>"screens": its part in a screen's <paramref name="slot"/>, for what that screen shows (as JSON), drawn.</summary>
    public void RenderSlot(string slot, string context, string infoJson) => Call("renderSlot", slot, context, infoJson);

    /// <summary>"launch.check": a game is about to start; the answer comes through the bridge with <paramref name="token"/>.</summary>
    public void LaunchCheck(int token, string gameJson) => Call("launchCheck", token, gameJson);

    /// <summary>New lines from something it watches ("logs:&lt;instance&gt;", "servers:&lt;server&gt;"), as a JSON list.</summary>
    public void Feed(string key, string linesJson) => Call("feed", key, linesJson);

    private void Call(string export, params object?[] args)
    {
        lock (_lock)
        {
            if (_engine is not { } engine || _exports is not { } exports) return;
            var fn = exports.AsObject().Get(export);
            Guard(engine, () => engine.Invoke(fn, args.Select(a => a is null ? JsValue.Null : JsValue.FromObject(engine, a)).ToArray()));
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _engine?.Dispose();
            _engine = null;
            _exports = null;
        }
    }

    /// <summary>Runs a call, then whatever it left waiting (promises that settled), within the limits.</summary>
    private static void Guard(Engine engine, Action run)
    {
        try
        {
            run();
            engine.Advanced.ProcessTasks();
        }
        catch (TimeoutException)
        {
            throw new ModuleException($"It ran for longer than {TimeLimit.TotalSeconds:0.#} seconds at once, so it was stopped.");
        }
        catch (StatementsCountOverflowException)
        {
            throw new ModuleException("It kept running without a pause, so it was stopped.");
        }
        catch (MemoryLimitExceededException)
        {
            throw new ModuleException($"It used more than {MemoryLimit / 1024 / 1024} MB of memory, so it was stopped.");
        }
        catch (RecursionDepthOverflowException)
        {
            throw new ModuleException("It called itself too many times over, so it was stopped.");
        }
        catch (JavaScriptException ex)
        {
            var error = ex.Error.ToString();
            var where = ex.Location.Start.Line > 0 && !error.Contains(".js:", StringComparison.Ordinal) ? $" (line {ex.Location.Start.Line})" : "";
            throw new ModuleException($"{error}{where}");
        }
        catch (ModuleException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new ModuleException(ex.Message);
        }
    }

    /// <summary>
    /// Builds <c>modal</c> from the host's functions (taken away from the global scope afterwards, so only this object
    /// reaches them), with only the parts its permissions allow. Functions in what it draws are swapped for numbers on
    /// the way out and found by them on the way back in; the last three drawings' are kept. What it draws can be a
    /// promise (looked up first, drawn when it's ready).
    /// </summary>
    private const string Prelude = """
        "use strict";
        (function (g) {
          const H = {};
          for (const k of ["log", "notify", "card", "get", "set", "popup", "popupAgain", "page", "results", "resultsFailed", "http", "instances",
                           "readFile", "writeFile", "listFiles", "launch", "memory", "settingsPage", "action", "timer", "clearTimer",
                           "notifyButton", "instanceTab", "launchAnswer", "slot", "launchStep", "messageAnswer", "secret", "setSecret",
                           "format", "file", "sha256", "random", "base64"]) H[k] = g["__h_" + k];
          const perms = JSON.parse(g.__h_perms);
          const app = Object.freeze(JSON.parse(g.__h_app));
          const files = Object.freeze(JSON.parse(g.__h_files));
          const can = (p) => perms.indexOf(p) >= 0;
          const text = (v) => (v === undefined || v === null ? "" : String(v));
          const message = (e) => (e && e.message ? e.message : text(e));
          const EVENTS = ["gameStarted", "gameStopped", "instanceAdded", "instanceRemoved", "serverStarted", "serverStopped",
                          "gamePreparing", "gameCrashed", "modAdded", "modUpdated", "modRemoved", "screenshotTaken", "worldBackedUp",
                          "playerJoined", "playerLeft", "permissionGranted"];
          const handlers = {};
          for (const e of EVENTS) handlers[e] = [];
          const settle = (value, then, fail) => {
            try { Promise.resolve(value).then(then, (e) => fail(e)); } catch (e) { fail(e); }
          };

          // What it draws: functions become {__fn: n}, kept per surface until that surface is drawn again
          const surfaces = new Map();
          let fnSeq = 0;
          const pack = (surface, value) => {
            const fns = new Map();
            // (what's on the screen can be a drawing or two behind: a click on that still counts)
            fns.last = surfaces.get(surface);
            if (fns.last && fns.last.last) fns.last.last.last = undefined;
            surfaces.set(surface, fns);
            return JSON.stringify(value === undefined ? null : value, (k, v) => {
              if (typeof v !== "function") return v;
              fns.set(++fnSeq, v);
              return { __fn: fnSeq };
            });
          };
          // A drawing now, or once its promise settles
          const draw = (surface, value, send) => {
            if (value && typeof value.then === "function") value.then((v) => send(pack(surface, v)), (e) => H.log("Error drawing " + surface + ": " + message(e)));
            else send(pack(surface, value));
          };

          // Things done in Modal: asked for by name, answered later. Modal checks each against what was allowed.
          const pending = new Map();
          let callSeq = 0;
          const act = (name, ...args) => new Promise((resolve, reject) => {
            const id = ++callSeq;
            pending.set(id, { resolve, reject, action: true });
            try { H.action(id, name, JSON.stringify(args)); } catch (e) { pending.delete(id); reject(e); }
          });

          const need = (fn, what) => { if (typeof fn !== "function") throw new TypeError(what + " needs a function"); return fn; };

          // Its other files: code (require), texts and pictures
          const defined = new Map(), loaded = new Map();
          const resolve = (from, path) => {
            const at = path.charAt(0) === "." ? from.split("/").slice(0, -1) : [];
            for (const part of path.split("/")) { if (part === "..") { if (!at.length) return null; at.pop(); } else if (part && part !== ".") at.push(part); }
            const name = at.join("/");
            return [name, name + ".js", name + ".json", name + "/index.js"].find((n) => files.indexOf(n) >= 0) || null;
          };
          const requireFrom = (from) => (path) => {
            const name = resolve(from, text(path));
            if (!name) throw new Error("There's no file " + text(path) + " (its files are listed in module.json, as \"files\")");
            if (loaded.has(name)) return loaded.get(name).exports;
            const module = { exports: {} };
            if (/\.json$/i.test(name)) { module.exports = JSON.parse(H.file(name)); loaded.set(name, module); return module.exports; }
            const fn = defined.get(name);
            if (!fn) throw new Error(name + " isn't code");
            loaded.set(name, module); // before it runs, so two files can require each other
            try { fn(module, module.exports, requireFrom(name)); } catch (e) { loaded.delete(name); throw e; }
            return module.exports;
          };

          // Its texts in the player's language: lang/de-DE.json, else lang/de.json, else lang/en-US.json or lang/en.json
          let words = null;
          const readWords = (name) => { try { return files.indexOf(name) >= 0 ? JSON.parse(H.file(name)) : {}; } catch (e) { H.log(name + " isn't valid JSON"); return {}; } };
          const translate = (key, vars) => {
            if (!words) {
              const language = text(app.language || "en-US");
              words = [language, language.split("-")[0], "en-US", "en"].map((l) => readWords("lang/" + l + ".json"));
            }
            const found = words.find((w) => typeof w[key] === "string");
            return (found ? found[key] : text(key)).replace(/\{(\w+)\}/g, (m, name) => (vars && vars[name] !== undefined ? text(vars[name]) : m));
          };

          // Its own data, all of it or under a name of its own (one instance's, say)
          const storageAt = (prefix) => Object.freeze({
            get: (key) => { const v = H.get(prefix + text(key)); return v === null || v === undefined ? null : JSON.parse(v); },
            set: (key, value) => { const json = value === undefined ? undefined : JSON.stringify(value); H.set(prefix + text(key), json === undefined ? null : json); },
            remove: (key) => H.set(prefix + text(key), null),
            in: (name) => storageAt(prefix + text(name) + "/"),
          });

          const modal = {
            apiVersion: 4,
            options: Object.freeze(JSON.parse(g.__h_options)),
            app,
            log: (...parts) => H.log(parts.map(text).join(" ")),
            on: (event, fn) => {
              if (!can("events")) throw new Error('modal.on needs the "events" permission');
              if (!Object.prototype.hasOwnProperty.call(handlers, event)) throw new Error("There's no event called " + text(event) + " (there's " + EVENTS.join(", ") + ")");
              if (typeof fn !== "function") throw new TypeError("modal.on needs a function to call");
              handlers[event].push(fn);
            },
            // What it may do now, and asking for more ("optional" in its module.json): Modal asks the player
            has: (permission) => can(text(permission)),
            request: (permission, why) => (can(text(permission)) ? Promise.resolve(true) : act("permissions.request", text(permission), text(why))),
            // Its own data: JSON values, kept between runs, deleted with the module
            storage: storageAt(""),
            // Keys and tokens: encrypted on the disk
            secrets: Object.freeze({
              get: (name) => { const v = H.secret(text(name)); return v === undefined ? null : v; },
              set: (name, value) => H.setSecret(text(name), value === undefined || value === null ? null : text(value)),
              remove: (name) => H.setSecret(text(name), null),
            }),
            // Its own files
            assets: Object.freeze({
              list: () => files.slice(),
              text: (name) => { const v = H.file(text(name)); if (v === null || v === undefined) throw new Error("There's no text file " + text(name)); return v; },
              json: (name) => JSON.parse(modal.assets.text(name)),
              image: (name) => "asset:" + text(name),
            }),
            t: translate,
            // Sizes, times and dates the way Modal writes them, in the player's language
            format: Object.freeze({
              bytes: (n) => H.format("bytes", String(Number(n) || 0)),
              duration: (seconds) => H.format("duration", String(Number(seconds) || 0)),
              number: (n) => H.format("number", String(Number(n) || 0)),
              date: (when) => H.format("date", new Date(when).toISOString()),
              relative: (when) => H.format("relative", new Date(when).toISOString()),
            }),
            util: Object.freeze({
              uuid: () => { const h = H.random(16); return h.slice(0, 8) + "-" + h.slice(8, 12) + "-4" + h.slice(13, 16) + "-" + "89ab".charAt(parseInt(h.charAt(16), 16) % 4) + h.slice(17, 20) + "-" + h.slice(20); },
              random: (bytes) => H.random(Number(bytes) || 16),
              sha256: (t) => H.sha256(text(t)),
              toBase64: (t) => H.base64(text(t), false),
              fromBase64: (t) => H.base64(text(t), true),
            }),
            // Opens one of Modal's pages, when the player clicked: "home", "instances"…, or { instance, tab }, { project }, { server }
            open: (where) => act("modal.open", typeof where === "string" ? { page: where } : where || {}),
            // Parts to draw with (pages, pop-ups, tabs): plain objects, so these are only shortcuts
            ui: Object.freeze({
              text: (t, style) => ({ type: "text", text: t, style }),
              heading: (t) => ({ type: "text", text: t, style: "heading" }),
              button: (t, onPress, style, o) => Object.assign({ type: "button", text: t, onPress, style }, o),
              row: (...children) => ({ type: "row", children }),
              column: (...children) => ({ type: "column", children }),
              list: (...children) => ({ type: "list", children }),
              card: (o) => Object.assign({ type: "card" }, o),
              image: (url, o) => Object.assign({ type: "image", url }, o),
              badge: (t, o) => Object.assign({ type: "badge", text: t }, o),
              divider: () => ({ type: "divider" }),
              progress: (value, label, o) => Object.assign({ type: "progress", value, text: label }, o),
              section: (title, o, ...children) => Object.assign({ type: "section", title, children }, o),
              grid: (...children) => ({ type: "grid", children }),
              hero: (o, ...children) => Object.assign({ type: "hero", children }, o),
              stat: (value, label, o) => Object.assign({ type: "stat", text: value, title: label }, o),
              ring: (value, t, o) => Object.assign({ type: "ring", value, text: t }, o),
              chart: (bars, o) => Object.assign({ type: "chart", children: bars.map((b) => Object.assign({ type: "bar" }, b)) }, o),
              tabs: (tabs) => ({ type: "tabs", children: tabs.map((t) => Object.assign({ type: "tab" }, t)) }),
              rows: (...children) => ({ type: "rows", children }),
              item: (o, ...children) => Object.assign({ type: "item", children }, o),
              notice: (t, o) => Object.assign({ type: "notice", text: t }, o),
              empty: (title, t, icon) => ({ type: "empty", title, text: t, icon }),
              switch: (t, selected, onPress, o) => Object.assign({ type: "switch", title: t, selected: Boolean(selected), onPress }, o),
              select: (t, choices, choice, onPress, o) => Object.assign({ type: "select", title: t, choices, choice, onPress }, o),
              input: (t, value, onChange, o) => Object.assign({ type: "input", title: t, text: text(value), onPress: onChange }, o),
              number: (t, value, onChange, o) => Object.assign({ type: "number", title: t, value: Number(value) || 0, onPress: onChange }, o),
              slider: (t, value, onChange, o) => Object.assign({ type: "slider", title: t, value: Number(value) || 0, onPress: onChange }, o),
              color: (t, value, onChange, o) => Object.assign({ type: "color", title: t, text: text(value), onPress: onChange }, o),
              table: (columns, rows, onRow, o) => Object.assign({ type: "table", columns, rows, onPress: onRow }, o),
              lines: (series, labels, o) => Object.assign({ type: "lines", choices: labels || [], children: series.map((s) => Object.assign({ type: "line" }, s)) }, o),
              sortable: (items, onOrder) => ({ type: "sortable", children: items, onPress: onOrder }),
              markdown: (t) => ({ type: "markdown", text: t }),
              code: (t) => ({ type: "code", text: t }),
              details: (title, o, ...children) => Object.assign({ type: "details", title, children }, o),
              spinner: (t) => ({ type: "spinner", text: t }),
              drop: (t, onFile, o) => Object.assign({ type: "drop", title: t, onPress: onFile }, o),
            }),
          };

          // Timers, like a browser's: Modal decides how soon (an interval runs at most once a second)
          const timers = new Map();
          let timerSeq = 0;
          const startTimer = (fn, ms, args, repeat) => {
            if (typeof fn !== "function") throw new TypeError("A timer needs a function to call");
            if (timers.size >= 50) throw new Error("A module can have at most 50 timers at once");
            const id = ++timerSeq;
            timers.set(id, { fn, args, repeat });
            H.timer(id, Number(ms) || 0, repeat);
            return id;
          };
          const clearTimer = (id) => { if (timers.delete(id)) H.clearTimer(id); };

          // At a time: only while Modal is open. A named daily one can catch up on a day it was closed for.
          const DAY = 24 * 3600 * 1000;
          const at = (time, fn) => {
            const state = { id: 0, off: false };
            const wait = () => {
              const left = time - Date.now();
              // (in steps: a timer lasts a week at most, and the clock can be changed meanwhile)
              state.id = startTimer(() => { if (state.off) return undefined; if (Date.now() >= time) return fn(); wait(); return undefined; }, Math.min(Math.max(left, 10), 6 * 3600 * 1000), [], false);
            };
            wait();
            return () => { state.off = true; clearTimer(state.id); };
          };
          modal.schedule = Object.freeze({
            at: (when, fn) => { need(fn, "schedule.at"); const time = new Date(when).getTime(); if (!(time > 0)) throw new Error("When? A date, or its ISO text"); return at(time, fn); },
            every: (minutes, fn) => { const id = startTimer(need(fn, "schedule.every"), Math.max(1, Number(minutes) || 1) * 60000, [], true); return () => clearTimer(id); },
            daily: (clock, fn, o) => {
              need(fn, "schedule.daily");
              const parts = /^(\d{1,2}):(\d{2})$/.exec(text(clock));
              if (!parts || Number(parts[1]) > 23 || Number(parts[2]) > 59) throw new Error('What time? "18:30"');
              const key = o && o.catchUp ? "schedule/" + text(o.catchUp) : null;
              const today = () => { const d = new Date(); d.setHours(Number(parts[1]), Number(parts[2]), 0, 0); return d.getTime(); };
              let stop = null;
              const go = () => { if (key) modal.storage.set(key, Date.now()); next(); return fn(); };
              const next = () => {
                let time = today();
                if (time <= Date.now()) { const d = new Date(time); d.setDate(d.getDate() + 1); time = d.getTime(); }
                stop = at(time, go);
              };
              const last = key ? Number(modal.storage.get(key)) || 0 : 0;
              const due = today() <= Date.now() ? today() : today() - DAY;
              if (key && last > 0 && last < due) stop = at(Date.now(), go);
              else { if (key && last === 0) modal.storage.set(key, Date.now()); next(); }
              return () => stop && stop();
            },
          });

          const noteIds = [], openPopups = new Set(), popupClosed = new Map(), menus = new Map(), shortcuts = [], sockets = new Map();
          let taskSeq = 0, socketSeq = 0;
          let renderPage = null, searchFn = null, renderSettings = null, renderInstance = null, launchFn = null, beforeFn = null, messageFn = null;
          const drawPage = () => { if (renderPage) draw("page", renderPage(), H.page); };
          const drawSettings = () => { if (renderSettings) draw("settings", renderSettings(), H.settingsPage); };
          const shown = new Map();
          const drawInstance = (id) => {
            if (!renderInstance || !shown.has(id)) return;
            draw("instance:" + id, renderInstance(shown.get(id)), (json) => H.instanceTab(id, json));
          };
          const slotFns = new Map();
          const slotsShown = new Map();   // "slot|context" -> what the screen shows
          const rowsShown = new Map();    // the same for lists' rows, which there are many of
          const rowsFailed = new Set();
          const isRow = (slot) => slot.slice(-4) === ".row";
          const drawSlot = (key) => {
            const at = key.indexOf("|");
            const slot = key.slice(0, at), context = key.slice(at + 1);
            const fn = slotFns.get(slot), shownIn = isRow(slot) ? rowsShown : slotsShown;
            if (!fn || !shownIn.has(key)) return;
            const go = () => draw("slot:" + key, fn(shownIn.get(key)), (json) => H.slot(slot, context, json));
            if (!isRow(slot)) { go(); return; }
            // One odd row is left out; it doesn't stop the module, and it's said once
            try { go(); } catch (e) {
              H.slot(slot, context, "null");
              if (!rowsFailed.has(slot)) { rowsFailed.add(slot); H.log("Error drawing " + slot + ": " + message(e)); }
            }
          };
          const eachPlace = (fn) => { for (const map of [slotsShown, rowsShown]) for (const key of Array.from(map.keys())) fn(key, key.slice(0, key.indexOf("|")), key.slice(key.indexOf("|") + 1)); };
          const feeds = new Map();
          const quietly = (promise, what) => promise.catch((e) => H.log(what + ": " + message(e)));

          // What depends on what it's allowed. Made at the start, and again when the player allows more while it runs.
          const build = () => {

          // Notes in the corner, with one button if it likes; the last few notes' buttons keep working
          if (can("notify")) modal.notify = (title, body, o) => {
            if (o && typeof o.onPress === "function") {
              const id = ++fnSeq;
              const fns = new Map();
              fns.set(++fnSeq, o.onPress);
              surfaces.set("notify:" + id, fns);
              noteIds.push(id);
              while (noteIds.length > 5) surfaces.delete("notify:" + noteIds.shift());
              H.notifyButton(text(title), text(body), text(o.button || "Open"), id, fnSeq);
            } else H.notify(text(title), text(body));
          };
          // Something that takes a while: a line in the sidebar with a bar, until it says it's done
          if (can("notify")) modal.task = (title, o) => {
            const id = ++taskSeq;
            const set = (value, t) => quietly(act("task.set", id, { title: text(title), text: text(t), icon: o && o.icon, progress: typeof value === "number" ? value : null }), "Couldn't show a task");
            set(null, "");
            return Object.freeze({ update: set, done: (t) => quietly(act("task.end", id, true, text(t)), "task"), fail: (t) => quietly(act("task.end", id, false, text(t)), "task") });
          };
          if (can("home")) modal.home = Object.freeze({
            card: (card) => { card = card || {}; H.card(text(card.title), text(card.text), text(card.icon)); },
            clear: () => H.card("", "", ""),
          });

          // Pop-ups: Modal adds the X, and limits them unless you clicked for them. Each one's functions go when it closes.
          if (can("popup")) modal.popup = (p) => {
            const id = ++fnSeq, make = p && typeof p.render === "function" ? p.render : null;
            const send = (what) => pack("popup:" + id, typeof what === "string" ? { title: what } : what || {});
            const first = send(make ? make() : p); // (nothing is open yet if this throws)
            openPopups.add(id);
            if (p && typeof p.onClose === "function") popupClosed.set(id, p.onClose);
            H.popup(id, first);
            // While it's open it can be drawn again, with "render", and closed
            return Object.freeze({
              get isOpen() { return openPopups.has(id); },
              refresh: () => { if (make && openPopups.has(id)) H.popupAgain(id, send(make())); },
              close: () => { if (openPopups.has(id)) H.popupAgain(id, null); },
            });
          };
          // A question with boxes to fill in: { name: value } when they press OK, null when they don't
          if (can("popup")) modal.ask = (o) => new Promise((resolve) => {
            o = o || {};
            const values = {}, ui = modal.ui;
            const fields = (o.fields || []).slice(0, 12).map((f) => {
              const put = (v) => { values[f.name] = v; };
              const extra = { placeholder: f.placeholder, subtitle: f.subtitle, min: f.min, max: f.max, step: f.step, style: f.multiline ? "multiline" : undefined };
              const start = f.value;
              if (f.type === "toggle") { put(Boolean(start)); return ui.switch(f.label, start, put, extra); }
              if (f.type === "choice") { put(start === undefined ? (f.choices || [])[0] : start); return ui.select(f.label, f.choices || [], values[f.name], put, extra); }
              if (f.type === "number" || f.type === "slider") { put(Number(start) || 0); return ui[f.type](f.label, values[f.name], put, extra); }
              if (f.type === "color") { put(text(start || "#5CC8FF")); return ui.color(f.label, values[f.name], put, extra); }
              put(text(start));
              return ui.input(f.label, values[f.name], put, extra);
            });
            modal.popup({
              title: o.title, text: o.text, body: fields.length ? ui.column(...fields) : undefined, onClose: () => resolve(null),
              buttons: [{ text: text(o.cancel || "Cancel"), onPress: () => resolve(null) }, { text: text(o.ok || "OK"), style: "primary", onPress: () => resolve(values) }],
            });
          });

          // Its page in the sidebar
          if (can("sidebar")) modal.sidebar = Object.freeze({
            render: (fn) => { if (typeof fn !== "function") throw new TypeError("sidebar.render needs a function"); renderPage = fn; drawPage(); },
            refresh: () => drawPage(),
            badge: (n) => quietly(act("sidebar.badge", n === undefined || n === null ? 0 : Number(n) || 0), "sidebar.badge"),
            // Its icon: another of Modal's or of its own files, or null for the one in module.json; and its click animation
            icon: (name) => act("sidebar.icon", name === undefined || name === null ? null : text(name)),
            play: () => quietly(act("sidebar.play"), "sidebar.play"),
          });

          // Its tab in Discover: Modal asks, the module answers (now, or with a promise)
          if (can("discover")) modal.discover = Object.freeze({
            search: (fn) => { if (typeof fn !== "function") throw new TypeError("discover.search needs a function"); searchFn = fn; },
          });

          // Its section in Settings
          if (can("settings")) modal.settingsTab = Object.freeze({
            render: (fn) => { if (typeof fn !== "function") throw new TypeError("settingsTab.render needs a function"); renderSettings = fn; drawSettings(); },
            refresh: () => drawSettings(),
          });

          // Its tab on instances' pages: drawn for each instance that's open (the last 20 are remembered)
          if (can("instance.tab")) modal.instanceTab = Object.freeze({
            render: (fn) => {
              if (typeof fn !== "function") throw new TypeError("instanceTab.render needs a function");
              renderInstance = fn;
              for (const id of shown.keys()) drawInstance(id);
            },
            refresh: (id) => { if (id === undefined || id === null) { for (const k of shown.keys()) drawInstance(k); } else drawInstance(text(id)); },
          });

          // Its parts in Modal's own screens: one drawing function per place, drawn for each screen showing it
          if (can("screens")) modal.screens = Object.freeze({
            render: (slot, fn) => {
              if (typeof fn !== "function") throw new TypeError("screens.render needs a place and a function");
              slotFns.set(text(slot), fn);
              eachPlace((key, place) => { if (place === text(slot)) drawSlot(key); });
            },
            refresh: (slot, context) => {
              eachPlace((key, place, about) => {
                if ((slot === undefined || slot === null || place === text(slot)) && (context === undefined || context === null || about === text(context))) drawSlot(key);
              });
            },
          });

          // Modal's own parts, the ones its module.json names: gone, or looking different, until it stops
          if (can("components")) modal.components = Object.freeze({
            change: (part, o) => act("components.change", text(part), o || {}),
            remove: (part) => act("components.change", text(part), { hidden: true }),
            restore: (part) => act("components.restore", part === undefined || part === null ? "" : text(part)),
          });

          // Asked before a game starts: answer nothing to let it start, or { title, text } for Modal to ask you
          if (can("launch.check")) modal.launchCheck = (fn) => {
            if (typeof fn !== "function") throw new TypeError("launchCheck needs a function");
            launchFn = fn;
          };
          // Or does something first (a backup, a setting): the game waits for it, a minute at most
          if (can("launch.check")) modal.beforeLaunch = (fn) => { beforeFn = need(fn, "beforeLaunch"); };

          // Rows in Modal's right-click menus, and keys while Modal is in front
          const sendMenu = (place) => quietly(act("menus.set", place, pack("menus:" + place, menus.get(place))), "menus.add");
          if (can("menus")) modal.menus = Object.freeze({
            add: (place, o, fn) => {
              place = text(place);
              if (["instance", "screenshot"].indexOf(place) < 0) throw new Error('Which menu? "instance" or "screenshot"');
              const row = { title: text(o && o.title), icon: o && o.icon, onPress: need(fn, "menus.add") };
              menus.set(place, (menus.get(place) || []).concat(row));
              sendMenu(place);
              return () => { menus.set(place, menus.get(place).filter((r) => r !== row)); sendMenu(place); };
            },
          });
          if (can("menus")) modal.shortcuts = Object.freeze({
            add: (keys, title, fn) => {
              const row = { keys: text(keys), title: text(title), onPress: need(fn, "shortcuts.add") };
              shortcuts.push(row);
              const send = () => act("shortcuts.set", pack("shortcuts", shortcuts));
              return send().catch((e) => { shortcuts.splice(shortcuts.indexOf(row), 1); quietly(send(), "shortcuts"); throw e; });
            },
          });

          // The sidebar: a line of its own, and its own page's name (Modal's pages keep theirs)
          if (can("sidebar.line")) modal.sidebarEdit = modal.sidebarLine = Object.freeze({
            line: (o) => act("sidebar.line", o || null),
            clear: () => act("sidebar.line", null),
            label: (page, label) => act("sidebar.label", text(page), label === undefined || label === null ? null : text(label)),
          });

          // The internet: the sites in its module.json, once the player has agreed
          const request = (method, url, options) => new Promise((resolve, reject) => {
            const id = ++callSeq;
            pending.set(id, { resolve, reject });
            try {
              const body = options && options.body !== undefined ? (typeof options.body === "string" ? options.body : JSON.stringify(options.body)) : null;
              H.http(id, method, text(url), JSON.stringify((options && options.headers) || {}), body);
            } catch (e) { pending.delete(id); reject(e); }
          });
          if (can("network")) modal.http = Object.freeze({
            get: (url, options) => request("GET", url, options),
            post: (url, body, options) => request("POST", url, Object.assign({}, options, { body })),
            put: (url, body, options) => request("PUT", url, Object.assign({}, options, { body })),
            patch: (url, body, options) => request("PATCH", url, Object.assign({}, options, { body })),
            delete: (url, options) => request("DELETE", url, options),
            bytes: (url) => act("network.bytes", text(url)),
            download: (url, name) => act("network.download", text(url), text(name)),
          });
          // A live connection (wss://) to one of its sites
          if (can("network")) modal.socket = (url, on) => {
            on = on || {};
            const id = ++socketSeq;
            sockets.set(id, on);
            act("socket.open", id, text(url)).catch((e) => { sockets.delete(id); if (typeof on.onClose === "function") on.onClose(message(e)); else H.log("Couldn't connect: " + message(e)); });
            return Object.freeze({
              send: (data) => act("socket.send", id, typeof data === "string" ? data : JSON.stringify(data)),
              close: () => quietly(act("socket.close", id), "socket"),
            });
          };
          // Signing in on one of its sites, in the player's browser: { accessToken, refreshToken, expiresIn }
          if (can("signin") && can("network")) modal.signIn = (o) => act("signin.start", o || {});

          // Other modules: both name each other in "talksTo", and both are allowed
          if (can("modules")) modal.modules = Object.freeze({
            list: () => act("modules.list"),
            send: (id, data) => act("modules.send", text(id), JSON.stringify(data === undefined ? null : data)),
            onMessage: (fn) => { messageFn = need(fn, "modules.onMessage"); },
          });

          if (can("multiplayer")) modal.multiplayer = Object.freeze({
            ping: (address) => act("multiplayer.ping", text(address)),
            list: (id) => act("multiplayer.list", text(id)),
            add: (id, o) => act("multiplayer.add", text(id), text(o && o.name), text(o && o.address)),
          });
          if (can("discord")) modal.discord = Object.freeze({ set: (o) => act("discord.set", text(o && o.details), text(o && o.state)), clear: () => act("discord.set", "", "") });
          if (can("system")) modal.system = Object.freeze({ get: () => act("system.get") });
          if (can("skins")) modal.skins = Object.freeze({
            list: () => act("skins.list"),
            add: (o) => act("skins.add", o || {}),
            wear: (id) => act("skins.wear", text(id)),
            remove: (id) => act("skins.remove", text(id)),
          });
          if (can("themes")) modal.themes = Object.freeze({
            list: () => act("themes.list"),
            add: (o) => act("themes.add", o || {}),
            apply: (id) => act("themes.apply", text(id)),
          });

          // Watching what logs and consoles say: new lines, about once a second, while it's watched
          const watch = (kind, id, fn) => {
            if (typeof fn !== "function") throw new TypeError(kind + ".watch needs a function");
            const key = kind + ":" + text(id);
            feeds.set(key, fn);
            act(kind + ".watch", text(id), true).catch((e) => { feeds.delete(key); H.log("Couldn't watch " + key + ": " + message(e)); });
            return () => { if (feeds.delete(key)) act(kind + ".watch", text(id), false).catch(() => {}); };
          };

          if (can("logs")) modal.logs = Object.freeze({
            current: (id) => act("logs.current", text(id)),
            list: (id) => act("logs.list", text(id)),
            read: (id, name) => act("logs.read", text(id), text(name)),
            watch: (id, fn) => watch("logs", id, fn),
          });
          const servers = {};
          if (can("servers.read")) Object.assign(servers, {
            list: () => act("servers.list"),
            console: (id) => act("servers.console", text(id)),
            watch: (id, fn) => watch("servers", id, fn),
          });
          if (can("servers.control")) Object.assign(servers, {
            list: () => act("servers.list"),
            start: (id) => act("servers.start", text(id)),
            stop: (id) => act("servers.stop", text(id)),
            send: (id, command) => act("servers.send", text(id), text(command)),
          });
          if (can("servers.manage")) Object.assign(servers, {
            list: () => act("servers.list"),
            create: (o) => act("servers.create", o || {}),
            settings: (id) => act("servers.settings", text(id)),
            setSetting: (id, key, value) => act("servers.setSetting", text(id), text(key), text(value)),
            players: (id) => act("servers.players", text(id)),
            setPlayer: (id, list, name, on) => act("servers.setPlayer", text(id), text(list), text(name), Boolean(on)),
            addons: (id) => act("servers.addons", text(id)),
            setAddon: (id, file, on) => act("servers.setAddon", text(id), text(file), Boolean(on)),
            addPlugin: (id, project) => act("servers.addPlugin", text(id), text(project)),
            backup: (id) => act("servers.backup", text(id)),
            backups: (id) => act("servers.backups", text(id)),
            restoreBackup: (id, name) => act("servers.restoreBackup", text(id), text(name)),
          });
          if (Object.keys(servers).length > 0) modal.servers = Object.freeze(servers);

          if (can("unsafe")) modal.unsafe = Object.freeze({
            addInstance: (o) => act("unsafe.addInstance", o || {}),
            addModpack: (url) => act("unsafe.addModpack", text(url)),
            addFile: (id, path, url) => act("unsafe.addFile", text(id), text(path), text(url)),
            removeFile: (id, path) => act("unsafe.removeFile", text(id), text(path)),
            setJvmArguments: (id, args) => act("unsafe.setJvmArguments", text(id), text(args)),
            setJavaPath: (id, path) => act("unsafe.setJavaPath", text(id), text(path)),
          });

          // Instances
          const instances = {};
          if (can("instances.read")) {
            instances.list = () => JSON.parse(H.instances());
            instances.content = (id) => act("instances.content", text(id));
            instances.size = (id) => act("instances.size", text(id));
          }
          if (can("instances.mods")) {
            instances.mods = (id, type) => act("instances.mods", text(id), text(type || "mod"));
            instances.identify = (id) => act("instances.identify", text(id));
            instances.setModEnabled = (id, file, on, type) => act("instances.setModEnabled", text(id), text(file), Boolean(on), text(type || "mod"));
            instances.removeMod = (id, file, type) => act("instances.removeMod", text(id), text(file), text(type || "mod"));
          }
          if (can("instances.organize")) {
            instances.duplicate = (id, name) => act("instances.duplicate", text(id), text(name));
            instances.exportPack = (id) => act("instances.exportPack", text(id));
            instances.categories = () => act("instances.categories");
            instances.setCategory = (id, name) => act("instances.setCategory", text(id), text(name));
          }
          if (can("instances.snapshots")) {
            instances.snapshot = (id, note) => act("instances.snapshot", text(id), text(note));
            instances.snapshots = (id) => act("instances.snapshots", text(id));
            instances.restoreSnapshot = (id, name) => act("instances.restoreSnapshot", text(id), text(name));
            instances.deleteSnapshot = (id, name) => act("instances.deleteSnapshot", text(id), text(name));
          }
          if (can("instances.read") || can("instances.edit")) instances.installed = (id) => act("instances.content", text(id));
          if (can("instances.files")) {
            instances.readFile = (id, path) => H.readFile(text(id), text(path));
            instances.writeFile = (id, path, content) => H.writeFile(text(id), text(path), typeof content === "string" ? content : JSON.stringify(content, null, 2));
            instances.listFiles = (id, folder) => JSON.parse(H.listFiles(text(id), text(folder)));
          }
          if (can("instances.play")) {
            instances.launch = (id, o) => (o && (o.world || o.server) ? act("instances.launchInto", text(id), text(o.world), text(o.server)) : H.launch(text(id)));
            instances.stop = (id) => act("instances.stop", text(id));
          }
          if (can("instances.play") || can("instances.edit")) instances.setMemory = (id, megabytes) => H.memory(text(id), Number(megabytes));
          if (can("instances.edit")) {
            instances.addMod = (id, o) => act("instances.addMod", text(id), o || {});
            instances.changeMods = (id, o) => act("instances.changeMods", text(id), o || {});
            instances.updateMod = (id, project) => act("instances.updateMod", text(id), text(project));
            instances.updateModpack = (id) => act("instances.updateModpack", text(id));
            instances.rename = (id, name) => act("instances.rename", text(id), text(name));
            instances.setIcon = (id, icon) => act("instances.setIcon", text(id), text(icon));
            instances.setWindowSize = (id, width, height) => act("instances.setWindowSize", text(id), Number(width), Number(height));
            instances.clearWindowSize = (id) => act("instances.clearWindowSize", text(id));
          }
          if (can("instances.add")) {
            instances.addModpack = (o) => act("instances.addModpack", o || {});
            instances.create = (o) => act("instances.create", o || {});
          }
          if (can("instances.delete")) instances.delete = (id) => act("instances.delete", text(id));
          if (Object.keys(instances).length > 0) modal.instances = Object.freeze(instances);

          const worlds = {};
          if (can("worlds.manage")) Object.assign(worlds, {
            copyTo: (id, world, target) => act("worlds.copyTo", text(id), text(world), text(target)),
            delete: (id, world) => act("worlds.delete", text(id), text(world)),
          });
          if (can("worlds")) Object.assign(worlds, {
            list: (id) => act("worlds.list", text(id)),
            backup: (id, world) => act("worlds.backup", text(id), text(world)),
            backups: (id, world) => act("worlds.backups", text(id), world === undefined || world === null ? "" : text(world)),
            restore: (id, world, backup) => act("worlds.restore", text(id), text(world), text(backup)),
            deleteBackup: (id, world, backup) => act("worlds.deleteBackup", text(id), text(world), text(backup)),
          });
          if (Object.keys(worlds).length > 0) modal.worlds = Object.freeze(worlds);
          const screenshots = {};
          if (can("screenshots.manage")) Object.assign(screenshots, {
            delete: (id, names) => act("screenshots.delete", text(id), Array.isArray(names) ? names.map(text) : [text(names)]),
            saveAs: (id, name) => act("screenshots.saveAs", text(id), text(name)),
            copy: (id, name) => act("screenshots.copy", text(id), text(name)),
          });
          if (can("screenshots")) Object.assign(screenshots, {
            list: (id) => act("screenshots.list", id === undefined || id === null ? "" : text(id)),
            open: (id, name) => act("screenshots.open", text(id), text(name)),
          });
          if (Object.keys(screenshots).length > 0) modal.screenshots = Object.freeze(screenshots);
          if (can("account")) modal.account = Object.freeze({ get: () => act("account.get") });
          if (can("platforms")) modal.platforms = Object.freeze({
            search: (query, o) => act("platforms.search", text(query), o || {}),
            project: (id, o) => act("platforms.project", text(id), o || {}),
            best: (id, o) => act("platforms.best", text(id), o || {}),
            versions: (list) => act("platforms.versions", Array.isArray(list) ? list : []),
          });
          const clipboard = {};
          if (can("clipboard")) clipboard.copy = (t) => act("clipboard.copy", text(t));
          if (can("clipboard.read")) clipboard.paste = () => act("clipboard.paste");
          if (Object.keys(clipboard).length > 0) modal.clipboard = Object.freeze(clipboard);
          if (can("links")) modal.links = Object.freeze({ open: (url) => act("links.open", text(url)) });
          if (can("files.user")) modal.files = Object.freeze({
            save: (name, content) => act("files.save", text(name), typeof content === "string" ? content : JSON.stringify(content, null, 2)),
            open: (o) => act("files.open", o || {}),
          });

          };
          build();

          // What the script sees: always the same frozen object, each part looked up as it's used (a permission allowed
          // later shows up then; one it doesn't have is simply undefined)
          const seen = {};
          for (const name of Object.keys(modal).concat(["notify", "task", "home", "popup", "ask", "sidebar", "discover", "settingsTab", "instanceTab", "screens", "components", "launchCheck",
              "beforeLaunch", "menus", "shortcuts", "sidebarEdit", "sidebarLine", "http", "socket", "signIn", "modules", "multiplayer", "discord", "system", "skins", "themes",
              "logs", "servers", "unsafe", "instances", "worlds", "screenshots", "account", "platforms", "clipboard", "links", "files"]))
            if (!Object.prototype.hasOwnProperty.call(seen, name)) Object.defineProperty(seen, name, { enumerable: true, get: () => modal[name] });
          Object.defineProperty(seen, "permissions", { enumerable: true, get: () => Object.freeze(perms.slice()) });
          g.modal = Object.freeze(seen);
          g.require = requireFrom("");
          g.__define = (name, fn) => { if (!defined.has(name)) defined.set(name, fn); };
          g.console = Object.freeze({ log: modal.log, info: modal.log, warn: modal.log, error: modal.log });
          g.setTimeout = (fn, ms, ...args) => startTimer(fn, ms, args, false);
          g.setInterval = (fn, ms, ...args) => startTimer(fn, ms, args, true);
          g.clearTimeout = clearTimer;
          g.clearInterval = clearTimer;

          const run = (what, fn, arg) => {
            try { settle(fn(arg), () => {}, (e) => H.log("Error in " + what + ": " + message(e))); }
            catch (e) { H.log("Error in " + what + ": " + message(e)); }
          };
          g.__exports = Object.freeze({
            dispatch: (event, json) => {
              const payload = Object.freeze(JSON.parse(json));
              for (const fn of handlers[event] || []) run(event, fn, payload);
            },
            press: (surface, id, valueJson) => {
              let fns = surfaces.get(surface);
              while (fns && !fns.has(id)) fns = fns.last;
              const fn = fns && fns.get(id);
              if (fn) run("a button", fn, valueJson === null ? undefined : JSON.parse(valueJson));
            },
            search: (query, token) => {
              if (!searchFn) { H.results(token, JSON.stringify({ items: [] })); return; }
              let result;
              try { result = searchFn(query); } catch (e) { H.resultsFailed(token, message(e)); return; }
              settle(result, (items) => H.results(token, pack("discover", { items: Array.isArray(items) ? items : [] })),
                (e) => H.resultsFailed(token, message(e)));
            },
            renderPage: () => drawPage(),
            renderSettings: () => drawSettings(),
            renderInstance: (id, json) => {
              shown.delete(id);
              shown.set(id, Object.freeze(JSON.parse(json)));
              while (shown.size > 20) { const oldest = shown.keys().next().value; shown.delete(oldest); surfaces.delete("instance:" + oldest); }
              drawInstance(id);
            },
            renderSlot: (slot, context, json) => {
              const key = slot + "|" + context;
              const shownIn = isRow(slot) ? rowsShown : slotsShown;
              shownIn.delete(key);
              shownIn.set(key, Object.freeze(JSON.parse(json)));
              while (shownIn.size > (isRow(slot) ? 500 : 40)) { const oldest = shownIn.keys().next().value; shownIn.delete(oldest); surfaces.delete("slot:" + oldest); }
              drawSlot(key);
            },
            launchCheck: (token, json) => {
              if (!launchFn) { H.launchAnswer(token, null); return; }
              const answer = (v) => H.launchAnswer(token, v && (v.title || v.text) ? JSON.stringify({ title: text(v.title), text: text(v.text) }) : null);
              const failed = (e) => { H.log("Error in launchCheck: " + message(e)); H.launchAnswer(token, null); };
              let result;
              try { result = launchFn(Object.freeze(JSON.parse(json))); } catch (e) { failed(e); return; }
              settle(result, answer, failed);
            },
            granted: (permission) => {
              if (can(permission)) return;
              perms.push(permission);
              build();
              for (const fn of handlers.permissionGranted) run("permissionGranted", fn, Object.freeze({ permission }));
            },
            beforeLaunch: (token, json) => {
              const done = () => H.launchStep(token, true, "");
              if (!beforeFn) { done(); return; }
              const failed = (e) => { H.log("Error in beforeLaunch: " + message(e)); done(); };
              let result;
              try { result = beforeFn(Object.freeze(JSON.parse(json)), Object.freeze({ status: (t) => H.launchStep(token, false, text(t)) })); } catch (e) { failed(e); return; }
              settle(result, done, failed);
            },
            message: (token, from, json) => {
              if (!messageFn) { H.messageAnswer(token, false, "It doesn't listen for messages."); return; }
              const failed = (e) => H.messageAnswer(token, false, message(e));
              let result;
              try { result = messageFn(Object.freeze({ from, data: JSON.parse(json) })); } catch (e) { failed(e); return; }
              settle(result, (v) => H.messageAnswer(token, true, JSON.stringify(v === undefined ? null : v)), failed);
            },
            socket: (id, kind, data) => {
              const on = sockets.get(id);
              if (!on) return;
              if (kind === "close") sockets.delete(id);
              const fn = on[{ open: "onOpen", message: "onMessage", close: "onClose" }[kind]];
              if (typeof fn === "function") run("a socket", fn, data);
            },
            timer: (id) => {
              const t = timers.get(id);
              if (!t) return;
              if (!t.repeat) timers.delete(id);
              try { settle(t.fn(...t.args), () => {}, (e) => H.log("Error in a timer: " + message(e))); }
              catch (e) { H.log("Error in a timer: " + message(e)); }
            },
            feed: (key, json) => {
              const fn = feeds.get(key);
              if (fn) run("watching " + key, fn, JSON.parse(json));
            },
            actionDone: (id, ok, payload) => {
              const p = pending.get(id);
              if (!p) return;
              pending.delete(id);
              if (ok) p.resolve(payload === null || payload === "" ? null : JSON.parse(payload));
              else p.reject(new Error(payload));
            },
            httpDone: (id, ok, payload) => {
              const p = pending.get(id);
              if (!p) return;
              pending.delete(id);
              if (!ok) { p.reject(new Error(payload)); return; }
              const r = JSON.parse(payload);
              p.resolve(Object.freeze({ status: r.status, ok: r.status >= 200 && r.status < 300, text: r.text, json: () => JSON.parse(r.text) }));
            },
            popupClosed: (id) => {
              surfaces.delete("popup:" + id);
              openPopups.delete(id);
              const fn = popupClosed.get(id);
              popupClosed.delete(id);
              if (fn) run("a pop-up closing", fn);
            },
          });
        })(globalThis);
        """;
}
