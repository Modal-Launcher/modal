using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Threading;
using Modal.Controls.Scenes;
using Modal.Core.Loaders;
using Modal.Core.Modules;
using Modal.Core.Mods;
using Modal.Core.Security;
using Modal.UI.Icons;
using Modal.ViewModels;
using Modal.ViewModels.Dialogs;

namespace Modal.Services;

/// <summary>
/// Module API 3: what modules do in Modal itself, each asked for by name and checked here against the permission it
/// needs and its limits. Anything added, deleted, or from outside Modrinth and CurseForge goes through Modal's own
/// consent window each time. Everything a module changes, it says in a notification with the module's name.
/// </summary>
public sealed partial class ModuleHost
{
    /// <summary>Each thing a module can ask Modal to do, and the permissions that allow it (any one of them).</summary>
    private static readonly Dictionary<string, string[]> ActionPermissions = new()
    {
        ["sidebar.line"] = ["sidebar.line"],
        ["sidebar.label"] = ["sidebar.line"],
        ["components.change"] = ["components"],
        ["components.restore"] = ["components"],
        ["instances.content"] = ["instances.read", "instances.edit"],
        ["instances.installed"] = ["instances.read", "instances.edit"],
        ["instances.addMod"] = ["instances.edit"],
        ["instances.updateMod"] = ["instances.edit"],
        ["instances.updateModpack"] = ["instances.edit"],
        ["instances.rename"] = ["instances.edit"],
        ["instances.setIcon"] = ["instances.edit"],
        ["instances.setWindowSize"] = ["instances.edit"],
        ["instances.clearWindowSize"] = ["instances.edit"],
        ["instances.stop"] = ["instances.play"],
        ["instances.addModpack"] = ["instances.add"],
        ["instances.create"] = ["instances.add"],
        ["instances.delete"] = ["instances.delete"],
        ["logs.current"] = ["logs"],
        ["logs.list"] = ["logs"],
        ["logs.read"] = ["logs"],
        ["logs.watch"] = ["logs"],
        ["servers.list"] = ["servers.read", "servers.control", "servers.manage"],
        ["servers.console"] = ["servers.read"],
        ["servers.watch"] = ["servers.read"],
        ["servers.start"] = ["servers.control"],
        ["servers.stop"] = ["servers.control"],
        ["servers.send"] = ["servers.control"],
        ["worlds.list"] = ["worlds"],
        ["worlds.backup"] = ["worlds"],
        ["worlds.backups"] = ["worlds"],
        ["worlds.restore"] = ["worlds"],
        ["worlds.deleteBackup"] = ["worlds"],
        ["screenshots.list"] = ["screenshots"],
        ["screenshots.open"] = ["screenshots"],
        ["account.get"] = ["account"],
        ["platforms.search"] = ["platforms"],
        ["platforms.project"] = ["platforms"],
        ["platforms.best"] = ["platforms"],
        ["platforms.versions"] = ["platforms"],
        // Modal's own: nothing to allow
        ["permissions.request"] = [],
        ["modal.open"] = [],
        ["task.set"] = ["notify"],
        ["task.end"] = ["notify"],
        ["sidebar.badge"] = ["sidebar"],
        ["sidebar.icon"] = ["sidebar"],
        ["sidebar.play"] = ["sidebar"],
        ["menus.set"] = ["menus"],
        ["shortcuts.set"] = ["menus"],
        ["instances.size"] = ["instances.read"],
        ["instances.launchInto"] = ["instances.play"],
        ["instances.mods"] = ["instances.mods"],
        ["instances.identify"] = ["instances.mods"],
        ["instances.changeMods"] = ["instances.edit"],
        ["instances.setModEnabled"] = ["instances.mods"],
        ["instances.removeMod"] = ["instances.mods"],
        ["instances.duplicate"] = ["instances.organize"],
        ["instances.exportPack"] = ["instances.organize"],
        ["instances.categories"] = ["instances.organize"],
        ["instances.setCategory"] = ["instances.organize"],
        ["instances.snapshot"] = ["instances.snapshots"],
        ["instances.snapshots"] = ["instances.snapshots"],
        ["instances.restoreSnapshot"] = ["instances.snapshots"],
        ["instances.deleteSnapshot"] = ["instances.snapshots"],
        ["worlds.copyTo"] = ["worlds.manage"],
        ["worlds.delete"] = ["worlds.manage"],
        ["screenshots.delete"] = ["screenshots.manage"],
        ["screenshots.saveAs"] = ["screenshots.manage"],
        ["screenshots.copy"] = ["screenshots.manage"],
        ["clipboard.paste"] = ["clipboard.read"],
        ["system.get"] = ["system"],
        ["skins.list"] = ["skins"],
        ["skins.add"] = ["skins"],
        ["skins.wear"] = ["skins"],
        ["skins.remove"] = ["skins"],
        ["themes.list"] = ["themes"],
        ["themes.add"] = ["themes"],
        ["themes.apply"] = ["themes"],
        ["discord.set"] = ["discord"],
        ["multiplayer.ping"] = ["multiplayer"],
        ["multiplayer.list"] = ["multiplayer"],
        ["multiplayer.add"] = ["multiplayer"],
        ["servers.create"] = ["servers.manage"],
        ["servers.settings"] = ["servers.manage"],
        ["servers.setSetting"] = ["servers.manage"],
        ["servers.players"] = ["servers.manage"],
        ["servers.setPlayer"] = ["servers.manage"],
        ["servers.addons"] = ["servers.manage"],
        ["servers.setAddon"] = ["servers.manage"],
        ["servers.addPlugin"] = ["servers.manage"],
        ["servers.backup"] = ["servers.manage"],
        ["servers.backups"] = ["servers.manage"],
        ["servers.restoreBackup"] = ["servers.manage"],
        ["modules.list"] = ["modules"],
        ["modules.send"] = ["modules"],
        ["network.bytes"] = ["network"],
        ["network.download"] = ["network"],
        ["socket.open"] = ["network"],
        ["socket.send"] = ["network"],
        ["socket.close"] = ["network"],
        ["signin.start"] = ["signin"],
        ["clipboard.copy"] = ["clipboard"],
        ["links.open"] = ["links"],
        ["files.save"] = ["files.user"],
        ["files.open"] = ["files.user"],
        ["unsafe.addInstance"] = ["unsafe"],
        ["unsafe.addModpack"] = ["unsafe"],
        ["unsafe.addFile"] = ["unsafe"],
        ["unsafe.removeFile"] = ["unsafe"],
        ["unsafe.setJvmArguments"] = ["unsafe"],
        ["unsafe.setJavaPath"] = ["unsafe"],
    };

    /// <summary>
    /// What only happens when you click one of the module's buttons (it can't copy, open a page or a file window, or stop
    /// a game on its own). Answers it waits for during a click still count, for a couple of minutes.
    /// </summary>
    private static readonly HashSet<string> ClickOnly = new() { "clipboard.copy", "links.open", "files.save", "files.open", "instances.stop", "screenshots.open",
        "modal.open", "clipboard.paste", "instances.exportPack", "screenshots.saveAs", "screenshots.copy", "network.download", "signin.start" };

    /// <summary>Asked for by a module's sandbox (any thread): refused now if it isn't allowed, answered later otherwise.</summary>
    internal void Action(ModuleViewModel vm, int id, string name, string argsJson, bool clicked = false)
    {
        if (!ActionPermissions.TryGetValue(name, out var permissions)) throw new ModuleException($"There's nothing called {name}.");
        var permission = permissions.Length == 0 ? null : permissions.FirstOrDefault(vm.Has) ?? throw new ModuleException($"It wasn't allowed \"{permissions[0]}\".");
        if (ClickOnly.Contains(name) && !clicked) throw new ModuleException($"{name} only works when you click one of its buttons.");
        if (permission is not null) vm.Used(permission);
        var run = vm.Run;
        Dispatcher.UIThread.Post(async () =>
        {
            if (!ReferenceEquals(vm.Run, run)) return; // it was stopped, or started again, before its turn came
            try
            {
                using var args = JsonDocument.Parse(argsJson);
                var result = await RunAsync(vm, name, args.RootElement.EnumerateArray().ToArray());
                vm.CompleteAction(id, true, JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            }
            catch (Exception ex) when (ex is ModuleException or ModPlatformException or IOException or UnauthorizedAccessException
                                           or HttpRequestException or TaskCanceledException or JsonException or InvalidDataException or ArgumentException or InvalidOperationException)
            {
                vm.CompleteAction(id, false, ModuleViewModel.Clip(ex.Message, 300));
            }
        });
    }

    private Task<object?> RunAsync(ModuleViewModel vm, string name, JsonElement[] args)
    {
        string Text(int at) => at < args.Length && args[at].ValueKind == JsonValueKind.String ? args[at].GetString()! : "";
        double Number(int at) => at < args.Length && args[at].ValueKind == JsonValueKind.Number ? args[at].GetDouble() : double.NaN;
        JsonElement Object(int at) => at < args.Length ? args[at] : default;
        return name switch
        {
            "sidebar.line" => Done(() => SetSidebarLine(vm, Object(0))),
            "sidebar.label" => Done(() => SetSidebarLabel(vm, Text(0), at1(args))),
            "components.change" => Done(() => ChangePart(vm, Text(0), Object(1))),
            "components.restore" => Done(() => RestoreParts(vm, Text(0))),
            "instances.installed" or "instances.content" => InstalledAsync(Instance(vm, Text(0))),
            "instances.addMod" => AddModAsync(vm, Instance(vm, Text(0)), Object(1)),
            "instances.updateMod" => UpdateModAsync(vm, Instance(vm, Text(0)), Text(1)),
            "instances.updateModpack" => UpdateModpackAsync(vm, Instance(vm, Text(0))),
            "instances.rename" => Done(() => Rename(vm, Instance(vm, Text(0)), Text(1))),
            "instances.setIcon" => Done(() => SetIcon(vm, Instance(vm, Text(0)), Text(1))),
            "instances.setWindowSize" => Done(() => SetWindowSize(vm, Instance(vm, Text(0)), Number(1), Number(2))),
            "instances.clearWindowSize" => Done(() => ClearWindowSize(vm, Instance(vm, Text(0)))),
            "instances.addModpack" => AddModpackAsync(vm, Object(0)),
            "instances.delete" => DeleteAsync(vm, Instance(vm, Text(0))),
            "logs.current" => Value(Instance(vm, Text(0)).Log.TakeLast(2000).Select(l => l.Text).ToList()),
            "logs.list" => LogsListAsync(Instance(vm, Text(0))),
            "logs.read" => LogReadAsync(Instance(vm, Text(0)), Text(1)),
            "servers.list" => Value(_services.Servers.All.Select(s => new { id = s.Model.Id, name = s.Name, version = s.VersionText, port = s.Port, running = s.IsRunning, software = s.SoftwareName, players = s.Players.Count, maxPlayers = s.MaxPlayers }).ToList()),
            "servers.console" => Value(Server(Text(0)).Log.TakeLast(2000).Select(l => l.Text).ToList()),
            "unsafe.addInstance" => AddInstanceAsync(vm, Object(0), danger: true),
            "unsafe.addModpack" => UnsafeAddModpackAsync(vm, Text(0)),
            "unsafe.addFile" => UnsafeAddFileAsync(vm, Instance(vm, Text(0)), Text(1), Text(2)),
            "unsafe.removeFile" => UnsafeRemoveFileAsync(vm, Instance(vm, Text(0)), Text(1)),
            "unsafe.setJvmArguments" => UnsafeSetJvmAsync(vm, Instance(vm, Text(0)), Text(1)),
            "unsafe.setJavaPath" => UnsafeSetJavaAsync(vm, Instance(vm, Text(0)), Text(1)),
            _ => RunApi4Async(vm, name, args),
        };

        static string? at1(JsonElement[] a) => a.Length > 1 && a[1].ValueKind == JsonValueKind.String ? a[1].GetString() : null;
    }

    private static Task<object?> Done(Action action)
    {
        action();
        return Task.FromResult<object?>(null);
    }

    private static Task<object?> Value(object value) => Task.FromResult<object?>(value);

    /// <summary>An instance by its id: one the player lets this module see (any other, it's told, doesn't exist).</summary>
    private InstanceViewModel Instance(ModuleViewModel vm, string id) =>
        _services.InstanceStore.All.FirstOrDefault(i => i.Id == id && vm.Sees(id)) ?? throw new ModuleException($"There's no instance \"{ModuleViewModel.Clip(id, 40)}\".");

    private ServerViewModel Server(string id) =>
        _services.Servers.All.FirstOrDefault(s => s.Model.Id == id) ?? throw new ModuleException($"There's no server \"{ModuleViewModel.Clip(id, 40)}\".");

    private void RequireIdle(InstanceViewModel instance)
    {
        if (!_services.ModChanges.IsFree(instance)) throw new ModuleException($"{instance.Name} is busy: close the game or wait for it to finish first.");
    }

    // ------------------------------------------------------------ limits

    private readonly Dictionary<string, ModuleViewModel.Limiter> _limits = new();

    private void Limit(string key, int count, TimeSpan window, string message)
    {
        if (!_limits.TryGetValue(key, out var limit)) _limits[key] = limit = new ModuleViewModel.Limiter(count, window);
        if (limit.Take() != ModuleViewModel.Limiter.Result.Yes) throw new ModuleException(message);
    }

    /// <summary>A rename or a new icon: a few a minute from a module, and rarely for one instance, so it can't be made to flicker.</summary>
    private void LimitLook(ModuleViewModel vm, InstanceViewModel instance)
    {
        Limit($"look:{vm.Id}", 6, TimeSpan.FromMinutes(1), "That's more than 6 renames and icons in a minute.");
        Limit($"look:{vm.Id}:{instance.Id}", 1, TimeSpan.FromSeconds(10), $"{instance.Name} was changed less than 10 seconds ago.");
    }

    // ------------------------------------------------------------ the consent window

    private readonly SemaphoreSlim _consentGate = new(1, 1);

    /// <summary>
    /// Modal's window asking the player, one at a time, when nothing else is open (it never replaces what they're
    /// looking at). A few a minute from a module; more than that is a no without asking.
    /// </summary>
    /// <param name="overIts">
    /// They just clicked something in the module's tab in Settings: that steps aside while Modal asks, and comes back
    /// after. Its own pop-up always does.
    /// </param>
    private async Task<bool> ConsentAsync(ModuleViewModel vm, ModuleConsentViewModel consent, bool overIts = false)
    {
        Limit($"consent:{vm.Id}", 5, TimeSpan.FromMinutes(1), "That's more than 5 requests for permission in a minute.");
        await _consentGate.WaitAsync();
        try
        {
            Action? back = null;
            while (true)
            {
                if (overIts || _services.Dialogs.Current is ModulePopupViewModel) back = StepAside(vm);
                if (back is not null || _services.Dialogs.Current is null) break;
                await Task.Delay(200);
            }
            var allowed = await _services.Dialogs.ShowAsync<bool>(consent);
            back?.Invoke();
            return allowed;
        }
        finally
        {
            _consentGate.Release();
        }
    }

    /// <summary>What's open is this module's own pop-up, or its tab in Settings: how to open it again after a question (null: it's something else).</summary>
    private Action? StepAside(ModuleViewModel vm)
    {
        switch (_services.Dialogs.Current)
        {
            case ModulePopupViewModel popup when ReferenceEquals(popup.Module, vm):
                popup.IsAside = true;
                return () =>
                {
                    popup.IsAside = false;
                    if (vm.IsRunning && !popup.IsDropped && _services.Dialogs.Current is null)
                    {
                        _ = ShowPopupAsync(popup);
                        return;
                    }
                    _openPopups.Remove(popup);
                    vm.PopupClosed(popup.Id);
                };
            case ViewModels.Pages.SettingsViewModel settings when ReferenceEquals(settings.SelectedModule, vm):
                return () =>
                {
                    if (_services.Dialogs.Current is not null || _services.Navigator is not MainWindowViewModel main) return;
                    main.OpenSettings("Modules");
                    if (main.Dialog is ViewModels.Pages.SettingsViewModel again && again.Sections.FirstOrDefault(s => ReferenceEquals(s.Module, vm)) is { } its) again.SelectedSection = its;
                };
            default:
                return null;
        }
    }

    private static string Size(long bytes) => bytes >= 1024L * 1024 * 1024
        ? $"{bytes / (1024.0 * 1024 * 1024):0.##} GB"
        : bytes >= 1024 * 1024 ? $"{bytes / (1024.0 * 1024):0.#} MB" : $"{Math.Max(1, bytes / 1024)} KB";

    private long FreeBytes() => new DriveInfo(Path.GetPathRoot(_services.Paths.Root)!).AvailableFreeSpace;

    // ------------------------------------------------------------ "instances.manage"

    private static ModSource SourceFrom(string? text) => text?.ToLowerInvariant() switch
    {
        null or "" or "modrinth" => ModSource.Modrinth,
        "curseforge" => ModSource.CurseForge,
        _ => throw new ModuleException($"\"{ModuleViewModel.Clip(text, 30)}\" isn't a platform: it's \"modrinth\" or \"curseforge\"."),
    };

    private void RequirePlatform(ModSource source)
    {
        if (source == ModSource.CurseForge && !_services.CurseForge.IsAvailable)
            throw new ModuleException("CurseForge needs an API key first (Settings › Mod platforms).");
    }

    private static string? Prop(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static Task<object?> InstalledAsync(InstanceViewModel instance) => Task.Run<object?>(() =>
        ModInstaller.InstalledRecords(instance.Model).Select(r => new
        {
            project = r.ProjectId,
            title = r.Title,
            version = r.VersionName,
            versionId = r.VersionId,
            url = r.WebUrl,
            icon = r.IconUrl,
            source = r.Source.ToString().ToLowerInvariant(),
            type = r.Type.ToString(),
        }).ToList());

    private async Task<object?> AddModAsync(ModuleViewModel vm, InstanceViewModel instance, JsonElement o)
    {
        RequireIdle(instance);
        var source = SourceFrom(Prop(o, "source"));
        RequirePlatform(source);
        var project = Prop(o, "project");
        if (string.IsNullOrWhiteSpace(project) || project.Length > 80) throw new ModuleException("Which project? { project: \"sodium\" }");
        var type = Enum.TryParse<ContentType>(Prop(o, "type") ?? "Mod", ignoreCase: true, out var t) && t is ContentType.Mod or ContentType.ResourcePack or ContentType.Shader
            ? t : throw new ModuleException("It can add a Mod, ResourcePack or Shader.");
        Limit($"mods:{vm.Id}", 30, TimeSpan.FromMinutes(1), "That's more than 30 changes to mods in a minute.");
        var version = Prop(o, "version");
        if (type == ContentType.Mod)
        {
            // A mod is a program that runs with the game: added only when the player says so, like a modpack.
            IModProvider provider = source == ModSource.CurseForge ? _services.CurseForge : _services.Modrinth;
            var info = await Task.Run(() => provider.GetProjectAsync(project, CancellationToken.None));
            await Core.Security.MalwareGuard.RequireAsync(source, info.ProjectId, CancellationToken.None); // (never even asked about)
            var allowed = await ConsentAsync(vm, new ModuleConsentViewModel(vm, new(LucideIconKind.Plus, BlockArt.For(instance), What: BlockArt.FromUrl(info.IconUrl, BlockArt.For(info.Title))), $"Add {info.Title} to {instance.Name}?",
                "A mod from " + (source == ModSource.CurseForge ? "CurseForge" : "Modrinth") + ", with the mods it needs. Mods run as programs on your PC whenever the game starts.",
                new[]
                {
                    new ModuleConsentDetail("Mod", info.Title),
                    new ModuleConsentDetail("Into", instance.Name),
                    new ModuleConsentDetail("Version", version ?? "The newest that fits"),
                    new ModuleConsentDetail("Page", info.WebUrl),
                }, "Add mod", warning: "Only allow mods you trust."));
            if (!allowed)
            {
                vm.AddLog($"You said no to {info.Title}");
                return new { title = info.Title, added = new List<string>(), refused = true };
            }
            RequireIdle(instance);
        }
        var result = await Task.Run(() => _services.ModInstaller.InstallAsync(source, project, instance.Model, type, null, null, CancellationToken.None, version));
        instance.Refresh();
        _services.InstanceStore.NotifyChanged();
        var title = result.Installed.FirstOrDefault()?.Title ?? project;
        vm.AddLog($"Added {title} to {instance.Name}");
        Toasts.Info($"{vm.Name} added {title} to {instance.Name}");
        return new { title, added = result.Installed.Select(r => r.Title).ToList(), needsManualDownload = result.NeedsManualDownload.Select(m => m.Title).ToList(), madeForOtherVersion = result.MadeForOtherVersion };
    }

    private async Task<object?> UpdateModAsync(ModuleViewModel vm, InstanceViewModel instance, string project)
    {
        RequireIdle(instance);
        var record = (await Task.Run(() => ModInstaller.InstalledRecords(instance.Model)))
            .FirstOrDefault(r => r.ProjectId == project || r.Title.Equals(project, StringComparison.OrdinalIgnoreCase))
            ?? throw new ModuleException($"{instance.Name} has no \"{ModuleViewModel.Clip(project, 40)}\" that Modal installed.");
        if (record.Type is not (ContentType.Mod or ContentType.ResourcePack or ContentType.Shader))
            throw new ModuleException($"{record.Title} isn't something that can be updated this way.");
        RequirePlatform(record.Source);
        Limit($"mods:{vm.Id}", 30, TimeSpan.FromMinutes(1), "That's more than 30 changes to mods in a minute.");
        IModProvider provider = record.Source == ModSource.CurseForge ? _services.CurseForge : _services.Modrinth;
        var config = instance.Model.Config;
        var best = await Task.Run(() => provider.GetBestFileAsync(record.ProjectId, config.GameVersion, config.Loader, record.Type, CancellationToken.None));
        if (best is null || best.VersionId == record.VersionId) return new { title = record.Title, updated = false, version = record.VersionName };
        await Task.Run(() => _services.ModInstaller.InstallAsync(record.Source, record.ProjectId, instance.Model, record.Type, null, null, CancellationToken.None, best.VersionId));
        instance.Refresh();
        _services.InstanceStore.NotifyChanged();
        vm.AddLog($"Updated {record.Title} in {instance.Name} to {best.VersionName}");
        Toasts.Info($"{vm.Name} updated {record.Title}", $"{instance.Name}: {best.VersionName}");
        return new { title = record.Title, updated = true, version = best.VersionName };
    }

    private async Task<object?> UpdateModpackAsync(ModuleViewModel vm, InstanceViewModel instance)
    {
        RequireIdle(instance);
        if (!ModpackService.IsIsolated(instance)) throw new ModuleException($"{instance.Name} wasn't made from a modpack.");
        Limit($"packs:{vm.Id}", 3, TimeSpan.FromMinutes(5), "That's more than 3 modpack updates in 5 minutes.");
        var versions = await _services.Modpacks.VersionsAsync(instance);
        // The newest release; a pack with only betas, its newest
        var newest = versions.FirstOrDefault(v => v.Channel.Equals("release", StringComparison.OrdinalIgnoreCase)) ?? versions.FirstOrDefault();
        if (newest is null || newest.Id == instance.Model.Config.ModpackVersionId) return new { updated = false, version = newest?.VersionNumber ?? newest?.Name };
        vm.AddLog($"Updating {instance.Name} to {newest.VersionNumber ?? newest.Name}");
        var ok = await _services.Modpacks.UpdateAsync(instance, newest);
        return new { updated = ok, version = newest.VersionNumber ?? newest.Name };
    }

    private void Rename(ModuleViewModel vm, InstanceViewModel instance, string name)
    {
        name = ModuleViewModel.Clip(name, 200);
        if (name.Length is 0 or > 60) throw new ModuleException("An instance's name is 1 to 60 characters.");
        LimitLook(vm, instance);
        var old = instance.Name;
        instance.Model.Config.Name = name;
        _services.Instances.Save(instance.Model);
        instance.Refresh();
        _services.InstanceStore.NotifyChanged();
        vm.AddLog($"Renamed {old} to {name}");
        Toasts.Info($"{vm.Name} renamed {old}", $"It's now {name}.");
    }

    private void SetIcon(ModuleViewModel vm, InstanceViewModel instance, string icon)
    {
        var kind = ModuleViewModel.IconFor(icon);
        if (kind == LucideIconKind.Package && !icon.Equals("package", StringComparison.OrdinalIgnoreCase)) throw new ModuleException($"Modal has no icon called \"{ModuleViewModel.Clip(icon, 30)}\".");
        LimitLook(vm, instance);
        instance.Model.ClearIconImage();
        instance.Model.Config.Icon = kind.ToString();
        _services.Instances.Save(instance.Model);
        instance.ReloadIcon();
        instance.Refresh();
        _services.InstanceStore.NotifyChanged();
        vm.AddLog($"Changed {instance.Name}'s icon");
    }

    private void SetWindowSize(ModuleViewModel vm, InstanceViewModel instance, double width, double height)
    {
        if (!(width is >= 640 and <= 3840) || !(height is >= 480 and <= 2160)) throw new ModuleException("A game window is 640 to 3840 wide and 480 to 2160 high.");
        Limit($"window:{vm.Id}", 10, TimeSpan.FromMinutes(1), "That's more than 10 window sizes in a minute.");
        instance.Model.Config.WindowWidth = (int)width;
        instance.Model.Config.WindowHeight = (int)height;
        _services.Instances.Save(instance.Model);
        instance.Refresh();
        vm.AddLog($"Set {instance.Name}'s game window to {(int)width} × {(int)height}");
    }

    private void ClearWindowSize(ModuleViewModel vm, InstanceViewModel instance)
    {
        Limit($"window:{vm.Id}", 10, TimeSpan.FromMinutes(1), "That's more than 10 window sizes in a minute.");
        instance.Model.Config.WindowWidth = null;
        instance.Model.Config.WindowHeight = null;
        _services.Instances.Save(instance.Model);
        instance.Refresh();
        vm.AddLog($"Set {instance.Name}'s game window to Modal's default");
    }

    // ------------------------------------------------------------ "instances.add"

    private async Task<object?> AddModpackAsync(ModuleViewModel vm, JsonElement o)
    {
        var source = SourceFrom(Prop(o, "source"));
        RequirePlatform(source);
        var project = Prop(o, "project");
        if (string.IsNullOrWhiteSpace(project) || project.Length > 80) throw new ModuleException("Which modpack? { project: \"fabulously-optimized\" }");
        Limit($"packadd:{vm.Id}", 5, TimeSpan.FromMinutes(1), "That's more than 5 modpacks asked for in a minute.");
        var (plan, icon) = await _services.Modpacks.PrepareAsync(source, project, Prop(o, "version"));
        try
        {
            await ModpackInstaller.RequireCleanAsync(plan, CancellationToken.None);
        }
        catch (Core.Security.MalwareBlockedException)
        {
            try { File.Delete(plan.Archive); } catch (IOException) { }
            throw;
        }
        var archive = new FileInfo(plan.Archive).Length;
        var total = archive + plan.Files.Where(f => !f.Optional).Sum(f => f.Size);
        var free = FreeBytes();
        void Forget()
        {
            try { File.Delete(plan.Archive); } catch (IOException) { }
        }
        if (ModuleModpackRule.Refusal(total, free) is { } refusal)
        {
            Forget();
            vm.AddLog($"{plan.Title} refused: {refusal}");
            Toasts.Warning($"{vm.Name} asked to add {plan.Title}", $"Turned down: {refusal}");
            return new { added = false, reason = refusal };
        }
        var loader = plan.Loader == LoaderType.Vanilla ? "Minecraft" : LoaderInfo.DisplayName(plan.Loader);
        var allowed = await ConsentAsync(vm, new ModuleConsentViewModel(vm, new(LucideIconKind.Plus, BlockArt.FromUrl(icon, BlockArt.For(plan.Title)), AskAct.New), $"Add {plan.Title}?",
            "It would be added to your Instances page as a new instance, from " + (source == ModSource.CurseForge ? "CurseForge." : "Modrinth."),
            new[]
            {
                new ModuleConsentDetail("Modpack", $"{plan.Title} {plan.VersionName}".Trim()),
                new ModuleConsentDetail("Runs on", $"{loader} {plan.GameVersion}"),
                new ModuleConsentDetail("Mods and files", plan.Files.Count.ToString()),
                new ModuleConsentDetail("Download size", Size(total)),
                new ModuleConsentDetail("Free on this PC", Size(free)),
            }, "Add it"));
        if (!allowed)
        {
            Forget();
            vm.AddLog($"You said no to {plan.Title}");
            return new { added = false, reason = "You said no." };
        }
        vm.AddLog($"Adding {plan.Title}");
        var instance = await _services.Modpacks.InstallPlanAsync(plan, icon);
        if (instance is not null) Include(vm, instance);
        return new { added = instance is not null, id = instance?.Id };
    }

    // ------------------------------------------------------------ "instances.delete"

    private async Task<object?> DeleteAsync(ModuleViewModel vm, InstanceViewModel instance)
    {
        RequireIdle(instance);
        Limit($"delete:{vm.Id}", 1, TimeSpan.FromMinutes(1), "It can ask to delete one instance a minute.");
        var allowed = await ConsentAsync(vm, new ModuleConsentViewModel(vm, new(LucideIconKind.Trash2, BlockArt.For(instance), AskAct.Break), $"Delete {instance.Name}?",
            "This permanently deletes the instance, including its worlds, mods and settings. This can't be undone.",
            new[] { new ModuleConsentDetail("Instance", $"{instance.Name} · {instance.Subtitle}") }, "Delete instance", isDanger: true));
        if (!allowed) return new { deleted = false };
        RequireIdle(instance);
        // The handover may wait on a launch's sync gate. Mark the instance busy for that window so Play can't start
        // into one that's about to be deleted, and bail out if a launch got through before the flag was set.
        instance.IsDeleting = true;
        try
        {
            var heir = await _services.Sync.HandOverBeforeDeleteAsync(instance);
            if (instance.IsGameBusy) throw new ModuleException($"{instance.Name} is busy: close the game first.");
            _services.Instances.Delete(instance.Model);
            _services.InstanceStore.Remove(instance);
            if (_services.Navigator is MainWindowViewModel { CurrentPage: ViewModels.Pages.InstanceDetailViewModel detail } main && ReferenceEquals(detail.Instance, instance)) main.OpenLibrary();
            vm.AddLog($"Deleted {instance.Name}");
            Toasts.Success($"{vm.Name} deleted {instance.Name}", heir is null ? null : $"Sync now uses {heir}, which keeps the shared worlds and settings.");
            return new { deleted = true };
        }
        finally
        {
            instance.IsDeleting = false;
        }
    }

    // ------------------------------------------------------------ "logs"

    private static Task<object?> LogsListAsync(InstanceViewModel instance)
    {
        var game = instance.Model.GameDirectory;
        return Task.Run<object?>(() => ModuleFiles.ListLogs(game).Select(l => new { name = l.Name, size = l.Size, modified = l.Modified.ToString("o") }).ToList());
    }

    private static Task<object?> LogReadAsync(InstanceViewModel instance, string name)
    {
        var game = instance.Model.GameDirectory;
        return Task.Run<object?>(() => (object)new { name, text = ModuleFiles.ReadLog(game, name) });
    }

    // ------------------------------------------------------------ "sidebar.edit"

    /// <summary>What modules have the sidebar say: a line of its own each, above Settings (a few at most).</summary>
    public System.Collections.ObjectModel.ObservableCollection<ModuleSidebarLine> SidebarLines { get; } = new();

    /// <summary>Modules' own pages under another name for now: page key → (module, name).</summary>
    public Dictionary<string, (string Module, string Label)> SidebarLabels { get; } = new();

    public event Action? SidebarLabelsChanged;

    private void SetSidebarLine(ModuleViewModel vm, JsonElement o)
    {
        // (Often, from a running total: going over the limit just leaves the last one showing)
        if (!_limits.TryGetValue($"line:{vm.Id}", out var limit)) _limits[$"line:{vm.Id}"] = limit = new ModuleViewModel.Limiter(30, TimeSpan.FromMinutes(1));
        if (limit.Take() != ModuleViewModel.Limiter.Result.Yes) return;
        var existing = SidebarLines.FirstOrDefault(l => l.ModuleId == vm.Id && l.Task is null);
        var title = Prop(o, "title");
        if (string.IsNullOrWhiteSpace(title))
        {
            if (existing is not null) SidebarLines.Remove(existing);
            return;
        }
        double? progress = o.TryGetProperty("progress", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetDouble(out var d) && double.IsFinite(d) ? Math.Clamp(d, 0, 1) : null;
        var line = new ModuleSidebarLine(vm.Id, vm.Name, ModuleViewModel.Clip(title, 40), ModuleViewModel.Clip(Prop(o, "text") ?? "", 60), ModuleViewModel.IconFor(Prop(o, "icon") ?? vm.IconName), progress);
        if (existing is not null) SidebarLines[SidebarLines.IndexOf(existing)] = line;
        else if (SidebarLines.Count < 4) SidebarLines.Add(line);
    }

    /// <summary>Its own page's name, for now. Everything else in the sidebar is Modal's, and stays as it is.</summary>
    private void SetSidebarLabel(ModuleViewModel vm, string page, string? label)
    {
        if (page is not "self") throw new ModuleException("Modal's pages keep their names in the sidebar. It can change its own (\"self\").");
        var key = "module:" + vm.Id;
        Limit($"label:{vm.Id}", 30, TimeSpan.FromMinutes(1), "That's more than 30 changes to the sidebar in a minute.");
        if (string.IsNullOrWhiteSpace(label)) SidebarLabels.Remove(key);
        else SidebarLabels[key] = (vm.Id, CheckLabel(key, ModuleViewModel.Clip(label, 24)));
        SidebarLabelsChanged?.Invoke();
    }

    /// <summary>What Modal's own pages are called in the sidebar.</summary>
    private static readonly string[] PageNames = { "Home", "Instances", "Discover", "Skins", "Screenshots", "My servers", "Settings" };

    /// <summary>A name that can be read, and that no other page has.</summary>
    private string CheckLabel(string key, string label)
    {
        if (!label.Any(char.IsLetterOrDigit)) throw new ModuleException("A page's name needs a letter or a number in it.");
        var taken = PageNames.SelectMany(n => new[] { n, Translation.Text(n) ?? n }).Concat(SidebarLabels.Where(l => l.Key != key).Select(l => l.Value.Label));
        if (taken.Contains(label, StringComparer.CurrentCultureIgnoreCase)) throw new ModuleException($"Another page is already called \"{label}\".");
        return label;
    }

    /// <summary>A module stopped: what it had the sidebar say goes with it.</summary>
    private void ClearSidebar(ModuleViewModel vm)
    {
        foreach (var line in SidebarLines.Where(l => l.ModuleId == vm.Id).ToList()) SidebarLines.Remove(line);
        var mine = SidebarLabels.Where(l => l.Value.Module == vm.Id).Select(l => l.Key).ToList();
        foreach (var key in mine) SidebarLabels.Remove(key);
        if (mine.Count > 0) SidebarLabelsChanged?.Invoke();
    }

    // ------------------------------------------------------------ "instances.unsafe": each thing asked about, in red

    private const string RedWarning = "This can run programs on your PC, outside Modal's protection. Only allow it if you completely trust who made this module.";
    private const long MaxUnsafeDownload = 2L * 1024 * 1024 * 1024;

    /// <summary>Only https, only the sites it listed (and the player agreed to).</summary>
    private Uri SiteUrl(ModuleViewModel vm, string url)
    {
        if (!vm.Has("network") || !IsNetworkAgreed(vm.Id)) throw new ModuleException("It needs the internet allowed, and agreed to, to download anything.");
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length > 0 || !uri.IsDefaultPort)
            throw new ModuleException($"\"{ModuleViewModel.Clip(url, 80)}\" isn't an https:// address.");
        if (!vm.Manifest.Network.Contains(uri.IdnHost, StringComparer.OrdinalIgnoreCase))
            throw new ModuleException($"{uri.IdnHost} isn't one of the sites in its module.json ({vm.Hosts}).");
        return uri;
    }

    /// <summary>Downloads to a temporary file first, so the window can say exactly what it would be adding.</summary>
    private static async Task<(string Path, long Size, string Sha256)> DownloadForConsentAsync(Uri uri)
    {
        var path = Path.Combine(Path.GetTempPath(), "modal-module-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var response = await Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead);
            if (!response.IsSuccessStatusCode) throw new ModuleException($"{uri.IdnHost} answered with an error ({(int)response.StatusCode}).");
            await using var from = await response.Content.ReadAsStreamAsync();
            await using var to = File.Create(path);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = await from.ReadAsync(buffer)) > 0)
            {
                total += read;
                if (total > MaxUnsafeDownload) throw new ModuleException("It's bigger than 2 GB.");
                sha.AppendData(buffer, 0, read);
                await to.WriteAsync(buffer.AsMemory(0, read));
            }
            return (path, total, Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant());
        }
        catch
        {
            try { File.Delete(path); } catch (IOException) { }
            throw;
        }
    }

    private async Task<object?> UnsafeAddFileAsync(ModuleViewModel vm, InstanceViewModel instance, string path, string url)
    {
        RequireIdle(instance);
        var target = ModuleFiles.ResolveAny(instance.Model.GameDirectory, path);
        var uri = SiteUrl(vm, url);
        Limit($"unsafe:{vm.Id}", 10, TimeSpan.FromMinutes(1), "That's more than 10 files in a minute.");
        var (temp, size, sha) = await DownloadForConsentAsync(uri);
        try
        {
            var details = new List<ModuleConsentDetail>
            {
                new("Into", instance.Name),
                new("File", path.Replace('\\', '/').Trim('/')),
                new("From", uri.ToString()),
                new("Size", Size(size)),
                new("SHA-256", sha),
            };
            if (File.Exists(target)) details.Add(new("Replaces", "The file already there."));
            var allowed = await ConsentAsync(vm, new ModuleConsentViewModel(vm, new(LucideIconKind.FileText, BlockArt.For(instance)), $"Add this file to {instance.Name}?",
                "A file from outside Modrinth and CurseForge. Modal hasn't checked it.", details, "Add file", isDanger: true, warning: RedWarning));
            if (!allowed) return new { added = false };
            RequireIdle(instance);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Move(temp, target, overwrite: true);
            instance.Refresh();
            _services.InstanceStore.NotifyChanged();
            vm.AddLog($"Added {path} to {instance.Name} (SHA-256 {sha})");
            Toasts.Info($"{vm.Name} added a file to {instance.Name}", Path.GetFileName(target));
            return new { added = true, sha256 = sha };
        }
        finally
        {
            try { File.Delete(temp); } catch (IOException) { }
        }
    }

    private async Task<object?> UnsafeRemoveFileAsync(ModuleViewModel vm, InstanceViewModel instance, string path)
    {
        RequireIdle(instance);
        var target = ModuleFiles.ResolveAny(instance.Model.GameDirectory, path);
        if (!File.Exists(target)) throw new ModuleException($"There's no {ModuleViewModel.Clip(path, 60)} in that instance.");
        var allowed = await ConsentAsync(vm, new ModuleConsentViewModel(vm, new(LucideIconKind.Trash2, BlockArt.For(instance)), $"Remove this file from {instance.Name}?",
            "It's deleted from the instance. This can't be undone.",
            new[] { new ModuleConsentDetail("From", instance.Name), new ModuleConsentDetail("File", path), new ModuleConsentDetail("Size", Size(new FileInfo(target).Length)) },
            "Remove file", isDanger: true));
        if (!allowed) return new { removed = false };
        File.Delete(target);
        instance.Refresh();
        _services.InstanceStore.NotifyChanged();
        vm.AddLog($"Removed {path} from {instance.Name}");
        return new { removed = true };
    }

    private async Task<object?> UnsafeAddModpackAsync(ModuleViewModel vm, string url)
    {
        var uri = SiteUrl(vm, url);
        if (!uri.AbsolutePath.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase)) throw new ModuleException("That address isn't a .mrpack file.");
        Limit($"unsafe:{vm.Id}", 10, TimeSpan.FromMinutes(1), "That's more than 10 files in a minute.");
        var (temp, size, sha) = await DownloadForConsentAsync(uri);
        var pack = Path.ChangeExtension(temp, ".mrpack");
        File.Move(temp, pack);
        try
        {
            var allowed = await ConsentAsync(vm, new ModuleConsentViewModel(vm, new(LucideIconKind.Plus, AskPicture.Modpack, AskAct.New), "Add this modpack?", "A modpack from outside Modrinth and CurseForge. Modal hasn't checked it, or what it would download.",
                new[] { new ModuleConsentDetail("From", uri.ToString()), new ModuleConsentDetail("Size", Size(size)), new ModuleConsentDetail("SHA-256", sha) },
                "Add modpack", isDanger: true, warning: RedWarning));
            if (!allowed) return new { added = false };
            var instance = await _services.Modpacks.ImportAsync(pack);
            return new { added = instance is not null, id = instance?.Id };
        }
        finally
        {
            try { File.Delete(pack); } catch (IOException) { }
        }
    }

    private async Task<object?> UnsafeSetJvmAsync(ModuleViewModel vm, InstanceViewModel instance, string arguments)
    {
        RequireIdle(instance);
        if (arguments.Length > 4000 || arguments.Any(c => c is '\n' or '\r')) throw new ModuleException("Java arguments are one line, at most 4000 characters.");
        var allowed = await ConsentAsync(vm, new ModuleConsentViewModel(vm, new(LucideIconKind.Coffee, BlockArt.For(instance)), $"Change {instance.Name}'s Java arguments?",
            "These are passed to Java every time this instance starts.",
            new[]
            {
                new ModuleConsentDetail("Now", instance.Model.Config.JvmArguments is { Length: > 0 } now ? now : "The default"),
                new ModuleConsentDetail("Change to", arguments.Length > 0 ? arguments : "The default"),
            }, "Change them", isDanger: true, warning: RedWarning));
        if (!allowed) return new { changed = false };
        instance.Model.Config.JvmArguments = arguments.Length > 0 ? arguments : null;
        _services.Instances.Save(instance.Model);
        instance.Refresh();
        vm.AddLog($"Changed {instance.Name}'s Java arguments");
        return new { changed = true };
    }

    private async Task<object?> UnsafeSetJavaAsync(ModuleViewModel vm, InstanceViewModel instance, string path)
    {
        RequireIdle(instance);
        var java = path.Length == 0 ? null : ModuleFiles.ResolveJava(path);
        var allowed = await ConsentAsync(vm, new ModuleConsentViewModel(vm, new(LucideIconKind.Coffee, BlockArt.For(instance)), $"Change {instance.Name}'s Java?",
            "This program runs the game every time this instance starts.",
            new[]
            {
                new ModuleConsentDetail("Now", instance.Model.Config.JavaPath ?? "Chosen by Modal"),
                new ModuleConsentDetail("Change to", java ?? "Chosen by Modal"),
            }, "Change it", isDanger: true, warning: RedWarning));
        if (!allowed) return new { changed = false };
        instance.Model.Config.JavaPath = java;
        _services.Instances.Save(instance.Model);
        instance.Refresh();
        vm.AddLog($"Changed {instance.Name}'s Java to {java ?? "Modal's choice"}");
        return new { changed = true };
    }
}

/// <summary>A line a module has the sidebar say ("Today: 1 h 20 min"), with a bar if it wants one, or something it's busy with (<paramref name="Task"/>).</summary>
public sealed record ModuleSidebarLine(string ModuleId, string ModuleName, string Title, string Text, LucideIconKind Icon, double? Progress, int? Task = null)
{
    public bool HasText => Text.Length > 0;
    public bool HasProgress => Progress is not null;
    public double ProgressValue => Progress ?? 0;
    public string Tip => $"From {ModuleName}";
}
