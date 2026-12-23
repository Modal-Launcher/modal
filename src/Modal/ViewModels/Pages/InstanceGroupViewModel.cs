using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Core.Settings;

namespace Modal.ViewModels.Pages;

/// <summary>
/// One part of the Instances page: a category (a header that opens and closes, its instances hanging from it on a
/// thread line), or, with no <see cref="Category"/>, the instances filed in none, shown after the categories.
/// </summary>
public sealed partial class InstanceGroupViewModel : ObservableObject
{
    private readonly LibraryViewModel _owner;

    public InstanceGroupViewModel(LibraryViewModel owner, InstanceCategory? category)
    {
        _owner = owner;
        Category = category;
        _name = category?.Name ?? "";
        Items.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(Count));
            OnPropertyChanged(nameof(IsShownInCards));
            OnPropertyChanged(nameof(ShowEmptyHint));
        };
    }

    public InstanceCategory? Category { get; }

    public bool IsCategory => Category is not null;

    /// <summary>Its instances, in the page's order (most recently played first).</summary>
    public ObservableCollection<InstanceViewModel> Items { get; } = new();

    public int Count => Items.Count;

    [ObservableProperty]
    private string _name;

    /// <summary>Shown open: the player opened it, or a search is showing what's in it.</summary>
    [ObservableProperty]
    private bool _isOpen;

    /// <summary>Shown at all: while searching, a category with nothing that matches steps aside.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsShownInCards))]
    private bool _isShown = true;

    /// <summary>In Cards, a run with nothing in it takes no room (in Lines it stays: something can be put there).</summary>
    public bool IsShownInCards => IsShown && (IsCategory || Count > 0);

    /// <summary>Being dragged somewhere else on the page (its header is: it folds while it's carried).</summary>
    [ObservableProperty]
    private bool _isLifted;

    /// <summary>A separator follows it (not after the page's last part).</summary>
    [ObservableProperty]
    private bool _hasLineBelow;

    /// <summary>An instance being dragged would land here.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyHint))]
    private bool _isDropTarget;

    /// <summary>An empty category says how to fill it (not while something's being dragged in: the gap shows then).</summary>
    public bool ShowEmptyHint => IsCategory && Count == 0 && !IsDropTarget;

    [RelayCommand]
    private void Toggle()
    {
        if (Category is null) return;
        SetOpen(!IsOpen);
    }

    /// <summary>Opens or closes it, and remembers that (a search only opens it for as long as it lasts).</summary>
    public void SetOpen(bool open)
    {
        if (Category is null) return;
        IsOpen = open;
        _owner.RememberOpen(this, open);
    }

    /// <summary>A new name, asked for in a popup.</summary>
    [RelayCommand]
    private Task RenameAsync() => _owner.RenameGroupAsync(this);

    [RelayCommand]
    private void Delete() => _owner.DeleteGroup(this);

    [RelayCommand]
    private void MoveUp() => _owner.ReorderGroup(this, -1);

    [RelayCommand]
    private void MoveDown() => _owner.ReorderGroup(this, +1);
}
