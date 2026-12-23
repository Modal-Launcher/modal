using System.Collections.ObjectModel;
using Avalonia.Threading;
using Modal.Core.Modules;
using Modal.ViewModels;

namespace Modal.Services;

/// <summary>
/// Settings › Modules: the modules added to Modal, each running in its own sandbox while it's on. Modal tells them
/// when a game starts and stops, and shows what they ask to show (notifications, a card on Home), within limits:
/// a module can't flood the corner with notes or the UI thread with log lines.
/// </summary>
public sealed partial class ModuleHost
{
    private readonly AppServices _services;
    private readonly ModuleStore _store;
    private readonly Dictionary<string, FileSystemWatcher> _watchers = new();

    public ModuleHost(AppServices services)
    {
        _services = services;
        _store = new ModuleStore(services.Paths);
        ModuleTrust.Load(services.Paths);
        if (!services.IsDemo) ModuleCatalog.Load(services.Paths);
        ModuleTrust.Changed += () => Avalonia.Threading.Dispatcher.UIThread.Post(() => { foreach (var vm in Items) vm.TrustChanged(); });
        foreach (var source in _store.LoadAll().OrderBy(s => s.Manifest.Name, StringComparer.CurrentCultureIgnoreCase))
            Items.Add(new ModuleViewModel(this, source));
        DecidePause(); // before anything of theirs runs
        if (Settings.ModuleDeveloperMode)
            foreach (var folder in Settings.ModuleFolders.ToList()) TryLoadFolder(folder, quiet: true);
        BeginModules();
        WatchInstances();
        WatchForEvents();
        if (!services.IsDemo) WatchForUpdates();
        _ = ModuleTrust.RefreshAsync(Items.Select(i => i.Source).ToList());
    }

    public ObservableCollection<ModuleViewModel> Items { get; } = new();

    /// <summary>The cards modules put on Home, one each at most.</summary>
    public ObservableCollection<ModuleCardViewModel> Cards { get; } = new();

    private Core.Settings.LauncherSettings Settings => _services.Settings.Current;

    internal ToastService Toasts => _services.Toasts;

    internal bool IsOn(ModuleViewModel vm) => vm.IsDev || Settings.EnabledModules.Contains(vm.Id);

    private bool IsWanted(ModuleViewModel vm) => vm.IsSupported && IsOn(vm) && !IsPaused;

    // ------------------------------------------------------------ adding and taking away

    /// <summary>Reads a .modalmodule (off the UI thread). Throws <see cref="ModuleException"/> saying what's wrong.</summary>
    public Task<ModuleSource> ReadAsync(string path) => Task.Run(() => ModuleCatalog.RefuseImpostor(ModuleStore.ReadPackage(path)));

    /// <summary>The module already added with this one's id (it would be replaced), if any.</summary>
    public ModuleViewModel? Find(string id) => Items.FirstOrDefault(m => m.Id == id);

    /// <summary>
    /// Adds a module that was allowed (turned on when it can run), or replaces the older version of it, with what the
    /// player turned on (<paramref name="grants"/>; null: nobody asked them, so only what never needs a warning).
    /// </summary>
    public ModuleViewModel Add(ModuleSource source, IReadOnlyCollection<string>? grants = null)
    {
        var installed = _store.Install(source);
        var id = installed.Manifest.Id;
        Settings.ModuleGrants[id] = (grants ?? installed.Manifest.Permissions.Where(p => !ModuleConsent.IsRisky(p)).ToList())
            // (What it was allowed later, "optional", isn't carried over: it asks again when it needs it)
            .Where(installed.Manifest.Permissions.Contains).ToList();
        // Its sites: agreed to here when it has nowhere else to ask (no page or tab); otherwise it asks there, first time
        Settings.ModuleNetworkAgreed.RemoveAll(e => e.StartsWith(id + " ", StringComparison.Ordinal));
        var m = installed.Manifest;
        if (Settings.ModuleGrants[id].Contains("network") && m.Sidebar is null && m.Discover is null && m.Settings is null && m.InstanceTab is null)
            Settings.ModuleNetworkAgreed.Add(AgreementOf(installed.Manifest));
        if (Find(id) is { } old)
        {
            old.Stop();
            Items.Remove(old);
        }
        if (installed.Manifest.IsSupported && !Settings.EnabledModules.Contains(id)) Settings.EnabledModules.Add(id);
        _services.Settings.Save();
        var vm = new ModuleViewModel(this, installed);
        Insert(vm);
        if (IsWanted(vm)) Start(vm);
        return vm;
    }

    public void Remove(ModuleViewModel vm)
    {
        vm.Stop();
        Items.Remove(vm);
        if (vm.IsDev)
        {
            // A folder being worked on: it's only let go of (the folder stays); an added copy of it comes back.
            Settings.ModuleFolders.Remove(vm.DevFolder!);
            StopWatching(vm.DevFolder!);
            _services.Settings.Save();
            if (_store.LoadAll().FirstOrDefault(s => s.Manifest.Id == vm.Id) is { } added)
            {
                var back = new ModuleViewModel(this, added);
                Insert(back);
                if (IsWanted(back)) Start(back);
            }
            return;
        }
        _store.Remove(vm.Id);
        Settings.EnabledModules.Remove(vm.Id);
        Settings.ModuleOptions.Remove(vm.Id);
        Settings.ModuleGrants.Remove(vm.Id);
        Settings.ModuleInstances.Remove(vm.Id);
        Settings.ModuleUpdateChecks.Remove(vm.Id);
        Settings.ModuleNetworkAgreed.RemoveAll(e => e.StartsWith(vm.Id + " ", StringComparison.Ordinal));
        Settings.ModuleHiddenSlots.RemoveAll(e => e.StartsWith(vm.Id + " ", StringComparison.Ordinal));
        Settings.ModuleComponentsOff.Remove(vm.Id);
        _services.Settings.Save();
        SurfacesChanged();
    }

    // ------------------------------------------------------------ its parts in Modal's screens

    /// <summary>The modules with a part in <paramref name="slot"/> that the player hasn't hidden there, by name.</summary>
    public IReadOnlyList<ModuleViewModel> ModulesIn(string slot) => Items.Where(m => m.HasSlot(slot) && !IsSlotHidden(m, slot)).ToList();

    internal bool IsSlotHidden(ModuleViewModel vm, string slot) => Settings.ModuleHiddenSlots.Contains(vm.Id + " " + slot);

    /// <summary>"Hide here" on its part: gone from that place (everywhere it shows), until shown again in Settings › Modules.</summary>
    public void HideSlot(ModuleViewModel vm, string slot)
    {
        if (IsSlotHidden(vm, slot)) return;
        Settings.ModuleHiddenSlots.Add(vm.Id + " " + slot);
        _services.Settings.Save();
        vm.AddLog("You hid it from " + ModuleViewModel.SlotName(slot));
        vm.HiddenSlotsChanged();
        SurfacesChanged();
        Toasts.Info($"{vm.Name} is hidden from {ModuleViewModel.SlotName(slot)}", "Show it again in Settings › Modules.");
    }

    internal void ShowSlotsAgain(ModuleViewModel vm)
    {
        Settings.ModuleHiddenSlots.RemoveAll(e => e.StartsWith(vm.Id + " ", StringComparison.Ordinal));
        _services.Settings.Save();
        vm.HiddenSlotsChanged();
        SurfacesChanged();
    }

    private void Insert(ModuleViewModel vm)
    {
        // Folders being worked on first, then by name
        var at = 0;
        while (at < Items.Count && (Items[at].IsDev && !vm.IsDev
                                    || Items[at].IsDev == vm.IsDev && string.Compare(Items[at].Name, vm.Name, StringComparison.CurrentCultureIgnoreCase) < 0))
            at++;
        Items.Insert(at, vm);
    }

    // ------------------------------------------------------------ on and off, options

    public void SetOn(ModuleViewModel vm, bool on)
    {
        if (vm.IsDev) return;
        var list = Settings.EnabledModules;
        if (on && !list.Contains(vm.Id)) list.Add(vm.Id);
        if (!on) list.Remove(vm.Id);
        _services.Settings.Save();
        vm.ShowOn(on); // the switch follows, however it was turned
        if (on && vm.IsSupported) Start(vm);
        else vm.Stop();
    }

    internal IReadOnlyDictionary<string, string> OptionsOf(string id) =>
        Settings.ModuleOptions.TryGetValue(id, out var values) ? values : new Dictionary<string, string>();

    /// <summary>A changed option: saved, and the module started again so it reads it.</summary>
    internal void SetOption(ModuleViewModel vm, string key, string value)
    {
        if (!Settings.ModuleOptions.TryGetValue(vm.Id, out var values)) Settings.ModuleOptions[vm.Id] = values = new();
        values[key] = value;
        _services.Settings.Save();
        if (vm.IsRunning) Start(vm);
    }

    internal ModuleStorage StorageOf(string id) => new(_store.DataFile(id));

    internal ModuleSecrets SecretsOf(string id) => new(_store.SecretsFile(id));


    internal void Start(ModuleViewModel vm)
    {
        if (IsPaused) return; // (turned on, or loaded, while they're all paused: it runs once they aren't)
        vm.Start(StorageOf(vm.Id), OptionsOf(vm.Id));
        if (vm.Has("events")) ModsMayHaveChanged(); // what mods there are now, to tell it what changes
    }

    // ------------------------------------------------------------ developer mode

    public bool DeveloperMode
    {
        get => Settings.ModuleDeveloperMode;
        set
        {
            if (Settings.ModuleDeveloperMode == value) return;
            Settings.ModuleDeveloperMode = value;
            _services.Settings.Save();
            if (value)
            {
                foreach (var folder in Settings.ModuleFolders.ToList()) TryLoadFolder(folder, quiet: true);
            }
            else
            {
                // Folders being worked on go (they're remembered for next time); added copies come back.
                foreach (var dev in Items.Where(m => m.IsDev).ToList())
                {
                    var folder = dev.DevFolder!;
                    Remove(dev);
                    Settings.ModuleFolders.Add(folder);
                }
                _services.Settings.Save();
            }
        }
    }

    /// <summary>Loads a module from its folder (developer mode): it runs as it is and starts again whenever a file is saved.</summary>
    public ModuleViewModel LoadFolder(string folder)
    {
        var source = ModuleCatalog.RefuseImpostor(ModuleStore.ReadFolder(folder));
        var existing = Find(source.Manifest.Id);
        if (existing is not null)
        {
            existing.Stop();
            Items.Remove(existing);
            if (existing.IsDev && existing.DevFolder != source.DevFolder) StopWatching(existing.DevFolder!);
        }
        var vm = new ModuleViewModel(this, source);
        Insert(vm);
        if (!Settings.ModuleFolders.Contains(source.DevFolder!)) Settings.ModuleFolders.Add(source.DevFolder!);
        _services.Settings.Save();
        Watch(vm.DevFolder!);
        vm.AddLog($"Loaded from {source.DevFolder}");
        if (vm.IsSupported) Start(vm);
        return vm;
    }

    private void TryLoadFolder(string folder, bool quiet)
    {
        try
        {
            LoadFolder(folder);
        }
        catch (Exception ex) when (ex is ModuleException or IOException or UnauthorizedAccessException)
        {
            if (!quiet) Toasts.Error("Couldn't load that folder", ex.Message);
        }
    }

    /// <summary>Starts a folder's module again from its files as they are now.</summary>
    public void Reload(ModuleViewModel vm)
    {
        if (!vm.IsDev) return;
        try
        {
            var source = ModuleStore.ReadFolder(vm.DevFolder!);
            vm.Replace(source);
            vm.AddLog("Reloaded");
            if (vm.IsSupported) Start(vm);
        }
        catch (Exception ex) when (ex is ModuleException or IOException or UnauthorizedAccessException)
        {
            vm.Stop();
            vm.Fail(ex.Message);
        }
    }

    private void Watch(string folder)
    {
        if (_watchers.ContainsKey(folder)) return;
        try
        {
            var watcher = new FileSystemWatcher(folder) { IncludeSubdirectories = false, NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size };
            IDisposable? debounce = null;
            void Changed(object? sender, FileSystemEventArgs e) => Dispatcher.UIThread.Post(() =>
            {
                // Editors save in bursts: reload once they're done
                debounce?.Dispose();
                debounce = DispatcherTimer.RunOnce(() =>
                {
                    if (Items.FirstOrDefault(m => m.IsDev && m.DevFolder == folder) is { } vm) Reload(vm);
                }, TimeSpan.FromMilliseconds(300));
            });
            watcher.Changed += Changed;
            watcher.Created += Changed;
            watcher.Renamed += (s, e) => Changed(s, e);
            watcher.EnableRaisingEvents = true;
            _watchers[folder] = watcher;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            // No watching (a network folder): Reload still works.
        }
    }

    private void StopWatching(string folder)
    {
        if (_watchers.Remove(folder, out var watcher)) watcher.Dispose();
    }

    /// <summary>Writes the example module (Daily Streak) into <paramref name="parent"/>, ready to change and load.</summary>
    public static string WriteExample(string parent)
    {
        var folder = Path.Combine(parent, "daily-streak");
        for (var i = 2; Directory.Exists(folder); i++) folder = Path.Combine(parent, $"daily-streak-{i}");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "module.json"), ExampleModule.Manifest);
        File.WriteAllText(Path.Combine(folder, "main.js"), ExampleModule.Script);
        File.WriteAllText(Path.Combine(folder, "README.md"), ExampleModule.Readme);
        return folder;
    }

    // ------------------------------------------------------------ what happens in Modal

    public void GameStarted(InstanceViewModel instance)
    {
        SnapInstances();
        RaiseGame("gameStarted", instance, null);
    }

    public void GameStopped(InstanceViewModel instance, double minutes, bool crashed)
    {
        SnapInstances();
        RaiseGame("gameStopped", instance, (minutes, crashed));
        TellScreenshots(instance, DateTime.Now.AddMinutes(-minutes - 1));
    }

    private void RaiseGame(string name, InstanceViewModel instance, (double Minutes, bool Crashed)? stopped)
    {
        if (stopped is not { } end)
        {
            RaiseFor(instance.Id, name, About(instance));
            return;
        }
        RaiseFor(instance.Id, name, new
        {
            id = instance.Id,
            instance = instance.Name,
            version = instance.GameVersion,
            loader = instance.LoaderName,
            minutes = Math.Round(end.Minutes, 1),
            crashed = end.Crashed,
        });
    }

    /// <summary>"Send a test event": a game of Survival stopping after 42 minutes, only to this module.</summary>
    public void SendTest(ModuleViewModel vm)
    {
        vm.AddLog("Test event: gameStopped");
        var first = _services.InstanceStore.All.FirstOrDefault();
        vm.Raise("gameStopped", new { id = first?.Id ?? "survival", instance = first?.Name ?? "Survival", version = first?.GameVersion ?? "1.21.1",
            loader = first?.LoaderName ?? "Fabric", minutes = 42.0, crashed = false, test = true });
    }

    /// <summary>What a module may know about Modal itself (<c>modal.app</c>).</summary>
    internal IReadOnlyDictionary<string, string> AppInfo => new Dictionary<string, string>
    {
        ["version"] = Core.Net.ModalHttp.LauncherVersion,
        ["language"] = Settings.Language ?? "en-US",
        ["os"] = OsName,
    };

    // ------------------------------------------------------------ Home

    internal void SetCard(ModuleViewModel vm, string title, string text, string icon)
    {
        var existing = Cards.FirstOrDefault(c => c.ModuleId == vm.Id);
        if (string.IsNullOrWhiteSpace(title))
        {
            if (existing is not null) Cards.Remove(existing);
            return;
        }
        var card = new ModuleCardViewModel(vm.Id, vm.Name, ModuleViewModel.Clip(title, 60), ModuleViewModel.Clip(text, 160),
            ModuleViewModel.IconFor(string.IsNullOrWhiteSpace(icon) ? vm.IconName : icon), vm.Tint);
        if (existing is null) Cards.Add(card);
        else Cards[Cards.IndexOf(existing)] = card;
    }

    internal void ClearCard(ModuleViewModel vm)
    {
        ClearSidebar(vm);
        ClearParts(vm);
        LetGo(vm);
        if (Cards.FirstOrDefault(c => c.ModuleId == vm.Id) is { } card) Cards.Remove(card);
    }
}

/// <summary>A module's card on Home.</summary>
public sealed record ModuleCardViewModel(string ModuleId, string ModuleName, string Title, string Text, UI.Icons.LucideIconKind Icon, Avalonia.Media.IBrush Tint)
{
    public bool HasText => Text.Length > 0;
}

/// <summary>The module Modal can write out for someone starting their own (the one in the module guide).</summary>
internal static class ExampleModule
{
    public const string Manifest = """
        {
          "id": "dev.example.daily-streak",
          "name": "Daily Streak",
          "version": "1.0.0",
          "author": "You",
          "description": "Counts the days in a row you've played and shows your streak on Home.",
          "api": 4,
          "main": "main.js",
          "icon": "flame",
          "permissions": ["events", "home"],
          "options": [
            { "key": "goal", "label": "Streak goal", "type": "choice", "choices": ["7 days", "30 days", "100 days"], "default": "30 days" }
          ]
        }
        """;

    public const string Script = """
        // Daily Streak: an example Modal module (module API 4).
        // It runs in Modal's sandbox: there are no files, no internet and no Node or browser APIs, only `modal`.
        // Save this file while developer mode has the folder loaded, and Modal starts it again straight away.

        const day = (ms) => new Date(ms).toISOString().slice(0, 10);

        modal.on("gameStopped", (game) => {
          const today = day(Date.now());
          const last = modal.storage.get("lastDay");
          if (last === today) return; // today already counts

          const yesterday = day(Date.now() - 86400000);
          const streak = last === yesterday ? (modal.storage.get("streak") ?? 0) + 1 : 1;
          modal.storage.set("lastDay", today);
          modal.storage.set("streak", streak);
          modal.log(`Played ${game.instance} for ${game.minutes} min: streak ${streak}`);
          showCard(streak);
        });

        function showCard(streak) {
          const goal = parseInt(modal.options.goal, 10);
          modal.home.card({
            title: streak === 1 ? "1 day in a row" : `${streak} days in a row`,
            text: streak >= goal ? "Goal reached. Keep it going!" : `${goal - streak} more to reach your goal.`,
            icon: "flame",
          });
        }

        const streak = modal.storage.get("streak");
        if (streak) showCard(streak);
        """;

    public const string Readme = """
        # Daily Streak, an example Modal module

        A module is a folder with two files:

        - `module.json` says who it is, what it may do (`permissions`) and its `options`.
        - `main.js` is its code. It can only use the `modal` object.

        It can bring more, named in `module.json`: `"files": ["lib/dates.js", "img/logo.png", "lang/de.json"]` (js, json, txt,
        md, csv and pictures; 64 files, 8 MB in all). `require("./lib/dates.js")` runs another file (`module.exports`),
        `modal.assets.text(name)` and `.json(name)` read one, and `modal.assets.image("img/logo.png")` is a picture you can draw.

        While you work on it: Settings › Modules › Developer mode › Load a folder. Modal reloads it every time you
        save, and "Send a test event" runs it without starting Minecraft. Its log is under the module.

        To share it: zip its files (`module.json` at the top of the zip, not in a folder) and rename the zip to
        `something.modalmodule`. Anyone can double-click that file, or drop it on Settings › Modules.

        ## module.json

        | Field | What it is |
        | ----- | ---------- |
        | `id`, `name`, `version`, `api`, `main` | needed: `"dev.yourname.module"`, its name, `"1.0.0"`, `4`, `"main.js"` |
        | `author`, `description`, `icon` | shown when it's added (`icon` is a Lucide name) |
        | `permissions` | what it asks for when it's added |
        | `optional` | what it may ask for later, with `modal.request(permission, why)` |
        | `reasons` | `{ "worlds": "To back them up after each game" }`: shown beside each permission, as your words. Up to 140 characters |
        | `options` | up to 16: `{ "key", "label", "type", "default" }`, where `type` is `toggle`, `choice` (`choices`), `number` (`min`, `max`, `step`), `text` (`placeholder`) or `color` |
        | `files` | its other files |
        | `updates` | an https address that answers `{ "version": "1.1.0", "url": "https://.../my.modalmodule" }`. The player can look, or have Modal look every day; Modal shows what the new version asks for before it's added |
        | `network`, `slots`, `components`, `sidebar`, `discover`, `settings`, `instanceTab`, `talksTo` | go with the permission that needs them (below) |

        ## What `modal` has (module API 4)

        Every module has these, with no permission:

        - `modal.storage.get(key)`, `.set(key, value)`, `.remove(key)`: JSON values, 4 MB in all, its own. `.in("name")` is
          the same under a name of its own (an instance's id, say).
        - `modal.secrets.get(name)`, `.set(name, text)`, `.remove(name)`: keys and tokens, encrypted on the disk (32, 8 KB each).
        - `setTimeout`, `setInterval` (at most once a second), `clearTimeout`, `clearInterval`, and
          `modal.schedule.daily("18:30", fn, { catchUp: "name" })`, `.every(minutes, fn)`, `.at(date, fn)`: while Modal is
          open; each returns a function that stops it. `catchUp` runs a day Modal was closed for when it's opened next.
        - `modal.has(permission)`, and `await modal.request(permission, why)`: Modal asks the player, and answers true or false.
          A no is a no until Modal is opened again.
        - `modal.t(key, { name })`: your texts in the player's language, from `lang/de-DE.json`, `lang/de.json`, else `lang/en.json`.
        - `modal.format.bytes(n)`, `.duration(seconds)`, `.number(n)`, `.date(when)`, `.relative(when)`: as Modal writes them.
        - `modal.util.uuid()`, `.random(bytes)`, `.sha256(text)`, `.toBase64(text)`, `.fromBase64(text)`.
        - 👆 `modal.open("home")` (`instances`, `discover`, `skins`, `screenshots`, `servers`, `settings`, `self`), or
          `{ instance: id, tab: "logs" }` (`tab: "self"` is your own tab there), `{ server: id }`, `{ search: "sodium" }`.
        - `modal.options.<key>`, `modal.log(...)` (or `console.log`), `modal.ui` (below), `modal.app` (`version`, `language`,
          `os`), `modal.permissions` and `modal.apiVersion`.

        Everything else is a permission: a switch the player sees when adding the module (and can change later). The ones
        marked ⚠ are shown in yellow, ⛔ in red, and **both start off**: your module only gets them if the player turns them
        on, so it has to run without them. What's off isn't there at all: check before using it (`if (modal.http) ...`). Things done in Modal answer later with a promise, and can be refused: catch that. The ones marked 👆
        only work when the player clicks one of your buttons (or while you wait on something a click started).

        **Shows things in Modal** (always with your module's name on them)

        | Permission     | What it unlocks |
        | -------------- | --------------- |
        | `notify`       | `modal.notify(title, message, { button, onPress })`: a note in Modal's corner, at most 3 a minute, with one button if you like. `const t = modal.task(title, { icon })`, then `t.update(0..1, text)` and `t.done(text)` or `t.fail(text)`: something that takes a while, with a bar in the sidebar |
        | `popup`        | `modal.popup({ title, text, body, buttons: [{ text, style, onPress }] })`: at most 3 a minute, with no limit while answering a click. Two buttons share its row, the `"primary"` one last (a third goes above them, small); Modal adds an X. `onClose` hears it close. A button with `stays: true` leaves it open, and `wide: true` gives it more room. With `modal.popup({ render: () => ({ title, text, body, buttons }), onClose })` it can change while it's open: you get `{ refresh(), close(), isOpen }` back. `await modal.ask({ title, text, fields: [{ name, label, type, value }] })` is a form: its values, or null (`type`: text, number, slider, toggle, choice, color) |
        | `home`         | `modal.home.card({ title, text, icon })` and `modal.home.clear()`: one card on Home |
        | `sidebar`      | with `"sidebar": { "title", "icon" }` in module.json: `modal.sidebar.render(() => parts)`, `.refresh()`, and `.badge(3)` for a number beside its name. `icon` can be a drawing of your own that moves (below); `.play()` plays its click animation (6 a minute), `.icon("img/other.json")` changes it while you run, `.icon(null)` puts it back |
        | `sidebar.line` | `modal.sidebarLine.line({ title, text, icon, progress })`, `.clear()`, and `.label("self", text)`: another name for your own page. Modal's pages keep theirs |
        | `discover`     | with `"discover": { "title", "icon", "placeholder" }`: `modal.discover.search(async query => [{ title, text, author, image, badges, actions }])` |
        | `settings`     | with `"settings": { "title", "icon" }`: `modal.settingsTab.render(() => parts)`, `.refresh()` |
        | `instance.tab` | with `"instanceTab": { "title", "icon" }`: a tab on every instance's page. `modal.instanceTab.render(instance => parts)` (`instance.id`, `.name`, `.version`, `.loader`, `.running`), `.refresh(id?)` |

        | `menus`        | `modal.menus.add("instance", { title, icon }, instance => ...)` (or `"screenshot"`): up to 4 rows in a right-click menu. `await modal.shortcuts.add("Ctrl+Shift+B", title, fn)`: Ctrl+Shift with a letter (not Z), number or F key, while Modal is in front |
        | `themes`       | `modal.themes.list()`, `.add({ name, light, accent, background, sidebar, surface, border, text, secondaryText })` or `.add({ name, seed })`, `.apply(id)`: with an Undo for the player; text has to be readable |
        | `screens`      | with `"slots": [...]`: parts of your own inside Modal's existing screens. `modal.screens.render(slot, context => parts or null)`, `.refresh(slot?, id?)`. The places: `home`, `instances`, `servers`, `screenshots`, `skins` (context `{}`), `instance.content`, `instance.logs`, `instance.settings` (the instance), `server` (`id`, `name`, `version`, `running`), `discover` (`{}`), `project` (a project's page in Discover: `id`, `slug`, `title`, `source`, `type`). Modal frames each part with your module's name and "Hide here", keeps it to 200 parts and scrolls it past 420 px. `null` shows nothing there. Two more kinds of place, for buttons and labels inside what Modal already shows, are below |

        Every `render` can return a promise: Modal draws what it resolves to.

        ## Buttons and labels inside Modal's own pages

        Two kinds of place in `slots` sit in what's already there, instead of in a frame of their own.

        **Buttons beside Modal's**, at the top of a page: `home.buttons`, `instances.buttons`, `instance.buttons`, `servers.buttons`,
        `server.buttons`, `screenshots.buttons`, `skins.buttons`, `discover.buttons` and `project.buttons`. Return one button, or a `row` of two:

        ```js
        modal.screens.render("instance.buttons", (instance) =>
          modal.ui.button("Back up now", () => backUp(instance.id), null, { icon: "archive", tip: "Every world in it" }));
        ```

        It shows as its icon, and its words when the pointer is on it. With more than two from all the player's modules (more
        than one in a small window or a side panel), they go in one menu.

        **Labels after a name in a list**: `instance.row` (needs `instances.read`), `mod.row` (`instances.read` or `instances.mods`),
        `world.row` (`worlds`), `server.row` (`servers.read`) and `result.row` (`platforms`). Without room for its words, a label is its icon alone. Your function runs for each row that shows. Return a badge,
        a `row` of two, or null:

        ```js
        modal.screens.render("mod.row", (mod) =>
          notes[mod.file] ? modal.ui.badge("Note", { icon: "pencil", color: "accent", tip: notes[mod.file], onPress: () => edit(mod) }) : null);
        ```

        What each is told: `instance.row` and `instance.buttons` the instance, `server.row` and `server.buttons` the server, `project.buttons` and `result.row` the project (`id`, `slug`,
        `title`, `source`, `type`), `mod.row` `{ instance, type, file, title, version, enabled, project, source }`, `world.row` `{ instance, folder, name, lastPlayed }`.
        Rows are drawn again when that changes, or when you call `modal.screens.refresh("mod.row")`.

        ## Changing and removing Modal's own parts

        With `components` ⚠ and `"components": ["home.recent", "instance.play"]` in module.json (24 at most), you can change
        how those parts of Modal look, or take them away:

        ```js
        modal.components.remove("home.recent");
        modal.components.change("instance.play", { text: "Launch", icon: "rocket", background: "#7C3AED", tip: "Good luck" });
        modal.components.restore("instance.play"); // or restore() for all of yours
        ```

        Each `change` is the whole change: what you leave out is Modal's. The install window names every part before the player
        allows it, and it's off until they turn it on. Colours are `accent`, `success`, `warning` or `"#RRGGBB"`, but no reds, and no trash icons: those are how Modal says something gets deleted. Modal picks
        black or white words to go on a `background`, and leaves out a `color` that can't be read on the page. The tip always
        ends with "Changed by" and your module's name. Buttons still do what they did: to have one of your own, add it with `screens`.

        | Part | What it is | Can change | Can be removed |
        | ---- | ---------- | ---------- | -------------- |
        | `home.greeting` | Home: the greeting | text (40), color, tip | yes |
        | `home.featured` | Home: the big instance | only removing | yes |
        | `home.play` | Home: Play | text (16), icon, background, tip | yes |
        | `home.manage` | Home: Manage | text (16), icon, background, tip | yes |
        | `home.recent` | Home: Recent instances | text (40) | yes |
        | `home.viewAll` | Home: View all | text (16), icon, background, tip | yes |
        | `home.worlds` | Home: Worlds | text (40) | yes |
        | `home.quick` | Home: Quick actions | text (40) | yes |
        | `home.recommended` | Home: Recommended for you | text (40) | yes |
        | `home.newPicks` | Home: New picks | text (16), icon, background, tip | yes |
        | `instances.search` | Instances: the search | text (40) | yes |
        | `instances.new` | Instances: New | text (16), icon, background, tip | no |
        | `instances.play` | Instances: Play beside each one | icon, background, tip | yes |
        | `instance.version` | An instance's page: the version picker | icon, background, tip | yes |
        | `instance.share` | An instance's page: Share with friends | icon, background | yes |
        | `instance.more` | An instance's page: More | icon, background, tip | yes |
        | `instance.play` | An instance's page: Play | text (12), icon, background, tip | no |
        | `instance.search` | An instance's content: the search | text (40) | yes |
        | `instance.folder` | An instance's content: Open folder | icon, background, tip | yes |
        | `instance.refresh` | An instance's content: Refresh | icon, background, tip | yes |
        | `instance.add` | An instance's content: the add button | text (16), icon, background, tip | no |
        | `instance.logSearch` | An instance's log: the search | text (40) | yes |
        | `instance.logCopy` | An instance's log: Copy | icon, background, tip | yes |
        | `instance.logFiles` | An instance's log: Log files | icon, background, tip | yes |
        | `instance.crashReports` | An instance's log: Crash reports | icon, background, tip | yes |
        | `servers.search` | My servers: the search | text (40) | yes |
        | `servers.import` | My servers: Import | text (16), icon, background, tip | yes |
        | `servers.new` | My servers: New server | text (16), icon, background, tip | no |
        | `servers.start` | My servers: Start beside each one | text (16), icon, background, tip | yes |
        | `server.folder` | A server's page: Open server folder | icon, background, tip | yes |
        | `server.restart` | A server's page: Restart | icon, background, tip | yes |
        | `server.start` | A server's page: Start | text (12), icon, background, tip | no |
        | `server.stats` | A server's page: the numbers | only removing | yes |
        | `server.console` | A server's page: the console | text (40) | yes |
        | `server.openConsole` | A server's page: Open console | text (16), icon, background, tip | yes |
        | `server.join` | A server's page: How to join | text (40) | yes |
        | `server.details` | A server's page: Details | text (40) | yes |
        | `screenshots.refresh` | Screenshots: Refresh | icon, background, tip | yes |
        | `screenshots.folder` | Screenshots: Open folder | text (16), icon, background, tip | yes |
        | `screenshots.category` | Screenshots: New category | text (16), icon, background, tip | yes |
        | `screenshots.filters` | Screenshots: the instances to pick from | only removing | yes |
        | `screenshots.count` | Screenshots: the count | text (40), color, tip | yes |
        | `skins.add` | Skins: Add | text (16), icon, background, tip | no |
        | `skins.turn` | Skins: Turn around | icon, background, tip | yes |
        | `skins.wear` | Skins: Wear this skin | text (16), icon, background, tip | no |
        | `skins.edit` | Skins: Edit | text (16), icon, background, tip | yes |
        | `skins.capes` | Skins: Cape | text (40) | yes |
        | `discover.search` | Discover: the search | text (40) | no |
        | `discover.sort` | Discover: the sorting | only removing | yes |
        | `discover.install` | Discover: Install beside each result | text (16), icon, background, tip | yes |
        | `discover.details` | Discover: Details beside each result | text (16), icon, background, tip | yes |
        | `project.install` | A project's page: Install | text (16), icon, background, tip | no |
        | `project.like` | A project's page: the like button | icon, background | yes |
        | `project.website` | A project's page: the website button | text (16), icon, background, tip | yes |
        | `project.compatibility` | A project's page: Compatibility | text (40) | yes |
        | `project.links` | A project's page: Links | text (40) | yes |
        | `project.creators` | A project's page: Creators | text (40) | yes |
        | `project.details` | A project's page: Details | text (40) | yes |

        ## What a module can't do to Modal

        - Only the parts in that table can change. The sidebar, all of Settings, Modal's own pop-ups (every "are you sure?" and
          what modules have to ask for), notifications, the window's buttons, and everything that deletes something or warns in
          red aren't in it, and a module can't reach them any other way.
        - What a page is for stays: Play, New, Install and the others marked "no" can look different, but not go away.
        - When your module stops, everything it changed is Modal's again at once. The player can also put Modal's back in
          Settings › Modules while your module keeps running: `change` and `remove` go on working, and nothing shows.
        - Of two modules that change the same part, one that removes it wins; otherwise the last to change each thing.
        - A page's header takes two module buttons and a row takes three labels (two from one module, 24 characters each), however
          many modules there are. A label that would squeeze the name isn't shown, and no row gets taller.
        - The player can right-click anything of yours to hide it there. Settings has no places for modules outside their own tabs.
        - A theme needs readable text and visible red warnings, and can't be switched while Modal is asking something.
        - Settings › Modules can pause every module at once. Modal also opens without them if Shift is held (Windows), if it's
          started with `--no-modules`, or if it was cut off twice in a row while starting.

        **Hears what happens, and uses Modal's own services**

        | Permission     | What it unlocks |
        | -------------- | --------------- |
        | `events`       | `modal.on(event, fn)`: `gameStarted` and `gameStopped` (`id`, `instance`, `version`, `loader`; stopping adds `minutes`, `crashed`), `instanceAdded`, `instanceRemoved`, `serverStarted`, `serverStopped`, `gamePreparing`, `gameCrashed` (`title`, `text`, `known`), `permissionGranted`. With the permission for them too: `modAdded`, `modUpdated` (`from`), `modRemoved` (`file`, `title`, `version`; `instances.read` or `instances.mods`), `screenshotTaken` (`screenshots`), `worldBackedUp` (`worlds`), `playerJoined`, `playerLeft` (`servers.read`) |
        | `launch.check` | `modal.launchCheck(game => null or { title, text })`: asked (1.5 s at most) before a game starts. An answer shows Modal's window with "Play anyway". `modal.beforeLaunch(async (game, { status }) => { status("Backing up"); ... })`: does something first; the game waits, a minute at most (longer while Modal is asking the player about mods, or changing them) |
        | `platforms`    | `modal.platforms.search(query, { source, type, version, loader, sort, limit })`, `.project(id, { source })`, `.best(id, { source, type, version, loader, instance })`, `.versions([{ source, project, version }])` (what up to 500 exact versions are called: `{ title, name, icon, url, size, found, byHand, available }`): Modrinth and CurseForge, read only, 60 a minute. Their pictures load in your parts |
        | `clipboard`    | 👆 `modal.clipboard.copy(text)` |
        | `links`        | 👆 `await modal.links.open(url)` → `{ opened }`: a web page in the browser, 5 a minute. Each time, Modal first says that your module is sending the player there, not Modal, and shows the address |
        | `files.user`   | 👆 `modal.files.save(name, text)` and `modal.files.open({ types: ["json"] })` → `{ name, text }`: the player picks the file in their PC's own window. Text only, 5 MB |

        **Reaches your data, your instances and the internet**

        | Permission         | What it unlocks |
        | ------------------ | --------------- |
        | `network` ⚠        | with `"network": ["api.example.com"]`: `await modal.http.get(url)`, `.post(url, body)`, `.put`, `.patch`, `.delete` → `{ status, ok, text, json() }`. Only those sites, https only, 60 a minute, 2 MB answers; never this PC's network. The player agrees on your page or tab first. With anything that reads about them, the install window says you could send it there. `.bytes(url)` → `{ base64 }` (5 MB), 👆 `.download(url, name)` (the player picks where; no programs; 1 GB). `modal.socket("wss://...", { onOpen, onMessage, onClose })` → `.send(data)`, `.close()`: 3 at once, 256 KB a message |
        | `signin` ⚠         | with `network`: 👆 `await modal.signIn({ authorize, token, clientId, scope, port })` → `{ accessToken, refreshToken, expiresIn }`: OAuth with PKCE in the player's browser, on your sites. The redirect address is `http://127.0.0.1:<port>/callback` (any free port, unless you name one). Keep the tokens in `modal.secrets` |
        | `modules` ⚠        | with `"talksTo": ["dev.other.module"]`, both ways: `modal.modules.list()`, `await modal.modules.send(id, data)` → its answer, `.onMessage(({ from, data }) => answer)` |
        | `multiplayer` ⚠    | `modal.multiplayer.ping(address)` → `{ online, players, maxPlayers, version, text, latency }`, `.list(instance)`, `.add(instance, { name, address })` (Modal asks) |
        | `discord` ⚠        | `modal.discord.set({ details, state })`, `.clear()`: the words of the player's Discord status, while they have it on |
        | `skins` ⚠          | `modal.skins.list()` (`image` can be drawn), `.add({ name, model, asset or png })`, `.wear(id)` and `.remove(id)` (Modal asks) |
        | `clipboard.read` ⚠ | 👆 `modal.clipboard.paste()` → text |
        | `system` ⚠         | `modal.system.get()` → `{ os, version, memoryMb, cores, freeBytes }` |
        | `account` ⚠        | `modal.account.get()` → `{ name, uuid }`: never a password or sign-in |
        | `instances.read` ⚠ | `modal.instances.list()` (names, versions, loaders, memory, mods, whether it's running) `.content(id)` (what Modal installed, with versions) and `.size(id)`. The player can choose which instances you see: the others aren't in the list |
        | `instances.files` ⚠ | `.readFile(id, path)`, `.writeFile(id, path, text)`, `.listFiles(id, folder)`: text files only, never in mods/ or scripts |
        | `instances.edit` ⚠ | `.addMod(id, { project, source, type, version })` (Modal asks first), `.changeMods(id, { add: [{ source, project, version, replaces }], off: [file], on: [file], from })` (up to 500 exact versions at once; `replaces` is a file, `from` says whose list it is. Modal asks once, naming every mod, keeps the old mods as a snapshot, then changes all of them or none; `off` and `on` need `instances.mods`) → `{ changed, refused, added, replaced, off, on, alsoOff, byHand, unavailable, snapshot }`, `.updateMod(id, project)`, `.updateModpack(id)`, `.rename(id, name)`, `.setIcon(id, icon)`, `.setMemory(id, megabytes)`, `.setWindowSize(id, w, h)`, `.clearWindowSize(id)` |
        | `instances.mods` ⚠ | `.mods(id, "mod")` (or `resourcepack`, `shader`) → `{ file, title, version, enabled }`, `.identify(id)` → `{ complete, mods }` (every mod with what its file is on Modrinth or CurseForge: `projects`, and what it says itself: `ids`, `needs`, `clientOnly`; `complete` is false when Modrinth couldn't be reached), `.setModEnabled(id, file, on)`, `.removeMod(id, file)` (Modal asks) |
        | `instances.organize` ⚠ | `.duplicate(id, name)`, `.categories()`, `.setCategory(id, name)` ("" for none), 👆 `.exportPack(id)` |
        | `instances.snapshots` ⚠ | `.snapshot(id, note)`, `.snapshots(id)`, `.restoreSnapshot(id, name)` (Modal asks, and keeps the setup as it is first), `.deleteSnapshot(id, name)`: mods, configs and settings, never worlds; 10 each. The ones `changeMods` makes have `modsOnly`: putting one back only touches the mods |
        | `instances.play` ⚠ | `.launch(id)` (once in 30 s; Modal says so), `.launch(id, { world })` or `{ server }` (one that isn't in its list, Modal asks) and 👆 `.stop(id)` |
        | `instances.add` ⚠  | `.create({ name, version, loader })` and `.addModpack({ project, source, version })`: Modal asks each time |
        | `instances.delete` ⚠ | `.delete(id)`: Modal asks, one a minute |
        | `worlds` ⚠         | `modal.worlds.list(id)`, `.backup(id, world)`, `.backups(id, world?)`, `.deleteBackup(id, world, name)`, `.restore(id, world, name)` (Modal asks, and backs the world up first). `icon` is a picture you can draw |
        | `screenshots` ⚠    | `modal.screenshots.list(id?)` → `{ instance, name, taken, image }` and 👆 `.open(id, name)`. Draw `image` with `ui.image`: Modal shows it, your code never gets the picture |
        | `worlds.manage` ⚠  | `modal.worlds.copyTo(id, world, otherId)`, `.delete(id, world)` (Modal asks, and keeps a backup) |
        | `screenshots.manage` ⚠ | `modal.screenshots.delete(id, names)` (Modal asks), 👆 `.saveAs(id, name)`, 👆 `.copy(id, name)` |
        | `logs` ⚠           | `modal.logs.current(id)`, `.list(id)`, `.read(id, name)`, `.watch(id, lines => ...)` (new lines about once a second; returns a function that stops watching) |
        | `servers.read` ⚠   | `modal.servers.list()`, `.console(id)`, `.watch(id, lines => ...)` |
        | `servers.control` ⚠ | `modal.servers.start(id)`, `.stop(id)`, `.send(id, command)` (30 a minute) |
        | `servers.manage` ⚠ | `modal.servers.create({ name, software, version, memoryMb })`, `.settings(id)`, `.setSetting(id, key, value)`, `.players(id)`, `.setPlayer(id, "operators" or "whitelist" or "banned", name, on)`, `.addons(id)`, `.setAddon(id, file, on)`, `.addPlugin(id, project)`, `.backup(id)`, `.backups(id)`, `.restoreBackup(id, name)`. Modal asks for what creates, runs, overwrites or decides who gets in |
        | `unsafe` ⛔        | Can run programs on the player's PC. `modal.unsafe.addFile(id, path, url)`, `.removeFile(id, path)`, `.addInstance(...)`, `.addModpack(url)`, `.setJvmArguments(id, args)`, `.setJavaPath(id, path)`. Modal asks every time, in red |

        Modules made for API 1 to 3 still run: their permissions are read as the new ones (`home.card` is `home`,
        `sidebar.edit` is `sidebar.line`, `settings.tab` is `settings`, `instances.manage` is `instances.edit`,
        `instances.launch` is `instances.play`, `console` is `servers.read`, `instances.unsafe` is `unsafe`, and
        `storage` is no longer needed).

        Parts to draw with (`modal.ui`): `text(t, "title" | "heading" | "caption" | "muted")`, `button(t, onPress, "primary" | "ghost" | "danger", { icon })`,
        `row(...)`, `column(...)`, `list(...)`, `card({ title, text, icon, image, badges, onPress, children })`, `image(url, { width, height })`, `badge(t)`,
        `divider()`, `progress(0..1, label, { aside, color })`, `section(title, { subtitle, aside }, ...)`, `grid(...)`,
        `hero({ title, subtitle, icon }, ring, ...)`, `stat(value, label, { icon, subtitle, color })`, `ring(0..1, text, { subtitle, color })`,
        `chart([{ text, value, title, selected, color }], { height })`, `tabs([{ text, selected, onPress }])`, `rows(...)`,
        `item({ title, text, aside, icon, url, color, badges, onPress }, ...)`, `notice(t, { title, color })`, `empty(title, t, icon)`,
        `switch(t, on, value => ..., { subtitle })`, `select(t, choices, choice, value => ..., { subtitle })`,
        `input(t, value, value => ..., { placeholder, style: "multiline" })` (what's typed arrives when the box is left, or on Enter),
        `number(t, value, fn, { min, max, step })`, `slider(t, value, fn, { min, max, step, aside: " GB" })`, `color(t, "#5CC8FF", fn)`,
        `table(["Mod", "Size"], [["Sodium", "1.2 MB"]], row => ...)` (its headings sort it; `row` is the row's place in what you gave),
        `lines([{ text, values: [1, 2, 3], color }], labels, { title, height, aside })`, `sortable([{ ...ui.text("One"), id: "one" }], ids => ...)`,
        `markdown(t)`, `code(t)`, `details(title, { selected: true }, ...)`, `spinner(t)` and, with `files.user`,
        `drop(t, ({ name, text }) => ..., { choices: ["json"] })` (a place to drop a file, or click for one).
        Colours are `accent`, `success`, `warning` and `danger`. Pictures load from your own sites, and from Modrinth and
        CurseForge with `platforms`.

        ## An animated icon of your own

        Your page in the sidebar can have its own icon, with its own movements when the pointer comes onto its row and
        when it's clicked: `"sidebar": { "title": "Alerts", "icon": "img/bell.json" }`, with `"img/bell.json"` in `files`.

        ```json
        { "parts": [
          { "path": "M6 9a6 6 0 0 1 12 0c0 6 2 7.5 2 7.5H4c0 0 2-1.5 2-7.5Z", "origin": [12, 3],
            "hover": { "turn": [[0, 0], [0.1, 12, "out"], [0.25, -9], [0.5, 0, "spring"]] },
            "click": { "turn": [[0, 0], [0.12, 18, "out"], [0.36, -15], [0.6, 10], [0.84, -6], [1.2, 0]] } },
          { "path": "M10 20.5a2.2 2.2 0 0 0 4 0",
            "hover": { "x": [[0.05, 0], [0.18, 1.4, "out"], [0.32, -1], [0.5, 0]] },
            "click": { "draw": [[0, 0], [0.5, 1, "out"]] } }
        ] }
        ```

        - Up to 16 parts on a 24 by 24 grid, drawn in order. `path` is what an SVG calls `d`. It's a line, or filled with
          `"fill": true` (`"evenodd"` leaves holes).
        - No colours or line widths: it takes the sidebar's, so it fits every theme. `"opacity": 0` hides a part until it moves.
        - `hover` (1.5 seconds at most) and `click` (4 at most) move a part by `x`, `y`, `turn` (degrees), `scale`, `scaleX`,
          `scaleY`, `opacity` and `draw` (how much of a line is there, 0 to 1). `origin` is the point it turns and grows about.
        - A step is `[seconds, value, ease]`: `linear`, `in`, `out`, `inOut` (what it is without one) or `spring` (a little too
          far, then back). The last one is where the part rests: 0 for `x` and `y`, 1 for the scales and `draw`, its own
          `opacity`. `turn` can end anywhere the icon looks the same.
        - With no `hover` or no `click` on any part, Modal's own small hop or jump plays. With Reduce motion on, nothing moves.

        Each run of the module's code (starting it, an event, a button) has 2 seconds and 64 MB. A module that runs
        longer is stopped, and Settings › Modules says why.
        """;
}
