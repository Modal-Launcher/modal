using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Services;

namespace Modal.ViewModels.Pages;

/// <summary>The version picker beside Play: the instance's versions, switched between, downloaded or migrated to.</summary>
public sealed partial class InstanceDetailViewModel
{
    /// <summary>The version in use, as the picker's button says it.</summary>
    public string CurrentVersionLabel => InstanceVersionService.LabelOf(Instance.Model.Config);

    private List<VersionChoiceViewModel> _versionChoices = new();

    /// <summary>The versions the filter leaves (all while it's empty).</summary>
    public ObservableCollection<VersionChoiceViewModel> ShownVersions { get; } = new();

    [ObservableProperty] private bool _isLoadingVersions;
    [ObservableProperty] private string? _versionsError;

    [ObservableProperty] private string _versionFilter = "";

    /// <summary>The picker's line under its title.</summary>
    public string VersionsHint => IsIsolated
        ? "Each Minecraft version keeps its own files. A gray one gets the pack's newest version for it, beside the one you have."
        : "Each version keeps its own files. A gray one can be moved to: your projects come along where they can.";

    /// <summary>A choice was made: the picker closes.</summary>
    public event Action? VersionPicked;

    partial void OnVersionFilterChanged(string value) => FilterVersions();

    [RelayCommand]
    private async Task LoadVersionsAsync()
    {
        VersionFilter = "";
        IsLoadingVersions = _versionChoices.Count == 0;
        VersionsError = null;
        try
        {
            var choices = await _services.VersionPicker.ChoicesAsync(Instance);
            _versionChoices = choices.Select(c => new VersionChoiceViewModel(this, c)).ToList();
            FilterVersions();
        }
        catch (Exception ex)
        {
            VersionsError = ex is HttpRequestException or Core.Mods.ModPlatformException
                ? "Couldn't get the list of versions. Check your internet connection."
                : ex.Message;
        }
        finally
        {
            IsLoadingVersions = false;
        }
    }

    private void FilterVersions()
    {
        var words = VersionFilter.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        ShownVersions.Clear();
        foreach (var c in _versionChoices.Where(c => words.All(w => StartsAWord(c.Label, w) || StartsAWord(c.Detail, w))))
            ShownVersions.Add(c);
    }

    /// <summary>
    /// Whether a word of <paramref name="text"/> starts with <paramref name="query"/> ("1.21" finds "1.21.4", "fab" finds
    /// "Fabric"), so a letter in the middle of a pack's name doesn't keep every row.
    /// </summary>
    private static bool StartsAWord(string text, string query) =>
        text.Split(new[] { ' ', '-', '·', '(', ')' }, StringSplitOptions.RemoveEmptyEntries)
            .Any(word => word.StartsWith(query, StringComparison.OrdinalIgnoreCase));

    internal async Task PickVersionAsync(VersionChoiceViewModel choice)
    {
        VersionPicked?.Invoke();
        if (choice.IsActive || !choice.IsInstalled || !await LetGoOfFilesAsync()) return;
        await _services.VersionPicker.SwitchAsync(Instance, choice.Choice);
        await VersionChangedAsync(); // (also when it failed: the page shows the files as they are)
    }

    internal async Task GetVersionAsync(VersionChoiceViewModel choice)
    {
        VersionPicked?.Invoke();
        if (!await LetGoOfFilesAsync()) return;
        if (choice.Choice.PackVersion is not null) await _services.VersionPicker.DownloadAsync(Instance, choice.Choice);
        else await _services.VersionPicker.MigrateAsync(Instance, choice.Choice);
        await VersionChangedAsync();
    }

    /// <summary>Another version is in use: everything on the page is that version's.</summary>
    private async Task VersionChangedAsync()
    {
        OnPropertyChanged(nameof(CurrentVersionLabel));
        _versionChoices.Clear();
        _files = null;
        OnPropertyChanged(nameof(Files));
        LoadSettings();
        FollowLoader();
        await LoadContentAsync();
    }
}

/// <summary>A version in the picker.</summary>
public sealed partial class VersionChoiceViewModel(InstanceDetailViewModel owner, VersionChoice choice) : ObservableObject
{
    public VersionChoice Choice { get; } = choice;
    public string Label => Choice.Label;
    public string Detail => Choice.Detail;
    public bool IsInstalled => Choice.IsInstalled;
    public bool IsActive => Choice.IsActive;

    /// <summary>A modpack's version not downloaded yet: the download button.</summary>
    public bool CanDownload => !IsInstalled && Choice.PackVersion is not null;

    /// <summary>A Minecraft version not set up yet: the migrate button.</summary>
    public bool CanMigrate => !IsInstalled && Choice.GameVersion is not null;

    public string MigrateTip => $"Move to {Label}: a version of this instance with every project that's available for it";

    [RelayCommand]
    private Task PickAsync() => owner.PickVersionAsync(this);

    [RelayCommand]
    private Task GetAsync() => owner.GetVersionAsync(this);
}
