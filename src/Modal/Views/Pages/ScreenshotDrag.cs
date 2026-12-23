using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.ComponentModel;
using Modal.Core.Worlds;
using Modal.UI.Controls;
using Modal.UI.Icons;
using Modal.ViewModels.Pages;
using Modal.Views.Components;

namespace Modal.Views.Pages;

/// <summary>A place on the shelf that comes up while screenshots are dragged: a category, out of them, or a new one.</summary>
public sealed partial class ShelfSpot(string name, LucideIconKind icon, ScreenshotCategory? category, bool isNew) : ObservableObject
{
    public string Name { get; } = name;
    public LucideIconKind Icon { get; } = icon;
    public ScreenshotCategory? Category { get; } = category;
    public bool IsNew { get; } = isNew;

    /// <summary>What's dragged is over it.</summary>
    [ObservableProperty] private bool _isOver;
}

/// <summary>
/// Arranging the Screenshots page by dragging.
/// <list type="bullet">
/// <item>A screenshot (or all the picked ones) goes anywhere: to any cell of any category, back under the days, or onto
/// the shelf, a bar at the bottom with every category, so one far away doesn't have to be scrolled to. It's carried as
/// a smaller picture under the pointer; where it would land, the others make room and an outline shows the cell.</item>
/// <item>A category goes anywhere, by its name: on a line of its own above or below another, or beside one (over its
/// left or right part). A bar shows where.</item>
/// <item>The line between two categories side by side moves a column at a time.</item>
/// <item>Near the top or bottom the page scrolls, and the wheel works too. Held over a closed category, it opens.</item>
/// <item>Let go, the picture glides from the pointer into its place. Esc sends it back.</item>
/// </list>
/// With Reduce motion what's carried still follows the pointer, but nothing glides.
/// </summary>
public sealed class ScreenshotDrag
{
    private const double Threshold = 6;
    private const double LiftSeconds = 0.16, IntoSpotSeconds = 0.2;
    private const double Carried = 0.72;             // a carried picture's size next to its tile's
    private const double SpringOpenSeconds = 0.6;
    private const double EdgeZone = 64, MostScroll = 1100; // pixels a second, at the very edge
    private const double ShelfEdge = 24, ShelfScroll = 160;
    private const double BesideShare = 0.3;          // the share of a category, left and right, that means "beside it"
    private const double Gap = 16;

    private readonly Panel _area;
    private readonly ScrollViewer _scroller;
    private readonly Canvas _layer;
    private readonly Control _shelf;
    private readonly ItemsControl _spots;
    private readonly ScrollViewer _shelfScroller;
    private readonly Control _picked;
    private readonly Glide _glide;
    private readonly Func<ScreenshotsViewModel?> _pageOf;

    // The press, before it becomes a drag
    private Control? _pressed;
    private Point _start;

    private enum What { Nothing, Screenshots, Category, Split }

    private What _what;
    private ScreenshotsViewModel? _page;
    private TopLevel? _top;
    private Point _pointer;
    private double _lastFrame, _liftAt;
    private bool _frameRequested;

    // Screenshots
    private IReadOnlyList<ScreenshotItemViewModel> _items = [];
    private bool _outside;                           // none of them is in a category
    private TileGrid? _homeGrid;
    private int _homeCell;
    private ScreenshotCategoryViewModel? _homeBlock;
    private Panel? _ghost;
    private Border? _shadow;
    private Point _grab;                             // the pointer in the picture, at its full size
    private Border? _slot;
    private Point? _slotAt;                          // in the scrolled page, so it stays on its cell while that scrolls
    private Border? _caption;
    private TextBlock? _captionText;
    private Place _place;
    private ShelfSpot? _spot;
    private ScreenshotCategoryViewModel? _springing;
    private double _springFrom;

    // A category
    private ScreenshotCategoryViewModel? _category;
    private Border? _bar;
    private Action? _putDown;

    // The line between two
    private ScreenshotCategoryViewModel? _left, _right;
    private Border? _split;
    private double _leftEdge;
    private int _leftColumns;

    /// <summary>Where screenshots would land: a cell of a category's grid (none: it's closed), or their days, or where they were.</summary>
    private readonly record struct Place(ScreenshotCategoryViewModel? Block, TileGrid? Grid, int Cell, bool IsDays);

    private static readonly Place Nowhere = new(null, null, -1, false);

    private ScreenshotDrag(Panel area, ScrollViewer scroller, Canvas layer, Control shelf, ItemsControl spots, Control picked, Glide glide, Func<ScreenshotsViewModel?> page)
    {
        _area = area;
        _scroller = scroller;
        _layer = layer;
        _shelf = shelf;
        _spots = spots;
        _shelfScroller = spots.GetLogicalAncestors().OfType<ScrollViewer>().First();
        _picked = picked;
        _glide = glide;
        _pageOf = page;
        area.AddHandler(InputElement.PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel);
        area.AddHandler(InputElement.PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel);
        area.AddHandler(InputElement.PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel);
        area.AddHandler(InputElement.PointerWheelChangedEvent, OnWheel, RoutingStrategies.Tunnel);
        // Only the area's own capture being taken away calls a drag off (the tile's button losing the press is the start)
        area.AddHandler(InputElement.PointerCaptureLostEvent, (_, e) => { if (_what != What.Nothing && ReferenceEquals(e.Source, _area)) Finish(cancel: true); });
        area.DetachedFromVisualTree += (_, _) => { if (_what != What.Nothing) Finish(cancel: true); };
    }

    public static void Attach(Panel area, ScrollViewer scroller, Canvas layer, Control shelf, ItemsControl spots, Control picked, Glide glide, Func<ScreenshotsViewModel?> page) =>
        _ = new ScreenshotDrag(area, scroller, layer, shelf, spots, picked, glide, page);

    // ------------------------------------------------------------------ press, then drag

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        _pressed = null;
        if (_what != What.Nothing || !e.GetCurrentPoint(_area).Properties.IsLeftButtonPressed || _pageOf() is not { ShowSkeleton: false }) return;
        for (var v = e.Source as Visual; v is not null && !ReferenceEquals(v, _area); v = v.GetVisualParent())
        {
            if (v is Border { Name: "Split" } split)
            {
                if (BeginSplit(split, e.GetPosition(_area), e.Pointer)) e.Handled = true;
                return;
            }
            if (v is ScreenshotTile || v is Button { Name: "Host" } && v.FindAncestorOfType<ScreenshotTile>() is null)
            {
                _pressed = (Control)v;
                _start = e.GetPosition(_area);
                return;
            }
            // A tile's or a category's own buttons (…, the tick) keep their clicks
            if (v is Button { Name: not "Host" }) return;
        }
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        var at = e.GetPosition(_area);
        if (_what != What.Nothing)
        {
            _pointer = at;
            Follow();
            e.Handled = true;
            return;
        }
        if (_pressed is null) return;
        if (!e.GetCurrentPoint(_area).Properties.IsLeftButtonPressed) { _pressed = null; return; }
        var d = at - _start;
        if (Math.Sqrt(d.X * d.X + d.Y * d.Y) < Threshold) return;
        _pointer = at;
        if (_pressed is ScreenshotTile tile ? BeginTile(tile, e.Pointer) : BeginCategory(_pressed, e.Pointer)) e.Handled = true;
        _pressed = null;
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        _pressed = null;
        if (_what == What.Nothing) return; // a click: the button's own
        e.Handled = true;
        Finish(cancel: false);
        e.Pointer.Capture(null);
    }

    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if (_what is What.Nothing or What.Split) return;
        e.Handled = true;
        if (_what == What.Screenshots && OnShelf()) ScrollShelf(-e.Delta.Y * 44);
        else ScrollBy(-e.Delta.Y * 100);
    }

    private void Begin(What what, IPointer pointer, StandardCursorType cursor)
    {
        pointer.Capture(_area); // the button under it lets go of the press: no click
        _what = what;
        _page = _pageOf();
        _top = TopLevel.GetTopLevel(_area);
        _area.Cursor = new Cursor(cursor);
        // (Even when something else has taken Esc first: while a drag is on, Esc is the drag's)
        _top?.AddHandler(InputElement.KeyDownEvent, OnKey, RoutingStrategies.Tunnel, handledEventsToo: true);
        _liftAt = _lastFrame = Motion.Now;
        RequestFrame();
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (_what == What.Nothing || e.Key != Key.Escape) return;
        e.Handled = true;
        Finish(cancel: true);
    }

    private bool BeginTile(ScreenshotTile tile, IPointer pointer)
    {
        if (tile.DataContext is not ScreenshotItemViewModel { IsPlaceholder: false } item || _pageOf() is not { } page) return false;
        _glide.Settle();
        if (tile.TranslatePoint(default, _area) is not { } tileAt || tile.FindAncestorOfType<TileGrid>() is not { } grid || CellOf(tile) is not { } cell) return false;
        if (tile.FindDescendantOfType<Button>() is { } host) ToolTip.SetIsOpen(host, false);

        _items = page.With(item);
        _outside = _items.All(i => page.Categories.Of(i.Key) is null);
        _homeGrid = grid;
        _homeCell = grid.CellOf(cell);
        _homeBlock = tile.FindAncestorOfType<ScreenshotCategoryView>()?.DataContext as ScreenshotCategoryViewModel;
        _grab = _pointer - tileAt;

        // The pictures: this one on top, a card behind it for each of the next two
        BuildGhost(tile);
        foreach (var tiles in Tiles().Where(t => t.DataContext is ScreenshotItemViewModel i && _items.Contains(i)).GroupBy(t => t.FindAncestorOfType<TileGrid>()!))
            tiles.Key.Lift(tiles.Select(CellOf).OfType<Control>());

        _slot = new Border
        {
            CornerRadius = new CornerRadius(16), BorderThickness = new Thickness(2), Width = tile.Bounds.Width, Height = tile.Bounds.Height, IsVisible = false,
            Background = Brush("ModalAccentSoftBrush"), BorderBrush = Brush("ModalAccentBrush"),
        };
        _layer.Children.Insert(0, _slot);
        _captionText = new TextBlock { FontSize = 12.5, FontWeight = FontWeight.Medium, Foreground = Brush("ModalOnAccentBrush"), MaxWidth = 280, TextTrimming = TextTrimming.CharacterEllipsis };
        _caption = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 4), Background = Brush("ModalAccentBrush"), Child = _captionText, IsVisible = false };
        _layer.Children.Add(_caption);

        _spots.ItemsSource = page.Categories.All.Select(c => new ShelfSpot(c.Name, LucideIconKind.Folder, c, false))
            .Concat(_outside ? [] : [new ShelfSpot("No category", LucideIconKind.FolderInput, null, false)])
            .Append(new ShelfSpot("New category", LucideIconKind.FolderPlus, null, true)).ToList();
        _shelfScroller.Offset = default;
        _shelf.Classes.Set("up", true);
        _picked.Classes.Set("away", true);

        Begin(What.Screenshots, pointer, StandardCursorType.DragMove);
        _place = new Place(_homeBlock, _homeGrid, -1, _homeBlock is null);
        Follow();
        return true;
    }

    private void BuildGhost(ScreenshotTile tile)
    {
        var size = tile.Bounds.Size;
        var picture = tile.GetVisualDescendants().OfType<Image>().FirstOrDefault(i => i.Name == "Picture");
        _ghost = new Panel { Width = size.Width, Height = size.Height, RenderTransformOrigin = RelativePoint.TopLeft };
        for (var behind = Math.Min(2, _items.Count - 1); behind > 0; behind--)
            _ghost.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(16), Background = Brush("ModalSurfaceHoverBrush"), BorderBrush = Brush("ModalBorderStrongBrush"), BorderThickness = new Thickness(1),
                RenderTransformOrigin = RelativePoint.Center,
                RenderTransform = new RotateTransform(behind == 1 ? 4 : -4),
            });
        _shadow = new Border { CornerRadius = new CornerRadius(16), Background = Brush("ModalSurfaceBrush"), BoxShadow = BoxShadows.Parse("0 16 40 -8 #73000000, 0 4 12 -2 #40000000"), Opacity = 0 };
        _ghost.Children.Add(_shadow);
        _ghost.Children.Add(new SquircleBorder
        {
            CornerRadius = new CornerRadius(16), ClipToBounds = true, Background = Brush("ModalSurfaceHoverBrush"),
            Child = new Image { Source = picture?.Source, Stretch = Stretch.UniformToFill },
        });
        if (_items.Count > 1)
            _ghost.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(16), MinWidth = 32, Height = 32, Padding = new Thickness(8, 0), Margin = new Thickness(-8),
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top, Background = Brush("ModalAccentBrush"),
                Child = new TextBlock
                {
                    Text = _items.Count.ToString("N0"), FontSize = 16, FontWeight = FontWeight.Bold, Foreground = Brush("ModalOnAccentBrush"),
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                },
            });
        _layer.Children.Add(_ghost);
        PlaceGhost();
    }

    private bool BeginCategory(Control host, IPointer pointer)
    {
        if (host.DataContext is not ScreenshotCategoryViewModel block || host.FindAncestorOfType<ScreenshotCategoryView>() is null) return false;
        _glide.Settle();
        _category = block;
        block.IsLifted = true;
        _captionText = new TextBlock { Text = block.Name, FontSize = 16, FontWeight = FontWeight.SemiBold, MaxWidth = 280, TextTrimming = TextTrimming.CharacterEllipsis };
        _caption = new Border
        {
            CornerRadius = new CornerRadius(12), Padding = new Thickness(16, 8), Background = Brush("ModalRaisedBrush"), BorderBrush = Brush("ModalBorderStrongBrush"),
            BorderThickness = new Thickness(1), BoxShadow = BoxShadows.Parse("0 16 40 -8 #73000000, 0 4 12 -2 #40000000"), Child = _captionText,
        };
        _bar = new Border { CornerRadius = new CornerRadius(2), Background = Brush("ModalAccentBrush"), IsVisible = false };
        _layer.Children.Add(_bar);
        _layer.Children.Add(_caption);
        Begin(What.Category, pointer, StandardCursorType.DragMove);
        Follow();
        return true;
    }

    private bool BeginSplit(Border split, Point at, IPointer pointer)
    {
        if (split.DataContext is not ScreenshotCategoryViewModel right || _pageOf() is not { } page) return false;
        var left = page.Beside(right).LastOrDefault(b => b.Column < right.Column);
        if (left is null || ViewOf(left)?.TranslatePoint(default, _area) is not { } leftAt) return false;
        (_left, _right, _split, _leftEdge, _leftColumns) = (left, right, split, leftAt.X, left.Columns);
        split.Classes.Set("dragged", true);
        _pointer = at;
        Begin(What.Split, pointer, StandardCursorType.SizeWestEast);
        return true;
    }

    // ------------------------------------------------------------------ what's on the page

    private IBrush? Brush(string key) =>
        _area.TryFindResource(key, _area.ActualThemeVariant, out var value) ? value as IBrush : null;

    private IEnumerable<ScreenshotTile> Tiles() => _scroller.GetVisualDescendants().OfType<ScreenshotTile>().Where(t => t.IsEffectivelyVisible);

    private List<ScreenshotCategoryView> Views() => _scroller.GetVisualDescendants().OfType<ScreenshotCategoryView>().Where(v => v.IsEffectivelyVisible).ToList();

    private ScreenshotCategoryView? ViewOf(ScreenshotCategoryViewModel block) => Views().FirstOrDefault(v => ReferenceEquals(v.DataContext, block));

    /// <summary>What a tile's grid lays out: the container it's in.</summary>
    private static Control? CellOf(ScreenshotTile tile) => tile.GetSelfAndVisualAncestors().OfType<Control>().FirstOrDefault(c => c.GetVisualParent() is TileGrid);

    private Rect? BoxOf(Visual visual) => visual.TranslatePoint(default, _area) is { } at ? new Rect(at, visual.Bounds.Size) : null;

    // ------------------------------------------------------------------ following the pointer

    private void Follow()
    {
        if (_page is null) return;
        switch (_what)
        {
            case What.Screenshots: FollowScreenshots(); break;
            case What.Category: FollowCategory(); break;
            case What.Split: FollowSplit(); break;
        }
    }

    private double GhostScale()
    {
        var lift = Motion.IsEnabled ? Ease.OutQuart(Math.Clamp((Motion.Now - _liftAt) / LiftSeconds, 0, 1)) : 1;
        return 1 + (Carried - 1) * lift;
    }

    private Point GhostAt() => _pointer - _grab * GhostScale();

    private void PlaceGhost()
    {
        if (_ghost is null) return;
        var (at, scale) = (GhostAt(), GhostScale());
        _ghost.RenderTransform = new MatrixTransform(new Matrix(scale, 0, 0, scale, at.X, at.Y));
        if (_shadow is not null) _shadow.Opacity = (1 - scale) / (1 - Carried);
        if (_caption is { IsVisible: true })
        {
            // Under the picture; over it where the shelf or the page's end is in the way
            _caption.Measure(Size.Infinity);
            var size = _caption.DesiredSize;
            var under = at.Y + _ghost.Height * scale + 8;
            var end = BoxOf(_shelf) is { } shelf ? shelf.Y : _area.Bounds.Height;
            Canvas.SetLeft(_caption, Math.Clamp(at.X, 8, Math.Max(8, _area.Bounds.Width - size.Width - 8)));
            Canvas.SetTop(_caption, Math.Max(8, under + size.Height + 8 > end ? at.Y - size.Height - 8 : under));
        }
    }

    private void FollowScreenshots()
    {
        var spot = SpotUnder();
        if (!ReferenceEquals(spot, _spot))
        {
            if (_spot is not null) _spot.IsOver = false;
            _spot = spot;
            if (spot is not null) spot.IsOver = true;
        }
        SetPlace(spot is not null || OnShelf() ? Nowhere : Locate());
        PlaceGhost();
    }

    private bool OnShelf() => BoxOf(_shelf) is { } box && box.Contains(_pointer);

    private ShelfSpot? SpotUnder() => _spots.GetRealizedContainers()
        .FirstOrDefault(c => BoxOf(c) is { } box && box.Inflate(4).Contains(_pointer) && BoxOf(_shelfScroller) is { } seen && seen.Inflate(8).Contains(_pointer))?.DataContext as ShelfSpot;

    private Place Locate()
    {
        foreach (var view in Views())
        {
            if (view.DataContext is not ScreenshotCategoryViewModel block || BoxOf(view) is not { } box || !box.Inflate(new Thickness(Gap / 2, 0)).Contains(_pointer)) continue;
            if (!block.IsOpen || view.Tiles is not { } grid)
            {
                // Held over a closed one, it opens
                if (!ReferenceEquals(_springing, block)) (_springing, _springFrom) = (block, Motion.Now);
                return new Place(block, null, 0, false);
            }
            _springing = null;
            var cell = _area.TranslatePoint(_pointer, grid) is { } p ? grid.CellAt(p) : 0;
            // Never past the last: and in one that doesn't show all it has, on a cell that shows
            var last = block.HasMore ? Math.Min(grid.Staying, block.Limit - 1) : grid.Staying;
            return new Place(block, grid, Math.Clamp(cell, 0, last), false);
        }
        _springing = null;
        // Above the first category (the page's edge): that one, or what's nearest. Anywhere else: the days
        return new Place(null, null, -1, true);
    }

    private void SetPlace(Place place)
    {
        if (_page is null) return;
        TileGrid? grid = place.Grid;
        var cell = place.Cell;
        if (place.IsDays)
        {
            // Back under its day, where that shows; one that came from there has its cell waiting
            if (_outside) (grid, cell) = (null, -1);
            else if (_items.Count == 1 && _page.DayPlace(_items[0]) is var (group, at))
            {
                grid = _scroller.GetVisualDescendants().OfType<TileGrid>().FirstOrDefault(g => g.Classes.Contains("tiles") && ReferenceEquals(g.DataContext, group)
                    || g.Classes.Contains("tiles") && g.FindAncestorOfType<ItemsControl>() is { } list && ReferenceEquals(list.DataContext, group));
                cell = at;
            }
            place = place with { Grid = grid, Cell = cell };
        }
        if (place == _place) return;
        var previous = _place;
        _place = place;
        _glide.Run(() =>
        {
            if (previous.Grid is { } old && !ReferenceEquals(old, place.Grid)) (old.Gap, old.Limit) = (-1, 0);
            if (previous.Block is { } was && was != place.Block) was.IsDropTarget = false;
            if (place.Block is { } now) now.IsDropTarget = now != _homeBlock || _items.Count > 1;
            if (place.Grid is { } open && place.Cell >= 0)
            {
                open.Limit = place.Block is { HasMore: true } more ? more.Limit : 0;
                open.Gap = place.Cell;
            }
        });

        var into = place.Block is { } block && block != _homeBlock ? $"Move to {block.Name}"
            : place is { IsDays: true } && !_outside ? LeaveText() : null;
        if (_captionText is not null && into is not null) _captionText.Text = into;
        if (_caption is not null) _caption.IsVisible = into is not null;
    }

    private string LeaveText()
    {
        var inside = _items.Select(i => _page!.Categories.Of(i.Key)).OfType<ScreenshotCategory>().Distinct().ToList();
        return inside.Count == 1 ? $"Take out of {inside[0].Name}" : "Take out of their categories";
    }

    /// <summary>The outline on the cell it would land in, which glides from one to the next.</summary>
    private void MoveSlot(double dt)
    {
        if (_slot is null) return;
        var (grid, cell) = (_place.Grid, _place.Cell);
        // Home, when that's where it would go back to
        if (cell < 0 && _place.IsDays && _outside) (grid, cell) = (_homeGrid, _homeCell);
        if (grid is null || cell < 0 || !grid.IsAttachedToVisualTree() || grid.TranslatePoint(grid.Cell(cell).Position, _area) is not { } at)
        {
            _slot.IsVisible = false;
            _slotAt = null;
            return;
        }
        var target = at + _scroller.Offset;
        _slotAt = _slotAt is { } from && Motion.IsEnabled ? from + (target - from) * (1 - Math.Exp(-dt * 24)) : target;
        var box = grid.Cell(cell);
        (_slot.Width, _slot.Height) = (box.Width, box.Height);
        Canvas.SetLeft(_slot, _slotAt.Value.X - _scroller.Offset.X);
        Canvas.SetTop(_slot, _slotAt.Value.Y - _scroller.Offset.Y);
        _slot.IsVisible = true;
    }

    // ------------------------------------------------------------------ carrying a category

    private void FollowCategory()
    {
        if (_caption is null || _bar is null || _category is null || _page is null) return;
        _caption.Measure(Size.Infinity);
        Canvas.SetLeft(_caption, _pointer.X - 24);
        Canvas.SetTop(_caption, _pointer.Y - _caption.DesiredSize.Height / 2);

        _putDown = null;
        Rect? bar = null;
        var views = Views().Where(v => v.DataContext is ScreenshotCategoryViewModel && BoxOf(v) is not null).ToList();
        var lines = views.GroupBy(v => ((ScreenshotCategoryViewModel)v.DataContext!).Line).OrderBy(l => l.Key)
            .Select(l => (Views: l.OrderBy(v => BoxOf(v)!.Value.X).ToList(), Box: l.Select(v => BoxOf(v)!.Value).Aggregate((a, b) => a.Union(b)))).ToList();
        if (lines.Count == 0) return;
        var at = Math.Max(0, lines.FindLastIndex(l => l.Box.Y <= _pointer.Y));
        var line = lines[at];
        var category = _category.Category;
        var alone = line.Views.Count == 1 && ReferenceEquals(line.Views[0].DataContext, _category);

        var others = line.Views.Select(v => (ScreenshotCategoryViewModel)v.DataContext!).Where(b => b != _category).ToList();
        var under = line.Views.FirstOrDefault(v => BoxOf(v)!.Value.Right + Gap / 2 >= _pointer.X) ?? line.Views[^1];
        var block = (ScreenshotCategoryViewModel)under.DataContext!;
        var box = BoxOf(under)!.Value;
        var beside = others.Count > 0 && others.Count < _page.Columns && line.Box.Bottom >= _pointer.Y;
        var share = (_pointer.X - box.X) / Math.Max(1, box.Width);
        if (block == _category)
        {
            // Over itself: it stays, unless the pointer is near an end of a line it shares (then on its own line there)
            if (alone || _pointer.Y > line.Box.Y + 24 && _pointer.Y < line.Box.Bottom - 24) { ShowBar(null); return; }
            beside = false;
        }
        if (beside && (share < BesideShare || share > 1 - BesideShare))
        {
            var after = share > 0.5;
            var x = after ? box.Right + Gap / 2 : box.X - Gap / 2;
            bar = new Rect(x - 2, line.Box.Y + 24, 4, Math.Max(24, line.Box.Height - 48));
            // Right next to where it is already: it stays
            var order = line.Views.Select(v => v.DataContext).ToList();
            var own = order.IndexOf(_category);
            var next = order.IndexOf(block);
            if (own < 0 || next + (after ? 1 : -1) != own) _putDown = () => _page!.Categories.PlaceBeside(category, block.Category, after);
        }
        else
        {
            // On a line of its own, above this one or below it
            var below = _pointer.Y > line.Box.Y + line.Box.Height / 2;
            var y = below ? line.Box.Bottom : line.Box.Y;
            bar = new Rect(line.Box.X, y - 2, line.Box.Width, 4);
            var next = below ? at + 1 < lines.Count ? lines[at + 1].Views : null : line.Views;
            var before = next?.Select(v => ((ScreenshotCategoryViewModel)v.DataContext!).Category).FirstOrDefault(c => c != category);
            // Above or below itself, alone on its line: it stays
            var stays = alone || next is { Count: 1 } && ReferenceEquals(next[0].DataContext, _category) || !below && at > 0 && lines[at - 1].Views is { Count: 1 } above && ReferenceEquals(above[0].DataContext, _category);
            if (!stays) _putDown = () => _page!.Categories.PlaceRow(category, before);
        }
        ShowBar(bar);
    }

    private void ShowBar(Rect? box)
    {
        if (_bar is null) return;
        _bar.IsVisible = box is not null;
        if (box is not { } b) return;
        (_bar.Width, _bar.Height) = (b.Width, b.Height);
        Canvas.SetLeft(_bar, b.X);
        Canvas.SetTop(_bar, b.Y);
    }

    // ------------------------------------------------------------------ the line between two

    private void FollowSplit()
    {
        if (_left is null || _right is null || _page is null || _scroller.FindDescendantOfType<BoardPanel>() is not { } board) return;
        var step = (board.Bounds.Width + Gap) / Math.Max(1, _page.Columns);
        _page.Split(_left, _right, (int)Math.Round((_pointer.X + Gap / 2 - _leftEdge) / step));
    }

    // ------------------------------------------------------------------ the frame: lifting, scrolling, springing open

    private void RequestFrame()
    {
        if (_frameRequested || _top is null) return;
        _frameRequested = true;
        _top.RequestAnimationFrame(_ => OnFrame());
    }

    private void OnFrame()
    {
        _frameRequested = false;
        if (_what == What.Nothing) return;
        var now = Motion.Now;
        var dt = Math.Clamp(now - _lastFrame, 0, 0.05);
        _lastFrame = now;
        PlaceGhost();
        MoveSlot(dt);

        // Near an edge of the page (or of the shelf), it scrolls, faster the closer the pointer gets
        if (_what != What.Split && BoxOf(_scroller) is { } box)
        {
            var bottom = _what == What.Screenshots && BoxOf(_shelf) is { } shelf && _pointer.X > shelf.X - Gap && _pointer.X < shelf.Right + Gap ? shelf.Y : box.Bottom;
            var fromTop = _pointer.Y - box.Y;
            var fromBottom = bottom - _pointer.Y;
            var speed = _what == What.Screenshots && OnShelf() ? 0
                : fromTop < EdgeZone ? -MostScroll * Math.Pow(1 - Math.Max(0, fromTop) / EdgeZone, 2)
                : fromBottom < EdgeZone ? MostScroll * Math.Pow(1 - Math.Max(0, fromBottom) / EdgeZone, 2) : 0;
            if (speed != 0) ScrollBy(speed * dt);
            if (_what == What.Screenshots && OnShelf() && BoxOf(_shelfScroller) is { } spots)
                ScrollShelf(_pointer.Y < spots.Y + ShelfEdge ? -ShelfScroll * dt : _pointer.Y > spots.Bottom - ShelfEdge ? ShelfScroll * dt : 0);
        }

        if (_springing is { } spring && now - _springFrom >= SpringOpenSeconds)
        {
            _springing = null;
            spring.SetOpen(true);
            Dispatcher.UIThread.Post(Follow, DispatcherPriority.Render);
        }
        RequestFrame();
    }

    private void ScrollShelf(double by)
    {
        var y = Math.Clamp(_shelfScroller.Offset.Y + by, 0, Math.Max(0, _shelfScroller.Extent.Height - _shelfScroller.Viewport.Height));
        if (Math.Abs(y - _shelfScroller.Offset.Y) < 0.1) return;
        _shelfScroller.Offset = new Vector(0, y);
        _shelfScroller.UpdateLayout();
        Follow();
    }

    private void ScrollBy(double by)
    {
        var y = Math.Clamp(_scroller.Offset.Y + by, 0, Math.Max(0, _scroller.Extent.Height - _scroller.Viewport.Height));
        if (Math.Abs(y - _scroller.Offset.Y) < 0.1) return;
        _glide.Settle(); // (what glides does so in the area, not in what scrolls)
        _scroller.Offset = new Vector(_scroller.Offset.X, y);
        _scroller.UpdateLayout();
        Follow();
    }

    // ------------------------------------------------------------------ letting go

    private void Finish(bool cancel)
    {
        var what = _what;
        if (what == What.Nothing) return;
        _what = What.Nothing;
        _area.ClearValue(InputElement.CursorProperty);
        _top?.RemoveHandler(InputElement.KeyDownEvent, OnKey);
        var page = _page!;
        if (what == What.Screenshots) FinishScreenshots(cancel, page);
        else if (what == What.Category) FinishCategory(cancel);
        else FinishSplit(cancel, page);
        _top = null;
        _page = null;
    }

    private void FinishScreenshots(bool cancel, ScreenshotsViewModel page)
    {
        var (items, place, spot, ghost, grab) = (_items, _place, _spot, _ghost, _grab);
        var (at, scale) = (GhostAt(), GhostScale());
        _shelf.Classes.Set("up", false);
        _picked.Classes.Set("away", false);
        if (spot is not null) spot.IsOver = false;
        if (_slot is not null) _layer.Children.Remove(_slot);
        if (_caption is not null) _layer.Children.Remove(_caption);
        var outside = _outside;
        var home = _homeBlock;
        (_items, _spot, _ghost, _shadow, _slot, _slotAt, _caption, _captionText, _springing, _homeGrid, _homeBlock) = ([], null, null, null, null, null, null, null, null, null, null);
        _place = Nowhere;

        void PutBack()
        {
            foreach (var grid in _scroller.GetVisualDescendants().OfType<TileGrid>().ToList()) grid.Drop();
            foreach (var block in page.Board) block.IsDropTarget = false;
        }

        if (!cancel && spot is not null)
        {
            // Onto the shelf: the picture goes into the place there
            _glide.Run(PutBack);
            var into = _spots.GetRealizedContainers().FirstOrDefault(c => ReferenceEquals(c.DataContext, spot)) is { } c && BoxOf(c) is { } box ? box.Center : _pointer;
            if (ghost is not null) IntoSpot(ghost, at, scale, into);
            if (spot.IsNew) _ = page.MakeCategoryAsync(items);
            else page.Send(items, spot.Category);
            return;
        }

        // Into a cell (or back home): the tile sets off from where the picture is, at its size
        if (ghost is not null) _layer.Children.Remove(ghost);
        var from = items.ToDictionary(i => (object)i, _ => new Glide.From(at, scale));
        _glide.Run(() =>
        {
            PutBack();
            if (cancel) return;
            if (place.Block is { } block)
            {
                // (Where a single one was already, nothing changes)
                page.Place(items, block, place.Grid is null ? null : place.Cell);
            }
            else if (place.IsDays && !outside) page.Place(items, null, null);
        }, from);
        if (!cancel && place.Block is { IsOpen: false } closed && closed != home) page.Services.Toasts.Success($"Moved to {closed.Name}");
    }

    /// <summary>The picture shrinks and fades into a place on the shelf.</summary>
    private void IntoSpot(Panel ghost, Point at, double scale, Point into)
    {
        var start = Motion.Now;
        var top = TopLevel.GetTopLevel(_area);
        void Frame()
        {
            var t = Motion.IsEnabled && top is not null ? (Motion.Now - start) / IntoSpotSeconds : 1;
            if (t >= 1 || !ghost.IsAttachedToVisualTree())
            {
                _layer.Children.Remove(ghost);
                return;
            }
            var e = Ease.OutQuart(Math.Clamp(t, 0, 1));
            var s = scale + (0.1 - scale) * e;
            var end = new Point(into.X - ghost.Width * 0.05, into.Y - ghost.Height * 0.05);
            var now = at + (end - at) * e;
            ghost.RenderTransform = new MatrixTransform(new Matrix(s, 0, 0, s, now.X, now.Y));
            ghost.Opacity = 1 - Math.Clamp(t * 1.4 - 0.4, 0, 1);
            top!.RequestAnimationFrame(_ => Frame());
        }
        Frame();
    }

    private void FinishCategory(bool cancel)
    {
        var (block, putDown) = (_category, _putDown);
        if (_bar is not null) _layer.Children.Remove(_bar);
        if (_caption is not null) _layer.Children.Remove(_caption);
        (_category, _putDown, _bar, _caption, _captionText) = (null, null, null, null, null);
        if (!cancel && putDown is not null) _glide.Run(putDown);
        if (block is not null) block.IsLifted = false;
    }

    private void FinishSplit(bool cancel, ScreenshotsViewModel page)
    {
        _split?.Classes.Set("dragged", false);
        if (_left is not null && _right is not null)
        {
            if (cancel) page.Split(_left, _right, _leftColumns);
            else if (_left.Columns != _leftColumns) page.KeepSplit(_left);
        }
        (_left, _right, _split) = (null, null, null);
    }
}
