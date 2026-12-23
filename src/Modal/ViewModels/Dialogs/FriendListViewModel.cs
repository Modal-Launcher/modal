using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Controls.Scenes;
using Modal.Core.Loaders;
using Modal.Core.Mods;
using Modal.Core.Sharing;
using Modal.Services;

namespace Modal.ViewModels.Dialogs;

/// <summary>An instance a friend's list can be used for.</summary>
public sealed record FriendListTarget(InstanceViewModel Instance, IRelayCommand Use);

/// <summary>
/// "Join a friend" (Instances › New, a friend's link, or Ctrl+V with one copied): what they share, every mod by name, and
/// one button that makes the same instance here. It can go into an instance the player has instead; what changes in that
/// one is shown after this (<see cref="FriendModsViewModel"/>).
/// </summary>
public sealed partial class FriendListViewModel : DialogViewModel
{
    /// <summary>Add it: exactly the mods that were shown.</summary>
    private sealed record Add(FriendList Shown);

    private readonly AppServices _services;
    private readonly CancellationTokenSource _closed = new();
    private readonly bool _opensAtOnce, _isForAnother;

    private FriendListViewModel(AppServices services, string? pasted, FriendList? list)
    {
        _services = services;
        _pasted = pasted ?? "";
        _opensAtOnce = pasted is not null;
        if (list is null) return;
        // It's known already: this is about which other instance
        IsChoosing = _isForAnother = true;
        Show(list);
    }

    /// <param name="pasted">A friend's link that was clicked: looked up right away.</param>
    public static Task RunAsync(AppServices services, string? pasted = null) => RunAsync(services, new FriendListViewModel(services, pasted, null));

    /// <summary>For a list that's known already: only which instance it's for.</summary>
    public static Task RunAsync(AppServices services, FriendList list) => RunAsync(services, new FriendListViewModel(services, null, list));

    private static async Task RunAsync(AppServices services, FriendListViewModel dialog)
    {
        switch (await services.Dialogs.ShowAsync(dialog))
        {
            case Add add:
                await AddAsync(services, add.Shown);
                break;
            case InstanceViewModel instance when services.SharedMods.FollowingOf(instance)?.Code == dialog.Found?.Code:
                services.Navigator?.OpenInstance(instance);
                await FriendModsViewModel.ShowAsync(services, instance);
                break;
        }
    }

    private static async Task AddAsync(AppServices services, FriendList got)
    {
        var (list, hands) = (got.List, SharedMods.DiffOfNew(got).Of(ListRowKind.ByHand).Count());
        InstanceViewModel? instance = null;
        try
        {
            var added = await services.SharedMods.AddAsync(got, made =>
            {
                instance = made;
                services.Navigator?.OpenInstance(made);
            });
            if (added.Mods is { Stopped: true })
            {
                services.Navigator?.OpenLibrary();
                services.Toasts.Info("Stopped", $"{list.Name} wasn't added.");
                return;
            }
            var title = $"{instance!.Name} is ready to play";
            var from = list.By.Length > 0 ? $"It has {SharedMods.Whose(list)} mods." : "It has your friend's mods.";
            if (hands > 0)
                services.Toasts.Show(ToastKind.Warning, $"{instance.Name} is almost ready", $"Modal couldn't download {SharedMods.Count(hands, "mod")}. You can add {(hands == 1 ? "it" : "them")} yourself.",
                    hands == 1 ? "See which" : "See them", () => _ = FriendModsViewModel.ShowAsync(services, instance));
            else services.Toasts.Show(ToastKind.Success, title, from, "Play", () => instance.PlayCommand.Execute(null));
        }
        catch (Exception ex) when (ex is ModPlatformException or HttpRequestException or IOException or UnauthorizedAccessException or TaskCanceledException)
        {
            var why = ex is HttpRequestException or TaskCanceledException ? "Check your internet connection and try again." : ex.Message;
            if (instance is null) services.Toasts.Error($"Couldn't add {list.Name}", why);
            else services.Toasts.Show(ToastKind.Error, $"{instance.Name} has no mods yet", why, "Try again", () => _ = FriendModsViewModel.ShowAsync(services, instance));
        }
    }

    public override void OnOpened()
    {
        if (_opensAtOnce) _ = ContinueAsync();
        else if (Found is null) _ = LookAtClipboardAsync();
        else if (!Found.IsKnown) _ = LookAgainAsync();
    }

    public override void OnClosed() => _closed.Cancel();

    // ------------------------------------------------------------ their link

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ContinueCommand))]
    private string _pasted;

    [ObservableProperty] private string? _error;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ContinueCommand), nameof(AddItCommand), nameof(LookAgainCommand))]
    [NotifyPropertyChangedFor(nameof(IsFree), nameof(IsOpening), nameof(IsAsking), nameof(ShowsPicture), nameof(Warning), nameof(HasWarning), nameof(Title), nameof(Message))]
    private bool _isBusy;

    public bool IsFree => !IsBusy;

    /// <summary>A whole link was pasted (or is there from the clipboard): there's nothing else to do with it, so it opens.</summary>
    partial void OnPastedChanged(string? oldValue, string newValue)
    {
        Error = null;
        // Typed letter by letter it isn't one until the last: only what's new and whole counts
        if (SharedMods.CodeIn(newValue) is { } code && code != SharedMods.CodeIn(oldValue) && ContinueCommand.CanExecute(null)) ContinueCommand.Execute(null);
    }

    /// <summary>They usually come here with the link copied.</summary>
    private async Task LookAtClipboardAsync()
    {
        if (await _services.SharedMods.CopiedCodeAsync() is { } code && Pasted.Length == 0 && !_closed.IsCancellationRequested) Pasted = ModalLink.ForFriends(code);
    }

    private bool CanContinue => !IsBusy && !string.IsNullOrWhiteSpace(Pasted);

    [RelayCommand(CanExecute = nameof(CanContinue))]
    private async Task ContinueAsync()
    {
        IsBusy = true;
        Error = null;
        try
        {
            var got = await _services.SharedMods.OpenAsync(Pasted, _closed.Token);
            got = await _services.SharedMods.NameAsync(got);
            if (!_closed.IsCancellationRequested) Show(got);
        }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is ShareException or HttpRequestException or OperationCanceledException)
        {
            Error = ex is ShareException ? ex.Message : "Couldn't get your friend's instance. Check your internet connection and try again.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ------------------------------------------------------------ what they share

    public FriendList? Found { get; private set; }

    /// <summary>The link still has to be pasted, it's being looked up, or what's behind it is shown.</summary>
    public bool IsAsking => Found is null && !IsOpening;
    public bool IsOpening => Found is null && IsBusy;
    public bool IsShown => Found is not null;

    private void Show(FriendList got)
    {
        Found = got;
        var (list, diff) = (got.List, SharedMods.DiffOfNew(got));
        var who = SharedMods.Who(list);
        var adds = diff.Of(ListRowKind.Add).ToList();
        FriendModRow Row(ListRow r, string detail) => new(r.Title, r.IconUrl, detail, null, null, r.Reason is { } reason && reason != ByHandReason.FileOnly ? r.WebUrl : null);
        Groups = new[]
        {
            new FriendModGroup(ListRowKind.ByHand, "Get these yourself", "Modal can't download these. You can add them once the instance is there.",
                diff.Of(ListRowKind.ByHand).Select(r => Row(r, FriendModsViewModel.WhyByHand(r, who))).ToList(), true, null),
            new FriendModGroup(ListRowKind.Add, SharedMods.Count(adds.Count, "mod"), null, adds.Select(r => Row(r, r.To)).ToList(), true, null),
        }.Where(g => g.Rows.Count > 0).ToList();
        Picture = new ModsPicture(null, "", BlockArt.LoaderColor(list.Loader), "", got.IsKnown ? adds.Select(r => new ModCube(ProjectNames.Show(r.Title), r.IconUrl, ModFate.Comes)).ToList() : Array.Empty<ModCube>());
        Targets = _services.InstanceStore.All.Where(i => SharedMods.Fits(list, i) && i != Mine && i != Own).Select(i => new FriendListTarget(i, new RelayCommand(() => _ = UseAsync(i)))).ToList();
        OnPropertyChanged(string.Empty);
        AddItCommand.NotifyCanExecuteChanged();
    }

    /// <summary>The player's instance that has this list already, and the one it's the list of.</summary>
    private InstanceViewModel? Mine => Found is { } f ? _services.SharedMods.UserOf(f.Code) : null;
    private InstanceViewModel? Own => Found is { } f ? _services.SharedMods.OwnerOf(f.Code) : null;

    public string Title => Found is { List: var list } ? list.By.Length > 0 ? $"{list.Name} from {list.By}" : list.Name
        : IsOpening ? "Getting your friend's instance" : "Join a friend";

    public string Message => Found is { List: var list }
        ? $"Minecraft {list.Game} with {SharedMods.LoaderOf(list)} and {SharedMods.Count(list.Mods.Count + list.Others.Count, "mod")}. Modal makes the same instance here, and tells you when {(list.By.Length > 0 ? list.By : "your friend")} changes the mods."
        : IsOpening ? "Modal is looking up the mods in it."
        : "Paste the link your friend sent you. They get one with the Share button beside Play, on their instance's page.";

    public string? Note => Found?.List.Note is { Length: > 0 } note ? note : null;
    public bool HasNote => Note is not null;
    public string NoteFrom => Found is { List.By: { Length: > 0 } by } ? "From " + by : "From your friend";

    public string? Warning => Found is { IsKnown: false } && !IsBusy ? "Modrinth or CurseForge couldn't be reached, so Modal can't add the mods yet." : null;

    /// <summary>Above the buttons, so it's in view however long the list is.</summary>
    public string Trust => Found is not { List: var list } ? ""
        : $"Mods are programs that run on your PC. Only add them if you trust {(list.By.Length > 0 ? list.By : "whoever sent you the link")}.";
    public bool HasWarning => Warning is not null;

    /// <summary>It's here already, or it's the player's own link.</summary>
    public string? Notice => Own is { } own ? $"This is your own link, for {own.Name}. Your friends see this when they open it."
        : HasMine && Mine is { } mine ? $"You have this already, in {mine.Name}." : null;
    public bool HasNotice => Notice is not null;

    public ModsPicture Picture { get; private set; } = new(null, "", BlockArt.LoaderColor(LoaderType.Fabric), "", Array.Empty<ModCube>());
    public bool ShowsPicture => IsOpening || Picture.Mods.Count > 0;
    public IReadOnlyList<FriendModGroup> Groups { get; private set; } = Array.Empty<FriendModGroup>();

    // ------------------------------------------------------------ what can be done

    public bool CanAdd => Found is { IsKnown: true } && !HasMine;
    public bool HasMine => Mine is not null && !_isForAnother;
    public bool CanLookAgain => Found is { IsKnown: false } && !HasMine;

    private bool MayAdd => CanAdd && !IsBusy;

    /// <summary>An instance made for the list: its name, its Minecraft, its loader and all of these mods.</summary>
    [RelayCommand(CanExecute = nameof(MayAdd))]
    private void AddIt() => Finish(new Add(Found!), ModsScene.Stays);

    [RelayCommand]
    private void OpenMine() => Close(Mine);

    [RelayCommand(CanExecute = nameof(IsFree))]
    private async Task LookAgainAsync()
    {
        if (Found is not { } found) return;
        IsBusy = true;
        try
        {
            found = await _services.SharedMods.NameAsync(found);
        }
        finally
        {
            IsBusy = false;
        }
        if (!_closed.IsCancellationRequested) Show(found);
    }

    // ---- into an instance they have

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ChooseText))] private bool _isChoosing;

    public string ChooseText => IsChoosing ? "Hide" : "Choose";
    public IReadOnlyList<FriendListTarget> Targets { get; private set; } = Array.Empty<FriendListTarget>();
    public bool HasTargets => Targets.Count > 0;

    [RelayCommand]
    private void ToggleChoosing() => IsChoosing = !IsChoosing;

    private async Task UseAsync(InstanceViewModel instance)
    {
        if (IsBusy || Found is not { } found) return;
        IsBusy = true;
        try
        {
            await _services.SharedMods.FollowAsync(instance, found);
            Close(instance);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Cancel() => Close();
}
