using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Core.Modules;
using Modal.Services;
using Modal.UI.Icons;

namespace Modal.ViewModels;

/// <summary>
/// One module in Settings › Modules: its row, what it's allowed to do, its options, and its sandbox while it runs
/// (worked one call at a time, off the UI thread), with what it shows elsewhere: its page, its Discover tab, its pop-ups.
/// </summary>
public sealed partial class ModuleViewModel : ObservableObject
{
    private const int MaxLogLines = 120;
    private static readonly TimeSpan SearchTimeout = TimeSpan.FromSeconds(20);

    private readonly ModuleHost _host;
    private ModuleSource _source;
    private ModuleSandbox? _sandbox;
    private Task _queue = Task.CompletedTask;
    private readonly object _queueLock = new(); // replies from the internet arrive on other threads
    private readonly Bridge _bridge;
    private readonly Dictionary<int, TaskCompletionSource<IReadOnlyList<ModuleResult>>> _searches = new();
    private int _searchSeq;

    public ModuleViewModel(ModuleHost host, ModuleSource source)
    {
        _host = host;
        _source = source;
        _bridge = new Bridge(this);
        _isOn = host.IsOn(this);
        Options = BuildOptions();
        Permissions = BuildPermissions();
    }

    public ModuleManifest Manifest => _source.Manifest;
    public string Id => _source.Manifest.Id;
    public string Name => _source.Manifest.Name;
    public string Version => _source.Manifest.Version;
    public string Author => _source.Manifest.Author ?? "Unknown author";
    public string Description => _source.Manifest.Description ?? "";
    public bool HasDescription => Description.Length > 0;
    public string IconName => _source.Manifest.Icon ?? "package";
    public LucideIconKind Icon => IconFor(IconName);
    public IBrush Tint => TintFor(Id);

    /// <summary>
    /// Verified: made by Modal, or one Modal checked and signed (its code, not what it says
    /// about itself).
    /// </summary>
    public bool IsVerified => ModuleCatalog.IsVerified(_source);

    /// <summary>Made by Modal: it comes with it, or with the library (<see cref="ModuleCatalog.IsBuiltIn"/>).</summary>
    public bool IsBuiltIn => ModuleCatalog.IsBuiltIn(_source);

    /// <summary>It was signed by Modal, but Modal has since withdrawn that.</summary>
    public bool IsWithdrawn => ModuleTrust.IsWithdrawn(_source);

    public ModuleSource Source => _source;

    /// <summary>The withdrawn list changed: the badge and notes look again.</summary>
    internal void TrustChanged()
    {
        OnPropertyChanged(nameof(IsVerified));
        OnPropertyChanged(nameof(IsWithdrawn));
    }
    public bool IsDev => _source.IsDev;
    public string? DevFolder => _source.DevFolder;
    public bool IsSupported => _source.Manifest.IsSupported;

    /// <summary>Under its name: its id and author, for telling two of the same name apart.</summary>
    public string Byline => $"{Id} · by {Author}";

    /// <summary>What it asks for, each with a switch (what's off, it doesn't get).</summary>
    public IReadOnlyList<ModulePermissionViewModel> Permissions { get; private set; }
    public bool HasPermissions => _source.Manifest.Everything.Any();

    /// <summary>Whether the player left <paramref name="permission"/> on (and this Modal offers it).</summary>
    public bool Has(string permission) => _host.GrantsOf(this).Contains(permission) && ModuleManifest.KnownPermissions.Contains(permission);

    /// <summary>Whether the player lets it see this instance (all of them, unless they chose some).</summary>
    public bool Sees(string instance) => _host.ScopeOf(Id) is not { } chosen || chosen.Contains(instance);

    // ------------------------------------------------------------ which instances

    private static readonly HashSet<string> AboutInstances = new()
    {
        "instance.tab", "screens", "menus", "events", "launch.check", "multiplayer", "worlds", "worlds.manage", "screenshots", "screenshots.manage", "logs",
    };

    /// <summary>It does something with instances, so which ones is worth choosing.</summary>
    public bool HasScope => Manifest.Everything.Any(p => AboutInstances.Contains(p) || p.StartsWith("instances.", StringComparison.Ordinal));

    public bool SeesAll
    {
        get => _host.ScopeOf(Id) is null;
        set
        {
            if (value == SeesAll) return;
            // Choosing starts from what it has: every one ticked
            _host.SetScope(this, value ? null : _host.AllInstances.Select(i => i.Id).ToList());
            ScopeChanged();
        }
    }

    public bool ChoosesInstances => !SeesAll;

    public IReadOnlyList<ModuleInstanceChoice> InstanceChoices => SeesAll ? Array.Empty<ModuleInstanceChoice>()
        : _host.AllInstances.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).Select(i => new ModuleInstanceChoice(i.Name, i.Subtitle, Sees(i.Id), on =>
        {
            var chosen = _host.ScopeOf(Id)?.ToList() ?? new List<string>();
            if (on && !chosen.Contains(i.Id)) chosen.Add(i.Id);
            if (!on) chosen.Remove(i.Id);
            _host.SetScope(this, chosen);
        })).ToList();

    private void ScopeChanged()
    {
        OnPropertyChanged(nameof(SeesAll));
        OnPropertyChanged(nameof(ChoosesInstances));
        OnPropertyChanged(nameof(InstanceChoices));
    }

    // ------------------------------------------------------------ keys, updates

    /// <summary>The keys it uses while Modal is in front ("Ctrl+Shift+B  Back up now").</summary>
    public IReadOnlyList<string> Shortcuts { get; private set; } = Array.Empty<string>();
    public bool HasShortcuts => Shortcuts.Count > 0;

    internal void ShowShortcuts(IReadOnlyList<ModuleShortcut> shortcuts)
    {
        Shortcuts = shortcuts.Select(s => s.Text).ToList();
        OnPropertyChanged(nameof(Shortcuts));
        OnPropertyChanged(nameof(HasShortcuts));
    }

    public bool HasUpdates => Manifest.Updates is not null && !IsDev;
    public string UpdatesText => HasUpdates ? $"Asks {new Uri(Manifest.Updates!).IdnHost}, which sees your IP address. Modal shows what a new version asks for before it's added." : "";

    public bool ChecksDaily
    {
        get => _host.ChecksDaily(Id);
        set
        {
            if (value == ChecksDaily) return;
            _host.SetChecksDaily(this, value);
            OnPropertyChanged();
        }
    }

    [RelayCommand]
    private Task CheckForUpdate() => _host.CheckForUpdateAsync(this, quiet: false);

    public IReadOnlyList<ModuleOptionViewModel> Options { get; private set; }
    public bool HasOptions => Options.Count > 0;

    /// <summary>Why it can't run here (made for a newer Modal, or asking for what modules can't do yet).</summary>
    public string UnsupportedText => _source.Manifest.Api > ModuleManifest.ApiVersion
        ? $"Made for a newer Modal (module API {_source.Manifest.Api}). It stays off until Modal can run it."
        : "It asks for something modules can't do yet, so it stays off.";

    // ------------------------------------------------------------ its page and tab

    /// <summary>Its page in the sidebar: declared, allowed, and running.</summary>
    public bool HasPage => Manifest.Sidebar is not null && Has("sidebar") && IsRunning;

    /// <summary>Its tab in Discover: declared, allowed, and running.</summary>
    public bool HasDiscoverTab => Manifest.Discover is not null && Has("discover") && IsRunning;

    /// <summary>Its section in Settings: declared, allowed, and running.</summary>
    public bool HasSettingsTab => Manifest.Settings is not null && Has("settings") && IsRunning;

    /// <summary>Its tab on instances' pages: declared, allowed, and running.</summary>
    public bool HasInstanceTab => Manifest.InstanceTab is not null && Has("instance.tab") && IsRunning;

    // ------------------------------------------------------------ its parts in Modal's screens

    /// <summary>Parts in another screen are kept small: at most this many.</summary>
    public const int MaxSlotNodes = 200;

    /// <summary>And a button beside Modal's, or a label on a row, is next to nothing.</summary>
    public const int MaxPieceNodes = 20;

    /// <summary>It adds a part to <paramref name="slot"/>: declared, allowed, and running (the player may still have hidden it there).</summary>
    public bool HasSlot(string slot) => IsRunning && Manifest.Slots.Contains(slot) && Has("screens")
        && (ModuleManifest.NeededFor(slot) is not { Count: > 0 } needed || needed.Any(Has));

    private readonly Dictionary<string, ModuleNode> _slotNodes = new(); // "slot|context"

    /// <summary>It drew its part in a slot again (the slot, and what it was drawn for).</summary>
    public event Action<string, string>? SlotDrawn;

    public ModuleNode? SlotNode(string slot, string context) => _slotNodes.GetValueOrDefault(slot + "|" + context);

    /// <summary>Its part in <paramref name="slot"/>, drawn again for what the screen shows (<paramref name="infoJson"/>).</summary>
    internal void RenderSlot(string slot, string context, string infoJson)
    {
        if (slot.StartsWith("instance.", StringComparison.Ordinal) && !Sees(context)) return;
        if (_sandbox is { } sandbox) Enqueue(sandbox, () => sandbox.RenderSlot(slot, context, infoJson));
    }

    /// <summary>A row that showed it is gone: what it drew there needn't be kept.</summary>
    internal void ForgetRow(string slot, string context) => _slotNodes.Remove(slot + "|" + context);

    /// <summary>Where the player hid its parts (Settings › Modules says so, with a way back).</summary>
    public IReadOnlyList<string> HiddenSlots => Manifest.Slots.Where(s => _host.IsSlotHidden(this, s)).ToList();
    public bool HasHiddenSlots => HiddenSlots.Count > 0;
    public string HiddenSlotsText => "Hidden from " + string.Join(", ", HiddenSlots.Select(s => Translation.Text(SlotName(s)) ?? SlotName(s)));

    [RelayCommand]
    private void ShowSlotsAgain() => _host.ShowSlotsAgain(this);

    internal void HiddenSlotsChanged()
    {
        OnPropertyChanged(nameof(HiddenSlots));
        OnPropertyChanged(nameof(HasHiddenSlots));
        OnPropertyChanged(nameof(HiddenSlotsText));
    }

    // ------------------------------------------------------------ what it changes of Modal's own

    /// <summary>Which run of it this is (null: it's stopped), so nothing an earlier one asked for happens in this one.</summary>
    internal object? Run => _sandbox;

    public bool HasParts => PartsText.Length > 0;

    /// <summary>What it removed and changed of Modal's pages (Settings › Modules says so, with a way back).</summary>
    public string PartsText
    {
        get
        {
            var (gone, changed) = (PartNames(_host.PartsOf(this, true)), PartNames(_host.PartsOf(this, false)));
            if (gone.Length + changed.Length == 0) return "";
            if (ArePartsKept) return "It would change parts of Modal. You put Modal's own back.";
            return string.Join("\n", new[] { gone.Length > 0 ? "Removed from " + gone : "", changed.Length > 0 ? "Changed on " + changed : "" }.Where(l => l.Length > 0));
        }
    }

    /// <summary>Parts of Modal in words, page by page: "Home (Play, Worlds), Skins (Edit)", in the order the pages come.</summary>
    internal static string PartNames(IEnumerable<string> ids)
    {
        var wanted = ids.ToHashSet();
        static string Say(string words) => Translation.Text(words) ?? words;
        return string.Join(", ", ModuleParts.All.Where(p => wanted.Contains(p.Id)).GroupBy(p => p.Page).Select(g => $"{Say(g.Key)} ({string.Join(", ", g.Select(p => Say(p.Name)))})"));
    }

    public bool ArePartsKept => _host.ArePartsKept(this);
    public string PartsButtonText => ArePartsKept ? "Let it change them" : "Put Modal's back";

    [RelayCommand]
    private void KeepParts() => _host.KeepParts(this, !ArePartsKept);

    internal void PartsChanged()
    {
        OnPropertyChanged(nameof(HasParts));
        OnPropertyChanged(nameof(PartsText));
        OnPropertyChanged(nameof(ArePartsKept));
        OnPropertyChanged(nameof(PartsButtonText));
    }

    /// <summary>A place in Modal's screens, in words.</summary>
    public static string SlotName(string slot) => slot switch
    {
        "home" => "Home",
        "instances" => "Instances",
        "instance.content" => "an instance's Content tab",
        "instance.logs" => "an instance's Logs tab",
        "instance.settings" => "an instance's Settings tab",
        "servers" => "My servers",
        "server" => "a server's page",
        "screenshots" => "Screenshots",
        "skins" => "Skins",
        "project" => "a project's page in Discover",
        "discover" => "Discover",
        "home.buttons" => "the buttons on Home",
        "instances.buttons" => "the buttons on Instances",
        "instance.buttons" => "the buttons on an instance's page",
        "servers.buttons" => "the buttons on My servers",
        "server.buttons" => "the buttons on a server's page",
        "screenshots.buttons" => "the buttons on Screenshots",
        "skins.buttons" => "the buttons on Skins",
        "discover.buttons" => "the buttons on Discover",
        "project.buttons" => "the buttons on a project's page",
        "instance.row" => "your instances' names",
        "mod.row" => "the names of what's in an instance",
        "world.row" => "your worlds' names",
        "server.row" => "your servers' names",
        "result.row" => "the results in Discover",
        _ => slot,
    };

    // What it last drew on each instance's page (by instance id); an instance's page listens for its own
    private readonly Dictionary<string, ModuleNode> _instanceNodes = new();

    /// <summary>It drew its tab for an instance again (the instance's id).</summary>
    public event Action<string>? InstanceTabDrawn;

    public ModuleNode? InstanceNode(string instance) => _instanceNodes.GetValueOrDefault(instance);

    /// <summary>Its tab on <paramref name="instance"/>'s page, drawn again (it was opened).</summary>
    internal void RenderInstance(InstanceViewModel instance)
    {
        if (!Sees(instance.Id)) return;
        var info = System.Text.Json.JsonSerializer.Serialize(new { id = instance.Id, name = instance.Name, version = instance.GameVersion, loader = instance.LoaderName, running = instance.IsRunning });
        if (_sandbox is { } sandbox) Enqueue(sandbox, () => sandbox.RenderInstance(instance.Id, info));
    }

    /// <summary>Its section in Settings, as it last drew it.</summary>
    [ObservableProperty] private ModuleNode? _settingsNode;

    /// <summary>Its page, as it last drew it.</summary>
    [ObservableProperty] private ModuleNode? _pageNode;

    /// <summary>
    /// It may reach its sites, but the player hasn't agreed yet: its tab or page asks first (what those sites see, and
    /// that Modal doesn't check what they send).
    /// </summary>
    public bool NeedsNetworkAgreement => Has("network") && !_host.IsNetworkAgreed(Id);

    public string Hosts => string.Join(", ", Manifest.Network);

    public void AgreeToNetwork()
    {
        _host.AgreeNetwork(this);
        OnPropertyChanged(nameof(NeedsNetworkAgreement));
    }

    // ------------------------------------------------------------ state

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(HasStatus), nameof(IsDimmed))]
    private bool _isOn;

    partial void OnIsOnChanged(bool value)
    {
        if (_applying) return;
        _host.SetOn(this, value);
    }

    private bool _applying;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError), nameof(StatusText), nameof(HasStatus))]
    private string? _error;

    public bool HasError => Error is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPage), nameof(HasDiscoverTab), nameof(HasSettingsTab), nameof(HasInstanceTab))]
    private bool _isRunning;

    partial void OnIsRunningChanged(bool value) => _host.SurfacesChanged();

    [ObservableProperty]
    private bool _isExpanded;

    [ObservableProperty]
    private bool _isConfirmingRemove;

    /// <summary>The line under its name when something's wrong (shown instead of the description).</summary>
    public string? StatusText => !IsSupported ? "Needs a newer Modal" : IsPaused && IsOn ? "Paused" : HasError && IsOn ? "Stopped after an error" : null;
    public bool HasStatus => StatusText is not null;
    public bool IsDimmed => !IsOn || !IsSupported || IsPaused;

    /// <summary>Every module is paused (Settings › Modules, or this start): on, but not running.</summary>
    private bool IsPaused => _host.IsPaused;

    internal void PauseChanged()
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(HasStatus));
        OnPropertyChanged(nameof(IsDimmed));
    }
    public bool CanToggle => IsSupported && !IsDev;

    public ObservableCollection<string> Log { get; } = new();
    public bool HasLog => Log.Count > 0;

    [RelayCommand]
    private void ToggleExpanded()
    {
        IsExpanded = !IsExpanded;
        if (!IsExpanded) IsConfirmingRemove = false;
    }

    [RelayCommand]
    private void AskRemove() => IsConfirmingRemove = true;

    [RelayCommand]
    private void KeepIt() => IsConfirmingRemove = false;

    [RelayCommand]
    private void Remove()
    {
        _host.Remove(this);
        _host.Toasts.Success(IsDev ? $"{Name} unloaded" : $"{Name} removed", IsDev ? "Its folder is still there." : "The data it kept went with it.");
    }

    [RelayCommand]
    private void Retry() => _host.Start(this);

    [RelayCommand]
    private void Reload() => _host.Reload(this);

    [RelayCommand]
    private void SendTest() => _host.SendTest(this);

    // ------------------------------------------------------------ running

    internal void Start(ModuleStorage storage, IReadOnlyDictionary<string, string> options)
    {
        Stop();
        Error = null;
        _secrets = null;
        var sandbox = new ModuleSandbox(_source, _bridge, storage, options, _host.GrantsOf(this), _host.AppInfo);
        _sandbox = sandbox;
        IsRunning = true;
        Enqueue(sandbox, () =>
        {
            _clickedPopups.Clear();
            _clickedWaits.Clear();
            sandbox.Start();
        });
    }

    private ModuleSecrets? _secrets;

    /// <summary>More was allowed while it runs: it has it from now on, and its switches show it.</summary>
    internal void GrantNow(string permission)
    {
        if (_sandbox is { } sandbox) Enqueue(sandbox, () => sandbox.Grant(permission));
        RefreshPermissions();
    }

    internal void Message(int token, string from, string json)
    {
        if (_sandbox is { } sandbox) Enqueue(sandbox, () => sandbox.Message(token, from, json));
    }

    internal void Socket(int id, string kind, string data)
    {
        if (_sandbox is { } sandbox) Enqueue(sandbox, () => sandbox.Socket(id, kind, data));
    }

    internal void Raise(string name, object payload)
    {
        if (_sandbox is { } sandbox) Enqueue(sandbox, () => sandbox.Raise(name, payload));
    }

    /// <summary>One of its parts was pressed (on its page, in a pop-up, in Discover). <paramref name="clicked"/>: a button, clicked by you.</summary>
    public void Press(string surface, int function, string? valueJson = null, bool clicked = false)
    {
        if (_sandbox is { } sandbox)
            Enqueue(sandbox, () =>
            {
                // A button on its page, tab, Discover or a note starts a click; one in a pop-up that click opened carries it on
                var fromClick = clicked && (surface is "page" or "discover" or "settings" or "shortcuts"
                    || surface.StartsWith("menus:", StringComparison.Ordinal)
                    || surface.StartsWith("instance:", StringComparison.Ordinal) || surface.StartsWith("notify:", StringComparison.Ordinal)
                    || surface.StartsWith("slot:", StringComparison.Ordinal)
                    || surface.StartsWith("popup:", StringComparison.Ordinal) && int.TryParse(surface.AsSpan(6), out var popup) && _clickedPopups.Contains(popup));
                // Any button you click lets it copy, open a page or a file window; only these let it pop up without a limit
                RunFor(clicked ? new Click(DateTime.UtcNow, fromClick) : null, () => sandbox.Press(surface, function, valueJson));
            });
    }

    /// <summary>A click of yours that a call runs for: when it was, and whether it can open pop-ups without the limit.</summary>
    private readonly record struct Click(DateTime At, bool ForPopups);

    // Pop-ups from a click you made aren't limited. All of this is only touched on the module's queue, one call at a time.
    private static readonly TimeSpan ClickLasts = TimeSpan.FromMinutes(2);
    private Click? _running;
    private DateTime? RunningFromClick => _running is { ForPopups: true } click ? click.At : null;
    private readonly HashSet<int> _clickedPopups = new();
    private readonly Dictionary<int, Click> _clickedWaits = new();

    private void RunFor(Click? click, Action call)
    {
        _running = click;
        try
        {
            call();
        }
        finally
        {
            _running = null;
        }
    }

    /// <summary>An answer it asked for during a click is still part of that click, for a while: long enough to look something up, not long enough to keep a click forever.</summary>
    private Click? ClickBehind(int id) =>
        _clickedWaits.Remove(id, out var click) && DateTime.UtcNow - click.At < ClickLasts ? click : null;

    /// <summary>Its page, drawn again (when it's opened).</summary>
    internal void RenderPage()
    {
        if (_sandbox is { } sandbox) Enqueue(sandbox, () => sandbox.RenderPage());
    }

    internal void RenderSettings()
    {
        if (_sandbox is { } sandbox) Enqueue(sandbox, () => sandbox.RenderSettings());
    }

    internal void CompleteAction(int id, bool ok, string payload)
    {
        if (_sandbox is { } sandbox) Enqueue(sandbox, () => RunFor(ClickBehind(id), () => sandbox.CompleteAction(id, ok, payload)));
    }

    internal void PopupClosed(int id)
    {
        if (_sandbox is { } sandbox)
            Enqueue(sandbox, () =>
            {
                _clickedPopups.Remove(id);
                sandbox.PopupClosed(id);
            });
    }

    internal void CompleteHttp(int id, bool ok, string payload)
    {
        if (_sandbox is { } sandbox) Enqueue(sandbox, () => RunFor(ClickBehind(id), () => sandbox.CompleteHttp(id, ok, payload)));
    }

    /// <summary>New lines from a log or console it watches.</summary>
    internal void Feed(string key, string linesJson)
    {
        if (_sandbox is { } sandbox) Enqueue(sandbox, () => sandbox.Feed(key, linesJson));
    }

    // ------------------------------------------------------------ timers

    private const int MaxTimers = 50;
    private readonly Dictionary<int, Timer> _timers = new();

    private void StartTimer(ModuleSandbox sandbox, int id, double milliseconds, bool repeat)
    {
        // A timeout as soon as it likes (but never at once); an interval at most once a second; neither past a week
        var due = TimeSpan.FromMilliseconds(Math.Clamp(double.IsFinite(milliseconds) ? milliseconds : 0, repeat ? 1000 : 10, 7 * 24 * 3600 * 1000.0));
        lock (_timers)
        {
            if (_timers.Count >= MaxTimers) throw new ModuleException($"A module can have at most {MaxTimers} timers at once.");
            var timer = new Timer(_ =>
            {
                if (!repeat) lock (_timers) _timers.Remove(id);
                Enqueue(sandbox, () => sandbox.FireTimer(id));
            }, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _timers[id] = timer;
            timer.Change(due, repeat ? due : Timeout.InfiniteTimeSpan);
        }
    }

    private void ClearTimer(int id)
    {
        lock (_timers)
            if (_timers.Remove(id, out var timer)) timer.Dispose();
    }

    private void StopTimers()
    {
        lock (_timers)
        {
            foreach (var timer in _timers.Values) timer.Dispose();
            _timers.Clear();
        }
    }

    // ------------------------------------------------------------ before a game starts

    private readonly Dictionary<int, TaskCompletionSource<string?>> _launchChecks = new();
    private int _launchSeq;

    /// <summary>
    /// "launch.check": what it has to say before <paramref name="gameJson"/> starts, as {title, text} JSON, or null. It
    /// has <paramref name="timeout"/> to answer; a module that doesn't, or fails, says nothing.
    /// </summary>
    internal async Task<string?> CheckLaunchAsync(string gameJson, TimeSpan timeout)
    {
        if (_sandbox is not { } sandbox || !Has("launch.check")) return null;
        var token = ++_launchSeq;
        var answer = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_launchChecks) _launchChecks[token] = answer;
        try
        {
            Enqueue(sandbox, () => sandbox.LaunchCheck(token, gameJson));
            return await answer.Task.WaitAsync(timeout);
        }
        catch (TimeoutException)
        {
            AddLog($"It took longer than {timeout.TotalSeconds:0.#} s to answer before a game started, so the game started.");
            return null;
        }
        finally
        {
            lock (_launchChecks) _launchChecks.Remove(token);
        }
    }

    private readonly Dictionary<int, (TaskCompletionSource<string?> Done, Action<string> Status)> _launchSteps = new();

    /// <summary>
    /// "launch.check": what it does first before <paramref name="gameJson"/> starts. Ends when it's done (or stops, or
    /// has nothing to do); <see cref="TimeoutException"/> when it takes too long.
    /// </summary>
    internal async Task BeforeLaunchAsync(string gameJson, Action<string> status, TimeSpan limit, CancellationToken ct)
    {
        if (_sandbox is not { } sandbox) return;
        var token = ++_launchSeq;
        var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_launchSteps) _launchSteps[token] = (done, status);
        try
        {
            Enqueue(sandbox, () => sandbox.BeforeLaunch(token, gameJson));
            await done.Task.WaitAsync(limit, ct);
        }
        finally
        {
            lock (_launchSteps) _launchSteps.Remove(token);
        }
    }

    // ------------------------------------------------------------ what it used

    private readonly Dictionary<string, DateTime> _used = new();

    /// <summary>It just used <paramref name="permission"/>: the switch for it says when (any thread).</summary>
    internal void Used(string permission)
    {
        var now = DateTime.Now;
        lock (_used) _used[permission] = now;
        Dispatcher.UIThread.Post(() =>
        {
            foreach (var p in Permissions) if (p.Key == permission) p.LastUsed = now;
        });
    }

    internal DateTime? LastUsed(string permission)
    {
        lock (_used) return _used.TryGetValue(permission, out var at) ? at : null;
    }

    /// <summary>Its Discover tab's search: what it answered, or why not (it took too long, it failed).</summary>
    internal async Task<IReadOnlyList<ModuleResult>> SearchAsync(string query, CancellationToken ct)
    {
        if (_sandbox is not { } sandbox) throw new ModuleException($"{Name} isn't running.");
        var token = ++_searchSeq;
        var answer = new TaskCompletionSource<IReadOnlyList<ModuleResult>>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_searches) _searches[token] = answer;
        try
        {
            Enqueue(sandbox, () => sandbox.Search(query, token));
            return await answer.Task.WaitAsync(SearchTimeout, ct);
        }
        catch (TimeoutException)
        {
            throw new ModuleException($"{Name} took too long to answer.");
        }
        finally
        {
            lock (_searches) _searches.Remove(token);
        }
    }

    private void Answer(int token, Func<IReadOnlyList<ModuleResult>> results, string? failure)
    {
        TaskCompletionSource<IReadOnlyList<ModuleResult>>? answer;
        lock (_searches) _searches.TryGetValue(token, out answer);
        if (answer is null) return;
        if (failure is not null) answer.TrySetException(new ModuleException(failure));
        else
        {
            try { answer.TrySetResult(results()); }
            catch (System.Text.Json.JsonException) { answer.TrySetException(new ModuleException("It answered with something Modal can't read.")); }
        }
    }

    internal void Stop()
    {
        var sandbox = _sandbox;
        _sandbox = null;
        IsRunning = false;
        PageNode = null;
        SettingsNode = null;
        StopTimers();
        var drawn = _instanceNodes.Keys.ToList();
        _instanceNodes.Clear();
        foreach (var instance in drawn) InstanceTabDrawn?.Invoke(instance);
        var parts = _slotNodes.Keys.ToList();
        _slotNodes.Clear();
        foreach (var key in parts) SlotDrawn?.Invoke(key[..key.IndexOf('|')], key[(key.IndexOf('|') + 1)..]);
        _host.ClearCard(this);
        _host.StopWatching(this);
        lock (_searches)
            foreach (var answer in _searches.Values) answer.TrySetException(new ModuleException($"{Name} stopped."));
        lock (_launchChecks)
            foreach (var answer in _launchChecks.Values) answer.TrySetResult(null);
        lock (_launchSteps)
            foreach (var step in _launchSteps.Values) step.Done.TrySetResult(null);
        if (sandbox is not null) lock (_queueLock) _queue = _queue.ContinueWith(_ => sandbox.Dispose(), TaskScheduler.Default);
    }

    /// <summary>Runs one call into the sandbox after the ones before it; one that fails stops the module, saying why.</summary>
    private void Enqueue(ModuleSandbox sandbox, Action call)
    {
        lock (_queueLock) _queue = _queue.ContinueWith(_ =>
        {
            if (!ReferenceEquals(_sandbox, sandbox)) return; // stopped or started again since
            try
            {
                call();
            }
            catch (ModuleException ex)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (!ReferenceEquals(_sandbox, sandbox)) return;
                    Stop();
                    Fail(ex.Message);
                });
            }
        }, TaskScheduler.Default);
    }

    internal void Fail(string message)
    {
        Error = message;
        AddLog("Stopped: " + message);
    }

    /// <summary>The same module with newer files (a folder saved in developer mode).</summary>
    internal void Replace(ModuleSource source)
    {
        _source = source;
        Options = BuildOptions();
        Permissions = BuildPermissions();
        OnPropertyChanged(string.Empty);
    }

    /// <summary>What it's allowed changed (in its row): the switches show it, and it starts again with that.</summary>
    internal void RefreshPermissions()
    {
        Permissions = BuildPermissions();
        OnPropertyChanged(nameof(Permissions));
        OnPropertyChanged(nameof(NeedsNetworkAgreement));
        OnPropertyChanged(nameof(HasPage));
        OnPropertyChanged(nameof(HasDiscoverTab));
        OnPropertyChanged(nameof(HasSettingsTab));
        OnPropertyChanged(nameof(HasInstanceTab));
    }

    internal void AddLog(string line)
    {
        Log.Add($"{DateTime.Now:HH:mm:ss}  {line}");
        while (Log.Count > MaxLogLines) Log.RemoveAt(0);
        OnPropertyChanged(nameof(HasLog));
    }

    /// <summary>Puts the switch where Modal says it is without turning it on or off again.</summary>
    internal void ShowOn(bool on)
    {
        _applying = true;
        IsOn = on;
        _applying = false;
    }

    private IReadOnlyList<ModuleOptionViewModel> BuildOptions()
    {
        var values = _host.OptionsOf(Id);
        return _source.Manifest.Options.Select(o => new ModuleOptionViewModel(o, values.TryGetValue(o.Key!, out var v) ? v : o.DefaultValue,
            value => _host.SetOption(this, o.Key!, value))).ToList();
    }

    private IReadOnlyList<ModulePermissionViewModel> BuildPermissions() =>
        ModulePermissionViewModel.For(_source.Manifest, _host.GrantsOf(this), IsDev ? null : (permission, on) => _host.SetGrant(this, permission, on), LastUsed, everything: true);

    // ------------------------------------------------------------ looks

    internal static string Clip(string text, int max)
    {
        text = string.Join(' ', (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.Length <= max ? text : text[..(max - 1)].TrimEnd() + "…";
    }

    /// <summary>A Lucide icon by its web name ("book-open"), or a package.</summary>
    internal static LucideIconKind IconFor(string? name)
    {
        var pascal = string.Concat((name ?? "").Split('-', '_', ' ').Where(p => p.Length > 0).Select(p => char.ToUpperInvariant(p[0]) + p[1..]));
        return Enum.TryParse<LucideIconKind>(pascal, ignoreCase: true, out var kind) && Enum.IsDefined(kind) ? kind : LucideIconKind.Package;
    }

    private readonly Dictionary<string, UI.Controls.IconDrawing> _drawings = new();

    /// <summary>An icon it drew itself, from one of its files (a <see cref="ModuleException"/> says what's wrong with one).</summary>
    internal UI.Controls.IconDrawing DrawingFor(string file)
    {
        if (_drawings.TryGetValue(file, out var made)) return made;
        try
        {
            return _drawings[file] = new(ModuleIcon.Read(file, _source.Files).Parts
                .Select(p => new UI.Controls.IconDrawing.Shape(p.Path, p.Fill, p.EvenOdd, p.Opacity, new Avalonia.Point(p.OriginX, p.OriginY), Moves(p.Hover), Moves(p.Click))).ToList());
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or ArgumentException or InvalidOperationException)
        {
            throw new ModuleException($"Its icon {Clip(file, 40)} has a path Modal can't draw.");
        }

        static UI.Controls.IconDrawing.Moves? Moves(ModuleIconMotion? m) => m is null ? null
            : new(m.Tracks.ToDictionary(t => t.Key, t => (IReadOnlyList<UI.Controls.IconDrawing.Step>)t.Value.Select(k => new UI.Controls.IconDrawing.Step(k.Seconds, k.Value, k.Ease switch
            {
                ModuleIconEase.Linear => UI.Controls.IconDrawing.Easing.Linear,
                ModuleIconEase.In => UI.Controls.IconDrawing.Easing.In,
                ModuleIconEase.Out => UI.Controls.IconDrawing.Easing.Out,
                ModuleIconEase.Spring => UI.Controls.IconDrawing.Easing.Spring,
                _ => UI.Controls.IconDrawing.Easing.InOut,
            })).ToList()));
    }

    /// <summary>Eight hues of one lightness and strength, so no module's tile stands out more than another's.</summary>
    private static readonly Color[] Tints = new double[] { 45, 165, 25, 275, 295, 85, 240, 350 }.Select(h => ThemePalette.FromOklch(0.57, 0.14, h)).ToArray();

    /// <summary>A colour of its own, the same every time (from its id, not from anything it says about itself).</summary>
    internal static IBrush TintFor(string id)
    {
        var hash = 2166136261u;
        foreach (var c in id) hash = (hash ^ c) * 16777619u;
        return new SolidColorBrush(Tints[hash % (uint)Tints.Length]);
    }

    // ------------------------------------------------------------ the way out of the sandbox

    /// <summary>
    /// What the module's calls do, with limits: a few notifications and pop-ups a minute, a few dozen log lines a second;
    /// the rest is left out (and the log says so) so a module can't bury Modal in them. Everything else goes to the host,
    /// which checks it's allowed.
    /// </summary>
    private sealed class Bridge(ModuleViewModel vm) : IModuleBridge
    {
        private readonly Limiter _logs = new(40, TimeSpan.FromSeconds(1));
        private readonly Limiter _notes = new(3, TimeSpan.FromMinutes(1));

        public void Log(string line)
        {
            switch (_logs.Take())
            {
                case Limiter.Result.Yes:
                    Dispatcher.UIThread.Post(() => vm.AddLog(Clip(line, 400)));
                    break;
                case Limiter.Result.JustRanOut:
                    Dispatcher.UIThread.Post(() => vm.AddLog("(more lines this second left out)"));
                    break;
            }
        }

        private bool Take()
        {
            var result = _notes.Take();
            if (result == Limiter.Result.JustRanOut) Log("Notification left out: at most 3 a minute");
            return result == Limiter.Result.Yes;
        }

        public void Notify(string title, string message)
        {
            if (!Take()) return;
            var heading = Clip(title, 60);
            var body = Clip(message, 200);
            // Its name goes on every note, so one can't pass itself off as Modal's own
            vm._host.Toasts.Show(ToastKind.Info, heading.Length > 0 ? heading : vm.Name, (body.Length > 0 ? body + "\n" : "") + $"— {vm.Name}");
            Log($"notify: {heading}");
        }

        public void Card(string title, string text, string icon) =>
            Dispatcher.UIThread.Post(() =>
            {
                if (vm.IsRunning) vm._host.SetCard(vm, title, text, icon);
            });

        public void Popup(int id, string json)
        {
            var popup = ModulePopup.Parse(json);
            var fromClick = vm.RunningFromClick is not null;
            if (fromClick) vm._clickedPopups.Add(id);
            Dispatcher.UIThread.Post(() => vm._host.ShowPopup(vm, id, popup, fromClick));
        }

        public void PopupAgain(int id, string? json)
        {
            var popup = json is null ? null : ModulePopup.Parse(json);
            Dispatcher.UIThread.Post(() => vm._host.RedrawPopup(vm, id, popup));
        }

        public void Page(string json)
        {
            var node = ModuleNode.Parse(json);
            Dispatcher.UIThread.Post(() =>
            {
                if (vm.IsRunning) vm.PageNode = node;
            });
        }

        public void SettingsPage(string json)
        {
            var node = ModuleNode.Parse(json);
            Dispatcher.UIThread.Post(() =>
            {
                if (vm.IsRunning) vm.SettingsNode = node;
            });
        }

        public void Action(int id, string name, string argsJson)
        {
            vm._host.Action(vm, id, name, argsJson, clicked: vm._running is not null);
            if (vm._running is { } click) vm._clickedWaits[id] = click;
        }

        public void Timer(int id, double milliseconds, bool repeat)
        {
            if (vm._sandbox is { } sandbox) vm.StartTimer(sandbox, id, milliseconds, repeat);
        }

        public void ClearTimer(int id) => vm.ClearTimer(id);

        public void NotifyButton(string title, string message, string button, int id, int fn)
        {
            if (!Take()) return;
            var heading = Clip(title, 60);
            var body = Clip(message, 200);
            var surface = "notify:" + id;
            vm._host.Toasts.Show(ToastKind.Info, heading.Length > 0 ? heading : vm.Name, (body.Length > 0 ? body + "\n" : "") + $"— {vm.Name}",
                Clip(button, 20) is { Length: > 0 } b ? b : "Open", () => vm.Press(surface, fn, clicked: true));
            Log($"notify: {heading}");
        }

        public void InstanceTab(string instance, string json)
        {
            var node = ModuleNode.Parse(json);
            Dispatcher.UIThread.Post(() =>
            {
                if (!vm.IsRunning) return;
                vm._instanceNodes[instance] = node;
                vm.InstanceTabDrawn?.Invoke(instance);
            });
        }

        public void Slot(string slot, string context, string json)
        {
            // Drawing nothing (null) means no part there, not an empty frame
            var node = json.Trim() is "null" or "" ? null : ModuleNode.Parse(json, ModuleManifest.IsRow(slot) || ModuleManifest.IsButtons(slot) ? MaxPieceNodes : MaxSlotNodes);
            Dispatcher.UIThread.Post(() =>
            {
                if (!vm.IsRunning || !vm.Manifest.Slots.Contains(slot)) return;
                if (node is null) vm._slotNodes.Remove(slot + "|" + context);
                else vm._slotNodes[slot + "|" + context] = node;
                vm.SlotDrawn?.Invoke(slot, context);
            });
        }

        public void LaunchStep(int token, bool done, string text)
        {
            (TaskCompletionSource<string?> Done, Action<string> Status) step;
            lock (vm._launchSteps)
                if (!vm._launchSteps.TryGetValue(token, out step)) return;
            if (done) step.Done.TrySetResult(null);
            else if (_steps.Take() == Limiter.Result.Yes) Dispatcher.UIThread.Post(() => step.Status(Clip(text, 60)));
        }

        private readonly Limiter _steps = new(10, TimeSpan.FromSeconds(1));

        public void MessageAnswer(int token, bool ok, string payload) => vm._host.MessageAnswered(vm, token, ok, payload);

        private ModuleSecrets Secrets => vm._secrets ??= vm._host.SecretsOf(vm.Id);
        public string? Secret(string name) => Secrets.Get(name);
        public void SetSecret(string name, string? value) => Secrets.Set(name, value);

        public string Format(string kind, string value)
        {
            var number = double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : 0;
            return kind switch
            {
                "bytes" => Formatting.Bytes((long)Math.Clamp(number, 0, 1e15)),
                "duration" => Formatting.Duration(TimeSpan.FromSeconds(Math.Clamp(number, 0, 1e9))),
                "number" => number.ToString("#,0.##", System.Globalization.CultureInfo.CurrentCulture),
                "date" => DateTimeOffset.TryParse(value, out var date) ? Formatting.FullDate(date.ToLocalTime()) : value,
                "relative" => DateTimeOffset.TryParse(value, out var when) ? Formatting.Relative(when.ToLocalTime()) : value,
                _ => value,
            };
        }

        public void LaunchAnswer(int token, string? json)
        {
            TaskCompletionSource<string?>? answer;
            lock (vm._launchChecks) vm._launchChecks.TryGetValue(token, out answer);
            answer?.TrySetResult(json);
        }

        public void Results(int token, string json) => vm.Answer(token, () => ModuleResult.ParseList(json), null);

        public void ResultsFailed(int token, string message) => vm.Answer(token, Array.Empty<ModuleResult>, Clip(message, 300));

        public void Http(int id, string method, string url, string headersJson, string? body)
        {
            vm._host.Http(vm, id, method, url, headersJson, body);
            if (vm._running is { } click) vm._clickedWaits[id] = click;
        }

        public string Instances() => vm._host.InstancesJson(vm);
        public string ReadFile(string instance, string path) => vm._host.ReadFile(vm, instance, path);
        public void WriteFile(string instance, string path, string text) => vm._host.WriteFile(vm, instance, path, text);
        public string ListFiles(string instance, string folder) => vm._host.ListFiles(vm, instance, folder);
        public void Launch(string instance) => vm._host.Launch(vm, instance);
        public void SetMemory(string instance, double megabytes) => vm._host.SetMemory(vm, instance, megabytes);
    }

    internal sealed class Limiter(int count, TimeSpan window)
    {
        public enum Result { Yes, JustRanOut, No }

        private DateTime _start = DateTime.MinValue;
        private int _used;

        public Result Take()
        {
            lock (this)
            {
                var now = DateTime.UtcNow;
                if (now - _start > window)
                {
                    _start = now;
                    _used = 0;
                }
                _used++;
                return _used <= count ? Result.Yes : _used == count + 1 ? Result.JustRanOut : Result.No;
            }
        }
    }
}

/// <summary>
/// One thing a module may do, in words, with its switch: what's off, it doesn't get. The ones that reach further (the
/// internet, your instances) are marked in yellow, saying what they could do; the one past Modal's protection, in red.
/// Once it's running, each says when the module last used it.
/// </summary>
public sealed partial class ModulePermissionViewModel : ObservableObject
{
    private readonly Action<string, bool>? _changed;

    private ModulePermissionViewModel(string key, LucideIconKind icon, string label, string detail, bool isAvailable, bool isGranted, Action<string, bool>? changed)
    {
        Key = key;
        Icon = icon;
        Label = label;
        Detail = detail;
        IsAvailable = isAvailable;
        _isGranted = isGranted && isAvailable;
        _changed = changed;
    }

    public string Key { get; }
    public LucideIconKind Icon { get; }
    public string Label { get; }
    public string Detail { get; }

    /// <summary>Something this Modal can give (one made for a newer Modal can't be switched on).</summary>
    public bool IsAvailable { get; }

    /// <summary>Its switch can be flipped (not for a folder in developer mode, which has everything it asks for).</summary>
    public bool CanChange => IsAvailable && _changed is not null;

    /// <summary>Reaches further than the rest: shown in yellow.</summary>
    public bool IsWarning => ModuleManifest.WarningPermissions.Contains(Key);

    /// <summary>Reaches past Modal's protection altogether: shown in red.</summary>
    public bool IsDanger => ModuleManifest.DangerPermissions.Contains(Key);

    [ObservableProperty] private bool _isGranted;

    partial void OnIsGrantedChanged(bool value) => _changed?.Invoke(Key, value);

    /// <summary>Why the module says it wants it: its own words, in quotes so they aren't taken for Modal's.</summary>
    public string? Reason { get; init; }
    public bool HasReason => Reason is not null;

    /// <summary>Allowed to the version this one would replace, but not carried over: it has to be turned on again.</summary>
    public bool WasOn { get; set; }

    /// <summary>When the module last used it (since Modal started).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LastUsedText), nameof(HasLastUsed))]
    private DateTime? _lastUsed;

    public bool HasLastUsed => LastUsed is not null;
    public string LastUsedText => LastUsed is { } at ? $"Last used at {at.ToString("t", System.Globalization.CultureInfo.CurrentCulture)}" : "";

    /// <param name="granted">What's on now (null: everything).</param>
    /// <param name="changed">A switch was flipped (null: it only shows).</param>
    /// <param name="lastUsed">When the module last used each (null: it isn't running here).</param>
    /// <param name="everything">What it may ask for later too, off until it's allowed.</param>
    public static IReadOnlyList<ModulePermissionViewModel> For(ModuleManifest manifest, IReadOnlyCollection<string>? granted = null, Action<string, bool>? changed = null,
        Func<string, DateTime?>? lastUsed = null, bool everything = false)
    {
        var known = manifest.Api <= ModuleManifest.ApiVersion;
        var on = granted?.Select(ModuleManifest.Current).OfType<string>().ToHashSet();
        return (everything ? manifest.Everything : manifest.Permissions).Select(p =>
        {
            ModulePermissionViewModel Make(LucideIconKind icon, string label, string detail)
            {
                var vm = new ModulePermissionViewModel(p, icon, label, detail, known && ModuleManifest.KnownPermissions.Contains(p), on is null ? !manifest.Optional.Contains(p) : on.Contains(p), changed)
                {
                    Reason = manifest.Reasons.GetValueOrDefault(p) is { Length: > 0 } why ? $"“{why}”" : null,
                };
                vm.LastUsed = lastUsed?.Invoke(p);
                return vm;
            }
            return p switch
            {
                "notify" => Make(LucideIconKind.Bell, "Show notifications", "Small notes in the corner, with its name on them. At most 3 a minute."),
                "popup" => Make(LucideIconKind.AppWindow, "Show pop-ups", "In the middle of Modal. At most 3 a minute, with no limit when you click one of its buttons. You can always close them."),
                "home" => Make(LucideIconKind.LayoutDashboard, "Add a card to Home", "One card with its own text. No buttons or links."),
                "sidebar" => Make(LucideIconKind.Menu, "Add a page to the sidebar",
                    manifest.Sidebar is { } page ? $"\"{page.Title}\", with its own text and buttons." : "A page with its own text and buttons."),
                "sidebar.line" => Make(LucideIconKind.SquarePen, "Add a line to the sidebar", "A line of its own above Settings. Modal's own pages stay as they are."),
                "discover" => Make(LucideIconKind.Compass, "Add a tab to Discover",
                    manifest.Discover is { } tab ? $"\"{tab.Title}\", with results it finds itself." : "A tab with results it finds itself."),
                "settings" => Make(LucideIconKind.Settings, "Add a tab to Settings",
                    manifest.Settings is { } tab2 ? $"\"{tab2.Title}\", with its own settings." : "A tab with its own settings."),
                "instance.tab" => Make(LucideIconKind.Layers2, "Add a tab to instances",
                    manifest.InstanceTab is { } tab3 ? $"\"{tab3.Title}\" on every instance's page, with its own text and buttons." : "A tab on every instance's page, with its own text and buttons."),
                "screens" => Make(LucideIconKind.LayoutGrid, "Add to Modal's screens",
                    $"Parts of its own, marked as its own, on: {string.Join(", ", manifest.Slots.Select(x => Translation.Text(ModuleViewModel.SlotName(x)) ?? ModuleViewModel.SlotName(x)))}. You can hide each one where it shows."),
                "components" => Make(LucideIconKind.Paintbrush, "Change and remove parts of Modal",
                    $"Only on {ModuleViewModel.PartNames(manifest.Components)}. Never the sidebar, Settings, Modal's questions or what deletes things. You can put Modal's back in Settings › Modules."),
                "events" => Make(LucideIconKind.Activity, "Know what happens in Modal",
                    "When a game starts and stops (which instance, for how long, whether and why it crashed), instances are added or deleted, and servers start or stop."),
                "launch.check" => Make(LucideIconKind.Timer, "Step in before games start",
                    "It can ask you to wait, saying why, or do something first for up to a minute. You can always play anyway."),
                "menus" => Make(LucideIconKind.MousePointerClick, "Add to right-click menus and use keys",
                    "Rows in the menus of instances and screenshots, with its name on them, and Ctrl+Shift shortcuts while Modal is in front."),
                "themes" => Make(LucideIconKind.Palette, "Add and change themes", "Colours for Modal that you can read, with an Undo each time it changes them."),
                "signin" => Make(LucideIconKind.KeyRound, "Sign you in on its sites", "In your own browser, asking you first. It gets a key to use that service as you, never your password."),
                "modules" => Make(LucideIconKind.Orbit, "Talk to your other modules",
                    $"Only {string.Join(", ", manifest.TalksTo)}, and only if that one is allowed to as well. What it knows, they can know."),
                "multiplayer" => Make(LucideIconKind.Signal, "Look at multiplayer servers",
                    "The servers in your instances' lists, and whether any server is up. A server it asks sees your IP address."),
                "discord" => Make(LucideIconKind.MessageCircle, "Change your Discord status", "What friends see while Modal shows a status there. Only the words, and only while it's turned on in Settings."),
                "skins" => Make(LucideIconKind.Shirt, "Use your skins", "See your library and add to it. Wearing or deleting one asks you each time."),
                "clipboard.read" => Make(LucideIconKind.ClipboardCopy, "Read what you copied", "Only text, and only when you click one of its buttons. That can be anything you copied, a password too."),
                "system" => Make(LucideIconKind.Cpu, "Know your PC", "Its system, memory, processor cores and free space. Nothing about who you are."),
                "instances.mods" => Make(LucideIconKind.ToggleRight, "Turn mods on and off", "And remove them, which asks you each time."),
                "instances.organize" => Make(LucideIconKind.FolderCog, "Organise instances", "Copy them, put them in categories, and export them where you choose."),
                "instances.snapshots" => Make(LucideIconKind.History, "Keep and restore setups",
                    "Snapshots of an instance's mods and settings. Going back to one asks you, and keeps the setup as it is first."),
                "worlds.manage" => Make(LucideIconKind.Globe, "Copy and delete worlds", "Copies between your instances. Deleting one asks you each time, and keeps a backup."),
                "screenshots.manage" => Make(LucideIconKind.FileImage, "Save, copy and delete screenshots", "Saving and copying only when you click. Deleting asks you each time."),
                "servers.manage" => Make(LucideIconKind.Cog, "Set up your servers",
                    "Create them, change their settings, players and plugins, and back them up. What decides who gets in, or runs as a program, asks you each time."),
                "platforms" => Make(LucideIconKind.Puzzle, "Look things up on Modrinth and CurseForge",
                    "Search projects and see their versions, through Modal. It can't add anything with this."),
                "clipboard" => Make(LucideIconKind.ClipboardCopy, "Copy text", "Only when you click one of its buttons. It can't read what you copied."),
                "links" => Make(LucideIconKind.ExternalLink, "Open web pages", "In your browser, only when you click one of its buttons. Modal shows you the address and asks first."),
                "files.user" => Make(LucideIconKind.FolderOpen, "Save and open files you choose",
                    "Only when you click one of its buttons, and only the file you pick in your PC's own window. Text files only."),
                "network" => Make(LucideIconKind.Globe, "Connect to the internet",
                    manifest.Network.Count > 0
                        ? $"Only {string.Join(", ", manifest.Network)}. Those sites see your IP address and what it sends them."
                        : "The sites it reaches see your IP address and what it sends them."),
                "account" => Make(LucideIconKind.UserRound, "Know your Minecraft name", "Your player name and UUID. Never your password or sign-in."),
                "instances.read" => Make(LucideIconKind.Layers, "See your instances", "Their names, versions, loaders, memory, mods and other content."),
                "instances.files" => Make(LucideIconKind.FileText, "Read and edit instance files",
                    "Text files like configs and options. Never mods or programs, but a bad change can break an instance."),
                "instances.edit" => Make(LucideIconKind.Settings2, "Change instances",
                    "Add mods from Modrinth and CurseForge (Modal asks you first), update mods and modpacks, rename instances, change their icons, memory and game window."),
                "instances.play" => Make(LucideIconKind.Play, "Start and stop games",
                    "It can start an instance, and stop a game when you click one of its buttons. Modal tells you each time. Never Java arguments."),
                "instances.add" => Make(LucideIconKind.PackagePlus, "Add instances",
                    "New instances, and modpacks from Modrinth and CurseForge. Modal asks you each time, showing the size."),
                "instances.delete" => Make(LucideIconKind.Trash2, "Delete instances", "Modal asks you each time. A deleted instance can't be brought back."),
                "worlds" => Make(LucideIconKind.Earth, "Back up and restore worlds",
                    "See your worlds and keep backups of them. Putting a backup back asks you first, and backs up the world as it is."),
                "screenshots" => Make(LucideIconKind.Images, "See your screenshots",
                    "Their names and dates, and show them on its pages. The pictures themselves never reach it."),
                "logs" => Make(LucideIconKind.ScrollText, "Access logs", "Your instances' logs and crash reports, past ones too, and what a game logs while it runs. They can include your username and folder names."),
                "servers.read" => Make(LucideIconKind.SquareTerminal, "Access console", "What your servers' consoles say, including players' names and addresses."),
                "servers.control" => Make(LucideIconKind.Server, "Run your servers", "Start and stop your servers and type commands in their consoles, like an operator."),
                "unsafe" => Make(LucideIconKind.ShieldAlert, "Add and manage instances from files",
                    "Add JAR files and instances from anywhere, and change Java arguments and Java. These can run programs on your PC. Modal asks you each time."),
                _ => Make(LucideIconKind.TriangleAlert, ModuleViewModel.Clip(p, 40), "Not something modules can do yet."),
            };
        })
            // What's red is the first thing seen, then what's yellow
            .OrderByDescending(p => p.IsDanger).ThenByDescending(p => p.IsWarning).ToList();
    }

    /// <summary>
    /// What it could pass on: it reads something about you and has a way to send it (null: it can't do both). The
    /// install window says so in yellow.
    /// </summary>
    public static string? DataFlow(ModuleManifest manifest, IReadOnlyCollection<string>? granted = null)
    {
        bool Has(string p) => manifest.Permissions.Contains(p) && (granted is null || granted.Contains(p));
        if (!ModuleManifest.ReadsYourData.Any(p => Has(p) && p != "multiplayer") || !ModuleManifest.SendsOut.Any(Has)) return null;
        var to = new List<string>();
        if (Has("network")) to.AddRange(manifest.Network);
        if (Has("multiplayer")) to.Add("a server it asks about");
        if (Has("discord")) to.Add("your Discord status");
        if (Has("modules")) to.AddRange(manifest.TalksTo);
        var places = to.Count > 1 ? string.Join(", ", to.Take(to.Count - 1)) + " or " + to[^1] : to.FirstOrDefault();
        return Has("network")
            ? $"It can see things about you and reach the internet, so it could send what it sees to {places}."
            : $"It can see things about you, and could pass what it sees to {places}.";
    }
}

/// <summary>An instance a module may see or not, when the player chooses which.</summary>
public sealed partial class ModuleInstanceChoice(string name, string subtitle, bool isOn, Action<bool> changed) : ObservableObject
{
    public string Name { get; } = name;
    public string Subtitle { get; } = subtitle;

    [ObservableProperty] private bool _isOn = isOn;

    partial void OnIsOnChanged(bool value) => changed(value);
}

/// <summary>One of a module's options: a choice (a dropdown), a toggle, a number, a text or a colour.</summary>
public sealed partial class ModuleOptionViewModel : ObservableObject
{
    private readonly Action<string> _changed;
    private readonly ModuleOption _option;
    private string _sent;

    public ModuleOptionViewModel(ModuleOption option, string value, Action<string> changed)
    {
        _option = option;
        Label = option.Label;
        Choices = option.Choices ?? new List<string>();
        _selected = Choices.Contains(value) ? value : option.DefaultValue;
        _isChecked = value == "true";
        _number = option.Type == "number" ? (decimal)Math.Clamp((double)option.Read(value), -1e12, 1e12) : 0;
        _typed = value;
        _sent = value;
        _changed = changed;
    }

    public string Label { get; }
    public bool IsToggle => _option.Type == "toggle";
    public bool IsChoice => _option.Type == "choice";
    public bool IsNumber => _option.Type == "number";
    public bool IsText => _option.Type is "text" or "color";
    public bool IsColor => _option.Type == "color";
    public double BoxWidth => IsColor ? 120 : 240;
    public IReadOnlyList<string> Choices { get; }
    public decimal Min => (decimal)Math.Max(_option.Min ?? -1e12, -1e12);
    public decimal Max => (decimal)Math.Min(_option.Max ?? 1e12, 1e12);
    public decimal Step => (decimal)Math.Clamp(_option.Step ?? 1, 1e-6, 1e12);
    public string? Placeholder => IsColor ? "#5CC8FF" : _option.Placeholder;
    public int MaxLength => IsColor ? 7 : ModuleOption.MaxText;

    /// <summary>color: what's typed, as a colour (the last one that was, while it isn't).</summary>
    public IBrush Swatch => new SolidColorBrush(ThemePalette.Parse((string)(IsColor ? _option.Read(Typed.Trim()) : "#808080")));

    [ObservableProperty] private decimal _number;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Swatch))]
    private string _typed = "";

    /// <summary>A number or text is saved a moment after the last change, so the module isn't started again with every key.</summary>
    private IDisposable? _due;

    partial void OnNumberChanged(decimal value) => Later(() => ((double)value).ToString(System.Globalization.CultureInfo.InvariantCulture));

    partial void OnTypedChanged(string value)
    {
        if (IsText) Later(() => IsColor ? (string)_option.Read(Typed.Trim()) : Typed);
    }

    private void Later(Func<string> value)
    {
        _due?.Dispose();
        _due = DispatcherTimer.RunOnce(() =>
        {
            var now = value();
            if (now == _sent) return;
            _sent = now;
            _changed(now);
        }, TimeSpan.FromMilliseconds(700));
    }

    [ObservableProperty]
    private string _selected;

    [ObservableProperty]
    private bool _isChecked;


    partial void OnSelectedChanged(string value)
    {
        if (value is not null) _changed(value);
    }

    partial void OnIsCheckedChanged(bool value) => _changed(value ? "true" : "false");
}
