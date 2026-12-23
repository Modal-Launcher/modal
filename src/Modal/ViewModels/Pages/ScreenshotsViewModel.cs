using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Controls.Scenes;
using Modal.Core.Worlds;
using Modal.Services;
using Modal.ViewModels.Dialogs;

namespace Modal.ViewModels.Pages;

/// <summary>
/// Every screenshot from every instance: the player's categories first, on a board they arrange themselves
/// (<see cref="Board"/>), then the ones in none, newest first under their days, a page at a time while scrolling. A
/// picture opens in the full-window viewer; its menu moves it, copies it, makes it a banner or deletes it.
/// <para>
/// Its loading state is the page itself: the same blocks, days and cells, with placeholders in them
/// (<see cref="ShowSkeleton"/>). Before the folders have been read for the first time, they're laid out as they were
/// the last time (<see cref="ScreenshotsSeen"/>), so nothing moves when the pictures come.
/// </para>
/// </summary>
public sealed partial class ScreenshotsViewModel : PageViewModel
{
    private const int PageSize = 36;

    private List<Screenshot> _all = new();
    private readonly Dictionary<string, ScreenshotItemViewModel> _items = new();
    private List<ScreenshotItemViewModel> _days = new(); // in no category, matching the filters
    private int _shown = PageSize;
    private bool _read;
    private int _loadId;

    public ScreenshotsViewModel(AppServices services)
    {
        Services = services;
        Filters = new ScreenshotFilters(this);
        Categories.Changed += () => { if (_read) Apply(); };
    }

    internal AppServices Services { get; }
    internal ScreenshotCategories Categories => Services.ScreenshotCategories;

    /// <summary>The categories, in the board's order.</summary>
    public ObservableCollection<ScreenshotCategoryViewModel> Board { get; } = new();

    /// <summary>The days, with the ones in no category.</summary>
    public ObservableCollection<ScreenshotGroupViewModel> Groups { get; } = new();

    public ScreenshotFilters Filters { get; }

    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _isEmpty;
    [ObservableProperty] private bool _hasNoMatches;
    [ObservableProperty] private bool _hasMore;
    [ObservableProperty] private bool _hasBoard;
    [ObservableProperty] private bool _hasLineBetween;
    [ObservableProperty] private string _summary = "";

    /// <summary>How many columns of screenshots fit across the page now (the view says).</summary>
    [ObservableProperty] private int _columns = 3;

    protected override bool IsContentPending => IsLoading;

    /// <summary>Placeholders are standing where the pictures will.</summary>
    public bool ShowSkeleton => IsWarmingUp || !_read;

    /// <summary>"No screenshots yet" only once loading (and its skeleton) is over, never alongside it.</summary>
    public bool ShowEmpty => IsEmpty && !ShowSkeleton;
    public bool ShowNoMatches => HasNoMatches && !ShowSkeleton;

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(IsLoading)) UpdateWarmUp();
        if (e.PropertyName is nameof(IsWarmingUp) or nameof(IsEmpty) or nameof(HasNoMatches)) Showing();
    }

    private void Showing()
    {
        OnPropertyChanged(nameof(ShowSkeleton));
        OnPropertyChanged(nameof(ShowEmpty));
        OnPropertyChanged(nameof(ShowNoMatches));
    }

    /// <summary>The view's way of making a change: what's on screen glides to where it puts it (null: it just happens).</summary>
    internal Action<Action>? Glider { get; set; }

    internal void Move(Action change)
    {
        if (Glider is null || ShowSkeleton) change();
        else Glider(change);
    }

    // ------------------------------------------------------------------ reading the folders

    public override void OnNavigatedTo()
    {
        if (!_read) ShowPlaces();
        _ = LoadAsync();
    }

    public override void OnNavigatedFrom()
    {
        ClearSelection();
        if (_read) Remember();
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    private async Task LoadAsync()
    {
        var id = ++_loadId;
        IsLoading = true;
        try
        {
            var instances = Services.InstanceStore.All.Select(i => i.Model).ToList();
            var all = await Task.Run(() => ScreenshotLibrary.List(instances).ToList());
            if (id != _loadId) return;
            Show(all);
            Remember();
        }
        catch (Exception)
        {
            if (id == _loadId) Show(_all);
            Services.Toasts.Error("Couldn't read the screenshots folders");
        }
        finally
        {
            if (id == _loadId) IsLoading = false;
        }
    }

    private void Show(List<Screenshot> all)
    {
        _all = all;
        // One that's still there keeps its view model: its picture and its place on screen stay
        var there = all.ToDictionary(s => s.Key);
        foreach (var gone in _items.Where(i => !there.TryGetValue(i.Key, out var s) || s != i.Value.Shot).Select(i => i.Key).ToList()) _items.Remove(gone);
        foreach (var shot in all) if (!_items.ContainsKey(shot.Key)) _items[shot.Key] = new ScreenshotItemViewModel(this, shot);
        var first = !_read;
        _read = true;
        if (first) Apply();
        else Move(Apply);
        Showing();
    }

    /// <summary>The page as it was when it was last read, with a place for each screenshot, until it's been read again.</summary>
    private void ShowPlaces()
    {
        ScreenshotItemViewModel Place() => new(this, null);
        var seen = Categories.Seen;
        Board.Sync(Categories.All.Select(BlockOf).ToList());
        foreach (var block in Board)
            block.SetItems(Enumerable.Range(0, seen?.Categories.GetValueOrDefault(block.Category.Id, -1) is >= 0 and var had ? had : block.Category.Shots.Count).Select(_ => Place()).ToList());
        Arrange();

        // (Never read before: a day of them, as good a guess as any)
        var days = seen?.Days ?? [new ScreenshotsSeen.Day { Date = DateTime.Today, Count = 6 }];
        Groups.Clear();
        foreach (var day in days)
        {
            var group = new ScreenshotGroupViewModel(day.Date) { Title = DayTitle(day.Date) };
            for (var i = 0; i < Math.Min(day.Count, PageSize); i++) group.Items.Add(Place());
            Groups.Add(group);
        }
        if (seen is not null)
        {
            Filters.Preview(Services.InstanceStore.All.Where(i => seen.Instances.ContainsKey(i.Id)).Select(i => (i.Id, i.Name, seen.Instances[i.Id])).ToList());
            Summary = SummaryOf(seen.Instances.Values.Sum(), seen.Size);
        }
        HasBoard = Board.Count > 0;
        HasLineBetween = HasBoard && Groups.Count > 0;
    }

    private void Remember()
    {
        var days = _all.Where(s => Categories.Of(s.Key) is null).Take(PageSize).GroupBy(s => s.Taken.Date);
        Categories.Remember(new ScreenshotsSeen
        {
            Days = days.Select(d => new ScreenshotsSeen.Day { Date = d.Key, Count = d.Count() }).ToList(),
            Instances = _all.GroupBy(s => s.Instance.Id).ToDictionary(g => g.Key, g => g.Count()),
            Categories = Categories.All.ToDictionary(c => c.Id, c => c.Shots.Count(_items.ContainsKey)),
            Size = _all.Sum(s => s.Size),
        });
    }

    // ------------------------------------------------------------------ what shows, and where

    private ScreenshotCategoryViewModel BlockOf(ScreenshotCategory category) =>
        Board.FirstOrDefault(b => ReferenceEquals(b.Category, category)) ?? new ScreenshotCategoryViewModel(this, category);

    /// <summary>Puts the page together again: the filters, the board and the days. What hasn't changed isn't touched.</summary>
    internal void Apply()
    {
        var matches = Filters.Apply(_all, Categories, Services.InstanceStore.All.Select(i => (i.Id, i.Name)), DateTime.Today);
        var matching = matches.Select(s => s.Key).ToHashSet();

        Board.Sync(Categories.All.Select(BlockOf).ToList());
        foreach (var block in Board)
        {
            block.Name = block.Category.Name;
            block.IsOpen = block.Category.IsOpen;
            block.SetItems(block.Category.Shots.Where(matching.Contains).Select(k => _items[k]).ToList());
            block.IsShown = !Filters.HasActive || block.Count > 0 || Filters.IsPicked(block.Category);
        }
        Arrange();

        _days = matches.Where(s => Categories.Of(s.Key) is null).Select(s => _items[s.Key]).ToList();
        ShowDays();

        IsEmpty = _all.Count == 0 && Board.Count == 0;
        HasBoard = Board.Any(b => b.IsShown);
        HasLineBetween = HasBoard && Groups.Count > 0;
        HasNoMatches = Filters.HasActive && !HasBoard && Groups.Count == 0;
        Summary = SummaryOf(matches.Count, matches.Sum(s => s.Size));
        var showing = Showable().ToHashSet();
        if (Selected.Any(i => !showing.Contains(i))) SetSelected(Selected.Where(showing.Contains).ToList());
    }

    private static string SummaryOf(int count, long size) =>
        count == 0 ? "" : $"{count:N0} screenshot{(count == 1 ? "" : "s")} · {Formatting.Bytes(size)}";

    private void ShowDays()
    {
        var shown = _days.Take(_shown).GroupBy(i => i.Shot.Taken.Date).ToList();
        var known = Groups.ToDictionary(g => g.Day);
        Groups.Sync(shown.Select(d => known.GetValueOrDefault(d.Key) ?? new ScreenshotGroupViewModel(d.Key)).ToList());
        foreach (var (group, items) in Groups.Zip(shown))
        {
            group.Title = DayTitle(group.Day);
            group.Items.Sync(items.ToList());
        }
        HasMore = _days.Count > _shown;
    }

    /// <summary>The next page of days.</summary>
    [RelayCommand]
    public void LoadMore()
    {
        if (!HasMore || ShowSkeleton) return;
        _shown += PageSize;
        ShowDays();
    }

    private static string DayTitle(DateTime day)
    {
        var today = DateTime.Today;
        if (day == today) return "Today";
        if (day == today.AddDays(-1)) return "Yesterday";
        return day.Year == today.Year
            ? Formatting.Date(day, d => d.DayMonth, "dddd, d MMMM")
            : Formatting.Date(day, d => d.Long, "d MMMM yyyy");
    }

    // ------------------------------------------------------------------ the board

    /// <summary>
    /// Stands the categories on their lines: a row that has more of them than the window has columns takes more than one
    /// line, and one alone on a line has all of it.
    /// </summary>
    private void Arrange()
    {
        var line = 0;
        foreach (var row in Categories.Rows)
        {
            var shown = row.Select(BlockOf).Where(b => b.IsShown).ToList();
            foreach (var beside in ScreenshotCategories.Break(shown, Columns))
                Stand(beside, ScreenshotCategories.Allocate(Columns, beside.Select(b => b.Category.Share).ToList()), line++);
        }
    }

    private static void Stand(IReadOnlyList<ScreenshotCategoryViewModel> beside, IReadOnlyList<int> spans, int line)
    {
        var column = 0;
        for (var i = 0; i < beside.Count; i++)
        {
            var block = beside[i];
            block.Line = line;
            block.Column = column;
            block.Columns = spans[i];
            block.HasLeft = i > 0;
            block.HasRight = i < beside.Count - 1;
            block.HasAbove = line > 0;
            block.ShowItems();
            column += spans[i];
        }
    }

    partial void OnColumnsChanged(int value) => Arrange();

    private List<ScreenshotCategoryViewModel> LineOf(ScreenshotCategoryViewModel block) =>
        Board.Where(b => b.IsShown && b.Line == block.Line).OrderBy(b => b.Column).ToList();

    /// <summary>The ones right next to it on its line, the one to its right first.</summary>
    internal IEnumerable<ScreenshotCategoryViewModel> Beside(ScreenshotCategoryViewModel block)
    {
        var line = LineOf(block);
        var at = line.IndexOf(block);
        if (at + 1 < line.Count) yield return line[at + 1];
        if (at > 0) yield return line[at - 1];
    }

    /// <summary>The one before it on the page.</summary>
    internal ScreenshotCategoryViewModel? Before(ScreenshotCategoryViewModel block)
    {
        var shown = Board.Where(b => b.IsShown).ToList();
        var at = shown.IndexOf(block);
        return at > 0 ? shown[at - 1] : null;
    }

    /// <summary>A column more (or less), from (or for) the one next to it.</summary>
    internal void Widen(ScreenshotCategoryViewModel block, int by)
    {
        var other = by > 0 ? Beside(block).FirstOrDefault(b => b.Columns > 1) : Beside(block).FirstOrDefault();
        if (other is null || block.Columns + by < 1) return;
        var shares = LineOf(block).Select(b => (b.Category, b.Columns + (b == block ? by : b == other ? -by : 0))).ToList();
        Move(() => Categories.SetShares(shares));
    }

    /// <summary>While the line between two is dragged: the left one gets this many of their columns.</summary>
    internal void Split(ScreenshotCategoryViewModel left, ScreenshotCategoryViewModel right, int leftColumns)
    {
        var line = LineOf(left);
        leftColumns = Math.Clamp(leftColumns, 1, left.Columns + right.Columns - 1);
        if (leftColumns == left.Columns) return;
        var spans = line.Select(b => b == left ? leftColumns : b == right ? left.Columns + right.Columns - leftColumns : b.Columns).ToList();
        Move(() => Stand(line, spans, left.Line));
    }

    /// <summary>The line between two was let go: it stays there.</summary>
    internal void KeepSplit(ScreenshotCategoryViewModel block) =>
        Categories.SetShares(LineOf(block).Select(b => (b.Category, b.Columns)).ToList());

    /// <summary>A category made without anything in it is on the board: the view brings it into sight.</summary>
    internal event Action<ScreenshotCategoryViewModel>? Made;

    [RelayCommand]
    private Task NewCategoryAsync() => MakeCategoryAsync([]);

    /// <summary>A new category, named in a pop-up first, with <paramref name="items"/> in it.</summary>
    internal async Task MakeCategoryAsync(IReadOnlyList<ScreenshotItemViewModel> items)
    {
        if (await CategoryNameViewModel.AskNewAsync(Services, CategoryKind.Screenshots) is not { } name) return;
        ScreenshotCategory? made = null;
        Move(() => made = Categories.Create(name, items.Select(i => i.Key).ToList()));
        ClearSelection();
        if (items.Count > 0) Say(items.Count, made!.Name);
        else if (Board.FirstOrDefault(b => b.Category == made) is { } block) Made?.Invoke(block);
    }

    internal async Task RenameAsync(ScreenshotCategoryViewModel block)
    {
        if (await CategoryNameViewModel.AskRenameAsync(Services, block.Category.Name, CategoryKind.Screenshots) is { } name)
            Categories.Rename(block.Category, name);
    }

    // ------------------------------------------------------------------ putting screenshots somewhere

    /// <summary>
    /// Puts screenshots in a category, at cell <paramref name="cell"/> of what it shows, not counting them (null: first).
    /// With no category they go back under their days.
    /// </summary>
    internal void Place(IReadOnlyList<ScreenshotItemViewModel> items, ScreenshotCategoryViewModel? into, int? cell)
    {
        var before = into?.KeyAt(cell ?? 0, items.ToList());
        if (into is not null && cell is null) before = into.Category.Shots.FirstOrDefault(s => items.All(i => i.Key != s));
        Categories.Place(items.Select(i => i.Key).ToList(), into?.Category, before);
        ClearSelection();
    }

    /// <summary>What a menu or a drop on the shelf does: into a category that may be out of sight, so it's said.</summary>
    internal void Send(IReadOnlyList<ScreenshotItemViewModel> items, ScreenshotCategory? to)
    {
        var block = to is null ? null : Board.FirstOrDefault(b => b.Category == to);
        var from = to is null ? items.Select(i => Categories.Of(i.Key)).FirstOrDefault(c => c is not null) : null;
        Move(() => Place(items, block, null));
        if (to is not null) Say(items.Count, to.Name);
        else if (from is not null) Services.Toasts.Success(items.Count == 1 ? $"Taken out of {from.Name}" : $"Took {items.Count:N0} screenshots out");
    }

    private void Say(int count, string category) =>
        Services.Toasts.Success(count == 1 ? $"Moved to {category}" : $"Moved {count:N0} screenshots to {category}");

    /// <summary>The ones that go when this one does: every one picked, when it's one of them.</summary>
    internal IReadOnlyList<ScreenshotItemViewModel> With(ScreenshotItemViewModel item) =>
        item.IsSelected ? Showable().Where(i => i.IsSelected).ToList() : [item];

    internal ScreenshotMoves MovesFor(ScreenshotItemViewModel item) => MovesFor(With(item));

    /// <summary>Every category, and out of them when one is in one. The one they're all in is marked.</summary>
    internal ScreenshotMoves MovesFor(IReadOnlyList<ScreenshotItemViewModel> items)
    {
        var inside = items.Select(i => Categories.Of(i.Key)).Distinct().ToList();
        var choices = Categories.All
            .Select(c => new CategoryChoice(c.Name, inside.Count == 1 && inside[0] == c, new RelayCommand(() => Send(items, c))))
            .ToList();
        if (inside.Any(c => c is not null)) choices.Add(new CategoryChoice("No category", false, new RelayCommand(() => Send(items, null)), IsNone: true));
        return new ScreenshotMoves(items.Count == 1 ? "Move to" : $"Move {items.Count:N0} to", choices, new AsyncRelayCommand(() => MakeCategoryAsync(items)));
    }

    /// <summary>Where one in a category would stand among the days, as far as they show: its day, and the cell in it.</summary>
    internal (ScreenshotGroupViewModel Group, int Cell)? DayPlace(ScreenshotItemViewModel item)
    {
        if (Groups.FirstOrDefault(g => g.Day == item.Shot.Taken.Date) is not { } group) return null;
        return (group, group.Items.Count(i => i.Shot.Taken > item.Shot.Taken));
    }

    internal static string DayOf(ScreenshotItemViewModel item) => DayTitle(item.Shot.Taken.Date);

    // ------------------------------------------------------------------ picking several

    private ScreenshotItemViewModel? _anchor;

    internal IReadOnlyList<ScreenshotItemViewModel> Selected { get; private set; } = [];

    public bool HasSelection => Selected.Count > 0;
    public string SelectionText => Selected.Count == 1 ? "1 selected" : $"{Selected.Count:N0} selected";

    /// <summary>Where the picked ones can go, for the bar's menu.</summary>
    public ScreenshotMoves SelectionMoves => MovesFor(Showable().Where(i => i.IsSelected).ToList());

    /// <summary>Everything that shows, in reading order.</summary>
    private IEnumerable<ScreenshotItemViewModel> Showable() =>
        Board.Where(b => b.IsShown && b.IsOpen).SelectMany(b => b.Items).Concat(Groups.SelectMany(g => g.Items));

    /// <summary>Picks one or lets it go; with <paramref name="range"/>, everything from the last one picked to it.</summary>
    internal void Select(ScreenshotItemViewModel item, bool range)
    {
        if (item.IsPlaceholder) return;
        var all = Showable().ToList();
        var from = range && _anchor is not null ? all.IndexOf(_anchor) : -1;
        var to = all.IndexOf(item);
        if (from >= 0 && to >= 0)
        {
            var between = all.GetRange(Math.Min(from, to), Math.Abs(to - from) + 1);
            SetSelected(Selected.Union(between).ToList());
            return;
        }
        _anchor = item;
        SetSelected(item.IsSelected ? Selected.Where(i => i != item).ToList() : Selected.Append(item).ToList());
    }

    private void SetSelected(IReadOnlyList<ScreenshotItemViewModel> items)
    {
        foreach (var i in Selected) i.IsSelected = items.Contains(i);
        foreach (var i in items) i.IsSelected = true;
        Selected = items;
        OnPropertyChanged(nameof(HasSelection));
        if (items.Count > 0) OnPropertyChanged(nameof(SelectionText)); // (kept as it was while the bar fades away)
    }

    /// <summary>A pop-up or the viewer is over the page.</summary>
    internal bool IsCovered => Services.Dialogs.Current is not null || Services.Lightbox.IsOpen;

    [RelayCommand]
    internal void ClearSelection()
    {
        _anchor = null;
        if (HasSelection) SetSelected([]);
    }

    // ------------------------------------------------------------------ one screenshot

    /// <summary>Opens the full-window viewer on this screenshot, with the others of its category (or the days) in its filmstrip.</summary>
    internal void Open(ScreenshotItemViewModel item)
    {
        if (item.IsPlaceholder) return;
        if (HasSelection)
        {
            Select(item, range: false);
            return;
        }
        var block = Board.FirstOrDefault(b => b.Items.Contains(item));
        var all = block?.Everything ?? _days;
        // The 60 around it: a filmstrip of hundreds would make the viewer read hundreds of pictures.
        var index = Math.Max(0, all.ToList().IndexOf(item));
        var first = Math.Clamp(index - 30, 0, Math.Max(0, all.Count - 60));
        var images = all.Skip(first).Take(60).Select((i, n) => new LightboxImage(i.Shot.Path, i.Shot.Path, i.InstanceName, i.DateTip, n));
        var instance = Filters.OnlyInstance is { } id ? Services.InstanceStore.All.FirstOrDefault(i => i.Id == id) : null;
        Services.Lightbox.Show(images, index - first, block?.Name ?? instance?.Name ?? "Screenshots");
    }

    internal async Task DeleteAsync(ScreenshotItemViewModel item)
    {
        var ok = await ConfirmViewModel.ShowAsync(Services, "Delete this screenshot?",
            OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? "It moves to the Recycle Bin, so you can still restore it from there." : "It's deleted from the instance's screenshots folder.",
            "Delete", danger: true,
            picture: new(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? ConfirmAct.Recycle : ConfirmAct.Break, BlockArt.FromUrl(item.Shot.Path, BlockArt.File, width: 256)));
        if (!ok) return;
        try
        {
            await Task.Run(() => ScreenshotLibrary.Delete(item.Shot));
            _all.Remove(item.Shot);
            _items.Remove(item.Key);
            Move(Apply);
        }
        catch (Exception ex)
        {
            Services.Toasts.Error("Couldn't delete the screenshot", ex.Message);
        }
    }

    [RelayCommand]
    private void OpenFolder()
    {
        var instance = Services.InstanceStore.All.FirstOrDefault(i => i.Id == Filters.OnlyInstance) ?? Services.InstanceStore.All.FirstOrDefault();
        if (instance is not null) Platform.OpenFolder(ScreenshotLibrary.Folder(instance.Model));
    }
}
