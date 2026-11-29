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

    /// <summary>"instances.launch".</summary>
    void Launch(string instance) => throw new ModuleException("Starting games isn't available here.");
    void SetMemory(string instance, double megabytes) => throw new ModuleException("Changing memory isn't available here.");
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
    private const long MemoryLimit = 32 * 1024 * 1024;

    private readonly ModuleSource _source;
    private readonly IModuleBridge _bridge;
    private readonly ModuleStorage? _storage;
    private readonly Dictionary<string, object> _options;
    private readonly string[] _permissions;
    private readonly object _lock = new();
    private Engine? _engine;
    private JsValue? _exports;

    /// <param name="granted">What the player left on when adding it (null: everything it asks for that Modal offers).</param>
    public ModuleSandbox(ModuleSource source, IModuleBridge bridge, ModuleStorage? storage, IReadOnlyDictionary<string, string> options,
        IReadOnlyCollection<string>? granted = null)
    {
        _source = source;
        _bridge = bridge;
        _permissions = source.Manifest.Permissions.Where(p => ModuleManifest.KnownPermissions.Contains(p) && (granted is null || granted.Contains(p))).ToArray();
        _storage = _permissions.Contains("storage") ? storage : null;
        _options = source.Manifest.Options.ToDictionary(o => o.Key!, o =>
        {
            var value = options.TryGetValue(o.Key!, out var v) ? v : o.DefaultValue;
            return o.Type == "toggle" ? value == "true" : (object)value;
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
                ["notify"] = new Action<string, string>((title, message) => _bridge.Notify(title, message)),
                ["card"] = new Action<string, string, string>((title, text, icon) => _bridge.Card(title, text, icon)),
                ["get"] = new Func<string, string?>(key => _storage?.Get(key)),
                ["set"] = new Action<string, string?>((key, json) => _storage?.Set(key, json)),
                ["popup"] = new Action<double, string>((id, json) => _bridge.Popup((int)id, json)),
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
            };
            foreach (var (name, fn) in host) engine.SetValue("__h_" + name, fn);
            engine.SetValue("__h_perms", JsonSerializer.Serialize(_permissions));
            engine.SetValue("__h_options", JsonSerializer.Serialize(_options));
            Guard(engine, () =>
            {
                engine.Execute(Prelude, "modal");
                _exports = engine.GetValue("__exports");
                foreach (var name in host.Keys.Select(k => "__h_" + k).Concat(new[] { "__h_perms", "__h_options", "__exports" }))
                    engine.Global.Delete(name);
                _engine = engine;
                engine.Execute(_source.Code, _source.Manifest.Main);
            });
        }
    }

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
    /// the way out and found by them on the way back in; each drawing replaces the last one's.
    /// </summary>
    private const string Prelude = """
        "use strict";
        (function (g) {
          const H = {};
          for (const k of ["log", "notify", "card", "get", "set", "popup", "page", "results", "resultsFailed", "http", "instances",
                           "readFile", "writeFile", "listFiles", "launch", "memory", "settingsPage", "action"]) H[k] = g["__h_" + k];
          const perms = JSON.parse(g.__h_perms);
          const can = (p) => perms.indexOf(p) >= 0;
          const text = (v) => (v === undefined || v === null ? "" : String(v));
          const message = (e) => (e && e.message ? e.message : text(e));
          const handlers = { gameStarted: [], gameStopped: [] };

          // What it draws: functions become {__fn: n}, kept per surface until that surface is drawn again
          const surfaces = new Map();
          let fnSeq = 0;
          const pack = (surface, value) => {
            const fns = new Map();
            surfaces.set(surface, fns);
            return JSON.stringify(value === undefined ? null : value, (k, v) => {
              if (typeof v !== "function") return v;
              fns.set(++fnSeq, v);
              return { __fn: fnSeq };
            });
          };

          const modal = {
            apiVersion: 3,
            permissions: Object.freeze(perms.slice()),
            options: Object.freeze(JSON.parse(g.__h_options)),
            log: (...parts) => H.log(parts.map(text).join(" ")),
            on: (event, fn) => {
              if (!can("events")) throw new Error('modal.on needs the "events" permission');
              if (!Object.prototype.hasOwnProperty.call(handlers, event)) throw new Error("There's no event called " + text(event) + " (there's gameStarted and gameStopped)");
              if (typeof fn !== "function") throw new TypeError("modal.on needs a function to call");
              handlers[event].push(fn);
            },
            // Parts to draw with (pages, pop-ups): plain objects, so these are only shortcuts
            ui: Object.freeze({
              text: (t, style) => ({ type: "text", text: t, style }),
              heading: (t) => ({ type: "text", text: t, style: "heading" }),
              button: (t, onPress, style) => ({ type: "button", text: t, onPress, style }),
              row: (...children) => ({ type: "row", children }),
              column: (...children) => ({ type: "column", children }),
              list: (...children) => ({ type: "list", children }),
              card: (o) => Object.assign({ type: "card" }, o),
              image: (url, o) => Object.assign({ type: "image", url }, o),
              badge: (t) => ({ type: "badge", text: t }),
              divider: () => ({ type: "divider" }),
              progress: (value, label, o) => Object.assign({ type: "progress", value, text: label }, o),
              section: (title, o, ...children) => Object.assign({ type: "section", title, children }, o),
              grid: (...children) => ({ type: "grid", children }),
              hero: (o, ...children) => Object.assign({ type: "hero", children }, o),
              stat: (value, label, o) => Object.assign({ type: "stat", text: value, title: label }, o),
              ring: (value, text, o) => Object.assign({ type: "ring", value, text }, o),
              chart: (bars, o) => Object.assign({ type: "chart", children: bars.map((b) => Object.assign({ type: "bar" }, b)) }, o),
              tabs: (tabs) => ({ type: "tabs", children: tabs.map((t) => Object.assign({ type: "tab" }, t)) }),
              rows: (...children) => ({ type: "rows", children }),
              item: (o, ...children) => Object.assign({ type: "item", children }, o),
              notice: (t, o) => Object.assign({ type: "notice", text: t }, o),
              empty: (title, t, icon) => ({ type: "empty", title, text: t, icon }),
              switch: (t, selected, onPress, o) => Object.assign({ type: "switch", title: t, selected: Boolean(selected), onPress }, o),
              select: (t, choices, choice, onPress, o) => Object.assign({ type: "select", title: t, choices, choice, onPress }, o),
            }),
          };
          if (can("notify")) modal.notify = (title, body) => H.notify(text(title), text(body));
          if (can("storage")) modal.storage = Object.freeze({
            get: (key) => { const v = H.get(text(key)); return v === null || v === undefined ? null : JSON.parse(v); },
            set: (key, value) => { const json = value === undefined ? undefined : JSON.stringify(value); H.set(text(key), json === undefined ? null : json); },
            remove: (key) => H.set(text(key), null),
          });
          if (can("home.card")) modal.home = Object.freeze({
            card: (card) => { card = card || {}; H.card(text(card.title), text(card.text), text(card.icon)); },
            clear: () => H.card("", "", ""),
          });

          // Pop-ups: Modal adds the X, and limits them unless you clicked for them. Each one's functions go when it closes.
          if (can("popup")) modal.popup = (p) => {
            const id = ++fnSeq;
            H.popup(id, pack("popup:" + id, typeof p === "string" ? { title: p } : p || {}));
          };

          // Its page in the sidebar
          let renderPage = null;
          const drawPage = () => { if (renderPage) H.page(pack("page", renderPage())); };
          if (can("sidebar")) modal.sidebar = Object.freeze({
            render: (fn) => { if (typeof fn !== "function") throw new TypeError("sidebar.render needs a function"); renderPage = fn; drawPage(); },
            refresh: () => drawPage(),
          });

          // Its tab in Discover: Modal asks, the module answers (now, or with a promise)
          let searchFn = null;
          if (can("discover")) modal.discover = Object.freeze({
            search: (fn) => { if (typeof fn !== "function") throw new TypeError("discover.search needs a function"); searchFn = fn; },
          });

          // The internet: the sites in its module.json, once the player has agreed
          const pending = new Map();
          let httpSeq = 0;
          const request = (method, url, options) => new Promise((resolve, reject) => {
            const id = ++httpSeq;
            pending.set(id, { resolve, reject });
            try {
              const body = options && options.body !== undefined ? (typeof options.body === "string" ? options.body : JSON.stringify(options.body)) : null;
              H.http(id, method, text(url), JSON.stringify((options && options.headers) || {}), body);
            } catch (e) { pending.delete(id); reject(e); }
          });
          if (can("network")) modal.http = Object.freeze({
            get: (url, options) => request("GET", url, options),
            post: (url, body, options) => request("POST", url, Object.assign({}, options, { body })),
          });

          // Its section in Settings
          let renderSettings = null;
          const drawSettings = () => { if (renderSettings) H.settingsPage(pack("settings", renderSettings())); };
          if (can("settings.tab")) modal.settingsTab = Object.freeze({
            render: (fn) => { if (typeof fn !== "function") throw new TypeError("settingsTab.render needs a function"); renderSettings = fn; drawSettings(); },
            refresh: () => drawSettings(),
          });

          // Things done in Modal: asked for by name, answered later. Modal checks each against what was allowed.
          const act = (name, ...args) => new Promise((resolve, reject) => {
            const id = ++httpSeq;
            pending.set(id, { resolve, reject, action: true });
            try { H.action(id, name, JSON.stringify(args)); } catch (e) { pending.delete(id); reject(e); }
          });

          // What the sidebar says
          if (can("sidebar.edit")) modal.sidebarEdit = Object.freeze({
            line: (o) => act("sidebar.line", o || null),
            clear: () => act("sidebar.line", null),
            label: (page, label) => act("sidebar.label", text(page), label === undefined || label === null ? null : text(label)),
          });

          if (can("logs")) modal.logs = Object.freeze({
            current: (id) => act("logs.current", text(id)),
            list: (id) => act("logs.list", text(id)),
            read: (id, name) => act("logs.read", text(id), text(name)),
          });
          if (can("console")) modal.servers = Object.freeze({
            list: () => act("servers.list"),
            console: (id) => act("servers.console", text(id)),
          });
          if (can("instances.unsafe")) modal.unsafe = Object.freeze({
            addInstance: (o) => act("unsafe.addInstance", o || {}),
            addModpack: (url) => act("unsafe.addModpack", text(url)),
            addFile: (id, path, url) => act("unsafe.addFile", text(id), text(path), text(url)),
            removeFile: (id, path) => act("unsafe.removeFile", text(id), text(path)),
            setJvmArguments: (id, args) => act("unsafe.setJvmArguments", text(id), text(args)),
            setJavaPath: (id, path) => act("unsafe.setJavaPath", text(id), text(path)),
          });

          // Instances
          const instances = {};
          if (can("instances.read")) instances.list = () => JSON.parse(H.instances());
          if (can("instances.files")) {
            instances.readFile = (id, path) => H.readFile(text(id), text(path));
            instances.writeFile = (id, path, content) => H.writeFile(text(id), text(path), typeof content === "string" ? content : JSON.stringify(content, null, 2));
            instances.listFiles = (id, folder) => JSON.parse(H.listFiles(text(id), text(folder)));
          }
          if (can("instances.launch")) {
            instances.launch = (id) => H.launch(text(id));
            instances.setMemory = (id, megabytes) => H.memory(text(id), Number(megabytes));
          }
          if (can("instances.manage")) {
            instances.installed = (id) => act("instances.installed", text(id));
            instances.addMod = (id, o) => act("instances.addMod", text(id), o || {});
            instances.updateMod = (id, project) => act("instances.updateMod", text(id), text(project));
            instances.updateModpack = (id) => act("instances.updateModpack", text(id));
            instances.rename = (id, name) => act("instances.rename", text(id), text(name));
            instances.setIcon = (id, icon) => act("instances.setIcon", text(id), text(icon));
            instances.setWindowSize = (id, width, height) => act("instances.setWindowSize", text(id), Number(width), Number(height));
            instances.clearWindowSize = (id) => act("instances.clearWindowSize", text(id));
          }
          if (can("instances.add")) instances.addModpack = (o) => act("instances.addModpack", o || {});
          if (can("instances.delete")) instances.delete = (id) => act("instances.delete", text(id));
          if (Object.keys(instances).length > 0) modal.instances = Object.freeze(instances);

          g.modal = Object.freeze(modal);
          g.console = Object.freeze({ log: modal.log, info: modal.log, warn: modal.log, error: modal.log });

          const settle = (value, then, fail) => {
            try { Promise.resolve(value).then(then, (e) => fail(e)); } catch (e) { fail(e); }
          };
          g.__exports = Object.freeze({
            dispatch: (event, json) => {
              const payload = Object.freeze(JSON.parse(json));
              for (const fn of handlers[event] || []) {
                try { settle(fn(payload), () => {}, (e) => H.log("Error in " + event + ": " + message(e))); }
                catch (e) { H.log("Error in " + event + ": " + message(e)); }
              }
            },
            press: (surface, id, valueJson) => {
              const fn = surfaces.get(surface) && surfaces.get(surface).get(id);
              if (!fn) return;
              try { settle(fn(valueJson === null ? undefined : JSON.parse(valueJson)), () => {}, (e) => H.log("Error: " + message(e))); }
              catch (e) { H.log("Error: " + message(e)); }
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
            popupClosed: (id) => surfaces.delete("popup:" + id),
          });
        })(globalThis);
        """;
}
