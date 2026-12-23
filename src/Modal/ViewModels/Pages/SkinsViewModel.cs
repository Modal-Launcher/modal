using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Controls.Scenes;
using Modal.Core.Auth;
using Modal.Core.Skins;
using Modal.Services;
using Modal.Skins;
using Modal.ViewModels.Dialogs;

namespace Modal.ViewModels.Pages;

public sealed partial class SkinItemViewModel : ObservableObject
{
    public SkinItemViewModel(SkinEntry? entry, string name, SkinModel model, bool isCurrent)
    {
        Entry = entry;
        _name = name;
        _model = model;
        IsCurrent = isCurrent;
    }

    /// <summary>The library entry; null for the skin the account is wearing.</summary>
    public SkinEntry? Entry { get; }

    public bool IsCurrent { get; }
    public bool IsLibrary => Entry is not null;

    [ObservableProperty] private string _name;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ModelText))]
    private SkinModel _model;

    [ObservableProperty] private Bitmap? _texture;

    /// <summary>It has "Wear if" rules (a small badge says so).</summary>
    [ObservableProperty] private bool _hasRules;

    public string ModelText => Model == SkinModel.Slim ? "Slim" : "Classic";
}

public sealed partial class CapeItemViewModel : ObservableObject
{
    public CapeItemViewModel(ProfileCape? cape)
    {
        Cape = cape;
    }

    public ProfileCape? Cape { get; }
    public string Title => Cape?.Alias ?? "No cape";
    public bool IsNone => Cape is null;

    /// <summary>For its right-click menu: "Wear cape", or "Hide cape" for no cape.</summary>
    public string WearText => IsNone ? "Hide cape" : "Wear cape";

    [ObservableProperty] private Bitmap? _texture;

    /// <summary>It has "Wear if" rules (a small badge says so).</summary>
    [ObservableProperty] private bool _hasRules;
}

public sealed partial class SkinsViewModel : PageViewModel
{
    private readonly AppServices _services;
    private bool _syncing;

    public SkinsViewModel(AppServices services)
    {
        _services = services;
        services.Accounts.Changed += () => Dispatcher.UIThread.Post(() => _ = ReloadAsync());
        services.WearRules.Changed += RefreshRuleBadges;
    }

    private void RefreshRuleBadges()
    {
        foreach (var item in Items) item.HasRules = item.Entry is { } e && _services.WearRules.For(WearTarget.Skin, e.Id).Any();
        foreach (var cape in Capes) cape.HasRules = _services.WearRules.For(WearTarget.Cape, cape.Cape?.Id ?? "").Any();
    }

    // ------------------------------------------------------------ right-click menus

    [RelayCommand]
    private async Task WearItemAsync(SkinItemViewModel item)
    {
        Selected = item;
        await WearAsync();
    }

    [RelayCommand]
    private void EditItem(SkinItemViewModel item)
    {
        Selected = item;
        Edit();
    }

    [RelayCommand]
    private async Task DeleteItemAsync(SkinItemViewModel item)
    {
        Selected = item;
        await DeleteAsync();
    }

    [RelayCommand]
    private Task WearIfSkinAsync(SkinItemViewModel item)
        => item.Entry is { } entry ? WearIfViewModel.ShowForSkinAsync(_services, entry) : Task.CompletedTask;

    [RelayCommand]
    private void WearCape(CapeItemViewModel cape) => SelectedCape = cape;

    [RelayCommand]
    private Task WearIfCapeAsync(CapeItemViewModel cape) => WearIfViewModel.ShowForCapeAsync(_services, cape.Cape?.Id ?? "", cape.Title);

    public ObservableCollection<SkinItemViewModel> Items { get; } = new();

    public ObservableCollection<CapeItemViewModel> Capes { get; } = new();

    public IReadOnlyList<string> Models { get; } = new[] { "Classic", "Slim" };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(CanWear), nameof(CanDelete), nameof(CanChangeModel))]
    private SkinItemViewModel? _selected;

    [ObservableProperty] private string _selectedModel = "Classic";
    [ObservableProperty] private bool _showBack;
    [ObservableProperty] private CapeItemViewModel? _selectedCape;
    [ObservableProperty] private Bitmap? _activeCapeTexture;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanWear), nameof(CanChangeModel))]
    private bool _hasAccount;

    [ObservableProperty] private string _accountName = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanWear), nameof(CanChangeModel))]
    private bool _isBusy;

    /// <summary>Where the account's current skin image is (to send it back with the other arm model).</summary>
    private string? _currentSkinUrl;

    [ObservableProperty] private string? _busyText;
    [ObservableProperty] private bool _hasCapes;

    public bool HasSelection => Selected is not null;
    public bool CanWear => HasAccount && !IsBusy && Selected is { IsLibrary: true };
    public bool CanDelete => Selected is { IsLibrary: true };
    /// <summary>
    /// A library skin's model is just saved; the skin being worn is sent to the account again with the other model
    /// (not while that's under way, so quick clicks don't send several).
    /// </summary>
    public bool CanChangeModel => Selected is { IsLibrary: true } || (Selected is { IsCurrent: true } && HasAccount && !IsBusy);

    public override void OnNavigatedTo() => _ = ReloadAsync();

    partial void OnSelectedChanged(SkinItemViewModel? value)
    {
        _syncing = true;
        SelectedModel = value?.Model == SkinModel.Slim ? "Slim" : "Classic";
        _syncing = false;
    }

    partial void OnSelectedModelChanged(string value)
    {
        if (_syncing || Selected is not { } item) return;
        var model = value == "Slim" ? SkinModel.Slim : SkinModel.Classic;
        if (item.Entry is { } entry)
        {
            item.Model = model;
            _services.Skins.Update(entry, entry.Name, model);
        }
        else if (item.IsCurrent && item.Model != model)
        {
            _ = ChangeCurrentModelAsync(item, model);
        }
    }

    /// <summary>
    /// The skin being worn, with the other arm model: the same image is uploaded again (Minecraft keeps the model with
    /// the skin, so there's no other way to change it). The preview switches at once; if it fails, it switches back.
    /// </summary>
    private async Task ChangeCurrentModelAsync(SkinItemViewModel current, SkinModel model)
    {
        var before = current.Model;
        current.Model = model;
        var changed = _services.Accounts.Active is { } account && _currentSkinUrl is { } url
                      && await _services.Wear.ConfirmManualChangeAsync(WearTarget.Skin, account) && await RunAsync("Changing your arm model", async () =>
        {
            var png = await Core.Net.ModalHttp.Client.GetByteArrayAsync(url);
            ApplyProfile(await _services.SkinService.UploadSkinAsync(account, png, model, CancellationToken.None));
            _services.Toasts.Success(model == SkinModel.Slim ? "Now using slim arms" : "Now using classic arms",
                "It shows in game the next time you join a world.");
        });
        if (changed) return;
        if (_currentSkinUrl is null) _services.Toasts.Warning("Couldn't change the arm model", "Your current skin hasn't loaded yet. Try again in a moment.");
        current.Model = before;
        if (Selected == current)
        {
            _syncing = true;
            SelectedModel = before == SkinModel.Slim ? "Slim" : "Classic";
            _syncing = false;
        }
    }

    partial void OnSelectedCapeChanged(CapeItemViewModel? oldValue, CapeItemViewModel? newValue)
    {
        ActiveCapeTexture = newValue?.Texture;
        if (!_syncing && newValue is not null) _ = ApplyCapeAsync(newValue, oldValue);
    }

    // ------------------------------------------------------------ loading

    private async Task ReloadAsync()
    {
        var previous = Selected?.Entry?.Id ?? (Selected?.IsCurrent == true ? "current" : null);
        // Skins are a Microsoft account's: an offline one is treated as no account here.
        var account = _services.Accounts.Active is { Offline: false } signedIn ? signedIn : null;
        HasAccount = account is not null;
        AccountName = account?.Username ?? "";

        Items.Clear();
        if (account is not null)
        {
            var current = new SkinItemViewModel(null, "Current skin",
                account.SkinVariant?.Equals("SLIM", StringComparison.OrdinalIgnoreCase) == true ? SkinModel.Slim : SkinModel.Classic, true);
            Items.Add(current);
            _currentSkinUrl = account.SkinUrl;
            if (account.SkinUrl is { } url) _ = LoadRemoteAsync(current, url);
        }

        foreach (var entry in _services.Skins.Entries)
        {
            var item = new SkinItemViewModel(entry, entry.Name, entry.Model, false) { Texture = LoadFile(_services.Skins.PathOf(entry)) };
            Items.Add(item);
        }

        Selected = Items.FirstOrDefault(i => (i.Entry?.Id ?? (i.IsCurrent ? "current" : null)) == previous) ?? Items.FirstOrDefault();
        RefreshRuleBadges();

        if (account is not null) await LoadProfileAsync(account);
    }

    /// <summary>Which load is the latest: one for an account switched away from meanwhile is dropped.</summary>
    private int _profileLoad;

    private async Task LoadProfileAsync(MinecraftAccount account)
    {
        var load = ++_profileLoad;
        try
        {
            var profile = await _services.SkinService.GetProfileAsync(account, CancellationToken.None);
            if (load != _profileLoad || _services.Accounts.Active?.Uuid != account.Uuid) return;
            ApplyProfile(profile);
        }
        catch (Exception ex) when (ex is AuthException or InvalidOperationException or HttpRequestException or OperationCanceledException)
        {
            // Offline, timed out or signed out: the library and editor still work.
            if (load == _profileLoad) HasCapes = false;
        }
    }

    private void ApplyProfile(SkinProfile profile)
    {
        if (Items.FirstOrDefault(i => i.IsCurrent) is { } current)
        {
            current.Model = profile.Skin?.Model ?? SkinModel.Classic;
            if (profile.Skin is { } skin)
            {
                _currentSkinUrl = skin.Url;
                _ = LoadRemoteAsync(current, skin.Url);
            }
            if (Selected == current)
            {
                _syncing = true;
                SelectedModel = current.Model == SkinModel.Slim ? "Slim" : "Classic";
                _syncing = false;
            }
        }

        _syncing = true;
        Capes.Clear();
        Capes.Add(new CapeItemViewModel(null));
        foreach (var cape in profile.Capes)
        {
            var item = new CapeItemViewModel(cape);
            Capes.Add(item);
            _ = LoadCapeAsync(item);
        }
        SelectedCape = Capes.FirstOrDefault(c => c.Cape?.IsActive == true) ?? Capes[0];
        _syncing = false;
        HasCapes = profile.Capes.Count > 0;
        RefreshRuleBadges();
    }

    private async Task LoadRemoteAsync(SkinItemViewModel item, string url)
        => item.Texture = await _services.Images.GetAsync(url, decodeWidth: 0);

    private async Task LoadCapeAsync(CapeItemViewModel item)
    {
        item.Texture = await _services.Images.GetAsync(item.Cape!.Url, decodeWidth: 0);
        if (SelectedCape == item) ActiveCapeTexture = item.Texture;
    }

    private static Bitmap? LoadFile(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return new Bitmap(stream);
        }
        catch
        {
            return null;
        }
    }

    // ------------------------------------------------------------ adding skins

    [RelayCommand]
    private async Task AddFromFileAsync()
    {
        var storage = _services.MainWindow?.StorageProvider;
        if (storage is null) return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a skin",
            AllowMultiple = true,
            FileTypeFilter = new[] { new FilePickerFileType("Skin image") { Patterns = new[] { "*.png" } } },
        });

        foreach (var file in files)
        {
            try
            {
                await using var stream = await file.OpenReadAsync();
                using var ms = new MemoryStream();
                await stream.CopyToAsync(ms);
                var entry = AddToLibrary(ms.ToArray(), Path.GetFileNameWithoutExtension(file.Name), null);
                _services.Toasts.Success($"Added {entry.Name}");
            }
            catch (Exception ex)
            {
                _services.Toasts.Error($"Couldn't add {file.Name}", ex.Message);
            }
        }
        await ReloadAsync();
    }

    [RelayCommand]
    private async Task ImportFromPlayerAsync()
    {
        var player = await ImportSkinViewModel.ShowAsync(_services);
        if (player is null) return;
        try
        {
            var entry = AddToLibrary(player.Png, player.Name, player.Model);
            await ReloadAsync();
            Selected = Items.FirstOrDefault(i => i.Entry == entry);
            _services.Toasts.Success($"Added {player.Name}'s skin");
        }
        catch (Exception ex)
        {
            _services.Toasts.Error("Couldn't add the skin", ex.Message);
        }
    }

    /// <summary>Stores a texture, upgrading old 64×32 skins and detecting the arm model when unknown.</summary>
    private SkinEntry AddToLibrary(byte[] png, string name, SkinModel? model)
    {
        if (SkinLibrary.Validate(png) is { } problem) throw new InvalidDataException(problem);
        using var doc = SkinDocument.FromPng(png);
        return _services.Skins.Add(doc.ToPng(), name, model ?? doc.Model);
    }

    [RelayCommand]
    private void CreateNew()
        => _services.Navigator?.OpenPage(SkinEditorViewModel.ForNew(_services, SkinModel.Classic));

    [RelayCommand]
    private void Edit()
    {
        if (Selected is not { } item) return;
        if (item.Entry is { } entry)
        {
            _services.Navigator?.OpenPage(SkinEditorViewModel.ForEntry(_services, entry));
        }
        else if (item.Texture is { } texture)
        {
            // The current skin isn't a file yet: edit a copy that will be saved to the library.
            using var ms = new MemoryStream();
#pragma warning disable CS0618
            texture.Save(ms);
#pragma warning restore CS0618
            _services.Navigator?.OpenPage(SkinEditorViewModel.ForCopy(_services, ms.ToArray(), $"{AccountName}'s skin", item.Model));
        }
    }

    [RelayCommand]
    private async Task DeleteAsync()
    {
        if (Selected?.Entry is not { } entry) return;
        var confirmed = await ConfirmViewModel.ShowAsync(_services, $"Delete {entry.Name}?",
            "The skin is removed from your library. Your account keeps wearing whatever skin it has now.", "Delete", danger: true,
            picture: new(ConfirmAct.Break, BlockArt.Head(_services.Skins.PathOf(entry), entry.Name)));
        if (!confirmed) return;
        _services.Skins.Delete(entry);
        await ReloadAsync();
    }

    // ------------------------------------------------------------ account changes

    [RelayCommand]
    private async Task WearAsync()
    {
        if (Selected?.Entry is not { } entry || _services.Accounts.Active is not { } account) return;
        if (!await _services.Wear.ConfirmManualChangeAsync(WearTarget.Skin, account, to: BlockArt.Head(_services.Skins.PathOf(entry), entry.Name))) return;
        await RunAsync("Changing your skin", async () =>
        {
            var png = await File.ReadAllBytesAsync(_services.Skins.PathOf(entry));
            var profile = await _services.SkinService.UploadSkinAsync(account, png, entry.Model, CancellationToken.None);
            ApplyProfile(profile);
            _services.Toasts.Success($"You're now wearing {entry.Name}", "It shows in game the next time you join a world.");
        });
    }

    [RelayCommand]
    private async Task ResetAsync()
    {
        if (_services.Accounts.Active is not { } account) return;
        if (_services.Wear.InEffect(WearTarget.Skin, account) is not null)
        {
            if (!await _services.Wear.ConfirmManualChangeAsync(WearTarget.Skin, account, to: BlockArt.DefaultHead)) return;
        }
        else if (!await ConfirmViewModel.ShowAsync(_services, "Go back to the default skin?",
            "Your account will wear one of Minecraft's default skins. Skins in your library aren't affected.", "Reset skin",
            picture: new(ConfirmAct.Swap, BlockArt.Head(account.SkinUrl, account.Username), BlockArt.DefaultHead)))
        {
            return;
        }
        await RunAsync("Resetting your skin", async () =>
        {
            ApplyProfile(await _services.SkinService.ResetSkinAsync(account, CancellationToken.None));
            _services.Toasts.Success("Back to the default skin");
        });
    }

    private async Task ApplyCapeAsync(CapeItemViewModel cape, CapeItemViewModel? previous)
    {
        if (_services.Accounts.Active is not { } account) return;
        if (!await _services.Wear.ConfirmManualChangeAsync(WearTarget.Cape, account, BlockArt.Cape(previous?.Cape?.Url), BlockArt.Cape(cape.Cape?.Url)))
        {
            // Not changed after all: the cape that's on stays picked.
            _syncing = true;
            SelectedCape = previous;
            _syncing = false;
            return;
        }
        await RunAsync(cape.IsNone ? "Hiding your cape" : "Equipping cape", async () =>
        {
            ApplyProfile(await _services.SkinService.SetCapeAsync(account, cape.Cape?.Id, CancellationToken.None));
            _services.Toasts.Success(cape.IsNone ? "Cape hidden" : $"Wearing the {cape.Title} cape");
        });
    }

    /// <summary>Runs an account change with the busy state up; false (after saying why) if it failed.</summary>
    private async Task<bool> RunAsync(string text, Func<Task> work)
    {
        IsBusy = true;
        BusyText = text;
        try
        {
            await work();
            return true;
        }
        catch (Exception ex)
        {
            _services.Toasts.Error("Couldn't change your look", ex is HttpRequestException
                ? "Check your internet connection and try again." : ex.Message);
            return false;
        }
        finally
        {
            IsBusy = false;
            BusyText = null;
        }
    }

    [RelayCommand]
    private void TurnAround() => ShowBack = !ShowBack;

    [RelayCommand]
    private Task SignInAsync() => LoginViewModel.ShowAsync(_services);
}
