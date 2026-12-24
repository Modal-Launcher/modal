using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Controls.Scenes;
using Modal.Core.Instances;
using Modal.Core.Loaders;
using Modal.Services;
using Modal.ViewModels.Dialogs;

namespace Modal.ViewModels.Pages;

/// <summary>
/// The Settings tab's mod loader: which one the instance runs (another is reviewed first, see
/// <see cref="LoaderSwitchViewModel"/>), and which version of it, changed as new ones come out. A new version installs on
/// the next launch (as Repair does), and the old one stays installed, so switching back is quick.
/// </summary>
public sealed partial class InstanceDetailViewModel
{
    // ---- which loader

    public IReadOnlyList<LoaderChoice> Loaders { get; } =
        new[] { LoaderType.Vanilla, LoaderType.Fabric, LoaderType.Quilt, LoaderType.Forge, LoaderType.NeoForge }.Select(l => new LoaderChoice(l, LoaderInfo.DisplayName(l))).ToList();

    [ObservableProperty] private LoaderChoice? _selectedLoader;
    private bool _showingLoader;

    /// <summary>A modpack's instance runs what the pack asks for: another loader would leave the pack behind.</summary>
    public bool CanSwitchLoader => !IsIsolated;

    /// <summary>Mods kept from loaders it was on, newest first.</summary>
    public ObservableCollection<KeptLoaderViewModel> KeptLoaders { get; } = new();

    [ObservableProperty] private bool _hasKeptLoaders;

    /// <summary>Selects the loader in use, and lists what's kept from others.</summary>
    private void ShowLoaderInUse()
    {
        _showingLoader = true;
        SelectedLoader = Loaders.FirstOrDefault(l => l.Type == Instance.Loader);
        _showingLoader = false;

        var kept = Instance.Model.Config.KeptLoaders.OrderByDescending(k => k.Kept).ToList();
        if (KeptLoaders.Select(k => k.Kept).SequenceEqual(kept) && KeptLoaders.All(k => k.IsForThisGame == (k.Kept.GameVersion == Instance.GameVersion))) return;
        KeptLoaders.Clear();
        foreach (var k in kept) KeptLoaders.Add(new KeptLoaderViewModel(this, Instance.Model, k));
        HasKeptLoaders = KeptLoaders.Count > 0;
    }

    partial void OnSelectedLoaderChanged(LoaderChoice? value)
    {
        if (_showingLoader || value is null || value.Type == Instance.Loader) return;
        var kept = Instance.Model.Config.KeptLoaders.Where(k => k.Loader == value.Type && k.GameVersion == Instance.GameVersion).MaxBy(k => k.Kept);
        // Once the list has closed: the pop-up opens over the page, with the loader in use picked again behind it
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = SwitchLoaderAsync(value.Type, kept));
    }

    internal async Task SwitchLoaderAsync(LoaderType loader, KeptLoader? kept)
    {
        ShowLoaderInUse();
        if (!CanSwitchLoader || !_services.VersionPicker.CanChange(Instance)) return;
        if (!await LetGoOfFilesAsync()) return;
        var choice = await _services.Dialogs.ShowAsync<LoaderSwitchChoice>(new LoaderSwitchViewModel(_services, Instance, loader, kept));
        if (choice is null) return;
        // (The page follows by itself: see OnContentChanged)
        if (choice.Restore is { } restore) await _services.LoaderSwitch.RestoreAsync(Instance, restore, choice.BackUpWorlds);
        else if (choice.Plan is { } plan) await _services.LoaderSwitch.SwitchAsync(Instance, plan, choice.BackUpWorlds);
    }

    internal async Task DeleteKeptAsync(KeptLoaderViewModel kept)
    {
        if (!_services.VersionPicker.CanChange(Instance)) return;
        if (!await ConfirmViewModel.ShowAsync(_services, $"Delete the mods kept from {kept.Name}?",
                "Switching back to it will look for today's mods instead. The mods this instance uses now aren't touched.", "Delete", danger: true,
                picture: new(ConfirmAct.Break, BlockArt.Words(LoaderInfo.DisplayName(kept.Kept.Loader), BlockArt.LoaderColor(kept.Kept.Loader))))) return;
        try
        {
            await Task.Run(() =>
            {
                InstanceVersions.DeleteKept(Instance.Model, kept.Kept);
                _services.Instances.Save(Instance.Model);
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _services.Toasts.Error("Couldn't delete all of them", ex.Message);
        }
        ShowLoaderInUse();
    }

    /// <summary>What the page showed last, so it follows when the instance moves to another loader.</summary>
    private LoaderType _shownLoader;

    /// <summary>The instance is on another loader than the page shows: what it can hold (mods, shaders) and its settings follow.</summary>
    private void FollowLoader()
    {
        if (_shownLoader == Instance.Loader) return;
        _shownLoader = Instance.Loader;
        // The versions listed are the other loader's
        _loaderVersionsCts?.Cancel();
        _showingLoaderVersion = true;
        LoaderVersions.Clear();
        SelectedLoaderVersion = null;
        _showingLoaderVersion = false;
        _loaderVersionsFor = null;
        LoaderVersionsMessage = null;
        NewerLoaderVersion = null;
        var kinds = KindsFor(Instance);
        if (kinds.Count != ContentKinds.Count)
        {
            var keep = kinds.FirstOrDefault(k => k.Type == SelectedKind.Type) ?? kinds[0];
            _swappingKinds = true;
            ContentKinds = kinds;
            OnPropertyChanged(nameof(ContentKinds));
            _swappingKinds = false;
            SelectedKind = keep;
            OnPropertyChanged(nameof(SelectedKind));
        }
        OnPropertyChanged(nameof(LoaderVersionText));
        if (IsSettingsTab) LoadLoaderVersionsIfNeeded();
    }

    // ---- which version of it

    /// <summary>The loader's versions for the instance's Minecraft version, newest first.</summary>
    public ObservableCollection<LoaderVersion> LoaderVersions { get; } = new();

    [ObservableProperty] private LoaderVersion? _selectedLoaderVersion;
    [ObservableProperty] private bool _isLoadingLoaderVersions;
    [ObservableProperty] private string? _loaderVersionsMessage;

    /// <summary>The newest stable version, when it's newer than the one in use.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLoaderUpdate), nameof(LoaderUpdateText))]
    private LoaderVersion? _newerLoaderVersion;

    public bool HasLoaderSettings => Instance.Loader != LoaderType.Vanilla;
    public bool HasLoaderUpdate => NewerLoaderVersion is not null;
    public string LoaderUpdateText => NewerLoaderVersion is { } v ? $"{Instance.LoaderName} {v.Version} is out." : "";
    public string LoaderSettingsTip => IsIsolated
        ? $"The modpack runs on {Instance.LoaderName} for Minecraft {Instance.GameVersion}. Updating the pack sets the version it asks for."
        : HasLoaderSettings
            ? "Pick another loader to see which of your mods can come along before anything changes. A new version installs the next time you play."
            : "Vanilla can't run mods. Pick a loader to add some. Your worlds and settings stay.";

    /// <summary>What the list was loaded for, so it's loaded again only when the instance's loader or game changes.</summary>
    private (LoaderType, string)? _loaderVersionsFor;
    private CancellationTokenSource? _loaderVersionsCts;
    private bool _showingLoaderVersion;

    /// <summary>Loads the list when the Settings tab is shown (and again if the instance moved to another version).</summary>
    private void LoadLoaderVersionsIfNeeded()
    {
        OnPropertyChanged(nameof(HasLoaderSettings));
        OnPropertyChanged(nameof(LoaderSettingsTip));
        ShowLoaderInUse();
        if (!HasLoaderSettings) return;
        var key = (Instance.Loader, Instance.GameVersion);
        if (_loaderVersionsFor == key && LoaderVersionsMessage is null)
        {
            ShowLoaderVersionInUse();
            return;
        }
        _ = LoadLoaderVersionsAsync(key);
    }

    private async Task LoadLoaderVersionsAsync((LoaderType Loader, string Game) key)
    {
        _loaderVersionsCts?.Cancel();
        var cts = _loaderVersionsCts = new CancellationTokenSource();
        IsLoadingLoaderVersions = true;
        LoaderVersionsMessage = null;
        try
        {
            var versions = await Task.Run(() => _services.Loader(key.Loader).GetVersionsAsync(key.Game, cts.Token));
            if (cts.IsCancellationRequested) return;
            _showingLoaderVersion = true;
            LoaderVersions.Clear();
            foreach (var v in versions) LoaderVersions.Add(v);
            _showingLoaderVersion = false;
            _loaderVersionsFor = key;
            if (LoaderVersions.Count == 0)
                LoaderVersionsMessage = $"{LoaderInfo.DisplayName(key.Loader)} has no versions listed for Minecraft {key.Game}.";
            ShowLoaderVersionInUse();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception)
        {
            if (!cts.IsCancellationRequested)
            {
                LoaderVersionsMessage = $"Couldn't load {LoaderInfo.DisplayName(key.Loader)} versions. Check your internet connection.";
                ShowLoaderVersionInUse();
            }
        }
        finally
        {
            if (ReferenceEquals(_loaderVersionsCts, cts)) IsLoadingLoaderVersions = false;
        }
    }

    /// <summary>Selects the version in use (added to the list if the list doesn't have it), and looks for a newer one.</summary>
    private void ShowLoaderVersionInUse()
    {
        var current = Instance.LoaderVersion;
        _showingLoaderVersion = true;
        try
        {
            var inList = LoaderVersions.FirstOrDefault(v => v.Version == current);
            if (inList is null && current is { Length: > 0 })
            {
                // Taken off the list, or one the list never had (an older install): it's still the one in use.
                inList = new LoaderVersion(current, Stable: true);
                LoaderVersions.Insert(0, inList);
            }
            SelectedLoaderVersion = inList;
        }
        finally
        {
            _showingLoaderVersion = false;
        }

        // Newer: the newest stable version, when it comes before the one in use (the list is newest first).
        var newest = LoaderVersions.FirstOrDefault(v => v.Stable);
        var at = LoaderVersions.ToList().FindIndex(v => v.Version == current);
        NewerLoaderVersion = newest is not null && newest.Version != current && at > LoaderVersions.IndexOf(newest)
            && _loaderVersionsFor is not null ? newest : null;
    }

    partial void OnSelectedLoaderVersionChanged(LoaderVersion? value)
    {
        if (_showingLoaderVersion || value is null || value.Version == Instance.LoaderVersion) return;
        ChangeLoaderVersion(value);
    }

    [RelayCommand]
    private void UpdateLoader()
    {
        if (NewerLoaderVersion is { } newer) ChangeLoaderVersion(newer);
    }

    /// <summary>
    /// Puts another loader version in use. Nothing is downloaded now: the next launch installs it, as Repair does. The
    /// version it replaces stays installed (other instances may use it), so going back costs nothing.
    /// </summary>
    private void ChangeLoaderVersion(LoaderVersion version)
    {
        var config = Instance.Model.Config;
        var old = config.LoaderVersion;
        if (!_services.VersionPicker.CanChange(Instance))
        {
            ShowLoaderVersionInUse(); // back to the version in use
            return;
        }
        config.LoaderVersion = version.Version;
        config.InstalledVersionId = null;
        try
        {
            _services.Instances.Save(Instance.Model);
        }
        catch (Exception ex)
        {
            config.LoaderVersion = old;
            _services.Toasts.Error($"Couldn't change {Instance.LoaderName}", ex.Message);
            ShowLoaderVersionInUse();
            return;
        }
        Instance.Refresh();
        _services.InstanceStore.NotifyChanged();
        OnPropertyChanged(nameof(LoaderVersionText));
        ShowLoaderVersionInUse();
        _ = FlashSavedAsync();
        var list = LoaderVersions.ToList();
        var title = $"{Instance.Name} is on {Instance.LoaderName} {version.Version}";
        if (old is null)
            _services.Toasts.Success(title, "It installs the next time you play.");
        else if (list.FindIndex(v => v.Version == version.Version) > list.FindIndex(v => v.Version == old))
            _services.Toasts.Warning(title, $"It was on {old}, a newer version. It installs the next time you play; mods made for the newer one may not load.");
        else
            _services.Toasts.Success(title, $"It was on {old}. It installs the next time you play.");
    }
}

/// <summary>A mod loader in the picker.</summary>
public sealed record LoaderChoice(LoaderType Type, string Name);

/// <summary>Mods kept from a loader the instance was on: gone back to, or deleted.</summary>
public sealed partial class KeptLoaderViewModel : ObservableObject
{
    private readonly InstanceDetailViewModel _owner;

    public KeptLoaderViewModel(InstanceDetailViewModel owner, Instance instance, KeptLoader kept)
    {
        _owner = owner;
        Kept = kept;
        IsForThisGame = kept.GameVersion == instance.Config.GameVersion;
        _detail = Describe(null);
        _ = MeasureAsync(instance);
    }

    public KeptLoader Kept { get; }
    public string Name => $"{LoaderInfo.DisplayName(Kept.Loader)} {Kept.LoaderVersion}".TrimEnd();

    /// <summary>Its mods are for the Minecraft version in use (others wait until that one is switched to again).</summary>
    public bool IsForThisGame { get; }

    [ObservableProperty] private string _detail;

    private string Describe((int Mods, long Bytes)? size) => string.Join("  ·  ", new[]
    {
        IsForThisGame ? null : "Minecraft " + Kept.GameVersion,
        size is { } s ? s.Mods == 1 ? "1 mod" : $"{s.Mods} mods" : null,
        size is { } b ? Formatting.Bytes(b.Bytes) : null,
        $"switched {Formatting.Relative(Kept.Kept).ToLowerInvariant()}",
    }.Where(p => p is not null));

    private async Task MeasureAsync(Instance instance)
    {
        try
        {
            Detail = Describe(await Task.Run(() => InstanceVersions.Measure(instance, Kept)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // being deleted, or not readable: the date says enough
        }
    }

    [RelayCommand]
    private Task RestoreAsync() => _owner.SwitchLoaderAsync(Kept.Loader, Kept);

    [RelayCommand]
    private Task DeleteAsync() => _owner.DeleteKeptAsync(this);
}
