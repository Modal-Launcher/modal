using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Controls.Scenes;
using Modal.Core.Instances;
using Modal.Core.Mods;
using Modal.Core.Sharing;
using Modal.Services;

namespace Modal.ViewModels.Dialogs;

/// <summary>One of the mods that differ, with what can be done about it apart from the rest.</summary>
public sealed partial class FriendModRow(string title, string? iconUrl, string detail, string? action, Action? act, string? url)
{
    public string Title { get; } = ProjectNames.Show(title);
    public string? IconUrl { get; } = iconUrl;
    public bool HasNoIcon => IconUrl is null;
    public string Detail { get; } = detail;
    public bool HasDetail => Detail.Length > 0;
    public string? ActionText { get; } = action;
    public bool HasAction => ActionText is not null;
    public bool HasPage => url is not null;

    [RelayCommand]
    private void Act() => act?.Invoke();

    [RelayCommand]
    private void OpenPage()
    {
        if (url is not null) Platform.OpenUrl(url);
    }
}

/// <summary>The mods something of one kind happens to.</summary>
public sealed partial class FriendModGroup(ListRowKind kind, string title, string? about, IReadOnlyList<FriendModRow> rows, bool isOpen, Action<bool>? opened) : ObservableObject
{
    public ListRowKind Kind { get; } = kind;
    public string Title { get; } = title;
    public string? About { get; } = about;
    public bool HasAbout => About is not null;
    public IReadOnlyList<FriendModRow> Rows { get; } = rows;

    /// <summary>Nothing happens to these: they're only listed when asked.</summary>
    public bool CanClose => opened is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OpenText))]
    private bool _isOpen = isOpen;

    public string OpenText => IsOpen ? "Hide" : "Show";

    [RelayCommand]
    private void Toggle()
    {
        IsOpen = !IsOpen;
        opened?.Invoke(IsOpen);
    }
}

/// <summary>
/// An instance beside the friend's list it keeps to: every mod that would change, by name, and the one button that
/// changes them. Also shown when Play is pressed while something differs. Nothing changes before that button.
/// </summary>
public sealed partial class FriendModsViewModel : DialogViewModel
{
    private const string AnotherInstance = "another instance";
    private static readonly TimeSpan LookLonger = TimeSpan.FromSeconds(2);

    /// <summary>Change them: exactly the changes that were shown.</summary>
    private sealed record Yes(string Stamp);

    private readonly AppServices _services;
    private readonly HashSet<ListRowKind> _open = new();
    private readonly bool _beforeLaunch;
    private string? _shown;
    private long _rev;

    /// <summary>The friend changed the list while it was being read: the button waits a moment, so a click meant for the old one doesn't count.</summary>
    private bool _justChanged;

    private FriendModsViewModel(AppServices services, InstanceViewModel instance, bool beforeLaunch)
    {
        _services = services;
        _beforeLaunch = beforeLaunch;
        Instance = instance;
        Update();
    }

    public InstanceViewModel Instance { get; }

    private SharedMods Shared => _services.SharedMods;

    public static async Task ShowAsync(AppServices services, InstanceViewModel instance)
    {
        if (services.SharedMods.FollowingOf(instance) is not { } following) return;
        var result = await services.Dialogs.ShowAsync(new FriendModsViewModel(services, instance, beforeLaunch: false));
        if (result is Yes yes) await ChangeAsync(services, instance, yes.Stamp);
        else if (result is AnotherInstance) await FriendListViewModel.RunAsync(services, new FriendList(following.Code, following.Rev, following.List));
    }

    /// <summary>Before a game starts: changes the mods first when they say so.</summary>
    public static async Task ShowBeforeLaunchAsync(AppServices services, InstanceViewModel instance, CancellationToken ct)
    {
        var dialog = new FriendModsViewModel(services, instance, beforeLaunch: true);
        using var stopped = ct.Register(() => Avalonia.Threading.Dispatcher.UIThread.Post(dialog.Dismiss));
        if (await services.Dialogs.ShowAsync(dialog) is Yes yes) await ChangeAsync(services, instance, yes.Stamp);
        else if (!ct.IsCancellationRequested) services.SharedMods.Refuse(instance);
    }

    private static async Task ChangeAsync(AppServices services, InstanceViewModel instance, string shown)
    {
        var n = services.SharedMods.DiffOf(instance)?.Count ?? 0;
        try
        {
            var made = await services.SharedMods.MatchAsync(instance, shown);
            if (made.Stopped)
            {
                services.Toasts.Info("Stopped", $"None of {instance.Name}'s mods were changed.");
                return;
            }
            var also = made.AlsoOff.Count == 0 ? ""
                : $" {string.Join(", ", made.AlsoOff)} {(made.AlsoOff.Count == 1 ? "is" : "are")} off now, because the list has the same mod in another file.";
            services.Toasts.Show(ToastKind.Success, $"{SharedMods.Count(n, "mod")} changed in {instance.Name}", "The mods it had are kept." + also,
                "Put them back", () => _ = PutBackAsync(services, instance));
        }
        catch (Exception ex) when (ex is ModPlatformException or HttpRequestException or IOException or UnauthorizedAccessException or TaskCanceledException)
        {
            if (MalwareBlockedViewModel.ShowFor(ex, services, BlockedWork.FriendsMods, instance.Name, BlockArt.For(instance))) return;
            services.Toasts.Show(ToastKind.Error, "The mods weren't changed", ex is ModPlatformException ? ex.Message : "Check your internet connection and try again. Nothing was changed.",
                "Try again", () => _ = ShowAsync(services, instance));
        }
    }

    private static async Task PutBackAsync(AppServices services, InstanceViewModel instance)
    {
        try
        {
            await services.SharedMods.PutBackAsync(instance);
            services.Toasts.Success($"{instance.Name} has its old mods back");
        }
        catch (Exception ex) when (ex is ModPlatformException or IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            services.Toasts.Error("Couldn't put the old mods back", ex.Message);
        }
    }

    public override void OnOpened()
    {
        Shared.Changed += OnChanged;
        Instance.PropertyChanged += OnInstanceChanged;
        if (!_beforeLaunch) _ = LookAsync();
    }

    public override void OnClosed()
    {
        Shared.Changed -= OnChanged;
        Instance.PropertyChanged -= OnInstanceChanged;
    }

    private void OnChanged(InstanceViewModel instance)
    {
        if (instance == Instance) Update();
    }

    private void OnInstanceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(InstanceViewModel.IsIdle)) Update();
    }

    private async Task LookAsync()
    {
        await Shared.LookAsync(Instance);
        try
        {
            await Shared.CheckAsync(Instance);
        }
        catch (Exception ex) when (ex is ShareException or HttpRequestException or OperationCanceledException)
        {
            // What came in last is what's shown
        }
    }

    // ------------------------------------------------------------ what's shown

    public string Title { get; private set; } = "";
    public string Message { get; private set; } = "";

    /// <summary>What the friend wrote with the list.</summary>
    public string? Note { get; private set; }
    public string NoteFrom { get; private set; } = "";
    public bool HasNote => Note is not null;

    /// <summary>Something in the way, or worth knowing first.</summary>
    public string? Warning { get; private set; }
    public bool HasWarning => Warning is not null;
    public string? Notice { get; private set; }
    public bool HasNotice => Notice is not null;

    public IReadOnlyList<FriendModGroup> Groups { get; private set; } = Array.Empty<FriendModGroup>();
    public bool HasGroups => Groups.Count > 0;

    public bool IsLooking { get; private set; }

    /// <summary>The instance's mods, and what matching the list does to them. None when the list isn't for this instance.</summary>
    public ModsPicture? Picture { get; private set; }
    public bool HasPicture => Picture is not null;

    /// <summary>The list is for another Minecraft version or loader than this instance runs.</summary>
    public bool IsOtherVersion { get; private set; }
    public bool CanLookAgain { get; private set; }
    public bool HasChanges { get; private set; }
    public bool CanChange { get; private set; }
    public string ChangeText { get; private set; } = "";
    public string CloseText { get; private set; } = "Close";
    public string Footer { get; private set; } = "";
    public bool CanPutBack { get; private set; }
    public string StopText { get; private set; } = "";

    /// <summary>Before a game there's one question; the rest waits.</summary>
    public bool HasMore => !_beforeLaunch;

    private void Update()
    {
        if (Shared.FollowingOf(Instance) is not { } f) return; // (it's closing)
        var list = f.List;
        var (who, whose) = (SharedMods.Who(list), SharedMods.Whose(list));
        var mine = Shared.ModsOf(Instance);
        var diff = Shared.DiffOf(Instance);
        var problem = Shared.ProblemOf(Instance);
        var n = diff?.Count ?? 0;
        var hands = diff?.Of(ListRowKind.ByHand).Count() ?? 0;

        if (_shown is not null && f.Rev != _rev && diff is not null && diff.Stamp != _shown)
        {
            _justChanged = true;
            Avalonia.Threading.DispatcherTimer.RunOnce(() =>
            {
                _justChanged = false;
                Update();
            }, LookLonger);
        }
        if (diff is not null) (_shown, _rev) = (diff.Stamp, f.Rev);

        IsOtherVersion = !SharedMods.Fits(list, Instance);
        IsLooking = !IsOtherVersion && mine is null && problem is null;
        var sure = Shared.IsSure(Instance);
        CanLookAgain = !IsOtherVersion && !IsLooking && (problem is not null || !sure);
        HasChanges = !IsOtherVersion && n > 0 && sure;
        CanChange = HasChanges && (_beforeLaunch || Instance.IsIdle) && !_justChanged;

        Title = IsOtherVersion ? "This list is for another version"
            : diff is null ? $"{Instance.Name} and {whose} mods"
            : n > 0 ? $"{SharedMods.Count(n, "mod is", "mods are")} different from {whose}"
            : hands > 0 ? $"{SharedMods.Count(hands, "mod")} to get yourself"
            : $"{Instance.Name} has {whose} mods";
        Message = IsOtherVersion
            ? $"{who} plays Minecraft {list.Game} with {SharedMods.LoaderOf(list)}, and {Instance.Name} runs {Instance.Subtitle.Replace(" · ", " ")}. Mods made for one don't run on the other."
            : $"{list.Name}, for Minecraft {list.Game} with {SharedMods.LoaderOf(list)}. {who} changed it {Formatting.Relative(list.Time)}."
              + (f.IsGone ? "" : " Modal shows you what's different whenever it changes.");
        (Note, NoteFrom) = (list.Note.Length > 0 ? list.Note : null, "From " + (list.By.Length > 0 ? list.By : "your friend"));

        Warning = IsOtherVersion ? null
            : problem is not null ? "The mods couldn't be read: " + problem
            : mine is not null && !sure ? "Modrinth or CurseForge couldn't be reached, so some of this may be wrong. Nothing can be changed until they can."
            : HasChanges && f.Base is null && diff!.Rows.Any(r => r.Kind is ListRowKind.Add or ListRowKind.Change)
                ? $"Mods are programs that run on your PC. Only add them if you trust {(list.By.Length > 0 ? list.By : "whoever sent you the link")}."
            : null;
        Notice = f.IsGone ? $"{who} stopped sharing. You can keep the mods, but there won't be any more changes."
            : _justChanged ? $"{who} changed the list just now. This is the new one."
            : HasChanges && !CanChange ? $"{Instance.Name} is {(Instance.IsRunning ? "running" : "busy")}. Its mods can change once the game is closed." : null;

        Groups = IsOtherVersion || diff is null ? Array.Empty<FriendModGroup>() : GroupsOf(diff, f, who).ToList();
        Picture = IsOtherVersion ? null : new ModsPicture(null, "", BlockArt.LoaderColor(Instance.Loader), "", CubesOf(diff, mine?.Mods));
        var onlyAdds = diff is not null && diff.Of(ListRowKind.Add).Count() == n;
        ChangeText = onlyAdds ? $"Add {SharedMods.Count(n, "mod")}" : $"Change {SharedMods.Count(n, "mod")}";
        if (_beforeLaunch) ChangeText += " and play";
        CloseText = _beforeLaunch ? "Play without changing" : HasChanges ? "Not now" : "Close";
        Footer = HasChanges ? "The mods you have now are kept, so you can put them back." : "";
        CanPutBack = Shared.CanPutBack(Instance) && Instance.IsIdle;
        StopText = list.By.Length > 0 ? $"Stop using {whose} list" : "Stop using this list";
        OnPropertyChanged(string.Empty);
        ChangeCommand.NotifyCanExecuteChanged();
        PutBackCommand.NotifyCanExecuteChanged();
    }

    private static IReadOnlyList<ModCube> CubesOf(ListDiff? diff, IReadOnlyList<KnownMod>? mine)
    {
        if (diff is null || mine is null) return Array.Empty<ModCube>();
        var changes = diff.Rows.Where(r => r.Kind is ListRowKind.Add or ListRowKind.Change or ListRowKind.TurnOn or ListRowKind.TurnOff).ToList();
        var files = changes.Select(r => r.File).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        return changes.Select(r => new ModCube(ProjectNames.Show(r.Title), r.IconUrl, r.Kind switch
            {
                ListRowKind.Add => ModFate.Comes,
                ListRowKind.TurnOff => ModFate.Goes,
                _ => ModFate.Changes,
            }))
            .Concat(mine.Where(m => m.Mod.Enabled && !files.Contains(m.Mod.FileName) && !files.Contains(m.Mod.FilePath))
                .Select(m => new ModCube(ProjectNames.Show(m.Mod.DisplayName), m.Mod.IconUrl, ModFate.Stays))).ToList();
    }

    private IEnumerable<FriendModGroup> GroupsOf(ListDiff diff, FollowingState f, string who)
    {
        FriendModGroup? Group(ListRowKind kind, string title, string? about, Func<ListRow, string> detail, Func<ListRow, string?> action, bool closed = false)
        {
            var rows = diff.Of(kind).Select(r => new FriendModRow(r.Title, r.IconUrl, detail(r), action(r), () => Shared.LeaveAlone(Instance, r, kind != ListRowKind.LeftAlone),
                r.Reason is { } reason && reason != ByHandReason.FileOnly ? r.WebUrl : null)).ToList();
            return rows.Count == 0 ? null : new FriendModGroup(kind, $"{title}  {rows.Count}", about, rows, !closed || _open.Contains(kind),
                closed ? open => { if (open) _open.Add(kind); else _open.Remove(kind); } : null);
        }
        static string Versions(ListRow r) => r.From.Length > 0 && r.To.Length > 0 && r.From != r.To ? $"{r.From}  →  {r.To}" : r.To.Length > 0 ? r.To : r.From;
        string? Unless(string text) => _beforeLaunch ? null : text;

        return new[]
        {
            Group(ListRowKind.Add, "Added", null, r => r.To, _ => Unless("Skip")),
            Group(ListRowKind.Change, "Other version", null, Versions, _ => Unless("Keep mine")),
            Group(ListRowKind.TurnOn, "Turned on", null, r => r.From, _ => Unless("Leave off")),
            Group(ListRowKind.TurnOff, "Turned off", f.Base is null ? "Only you have these. They stay in the instance, switched off." : "These aren't on the list anymore. They stay in the instance, switched off.",
                r => r.IsCopy ? "Another copy of a mod you have" + (r.From.Length > 0 ? ", " + r.From : "") : r.From, _ => Unless("Keep on")),
            Group(ListRowKind.ByHand, "Get these yourself", "Modal can't download these. Put their files in the instance's mods folder.",
                r => WhyByHand(r, who), _ => Unless("Skip")),
            _beforeLaunch ? null : Group(ListRowKind.Stays, "Yours, and they stay", null,
                r => r.NeededBy is { } by ? $"{ProjectNames.Show(by)} needs it" : r.IsClientOnly ? "It only changes your own game" : "You added it yourself", _ => null, closed: true),
            _beforeLaunch ? null : Group(ListRowKind.LeftAlone, "Left alone", null,
                r => r.Was is ListRowKind.Add or ListRowKind.ByHand ? "On the list, and you skipped it" : r.Was == ListRowKind.TurnOff ? "Only you have it" : Versions(r), _ => "Include", closed: true),
        }.OfType<FriendModGroup>();
    }

    /// <summary>Why a mod is one to get yourself, and which version it is.</summary>
    internal static string WhyByHand(ListRow r, string who) => (r.Reason switch
    {
        ByHandReason.NeedsKey => "It's on CurseForge, which needs an API key in Settings › Mod platforms",
        ByHandReason.OnlyOnSite => "Its author only allows downloads from CurseForge's own site",
        ByHandReason.Gone => "This version isn't on its platform anymore",
        _ => $"It isn't on Modrinth or CurseForge. Ask {(who == "Your friend" ? "your friend" : who)} for the file",
    }) + (r.To.Length > 0 ? $". Version {r.To}" : "");

    // ------------------------------------------------------------ what can be done

    [RelayCommand(CanExecute = nameof(CanChange))]
    private void Change() => Finish(new Yes(_shown ?? ""), ModsScene.Stays);

    [RelayCommand]
    private async Task LookAgainAsync()
    {
        CanLookAgain = false;
        IsLooking = true;
        OnPropertyChanged(string.Empty);
        await Shared.LookAgainAsync(Instance);
        Update();
    }

    [RelayCommand]
    private void OtherInstance() => Close(AnotherInstance);

    [RelayCommand(CanExecute = nameof(CanPutBack))]
    private void PutBack()
    {
        Close();
        _ = PutBackAsync(_services, Instance);
    }

    [RelayCommand]
    private void OpenModsFolder()
    {
        Directory.CreateDirectory(Instance.Model.ModsDirectory);
        Platform.OpenFolder(Instance.Model.ModsDirectory);
    }

    [RelayCommand]
    private void StopFollowing()
    {
        Close();
        Shared.StopFollowing(Instance);
        _services.Toasts.Info($"{Instance.Name} doesn't use the list anymore", "Its mods stay as they are.");
    }
}
