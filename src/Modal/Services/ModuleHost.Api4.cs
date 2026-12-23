using System.Collections.Specialized;
using System.ComponentModel;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Modal.Controls.Scenes;
using Modal.Core.Loaders;
using Modal.Core.Modules;
using Modal.Core.Mods;
using Modal.Core.Security;
using Modal.Core.Worlds;
using Modal.UI.Icons;
using Modal.ViewModels;
using Modal.ViewModels.Dialogs;

namespace Modal.Services;

/// <summary>
/// Module API 4: what modules hear (instances and servers coming and going, a game about to start, logs and consoles as
/// they're written), and what they can use of Modal's own: worlds and their backups, screenshots (shown, never handed
/// over), Modrinth and CurseForge lookups, your player name, and the clipboard, links and file windows, which only ever
/// open when you click. Each is checked against what the player allowed, limited, and put in the module's activity.
/// </summary>
public sealed partial class ModuleHost
{
    private Task<object?> RunApi4Async(ModuleViewModel vm, string name, JsonElement[] args)
    {
        string Text(int at) => at < args.Length && args[at].ValueKind == JsonValueKind.String ? args[at].GetString()! : "";
        bool Flag(int at) => at < args.Length && args[at].ValueKind == JsonValueKind.True;
        JsonElement Object(int at) => at < args.Length ? args[at] : default;
        return name switch
        {
            "instances.stop" => Done(() => StopGame(vm, Instance(vm, Text(0)))),
            "instances.create" => AddInstanceAsync(vm, Object(0), danger: false),
            "logs.watch" => Done(() => WatchFeed(vm, "logs", Text(0), Flag(1))),
            "servers.watch" => Done(() => WatchFeed(vm, "servers", Text(0), Flag(1))),
            "servers.start" => ServerStartAsync(vm, Server(Text(0))),
            "servers.stop" => ServerStopAsync(vm, Server(Text(0))),
            "servers.send" => Value(ServerSend(vm, Server(Text(0)), Text(1))),
            "worlds.list" => WorldsListAsync(Instance(vm, Text(0))),
            "worlds.backup" => WorldBackupAsync(vm, Instance(vm, Text(0)), Text(1)),
            "worlds.backups" => WorldBackupsAsync(Instance(vm, Text(0)), Text(1)),
            "worlds.restore" => WorldRestoreAsync(vm, Instance(vm, Text(0)), Text(1), Text(2)),
            "worlds.deleteBackup" => WorldDeleteBackupAsync(vm, Instance(vm, Text(0)), Text(1), Text(2)),
            "screenshots.list" => ScreenshotsListAsync(vm, Text(0)),
            "screenshots.open" => Done(() => ScreenshotOpen(Instance(vm, Text(0)), Text(1))),
            "account.get" => Task.FromResult(Account()),
            "platforms.search" => PlatformSearchAsync(vm, Text(0), Object(1)),
            "platforms.project" => PlatformProjectAsync(vm, Text(0), Object(1)),
            "platforms.versions" => PlatformVersionsAsync(vm, Object(0)),
            "platforms.best" => PlatformBestAsync(vm, Text(0), Object(1)),
            "clipboard.copy" => CopyAsync(vm, Text(0)),
            "links.open" => OpenLinkAsync(vm, Text(0)),
            "files.save" => SaveFileAsync(vm, Text(0), Text(1)),
            "files.open" => OpenFileAsync(vm, Object(0)),
            _ => RunReachAsync(vm, name, args),
        };
    }

    // ------------------------------------------------------------ "events": what happens in Modal

    private readonly Dictionary<ServerViewModel, bool> _serverRunning = new();

    private void WatchForEvents()
    {
        _services.InstanceStore.All.CollectionChanged += (_, e) =>
        {
            // (Moving one to the top, after it's played, is neither)
            if (e.Action == NotifyCollectionChangedAction.Add)
                foreach (InstanceViewModel i in e.NewItems!) RaiseFor(i.Id, "instanceAdded", About(i));
            else if (e.Action == NotifyCollectionChangedAction.Remove)
                foreach (InstanceViewModel i in e.OldItems!)
                {
                    RaiseFor(i.Id, "instanceRemoved", About(i));
                    foreach (var key in _feeds.Keys.Where(k => k.Key == "logs:" + i.Id).ToList()) EndFeed(key);
                }
        };
        void Follow(ServerViewModel server)
        {
            _serverRunning[server] = server.IsRunning;
            FollowPlayers(server);
            server.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is not (nameof(ServerViewModel.State) or nameof(ServerViewModel.IsRunning) or nameof(ServerViewModel.IsStopped))) return;
                var was = _serverRunning.GetValueOrDefault(server);
                if (server.IsRunning && !was) RaiseFor(null, "serverStarted", new { id = server.Model.Id, server = server.Name });
                else if (server.IsStopped && was) RaiseFor(null, "serverStopped", new { id = server.Model.Id, server = server.Name });
                _serverRunning[server] = server.IsRunning;
            };
        }
        foreach (var server in _services.Servers.All) Follow(server);
        _services.Servers.All.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Add) foreach (ServerViewModel s in e.NewItems!) Follow(s);
        };
    }

    // ------------------------------------------------------------ "launch.check": before a game starts

    /// <summary>
    /// Asks each module that checks games (a second and a half each, side by side) before <paramref name="instance"/>
    /// starts. One with something to say gets Modal's own window, with its reason and "Play anyway". False: you chose not
    /// to play.
    /// </summary>
    public async Task<bool> CheckLaunchAsync(InstanceViewModel instance)
    {
        var modules = Items.Where(m => m.IsRunning && m.Has("launch.check") && m.Sees(instance.Id)).ToList();
        if (modules.Count == 0) return true;
        var game = JsonSerializer.Serialize(new { id = instance.Id, instance = instance.Name, version = instance.GameVersion, loader = instance.LoaderName });
        var answers = await Task.WhenAll(modules.Select(async m => (Module: m, Answer: await m.CheckLaunchAsync(game, TimeSpan.FromSeconds(1.5)))));
        foreach (var (module, answer) in answers)
        {
            if (answer is null) continue;
            string title, text;
            try
            {
                using var doc = JsonDocument.Parse(answer);
                title = ModuleViewModel.Clip(Prop(doc.RootElement, "title") ?? "", 80);
                text = ModuleViewModel.Clip(Prop(doc.RootElement, "text") ?? "", 400);
            }
            catch (JsonException)
            {
                continue;
            }
            module.Used("launch.check");
            module.AddLog($"Asked you to wait before {instance.Name}: {title}");
            var play = await _services.Dialogs.ShowAsync<bool>(new ModuleConsentViewModel(module, new(LucideIconKind.Play, BlockArt.For(instance)), title.Length > 0 ? title : $"{module.Name} asks you to wait",
                text, new[] { new ModuleConsentDetail("Game", $"{instance.Name} · {instance.Subtitle}") }, "Play anyway") { DenyText = "Don't play" });
            if (!play)
            {
                module.AddLog($"You didn't start {instance.Name}");
                return false;
            }
        }
        return true;
    }

    // ------------------------------------------------------------ "instances.play", "instances.add"

    private void StopGame(ModuleViewModel vm, InstanceViewModel instance)
    {
        if (!instance.IsRunning) throw new ModuleException($"{instance.Name} isn't running.");
        Limit($"stop:{vm.Id}", 2, TimeSpan.FromMinutes(1), "It can stop a game twice a minute.");
        vm.AddLog($"Stopped {instance.Name}");
        Toasts.Info($"{vm.Name} stopped {instance.Name}");
        _services.Sessions.Stop(instance);
    }

    /// <summary>A new instance of a Minecraft version (and loader): Modal asks, in yellow; with "unsafe", in red as before.</summary>
    private async Task<object?> AddInstanceAsync(ModuleViewModel vm, JsonElement o, bool danger)
    {
        var name = ModuleViewModel.Clip(Prop(o, "name") ?? "", 200);
        var version = Prop(o, "version");
        if (name.Length is 0 or > 60) throw new ModuleException("An instance's name is 1 to 60 characters.");
        if (!SafePaths.IsSafeVersion(version)) throw new ModuleException("Which Minecraft version? { version: \"1.21.1\" }");
        if (!Enum.TryParse<LoaderType>(Prop(o, "loader") ?? "Vanilla", ignoreCase: true, out var loader)) throw new ModuleException("A loader is Vanilla, Fabric, Forge, NeoForge or Quilt.");
        var loaderVersion = Prop(o, "loaderVersion");
        if (loaderVersion is not null && !SafePaths.IsSafeVersion(loaderVersion)) throw new ModuleException("That isn't a loader version.");
        Limit($"create:{vm.Id}", 3, TimeSpan.FromMinutes(1), "That's more than 3 new instances asked for in a minute.");
        var allowed = await ConsentAsync(vm, new ModuleConsentViewModel(vm, new(LucideIconKind.Plus, BlockArt.For(name), AskAct.New), $"Add the instance {name}?",
            danger ? "A new instance on your Instances page." : "A new instance on your Instances page. Modal downloads the game from Mojang, and the loader from its makers.",
            new[]
            {
                new ModuleConsentDetail("Name", name),
                new ModuleConsentDetail("Runs on", $"{(loader == LoaderType.Vanilla ? "Minecraft" : LoaderInfo.DisplayName(loader))} {version}"),
            }, "Add instance", isDanger: danger, warning: danger ? RedWarning : null));
        if (!allowed) return new { added = false };
        var instance = _services.InstanceStore.Add(_services.Instances.Create(name, version!, loader, loaderVersion));
        Include(vm, instance);
        vm.AddLog($"Added the instance {name}");
        Toasts.Info($"{vm.Name} added an instance", name);
        return new { added = true, id = instance.Id };
    }

    // ------------------------------------------------------------ "logs", "servers.read": watching

    private sealed class FeedWatch(ModuleViewModel module, string key, System.Collections.ObjectModel.ObservableCollection<LogLineViewModel> source)
    {
        public ModuleViewModel Module { get; } = module;
        public string Key { get; } = key;
        public System.Collections.ObjectModel.ObservableCollection<LogLineViewModel> Source { get; } = source;
        public NotifyCollectionChangedEventHandler? Handler;
        public readonly List<string> Lines = new();
        public int Dropped;
    }

    private const int MaxFeedLines = 400;
    private readonly Dictionary<(ModuleViewModel Module, string Key), FeedWatch> _feeds = new();
    private DispatcherTimer? _feedTimer;

    /// <summary>Starts or ends sending a log's (or console's) new lines to a module, gathered up about once a second.</summary>
    private void WatchFeed(ModuleViewModel vm, string kind, string id, bool on)
    {
        var key = $"{kind}:{id}";
        if (!on)
        {
            EndFeed((vm, key));
            return;
        }
        var source = kind == "logs" ? Instance(vm, id).Log : Server(id).Log;
        EndFeed((vm, key));
        if (_feeds.Keys.Count(k => k.Module == vm) >= 8) throw new ModuleException("It can watch at most 8 logs and consoles at once.");
        var watch = new FeedWatch(vm, key, source);
        watch.Handler = (_, e) =>
        {
            if (e.Action != NotifyCollectionChangedAction.Add || e.NewItems is null) return;
            foreach (LogLineViewModel line in e.NewItems)
            {
                watch.Lines.Add(ModuleViewModel.Clip(line.Text, 2000));
                if (watch.Lines.Count > MaxFeedLines)
                {
                    watch.Lines.RemoveAt(0);
                    watch.Dropped++;
                }
            }
        };
        source.CollectionChanged += watch.Handler;
        _feeds[(vm, key)] = watch;
        vm.AddLog($"Watching {(kind == "logs" ? "the log of " + Instance(vm, id).Name : "the console of " + Server(id).Name)}");
        _feedTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => FlushFeeds());
        _feedTimer.Start();
    }

    private void FlushFeeds()
    {
        foreach (var watch in _feeds.Values)
        {
            if (watch.Lines.Count == 0) continue;
            if (watch.Dropped > 0) watch.Lines.Insert(0, $"({watch.Dropped} lines left out: more than {MaxFeedLines} a second)");
            watch.Module.Feed(watch.Key, JsonSerializer.Serialize(watch.Lines));
            watch.Lines.Clear();
            watch.Dropped = 0;
        }
        if (_feeds.Count == 0) _feedTimer?.Stop();
    }

    private void EndFeed((ModuleViewModel, string) key)
    {
        if (!_feeds.Remove(key, out var watch)) return;
        watch.Source.CollectionChanged -= watch.Handler;
    }

    /// <summary>A module stopped: it watches nothing any more.</summary>
    internal void StopWatching(ModuleViewModel vm)
    {
        foreach (var key in _feeds.Keys.Where(k => k.Module == vm).ToList()) EndFeed(key);
    }

    // ------------------------------------------------------------ "servers.control"

    private async Task<object?> ServerStartAsync(ModuleViewModel vm, ServerViewModel server)
    {
        if (!server.IsStopped) return new { started = false, reason = $"{server.Name} is already running." };
        Limit($"server:{vm.Id}", 4, TimeSpan.FromMinutes(1), "It can start or stop a server 4 times a minute.");
        vm.AddLog($"Started the server {server.Name}");
        Toasts.Info($"{vm.Name} is starting {server.Name}");
        await server.StartAsync();
        return new { started = !server.IsStopped };
    }

    private async Task<object?> ServerStopAsync(ModuleViewModel vm, ServerViewModel server)
    {
        if (server.IsStopped) return new { stopped = true };
        Limit($"server:{vm.Id}", 4, TimeSpan.FromMinutes(1), "It can start or stop a server 4 times a minute.");
        vm.AddLog($"Stopped the server {server.Name}");
        Toasts.Info($"{vm.Name} is stopping {server.Name}");
        await server.StopAsync();
        return new { stopped = server.IsStopped };
    }

    private object ServerSend(ModuleViewModel vm, ServerViewModel server, string command)
    {
        command = command.Trim();
        if (command.Length is 0 or > 256 || command.Any(char.IsControl)) throw new ModuleException("A command is one line, at most 256 characters.");
        if (!server.IsRunning) throw new ModuleException($"{server.Name} isn't running.");
        Limit($"command:{vm.Id}", 30, TimeSpan.FromMinutes(1), "That's more than 30 commands in a minute.");
        var sent = server.Send(command);
        vm.AddLog($"Sent /{command.TrimStart('/')} to {server.Name}");
        return new { sent };
    }

    // ------------------------------------------------------------ "worlds"

    private static readonly Regex BackupName = new(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}_[0-9]{2}-[0-9]{2}-[0-9]{2}(-[a-z]+)?\.zip$", RegexOptions.CultureInvariant);

    private string BackupsOf(InstanceViewModel instance, string world) => WorldBackups.Folder(_services.Paths, instance.Id, world);

    /// <summary>A world of the instance by its folder's name (what the game's files call it).</summary>
    private static string WorldFolder(InstanceViewModel instance, string world)
    {
        if (!SafePaths.IsSafeName(world)) throw new ModuleException($"\"{ModuleViewModel.Clip(world, 40)}\" isn't a world's folder.");
        var path = Path.Combine(instance.Model.SavesDirectory, world);
        if (!File.Exists(Path.Combine(path, "level.dat"))) throw new ModuleException($"{instance.Name} has no world \"{ModuleViewModel.Clip(world, 40)}\".");
        return path;
    }

    private static long FolderSize(string folder) => WorldBackups.SizeOf(folder);

    private Task<object?> WorldsListAsync(InstanceViewModel instance) => Task.Run<object?>(() =>
        WorldReader.List(instance.Model).Take(200).Select(w => new
        {
            folder = w.Folder,
            name = w.Name,
            lastPlayed = w.LastPlayed.ToString("o"),
            mode = w.Mode.ToString().ToLowerInvariant(),
            hardcore = w.Hardcore,
            cheats = w.Cheats,
            version = w.Version,
            day = w.Day,
            size = FolderSize(w.Path),
            icon = w.IconPath is null ? null : $"world:{instance.Id}/{w.Folder}",
            backups = Directory.Exists(BackupsOf(instance, w.Folder)) ? Directory.EnumerateFiles(BackupsOf(instance, w.Folder), "*.zip").Count() : 0,
        }).ToList());

    private async Task<object?> WorldBackupAsync(ModuleViewModel vm, InstanceViewModel instance, string world)
    {
        RequireIdle(instance);
        var source = WorldFolder(instance, world);
        Limit($"backup:{vm.Id}", 10, TimeSpan.FromMinutes(10), "That's more than 10 backups in 10 minutes.");
        var made = await Task.Run(() => MakeBackup(source, BackupsOf(instance, world), null));
        vm.AddLog($"Backed up {world} in {instance.Name} ({Size(made.Length)})");
        RaiseFor(instance.Id, "worldBackedUp", new { id = instance.Id, instance = instance.Name, world, name = made.Name, size = made.Length }, except: vm);
        return new { name = made.Name, size = made.Length, created = made.CreationTime.ToString("o") };
    }

    /// <summary>Zips a world into its backups folder.</summary>
    private static FileInfo MakeBackup(string world, string folder, string? note)
    {
        try { return WorldBackups.Make(world, folder, note); }
        catch (NoRoomForBackupException ex) { throw new ModuleException($"There isn't room for a backup ({Size(ex.Size)}) on this PC."); }
    }

    private Task<object?> WorldBackupsAsync(InstanceViewModel instance, string world)
    {
        if (world.Length > 0 && !SafePaths.IsSafeName(world)) throw new ModuleException($"\"{ModuleViewModel.Clip(world, 40)}\" isn't a world's folder.");
        var root = WorldBackups.Folder(_services.Paths, instance.Id);
        return Task.Run<object?>(() =>
        {
            if (!Directory.Exists(root)) return Array.Empty<object>();
            var folders = world.Length > 0 ? new[] { Path.Combine(root, world) } : Directory.GetDirectories(root);
            return folders.Where(Directory.Exists).SelectMany(f => new DirectoryInfo(f).EnumerateFiles("*.zip").Where(z => BackupName.IsMatch(z.Name))
                    .Select(z => new { world = Path.GetFileName(f), name = z.Name, size = z.Length, created = z.LastWriteTime.ToString("o") }))
                .OrderByDescending(b => b.created, StringComparer.Ordinal).Take(500).ToList();
        });
    }

    private string BackupFile(InstanceViewModel instance, string world, string backup)
    {
        if (!SafePaths.IsSafeName(world) || !BackupName.IsMatch(backup)) throw new ModuleException("That isn't one of its backups.");
        var path = Path.Combine(BackupsOf(instance, world), backup);
        return File.Exists(path) ? path : throw new ModuleException($"There's no backup {ModuleViewModel.Clip(backup, 40)} of {world}.");
    }

    private async Task<object?> WorldRestoreAsync(ModuleViewModel vm, InstanceViewModel instance, string world, string backup)
    {
        RequireIdle(instance);
        var zip = BackupFile(instance, world, backup);
        var target = Path.Combine(instance.Model.SavesDirectory, world);
        var exists = Directory.Exists(target);
        var allowed = await ConsentAsync(vm, new ModuleConsentViewModel(vm, new(LucideIconKind.RotateCcw, BlockArt.World(), exists ? AskAct.Into : AskAct.New), $"Put {world} back as it was?",
            exists ? "The world is replaced with this backup. The world as it is now is backed up first, so this can be undone." : "The world is added back to the instance from this backup.",
            new[]
            {
                new ModuleConsentDetail("Instance", instance.Name),
                new ModuleConsentDetail("World", world),
                new ModuleConsentDetail("Backup from", File.GetLastWriteTime(zip).ToString("f")),
                new ModuleConsentDetail("Size", Size(new FileInfo(zip).Length)),
            }, "Put it back"));
        if (!allowed) return new { restored = false };
        RequireIdle(instance);
        await Task.Run(() =>
        {
            if (exists) MakeBackup(target, BackupsOf(instance, world), "before");
            var temp = target + ".modal-restore";
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
            // (.NET refuses entries that would land outside the folder)
            ZipFile.ExtractToDirectory(zip, temp);
            if (exists) Directory.Delete(target, recursive: true);
            Directory.Move(temp, target);
        });
        instance.Refresh();
        vm.AddLog($"Put {world} in {instance.Name} back from {backup}");
        Toasts.Success($"{vm.Name} put {world} back", exists ? "The world as it was is kept as a backup too." : null);
        return new { restored = true };
    }

    private Task<object?> WorldDeleteBackupAsync(ModuleViewModel vm, InstanceViewModel instance, string world, string backup)
    {
        var path = BackupFile(instance, world, backup);
        Limit($"unbackup:{vm.Id}", 30, TimeSpan.FromMinutes(1), "That's more than 30 backups deleted in a minute.");
        File.Delete(path);
        vm.AddLog($"Deleted the backup {backup} of {world}");
        return Value(new { deleted = true });
    }

    // ------------------------------------------------------------ "screenshots"

    private static readonly HashSet<string> PictureKinds = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg" };

    private Task<object?> ScreenshotsListAsync(ModuleViewModel vm, string id)
    {
        var instances = (id.Length > 0 ? new[] { Instance(vm, id) } : _services.InstanceStore.All.Where(i => vm.Sees(i.Id)).ToArray()).ToDictionary(i => i.Model);
        return Task.Run<object?>(() => ScreenshotLibrary.List(instances.Keys).Take(1000).Select(s => new
        {
            instance = instances[s.Instance].Id,
            instanceName = instances[s.Instance].Name,
            name = s.FileName,
            taken = s.Taken.ToString("o"),
            size = s.Size,
            image = $"screenshot:{instances[s.Instance].Id}/{s.FileName}",
        }).ToList());
    }

    private static string ScreenshotPath(InstanceViewModel instance, string name)
    {
        if (!SafePaths.IsSafeName(name) || !PictureKinds.Contains(Path.GetExtension(name))) throw new ModuleException("That isn't a screenshot's name.");
        var path = Path.Combine(ScreenshotLibrary.Folder(instance.Model), name);
        return File.Exists(path) ? path : throw new ModuleException($"{instance.Name} has no screenshot {ModuleViewModel.Clip(name, 40)}.");
    }

    private void ScreenshotOpen(InstanceViewModel instance, string name) => Platform.OpenFile(ScreenshotPath(instance, name));

    /// <summary>
    /// The file behind "screenshot:&lt;instance&gt;/&lt;name&gt;" or "world:&lt;instance&gt;/&lt;folder&gt;" (a world's
    /// icon) in what a module draws: only with its permission, only those pictures. Null: nothing to show.
    /// </summary>
    internal string? LocalImagePath(ModuleViewModel vm, string url)
    {
        var colon = url.IndexOf(':');
        var slash = url.IndexOf('/', colon + 1);
        if (colon < 0 || slash < 0) return null;
        var kind = url[..colon];
        var id = url[(colon + 1)..slash];
        var name = url[(slash + 1)..];
        if (kind == "skin") return vm.Has("skins") && _services.Skins.Entries.FirstOrDefault(s => s.Id == name) is { } skin ? _services.Skins.PathOf(skin) : null;
        if (_services.InstanceStore.All.FirstOrDefault(i => i.Id == id && vm.Sees(id)) is not { } instance || !SafePaths.IsSafeName(name)) return null;
        try
        {
            switch (kind)
            {
                case "screenshot" when vm.Has("screenshots"):
                    return ScreenshotPath(instance, name);
                case "world" when vm.Has("worlds"):
                    var icon = Path.Combine(instance.Model.SavesDirectory, name, "icon.png");
                    return File.Exists(icon) ? icon : null;
                default:
                    return null;
            }
        }
        catch (ModuleException)
        {
            return null;
        }
    }

    // ------------------------------------------------------------ "account"

    private object? Account() => _services.Accounts.Active is { } account ? new { name = account.Username, uuid = account.Uuid } : null;

    // ------------------------------------------------------------ "platforms": Modrinth and CurseForge, read only

    private IModProvider Provider(JsonElement o)
    {
        var source = SourceFrom(Prop(o, "source"));
        RequirePlatform(source);
        return source == ModSource.CurseForge ? _services.CurseForge : _services.Modrinth;
    }

    private static ContentType TypeFrom(string? text) =>
        text is null ? ContentType.Mod
        : Enum.TryParse<ContentType>(text.Replace("-", "").Replace("_", ""), ignoreCase: true, out var type) && type is not (ContentType.World or ContentType.Plugin) ? type
        : throw new ModuleException($"\"{ModuleViewModel.Clip(text, 30)}\" isn't a kind of project (mod, resourcepack, shader, datapack or modpack).");

    private static LoaderType? LoaderFrom(string? text) =>
        text is null ? null : Enum.TryParse<LoaderType>(text, ignoreCase: true, out var loader) ? loader : throw new ModuleException($"\"{ModuleViewModel.Clip(text, 30)}\" isn't a loader.");

    private void LimitLookups(ModuleViewModel vm) => Limit($"platforms:{vm.Id}", 60, TimeSpan.FromMinutes(1), "That's more than 60 lookups in a minute.");

    private async Task<object?> PlatformSearchAsync(ModuleViewModel vm, string query, JsonElement o)
    {
        if (query.Length > 100) throw new ModuleException("A search is at most 100 characters.");
        LimitLookups(vm);
        var provider = Provider(o);
        var sort = Prop(o, "sort") is { } s ? Enum.TryParse<ModSort>(s, ignoreCase: true, out var parsed) ? parsed : throw new ModuleException("Sort by relevance, downloads, updated or newest.") : ModSort.Relevance;
        var limit = o.ValueKind == JsonValueKind.Object && o.TryGetProperty("limit", out var l) && l.TryGetInt32(out var n) ? Math.Clamp(n, 1, 20) : 10;
        var version = Prop(o, "version");
        if (version is not null && !SafePaths.IsSafeVersion(version)) throw new ModuleException("That isn't a Minecraft version.");
        var page = await Task.Run(() => provider.SearchAsync(new ModSearchQuery(query, version, LoaderFrom(Prop(o, "loader")), sort, 0, limit, TypeFrom(Prop(o, "type")))));
        return page.Hits.Take(limit).Select(h => new
        {
            project = h.ProjectId,
            slug = h.Slug,
            title = h.Title,
            description = h.Description,
            author = h.Author,
            icon = h.IconUrl,
            downloads = h.Downloads,
            updated = h.Updated?.ToString("o"),
            categories = h.Categories,
            url = h.WebUrl,
            source = h.Source.ToString().ToLowerInvariant(),
            type = h.Type.ToString(),
        }).ToList();
    }

    private async Task<object?> PlatformProjectAsync(ModuleViewModel vm, string project, JsonElement o)
    {
        if (project.Length is 0 or > 80) throw new ModuleException("Which project?");
        LimitLookups(vm);
        var info = await Task.Run(() => Provider(o).GetProjectAsync(project, CancellationToken.None));
        return new { project = info.ProjectId, title = info.Title, icon = info.IconUrl, url = info.WebUrl, source = info.Source.ToString().ToLowerInvariant() };
    }

    /// <summary>The newest file of a project for a Minecraft version and loader (an instance's, if it names one).</summary>
    private async Task<object?> PlatformBestAsync(ModuleViewModel vm, string project, JsonElement o)
    {
        if (project.Length is 0 or > 80) throw new ModuleException("Which project?");
        LimitLookups(vm);
        string? version = Prop(o, "version");
        var loader = LoaderFrom(Prop(o, "loader"));
        if (Prop(o, "instance") is { } id)
        {
            var config = Instance(vm, id).Model.Config;
            version ??= config.GameVersion;
            loader ??= config.Loader;
        }
        if (!SafePaths.IsSafeVersion(version)) throw new ModuleException("Which Minecraft version? { version: \"1.21.1\" } or { instance: id }");
        var best = await Task.Run(() => Provider(o).GetBestFileAsync(project, version!, loader ?? LoaderType.Vanilla, TypeFrom(Prop(o, "type")), CancellationToken.None));
        return best is null ? null : new { versionId = best.VersionId, version = best.VersionName, file = best.FileName, size = best.Size, url = best.WebUrl };
    }

    // ------------------------------------------------------------ "clipboard", "links", "files.user": only on a click

    private static async Task<object?> CopyAsync(ModuleViewModel vm, string text)
    {
        if (text.Length > 100_000) throw new ModuleException("That's more than 100,000 characters to copy.");
        var copied = await Platform.CopyAsync(text);
        vm.AddLog($"Copied {text.Length} characters");
        return new { copied };
    }

    /// <summary>The one way out to the browser for modules, always after Modal's window.</summary>
    private readonly Action<string> _openWebsite = Platform.OpenUrl;

    /// <summary>
    /// A website from a module: Modal says each time that it's the module sending you there, and shows the real address,
    /// before the browser opens. There's no "don't ask again".
    /// </summary>
    private async Task<object?> OpenLinkAsync(ModuleViewModel vm, string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http") || uri.UserInfo.Length > 0 || uri.IdnHost.Length == 0)
            throw new ModuleException($"\"{ModuleViewModel.Clip(url, 80)}\" isn't a web address.");
        if (uri.AbsoluteUri.Length > 2000) throw new ModuleException("That address is too long.");
        Limit($"links:{vm.Id}", 5, TimeSpan.FromMinutes(1), "It can open 5 pages a minute.");
        // The name as the internet has it: one made of lookalike letters shows as what it is ("xn--…")
        var address = uri.GetComponents(UriComponents.Scheme, UriFormat.UriEscaped) + "://" + uri.IdnHost + (uri.IsDefaultPort ? "" : ":" + uri.Port) + uri.PathAndQuery + uri.Fragment;
        var details = new List<ModuleConsentDetail> { new("Website", uri.IdnHost), new("Address", address) };
        if (uri.Scheme == Uri.UriSchemeHttp) details.Add(new("Connection", "Not encrypted"));
        var open = await ConsentAsync(vm, new ModuleConsentViewModel(vm, new(LucideIconKind.ExternalLink, AskPicture.Website), $"Open {uri.IdnHost}?",
            $"The module {vm.Name} is sending you to this website. Modal isn't, and hasn't checked it.",
            details, "Open website", warning: "Be careful there. Don't sign in, pay or download anything unless you trust the website.") { DenyText = "Stay in Modal" }, overIts: true);
        if (!open || !vm.IsRunning)
        {
            vm.AddLog($"You didn't open {uri.IdnHost}");
            return new { opened = false };
        }
        vm.AddLog($"Opened {uri.IdnHost}{uri.AbsolutePath}");
        _openWebsite(address);
        return new { opened = true };
    }

    private static readonly HashSet<string> UserTextKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".json", ".json5", ".toml", ".properties", ".cfg", ".conf", ".yml", ".yaml", ".ini", ".mcmeta", ".snbt", ".csv", ".md", ".lang", ".log", ".html",
    };

    private const int MaxUserFileBytes = 5 * 1024 * 1024;

    private async Task<object?> SaveFileAsync(ModuleViewModel vm, string name, string text)
    {
        if (Encoding.UTF8.GetByteCount(text) > MaxUserFileBytes) throw new ModuleException("That's more than 5 MB to save.");
        var suggested = string.Concat(ModuleViewModel.Clip(name, 80).Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        if (!UserTextKinds.Contains(Path.GetExtension(suggested))) suggested += ".txt";
        if (_services.MainWindow?.StorageProvider is not { } storage) return new { saved = false };
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions { Title = $"Save a file from {vm.Name}", SuggestedFileName = suggested, ShowOverwritePrompt = true });
        if (file is null) return new { saved = false };
        await using (var stream = await file.OpenWriteAsync())
        {
            stream.SetLength(0);
            await stream.WriteAsync(Encoding.UTF8.GetBytes(text));
        }
        vm.AddLog($"Saved {file.Name}, where you chose");
        return new { saved = true, name = file.Name };
    }

    private async Task<object?> OpenFileAsync(ModuleViewModel vm, JsonElement o)
    {
        var kinds = o.ValueKind == JsonValueKind.Object && o.TryGetProperty("types", out var t) && t.ValueKind == JsonValueKind.Array
            ? t.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString()! : "").ToList() : new List<string>();
        return await ChooseTextAsync(vm, kinds);
    }

    private static List<string> TextKinds(IEnumerable<string> types)
    {
        var kinds = types.Select(x => "." + x.TrimStart('.')).Where(UserTextKinds.Contains).Take(10).ToList();
        return kinds.Count > 0 ? kinds : UserTextKinds.ToList();
    }

    /// <summary>A text file of a kind the module takes: what its drop part accepts.</summary>
    internal static bool IsUserTextFile(string path, IEnumerable<string> types) => TextKinds(types).Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    private static async Task<UserText?> ChooseTextAsync(ModuleViewModel vm, IEnumerable<string> types)
    {
        if (AppServices.Current?.MainWindow?.StorageProvider is not { } storage) return null;
        var kinds = TextKinds(types);
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = $"Open a file for {vm.Name}",
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("Text files") { Patterns = kinds.Select(k => "*" + k).ToList() } },
        });
        if (files.Count == 0) return null;
        await using var stream = await files[0].OpenReadAsync();
        return await ReadTextAsync(vm, files[0].Name, stream);
    }

    internal sealed record UserText(string Name, string Text);

    /// <summary>For the drop part: a file chosen after a click, as { name, text }; null when there's none (what went wrong is said in a note).</summary>
    internal static Task<string?> ChooseTextFileAsync(ModuleViewModel vm, IEnumerable<string> types) => GiveAsync(vm, () => ChooseTextAsync(vm, types));

    internal static Task<string?> ReadTextFileAsync(ModuleViewModel vm, string path) => GiveAsync(vm, async () =>
    {
        await using var stream = File.OpenRead(path);
        return await ReadTextAsync(vm, Path.GetFileName(path), stream);
    });

    private static async Task<string?> GiveAsync(ModuleViewModel vm, Func<Task<UserText?>> read)
    {
        if (!vm.Has("files.user")) return null;
        try
        {
            vm.Used("files.user");
            return await read() is { } file ? JsonSerializer.Serialize(file, new JsonSerializerOptions(JsonSerializerDefaults.Web)) : null;
        }
        catch (Exception ex) when (ex is ModuleException or IOException or UnauthorizedAccessException)
        {
            AppServices.Current?.Toasts.Error("Couldn't open that file", ex.Message);
            return null;
        }
    }

    private static async Task<UserText> ReadTextAsync(ModuleViewModel vm, string name, Stream stream)
    {
        if (!UserTextKinds.Contains(Path.GetExtension(name))) throw new ModuleException("Modules can only open text files.");
        var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk)) > 0)
        {
            if (buffer.Length + read > MaxUserFileBytes) throw new ModuleException("That file is bigger than 5 MB.");
            buffer.Write(chunk, 0, read);
        }
        var bytes = buffer.ToArray();
        if (Array.IndexOf(bytes, (byte)0) >= 0) throw new ModuleException("That isn't a text file.");
        vm.AddLog($"Opened {name}, which you chose");
        return new UserText(name, Encoding.UTF8.GetString(bytes));
    }
}
