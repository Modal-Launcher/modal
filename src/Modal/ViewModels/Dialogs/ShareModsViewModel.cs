using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Controls.Scenes;
using Modal.Core.Mods;
using Modal.Core.Sharing;
using Modal.Services;

namespace Modal.ViewModels.Dialogs;

/// <summary>One of the instance's mods, which friends get or not.</summary>
public sealed partial class ShareModRow(string title, string version, bool isShared, Action<bool> changed) : ObservableObject
{
    public string Title { get; } = ProjectNames.Show(title);
    public string Version { get; } = version;

    [ObservableProperty] private bool _isShared = isShared;

    partial void OnIsSharedChanged(bool value) => changed(value);
}

/// <summary>A change friends don't have yet.</summary>
public sealed record ShareChangeRow(string Title, string Detail);

/// <summary>
/// "Share with friends" (beside Play, and an instance's right-click menu): one press makes the link friends open and copies
/// it. What goes with it is under Options. Only the list goes out, and only once that button is pressed.
/// </summary>
public sealed partial class ShareModsViewModel : DialogViewModel
{
    private const string Stop = "stop";
    private const int SearchFrom = 20;

    private readonly AppServices _services;
    private readonly InstanceViewModel _instance;
    private readonly CancellationTokenSource _closed = new();

    private ShareModsViewModel(AppServices services, InstanceViewModel instance)
    {
        _services = services;
        _instance = instance;
        _name = Shared.MyName;
        _note = Shared.SharingOf(instance).Note;
        _sendsAlone = !Shared.SharingOf(instance).ByHand;
        _hadNoName = _name.Length == 0;
        Update();
    }

    private SharedMods Shared => _services.SharedMods;

    public static async Task ShowAsync(AppServices services, InstanceViewModel instance)
    {
        while (await services.Dialogs.ShowAsync(new ShareModsViewModel(services, instance)) is Stop)
        {
            if (!await ConfirmViewModel.ShowAsync(services, $"Stop sharing {instance.Name}?",
                    "Friends who added it keep their mods, but they won't get your changes anymore, and the link stops working. Sharing again makes a new one.", "Stop sharing", danger: true,
                    picture: new(ConfirmAct.Cut, BlockArt.For(instance)))) continue;
            try
            {
                if (await services.SharedMods.StopSharingAsync(instance)) services.Toasts.Success($"{instance.Name} isn't shared anymore");
                else services.Toasts.Error("The last list you sent is still online", "Modal can't read its key anymore, so it can't take it away. Friends won't get your changes, and it's deleted once nobody has opened it for 180 days.");
                return;
            }
            catch (Exception ex) when (ex is ShareException or OperationCanceledException)
            {
                services.Toasts.Error("Couldn't stop sharing", ex.Message);
            }
        }
    }

    public override void OnOpened()
    {
        Shared.Changed += OnChanged;
        _ = Shared.LookAsync(_instance);
    }

    public override void OnClosed()
    {
        Shared.Changed -= OnChanged;
        _closed.Cancel();
        if (IsShared) KeepText();
    }

    private void OnChanged(InstanceViewModel instance)
    {
        if (instance == _instance) Update();
    }

    // ------------------------------------------------------------ what's shown

    public bool IsShared { get; private set; }
    public bool IsNotShared => !IsShared;
    public bool IsLooking { get; private set; }
    public bool HasMods { get; private set; }

    /// <summary>It has none to share.</summary>
    public bool IsEmpty { get; private set; }
    public string Title { get; private set; } = "";
    public string Message { get; private set; } = "";
    public string? Warning { get; private set; }
    public bool HasWarning => Warning is not null;
    public string? Notice { get; private set; }
    public bool HasNotice => Notice is not null;
    public string Invite { get; private set; } = "";
    public string LeaveOutText { get; private set; } = "";
    public IReadOnlyList<ShareChangeRow> Unsent { get; private set; } = Array.Empty<ShareChangeRow>();
    public bool HasUnsent => Unsent.Count > 0;
    public string UnsentText { get; private set; } = "";

    /// <summary>Whether friends are up to date.</summary>
    public string SentText { get; private set; } = "";

    /// <summary>The changes by name: only when they wait for the player (they're gone in a minute otherwise).</summary>
    public bool ShowsUnsent { get; private set; }
    public string OptionsText { get; private set; } = "";

    /// <summary>No name is known (not signed in, none typed before), so it's asked for right away and not under Options.</summary>
    public bool AsksName => _hadNoName && !IsShared;
    public bool HasName => !AsksName;

    private readonly bool _hadNoName;

    private bool _canSend;

    private void Update()
    {
        var share = Shared.SharingOf(_instance);
        var mine = Shared.ModsOf(_instance);
        var problem = Shared.ProblemOf(_instance);
        var chosen = Shared.ChosenOf(_instance);
        var code = Shared.CodeOf(_instance);
        IsShared = code is not null;
        IsLooking = mine is null && problem is null;
        IsEmpty = mine is { } m && m.Mods.All(x => !x.Mod.Enabled) && !IsShared;
        HasMods = !IsLooking && !IsEmpty && mine is not null;
        Invite = code is null ? "" : ModalLink.ForFriends(code);

        Title = IsShared ? $"{_instance.Name} is shared" : $"Share {_instance.Name}";
        Message = IsShared ? "Send this link to your friends. It opens Modal, which makes the same instance for them."
            : IsEmpty ? "It has no mods to share yet. Add some, then come back."
            : $"Friends get an instance with the same {(IsLooking || mine is null ? "mods" : SharedMods.Count(chosen.Count, "mod"))} in the same versions. Your worlds, settings and resource packs aren't shared.";

        var known = chosen.Count(c => c.Keys.Count > 0);
        var byHand = chosen.Where(c => c.Keys.Count == 0).ToList();
        var missing = mine is null ? new() : mine.Value.Mods.Where(x => x.Mod.Enabled && SharedMods.IsSkipped(x, share))
            .Select(x => (Mod: x, By: ListCompare.NeededBy(x, chosen))).Where(x => x.By is not null).Take(3).ToList();
        var tooMany = known > SharedList.MostMods || byHand.Count > SharedList.MostOthers;
        Warning = problem is not null ? "Its mods couldn't be read: " + problem
            : mine is { Complete: false } ? "Modrinth couldn't be reached to look these mods up, so the list can't be sent yet."
            : known > SharedList.MostMods ? $"A list holds {SharedList.MostMods} mods at most. Leave some out."
            : byHand.Count > SharedList.MostOthers ? $"A list holds {SharedList.MostOthers} mods that aren't on Modrinth or CurseForge at most. Leave some out."
            : missing.Count > 0 ? string.Join(" ", missing.Select(x => $"{ProjectNames.Show(x.By!.Mod.DisplayName)} needs {ProjectNames.Show(x.Mod.Mod.DisplayName)}, which you left out.")) + " Your friends' game may not start without it."
            : null;
        Notice = mine is { Complete: true } && byHand.Count > 0
            ? $"{Names(byHand.Select(b => b.Mod.DisplayName).ToList())} {(byHand.Count == 1 ? "isn't" : "aren't")} on Modrinth or CurseForge. Friends see the name, and need the file from you." : null;

        var sent = Shared.UnsentOf(_instance);
        var game = _instance.GameVersion;
        Unsent = sent is null || !HasMods || mine is { Complete: false } ? Array.Empty<ShareChangeRow>()
            : sent.Added.Select(a => new ShareChangeRow(ProjectNames.Show(a.Title), "Added"))
                .Concat(sent.Updated.Select(u => new ShareChangeRow(ProjectNames.Show(u.Now.Title), Versions(ModVersionText.Pair(u.Was.VersionName, u.Now.VersionName, game)))))
                .Concat(sent.Removed.Select(x => new ShareChangeRow(ProjectNames.Show(x.Title), "Removed"))).ToList();
        SentText = HasUnsent ? $"{SharedMods.Count(Unsent.Count, "change")} not sent yet" : "Everything is sent";
        UnsentText = !HasUnsent ? $"{SharedMods.Count(share.Sent.Count, "mod")}, last sent {Formatting.Relative(share.Time)}." : SendsAlone ? "Friends get this within a minute." : "Friends get this when you press Send now.";
        ShowsUnsent = HasUnsent && !SendsAlone;
        var left = mine?.Mods.Count(x => x.Mod.Enabled && SharedMods.IsSkipped(x, share)) ?? 0;
        OptionsText = string.Join(", ", new[]
        {
            share.Note.Length > 0 ? "with a note" : "", left > 0 ? $"{SharedMods.Count(left, "mod")} left out" : "", IsShared && !SendsAlone ? "changes sent by hand" : "",
        }.Where(t => t.Length > 0)) is { Length: > 0 } chosenOptions ? char.ToUpper(chosenOptions[0]) + chosenOptions[1..]
            : AsksName ? "A note, and mods to leave out" : "Your name, a note, and mods to leave out";
        LeaveOutText = left == 0 ? "Leave mods out" : $"{SharedMods.Count(left, "mod")} left out";
        _canSend = HasMods && chosen.Count > 0 && !tooMany && mine is { Complete: true };
        if (IsPicking && Rows.Count == 0) ShowRows();
        OnPropertyChanged(string.Empty);
        ShareCommand.NotifyCanExecuteChanged();
        SendNowCommand.NotifyCanExecuteChanged();
    }

    private static string Versions((string Was, string Now) v) => v.Was.Length > 0 && v.Now.Length > 0 && v.Was != v.Now ? $"{v.Was}  →  {v.Now}" : "Updated";

    private static string Names(IReadOnlyList<string> names)
    {
        var shown = names.Take(4).Select(ProjectNames.Show).ToList();
        if (names.Count > shown.Count) return string.Join(", ", shown) + $" and {names.Count - shown.Count} more";
        return shown.Count == 1 ? shown[0] : string.Join(", ", shown.SkipLast(1)) + " and " + shown[^1];
    }

    // ------------------------------------------------------------ what goes with it

    [ObservableProperty] private string _name;
    [ObservableProperty] private string _note;

    /// <summary>Changes go out by themselves, a minute after the last one.</summary>
    [ObservableProperty] private bool _sendsAlone;

    partial void OnSendsAloneChanged(bool value) => Shared.Edit(_instance, s => s.ByHand = !value);

    /// <summary>The name and note as typed, kept when the box is left (each letter would be a new list).</summary>
    [RelayCommand]
    private void KeepText()
    {
        if (Name.Trim() != Shared.MyName) Shared.MyName = Name;
        if (Note.Trim() != Shared.SharingOf(_instance).Note) Shared.Edit(_instance, s => s.Note = Note.Trim());
    }

    /// <summary>What can be changed but doesn't have to be.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(OptionsButton))] private bool _hasOptionsOpen;

    public string OptionsButton => HasOptionsOpen ? "Hide" : "Change";

    [RelayCommand]
    private void ToggleOptions() => HasOptionsOpen = !HasOptionsOpen;

    // ---- mods left out

    [ObservableProperty] private bool _isPicking;
    [ObservableProperty] private string _search = "";

    public bool CanSearch => (Shared.ModsOf(_instance)?.Mods.Count(m => m.Mod.Enabled) ?? 0) > SearchFrom;
    public IReadOnlyList<ShareModRow> Rows { get; private set; } = Array.Empty<ShareModRow>();

    partial void OnIsPickingChanged(bool value)
    {
        if (value) HasOptionsOpen = true;
        ShowRows();
    }

    partial void OnSearchChanged(string value) => ShowRows();

    private void ShowRows()
    {
        var share = Shared.SharingOf(_instance);
        Rows = !IsPicking || Shared.ModsOf(_instance) is not { } mine ? Array.Empty<ShareModRow>()
            : mine.Mods.Where(m => m.Mod.Enabled && m.Mod.DisplayName.Contains(Search.Trim(), StringComparison.CurrentCultureIgnoreCase))
                .Select(m => new ShareModRow(m.Mod.DisplayName, ModVersionText.Short(m.Mod.Version, _instance.GameVersion), !SharedMods.IsSkipped(m, share), on =>
                    Shared.Edit(_instance, s => s.Skip = on ? s.Skip.Except(ListCompare.KeysOf(m)).ToList() : s.Skip.Union(ListCompare.KeysOf(m)).ToList()))).ToList();
        OnPropertyChanged(nameof(Rows));
    }

    [RelayCommand]
    private void TogglePicking() => IsPicking = !IsPicking;

    // ------------------------------------------------------------ what can be done

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ShareCommand), nameof(SendNowCommand))]
    private bool _isBusy;

    [ObservableProperty] private string? _error;

    /// <summary>The link was copied a moment ago.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CopyText))] private bool _isCopied;

    public string CopyText => IsCopied ? "Copied" : "Copy link";

    private bool CanSend => _canSend && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task ShareAsync()
    {
        KeepText();
        if (await SendAsync(newCode: true)) await CopyAsync();
    }

    [RelayCommand(CanExecute = nameof(CanSend))]
    private Task SendNowAsync() => SendAsync(newCode: false);

    private async Task<bool> SendAsync(bool newCode)
    {
        IsBusy = true;
        Error = null;
        try
        {
            await Shared.SendAsync(_instance, newCode, _closed.Token);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex) when (ex is ShareException or IOException or UnauthorizedAccessException)
        {
            Error = ex.Message;
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task CopyAsync()
    {
        if (Shared.CodeOf(_instance) is not { } code || !await Platform.CopyAsync(SharedMods.MessageFor(_instance.Name, code))) return;
        IsCopied = true;
        await Task.Delay(TimeSpan.FromSeconds(2));
        IsCopied = false;
    }

    [RelayCommand]
    private Task LookAgainAsync() => Shared.LookAsync(_instance);

    [RelayCommand]
    private void StopSharing() => Close(Stop);

    [RelayCommand]
    private void Cancel() => Close();
}
