using Modal.Core.Instances;
using Modal.Core.Launch;
using Modal.Core.Loaders;
using Modal.Core.Mods;
using Modal.Core.Worlds;
using Modal.ViewModels;

namespace Modal.Services;

/// <summary>
/// Moves an instance to another mod loader on the same Minecraft version. The mods for it are gathered beside the instance
/// first, so until the last moment nothing in it has changed; then they swap places with the ones it has, which are kept.
/// Worlds, settings, resource packs and screenshots stay where they are.
/// </summary>
public sealed class LoaderSwitchService(AppServices services)
{
    /// <summary>The platforms mods are looked up on.</summary>
    internal IModCatalog Catalog { get; set; } = new ModCatalog(services.Modrinth, services.CurseForge);

    private LoaderMigration Migration => new(Catalog);

    /// <summary>The loader's recommended version for a Minecraft version, or null when it has none.</summary>
    public async Task<string?> VersionForAsync(LoaderType loader, string gameVersion, CancellationToken ct)
    {
        if (loader == LoaderType.Vanilla) return null;
        var versions = await Task.Run(() => services.Loader(loader).GetVersionsAsync(gameVersion, ct), ct);
        return (versions.FirstOrDefault(v => v.Recommended) ?? versions.FirstOrDefault(v => v.Stable) ?? versions.FirstOrDefault())?.Version;
    }

    public Task<LoaderPlan> PlanAsync(InstanceViewModel vm, LoaderType loader, string? loaderVersion, CancellationToken ct) =>
        Task.Run(() =>
        {
            // An update cut short is put back first, so the plan is made from the mods the switch will find (one that
            // can't be yet stops the switch)
            if (vm.IsIdle) ModpackInstaller.RecoverInterruptedUpdate(vm.Model);
            return Migration.PlanAsync(vm.Model, loader, loaderVersion, ct);
        }, ct);

    /// <summary>Carries out a plan. Returns whether the instance is on the other loader (the player is told either way).</summary>
    public Task<bool> SwitchAsync(InstanceViewModel vm, LoaderPlan plan, bool backUpWorlds)
    {
        var name = LoaderInfo.DisplayName(plan.Loader);
        var before = vm.LoaderName;
        return RunAsync(vm, plan.Loader, backUpWorlds, async (progress, ct) =>
        {
            var prepared = await Task.Run(() => Migration.GatherAsync(vm.Model, plan, progress, ct), ct);
            return () => InstanceVersions.SwitchLoader(vm.Model, prepared, services.Instances.Save);
        }, plan.Loader == LoaderType.Vanilla
            ? plan.Mods.Count == 0 ? "It runs without a mod loader now." : $"Its {Mods(plan.Mods.Count)} are kept with {before}, for when you switch back."
            : plan.Mods.Count == 0 ? $"{name} installs the next time you play."
            : $"{plan.ComingAlong.Count()} of {Mods(plan.Mods.Count)} came along. {name} installs the next time you play.");
    }

    /// <summary>Puts the instance back on a loader it was on, with the mods it had there.</summary>
    public Task<bool> RestoreAsync(InstanceViewModel vm, KeptLoader kept, bool backUpWorlds) =>
        RunAsync(vm, kept.Loader, backUpWorlds, (_, _) => Task.FromResult(() => InstanceVersions.SwitchLoader(vm.Model, kept, services.Instances.Save)),
            $"The mods it had there are back. The ones from {vm.LoaderName} are kept.");

    private static string Mods(int n) => n == 1 ? "1 mod" : $"{n} mods";

    private async Task<bool> RunAsync(InstanceViewModel vm, LoaderType loader, bool backUpWorlds,
        Func<IProgress<(string Stage, double? Fraction)>, CancellationToken, Task<Action>> gather, string done)
    {
        if (!services.VersionPicker.CanChange(vm)) return false;
        var name = LoaderInfo.DisplayName(loader);
        var stage = $"Switching to {name}";
        using var cts = new CancellationTokenSource();
        vm.PrepareCancellation = cts;
        vm.State = InstanceState.Preparing;
        vm.Report(new LaunchProgress(stage));
        try
        {
            var progress = new Progress<(string Stage, double? Fraction)>(p => { if (vm.State == InstanceState.Preparing) vm.Report(new LaunchProgress(p.Stage, p.Fraction)); });
            if (!await Task.Run(() => ModpackInstaller.RecoverInterruptedUpdate(vm.Model)))
            {
                services.Toasts.Error($"Couldn't switch {vm.Name} to {name}", "A file of the instance is open in another program. Close it and try again.");
                return false;
            }
            if (backUpWorlds) await BackUpWorldsAsync(vm, progress, cts.Token);
            var swap = await gather(progress, cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            vm.PrepareCancellation = null; // the swap itself takes a moment, and stopping it half way would only undo it
            vm.Report(new LaunchProgress(stage));
            await Task.Run(swap);
        }
        catch (Exception ex)
        {
            await Task.Run(() => InstanceVersions.DiscardPreparedLoader(vm.Model));
            if (ex is OperationCanceledException) services.Toasts.Info($"{vm.Name} stays on {vm.LoaderName}", "Nothing in it was changed.");
            else services.Toasts.Error($"Couldn't switch {vm.Name} to {name}", Why(ex));
            return false;
        }
        finally
        {
            vm.PrepareCancellation = null;
            vm.State = InstanceState.Idle;
            vm.Refresh();
            services.InstanceStore.NotifyChanged();
            vm.NotifyContentChanged(Array.Empty<(string, string)>());
        }
        services.Toasts.Show(ToastKind.Success, $"{vm.Name} is on {name}", done, "Play", () => _ = vm.PlayCommand.ExecuteAsync(null));
        return true;
    }

    private async Task BackUpWorldsAsync(InstanceViewModel vm, IProgress<(string, double?)> progress, CancellationToken ct)
    {
        var worlds = await Task.Run(() => WorldReader.List(vm.Model), ct);
        for (var i = 0; i < worlds.Count; i++)
        {
            progress.Report((worlds.Count == 1 ? $"Backing up {worlds[i].Name}" : $"Backing up {worlds[i].Name} ({i + 1} of {worlds.Count})", (double)i / worlds.Count));
            var world = worlds[i];
            await Task.Run(() => WorldBackups.Make(world.Path, WorldBackups.Folder(services.Paths, vm.Id, world.Folder), "loader", ct), ct);
        }
    }

    private static string Why(Exception ex) => ex switch
    {
        VersionFilesInUseException { PutBack: true } inUse => $"Another program has “{inUse.Item}” open. Close it and try again. Nothing was changed.",
        VersionFilesInUseException inUse => $"Another program has “{inUse.Item}” open. Close it and try again: what already moved goes back first.",
        NoRoomForBackupException room => $"There isn't room on this PC for a backup of its worlds ({Formatting.Bytes(room.Size)}). Nothing was changed.",
        HttpRequestException => "Check your internet connection and try again. Nothing was changed.",
        _ => ex.Message.TrimEnd('.') + ". Nothing was changed.",
    };
}
