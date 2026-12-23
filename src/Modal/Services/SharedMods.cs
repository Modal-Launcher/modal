using Avalonia.Threading;
using Modal.Core.Launch;
using Modal.Core.Loaders;
using Modal.Core.Mods;
using Modal.Core.Sharing;
using Modal.Core.Util;
using Modal.ViewModels;
using Modal.ViewModels.Dialogs;

namespace Modal.Services;

/// <summary>An instance whose mods friends can have (the Share button). Its keys are kept apart (<see cref="ShareKeyStore"/>).</summary>
public sealed class SharingState
{
    /// <summary>When the list friends have was sent.</summary>
    public DateTimeOffset Time { get; set; }
    public string Note { get; set; } = "";

    /// <summary>Mods left out, by the names <see cref="ListCompare.KeysOf"/> gives.</summary>
    public List<string> Skip { get; set; } = new();
    public List<SentMod> Sent { get; set; } = new();

    /// <summary>What the list was about besides its mods (its name, note, version): a change to these is sent too.</summary>
    public string About { get; set; } = "";

    /// <summary>Changes only go when "Send now" is pressed.</summary>
    public bool ByHand { get; set; }
    public bool IsShared { get; set; }
}

/// <summary>An instance that keeps to a friend's list.</summary>
public sealed class FollowingState
{
    public string Code { get; set; } = "";
    public long Rev { get; set; }
    public SharedList List { get; set; } = null!;
    public Dictionary<string, ListedName> Names { get; set; } = new();
    public List<string> Alone { get; set; } = new();

    /// <summary>What was on the list when everything matched last (null: never yet), and before the last match.</summary>
    public List<string>? Base { get; set; }
    public List<string>? BaseBefore { get; set; }

    /// <summary>The list hasn't been matched since it changed.</summary>
    public bool IsFresh { get; set; }

    /// <summary>The changes "Not now" was said to.</summary>
    public string Refused { get; set; } = "";

    /// <summary>The mods from before the last match, to put back.</summary>
    public string? Undo { get; set; }
    public int Count { get; set; }

    /// <summary>The friend stopped sharing it.</summary>
    public bool IsGone { get; set; }

    /// <summary>Its owner said so themselves, signed: nothing that comes after that is theirs, so it isn't asked for anymore.</summary>
    public bool IsOver { get; set; }
}

/// <summary>A friend's list as it came in, before an instance uses it.</summary>
public sealed record FriendList(string Code, long Rev, SharedList List)
{
    /// <summary>What the platforms call its mods, once they were asked. Ones that couldn't be looked up are missing.</summary>
    public IReadOnlyDictionary<string, ListedName>? Names { get; init; }

    /// <summary>Every mod of it was looked up.</summary>
    public bool IsKnown => Names is { } names && List.Mods.All(m => names.ContainsKey(ListCompare.KeyOf(m)));
}

/// <summary>An instance made for a friend's list, and what came of adding the mods (<see cref="ModChangeResult"/>; null: there were none to download).</summary>
public sealed record FriendInstance(InstanceViewModel Instance, ModChangeResult? Mods);

/// <summary>
/// Playing with the same mods as a friend. One shares an instance's list of mods (which mods, which versions: never the
/// files) under a code; the others give Modal that code, and it shows them what differs, now and whenever the list
/// changes. Their mods change only when they press the button under that whole list, and the old ones are kept.
/// <para>
/// Nothing here contacts the server until somebody shares an instance or opens a friend's code. UI thread.
/// </para>
/// </summary>
public sealed class SharedMods
{
    public const string NoLongerShared = "Nobody shares mods under that code anymore. Ask your friend for a new link.";
    public const string NotFound = "There's no link to a friend's mods in that. Copy your friend's whole message and paste it here.";
    public const string CutShort = "That link isn't whole. Copy your friend's message again, all of it.";

    private const string OlderList = "The sync server gave an older list than one you've had already, so it wasn't used. Try again later.";
    private const string AfterTour = "This is the tour's practice copy of Modal. You can share mods once the tour is over.";

    private static readonly TimeSpan SendAfter = TimeSpan.FromMinutes(1), LookAfter = TimeSpan.FromSeconds(1.5),
        FirstLook = TimeSpan.FromSeconds(15), LookEvery = TimeSpan.FromMinutes(30), SendAgainAfter = TimeSpan.FromDays(30);

    private sealed class Kept
    {
        public string? Name { get; set; }
        public Dictionary<string, SharingState> Sharing { get; set; } = new();
        public Dictionary<string, FollowingState> Following { get; set; } = new();

        /// <summary>The newest number seen for each code: an older list given again (by whoever runs the server) isn't taken.</summary>
        public Dictionary<string, long> Seen { get; set; } = new();

        /// <summary>Lists of deleted instances that couldn't be taken back yet (no connection).</summary>
        public List<string> ToStop { get; set; } = new();
    }

    /// <summary>A server on this PC (a test's).</summary>
    internal static string? TestAddress { get; set; }

    private readonly AppServices _services;
    private readonly string _file;
    private readonly ShareKeyStore _keys;
    private readonly Kept _kept;
    private readonly ShareClient _client;
    private readonly Dictionary<string, (IReadOnlyList<KnownMod> Mods, bool Complete)> _mods = new();
    private readonly Dictionary<string, string> _problems = new();
    private readonly Dictionary<string, ListDiff> _diffs = new();
    private readonly Dictionary<string, Task> _looking = new();
    private readonly Dictionary<string, IDisposable> _lookDue = new(), _sendDue = new();
    private readonly SemaphoreSlim _sending = new(1, 1);
    private DispatcherTimer? _timer;

    public SharedMods(AppServices services)
    {
        _services = services;
        _file = Path.Combine(services.Paths.Root, "shared-mods.json");
        _keys = new ShareKeyStore(Path.Combine(services.Paths.Root, "shared-mods-keys.json"));
        _kept = Load(_file);
        _client = new ShareClient(ShareClient.CreateHttp(), TestAddress ?? ShareClient.Address);
        if (services.IsDemo) return;
        services.InstanceStore.All.CollectionChanged += (_, e) =>
        {
            foreach (InstanceViewModel gone in e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Remove ? e.OldItems! : Array.Empty<object>()) Forget(gone);
        };
        services.InstanceStore.Changed += () =>
        {
            foreach (var instance in Used()) LookSoon(instance);
        };
        foreach (var instance in Used()) Tell(instance);
        if (Used().Any() || _kept.ToStop.Count > 0) DispatcherTimer.RunOnce(() => _ = LookAroundAsync(), FirstLook);
        WatchIfUsed();
    }

    private static Kept Load(string file)
    {
        try
        {
            var kept = ModalJson.ReadKept<Kept>(file) ?? new Kept();
            foreach (var bad in kept.Following.Where(f => f.Value?.List is null).Select(f => f.Key).ToList()) kept.Following.Remove(bad);
            return kept;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new Kept();
        }
    }

    private void Save()
    {
        try
        {
            // (A friend's code is what lets anybody read their list)
            ModalJson.WritePrivateFile(_file, _kept);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _services.Toasts.Error("Couldn't save which mods are shared", ex.Message);
        }
    }

    /// <summary>Something about an instance's list or its mods is different: labels and open windows show it.</summary>
    public event Action<InstanceViewModel>? Changed;

    private void Tell(InstanceViewModel instance)
    {
        var f = FollowingOf(instance);
        instance.IsShared = SharingOf(instance).IsShared;
        instance.FriendList = f is null ? null : new InstanceFriendList(WhoseMods(f.List), Math.Max(0, f.Count));
        Changed?.Invoke(instance);
    }

    private IEnumerable<InstanceViewModel> Used() =>
        _services.InstanceStore.All.Where(i => _kept.Following.ContainsKey(i.Id) || SharingOf(i).IsShared).ToList();

    private void WatchIfUsed()
    {
        if (_timer is not null || _services.IsDemo || !Used().Any()) return;
        _timer = new DispatcherTimer(LookEvery, DispatcherPriority.Background, (_, _) => _ = LookAroundAsync());
        _timer.Start();
    }

    // ------------------------------------------------------------ words

    public static string WhoseMods(SharedList list) => list.By.Length > 0 ? "Mods from " + list.By : "Your friend's mods";
    public static string Who(SharedList list) => list.By.Length > 0 ? list.By : "Your friend";
    public static string Whose(SharedList list) => list.By.Length == 0 ? "your friend's" : list.By.EndsWith('s') ? list.By + "'" : list.By + "'s";
    public static string Count(int n, string one, string? many = null) => n == 1 ? $"1 {one}" : $"{n} {many ?? one + "s"}";
    public static string LoaderOf(SharedList list) => LoaderInfo.DisplayName(list.Loader);

    /// <summary>The mods were made for this Minecraft and loader (Quilt runs Fabric's).</summary>
    public static bool Fits(SharedList list, InstanceViewModel instance) => instance.SupportsMods && instance.GameVersion == list.Game
        && (instance.Loader == list.Loader || instance.Loader == LoaderType.Quilt && list.Loader == LoaderType.Fabric);

    /// <summary>What's sent to friends. The link opens Modal; pasted into Modal, the whole message works too.</summary>
    public static string MessageFor(string name, string code) => $"Play {name} with my mods: {ModalLink.ForFriends(code)}";

    /// <summary>The code in a friend's message, when it's certain that this is what the text is.</summary>
    public static string? CodeIn(string? text) => text is { Length: < 5000 } ? ShareCode.Find(text) : null;

    /// <summary>The code of a friend's link that was copied, if that's what's in the clipboard. It isn't sent anywhere by this.</summary>
    public async Task<string?> CopiedCodeAsync()
    {
        if (_services.IsDemo || _services.MainWindow?.Clipboard is not { } clipboard) return null;
        try
        {
            return CodeIn(await Avalonia.Input.Platform.ClipboardExtensions.TryGetTextAsync(clipboard));
        }
        catch (Exception)
        {
            return null; // Another program has the clipboard: they can paste it themselves
        }
    }

    // ------------------------------------------------------------ an instance's mods

    public (IReadOnlyList<KnownMod> Mods, bool Complete)? ModsOf(InstanceViewModel instance) => _mods.TryGetValue(instance.Id, out var mods) ? mods : null;

    /// <summary>Why an instance's mods couldn't be read.</summary>
    public string? ProblemOf(InstanceViewModel instance) => _problems.GetValueOrDefault(instance.Id);

    /// <summary>Looks again after its mods changed: a look that was going already may have read the old ones.</summary>
    private async Task LookAfreshAsync(InstanceViewModel instance)
    {
        if (_looking.TryGetValue(instance.Id, out var going)) await going;
        await LookAsync(instance);
    }

    /// <summary>Looks at an instance's mods again, and works out again what differs.</summary>
    public Task LookAsync(InstanceViewModel instance)
    {
        if (_looking.TryGetValue(instance.Id, out var going)) return going;
        var look = Look();
        if (!look.IsCompleted) _looking[instance.Id] = look;
        return look;

        async Task Look()
        {
            await Task.Yield();
            try
            {
                _mods[instance.Id] = await _services.ModChanges.Match.IdentifyAsync(instance.Model);
                _problems.Remove(instance.Id);
                Settle(instance);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or AggregateException)
            {
                _problems[instance.Id] = (ex as AggregateException)?.InnerException?.Message ?? ex.Message;
            }
            finally
            {
                _looking.Remove(instance.Id);
                Tell(instance);
            }
        }
    }

    /// <summary>Its mods may have changed: looked at a moment later (changes come in bursts), and friends get them after a while.</summary>
    public void LookSoon(InstanceViewModel instance)
    {
        if (!_kept.Following.ContainsKey(instance.Id) && !SharingOf(instance).IsShared) return;
        Soon(_lookDue, instance, LookAfter, () => LookAsync(instance));
        SendSoon(instance);
    }

    private static void Soon(Dictionary<string, IDisposable> due, InstanceViewModel instance, TimeSpan after, Func<Task> action)
    {
        if (due.Remove(instance.Id, out var before)) before.Dispose();
        due[instance.Id] = DispatcherTimer.RunOnce(() =>
        {
            due.Remove(instance.Id);
            _ = action();
        }, after);
    }

    private async Task LookAroundAsync()
    {
        foreach (var id in _kept.ToStop.ToList()) await StopQuietlyAsync(id);
        foreach (var instance in Used())
        {
            if (FollowingOf(instance) is not null)
            {
                await LookAsync(instance);
                await CheckQuietlyAsync(instance);
            }
            await SendQuietlyAsync(instance);
        }
    }

    private void Forget(InstanceViewModel instance)
    {
        var shared = SharingOf(instance).IsShared;
        var used = _kept.Following.Remove(instance.Id) | _kept.Sharing.Remove(instance.Id);
        foreach (var due in new[] { _lookDue, _sendDue }) if (due.Remove(instance.Id, out var timer)) timer.Dispose();
        _mods.Remove(instance.Id);
        _diffs.Remove(instance.Id);
        if (shared) _kept.ToStop.Add(instance.Id);
        if (used) Save();
        if (shared) _ = StopQuietlyAsync(instance.Id);
    }

    // ------------------------------------------------------------ a friend's list

    public FollowingState? FollowingOf(InstanceViewModel instance) => _kept.Following.GetValueOrDefault(instance.Id);

    /// <summary>What differs from the list it follows; null when it follows none, runs another version, or wasn't looked at yet.</summary>
    public ListDiff? DiffOf(InstanceViewModel instance) => _diffs.GetValueOrDefault(instance.Id);

    /// <summary>Both are known for certain: what's in the instance, and what the list's mods are.</summary>
    public bool IsSure(InstanceViewModel instance) =>
        ModsOf(instance) is { Complete: true } && FollowingOf(instance) is { } f && f.List.Mods.All(m => f.Names.ContainsKey(ListCompare.KeyOf(m)));

    private void Settle(InstanceViewModel instance)
    {
        _diffs.Remove(instance.Id);
        if (FollowingOf(instance) is not { } f || ModsOf(instance) is not { } mine) return;
        var diff = Fits(f.List, instance) ? ListCompare.Compare(f.List, f.Names, mine.Mods, f.Alone, f.Base) : null;
        if (diff is not null) _diffs[instance.Id] = diff;
        if (!IsSure(instance)) return; // (without a connection nothing is known for certain: the number it had stays)
        var matches = diff is { Count: 0 };
        if (f.Count == (diff?.Count ?? 0) && !(matches && f.IsFresh)) return;
        f.Count = diff?.Count ?? 0;
        if (matches) (f.Base, f.IsFresh, f.Refused) = (ListCompare.KeysIn(f.List).ToList(), false, "");
        Save();
    }

    /// <summary>The list behind what a friend sent (their message, link or code).</summary>
    public async Task<FriendList> OpenAsync(string? pasted, CancellationToken ct = default)
    {
        if (_services.IsDemo) throw new ShareException(AfterTour);
        var code = ShareCode.Find(pasted) ?? throw new ShareException(ShareCode.LooksCut(pasted) ? CutShort : NotFound);
        var answer = await _client.ReadAsync(code, 0, ct);
        if (answer.Rev < _kept.Seen.GetValueOrDefault(code) && !answer.Gone) throw new ShareException(OlderList);
        See(code, answer.Rev);
        if (answer.List is not { } list) throw new ShareException(NoLongerShared);
        return new FriendList(code, answer.Rev, list);
    }

    private void See(string code, long rev)
    {
        if (rev <= _kept.Seen.GetValueOrDefault(code)) return;
        if (_kept.Seen.Count >= 200)
            foreach (var old in _kept.Seen.Keys.Where(c => _kept.Following.Values.All(f => f.Code != c)).Take(100).ToList()) _kept.Seen.Remove(old);
        _kept.Seen[code] = rev;
        Save();
    }

    /// <summary>The list with the names of its mods, to be shown before anything is done with it.</summary>
    public async Task<FriendList> NameAsync(FriendList got) => got with { Names = await NamesOf(got.List) };

    /// <summary>All that a new instance gets from a list: the very changes <see cref="AddAsync"/> makes.</summary>
    public static ListDiff DiffOfNew(FriendList got) =>
        ListCompare.Compare(got.List, got.Names ?? new Dictionary<string, ListedName>(), Array.Empty<KnownMod>(), Array.Empty<string>(), null);

    /// <summary>The instance that uses this list already, and the player's own instance it's the list of, if any.</summary>
    public InstanceViewModel? UserOf(string code) => _services.InstanceStore.All.FirstOrDefault(i => FollowingOf(i)?.Code == code);
    public InstanceViewModel? OwnerOf(string code) => _services.InstanceStore.All.FirstOrDefault(i => CodeOf(i) == code);

    /// <summary>What the platforms call a list's mods. Ones that couldn't be looked up are missing.</summary>
    private async Task<Dictionary<string, ListedName>> NamesOf(SharedList list)
    {
        var names = new Dictionary<string, ListedName>();
        var lookup = _services.ModChanges.Lookup;
        foreach (var source in list.Mods.GroupBy(m => m.Source))
        {
            try
            {
                var keys = source.Select(m => new ModKey(m.Source, m.ProjectId, m.VersionId)).ToList();
                var available = lookup.IsAvailable(source.Key);
                var filesTask = available ? lookup.FilesAsync(keys, default) : Task.FromResult<IReadOnlyDictionary<ModKey, ModFile>>(new Dictionary<ModKey, ModFile>());
                var projects = available ? await lookup.ProjectsAsync(keys.Select(k => (k.Source, k.ProjectId)).ToList(), default) : new Dictionary<(ModSource, string), ModSearchHit>();
                var files = await filesTask;
                foreach (var key in keys)
                {
                    var project = projects.GetValueOrDefault((key.Source, key.ProjectId));
                    var file = files.GetValueOrDefault(key);
                    names[ListCompare.KeyOf(key.Source, key.ProjectId)] = new ListedName(project?.Title, file?.VersionName, project?.IconUrl, project?.WebUrl,
                        project is { Type: ContentType.Mod } && file is not null, file is { DownloadUrl: null }, available);
                }
            }
            catch (Exception ex) when (ex is ModPlatformException or HttpRequestException or TaskCanceledException)
            {
                // Not reached: these stay unknown, and matching waits until they're known (IsSure)
            }
        }
        return names;
    }

    /// <summary>From now on an instance keeps to a friend's list.</summary>
    public async Task FollowAsync(InstanceViewModel instance, FriendList got)
    {
        var names = got.IsKnown ? got.Names!.ToDictionary() : await NamesOf(got.List);
        var before = FollowingOf(instance);
        var again = before?.Code == got.Code ? before : null;
        _kept.Following[instance.Id] = new FollowingState
        {
            Code = got.Code, Rev = Math.Max(got.Rev, again?.Rev ?? 0), List = got.List, Names = names, IsFresh = true, Count = -1,
            Alone = again?.Alone ?? new(), Base = again?.Base, Undo = again?.Undo, BaseBefore = again?.BaseBefore,
        };
        Save();
        WatchIfUsed();
        await LookAsync(instance);
    }

    /// <summary>
    /// Makes an instance with a friend's mods: called when the player presses the button under the list of them. Exactly
    /// what was shown goes in. Stopped while it downloads, the instance goes again.
    /// </summary>
    /// <param name="made">Called with the instance as soon as it's there (its page shows how far it is).</param>
    public async Task<FriendInstance> AddAsync(FriendList got, Action<InstanceViewModel> made)
    {
        var (list, shown) = (got.List, DiffOfNew(got));
        var instance = _services.InstanceStore.Add(_services.Instances.Create(list.Name, list.Game, list.Loader, list.LoaderVersion.Length > 0 ? list.LoaderVersion : null));
        made(instance);
        await FollowAsync(instance, got);
        if (shown.Count == 0) return new FriendInstance(instance, null);
        var result = await MatchAsync(instance, shown.Stamp);
        if (result.Stopped)
        {
            _services.Instances.Delete(instance.Model);
            _services.InstanceStore.Remove(instance);
        }
        else if (FollowingOf(instance) is { } f)
        {
            f.Undo = null; // (it had none before: there's nothing to put back)
            Save();
        }
        return new FriendInstance(instance, result);
    }

    public void StopFollowing(InstanceViewModel instance)
    {
        _kept.Following.Remove(instance.Id);
        _diffs.Remove(instance.Id);
        Save();
        Tell(instance);
    }

    /// <summary>Leaves one of the differing mods as it is, or stops doing so.</summary>
    public void LeaveAlone(InstanceViewModel instance, ListRow row, bool alone)
    {
        if (FollowingOf(instance) is not { } f) return;
        f.Alone = alone ? f.Alone.Union(row.Keys).ToList() : f.Alone.Except(row.Keys).ToList();
        Save();
        Settle(instance);
        Tell(instance);
    }

    /// <summary>The platforms are asked again about mods that couldn't be looked up.</summary>
    public async Task LookAgainAsync(InstanceViewModel instance)
    {
        if (FollowingOf(instance) is { } f && !IsSure(instance))
        {
            var names = await NamesOf(f.List);
            foreach (var (key, name) in names) f.Names[key] = name;
            Save();
        }
        await LookAsync(instance);
    }

    /// <summary>Looks for a newer list. True when there was one.</summary>
    public async Task<bool> CheckAsync(InstanceViewModel instance, CancellationToken ct = default)
    {
        if (FollowingOf(instance) is not { IsOver: false } f) return false;
        var answer = await _client.ReadAsync(f.Code, f.Rev, ct);
        // (another instance can have had a newer one, or the owner's word that it's over: an older list doesn't come after that)
        if (answer.List is not null && answer.Rev < _kept.Seen.GetValueOrDefault(f.Code)) throw new ShareException(OlderList);
        See(f.Code, answer.Rev);
        var now = FollowingOf(instance);
        if (now is null || now.Code != f.Code) return false; // (another list, or none, since)
        if (answer.Gone != now.IsGone || answer.Stopped)
        {
            (now.IsGone, now.IsOver) = (answer.Gone, answer.Stopped);
            Save();
            Tell(instance);
        }
        if (answer.List is not { } list || answer.Rev <= now.Rev) return false;
        var names = await NamesOf(list);
        now = FollowingOf(instance);
        if (now is null || now.Code != f.Code || answer.Rev <= now.Rev) return false;
        (now.Rev, now.List, now.Names, now.IsFresh) = (answer.Rev, list, names, true); // ("Not now" was said to certain changes: it holds while they're the same)
        Save();
        await LookAsync(instance);
        return true;
    }

    /// <summary>The regular look: a notification when a friend changed their list.</summary>
    private async Task CheckQuietlyAsync(InstanceViewModel instance)
    {
        var before = DiffOf(instance)?.Stamp;
        try
        {
            if (!await CheckAsync(instance)) return;
        }
        catch (Exception ex) when (ex is ShareException or HttpRequestException or OperationCanceledException)
        {
            return; // (no connection: the next time)
        }
        if (FollowingOf(instance) is not { } f || _services.Dialogs.Current is FriendModsViewModel open && open.Instance == instance) return;
        if (Fits(f.List, instance) && DiffOf(instance)?.Stamp == before) return; // (its name, or nothing at all: lists are sent again now and then)
        var title = $"{Who(f.List)} changed the mods for {f.List.Name}";
        var show = () => { _ = FriendModsViewModel.ShowAsync(_services, instance); };
        if (!Fits(f.List, instance)) _services.Toasts.Show(ToastKind.Info, title, $"They're for Minecraft {f.List.Game} with {LoaderOf(f.List)} now.", "Open", show);
        else if (DiffOf(instance) is { Count: > 0 } diff) _services.Toasts.Show(ToastKind.Info, title, Count(diff.Count, "mod is", "mods are") + $" different in {instance.Name}.", "See changes", show);
    }

    /// <summary>
    /// Makes an instance's mods the same as the list, all of the changes shown or none of them: called when the player
    /// presses the button under them. The mods it had are kept.
    /// </summary>
    /// <param name="shown"><see cref="ListDiff.Stamp"/> of the changes the player saw. Others than those are never made.</param>
    public async Task<ModChangeResult> MatchAsync(InstanceViewModel instance, string shown)
    {
        if (_looking.TryGetValue(instance.Id, out var going)) await going; // (it reads the very files that change now)
        if (DiffOf(instance) is { } different && different.Stamp != shown) throw new ModPlatformException("The list changed just now. Have another look at it.");
        if (FollowingOf(instance) is not { } f || DiffOf(instance) is not { Count: > 0 } diff || !IsSure(instance)) throw new ModPlatformException("There's nothing to change.");
        var changes = _services.ModChanges;
        using (changes.Begin(instance))
        {
            var plan = await changes.Match.PlanAsync(instance.Model,
                diff.Rows.Where(r => r.Kind is ListRowKind.Add or ListRowKind.Change).Select(r => (r.Mod!, r.Kind == ListRowKind.Change ? r.File : null)).ToList(),
                diff.Of(ListRowKind.TurnOff).Select(r => r.File!).ToList(), diff.Of(ListRowKind.TurnOn).Select(r => r.File!).ToList());
            // Exactly what was shown, or nothing: a version can go from its platform in the meantime
            if (plan.ByHand.Count + plan.Unavailable.Count > 0)
            {
                foreach (var (key, name) in await NamesOf(f.List)) f.Names[key] = name;
                Save();
                await LookAsync(instance);
                throw new ModPlatformException("Some of these mods can't be downloaded anymore. The list is up to date now: have another look at it.");
            }
            var made = await changes.ApplyAsync(instance, plan, f.List.By.Length > 0 ? $"Before matching {f.List.By}'s mods" : "Before matching a friend's mods");
            if (!made.Stopped && FollowingOf(instance) is { } now)
            {
                (now.Undo, now.Refused, now.BaseBefore, now.Base, now.IsFresh) = (made.Snapshot, "", now.Base, ListCompare.KeysIn(f.List).ToList(), now.Rev != f.Rev);
                Save();
            }
            await LookAfreshAsync(instance);
            return made;
        }
    }

    public bool CanPutBack(InstanceViewModel instance) => _services.ModChanges.CanPutBack(instance, FollowingOf(instance)?.Undo);

    /// <summary>Undoes the last match.</summary>
    public async Task PutBackAsync(InstanceViewModel instance)
    {
        if (_looking.TryGetValue(instance.Id, out var going)) await going;
        if (FollowingOf(instance) is not { Undo: { } undo } f) return;
        await _services.ModChanges.PutBackAsync(instance, undo);
        (f.Undo, f.Base, f.BaseBefore) = (null, f.BaseBefore, null); // (as if that match never was)
        Save();
        await LookAfreshAsync(instance);
        Refuse(instance); // (they just undid it: not asked again until the list changes)
    }

    /// <summary>"Not now": Play doesn't ask about these same changes again.</summary>
    public void Refuse(InstanceViewModel instance)
    {
        if (FollowingOf(instance) is not { } f || DiffOf(instance) is not { } diff) return;
        f.Refused = diff.Stamp;
        Save();
    }

    /// <summary>
    /// Play was pressed: looks at the friend's list first, and shows what differs, once. "Play without them" holds until
    /// the list changes. Without a connection the game just starts.
    /// </summary>
    public async Task BeforeLaunchAsync(InstanceViewModel instance, CancellationToken ct)
    {
        if (_services.IsDemo || FollowingOf(instance) is not { } f) return;
        instance.Report(new LaunchProgress(f.List.By.Length > 0 ? $"Looking at {Whose(f.List)} mods" : "Looking at your friend's mods"));
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(10));
            if (!await CheckAsync(instance, limit.Token)) await LookAsync(instance);
        }
        catch (Exception ex) when (ex is ShareException or HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            await LookAsync(instance);
        }
        ct.ThrowIfCancellationRequested();
        if (FollowingOf(instance) is not { } now || DiffOf(instance) is not { Count: > 0 } diff || diff.Stamp == now.Refused || !IsSure(instance)) return;
        _services.ModChanges.Starting.Add(instance);
        try
        {
            instance.Report(new LaunchProgress("Waiting for your answer"));
            await FriendModsViewModel.ShowBeforeLaunchAsync(_services, instance, ct);
            while (_services.ModChanges.Going(instance) is { } change) await change;
        }
        finally
        {
            _services.ModChanges.Starting.Remove(instance);
        }
        ct.ThrowIfCancellationRequested();
    }

    /// <summary>A game started: this is the list it's played with. Friends get it now.</summary>
    public void GameStarted(InstanceViewModel instance) => _ = SendQuietlyAsync(instance);

    /// <summary>A game stopped: a list that changed meanwhile is worth saying now.</summary>
    public void GameStopped(InstanceViewModel instance)
    {
        if (FollowingOf(instance) is not null) _ = CheckQuietlyAsync(instance);
    }

    /// <summary>What a mod's row says about the friend's list, or that friends don't get the mod. Null for most.</summary>
    public Controls.ModListLabel? LabelFor(InstanceViewModel instance, string file, bool enabled)
    {
        if (ModsOf(instance)?.Mods.FirstOrDefault(m => m.Mod.FileName == file && m.Mod.Enabled == enabled) is not { } mod) return null; // (turned on or off just now)
        if (FollowingOf(instance) is { } f && DiffOf(instance)?.Rows.FirstOrDefault(r => r.File == file) is { } row)
        {
            var whose = Whose(f.List);
            Controls.ModListLabel? label = row.Kind switch
            {
                ListRowKind.Change => new($"{(row.To.Length is > 0 and <= 16 ? row.To : "Another version")} on the list", $"On {whose} list it's another version", IsAccent: true),
                ListRowKind.TurnOn => new("On the list", $"It's off here, and on {whose} list", IsAccent: true),
                ListRowKind.TurnOff => new("Not on the list", $"Matching {whose} list turns it off", IsAccent: true),
                ListRowKind.LeftAlone => new("Left alone", "You chose to leave it as it is"),
                _ => null,
            };
            if (label is not null) return label;
        }
        return SharingOf(instance) is { IsShared: true } share && enabled && IsSkipped(mod, share) ? new("Not shared", "You left it out of the list your friends get") : null;
    }

    // ------------------------------------------------------------ sharing an instance's own mods

    /// <summary>The name friends see: the one typed, or the account's until then.</summary>
    public string MyName
    {
        get => _kept.Name ?? _services.Accounts.Active?.Username ?? "";
        set
        {
            if (value.Trim() == MyName) return;
            _kept.Name = value.Trim();
            Save();
            foreach (var instance in Used()) SendSoon(instance);
        }
    }

    public SharingState SharingOf(InstanceViewModel instance) => _kept.Sharing.GetValueOrDefault(instance.Id) ?? new SharingState();

    /// <summary>Changes what's kept about sharing an instance (its note, what's left out).</summary>
    public void Edit(InstanceViewModel instance, Action<SharingState> change)
    {
        var share = SharingOf(instance);
        change(share);
        _kept.Sharing[instance.Id] = share;
        Save();
        Tell(instance);
        SendSoon(instance);
    }

    public string? CodeOf(InstanceViewModel instance) => SharingOf(instance).IsShared ? _keys.Get(instance.Id)?.Code : null;

    public static bool IsSkipped(KnownMod mod, SharingState share) => ListCompare.KeysOf(mod).Any(share.Skip.Contains);

    /// <summary>The mods friends get: those turned on, without the ones left out.</summary>
    public IReadOnlyList<KnownMod> ChosenOf(InstanceViewModel instance) =>
        ModsOf(instance) is { } mine && SharingOf(instance) is var share ? mine.Mods.Where(m => m.Mod.Enabled && !IsSkipped(m, share)).ToList() : Array.Empty<KnownMod>();

    /// <summary>What friends don't have yet, or null when it isn't shared.</summary>
    public SentChanges? UnsentOf(InstanceViewModel instance) =>
        SharingOf(instance) is { IsShared: true } share ? SentChanges.Between(share.Sent, ChosenOf(instance).Select(SentMod.Of).ToList()) : null;

    private string AboutOf(InstanceViewModel instance, SharingState share) =>
        string.Join('\n', instance.Name, instance.GameVersion, instance.LoaderName, instance.LoaderVersion, MyName, share.Note);

    /// <summary>Sends the list as it is now, if anything in it changed. Gives what changed.</summary>
    /// <param name="newCode">Starts sharing: makes a code when there's none.</param>
    public async Task<SentChanges?> SendAsync(InstanceViewModel instance, bool newCode = false, CancellationToken ct = default)
    {
        if (_services.IsDemo) throw new ShareException(AfterTour);
        await LookAfreshAsync(instance);
        await _sending.WaitAsync(ct); // (one after the other, so nothing goes twice)
        try
        {
            if (ModsOf(instance) is not { } mine) throw new ShareException(ProblemOf(instance) ?? "Its mods couldn't be read. Try again.");
            if (!mine.Complete) throw new ShareException("Modrinth couldn't be reached to look its mods up. Try again later.");
            var share = SharingOf(instance);
            var chosen = ChosenOf(instance);
            if (chosen.Count == 0) throw new ShareException("There are no mods to share.");
            // (Modrinth's copy of the same file, when it has one: CurseForge's needs an API key, which friends may not have)
            var known = chosen.Where(m => m.Keys.Count > 0).Select(m => m.Keys.FirstOrDefault(k => k.Source == ModSource.Modrinth) ?? m.Keys[0]).DistinctBy(k => (k.Source, k.ProjectId)).ToList();
            var others = chosen.Where(m => m.Keys.Count == 0).ToList();
            if (known.Count > SharedList.MostMods) throw new ShareException($"A list holds {SharedList.MostMods} mods at most. Leave some out.");
            if (others.Count > SharedList.MostOthers) throw new ShareException($"A list holds {SharedList.MostOthers} mods that aren't on Modrinth or CurseForge at most. Leave some out.");
            var now = chosen.Select(SentMod.Of).ToList();
            var about = AboutOf(instance, share);
            var what = share.IsShared ? SentChanges.Between(share.Sent, now) : null;
            var keys = _keys.Get(instance.Id) is { Stopped: false } its ? its : null;
            if (keys is null && !newCode) throw new ShareException("Modal can't read this list's key anymore. Share the instance again to get a new link.");
            // (sent again once a month although nothing changed: friends can tell it's still kept, and the server doesn't delete it)
            if (keys is not null && what is { Count: 0 } && share.About == about && DateTimeOffset.UtcNow - share.Time < SendAgainAfter) return null;

            var time = DateTimeOffset.UtcNow;
            keys ??= ShareKeys.Create();
            _keys.Set(instance.Id, keys); // (kept before it's used: a list nobody has the key of could never be changed or stopped)
            var list = new SharedList(instance.Name, MyName, instance.GameVersion, instance.Loader, instance.LoaderVersion ?? "", time, share.Note,
                known.Select(k => new SharedMod(k.Source, k.ProjectId, k.VersionId)).ToList(),
                others.Select(m => new SharedOther(m.Mod.DisplayName, m.Mod.Version ?? "", m.Traits.Ids.FirstOrDefault() ?? "")).ToList());
            try
            {
                await _client.PublishAsync(keys, list, ct);
            }
            finally
            {
                _keys.Set(instance.Id, keys); // (its number has gone up, whatever came of it)
            }
            share = SharingOf(instance); // (the note or what's left out can have changed meanwhile: that goes with the next one)
            (share.IsShared, share.Time, share.Sent, share.About) = (true, time, now, about);
            _kept.Sharing[instance.Id] = share;
            Save();
            WatchIfUsed();
            Tell(instance);
            return what;
        }
        finally
        {
            _sending.Release();
        }
    }

    private void SendSoon(InstanceViewModel instance)
    {
        if (SharingOf(instance) is { IsShared: true, ByHand: false }) Soon(_sendDue, instance, SendAfter, () => SendQuietlyAsync(instance));
    }

    /// <summary>The player's changes go to their friends by themselves.</summary>
    private async Task SendQuietlyAsync(InstanceViewModel instance)
    {
        if (SharingOf(instance) is not { IsShared: true, ByHand: false } || _services.IsDemo) return;
        try
        {
            await SendAsync(instance);
        }
        catch (Exception ex) when (ex is ShareException or HttpRequestException or OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            UsageLog.Note("shared mods", "not sent: " + ex.Message); // (tried again at the next look)
        }
    }

    /// <summary>
    /// Takes the list away: nobody gets it anymore, and the code is over. False when this PC lost the list's key: the
    /// last one sent stays on the server then, until nobody has looked at it for half a year.
    /// </summary>
    public async Task<bool> StopSharingAsync(InstanceViewModel instance)
    {
        var stopped = false;
        await _sending.WaitAsync();
        try
        {
            if (_keys.Get(instance.Id) is { } keys)
            {
                await _client.StopAsync(keys, default);
                stopped = true;
            }
            _keys.Set(instance.Id, null);
        }
        finally
        {
            _sending.Release();
        }
        if (_sendDue.Remove(instance.Id, out var due)) due.Dispose();
        var share = SharingOf(instance);
        (share.IsShared, share.Sent, share.About) = (false, new(), "");
        Save();
        Tell(instance);
        return stopped;
    }

    /// <summary>A deleted instance's list goes as well, once the server can be reached.</summary>
    private async Task StopQuietlyAsync(string id)
    {
        try
        {
            if (_keys.Get(id) is { } keys) await _client.StopAsync(keys, default);
            _keys.Set(id, null);
            _kept.ToStop.Remove(id);
            Save();
        }
        catch (Exception ex) when (ex is ShareException or OperationCanceledException)
        {
            // (tried again the next time)
        }
    }
}
