using Modal.Core.Instances;
using Modal.Core.Settings;
using Modal.ViewModels;

namespace Modal.Services;

/// <summary>
/// Settings › Sync, put to work (see <see cref="InstanceSync"/>). Each item comes from its own place: one instance, or
/// (folders only) a pool every instance shares. Shared folders are linked as soon as the choice changes; files are copied
/// in as an instance starts, and what the game changed goes back when it closes. Deleting an instance that's a source first
/// hands what it holds to another one, so the worlds everyone plays aren't deleted with it.
/// </summary>
public sealed class SyncService(AppServices services)
{
    /// <summary>One at a time: linking folders while another run (or a start) is linking the same ones goes wrong.</summary>
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Bumped when the sync sources change, so a prepare that read the old ones is redone.</summary>
    private long _version;

    /// <summary>Where the "all instances" pools live, one folder per item ("shared/saves", …).</summary>
    public string SharedRoot => Path.Combine(services.Paths.Root, "shared");

    public string PoolPath(SyncItem item) => Path.Combine(SharedRoot, InstanceSync.FolderOf(item));

    /// <summary>Where Modal's own links may point: another instance, or a pool.</summary>
    private IReadOnlyList<string> ModalRoots => new[] { services.Paths.Instances, SharedRoot };

    /// <summary>
    /// What each synced item comes from right now. An item whose instance is gone, or a file item set to "all" (there's
    /// only one file), isn't synced.
    /// </summary>
    public Dictionary<SyncItem, SyncTarget> Targets()
    {
        var targets = new Dictionary<SyncItem, SyncTarget>();
        foreach (var (name, from) in services.Settings.Current.SyncFrom)
        {
            if (!Enum.TryParse<SyncItem>(name, out var item) || string.IsNullOrEmpty(from)) continue;
            if (from == LauncherSettings.SyncFromAll)
            {
                if (InstanceSync.IsFolder(item)) targets[item] = new SyncTarget(null, PoolPath(item));
            }
            else if (services.InstanceStore.All.FirstOrDefault(i => i.Id == from) is { } source)
            {
                targets[item] = new SyncTarget(source.Model, null);
            }
        }
        return targets;
    }

    /// <summary>
    /// Why <paramref name="instance"/> can't start in the sandbox while it shares folders (worlds, packs) with others, or
    /// null when it can. Its game may change what they share, so they must all be sandboxed (an unsandboxed one would
    /// load what a sandboxed mod left there), and none may be running (its game could swap the shared folder for a link
    /// just as this one's sandbox opens it up).
    /// </summary>
    public string? SandboxSharingProblem(Instance instance, Func<Instance, bool> isRunning)
    {
        if (!Targets().Keys.Any(InstanceSync.IsFolder)) return null;
        foreach (var other in services.InstanceStore.All.Select(v => v.Model))
        {
            if (other.Id == instance.Id) continue;
            if (isRunning(other))
                return $"{other.Config.Name} is running and shares folders with this instance (Settings › Sync). Close it first: while both run, the sandbox can't keep what they share safe.";
            if (!services.LaunchDefaultsFor(other).Sandbox)
                return $"This instance shares folders with {other.Config.Name} (Settings › Sync), which runs without the sandbox, so it can't start sandboxed: a mod could leave something there for that instance to load. Turn the sandbox on for it, or stop sharing folders in Settings › Sync.";
        }
        return null;
    }

    /// <summary>The folders <paramref name="instance"/> shares, which its game may change in the sandbox.</summary>
    public IReadOnlyList<string> SandboxSharedFolders(Instance instance) => InstanceSync.SharedFolders(instance, Targets(), ModalRoots);

    /// <summary>Just before <paramref name="vm"/> starts (off the UI thread). Lines for its log.</summary>
    public async Task<List<string>> PrepareAsync(InstanceViewModel vm)
    {
        var roots = ModalRoots;
        while (true)
        {
            await _gate.WaitAsync();
            long version;
            try
            {
                // Read the sources only now: queued behind a handover, the old snapshot would point at a gone instance.
                version = Volatile.Read(ref _version);
                var targets = Targets();
                var lines = await Task.Run(() => InstanceSync.Prepare(vm.Model, targets, roots));
                if (Volatile.Read(ref _version) == version) return lines;
                // Sources changed while we were preparing: redo with the new ones before the game starts.
            }
            finally
            {
                _gate.Release();
            }
        }
    }

    /// <summary>After <paramref name="vm"/> closes. Lines for its log.</summary>
    public async Task<List<string>> CollectAsync(InstanceViewModel vm)
    {
        // Take the gate before the source snapshot: a start that follows this exit must see the collected file.
        await _gate.WaitAsync();
        try
        {
            var targets = Targets();
            return await Task.Run(() => InstanceSync.Collect(vm.Model, targets));
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// The shared folders of every instance that isn't playing (or starting) put right straight away, after a change in
    /// Settings › Sync; the rest follow at their next start. What changed goes to each instance's log.
    /// </summary>
    public async Task ApplyFoldersAsync(InstanceViewModel? except = null)
    {
        var targets = Targets();
        var roots = ModalRoots;
        await _gate.WaitAsync();
        try
        {
            var idle = services.InstanceStore.All.Where(i => i.IsIdle && i != except).ToList();
            var results = await Task.Run(() => idle.Select(vm =>
            {
                try
                {
                    return (vm, InstanceSync.PrepareFolders(vm.Model, targets, roots));
                }
                catch (Exception ex)
                {
                    return (vm, new List<string> { "Couldn't sync: " + ex.Message });
                }
            }).ToList());
            foreach (var (vm, lines) in results)
            foreach (var line in lines)
                vm.AppendLog("[Modal] " + line);
        }
        catch (Exception ex)
        {
            services.Toasts.Warning("Couldn't sync the instances", ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Settings › Sync: change where an item comes from under the same gate a launch reads it with.</summary>
    public async Task SetSyncSourceAsync(SyncItem item, string? sourceId)
    {
        // Never Wait() here: ApplyFoldersAsync/PrepareAsync/CollectAsync hold this gate across an await and finish on
        // the UI thread. A synchronous wait on that thread would stop the very continuation that releases the gate.
        await _gate.WaitAsync();
        try
        {
            var syncFrom = services.Settings.Current.SyncFrom;
            if (string.IsNullOrEmpty(sourceId)) syncFrom.Remove(item.ToString());
            else syncFrom[item.ToString()] = sourceId;
            services.Settings.Save();
            Interlocked.Increment(ref _version);
        }
        finally
        {
            _gate.Release();
        }
        if (InstanceSync.IsFolder(item)) await ApplyFoldersAsync();
    }

    /// <summary>
    /// <paramref name="leaving"/> is about to be deleted. If it's where some items sync from, what it holds for them moves
    /// to the instance played most recently, which they sync from from now on. Returns that instance's name, or null.
    /// </summary>
    public async Task<string?> HandOverBeforeDeleteAsync(InstanceViewModel leaving)
    {
        string? heirName;
        await _gate.WaitAsync();
        try
        {
            var syncFrom = services.Settings.Current.SyncFrom;
            var names = syncFrom.Where(p => p.Value == leaving.Id).Select(p => p.Key).ToList();
            if (names.Count == 0) return null;
            var heir = services.InstanceStore.All.FirstOrDefault(i => i != leaving);
            if (heir is null)
            {
                foreach (var name in names) syncFrom.Remove(name);
                services.Settings.Save();
                Interlocked.Increment(ref _version);
                return null;
            }
            var items = names.Select(n => Enum.TryParse<SyncItem>(n, out var item) ? item : (SyncItem?)null).OfType<SyncItem>().ToList();
            InstanceSync.HandOver(leaving.Model, heir.Model, items);
            foreach (var name in names) syncFrom[name] = heir.Id;
            services.Settings.Save();
            // A queued prepare must not use the old source after the gate opens.
            Interlocked.Increment(ref _version);
            heirName = heir.Name;
        }
        finally
        {
            _gate.Release();
        }
        // The others' links pointed into the instance going away: to the heir's folders now.
        await ApplyFoldersAsync(except: leaving);
        return heirName;
    }
}
