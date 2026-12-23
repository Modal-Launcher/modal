using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Controls.Scenes;
using Modal.Core.Mods;
using Modal.Services;

namespace Modal.ViewModels.Dialogs;

/// <summary>Where a modpack goes: into an instance made from it before, or (null) into a new one.</summary>
public sealed record PackPlace(InstanceViewModel? Instance);

/// <summary>
/// Installing a version of a modpack there's an instance of already, on another version: into that instance, or a new
/// one? Each instance says what would happen to it. Null when cancelled.
/// </summary>
public sealed partial class PackPlaceViewModel : DialogViewModel
{
    private PackPlaceViewModel(string pack, string? icon, ProjectVersion version, IReadOnlyList<ProjectVersion> versions, IReadOnlyList<InstanceViewModel> instances)
    {
        Pack = BlockArt.FromUrl(icon, BlockArt.For(pack));
        Title = $"You already have {pack}";
        var name = InstanceVersionService.VersionText(version);
        if (version.GameVersions.Count > 0) name += $" for Minecraft {version.GameVersions[0]}";
        Message = instances.Count == 1
            ? $"You picked version {name}. Install it into the instance you have, or make a new one?"
            : $"You picked version {name}. Install it into one of the instances you have, or make a new one?";
        Rows = instances.Select(i => new PackPlaceRow(this, i, version, versions)).Append(new PackPlaceRow(this, null, version, versions)).ToList();
        _selected = Rows.First(r => r.IsAvailable);
        _selected.IsSelected = true;
        _shown = Rows.Take(Rows.Count - 1).Take(PlaceScene.Most - 1).Append(Rows[^1]).ToList();
        ShowPlaces();
    }

    public static Task<PackPlace?> ShowAsync(AppServices services, string pack, string? icon, ProjectVersion version,
        IReadOnlyList<ProjectVersion> versions, IReadOnlyList<InstanceViewModel> instances) =>
        services.Dialogs.ShowAsync<PackPlace>(new PackPlaceViewModel(pack, icon, version, versions, instances));

    public string Title { get; }
    public string Message { get; }

    /// <summary>The instances, then "A new instance".</summary>
    public IReadOnlyList<PackPlaceRow> Rows { get; }

    [ObservableProperty] private PackPlaceRow _selected;

    // ---- the picture: the pack over the place that's picked

    private readonly List<PackPlaceRow> _shown;

    public BlockArt Pack { get; }

    /// <summary>The rows as blocks (null for a new instance). With more instances than fit, one picked further down takes the last one's place.</summary>
    [ObservableProperty] private IReadOnlyList<BlockArt?> _places = Array.Empty<BlockArt?>();
    [ObservableProperty] private int _place;

    private void ShowPlaces()
    {
        if (!_shown.Contains(Selected)) _shown[^2] = Selected;
        else if (Places.Count > 0)
        {
            Place = _shown.IndexOf(Selected);
            return;
        }
        Places = _shown.Select(r => r.Instance is { } instance ? BlockArt.For(instance) : null).ToList();
        Place = _shown.IndexOf(Selected);
    }

    partial void OnSelectedChanged(PackPlaceRow? oldValue, PackPlaceRow newValue)
    {
        if (oldValue is not null) oldValue.IsSelected = false;
        newValue.IsSelected = true;
        ShowPlaces();
    }

    internal void Select(PackPlaceRow row) => Selected = row;

    [RelayCommand]
    private void Install() => Finish(new PackPlace(Selected.Instance), PlaceScene.Stays);

    [RelayCommand]
    private void Cancel() => Close();
}

/// <summary>An instance the pack can go into, or a new one.</summary>
public sealed partial class PackPlaceRow(PackPlaceViewModel owner, InstanceViewModel? instance, ProjectVersion version,
    IReadOnlyList<ProjectVersion> versions) : ObservableObject
{
    public InstanceViewModel? Instance { get; } = instance;
    public bool IsNew => Instance is null;

    public string Name => Instance?.Name ?? "A new instance";

    /// <summary>Not while its game runs or something else changes its files.</summary>
    public bool IsAvailable { get; } = instance is null or { IsRunning: false, IsIdle: true };

    /// <summary>What picking it does.</summary>
    public string Detail { get; } = instance switch
    {
        null => "It gets its own mods, worlds and settings. What you have stays as it is.",
        { IsRunning: true } => "Its game is running. Close it to install this version here.",
        { IsIdle: false } => "It's busy. Try again once it's done.",
        _ => What(instance.Model.Config, version, versions),
    };

    [ObservableProperty] private bool _isSelected;

    [RelayCommand]
    private void Select() => owner.Select(this);

    /// <summary>What <see cref="ModpackService.UpdateAsync"/> does with this version there, in words.</summary>
    private static string What(Core.Instances.InstanceConfig config, ProjectVersion version, IReadOnlyList<ProjectVersion> versions)
    {
        var to = InstanceVersionService.VersionText(version);
        var installed = versions.FirstOrDefault(v => v.Id == config.ModpackVersionId) is { } known ? InstanceVersionService.VersionText(known) : config.VersionLabel;
        var on = installed is { Length: > 0 } label ? $"On {label} for Minecraft {config.GameVersion}" : $"On Minecraft {config.GameVersion}";
        if (InstanceVersionService.FitsInPlace(config, version))
            return $"{on}. It changes to {to}. Worlds and the mods you added stay.";
        var other = InstanceVersionService.OtherFor(config, version);
        if (other is null)
            return $"{on}. It gets Minecraft {version.GameVersions[0]} as well, with separate mods and worlds. You switch between them beside Play.";
        return other.ModpackVersionId == version.Id
            ? $"{on}. It has {to} already, and switches to it."
            : $"{on}. It switches to its Minecraft {other.GameVersion}, which changes to {to}.";
    }
}
