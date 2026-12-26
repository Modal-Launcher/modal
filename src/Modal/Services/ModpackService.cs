using Modal.Core.Instances;
using Modal.Core.Launch;
using Modal.Core.Loaders;
using Modal.Core.Mods;
using Modal.ViewModels;
using Modal.ViewModels.Dialogs;

namespace Modal.Services;

/// <summary>
/// Installs modpacks as new instances (or into one made from the pack before, when the player picks that). The instance shows up straight away (Home, Instances) with its progress,
/// like a game getting ready, and can be cancelled the same way. Several can install at once. UI thread only.
/// </summary>
public sealed class ModpackService
{
    private readonly AppServices _services;
    private readonly ModpackInstaller _installer;

    public ModpackService(AppServices services)
    {
        _services = services;
        _installer = new ModpackInstaller(services.Modrinth, services.Paths.Cache, services.CurseForge);
    }

    /// <summary>Modpacks that already have an instance (so their cards say "Installed").</summary>
    public HashSet<(ModSource, string)> Installed() => _services.InstanceStore.All
        .Where(i => i.Model.Config.ModpackProjectId is not null)
        .Select(i => (i.Model.Config.ModpackSource ?? ModSource.Modrinth, i.Model.Config.ModpackProjectId!))
        .ToHashSet();

    /// <param name="versionId">A specific version (from the Versions tab), or null for the newest release.</param>
    /// <param name="status">Progress while the pack itself downloads, for the button that started it.</param>
    /// <returns>
    /// The instance it's in: a new one, or one made from the pack before that the player picked. Null if it was
    /// cancelled or failed (the player has been told).
    /// </returns>
    public async Task<InstanceViewModel?> InstallAsync(ModSearchHit hit, string? versionId = null, IProgress<string>? status = null)
    {
        ModpackPlan plan;
        try
        {
            await Core.Security.MalwareGuard.RequireAsync(hit.Source, hit.ProjectId, CancellationToken.None);
            if (InstancesOf(hit.Source, hit.ProjectId).Count > 0)
            {
                status?.Report("Finding the newest version");
                var versions = await VersionsAsync(hit.Source, hit.ProjectId);
                var version = versionId is null ? ModpackInstaller.PickForInstall(versions) : versions.FirstOrDefault(v => v.Id == versionId);
                if (version is not null)
                {
                    if (await AskPlaceAsync(hit.Source, hit.ProjectId, hit.Title, hit.IconUrl, version, versions) is not { } place) return null;
                    if (place.Instance is { } into) return await UpdateAsync(into, version) ? into : null;
                    versionId = version.Id;
                }
            }
            plan = await Task.Run(() => hit.Source == ModSource.CurseForge
                ? _installer.PrepareCurseForgeAsync(hit.ProjectId, hit.Title, versionId, status, CancellationToken.None)
                : _installer.PrepareAsync(hit.ProjectId, hit.Title, versionId, status, CancellationToken.None));
        }
        catch (Exception ex)
        {
            if (!MalwareBlockedViewModel.ShowFor(ex, _services, BlockedWork.InstallPack, hit.Title, hit.IconUrl))
                _services.Toasts.Error($"Couldn't install {hit.Title}", Message(ex));
            return null;
        }
        return await InstallPlanAsync(plan, hit.IconUrl);
    }

    /// <summary>The instances made from a pack.</summary>
    private List<InstanceViewModel> InstancesOf(ModSource source, string projectId) => _services.InstanceStore.All
        .Where(i => IsIsolated(i) && SourceOf(i) == source && i.Model.Config.ModpackProjectId == projectId).ToList();

    /// <summary>One question at a time: several packs dropped at once ask one after another.</summary>
    private readonly SemaphoreSlim _asking = new(1);

    /// <summary>
    /// Where a version of a pack goes when there are instances of it on another version: into one of those, or a new
    /// one. Without any it's a new one, unasked. Null when the player cancelled.
    /// </summary>
    private async Task<PackPlace?> AskPlaceAsync(ModSource source, string projectId, string title, string? icon, ProjectVersion version, IReadOnlyList<ProjectVersion> versions)
    {
        await _asking.WaitAsync();
        try
        {
            var others = InstancesOf(source, projectId).Where(i => i.Model.Config.ModpackVersionId != version.Id).ToList();
            return others.Count == 0 ? new PackPlace(null) : await PackPlaceViewModel.ShowAsync(_services, title, icon, version, versions, others);
        }
        finally
        {
            _asking.Release();
        }
    }

    /// <summary>
    /// Installs a <c>.mrpack</c> from this PC (picked, or dropped on the Instances page) as a new instance. A pack
    /// Modrinth knows gets its project's icon and banner, like one installed from Discover, and asks where it goes when
    /// there's an instance of it on another version.
    /// </summary>
    /// <returns>The instance it's in, or null if it was cancelled or failed (the player has been told).</returns>
    public async Task<InstanceViewModel?> ImportAsync(string path)
    {
        ModpackPlan plan;
        ModSearchHit? project;
        try
        {
            (plan, project) = await Task.Run(() => _installer.PrepareFileAsync(path, null, CancellationToken.None));
        }
        catch (Exception ex)
        {
            _services.Toasts.Error($"Couldn't import {Path.GetFileName(path)}", Message(ex));
            return null;
        }
        if (project is not null && InstancesOf(plan.Source, plan.ProjectId).Count > 0 && await VersionsOrNoneAsync(plan.Source, plan.ProjectId) is var versions && versions.FirstOrDefault(v => v.Id == plan.VersionId) is { } version)
        {
            var place = await AskPlaceAsync(plan.Source, plan.ProjectId, project.Title, project.IconUrl, version, versions);
            if (place?.Instance is not null || place is null)
            {
                try { File.Delete(plan.Archive); } catch { /* Modal's own copy in the cache, cleared some other time */ }
                return place?.Instance is { } into && await UpdateAsync(into, version) ? into : null;
            }
        }
        return await InstallPlanAsync(plan, project?.IconUrl);
    }

    /// <summary>
    /// A pack from its platform, read but not installed (for a module's consent window): its archive is downloaded, the
    /// files it would fetch are only listed. Throws when it can't be found.
    /// </summary>
    internal async Task<(ModpackPlan Plan, string? IconUrl)> PrepareAsync(ModSource source, string project, string? versionId)
    {
        IModProvider provider = source == ModSource.CurseForge ? _services.CurseForge : _services.Modrinth;
        var found = await Task.Run(() => provider.GetProjectAsync(project));
        var plan = await Task.Run(() => source == ModSource.CurseForge
            ? _installer.PrepareCurseForgeAsync(found.ProjectId, found.Title, versionId, null, CancellationToken.None)
            : _installer.PrepareAsync(found.ProjectId, found.Title, versionId, null, CancellationToken.None));
        return (plan, found.IconUrl);
    }

    internal async Task<InstanceViewModel?> InstallPlanAsync(ModpackPlan plan, string? iconUrl)
    {
        // Malware in it: not even the instance is made
        try
        {
            await ModpackInstaller.RequireCleanAsync(plan, CancellationToken.None);
        }
        catch (Exception ex)
        {
            try { File.Delete(plan.Archive); } catch { /* Modal's own copy in the cache, cleared some other time */ }
            var work = plan.ProjectId.Length > 0 ? BlockedWork.InstallPack : BlockedWork.Import;
            if (!MalwareBlockedViewModel.ShowFor(ex, _services, work, plan.Title, iconUrl)) _services.Toasts.Error($"Couldn't install {plan.Title}", Message(ex));
            return null;
        }
        // A draft until it's whole: one left half installed when Modal closed isn't listed as a finished pack, but cleared away.
        using var draft = _services.Instances.Draft(new InstanceConfig
        {
            Name = UniqueName(plan.Title),
            GameVersion = plan.GameVersion,
            Loader = plan.Loader,
            LoaderVersion = plan.Loader == LoaderType.Vanilla ? null : plan.LoaderVersion,
        });
        var instance = draft.Instance;
        // A pack from a file Modrinth doesn't know has no project to remember.
        if (plan.ProjectId.Length > 0)
        {
            instance.Config.ModpackProjectId = plan.ProjectId;
            instance.Config.ModpackVersionId = plan.VersionId;
            instance.Config.VersionLabel = plan.VersionName;
            instance.Config.ModpackSource = plan.Source == ModSource.Modrinth ? null : plan.Source;
            var (looked, banner) = await FindBannerAsync(plan.Source, plan.ProjectId);
            if (looked) instance.Config.ModpackBannerUrl = banner ?? "";
        }
        await UseProjectIconAsync(instance, iconUrl);
        _services.Instances.Save(instance);
        var vm = _services.InstanceStore.Add(instance);

        using var cts = new CancellationTokenSource();
        vm.PrepareCancellation = cts;
        vm.State = InstanceState.Preparing;
        var mods = plan.Files.Count(f => f.Path.StartsWith("mods/", StringComparison.OrdinalIgnoreCase));
        var detail = mods > 0 ? $"{mods} mods" : $"{plan.Files.Count} files";
        vm.Report(new LaunchProgress($"Installing {plan.Title}", 0, detail));
        try
        {
            var progress = new Progress<(string Stage, double? Fraction)>(p => vm.Report(new LaunchProgress(p.Stage, p.Fraction, detail)));
            await Task.Run(() => _installer.InstallAsync(plan, instance, progress, cts.Token));
            // Isolated: which files are the pack's, so updating it later leaves everything else alone.
            ModpackInstaller.SaveOwnedFiles(instance, plan);
            draft.Keep();
            vm.State = InstanceState.Idle;
            vm.Refresh();
            var loader = plan.Loader == LoaderType.Vanilla ? "Minecraft" : LoaderInfo.DisplayName(plan.Loader);
            if (plan.Blocked is { Count: > 0 } blocked)
            {
                // Their authors only allow CurseForge's own site to hand them out: the player adds them by hand.
                // The button opens each file's CurseForge page, like single installs do, and the folder they go in.
                var names = string.Join(", ", blocked.Take(4).Select(b => b.Title)) + (blocked.Count > 4 ? $" and {blocked.Count - 4} more" : "");
                var folders = blocked.Select(b => b.Folder).Distinct().ToList();
                var where = folders.Count == 1 ? $"the instance's {folders[0]} folder" : "the instance's folders";
                _services.Toasts.Show(ToastKind.Warning, $"Installed {plan.Title}, but {blocked.Count} {(blocked.Count == 1 ? "file needs" : "files need")} downloading by hand",
                    $"{names}: their authors only allow downloads from CurseForge's website. Download {(blocked.Count == 1 ? "it" : "them")} from {(blocked.Count == 1 ? "its page" : "their pages")} and put {(blocked.Count == 1 ? "it" : "them")} in {where}.",
                    blocked.Count == 1 ? "Open page" : "Open pages", () =>
                    {
                        foreach (var file in blocked) Platform.OpenUrl(file.WebUrl);
                        foreach (var folder in folders)
                        {
                            var path = Path.Combine(instance.GameDirectory, folder);
                            Directory.CreateDirectory(path);
                            Platform.OpenFolder(path);
                        }
                    });
            }
            else
            {
                _services.Toasts.Show(ToastKind.Success, $"Installed {plan.Title}", $"{loader} {plan.GameVersion} · {detail}. Ready to play.",
                    "Play", () => _ = vm.PlayCommand.ExecuteAsync(null));
            }
            return vm;
        }
        catch (Exception ex)
        {
            // A half-installed pack is no use: take the instance away again.
            vm.State = InstanceState.Idle;
            _services.InstanceStore.Remove(vm);
            draft.Dispose(); // (its files go; any still in use, the next time Modal starts)
            if (ex is OperationCanceledException) _services.Toasts.Info($"Stopped installing {plan.Title}");
            else if (!MalwareBlockedViewModel.ShowFor(ex, _services, BlockedWork.InstallPack, plan.Title, iconUrl)) _services.Toasts.Error($"Couldn't install {plan.Title}", Message(ex));
            return null;
        }
        finally
        {
            vm.PrepareCancellation = null;
        }
    }

    /// <summary>
    /// The banner of the modpack an instance came from (see <see cref="Instance"/>'s ModpackBannerUrl), looked up once
    /// for instances installed before banners were kept. Null when it isn't a modpack or the pack has no pictures.
    /// </summary>
    public async Task<string?> BannerAsync(InstanceViewModel vm)
    {
        var config = vm.Model.Config;
        if (config.ModpackProjectId is not { } projectId) return null;
        if (config.ModpackBannerUrl is { } known) return known.Length > 0 ? known : null;
        var (looked, found) = await FindBannerAsync(config.ModpackSource ?? ModSource.Modrinth, projectId);
        if (!looked) return null; // offline: try again another time
        config.ModpackBannerUrl = found ?? "";
        // Deleted while this was looked up: saving would make its folder again
        if (_services.InstanceStore.All.Contains(vm) && !vm.IsDeleting) _services.Instances.Save(vm.Model);
        return found;
    }

    /// <summary>
    /// The project's banner: its featured gallery picture, else its first one (what modrinth.com's own cards show),
    /// full size, or null when it has none. Looked is false when the project couldn't be reached.
    /// </summary>
    private async Task<(bool Looked, string? Url)> FindBannerAsync(ModSource source, string projectId)
    {
        try
        {
            IProjectDetailsProvider provider = source == ModSource.CurseForge ? _services.CurseForge : _services.Modrinth;
            var details = await Task.Run(() => provider.GetDetailsAsync(projectId, ContentType.Modpack));
            return (true, details.Gallery.FirstOrDefault()?.Url); // Modrinth lists the featured picture first
        }
        catch
        {
            return (false, null);
        }
    }

    /// <summary>The modpack's icon from its platform becomes the instance's picture (if it can be shown).</summary>
    private static async Task UseProjectIconAsync(Instance instance, string? url)
    {
        if (url is null) return;
        try
        {
            var bytes = await Core.Net.ModalHttp.Client.GetByteArrayAsync(url);
            using (var check = new MemoryStream(bytes)) Avalonia.Media.Imaging.Bitmap.DecodeToWidth(check, 64).Dispose();
            var ext = Path.GetExtension(new Uri(url).AbsolutePath).ToLowerInvariant();
            instance.SetIconImage(bytes, ext is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" ? ext : ".png");
        }
        catch
        {
            // SVG or unreachable: the built-in icon it is
        }
    }

    // ------------------------------------------------------------ Isolated: updating an instance's modpack

    /// <summary>An instance made from a Modrinth or CurseForge modpack: Isolated (its pack can be updated on its own).</summary>
    public static bool IsIsolated(InstanceViewModel vm) => vm.Model.Config.ModpackProjectId is { Length: > 0 };

    private static ModSource SourceOf(InstanceViewModel vm) => vm.Model.Config.ModpackSource ?? ModSource.Modrinth;

    /// <summary>Versions of a pack read while choosing one (each downloaded once), by instance and version.</summary>
    private readonly Dictionary<(string Instance, string Version), Task<ModpackPlan>> _plans = new();

    /// <summary>The pack's versions, newest first.</summary>
    public Task<IReadOnlyList<ProjectVersion>> VersionsAsync(InstanceViewModel vm) => VersionsAsync(SourceOf(vm), vm.Model.Config.ModpackProjectId!);

    private async Task<IReadOnlyList<ProjectVersion>> VersionsAsync(ModSource source, string projectId) => source == ModSource.CurseForge
        ? await Task.Run(() => _services.CurseForge.GetVersionsAsync(projectId))
        : await Task.Run(() => _services.Modrinth.GetVersionsAsync(projectId));

    /// <summary>The pack's versions, or none when they can't be looked up (its file is installed as a new instance then).</summary>
    private async Task<IReadOnlyList<ProjectVersion>> VersionsOrNoneAsync(ModSource source, string projectId)
    {
        try
        {
            return await VersionsAsync(source, projectId);
        }
        catch (Exception ex) when (ex is ModPlatformException or HttpRequestException)
        {
            return Array.Empty<ProjectVersion>();
        }
    }

    private Task<ModpackPlan> PlanAsync(InstanceViewModel vm, string versionId)
    {
        var key = (vm.Id, versionId);
        if (_plans.TryGetValue(key, out var known) && !known.IsFaulted && !known.IsCanceled) return known;
        var config = vm.Model.Config;
        var plan = Task.Run(() => _installer.PrepareVersionAsync(SourceOf(vm), config.ModpackProjectId!, vm.Name, versionId, CancellationToken.None));
        _plans[key] = plan;
        return plan;
    }

    /// <summary>What updating to a version changes (null when Modal doesn't know which version is installed).</summary>
    public async Task<ModpackChanges?> ChangesAsync(InstanceViewModel vm, string versionId)
    {
        if (vm.Model.Config.ModpackVersionId is not { Length: > 0 } installed) return null;
        var from = PlanAsync(vm, installed);
        var to = PlanAsync(vm, versionId);
        await Task.WhenAll(from, to);
        return await Task.Run(() => _installer.CompareAsync(from.Result, to.Result, CancellationToken.None));
    }

    /// <summary>
    /// Moves the instance to a version of its pack. Only the pack's own files change; it shows its progress like a game
    /// getting ready. Returns whether it worked (the player has been told either way).
    /// </summary>
    public async Task<bool> UpdateAsync(InstanceViewModel vm, ProjectVersion version)
    {
        if (!_services.VersionPicker.CanChange(vm)) return false;
        if (version.GameVersions.Count > 0 && !version.GameVersions.Contains(vm.Model.Config.GameVersion))
            return await _services.VersionPicker.UpdateOnOtherGameAsync(vm, version);
        var name = vm.Name;
        var versionName = version.VersionNumber ?? version.Name;
        using var cts = new CancellationTokenSource();
        vm.PrepareCancellation = cts;
        vm.State = InstanceState.Preparing;
        vm.Report(new LaunchProgress($"Getting {name} {versionName}"));
        try
        {
            var installedId = vm.Model.Config.ModpackVersionId;
            ModpackPlan? installed = null;
            if (installedId is { Length: > 0 })
            {
                try
                {
                    installed = await PlanAsync(vm, installedId);
                }
                catch (ModPlatformException)
                {
                    // that version is gone from the platform: only what was remembered as the pack's is replaced
                }
            }
            var target = await PlanAsync(vm, version.Id);
            var progress = new Progress<(string Stage, double? Fraction)>(p => vm.Report(new LaunchProgress(p.Stage, p.Fraction)));
            await Task.Run(() => _installer.UpdateAsync(installed, target, vm.Model, progress, cts.Token));
            vm.Model.Config.VersionLabel = target.VersionName;
            _services.Instances.Save(vm.Model);
            ForgetPlans(vm);
            vm.State = InstanceState.Idle;
            vm.Refresh();
            _services.InstanceStore.NotifyChanged();
            _services.Toasts.Show(ToastKind.Success, $"Updated {name} to {versionName}",
                "Only the pack's own files changed: what you added is as you left it.", "Play", () => _ = vm.PlayCommand.ExecuteAsync(null));
            return true;
        }
        catch (Exception ex)
        {
            ForgetPlans(vm); // their downloads were used up: the next try gets them again
            vm.State = InstanceState.Idle;
            vm.Refresh();
            if (ex is OperationCanceledException) _services.Toasts.Info($"Stopped updating {name}");
            else if (!MalwareBlockedViewModel.ShowFor(ex, _services, BlockedWork.UpdatePack, name, Controls.Scenes.BlockArt.For(vm))) _services.Toasts.Error($"Couldn't update {name}", Message(ex));
            return false;
        }
        finally
        {
            vm.PrepareCancellation = null;
        }
    }

    /// <summary>
    /// Installs a version of the instance's pack beside the one in use (the version picker's download button), its own
    /// files in its own place. Returns the prepared version (not added yet), or throws.
    /// </summary>
    internal async Task<(Instance Prepared, string Label)> InstallVersionBesideAsync(InstanceViewModel vm, ProjectVersion version,
        IProgress<(string Stage, double? Fraction)> progress, CancellationToken ct)
    {
        var plan = await PlanAsync(vm, version.Id);
        var key = InstanceVersions.KeyForPack(version.Id);
        var prepared = InstanceVersions.Prepare(vm.Model, key, plan.GameVersion, plan.Loader, plan.LoaderVersion, version.Id);
        try
        {
            await Task.Run(() => _installer.InstallAsync(plan, prepared, progress, ct), ct);
        }
        finally
        {
            _plans.Remove((vm.Id, version.Id)); // its download was used up, also when it was stopped: the next try gets it again
        }
        ModpackInstaller.SaveOwnedFiles(prepared, plan);
        return (prepared, plan.VersionName);
    }

    /// <summary>Lets go of the versions read while choosing (their downloads in the cache go too).</summary>
    public void ForgetPlans(InstanceViewModel vm)
    {
        foreach (var key in _plans.Keys.Where(k => k.Instance == vm.Id).ToList())
        {
            if (_plans[key] is { IsCompletedSuccessfully: true } done)
            {
                try { File.Delete(done.Result.Archive); } catch { /* in use or gone */ }
            }
            _plans.Remove(key);
        }
    }

    private string UniqueName(string title)
    {
        var names = _services.InstanceStore.All.Select(i => i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var name = title.Trim();
        for (var n = 2; names.Contains(name); n++) name = $"{title.Trim()} ({n})";
        return name;
    }

    private static string Message(Exception ex) => ex switch
    {
        ModPlatformException => ex.Message,
        IOException => "A download failed. Check your internet connection and try again.",
        HttpRequestException => "Check your internet connection and try again.",
        _ => ex.Message,
    };
}
