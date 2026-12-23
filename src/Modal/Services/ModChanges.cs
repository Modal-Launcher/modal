using Avalonia.Threading;
using Modal.Core.Instances;
using Modal.Core.Launch;
using Modal.Core.Mods;
using Modal.ViewModels;

namespace Modal.Services;

/// <summary>What came of changing a list of mods.</summary>
/// <param name="Stopped">The player pressed Cancel while it downloaded: nothing changed.</param>
/// <param name="Snapshot">The mods as they were, kept under this name.</param>
/// <param name="AlsoOff">Mods nobody named that were the same as one that came in: turned off, because the game stops when it finds two.</param>
public sealed record ModChangeResult(bool Stopped, string? Snapshot, IReadOnlyList<string> AlsoOff);

/// <summary>
/// Changing a whole list of an instance's mods, once the player said yes: for a friend's list (<see cref="SharedMods"/>)
/// and for modules. Everything downloads first, the mods as they were are kept, then all of it happens, or none.
/// </summary>
public sealed class ModChanges(AppServices services)
{
    private const long SpareRoom = 256L * 1024 * 1024;
    private const int SnapshotsKept = 3;

    private ModMatch? _match;

    /// <summary>The platforms mods are looked up on (a test answers instead).</summary>
    internal IModLookup? TestLookup { get; set; }

    private IModLookup? _lookup;
    public IModLookup Lookup => TestLookup ?? (_lookup ??= new ModLookup(services.Modrinth, services.CurseForge));
    public ModMatch Match => _match ??= new ModMatch(Lookup);

    /// <summary>Games being got ready: their mods may still be changed, though their instance is busy.</summary>
    public HashSet<InstanceViewModel> Starting { get; } = new();

    private readonly Dictionary<InstanceViewModel, Task> _going = new();

    /// <summary>The change that's being asked about or made, if any: a game never starts on half of one.</summary>
    public Task? Going(InstanceViewModel instance) => _going.GetValueOrDefault(instance);

    /// <summary>Marks an instance as being asked about, or changed, until it's disposed.</summary>
    public IDisposable Begin(InstanceViewModel instance)
    {
        var over = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_going.TryAdd(instance, over.Task)) throw new ModPlatformException($"{instance.Name}'s mods are being changed already.");
        return new Over(() =>
        {
            _going.Remove(instance);
            over.SetResult();
        });
    }

    private sealed class Over(Action action) : IDisposable
    {
        public void Dispose() => action();
    }

    public string SnapshotsOf(InstanceViewModel instance) => Path.Combine(services.Paths.Root, "instance-snapshots", instance.Id);

    public bool IsFree(InstanceViewModel instance) => !instance.IsBusy || Starting.Contains(instance);

    private void RequireFree(InstanceViewModel instance)
    {
        if (!IsFree(instance)) throw new ModPlatformException($"{instance.Name} is busy: close the game or wait for it to finish first.");
    }

    /// <summary>Carries a plan out (within <see cref="Begin"/>). Its progress is the instance's, and so is its Cancel. UI thread.</summary>
    public async Task<ModChangeResult> ApplyAsync(InstanceViewModel instance, MatchPlan plan, string note)
    {
        var folder = SnapshotsOf(instance);
        var room = plan.DownloadSize + await Task.Run(() => InstanceSnapshots.SizeOf(instance.Model, modsOnly: true)) + SpareRoom;
        if (new DriveInfo(Path.GetPathRoot(services.Paths.Root)!).AvailableFreeSpace < room)
            throw new ModPlatformException($"There isn't room for this ({Formatting.Bytes(room)}) on this PC.");
        RequireFree(instance); // (nothing is waited for between this and taking the instance)

        // While its game is being got ready, the instance is the launch's: its progress shows this, its Cancel stops this
        var launching = Starting.Contains(instance);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(launching ? instance.PrepareCancellation?.Token ?? default : default);
        if (!launching)
        {
            instance.PrepareCancellation = cts;
            instance.State = InstanceState.Preparing;
        }
        instance.Report(new LaunchProgress("Changing the mods"));
        string? kept = null;
        try
        {
            var progress = new Progress<(string Stage, double? Fraction)>(p =>
            {
                if (instance.State == InstanceState.Preparing) instance.Report(new LaunchProgress(p.Stage, p.Fraction));
            });
            var doubles = await Task.Run(() => Match.ApplyAsync(instance.Model, plan, () =>
            {
                if (!launching) Dispatcher.UIThread.Post(() => instance.PrepareCancellation = null); // (from here it's quicker to finish than to stop)
                kept = InstanceSnapshots.Create(instance.Model, folder, note, before: true, modsOnly: true).Name;
                // Only so many are kept, and the ones made here go before the ones the player (or a module) asked for
                foreach (var old in InstanceSnapshots.List(folder).Where(s => s.ModsOnly).Skip(SnapshotsKept)) File.Delete(Path.Combine(folder, old.Name));
            }, progress, cts.Token));
            return new ModChangeResult(false, kept, doubles);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            return new ModChangeResult(true, null, Array.Empty<string>());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException)
        {
            if (kept is not null) File.Delete(Path.Combine(folder, kept)); // (it's as it was: nothing to go back to)
            throw new ModPlatformException((ex is HttpRequestException ? "Check your internet connection and try again" : ex.Message.TrimEnd('.')) + ". Nothing was changed.");
        }
        finally
        {
            Done(instance, wasOurs: !launching);
        }
    }

    /// <summary>Whether the mods kept under this name are still here.</summary>
    public bool CanPutBack(InstanceViewModel instance, string? snapshot) =>
        snapshot is { Length: > 0 } && InstanceSnapshots.Find(SnapshotsOf(instance), snapshot) is not null;

    /// <summary>Puts the mods back as they were kept; the ones it has now are kept first.</summary>
    public async Task PutBackAsync(InstanceViewModel instance, string snapshot)
    {
        var folder = SnapshotsOf(instance);
        var path = InstanceSnapshots.Find(folder, snapshot) ?? throw new ModPlatformException("The old mods aren't kept any more.");
        using var going = Begin(instance);
        RequireFree(instance);
        instance.State = InstanceState.Preparing;
        instance.Report(new LaunchProgress("Putting the old mods back"));
        try
        {
            await Task.Run(() =>
            {
                InstanceSnapshots.Create(instance.Model, folder, "Before going back", before: true, modsOnly: true);
                foreach (var old in InstanceSnapshots.List(folder).Where(s => s.ModsOnly).Skip(SnapshotsKept).Where(s => s.Name != snapshot)) File.Delete(Path.Combine(folder, old.Name));
                InstanceSnapshots.Restore(instance.Model, path);
            });
            services.Instances.Save(instance.Model);
        }
        finally
        {
            Done(instance, wasOurs: true);
        }
    }

    private void Done(InstanceViewModel instance, bool wasOurs)
    {
        if (wasOurs)
        {
            instance.PrepareCancellation = null;
            instance.State = InstanceState.Idle;
        }
        instance.Refresh();
        services.InstanceStore.NotifyChanged();
        instance.NotifyContentChanged(Array.Empty<(string, string)>());
    }
}
