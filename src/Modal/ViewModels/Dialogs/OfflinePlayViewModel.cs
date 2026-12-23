using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Controls.Scenes;
using Modal.Core.Auth;
using Modal.Core.Net;
using Modal.Services;

namespace Modal.ViewModels.Dialogs;

/// <summary>What Play's offline picker decided: the account to play as offline, or that the internet is back.</summary>
public sealed record OfflinePlayChoice(MinecraftAccount? Account, bool BackOnline);

/// <summary>
/// Play without an internet connection: the only place offline accounts are made or used. Locked (with why) until a
/// Microsoft account signed in here is proven to own Minecraft (AccountStore.CheckOwnershipAsync); then a list of the
/// Microsoft accounts' own names and the offline names made here, to play this one game as.
/// </summary>
public sealed partial class OfflinePlayViewModel : DialogViewModel
{
    private const string GetMinecraftUrl = "https://www.minecraft.net/store/minecraft-java-bedrock-edition-pc";

    private static readonly string[] AvatarColours = { "#2F6B9A", "#5B4BA8", "#2E7A57", "#9A5B2F", "#8A3F6E", "#3F6E8A" };

    private readonly AppServices _services;
    private readonly CancellationTokenSource _closing = new();

    private OfflinePlayViewModel(AppServices services, OwnershipStatus status)
    {
        _services = services;
        Apply(status);
        Who ??= WhoPlays();
    }

    /// <summary>
    /// Shows the picker (or why offline play is locked). Null when cancelled; <see cref="OfflinePlayChoice.BackOnline"/>
    /// when the internet came back, so Play carries on as usual.
    /// </summary>
    public static async Task<OfflinePlayChoice?> ShowAsync(AppServices services)
    {
        var status = await services.Accounts.CheckOwnershipAsync(CancellationToken.None);
        // Online after all (the check just now reached the internet): no picker.
        if (!status.Owned && services.Accounts.Accounts.Count > 0 && await Connectivity.IsOnlineAsync(CancellationToken.None))
            return new OfflinePlayChoice(null, true);
        return await services.Dialogs.ShowAsync(new OfflinePlayViewModel(services, status)) as OfflinePlayChoice;
    }

    public ObservableCollection<OfflinePlayRow> Rows { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUnlocked))]
    private bool _isLocked;

    public bool IsUnlocked => !IsLocked;

    /// <summary>Why offline play is locked, in the box under the title.</summary>
    [ObservableProperty] private string? _lockedReason;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayText), nameof(CanPlay))]
    private OfflinePlayRow? _selected;

    /// <summary>Who's in the picture: the picked name, or whoever is signed in while it's locked.</summary>
    [ObservableProperty] private BlockArt? _who;

    /// <summary>The connection is being tried.</summary>
    [ObservableProperty] private bool _isTrying;

    private BlockArt WhoPlays()
    {
        if (Selected is { Account.Offline: true } offline) return BlockArt.Glyph(offline.Initial, (offline.Colour as ISolidColorBrush)?.Color ?? Colors.Gray);
        var account = Selected?.Account ?? _services.Accounts.Active;
        return account is null ? BlockArt.Logo : BlockArt.Head(account.SkinUrl, account.Username);
    }

    public string PlayText => Selected is { } row ? $"Play as {row.Name}" : "Play";

    public bool CanPlay => Selected is not null && !IsWorking;

    /// <summary>The "Add offline name" box is open.</summary>
    [ObservableProperty] private bool _isAdding;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAdd))]
    private string _newName = "";

    public bool CanAdd => !IsWorking && AccountStore.IsValidOfflineName(NewName.Trim());

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAdd), nameof(CanPlay))]
    private bool _isWorking;

    /// <summary>A line under the list or the box: a name that can't be added, or "Still no connection".</summary>
    [ObservableProperty] private string? _notice;

    partial void OnNewNameChanged(string value) => Notice = null;

    partial void OnSelectedChanged(OfflinePlayRow? oldValue, OfflinePlayRow? newValue)
    {
        if (oldValue is not null) oldValue.IsSelected = false;
        if (newValue is not null) newValue.IsSelected = true;
        Who = WhoPlays();
    }

    private void Apply(OwnershipStatus status)
    {
        IsLocked = !status.Owned;
        LockedReason = _services.Accounts.Accounts.Count == 0 ? AccountStore.NoMicrosoftAccountText : status.Why;
        if (IsLocked) return;

        var keep = Selected?.Account;
        Rows.Clear();
        var active = _services.Accounts.Active;
        foreach (var account in _services.Accounts.Accounts.OrderByDescending(a => a.Uuid == active?.Uuid))
            Rows.Add(new OfflinePlayRow(this, account, "Your Microsoft account name", Colour(0)));
        var i = 1;
        foreach (var account in _services.Accounts.OfflineAccounts)
        {
            var detail = account.LastPlayedOffline is { } played ? "Played " + Formatting.Relative(played) : "Never played";
            Rows.Add(new OfflinePlayRow(this, account, detail, Colour(i++)));
        }
        Selected = Rows.FirstOrDefault(r => keep is not null && r.Account.Offline == keep.Offline && r.Account.Uuid == keep.Uuid)
            ?? Rows.FirstOrDefault();
    }

    private static IBrush Colour(int i) => SolidColorBrush.Parse(AvatarColours[i % AvatarColours.Length]);

    internal void Select(OfflinePlayRow row) => Selected = row;

    [RelayCommand]
    private void Play()
    {
        if (CanPlay) Close(new OfflinePlayChoice(Selected!.Account, false));
    }

    [RelayCommand]
    private void StartAdding()
    {
        Notice = null;
        NewName = "";
        IsAdding = true;
    }

    [RelayCommand]
    private void StopAdding()
    {
        IsAdding = false;
        Notice = null;
    }

    [RelayCommand]
    private async Task AddAsync()
    {
        if (!CanAdd) return;
        IsWorking = true;
        Notice = null;
        try
        {
            var account = await _services.Accounts.AddOfflineAsync(NewName, _closing.Token);
            IsAdding = false;
            Apply(new OwnershipStatus(true, null));
            Selected = Rows.FirstOrDefault(r => r.Account.Offline && r.Account.Uuid == account.Uuid) ?? Selected;
        }
        catch (AuthException ex)
        {
            // Online again, or the proof ran out while the dialog was open: the reason, as the list's own state.
            if (await RecheckAsync()) return;
            Notice = ex.Message;
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            IsWorking = false;
        }
    }

    /// <summary>"Try connecting again" and "Try again": back online closes this; otherwise the lock is checked again.</summary>
    [RelayCommand]
    private async Task TryAgainAsync()
    {
        IsWorking = IsTrying = true;
        Notice = null;
        try
        {
            if (await RecheckAsync()) return;
            Notice = "Still no connection.";
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            IsWorking = IsTrying = false;
        }
    }

    /// <summary>True when the internet is back (and this closed); otherwise the lock and list are brought up to date.</summary>
    private async Task<bool> RecheckAsync()
    {
        if (await Connectivity.IsOnlineAsync(_closing.Token))
        {
            Finish(new OfflinePlayChoice(null, true), OfflineScene.Stays);
            return true;
        }
        Apply(await _services.Accounts.CheckOwnershipAsync(_closing.Token));
        return false;
    }

    [RelayCommand]
    private static void GetMinecraft() => Platform.OpenUrl(GetMinecraftUrl);

    [RelayCommand]
    private void Cancel() => Close(null);

    public override void OnClosed() => _closing.Cancel();
}

/// <summary>A name in the offline picker: a Microsoft account's own, or an offline one made here.</summary>
public sealed partial class OfflinePlayRow : ObservableObject
{
    private readonly OfflinePlayViewModel _owner;

    public OfflinePlayRow(OfflinePlayViewModel owner, MinecraftAccount account, string detail, IBrush colour)
    {
        _owner = owner;
        Account = account;
        Detail = detail;
        Colour = colour;
    }

    public MinecraftAccount Account { get; }
    public string Name => Account.Username;
    public string Initial => Name.Length > 0 ? Name[..1].ToUpperInvariant() : "?";
    public string Detail { get; }
    public IBrush Colour { get; }

    [ObservableProperty] private bool _isSelected;

    [RelayCommand]
    private void Select() => _owner.Select(this);
}
