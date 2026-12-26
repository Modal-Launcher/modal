using System.Collections.Specialized;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Modal.Controls.Scenes;
using Modal.Core.Instances;
using Modal.Core.Mods;
using Modal.Core.Modules;
using Modal.Core.Security;
using Modal.Core.Servers;
using Modal.Core.Settings;
using Modal.Core.Skins;
using Modal.Core.Util;
using Modal.Core.Worlds;
using Modal.UI.Icons;
using Modal.ViewModels;
using Modal.ViewModels.Dialogs;

namespace Modal.Services;

/// <summary>
/// The rest of module API 4: mods turned off and removed, instances copied, filed and kept as they are to go back to,
/// worlds and screenshots looked after, your look, your servers and Discord status. As everywhere: each is checked
/// against what the player allowed and the instances they chose, limited, written in the module's activity, and
/// anything that deletes, runs as a program or changes your account asks in Modal's own window each time.
/// </summary>
public sealed partial class ModuleHost
{
    private Task<object?> RunReachAsync(ModuleViewModel vm, string name, JsonElement[] args)
    {
        string Text(int at) => at < args.Length && args[at].ValueKind == JsonValueKind.String ? args[at].GetString()! : "";
        bool Flag(int at) => at < args.Length && args[at].ValueKind == JsonValueKind.True;
        int Whole(int at) => at < args.Length && args[at].ValueKind == JsonValueKind.Number && args[at].TryGetInt32(out var n) ? n : 0;
        JsonElement Object(int at) => at < args.Length ? args[at] : default;
        InstanceViewModel Mine(int at) => Instance(vm, Text(at));
        return name switch
        {
            "permissions.request" => RequestAsync(vm, Text(0), Text(1)),
            "modal.open" => Done(() => OpenPage(vm, Object(0))),
            "task.set" => Done(() => SetTask(vm, Whole(0), Object(1))),
            "task.end" => Done(() => EndTask(vm, Whole(0), Flag(1), Text(2))),
            "sidebar.badge" => Done(() => SetBadge(vm, Whole(0))),
            "sidebar.icon" => Done(() => SetSidebarIcon(vm, args.Length > 0 && args[0].ValueKind == JsonValueKind.String ? Text(0) : null)),
            "sidebar.play" => Done(() => PlaySidebarIcon(vm)),
            "menus.set" => Done(() => SetMenu(vm, Text(0), Text(1))),
            "shortcuts.set" => Done(() => SetShortcuts(vm, Text(0))),

            "instances.size" => SizeAsync(Mine(0)),
            "instances.launchInto" => LaunchIntoAsync(vm, Mine(0), Text(1), Text(2)),
            "instances.mods" => ModsAsync(Mine(0), Text(1)),
            "instances.identify" => IdentifyModsAsync(vm, Mine(0)),
            "instances.changeMods" => ChangeModsAsync(vm, Mine(0), Object(1)),
            "instances.setModEnabled" => SetModEnabledAsync(vm, Mine(0), Text(1), Flag(2), Text(3)),
            "instances.removeMod" => RemoveModAsync(vm, Mine(0), Text(1), Text(2)),
            "instances.duplicate" => DuplicateAsync(vm, Mine(0), Text(1)),
            "instances.exportPack" => ExportPackAsync(vm, Mine(0)),
            "instances.categories" => Value(_services.Categories.All.Select(c => new { name = c.Name, instances = _services.InstanceStore.All.Where(i => vm.Sees(i.Id) && _services.Categories.Of(i) == c).Select(i => i.Id).ToList() }).ToList()),
            "instances.setCategory" => Done(() => SetCategory(vm, Mine(0), Text(1))),
            "instances.snapshot" => SnapshotAsync(vm, Mine(0), Text(1)),
            "instances.snapshots" => SnapshotsAsync(Mine(0)),
            "instances.restoreSnapshot" => RestoreSnapshotAsync(vm, Mine(0), Text(1)),
            "instances.deleteSnapshot" => Done(() => DeleteSnapshot(vm, Mine(0), Text(1))),

            "worlds.copyTo" => CopyWorldAsync(vm, Mine(0), Text(1), Mine(2)),
            "worlds.delete" => DeleteWorldAsync(vm, Mine(0), Text(1)),
            "screenshots.delete" => DeleteScreenshotsAsync(vm, Mine(0), Object(1)),
            "screenshots.saveAs" => SaveScreenshotAsync(vm, Mine(0), Text(1)),
            "screenshots.copy" => CopyScreenshotAsync(vm, Mine(0), Text(1)),
            "clipboard.paste" => PasteAsync(vm),
            "system.get" => Value(new { os = OsName, version = Environment.OSVersion.Version.ToString(), memoryMb = OsInfo.TotalMemoryMb, cores = Environment.ProcessorCount, freeBytes = FreeBytes() }),

            "skins.list" => Value(_services.Skins.Entries.Select(s => new { id = s.Id, name = s.Name, model = s.Model.ToString().ToLowerInvariant(), added = s.AddedAt.ToString("o"), image = "skin:/" + s.Id }).ToList()),
            "skins.add" => AddSkinAsync(vm, Object(0)),
            "skins.wear" => WearSkinAsync(vm, Text(0)),
            "skins.remove" => RemoveSkinAsync(vm, Text(0)),
            "themes.list" => Value(ThemeList()),
            "themes.add" => Value(AddTheme(vm, Object(0))),
            "themes.apply" => Done(() => ApplyTheme(vm, Text(0))),
            "discord.set" => Done(() => SetDiscord(vm, Text(0), Text(1))),

            "multiplayer.ping" => PingAsync(vm, Text(0)),
            "multiplayer.list" => ServerListAsync(Mine(0)),
            "multiplayer.add" => AddToServerListAsync(vm, Mine(0), Text(1), Text(2)),

            "servers.create" => CreateServerAsync(vm, Object(0)),
            "servers.settings" => Value(ServerSettings(Server(Text(0)))),
            "servers.setSetting" => SetServerSettingAsync(vm, Server(Text(0)), Text(1), Text(2)),
            "servers.players" => ServerPlayersAsync(Server(Text(0))),
            "servers.setPlayer" => SetServerPlayerAsync(vm, Server(Text(0)), Text(1), Text(2), Flag(3)),
            "servers.addons" => Value(ServerData.Addons(Server(Text(0)).Model).Select(a => new { name = a.Name, file = Path.GetFileName(a.Path), size = a.Size, enabled = a.Enabled }).ToList()),
            "servers.setAddon" => Done(() => SetServerAddon(vm, Server(Text(0)), Text(1), Flag(2))),
            "servers.addPlugin" => AddServerPluginAsync(vm, Server(Text(0)), Text(1)),
            "servers.backup" => ServerBackupAsync(vm, Server(Text(0))),
            "servers.backups" => Value(ServerData.Backups(Server(Text(0)).Model).Select(b => new { name = b.Name, size = b.Size, created = b.Created.ToString("o") }).ToList()),
            "servers.restoreBackup" => RestoreServerBackupAsync(vm, Server(Text(0)), Text(1)),

            "modules.list" => Value(Partners(vm).Select(m => new { id = m.Id, name = m.Name, version = m.Version }).ToList()),
            "modules.send" => SendMessageAsync(vm, Text(0), Text(1)),
            "network.bytes" => FetchBytesAsync(vm, Text(0)),
            "network.download" => DownloadAsync(vm, Text(0), Text(1)),
            "socket.open" => OpenSocketAsync(vm, Whole(0), Text(1)),
            "socket.send" => SendSocketAsync(vm, Whole(0), Text(1)),
            "socket.close" => CloseSocketAsync(vm, Whole(0)),
            "signin.start" => SignInAsync(vm, Object(0)),
            _ => throw new ModuleException($"There's nothing called {name}."),
        };
    }

    private static string OsName => OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux";

    // ------------------------------------------------------------ asking for more, later

    private readonly HashSet<string> _refusedRequests = new();

    /// <summary>
    /// "optional" in its module.json: the module asks when it needs it, with its reason, and Modal asks the player in its
    /// own window. A no is a no until Modal is opened again (or the player turns it on in Settings), so it can't be nagged
    /// into a yes. A yes counts from now on, without starting the module again.
    /// </summary>
    private async Task<object?> RequestAsync(ModuleViewModel vm, string permission, string reason)
    {
        if (!vm.Manifest.Everything.Contains(permission))
            throw new ModuleException($"\"{ModuleViewModel.Clip(permission, 40)}\" isn't in its module.json, under \"permissions\" or \"optional\".");
        if (vm.Has(permission)) return true;
        var key = vm.Id + " " + permission;
        if (_refusedRequests.Contains(key)) return false;
        var asked = ModulePermissionViewModel.For(vm.Manifest, everything: true).First(p => p.Key == permission);
        if (!asked.IsAvailable) return false;
        var why = ModuleViewModel.Clip(reason.Length > 0 ? reason : vm.Manifest.Reasons.GetValueOrDefault(permission) ?? "", ModuleManifest.MaxReasonLength);
        var details = new List<ModuleConsentDetail> { new("Permission", asked.Label) };
        if (why.Length > 0) details.Add(new("Its reason", $"“{why}”"));
        var leak = ModulePermissionViewModel.DataFlow(vm.Manifest, GrantsOf(vm).Append(permission).ToList());
        var allowed = await ConsentAsync(vm, new ModuleConsentViewModel(vm, new(LucideIconKind.ShieldCheck, BlockArt.Logo), $"Allow {vm.Name} to do more?", asked.Detail, details, "Allow",
            isDanger: asked.IsDanger, warning: asked.IsDanger ? RedWarning : leak ?? (asked.IsWarning ? "Only allow this if you trust who made it." : null)));
        if (!allowed)
        {
            _refusedRequests.Add(key);
            vm.AddLog("You said no to: " + asked.Label);
            return false;
        }
        var granted = Settings.ModuleGrants.TryGetValue(vm.Id, out var saved) ? saved.ToList() : GrantsOf(vm).ToList();
        if (!granted.Contains(permission)) granted.Add(permission);
        Settings.ModuleGrants[vm.Id] = granted;
        _services.Settings.Save();
        // The window named its sites
        if (permission == "network") AgreeNetwork(vm);
        vm.AddLog("Allowed: " + permission);
        vm.GrantNow(permission);
        ModsMayHaveChanged(); // (it may listen from now on)
        SurfacesChanged();
        return true;
    }

    // ------------------------------------------------------------ which instances

    /// <summary>The instances the player lets it see (null: all of them).</summary>
    internal IReadOnlyCollection<string>? ScopeOf(string id) => Settings.ModuleInstances.GetValueOrDefault(id);

    /// <summary>Chosen in Settings › Modules: saved, and the module starts again seeing only those.</summary>
    internal void SetScope(ModuleViewModel vm, IReadOnlyCollection<string>? instances)
    {
        if (instances is null) Settings.ModuleInstances.Remove(vm.Id);
        else Settings.ModuleInstances[vm.Id] = instances.ToList();
        _services.Settings.Save();
        vm.AddLog(instances is null ? "It can see every instance" : $"It can see {instances.Count} of your instances");
        if (vm.IsRunning) Start(vm);
        SurfacesChanged();
    }

    internal IReadOnlyList<InstanceViewModel> AllInstances => _services.InstanceStore.All;

    // ------------------------------------------------------------ Modal's pages, tasks, badges

    /// <summary>One of Modal's pages, opened because the player clicked for it.</summary>
    private void OpenPage(ModuleViewModel vm, JsonElement where)
    {
        if (_services.Navigator is not MainWindowViewModel main) return;
        if (Prop(where, "instance") is { } instance)
        {
            var own = Prop(where, "tab") == "self";
            var tab = Prop(where, "tab") is { } t && Enum.TryParse<InstanceTab>(t, ignoreCase: true, out var parsed) ? parsed : InstanceTab.Content;
            main.OpenInstance(Instance(vm, instance), tab);
            if (own) (main.CurrentPage as ViewModels.Pages.InstanceDetailViewModel)?.SelectModule(vm);
            return;
        }
        if (Prop(where, "server") is { } server)
        {
            main.OpenServer(Server(server));
            return;
        }
        if (Prop(where, "search") is { } search)
        {
            main.SearchDiscover(ModuleViewModel.Clip(search, 100), null, TypeFrom(Prop(where, "type")));
            return;
        }
        switch (Prop(where, "page"))
        {
            case "home": main.OpenHome(); break;
            case "instances": main.OpenLibrary(); break;
            case "discover": main.OpenDiscover(); break;
            case "skins": main.OpenSkins(); break;
            case "screenshots": main.OpenPage(main.Screenshots); break;
            case "servers": main.OpenServers(); break;
            case "settings": main.OpenSettings("Modules"); break;
            case "self" when main.NavItems.FirstOrDefault(n => n.Key == "module:" + vm.Id) is { } own: main.OpenPage(own.Page); break;
            default: throw new ModuleException("Which page? home, instances, discover, skins, screenshots, servers, settings or self; or { instance }, { server }, { search }.");
        }
    }

    /// <summary>Something it's doing that takes a while: a line in the sidebar with its name and a bar.</summary>
    private void SetTask(ModuleViewModel vm, int id, JsonElement o)
    {
        var title = ModuleViewModel.Clip(Prop(o, "title") ?? "", 40);
        if (title.Length == 0) title = vm.Name;
        double? progress = o.ValueKind == JsonValueKind.Object && o.TryGetProperty("progress", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetDouble(out var d) && double.IsFinite(d) ? Math.Clamp(d, 0, 1) : null;
        var line = new ModuleSidebarLine(vm.Id, vm.Name, title, ModuleViewModel.Clip(Prop(o, "text") ?? "", 60), ModuleViewModel.IconFor(Prop(o, "icon") ?? vm.IconName), progress, id);
        if (SidebarLines.FirstOrDefault(l => l.ModuleId == vm.Id && l.Task == id) is { } existing)
        {
            if (existing != line) SidebarLines[SidebarLines.IndexOf(existing)] = line;
        }
        else if (SidebarLines.Count(l => l.ModuleId == vm.Id && l.Task is not null) < 2 && SidebarLines.Count < 6) SidebarLines.Add(line);
    }

    private void EndTask(ModuleViewModel vm, int id, bool ok, string text)
    {
        if (SidebarLines.FirstOrDefault(l => l.ModuleId == vm.Id && l.Task == id) is not { } line) return;
        SidebarLines.Remove(line);
        if (string.IsNullOrWhiteSpace(text)) return;
        Limit($"tasks:{vm.Id}", 6, TimeSpan.FromMinutes(1), "That's more than 6 finished tasks in a minute.");
        Toasts.Show(ok ? ToastKind.Success : ToastKind.Warning, line.Title, ModuleViewModel.Clip(text, 200) + $"\n— {vm.Name}");
    }

    /// <summary>How many things its page has waiting, beside its name in the sidebar (page key → count).</summary>
    public Dictionary<string, int> SidebarBadges { get; } = new();

    private void SetBadge(ModuleViewModel vm, int count)
    {
        var key = "module:" + vm.Id;
        if (count <= 0) SidebarBadges.Remove(key);
        else SidebarBadges[key] = Math.Min(count, 999);
        SidebarLabelsChanged?.Invoke();
    }

    /// <summary>The icons modules changed their page's to while they run (page key → one of Modal's, or one of their files).</summary>
    public Dictionary<string, string> SidebarIcons { get; } = new();

    /// <summary>A module wants its page's icon to play its click animation (page key).</summary>
    public event Action<string>? SidebarIconPlayed;

    private void SetSidebarIcon(ModuleViewModel vm, string? icon)
    {
        Limit($"icon:{vm.Id}", 30, TimeSpan.FromMinutes(1), "That's more than 30 changes to its icon in a minute.");
        var key = "module:" + vm.Id;
        if (icon is null) SidebarIcons.Remove(key);
        else
        {
            if (ModuleIcon.IsFile(icon)) vm.DrawingFor(icon); // (says what's wrong with it, if anything is)
            else if (ModuleViewModel.IconFor(icon) == UI.Icons.LucideIconKind.Package && !icon.Equals("package", StringComparison.OrdinalIgnoreCase))
                throw new ModuleException($"Modal has no icon called \"{ModuleViewModel.Clip(icon, 30)}\".");
            SidebarIcons[key] = icon;
        }
        SidebarLabelsChanged?.Invoke();
    }

    private void PlaySidebarIcon(ModuleViewModel vm)
    {
        // Something moving at the edge of the eye pulls it there: for news, not for decoration
        Limit($"play:{vm.Id}", 6, TimeSpan.FromMinutes(1), "Its icon already played 6 times in a minute.");
        SidebarIconPlayed?.Invoke("module:" + vm.Id);
    }

    // ------------------------------------------------------------ "menus": right-click rows and keys

    private readonly Dictionary<(ModuleViewModel Module, string Place), IReadOnlyList<ModuleMenuRow>> _menus = new();
    private readonly Dictionary<ModuleViewModel, IReadOnlyList<ModuleShortcut>> _shortcuts = new();

    private void SetMenu(ModuleViewModel vm, string place, string json)
    {
        if (place is not ("instance" or "screenshot")) throw new ModuleException("Which menu? \"instance\" or \"screenshot\".");
        using var doc = JsonDocument.Parse(json);
        _menus[(vm, place)] = doc.RootElement.ValueKind != JsonValueKind.Array ? Array.Empty<ModuleMenuRow>() : doc.RootElement.EnumerateArray().Take(4)
            .Select(e => new ModuleMenuRow(vm, "menus:" + place, ModuleViewModel.Clip(Prop(e, "title") ?? "", 40), ModuleViewModel.IconFor(Prop(e, "icon") ?? vm.IconName), FunctionOf(e)))
            .Where(r => r.Title.Length > 0 && r.Function is not null).ToList();
    }

    private static int? FunctionOf(JsonElement e) =>
        e.TryGetProperty("onPress", out var f) && f.ValueKind == JsonValueKind.Object && f.TryGetProperty("__fn", out var id) && id.TryGetInt32(out var n) ? n : null;

    /// <summary>What modules add to a right-click menu, for this instance (each module's rows together).</summary>
    public IReadOnlyList<(ModuleViewModel Module, IReadOnlyList<ModuleMenuRow> Rows)> MenuRows(string place, string instanceId) =>
        _menus.Where(m => m.Key.Place == place && m.Key.Module.IsRunning && m.Key.Module.Has("menus") && m.Key.Module.Sees(instanceId) && m.Value.Count > 0)
            .Select(m => (m.Key.Module, m.Value)).OrderBy(m => m.Module.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    private void SetShortcuts(ModuleViewModel vm, string json)
    {
        using var doc = JsonDocument.Parse(json);
        var list = new List<ModuleShortcut>();
        if (doc.RootElement.ValueKind == JsonValueKind.Array)
            foreach (var e in doc.RootElement.EnumerateArray().Take(8))
            {
                if (FunctionOf(e) is not { } fn) continue;
                var keys = ModuleShortcut.Parse(Prop(e, "keys") ?? "")
                    ?? throw new ModuleException("Keys are Ctrl+Shift and a letter, a number or F1 to F12 (not Z, which undoes): \"Ctrl+Shift+B\".");
                if (_shortcuts.Where(s => s.Key != vm && s.Key.IsRunning).SelectMany(s => s.Value).Any(s => s.Key == keys))
                    throw new ModuleException($"Another module already uses Ctrl+Shift+{ModuleShortcut.NameOf(keys)}.");
                list.Add(new ModuleShortcut(keys, ModuleViewModel.Clip(Prop(e, "title") ?? "", 60), fn));
            }
        _shortcuts[vm] = list;
        vm.ShowShortcuts(list);
    }

    /// <summary>Ctrl+Shift and a key, pressed in Modal's window: true when it was a module's.</summary>
    public bool TryShortcut(Avalonia.Input.Key key)
    {
        foreach (var (vm, list) in _shortcuts)
        {
            if (!vm.IsRunning || !vm.Has("menus") || list.FirstOrDefault(s => s.Key == key) is not { } shortcut) continue;
            vm.Press("shortcuts", shortcut.Function, clicked: true);
            return true;
        }
        return false;
    }

    // ------------------------------------------------------------ mods

    private static object ModRow(string file, string title, string? version, bool enabled, long size, ModRecord? record) => new
    {
        file, title, version, enabled, size,
        project = record?.ProjectId,
        source = record?.Source.ToString().ToLowerInvariant(),
        icon = record?.IconUrl,
    };

    private static ContentType KindOf(string type) => TypeFrom(type.Length == 0 ? null : type) is var t and (ContentType.Mod or ContentType.ResourcePack or ContentType.Shader)
        ? t : throw new ModuleException("Which kind? mod, resourcepack or shader.");

    private static Task<object?> ModsAsync(InstanceViewModel instance, string type)
    {
        var kind = KindOf(type);
        return Task.Run<object?>(() => kind == ContentType.Mod
            ? InstalledModsService.List(instance.Model).Take(2000).Select(m => ModRow(m.FileName, m.DisplayName, m.Version, m.Enabled, m.Size, m.Record)).ToList()
            : InstanceContentService.List(instance.Model, kind).Take(2000).Select(c => ModRow(Path.GetFileName(c.Path), c.Name, c.Record?.VersionName, true, c.Size, c.Record)).ToList());
    }

    private async Task<object?> SetModEnabledAsync(ModuleViewModel vm, InstanceViewModel instance, string file, bool on, string type)
    {
        if (KindOf(type) != ContentType.Mod) throw new ModuleException("Only mods can be turned off: resource packs and shaders are picked in the game.");
        RequireIdle(instance);
        Limit($"modswitch:{vm.Id}", 200, TimeSpan.FromMinutes(1), "That's more than 200 mods turned on or off in a minute.");
        var mod = await Task.Run(() => InstalledModsService.List(instance.Model).FirstOrDefault(m => m.FileName == file && m.Enabled != on)
            ?? InstalledModsService.List(instance.Model).FirstOrDefault(m => m.FileName == file)) ?? throw new ModuleException($"{instance.Name} has no mod {ModuleViewModel.Clip(file, 60)}.");
        if (mod.Enabled == on) return new { changed = false };
        await Task.Run(() => InstalledModsService.SetEnabled(mod, on));
        Changed(instance);
        vm.AddLog($"Turned {(on ? "on" : "off")} {mod.DisplayName} in {instance.Name}");
        return new { changed = true };
    }

    private void Changed(InstanceViewModel instance)
    {
        instance.Refresh();
        _services.InstanceStore.NotifyChanged();
    }

    private async Task<object?> RemoveModAsync(ModuleViewModel vm, InstanceViewModel instance, string file, string type)
    {
        var kind = KindOf(type);
        RequireIdle(instance);
        var mod = kind == ContentType.Mod ? await Task.Run(() => InstalledModsService.List(instance.Model).FirstOrDefault(m => m.FileName == file)) : null;
        var pack = kind == ContentType.Mod ? null : await Task.Run(() => InstanceContentService.List(instance.Model, kind).FirstOrDefault(c => Path.GetFileName(c.Path) == file));
        var title = mod?.DisplayName ?? pack?.Name ?? throw new ModuleException($"{instance.Name} has no {ModuleViewModel.Clip(file, 60)}.");
        var allowed = await ConsentAsync(vm, new ModuleConsentViewModel(vm, new(LucideIconKind.Trash2, BlockArt.For(instance)), $"Remove {title} from {instance.Name}?", "It's deleted from the instance. You can install it again from Discover.",
            new[] { new ModuleConsentDetail("File", file), new ModuleConsentDetail("From", instance.Name) }, "Remove"));
        if (!allowed) return new { removed = false };
        RequireIdle(instance);
        await Task.Run(() =>
        {
            if (mod is not null) InstalledModsService.Delete(instance.Model, mod);
            else InstanceContentService.Delete(instance.Model, pack!);
        });
        Changed(instance);
        vm.AddLog($"Removed {title} from {instance.Name}");
        return new { removed = true };
    }

    private static Task<object?> SizeAsync(InstanceViewModel instance)
    {
        var folder = instance.Model.Directory;
        return Task.Run<object?>(() => FolderSize(folder));
    }

    // ------------------------------------------------------------ copying, exporting, filing

    private async Task<object?> DuplicateAsync(ModuleViewModel vm, InstanceViewModel instance, string name)
    {
        RequireIdle(instance);
        name = ModuleViewModel.Clip(name, 200);
        if (name.Length == 0) name = instance.Name + " (copy)";
        if (name.Length > 60) throw new ModuleException("An instance's name is 1 to 60 characters.");
        Limit($"copy:{vm.Id}", 3, TimeSpan.FromMinutes(5), "That's more than 3 copies in 5 minutes.");
        var size = await Task.Run(() => FolderSize(instance.Model.Directory));
        if (FreeBytes() < size + 1024L * 1024 * 1024) throw new ModuleException($"There isn't room for a copy ({Size(size)}) on this PC.");
        var copy = _services.InstanceStore.Add(await Task.Run(() => _services.Instances.Duplicate(instance.Model, name)));
        Include(vm, copy);
        vm.AddLog($"Copied {instance.Name} as {name}");
        Toasts.Info($"{vm.Name} copied {instance.Name}", $"The copy is called {name}.");
        return new { id = copy.Id };
    }

    /// <summary>An instance it made is one it can see, when the player chose which ones it does.</summary>
    private void Include(ModuleViewModel vm, InstanceViewModel made)
    {
        if (Settings.ModuleInstances.TryGetValue(vm.Id, out var chosen) && !chosen.Contains(made.Id)) Settings.ModuleInstances[vm.Id] = chosen.Append(made.Id).ToList();
        _services.Settings.Save();
    }

    private async Task<object?> ExportPackAsync(ModuleViewModel vm, InstanceViewModel instance)
    {
        vm.AddLog($"Exporting {instance.Name}, where you choose");
        await instance.ExportCommand.ExecuteAsync(null);
        return null;
    }

    private void SetCategory(ModuleViewModel vm, InstanceViewModel instance, string name)
    {
        name = ModuleViewModel.Clip(name, 40);
        LimitLook(vm, instance);
        var to = name.Length == 0 ? null : _services.Categories.All.FirstOrDefault(c => c.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase));
        if (name.Length > 0 && to is null)
        {
            if (_services.Categories.All.Count >= 50) throw new ModuleException("There are 50 categories already.");
            to = _services.Categories.Create(name);
        }
        _services.Categories.Move(instance, to);
        _services.InstanceStore.NotifyChanged();
        vm.AddLog(to is null ? $"Took {instance.Name} out of its category" : $"Moved {instance.Name} to {to.Name}");
    }

    // ------------------------------------------------------------ snapshots

    private string SnapshotsOf(InstanceViewModel instance) => _services.ModChanges.SnapshotsOf(instance);

    private static object SnapshotRow(InstanceSnapshot s) => new { name = s.Name, created = s.Created.ToString("o"), size = s.Size, note = s.Note, modsOnly = s.ModsOnly };

    private async Task<object?> SnapshotAsync(ModuleViewModel vm, InstanceViewModel instance, string note)
    {
        RequireIdle(instance);
        Limit($"snapshot:{vm.Id}", 5, TimeSpan.FromMinutes(10), "That's more than 5 snapshots in 10 minutes.");
        var folder = SnapshotsOf(instance);
        var text = ModuleViewModel.Clip(note, 80);
        var made = await Task.Run(() =>
        {
            if (InstanceSnapshots.List(folder).Count >= InstanceSnapshots.MaxKept) throw new ModuleException($"{instance.Name} has {InstanceSnapshots.MaxKept} snapshots already: delete one first.");
            var size = InstanceSnapshots.SizeOf(instance.Model);
            if (FreeBytes() < size + 512L * 1024 * 1024) throw new ModuleException($"There isn't room for a snapshot ({Size(size)}) on this PC.");
            return InstanceSnapshots.Create(instance.Model, folder, text.Length > 0 ? text : null);
        });
        vm.AddLog($"Took a snapshot of {instance.Name} ({Size(made.Size)})");
        return SnapshotRow(made);
    }

    private Task<object?> SnapshotsAsync(InstanceViewModel instance)
    {
        var folder = SnapshotsOf(instance);
        return Task.Run<object?>(() => InstanceSnapshots.List(folder).Select(SnapshotRow).ToList());
    }

    private async Task<object?> RestoreSnapshotAsync(ModuleViewModel vm, InstanceViewModel instance, string name)
    {
        RequireIdle(instance);
        var folder = SnapshotsOf(instance);
        var path = InstanceSnapshots.Find(folder, name) ?? throw new ModuleException($"{instance.Name} has no snapshot {ModuleViewModel.Clip(name, 40)}.");
        var modsOnly = await Task.Run(() => InstanceSnapshots.IsModsOnly(path));
        var allowed = await ConsentAsync(vm, new ModuleConsentViewModel(vm, new(LucideIconKind.RotateCcw, BlockArt.For(instance)), modsOnly ? $"Put {instance.Name}'s mods back?" : $"Put {instance.Name} back as it was?",
            modsOnly ? "Its mods go back to the ones it had then. Everything else stays as it is. The mods it has now are kept first, so this can be undone."
                : "Its mods, configs and settings go back to this snapshot. Worlds and screenshots stay as they are. The setup as it is now is kept as a snapshot first, so this can be undone.",
            new[]
            {
                new ModuleConsentDetail("Instance", instance.Name),
                new ModuleConsentDetail("From", File.GetLastWriteTime(path).ToString("f")),
                new ModuleConsentDetail("Size", Size(new FileInfo(path).Length)),
            }, "Put it back"));
        if (!allowed) return new { restored = false };
        RequireIdle(instance);
        await Task.Run(() =>
        {
            InstanceSnapshots.Create(instance.Model, folder, "Before going back", before: true, modsOnly: modsOnly);
            // Only as many as fit: the oldest go, never the one being put back
            foreach (var old in InstanceSnapshots.List(folder).Skip(InstanceSnapshots.MaxKept).Where(s => s.Name != name)) File.Delete(Path.Combine(folder, old.Name));
            InstanceSnapshots.Restore(instance.Model, path);
        });
        _services.Instances.Save(instance.Model);
        Changed(instance);
        vm.AddLog($"Put {instance.Name} back to {name}");
        Toasts.Success(modsOnly ? $"{instance.Name} has its earlier mods back" : $"{vm.Name} put {instance.Name} back", modsOnly ? "The ones it had until now are kept too." : "The setup as it was is kept as a snapshot too.");
        return new { restored = true };
    }

    private void DeleteSnapshot(ModuleViewModel vm, InstanceViewModel instance, string name)
    {
        var path = InstanceSnapshots.Find(SnapshotsOf(instance), name) ?? throw new ModuleException($"{instance.Name} has no snapshot {ModuleViewModel.Clip(name, 40)}.");
        Limit($"unsnapshot:{vm.Id}", 10, TimeSpan.FromMinutes(1), "That's more than 10 snapshots deleted in a minute.");
        File.Delete(path);
        vm.AddLog($"Deleted the snapshot {name} of {instance.Name}");
    }

    // ------------------------------------------------------------ into a world or server

    /// <summary>Starts a game straight into one of its worlds, or a server: one in its own list; any other, Modal asks.</summary>
    private async Task<object?> LaunchIntoAsync(ModuleViewModel vm, InstanceViewModel instance, string world, string server)
    {
        if (world.Length > 0 && server.Length > 0) throw new ModuleException("A world or a server, not both.");
        RequireIdle(instance);
        if (world.Length > 0) WorldFolder(instance, world);
        else
        {
            if (!IsServerAddress(server)) throw new ModuleException($"\"{ModuleViewModel.Clip(server, 60)}\" isn't a server's address.");
            var known = await Task.Run(() => ServerDirectory.List(instance.Model).Any(s => s.Address.Equals(server, StringComparison.OrdinalIgnoreCase)));
            if (!known && !await ConsentAsync(vm, new ModuleConsentViewModel(vm, new(LucideIconKind.Play, BlockArt.For(server)), $"Join {server}?", "This server isn't in the instance's own list. It will see your player name and IP address.",
                    new[] { new ModuleConsentDetail("Server", server), new ModuleConsentDetail("With", instance.Name) }, "Join")))
                return new { started = false };
        }
        Limit($"into:{vm.Id}", 1, TimeSpan.FromSeconds(30), "It can start a game at most once in 30 seconds.");
        RequireIdle(instance);
        vm.AddLog($"Started {instance.Name}, into {(world.Length > 0 ? world : server)}");
        Toasts.Info($"{vm.Name} is starting {instance.Name}", world.Length > 0 ? world : server);
        _ = _services.Sessions.LaunchAsync(instance, server.Length > 0 ? server : null, world.Length > 0 ? world : null);
        return new { started = true };
    }

    /// <summary>A name or number with a port if it likes: what goes on the game's command line and into its list.</summary>
    private static bool IsServerAddress(string address) =>
        address.Length is > 0 and <= 255 && address.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or ':' or '[' or ']') && address[0] != '-';

    // ------------------------------------------------------------ worlds and screenshots

    private async Task<object?> CopyWorldAsync(ModuleViewModel vm, InstanceViewModel instance, string world, InstanceViewModel target)
    {
        RequireIdle(instance);
        RequireIdle(target);
        var from = WorldFolder(instance, world);
        Limit($"worldcopy:{vm.Id}", 5, TimeSpan.FromMinutes(5), "That's more than 5 worlds copied in 5 minutes.");
        var made = await Task.Run(() =>
        {
            var size = FolderSize(from);
            if (FreeBytes() < size + 512L * 1024 * 1024) throw new ModuleException($"There isn't room for a copy ({Size(size)}) on this PC.");
            Directory.CreateDirectory(target.Model.SavesDirectory);
            var name = world;
            for (var i = 2; Directory.Exists(Path.Combine(target.Model.SavesDirectory, name)); i++) name = $"{world} ({i})";
            var to = Path.Combine(target.Model.SavesDirectory, name);
            var temp = to + ".modal-copy";
            try
            {
                foreach (var file in SafeFiles.FilesIn(from, recursive: true))
                {
                    if (Path.GetFileName(file) == "session.lock") continue;
                    var path = Path.Combine(temp, Path.GetRelativePath(from, file));
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.Copy(file, path);
                }
                Directory.Move(temp, to); // listed only once it's whole
            }
            catch
            {
                try { Directory.Delete(temp, recursive: true); } catch (IOException) { }
                throw;
            }
            return name;
        });
        Changed(target);
        vm.AddLog($"Copied {world} from {instance.Name} to {target.Name}");
        Toasts.Info($"{vm.Name} copied {world}", $"It's in {target.Name} now too.");
        return new { folder = made };
    }

    private async Task<object?> DeleteWorldAsync(ModuleViewModel vm, InstanceViewModel instance, string world)
    {
        RequireIdle(instance);
        var path = WorldFolder(instance, world);
        var size = await Task.Run(() => FolderSize(path));
        var allowed = await ConsentAsync(vm, new ModuleConsentViewModel(vm, new(LucideIconKind.Trash2, BlockArt.World(), AskAct.Drop), $"Delete {world}?", "The world is deleted from the instance. A backup of it is made first, so it can be put back.",
            new[] { new ModuleConsentDetail("World", world), new ModuleConsentDetail("Instance", instance.Name), new ModuleConsentDetail("Size", Size(size)) }, "Delete world", isDanger: true));
        if (!allowed) return new { deleted = false };
        RequireIdle(instance);
        var backup = await Task.Run(() =>
        {
            var made = MakeBackup(path, BackupsOf(instance, world), "deleted");
            Directory.Delete(path, recursive: true);
            return made.Name;
        });
        Changed(instance);
        vm.AddLog($"Deleted {world} from {instance.Name}, keeping a backup");
        return new { deleted = true, backup };
    }

    private async Task<object?> DeleteScreenshotsAsync(ModuleViewModel vm, InstanceViewModel instance, JsonElement names)
    {
        var paths = names.ValueKind != JsonValueKind.Array ? new List<string>()
            : names.EnumerateArray().Take(200).Where(n => n.ValueKind == JsonValueKind.String).Select(n => ScreenshotPath(instance, n.GetString()!)).Distinct().ToList();
        if (paths.Count == 0) throw new ModuleException("Which screenshots?");
        var allowed = await ConsentAsync(vm, new ModuleConsentViewModel(vm, new(LucideIconKind.Trash2, BlockArt.FromUrl(paths[0], AskPicture.Screenshot, 480), OperatingSystem.IsWindows() ? AskAct.Drop : AskAct.Break), paths.Count == 1 ? "Delete this screenshot?" : $"Delete {paths.Count} screenshots?",
            OperatingSystem.IsWindows() ? "They go to the Recycle Bin, so they can still be put back." : OperatingSystem.IsMacOS() ? "They go to the Trash, so they can still be put back." : "This can't be undone.",
            new[] { new ModuleConsentDetail("From", instance.Name), new ModuleConsentDetail("Files", string.Join(", ", paths.Take(4).Select(Path.GetFileName)) + (paths.Count > 4 ? $" and {paths.Count - 4} more" : "")) },
            "Delete", isDanger: true));
        if (!allowed) return new { deleted = 0 };
        var gone = await Task.Run(() =>
        {
            var count = 0;
            foreach (var path in paths.Where(File.Exists))
            {
                ScreenshotLibrary.Delete(new Screenshot(path, default, 0, instance.Model));
                count++;
            }
            return count;
        });
        _services.InstanceStore.NotifyChanged();
        vm.AddLog($"Deleted {gone} screenshots of {instance.Name}");
        return new { deleted = gone };
    }

    /// <summary>A screenshot's file for reading: the picture itself, never what a link points at.</summary>
    private static string PlainScreenshot(InstanceViewModel instance, string name)
    {
        var path = ScreenshotPath(instance, name);
        return SafeFiles.IsLink(path) ? throw new ModuleException("That isn't a screenshot file.") : path;
    }

    private async Task<object?> SaveScreenshotAsync(ModuleViewModel vm, InstanceViewModel instance, string name)
    {
        var path = PlainScreenshot(instance, name);
        if (_services.MainWindow?.StorageProvider is not { } storage) return new { saved = false };
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Save screenshot", SuggestedFileName = name, ShowOverwritePrompt = true });
        if (file?.TryGetLocalPath() is not { } target) return new { saved = false };
        if (!SafePaths.SameFile(target, path)) await Task.Run(() => File.Copy(path, target, overwrite: true));
        vm.AddLog($"Saved {name}, where you chose");
        return new { saved = true };
    }

    private async Task<object?> CopyScreenshotAsync(ModuleViewModel vm, InstanceViewModel instance, string name)
    {
        var path = PlainScreenshot(instance, name);
        var copied = await ViewModels.Pages.ScreenshotItemViewModel.CopyPictureAsync(_services, path);
        if (copied) vm.AddLog($"Copied {name}");
        return new { copied };
    }

    private async Task<object?> PasteAsync(ModuleViewModel vm)
    {
        if (_services.MainWindow?.Clipboard is not { } clipboard) return null;
        var text = await Avalonia.Input.Platform.ClipboardExtensions.TryGetTextAsync(clipboard);
        vm.AddLog($"Read {text?.Length ?? 0} characters you copied");
        return text is null ? null : text.Length > 100_000 ? text[..100_000] : text;
    }

    // ------------------------------------------------------------ your look

    private SkinEntry Skin(string id) => _services.Skins.Entries.FirstOrDefault(s => s.Id == id) ?? throw new ModuleException("There's no skin like that in your library.");

    private async Task<object?> AddSkinAsync(ModuleViewModel vm, JsonElement o)
    {
        var name = ModuleViewModel.Clip(Prop(o, "name") ?? "", 40);
        if (name.Length == 0) throw new ModuleException("A skin needs a name.");
        var model = Prop(o, "model") is "slim" ? SkinModel.Slim : SkinModel.Classic;
        byte[] png;
        if (Prop(o, "asset") is { } asset) png = vm.Source.File(asset) ?? throw new ModuleException($"It has no file {ModuleViewModel.Clip(asset, 60)}.");
        else
        {
            var data = Prop(o, "png") ?? throw new ModuleException("Which picture? { asset: \"skins/one.png\" } or { png: base64 }");
            if (data.Length > 200_000) throw new ModuleException("That's far bigger than a skin.");
            try { png = Convert.FromBase64String(data); }
            catch (FormatException) { throw new ModuleException("That isn't base64."); }
        }
        if (SkinLibrary.Validate(png) is { } wrong) throw new ModuleException(wrong);
        Limit($"skins:{vm.Id}", 10, TimeSpan.FromMinutes(1), "That's more than 10 skins in a minute.");
        var entry = _services.Skins.Add(png, name, model);
        vm.AddLog($"Added the skin {name}");
        Toasts.Info($"{vm.Name} added a skin", name);
        await Task.CompletedTask;
        return new { id = entry.Id };
    }

    private async Task<object?> WearSkinAsync(ModuleViewModel vm, string id)
    {
        var entry = Skin(id);
        if (_services.Accounts.Active is not { } account) throw new ModuleException("Nobody is signed in.");
        var allowed = await ConsentAsync(vm, new ModuleConsentViewModel(vm, new(LucideIconKind.Shirt, BlockArt.Head(_services.Skins.PathOf(entry), entry.Name)), $"Wear {entry.Name}?", "It becomes your Minecraft account's skin: everyone sees it, on every server.",
            new[] { new ModuleConsentDetail("Skin", entry.Name), new ModuleConsentDetail("Account", account.Username) }, "Wear it"));
        if (!allowed || !await _services.Wear.ConfirmManualChangeAsync(WearTarget.Skin, account, to: BlockArt.Head(_services.Skins.PathOf(entry), entry.Name))) return new { worn = false };
        var png = await File.ReadAllBytesAsync(_services.Skins.PathOf(entry));
        try
        {
            await _services.SkinService.UploadSkinAsync(account, png, entry.Model, CancellationToken.None);
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or ModuleException))
        {
            throw new ModuleException("Minecraft didn't take the skin: " + ex.Message);
        }
        vm.AddLog($"Put on {entry.Name}");
        Toasts.Success($"You're now wearing {entry.Name}", "It shows in game the next time you join a world.");
        return new { worn = true };
    }

    private async Task<object?> RemoveSkinAsync(ModuleViewModel vm, string id)
    {
        var entry = Skin(id);
        var allowed = await ConsentAsync(vm, new ModuleConsentViewModel(vm, new(LucideIconKind.Trash2, BlockArt.Head(_services.Skins.PathOf(entry), entry.Name), AskAct.Break), $"Delete the skin {entry.Name}?", "It's taken out of your library. This can't be undone.",
            new[] { new ModuleConsentDetail("Skin", entry.Name) }, "Delete skin", isDanger: true));
        if (!allowed) return new { removed = false };
        _services.Skins.Delete(entry);
        vm.AddLog($"Deleted the skin {entry.Name}");
        return new { removed = true };
    }

    private object ThemeList()
    {
        var current = _services.Themes.Find(Settings.CustomThemeId)?.Id ?? Settings.Theme.ToString().ToLowerInvariant();
        return Enum.GetNames<ThemePreference>().Select(n => new { id = n.ToLowerInvariant(), name = n, custom = false, active = current == n.ToLowerInvariant() })
            .Concat(_services.Themes.Themes.Select(t => new { id = t.Id, name = t.Name, custom = true, active = current == t.Id })).ToList();
    }

    /// <summary>A theme of the player's own from now on: only colours, and only ones that can be read.</summary>
    private object AddTheme(ModuleViewModel vm, JsonElement o)
    {
        var name = ModuleViewModel.Clip(Prop(o, "name") ?? "", 40);
        if (name.Length == 0) throw new ModuleException("A theme needs a name.");
        var light = o.TryGetProperty("light", out var l) && l.ValueKind == JsonValueKind.True;
        CustomTheme theme;
        if (Prop(o, "seed") is { } seed)
        {
            if (!CustomTheme.IsHexColor(seed)) throw new ModuleException("\"seed\" is a colour like \"#5CC8FF\".");
            theme = ThemePalette.FromSeed(ThemePalette.Parse(seed), light, name).Copy(name);
        }
        else
        {
            theme = (light ? ThemePresets.ModalLight : ThemePresets.ModalDark).Copy(name);
            theme.IsLight = light;
            string Pick(string key, string start) => Prop(o, key) is not { } hex ? start
                : CustomTheme.IsHexColor(hex) ? CustomTheme.NormalizeHex(hex)! : throw new ModuleException($"\"{key}\" is a colour like \"#5CC8FF\".");
            theme.Accent = Pick("accent", theme.Accent);
            theme.Background = Pick("background", theme.Background);
            theme.Sidebar = Pick("sidebar", theme.Sidebar);
            theme.Surface = Pick("surface", theme.Surface);
            theme.Border = Pick("border", theme.Border);
            theme.Text = Pick("text", theme.Text);
            theme.SecondaryText = Pick("secondaryText", theme.SecondaryText);
        }
        var text = ThemePalette.Parse(theme.Text);
        if (new[] { theme.Background, theme.Surface, theme.Sidebar }.Any(c => ThemePalette.Contrast(text, ThemePalette.Parse(c)) < 4.5))
            throw new ModuleException("Text in that theme couldn't be read: its colours are too close to the ones behind it.");
        // Red is how Modal says something can't be undone: it has to stand out from what it's on
        var danger = ThemePalette.Danger(theme.IsLight);
        if (new[] { theme.Background, theme.Surface }.Any(c => ThemePalette.Contrast(danger, ThemePalette.Parse(c)) < 3))
            throw new ModuleException("Modal's red warnings couldn't be seen in that theme: its colours are too close to red.");
        Limit($"themes:{vm.Id}", 10, TimeSpan.FromMinutes(1), "That's more than 10 themes in a minute.");
        if (_services.Themes.Themes.Count >= 100) throw new ModuleException("There are 100 themes already.");
        theme.Name = _services.Themes.UniqueName(name);
        _services.Themes.Save(theme);
        vm.AddLog($"Added the theme {theme.Name}");
        return new { id = theme.Id, name = theme.Name };
    }

    private void ApplyTheme(ModuleViewModel vm, string id)
    {
        if (_services.Dialogs.Current is not (null or ViewModels.Pages.SettingsViewModel or ModulePopupViewModel))
            throw new ModuleException("Modal is asking something. It can change the theme after that.");
        Limit($"theme:{vm.Id}", 6, TimeSpan.FromMinutes(1), "It can change the theme 6 times a minute.");
        var (before, beforeCustom) = (Settings.Theme, Settings.CustomThemeId);
        if (_services.Themes.Find(id) is { } custom)
        {
            if (Settings.CustomThemeId == id) return;
            Settings.CustomThemeId = id;
            ThemeService.ApplyCustom(custom);
        }
        else if (Enum.TryParse<ThemePreference>(id, ignoreCase: true, out var builtIn) && Enum.IsDefined(builtIn))
        {
            if (Settings.CustomThemeId is null && Settings.Theme == builtIn) return;
            Settings.CustomThemeId = null;
            Settings.Theme = builtIn;
            ThemeService.Apply(builtIn);
        }
        else throw new ModuleException("There's no theme like that.");
        _services.Settings.Save();
        vm.AddLog("Changed the theme");
        Toasts.Show(ToastKind.Info, $"{vm.Name} changed Modal's theme", null, "Undo", () =>
        {
            (Settings.Theme, Settings.CustomThemeId) = (before, beforeCustom);
            _services.Settings.Save();
            ThemeService.ApplySaved(Settings, _services.Themes);
        });
    }

    private void SetDiscord(ModuleViewModel vm, string details, string state)
    {
        Limit($"discord:{vm.Id}", 6, TimeSpan.FromMinutes(1), "It can change your Discord status 6 times a minute.");
        details = ModuleViewModel.Clip(details, 120);
        state = ModuleViewModel.Clip(state, 120);
        _services.Presence.SetFromModule(vm.Id, details, state);
        vm.AddLog(details.Length + state.Length == 0 ? "Gave your Discord status back" : $"Your Discord status: {details} {state}".Trim());
    }

    // ------------------------------------------------------------ "multiplayer"

    private async Task<object?> PingAsync(ModuleViewModel vm, string address)
    {
        if (!IsServerAddress(address)) throw new ModuleException($"\"{ModuleViewModel.Clip(address, 60)}\" isn't a server's address.");
        Limit($"ping:{vm.Id}", 30, TimeSpan.FromMinutes(1), "That's more than 30 pings in a minute.");
        return await Task.Run<object?>(async () =>
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            try
            {
                // On the public internet only: a module can't use this to look around the player's own network
                var (host, port) = ServerPinger.Locate(address);
                var found = await Dns.GetHostAddressesAsync(host, cts.Token);
                if (found.Length == 0 || found.Any(a => !ModuleNetwork.IsPublic(a))) return new { online = false, reason = "It isn't on the public internet." };
                // (Those very addresses: looked up again, the name could lead into that network by now)
                var s = await ServerPinger.PingAsync(host, port, found, cts.Token);
                return new { online = true, version = s.VersionName, players = s.PlayersOnline, maxPlayers = s.PlayersMax, text = ServerPinger.StripFormatting(s.Motd), latency = s.LatencyMs };
            }
            catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException or InvalidDataException or JsonException or FormatException)
            {
                return new { online = false, reason = ex is OperationCanceledException ? "It didn't answer in time." : "It didn't answer." };
            }
        });
    }

    private static Task<object?> ServerListAsync(InstanceViewModel instance) =>
        Task.Run<object?>(() => ServerDirectory.List(instance.Model).Take(500).Select(s => new { name = s.Name, address = s.Address }).ToList());

    private async Task<object?> AddToServerListAsync(ModuleViewModel vm, InstanceViewModel instance, string name, string address)
    {
        RequireIdle(instance);
        name = ModuleViewModel.Clip(name, 60);
        if (name.Length == 0 || !IsServerAddress(address)) throw new ModuleException("A server needs a name and an address.");
        var allowed = await ConsentAsync(vm, new ModuleConsentViewModel(vm, new(LucideIconKind.Server, BlockArt.For(instance), What: BlockArt.For(name)), $"Add {name} to {instance.Name}'s servers?", "It's put at the top of the game's multiplayer list.",
            new[] { new ModuleConsentDetail("Name", name), new ModuleConsentDetail("Address", address), new ModuleConsentDetail("Instance", instance.Name) }, "Add server"));
        if (!allowed) return new { added = false };
        RequireIdle(instance);
        var added = await Task.Run(() => ServerDirectory.Add(instance.Model, name, address));
        if (added) vm.AddLog($"Added {name} to {instance.Name}'s servers");
        return new { added };
    }

    // ------------------------------------------------------------ "servers.manage"

    private static void RequireStopped(ServerViewModel server)
    {
        if (!server.CanEditFiles) throw new ModuleException($"{server.Name} has to be stopped first.");
    }

    private async Task<object?> CreateServerAsync(ModuleViewModel vm, JsonElement o)
    {
        var name = ModuleViewModel.Clip(Prop(o, "name") ?? "", 60);
        if (name.Length == 0) throw new ModuleException("A server needs a name.");
        if (!Enum.TryParse<ServerSoftware>(Prop(o, "software") ?? "Paper", ignoreCase: true, out var software) || !Enum.IsDefined(software))
            throw new ModuleException($"What runs it? {string.Join(", ", Enum.GetNames<ServerSoftware>())}.");
        var version = Prop(o, "version");
        if (!SafePaths.IsSafeVersion(version)) throw new ModuleException("Which Minecraft version? { version: \"1.21.1\" }");
        var memory = o.TryGetProperty("memoryMb", out var m) && m.TryGetInt32(out var mb) ? Math.Clamp(mb / 512 * 512, 1024, Math.Max(1024, OsInfo.TotalMemoryMb - 2048)) : 4096;
        var allowed = await ConsentAsync(vm, new ModuleConsentViewModel(vm, new(LucideIconKind.Plus, BlockArt.For(name), AskAct.New), $"Create the server {name}?", "A new server under My servers. Modal downloads its software. You agree to Minecraft's EULA yourself before it first starts.",
            new[]
            {
                new ModuleConsentDetail("Runs on", $"{ServerSoftwares.DisplayName(software)} {version}"),
                new ModuleConsentDetail("Memory", Formatting.Memory(memory)),
            }, "Create server"));
        if (!allowed) return new { created = false };
        var server = _services.Servers.Add(_services.ServerManager.Create(name, software, version!, memory));
        _ = server.InstallAsync();
        vm.AddLog($"Created the server {name}");
        return new { created = true, id = server.Model.Id };
    }

    private static bool IsSecretSetting(string key) => key.Contains("password", StringComparison.OrdinalIgnoreCase) || key.Contains("secret", StringComparison.OrdinalIgnoreCase) || key.Contains("token", StringComparison.OrdinalIgnoreCase);

    private static object ServerSettings(ServerViewModel server) =>
        ServerProperties.Load(server.Model.PropertiesPath).Entries.Where(e => !IsSecretSetting(e.Key)).GroupBy(e => e.Key).ToDictionary(g => g.Key, g => g.Last().Value);

    // Who can get in and how, and what listens on this PC: changed only with the player's yes
    private static readonly HashSet<string> AskedSettings = new(StringComparer.OrdinalIgnoreCase)
    {
        "online-mode", "white-list", "enforce-whitelist", "enforce-secure-profile", "enable-rcon", "rcon.port", "enable-query", "query.port", "server-ip", "server-port",
        "enable-command-block", "op-permission-level", "function-permission-level", "resource-pack", "prevent-proxy-connections", "management-server-enabled", "management-server-host",
    };

    /// <summary>What saying yes lets in, in words, for the ones that matter most.</summary>
    private static string SettingMeans(string key, string value) => (key.ToLowerInvariant(), value.ToLowerInvariant()) switch
    {
        ("online-mode", "false") => "Minecraft stops checking who players are. Anyone can join under any name, an operator's too.",
        ("white-list" or "enforce-whitelist", "false") => "Players who aren't on your allow list can join.",
        ("enable-rcon", "true") => "Whoever has its password can run any command on your server from another computer.",
        ("resource-pack", _) => "Players are asked to download this file when they join.",
        ("enable-command-block", "true") => "Command blocks in the world can run commands on your server.",
        _ => "This decides who can get into your server, or what it lets them do.",
    };

    private async Task<object?> SetServerSettingAsync(ModuleViewModel vm, ServerViewModel server, string key, string value)
    {
        RequireStopped(server);
        if (key.Length is 0 or > 60 || key.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '.' or '_'))) throw new ModuleException("That isn't a setting's name.");
        if (IsSecretSetting(key)) throw new ModuleException("Passwords and secrets aren't something modules can set.");
        if (value.Length > 500 || value.Any(char.IsControl)) throw new ModuleException("A setting is one line, at most 500 characters.");
        if (key == "level-name" && !SafePaths.IsSafeName(value)) throw new ModuleException("That can't be a world's folder.");
        var file = ServerProperties.Load(server.Model.PropertiesPath);
        var now = file.Get(key);
        if (now == value) return new { changed = false };
        Limit($"serverset:{vm.Id}", 60, TimeSpan.FromMinutes(1), "That's more than 60 settings in a minute.");
        if (AskedSettings.Contains(key) && !await ConsentAsync(vm, new ModuleConsentViewModel(vm, new(LucideIconKind.Settings, BlockArt.For(server)), $"Change {key} on {server.Name}?", SettingMeans(key, value),
                new[] { new ModuleConsentDetail("Now", now is { Length: > 0 } ? now : "Not set"), new ModuleConsentDetail("Change to", value.Length > 0 ? value : "Nothing") }, "Change it", isDanger: true)))
            return new { changed = false };
        RequireStopped(server);
        file = ServerProperties.Load(server.Model.PropertiesPath);
        file.Set(key, value);
        file.Save(server.Model.PropertiesPath);
        server.Refresh();
        vm.AddLog($"Set {key} to {value} on {server.Name}");
        return new { changed = true };
    }

    private static Task<object?> ServerPlayersAsync(ServerViewModel server)
    {
        var online = server.Players.ToList();
        return Task.Run<object?>(() =>
        {
            List<string> Names(PlayerList list) => ServerData.ReadList(server.Model, list).Select(p => p.Name).ToList();
            return new { online, operators = Names(PlayerList.Operators), whitelist = Names(PlayerList.Whitelist), banned = Names(PlayerList.Banned) };
        });
    }

    private async Task<object?> SetServerPlayerAsync(ModuleViewModel vm, ServerViewModel server, string list, string name, bool on)
    {
        if (name.Length is < 2 or > 16 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_')) throw new ModuleException("That isn't a player's name.");
        var which = list switch { "operators" => PlayerList.Operators, "whitelist" => PlayerList.Whitelist, "banned" => PlayerList.Banned, _ => throw new ModuleException("Which list? operators, whitelist or banned.") };
        Limit($"players:{vm.Id}", 30, TimeSpan.FromMinutes(1), "That's more than 30 changes to players in a minute.");
        if (which == PlayerList.Operators && on && !await ConsentAsync(vm, new ModuleConsentViewModel(vm, new(LucideIconKind.UserRound, BlockArt.For(server)), $"Make {name} an operator on {server.Name}?", "Operators can use every command on your server.",
                new[] { new ModuleConsentDetail("Player", name), new ModuleConsentDetail("Server", server.Name) }, "Make operator", isDanger: true)))
            return new { changed = false };
        if (server.IsRunning)
            server.Send((which, on) switch
            {
                (PlayerList.Operators, true) => "op " + name,
                (PlayerList.Operators, false) => "deop " + name,
                (PlayerList.Whitelist, true) => "whitelist add " + name,
                (PlayerList.Whitelist, false) => "whitelist remove " + name,
                (_, true) => "ban " + name,
                _ => "pardon " + name,
            });
        else
        {
            RequireStopped(server);
            try
            {
                if (on) await Task.Run(() => ServerData.AddToListAsync(server.Model, which, name));
                else await Task.Run(() => ServerData.RemoveFromList(server.Model, which, name));
            }
            catch (InvalidOperationException ex)
            {
                throw new ModuleException(ex.Message);
            }
        }
        vm.AddLog($"{(on ? "Put" : "Took")} {name} {(on ? "on" : "off")} the {list} list of {server.Name}");
        return new { changed = true };
    }

    private void SetServerAddon(ModuleViewModel vm, ServerViewModel server, string file, bool on)
    {
        RequireStopped(server);
        var addon = ServerData.Addons(server.Model).FirstOrDefault(a => Path.GetFileName(a.Path) == file) ?? throw new ModuleException($"{server.Name} has no {ModuleViewModel.Clip(file, 60)}.");
        ServerData.SetAddonEnabled(addon, on);
        vm.AddLog($"Turned {(on ? "on" : "off")} {addon.Name} on {server.Name}");
    }

    private async Task<object?> AddServerPluginAsync(ModuleViewModel vm, ServerViewModel server, string project)
    {
        RequireStopped(server);
        if (!server.HasPlugins) throw new ModuleException($"{server.SoftwareName} servers don't run plugins.");
        if (project.Length is 0 or > 80) throw new ModuleException("Which plugin?");
        var info = await Task.Run(() => _services.Modrinth.GetProjectAsync(project, CancellationToken.None));
        await Core.Security.MalwareGuard.RequireAsync(ModSource.Modrinth, info.ProjectId, CancellationToken.None); // (never even asked about)
        var allowed = await ConsentAsync(vm, new ModuleConsentViewModel(vm, new(LucideIconKind.Plus, BlockArt.For(server), What: BlockArt.FromUrl(info.IconUrl, BlockArt.For(info.Title))), $"Add {info.Title} to {server.Name}?", "A plugin from Modrinth, with the plugins it needs. Plugins run as programs on your PC whenever the server is on.",
            new[] { new ModuleConsentDetail("Plugin", info.Title), new ModuleConsentDetail("Server", server.Name), new ModuleConsentDetail("Page", info.WebUrl) }, "Add plugin", warning: "Only allow plugins you trust."));
        if (!allowed) return new { added = Array.Empty<string>() };
        RequireStopped(server);
        var result = await Task.Run(() => ServerPlugins.InstallAsync(_services.Modrinth, info.ProjectId, server.Model, null, null, CancellationToken.None));
        server.Refresh();
        vm.AddLog($"Added {info.Title} to {server.Name}");
        return new { added = result.Installed.Select(r => r.Title).ToList(), missing = result.Missing };
    }

    private async Task<object?> ServerBackupAsync(ModuleViewModel vm, ServerViewModel server)
    {
        Limit($"serverbackup:{vm.Id}", 5, TimeSpan.FromMinutes(10), "That's more than 5 server backups in 10 minutes.");
        try
        {
            var made = await Task.Run(() =>
            {
                var size = ServerData.WorldFolders(server.Model).Sum(FolderSize);
                if (FreeBytes() < size + 512L * 1024 * 1024) throw new ModuleException($"There isn't room for a backup ({Size(size)}) on this PC.");
                return ServerData.CreateBackup(server.Model);
            });
            vm.AddLog($"Backed up {server.Name} ({Size(made.Size)})");
            return new { name = made.Name, size = made.Size, created = made.Created.ToString("o") };
        }
        catch (InvalidOperationException ex)
        {
            throw new ModuleException(ex.Message);
        }
    }

    private async Task<object?> RestoreServerBackupAsync(ModuleViewModel vm, ServerViewModel server, string name)
    {
        RequireStopped(server);
        var backup = ServerData.Backups(server.Model).FirstOrDefault(b => b.Name == name) ?? throw new ModuleException($"{server.Name} has no backup {ModuleViewModel.Clip(name, 60)}.");
        var allowed = await ConsentAsync(vm, new ModuleConsentViewModel(vm, new(LucideIconKind.RotateCcw, BlockArt.For(server)), $"Put {server.Name}'s worlds back?", "The server's worlds are replaced with the ones in this backup. Anything built since then is lost.",
            new[] { new ModuleConsentDetail("Backup from", backup.Created.ToString("f")), new ModuleConsentDetail("Size", Size(backup.Size)) }, "Put them back", isDanger: true));
        if (!allowed) return new { restored = false };
        RequireStopped(server);
        await Task.Run(() => ServerData.RestoreBackup(server.Model, backup));
        server.Refresh();
        vm.AddLog($"Put {server.Name} back to {name}");
        return new { restored = true };
    }
}

/// <summary>A row a module adds to one of Modal's right-click menus.</summary>
public sealed record ModuleMenuRow(ModuleViewModel Module, string Surface, string Title, UI.Icons.LucideIconKind Icon, int? Function)
{
    /// <summary>Chosen for what the menu is about (<paramref name="json"/>: an instance, a screenshot).</summary>
    public void Press(string json)
    {
        if (Function is { } fn) Module.Press(Surface, fn, json, clicked: true);
    }
}

/// <summary>Ctrl+Shift and a key, for one of a module's functions, while Modal's window is in front.</summary>
public sealed record ModuleShortcut(Avalonia.Input.Key Key, string Title, int Function)
{
    public string Text => (OperatingSystem.IsMacOS() ? "⇧⌘" : "Ctrl+Shift+") + NameOf(Key) + (Title.Length > 0 ? $"  {Title}" : "");

    public static string NameOf(Avalonia.Input.Key key) => key is >= Avalonia.Input.Key.D0 and <= Avalonia.Input.Key.D9 ? key.ToString()[1..] : key.ToString();

    /// <summary>
    /// "Ctrl+Shift+B". Only with both (Ctrl alone is Modal's and the text boxes', Ctrl+Alt types letters on many
    /// keyboards), and not Z, which does an undone change again.
    /// </summary>
    public static Avalonia.Input.Key? Parse(string text)
    {
        var parts = text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 3 || !parts[0].Equals("ctrl", StringComparison.OrdinalIgnoreCase) || !parts[1].Equals("shift", StringComparison.OrdinalIgnoreCase)) return null;
        var name = parts[2].ToUpperInvariant();
        if (name.Length == 1 && char.IsAsciiDigit(name[0])) name = "D" + name;
        var plain = name.Length == 1 && char.IsAsciiLetterUpper(name[0]) && name != "Z" || name.Length == 2 && name[0] == 'D' && char.IsAsciiDigit(name[1])
            || name.Length is 2 or 3 && name[0] == 'F' && int.TryParse(name.AsSpan(1), out var f) && f is >= 1 and <= 12;
        return plain && Enum.TryParse<Avalonia.Input.Key>(name, out var key) ? key : null;
    }
}
