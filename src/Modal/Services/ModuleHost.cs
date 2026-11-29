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
        foreach (var source in _store.LoadAll().OrderBy(s => s.Manifest.Name, StringComparer.CurrentCultureIgnoreCase))
            Items.Add(new ModuleViewModel(this, source));
        if (Settings.ModuleDeveloperMode)
            foreach (var folder in Settings.ModuleFolders.ToList()) TryLoadFolder(folder, quiet: true);
        foreach (var vm in Items.Where(IsWanted)) Start(vm);
        WatchInstances();
    }

    public ObservableCollection<ModuleViewModel> Items { get; } = new();

    /// <summary>The cards modules put on Home, one each at most.</summary>
    public ObservableCollection<ModuleCardViewModel> Cards { get; } = new();

    private Core.Settings.LauncherSettings Settings => _services.Settings.Current;

    internal ToastService Toasts => _services.Toasts;

    internal bool IsOn(ModuleViewModel vm) => vm.IsDev || Settings.EnabledModules.Contains(vm.Id);

    private bool IsWanted(ModuleViewModel vm) => vm.IsSupported && IsOn(vm);

    // ------------------------------------------------------------ adding and taking away

    /// <summary>Reads a .modalmodule (off the UI thread). Throws <see cref="ModuleException"/> saying what's wrong.</summary>
    public Task<ModuleSource> ReadAsync(string path) => Task.Run(() => ModuleCatalog.RefuseImpostor(ModuleStore.ReadPackage(path)));

    /// <summary>The module already added with this one's id (it would be replaced), if any.</summary>
    public ModuleViewModel? Find(string id) => Items.FirstOrDefault(m => m.Id == id);

    /// <summary>
    /// Adds a module that was allowed (turned on when it can run), or replaces the older version of it, with what the
    /// player left on (<paramref name="grants"/>; null: everything it asks for).
    /// </summary>
    public ModuleViewModel Add(ModuleSource source, IReadOnlyCollection<string>? grants = null)
    {
        var installed = _store.Install(source);
        var id = installed.Manifest.Id;
        Settings.ModuleGrants[id] = (grants ?? installed.Manifest.Permissions).Where(installed.Manifest.Permissions.Contains).ToList();
        // Its sites: agreed to here when it has nowhere else to ask (no page or tab); otherwise it asks there, first time
        Settings.ModuleNetworkAgreed.RemoveAll(e => e.StartsWith(id + " ", StringComparison.Ordinal));
        if (Settings.ModuleGrants[id].Contains("network") && installed.Manifest.Sidebar is null && installed.Manifest.Discover is null)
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
        Settings.ModuleNetworkAgreed.RemoveAll(e => e.StartsWith(vm.Id + " ", StringComparison.Ordinal));
        _services.Settings.Save();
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

    internal void Start(ModuleViewModel vm) => vm.Start(StorageOf(vm.Id), OptionsOf(vm.Id));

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

    public void GameStarted(InstanceViewModel instance) => Raise("gameStarted", new
    {
        instance = instance.Name,
        version = instance.GameVersion,
        loader = instance.LoaderName,
    });

    public void GameStopped(InstanceViewModel instance, double minutes, bool crashed) => Raise("gameStopped", new
    {
        instance = instance.Name,
        version = instance.GameVersion,
        loader = instance.LoaderName,
        minutes = Math.Round(minutes, 1),
        crashed,
    });

    /// <summary>"Send a test event": a game of Survival stopping after 42 minutes, only to this module.</summary>
    public void SendTest(ModuleViewModel vm)
    {
        vm.AddLog("Test event: gameStopped");
        vm.Raise("gameStopped", new { instance = "Survival", version = "1.21.1", loader = "Fabric", minutes = 42.0, crashed = false, test = true });
    }

    private void Raise(string name, object payload)
    {
        foreach (var vm in Items.Where(m => m.IsRunning).ToList()) vm.Raise(name, payload);
    }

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
          "api": 1,
          "main": "main.js",
          "icon": "flame",
          "permissions": ["events", "storage", "home.card"],
          "options": [
            { "key": "goal", "label": "Streak goal", "type": "choice", "choices": ["7 days", "30 days", "100 days"], "default": "30 days" }
          ]
        }
        """;

    public const string Script = """
        // Daily Streak: an example Modal module (module API 1).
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

        While you work on it: Settings › Modules › Developer mode › Load a folder. Modal reloads it every time you
        save, and "Send a test event" runs it without starting Minecraft. Its log is under the module.

        To share it: zip the two files (at the top of the zip, not in a folder) and rename the zip to
        `something.modalmodule`. Anyone can drop that file on Settings › Modules.

        ## What `modal` has (module API 3)

        Each permission is a switch the player sees when adding the module (and can turn off later): what's off isn't
        there at all, so check before using it (`if (modal.http) ...`). The ones marked ⚠ are shown in yellow. Things that
        happen in Modal answer later with a promise, and can be refused: catch that.

        | Permission          | What it unlocks |
        | ------------------- | --------------- |
        | `events`            | `modal.on("gameStarted" or "gameStopped", game => ...)`: `game.instance`, `game.version`, `game.loader`, and when it stops `game.minutes` and `game.crashed` |
        | `notify`            | `modal.notify(title, message)`: a note in Modal's corner, at most 3 a minute |
        | `storage`           | `modal.storage.get(key)`, `.set(key, value)`, `.remove(key)`: JSON values, 64 KB in all |
        | `home.card`         | `modal.home.card({ title, text, icon })` and `modal.home.clear()`: one card on Home |
        | `popup`             | `modal.popup({ title, text, body, buttons: [{ text, style, onPress }] })`: at most 3 a minute, with no limit while answering a click on a button on its page or in Discover; Modal adds an X you can't remove |
        | `sidebar`           | with `"sidebar": { "title", "icon" }` in module.json: `modal.sidebar.render(() => parts)` and `modal.sidebar.refresh()` |
        | `discover`          | with `"discover": { "title", "icon", "placeholder" }`: `modal.discover.search(async query => [{ title, text, author, image, badges, actions }])` |
        | `network` ⚠         | with `"network": ["api.example.com"]`: `await modal.http.get(url)` / `.post(url, body)` → `{ status, ok, text, json() }`. Only those sites, https only, 60 a minute, 2 MB answers; never this PC's network. The player agrees on your page or tab first. |
        | `instances.read` ⚠  | `modal.instances.list()`: names, versions, loaders, memory and mods |
        | `instances.files` ⚠ | `modal.instances.readFile(id, path)`, `.writeFile(id, path, text)`, `.listFiles(id, folder)`: text files (configs, options) only, never in mods/ or scripts |
        | `instances.launch` ⚠ | `modal.instances.launch(id)` (at most once in 30 s, and Modal says so) and `.setMemory(id, megabytes)` |
        | `instances.manage` ⚠ | `.installed(id)`, `.addMod(id, { project, source, type, version })` (Modrinth or CurseForge; Modal asks the player before adding a mod), `.updateMod(id, project)`, `.updateModpack(id)`, `.rename(id, name)` and `.setIcon(id, icon)` (6 a minute, and one per instance in 10 s), `.setWindowSize(id, w, h)` (640–3840 × 480–2160) and `.clearWindowSize(id)` (back to Modal's default) |
        | `instances.add` ⚠   | `modal.instances.addModpack({ project, source, version })`: Modal asks the player with its size. Bigger than 10 GB with under 250% of that free is turned down without asking. |
        | `instances.delete` ⚠ | `modal.instances.delete(id)`: Modal asks the player, one a minute |
        | `logs` ⚠            | `modal.logs.current(id)`, `.list(id)`, `.read(id, "logs/latest.log")`: logs and crash reports, past ones too |
        | `console` ⚠         | `modal.servers.list()`, `.console(id)`: what your servers' consoles say, read-only |
        | `instances.unsafe` ⛔ | Shown in red, because it can run programs on the player's PC. `modal.unsafe.addFile(id, path, url)`, `.removeFile(id, path)`, `.addInstance({ name, version, loader })`, `.addModpack(url)`, `.setJvmArguments(id, args)`, `.setJavaPath(id, path)`. Modal asks every time, showing exactly what would change. Downloads come only from your `network` sites. |
        | `sidebar.edit`      | `modal.sidebarEdit.line({ title, text, icon, progress })`, `.clear()`, `.label(page, text)`: `page` is `home`, `instances`, `discover`, `skins`, `screenshots`, `servers`, or `self` |
        | `settings.tab`      | with `"settings": { "title", "icon" }`: `modal.settingsTab.render(() => parts)`, `.refresh()` |
        | (always)            | `modal.options.<key>`, `modal.log(...)` (or `console.log`), `modal.permissions`, `modal.apiVersion` |

        Parts to draw with (`modal.ui`): `text(t, "title" | "heading" | "caption" | "muted")`, `button(t, onPress, "primary" | "ghost")`,
        `row(...)`, `column(...)`, `list(...)`, `card({ title, text, icon, image, badges, onPress })`, `image(url)`, `badge(t)`,
        `divider()`, `progress(0..1, label, { aside, color })`, `section(title, { subtitle, aside }, ...)`, `grid(...)`,
        `hero({ title, subtitle, icon }, ring, ...)`, `stat(value, label, { icon, subtitle })`, `ring(0..1, text, { subtitle, color })`,
        `chart([{ text, value, title, selected, color }], { height })`, `tabs([{ text, selected, onPress }])`, `rows(...)`,
        `item({ title, text, aside, icon, color, badges, onPress }, ...)`, `notice(t, { title, color })`, `empty(title, t, icon)`,
        `switch(t, on, value => ..., { subtitle })`, `select(t, choices, choice, value => ..., { subtitle })`.
        Colours are `accent`, `success`, `warning` and `danger`. Pictures only load from your own sites.

        Each run of the module's code (starting it, an event, a button) has 2 seconds and 32 MB. A module that runs
        longer is stopped, and Settings › Modules says why.
        """;
}
