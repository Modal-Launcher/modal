using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Core.Worlds;
using Modal.UI.Icons;

namespace Modal.ViewModels.Pages;

/// <summary>
/// A category on the Screenshots page: a block of the board above the days, with its screenshots in the player's order.
/// Blocks stand on lines, side by side when they were put there, each some of the page's columns wide.
/// </summary>
public sealed partial class ScreenshotCategoryViewModel(ScreenshotsViewModel owner, ScreenshotCategory category) : ObservableObject
{
    /// <summary>Rows of screenshots a category shows until it's asked for more, so a big one doesn't push the days away.</summary>
    internal const int FirstRows = 3;
    private const int MoreRows = 6;

    private int _rows = FirstRows;
    private List<ScreenshotItemViewModel> _all = new();

    public ScreenshotCategory Category { get; } = category;

    /// <summary>What its header is known by when it glides to a new place.</summary>
    public object HeaderKey { get; } = new();

    /// <summary>The ones showing (see <see cref="FirstRows"/>).</summary>
    public ObservableCollection<ScreenshotItemViewModel> Items { get; } = new();

    [ObservableProperty] private string _name = category.Name;
    [ObservableProperty] private bool _isOpen = category.IsOpen;

    /// <summary>How many it holds (that match the filters), showing or not.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountText), nameof(ShowEmptyHint))]
    private int _count;

    /// <summary>What an empty one says: how to fill it, or that the filters leave nothing of it.</summary>
    public string HintText => Category.Shots.Count == 0 ? "Drag screenshots here" : "No matches in here";

    public string CountText => Count.ToString("N0", CultureInfo.CurrentCulture);

    // ------------------------------------------------------------------ where it stands

    /// <summary>The board's line it's on, the page column it starts at, and how many it takes.</summary>
    [ObservableProperty] private int _line;
    [ObservableProperty] private int _column;
    [ObservableProperty] private int _columns = 1;

    /// <summary>Another stands beside it on the line.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LineAboveMargin), nameof(SharesLine))]
    private bool _hasLeft;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LineAboveMargin), nameof(SharesLine))]
    private bool _hasRight;

    /// <summary>A line is above it (not above the board's first).</summary>
    [ObservableProperty] private bool _hasAbove;

    public bool SharesLine => HasLeft || HasRight;

    /// <summary>The rule above it reaches halfway to the ones beside it, so the line's rules meet.</summary>
    public Avalonia.Thickness LineAboveMargin => new(HasLeft ? -8 : 0, 0, HasRight ? -8 : 0, 0);

    /// <summary>Shown at all: while filtering, one with nothing that matches steps aside.</summary>
    [ObservableProperty] private bool _isShown = true;

    // ------------------------------------------------------------------ what's being dragged

    /// <summary>What's being dragged would land in it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyHint))]
    private bool _isDropTarget;

    /// <summary>Being carried somewhere else.</summary>
    [ObservableProperty] private bool _isLifted;

    /// <summary>An empty category says how to fill it, in its first cell.</summary>
    public bool ShowEmptyHint => Count == 0 && !IsDropTarget;

    // ------------------------------------------------------------------ how much of it shows

    internal int Limit => _rows * Columns;

    public bool HasMore => _all.Count > Limit;
    public bool HasFewer => _rows > FirstRows && _all.Count > FirstRows * Columns;
    public bool HasRowsButton => HasMore || HasFewer;
    public string RowsText => HasMore ? $"Show {Math.Min(_all.Count - Limit, MoreRows * Columns):N0} more" : "Show fewer";

    public LucideIconKind RowsIcon => HasMore ? LucideIconKind.ChevronDown : LucideIconKind.ChevronUp;

    [RelayCommand]
    private void ShowRows() => owner.Move(() =>
    {
        _rows = HasMore ? _rows + MoreRows : FirstRows;
        ShowItems();
    });

    /// <summary>Its screenshots, in order (or their places, while the folders are read).</summary>
    internal void SetItems(List<ScreenshotItemViewModel> all)
    {
        _all = all;
        Count = all.Count;
        OnPropertyChanged(nameof(HintText));
        ShowItems();
    }

    internal void ShowItems()
    {
        Items.Sync(_all.Take(Limit).ToList());
        OnPropertyChanged(nameof(HasMore));
        OnPropertyChanged(nameof(HasFewer));
        OnPropertyChanged(nameof(HasRowsButton));
        OnPropertyChanged(nameof(RowsText));
        OnPropertyChanged(nameof(RowsIcon));
    }

    /// <summary>All its screenshots, for the viewer.</summary>
    internal IReadOnlyList<ScreenshotItemViewModel> Everything => _all;

    /// <summary>
    /// What something put at cell <paramref name="cell"/> of the ones showing goes before, not counting
    /// <paramref name="moving"/> (null: it goes last).
    /// </summary>
    internal string? KeyAt(int cell, ICollection<ScreenshotItemViewModel> moving)
    {
        var showing = Items.Where(i => !moving.Contains(i)).ToList();
        if (cell < showing.Count) return showing[Math.Max(0, cell)].Key;
        return _all.Skip(Items.Count).FirstOrDefault(i => !moving.Contains(i))?.Key;
    }

    // ------------------------------------------------------------------ its header and menu

    [RelayCommand]
    private void Toggle() => SetOpen(!IsOpen);

    public void SetOpen(bool open)
    {
        IsOpen = open;
        owner.Categories.SetOpen(Category, open);
    }

    [RelayCommand]
    private Task RenameAsync() => owner.RenameAsync(this);

    [RelayCommand]
    private void Delete() => owner.Move(() => owner.Categories.Delete(Category));

    [RelayCommand]
    private void MoveUp() => owner.Move(() => owner.Categories.Move(Category, -1));

    [RelayCommand]
    private void MoveDown() => owner.Move(() => owner.Categories.Move(Category, +1));

    /// <summary>The category it would stand beside (to its right): the one before it on the page, when that isn't on its line already.</summary>
    internal ScreenshotCategoryViewModel? Neighbor => owner.Before(this) is { } before && before.Line != Line && owner.Columns > 1 ? before : null;

    public bool CanStandBeside => Neighbor is not null;
    public string BesideText => $"Put beside {Neighbor?.Name}";

    [RelayCommand]
    private void StandBeside()
    {
        if (Neighbor is { } neighbor) owner.Move(() => owner.Categories.PlaceBeside(Category, neighbor.Category, after: true));
    }

    public bool CanWiden => owner.Beside(this).Any(b => b.Columns > 1);
    public bool CanNarrow => SharesLine && Columns > 1;

    [RelayCommand]
    private void Widen() => owner.Widen(this, +1);

    [RelayCommand]
    private void Narrow() => owner.Widen(this, -1);

    /// <summary>Its menu is opening: what it can do depends on where it stands.</summary>
    internal void RefreshMenu()
    {
        OnPropertyChanged(nameof(CanStandBeside));
        OnPropertyChanged(nameof(BesideText));
        OnPropertyChanged(nameof(CanWiden));
        OnPropertyChanged(nameof(CanNarrow));
    }
}
