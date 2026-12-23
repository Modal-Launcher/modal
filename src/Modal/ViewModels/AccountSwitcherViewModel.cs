using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Controls.Scenes;
using Modal.Core.Auth;
using Modal.Services;
using Modal.ViewModels.Dialogs;

namespace Modal.ViewModels;

public sealed partial class AccountItemViewModel : ObservableObject
{
    private readonly AccountSwitcherViewModel _owner;

    public AccountItemViewModel(AccountSwitcherViewModel owner, MinecraftAccount account, bool isActive)
    {
        _owner = owner;
        Account = account;
        IsActive = isActive;
    }

    public MinecraftAccount Account { get; }
    public string Username => Account.Username;
    public string? SkinUrl => Account.SkinUrl;
    public bool IsActive { get; }
    public string Detail => IsActive ? "Playing as this account" : "Switch to this account";

    [RelayCommand]
    private void Use() => _owner.Use(this);

    [RelayCommand]
    private Task RemoveAsync() => _owner.RemoveAsync(this);
}

/// <summary>The account menu that opens upwards from the account chip at the bottom of the sidebar.</summary>
public sealed partial class AccountSwitcherViewModel : ObservableObject
{
    private readonly AppServices _services;

    public AccountSwitcherViewModel(AppServices services)
    {
        _services = services;
        services.Accounts.Changed += () => Dispatcher.UIThread.Post(Refresh);
        Refresh();
    }

    public ObservableCollection<AccountItemViewModel> Items { get; } = new();

    [ObservableProperty] private bool _hasAccounts;

    private void Refresh()
    {
        Items.Clear();
        var active = _services.Accounts.Active;
        foreach (var a in _services.Accounts.Accounts)
            Items.Add(new AccountItemViewModel(this, a, a.Uuid == active?.Uuid));
        HasAccounts = Items.Count > 0;
    }

    [RelayCommand]
    private async Task AddAccountAsync()
    {
        var account = await LoginViewModel.ShowAsync(_services);
        if (account is not null) _services.Toasts.Success($"Signed in as {account.Username}");
    }

    internal void Use(AccountItemViewModel item)
    {
        if (item.IsActive) return;
        _services.Accounts.SetActive(item.Account);
        _services.Toasts.Success($"Playing as {item.Username}");
    }

    internal async Task RemoveAsync(AccountItemViewModel item)
    {
        var confirmed = await ConfirmViewModel.ShowAsync(_services, $"Sign out {item.Username}?",
            "Modal will forget this account. You can sign in again any time.", "Sign out", danger: true,
            picture: new(ConfirmAct.Leave, BlockArt.Head(item.SkinUrl, item.Username)));
        if (confirmed) _services.Accounts.Remove(item.Account);
    }
}
