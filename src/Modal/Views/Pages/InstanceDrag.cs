using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Modal.UI.Controls;
using Modal.ViewModels;
using Modal.ViewModels.Pages;
using Modal.Views.Components;

namespace Modal.Views.Pages;

/// <summary>
/// Arranging the Instances page (Lines) by dragging: an instance anywhere (into a category, anywhere in it, or anywhere
/// between and around the categories), and a category anywhere (by its header, among the instances in none too).
/// <list type="bullet">
/// <item>Picked up (a press that travels a few pixels; a plain click still opens it), a row lifts off the list: its
/// picture rises a touch and casts a shadow, and follows the pointer up and down. A category folds as it's lifted, so
/// what's carried is just its header.</item>
/// <item>Its place stays, as a faint slot, while it's over it; anywhere else, that place closes and a gap opens where
/// it would land, with the slot in it. A category an instance would land in lights up, thread and all.</item>
/// <item>A category's header has edges: an instance over its top quarter goes just above the category, over the bottom
/// quarter of a closed one just below it; over the rest, into it. Held there, a closed category springs open after a
/// moment; let go, the picture shrinks into the header, whose chevron pops.</item>
/// <item>Near the top or bottom of the list, the list scrolls, faster the closer the pointer is to the edge.</item>
/// <item>Let go, the picture glides into its new place and hands over to it (a category then unfolds again). Esc (or
/// the pointer being taken away) sends it back where it came from.</item>
/// </list>
/// Moves are quick and decelerate (ease-out): the pointer leads and everything follows without lag. With Reduce
/// motion, the picture still follows the pointer (that's the gesture itself), but nothing else glides.
/// </summary>
public sealed class InstanceDrag
{
    private const double Threshold = 6;
    private const double LiftScale = 1.015, LiftSeconds = 0.16;
    private const double LandSeconds = 0.24, HandOverSeconds = 0.12, IntoHeaderSeconds = 0.22;
    private const double SpringOpenSeconds = 0.6;
    private const double HeaderEdge = 0.25; // the share of a header, top and bottom, that means "beside it"
    private const double EdgeZone = 64, MostScroll = 1100; // pixels a second, at the very edge
    private const int Into = int.MaxValue; // a target index: into a closed category, last

    private readonly Grid _area;
    private readonly ScrollViewer _scroller;
    private readonly ItemsControl _groups;
    private readonly Canvas _layer;
    private readonly Func<LibraryViewModel?> _page;

    // The press, before it becomes a drag
    private ListBoxItem? _pressedRow;
    private InstanceCategoryHeader? _pressedHeader;
    private Point _start;

    // The drag: an instance's row, or a category
    private bool _dragging;
    private InstanceViewModel? _instance;
    private ListBoxItem? _container;
    private InstanceGroupViewModel? _category;
    private bool _wasOpen;
    private InstanceGroupView? _source;
    private Point _pointer;
    private Vector _grab;              // pointer to the picture's top-left
    private double _ghostX;            // the picture's left edge (it only moves up and down)
    private Panel? _ghost;
    private Border? _shadow;
    private InstanceGroupView? _target;
    private int _targetIndex = int.MinValue;
    private InstanceGroupView? _springing;
    private double _springFrom;
    private double _liftAt;
    private double _lastFrame;
    private bool _frameRequested;
    private TopLevel? _top;

    // A picture still landing from the last drag: brought to its end at once if another drag starts meanwhile
    private Action? _settle;

    private InstanceDrag(Grid area, ScrollViewer scroller, ItemsControl groups, Canvas layer, Func<LibraryViewModel?> page)
    {
        _area = area;
        _scroller = scroller;
        _groups = groups;
        _layer = layer;
        _page = page;
        area.AddHandler(InputElement.PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel);
        area.AddHandler(InputElement.PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel);
        area.AddHandler(InputElement.PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel);
        // Only the area's own capture being taken away calls a drag off (the row's button losing the press is the start)
        area.AddHandler(InputElement.PointerCaptureLostEvent, (_, e) => { if (_dragging && ReferenceEquals(e.Source, _area)) Finish(cancel: true); });
    }

    public static void Attach(Grid area, ScrollViewer scroller, ItemsControl groups, Canvas layer, Func<LibraryViewModel?> page) =>
        _ = new InstanceDrag(area, scroller, groups, layer, page);

    private static double Now => System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;

    private static double OutQuart(double t) => 1 - Math.Pow(1 - Math.Clamp(t, 0, 1), 4);

    private bool CarriesCategory => _category is not null;

    // ------------------------------------------------------------------ press, then drag

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_dragging || !e.GetCurrentPoint(_area).Properties.IsLeftButtonPressed) return;
        _pressedRow = null;
        _pressedHeader = null;
        // Only a row's own surface, or a category header's, picks it up: Play, Stop, … and the like keep their clicks
        for (var v = e.Source as Visual; v is not null; v = v.GetVisualParent())
        {
            if (v is ListBoxItem item && item.GetVisualAncestors().OfType<ListBox>().FirstOrDefault() is { } list && list.Classes.Contains("group-rows"))
            {
                _pressedRow = item;
                _start = e.GetPosition(_area);
                return;
            }
            if (v is Button { Name: "Host" } host && host.Classes.Contains("category-host") && host.FindAncestorOfType<InstanceCategoryHeader>() is { } header)
            {
                _pressedHeader = header;
                _start = e.GetPosition(_area);
                return;
            }
            if (v is Button button && !button.Classes.Contains("row-host")) return;
            if (v is TextBox) return;
        }
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        var at = e.GetPosition(_area);
        if (_dragging)
        {
            _pointer = at;
            Follow();
            e.Handled = true;
            return;
        }
        if (_pressedRow is null && _pressedHeader is null) return;
        if (!e.GetCurrentPoint(_area).Properties.IsLeftButtonPressed) { _pressedRow = null; _pressedHeader = null; return; }
        var d = at - _start;
        if (Math.Sqrt(d.X * d.X + d.Y * d.Y) < Threshold) return;
        var begun = _pressedRow is { } row ? Begin(row, at, e.Pointer) : Begin(_pressedHeader!, at, e.Pointer);
        if (begun) e.Handled = true;
        _pressedRow = null;
        _pressedHeader = null;
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        _pressedRow = null;
        _pressedHeader = null;
        if (!_dragging) return; // a click: the row's own button opens the instance (or the header opens its category)
        e.Handled = true;
        Finish(cancel: false);
        e.Pointer.Capture(null);
    }

    private bool Begin(ListBoxItem item, Point at, IPointer pointer)
    {
        // The last drag's picture may still be landing: it lands now, so the lists are as they'll stay
        _settle?.Invoke();
        if (item.DataContext is not InstanceViewModel instance || item.FindAncestorOfType<InstanceGroupView>() is not { Stack: { } stack } view
            || _page() is null) return false;
        var host = HostOf(item);
        if (host.TranslatePoint(default, _area) is not { } hostAt || host.Bounds.Width < 1) return false;

        Lift(host, hostAt, at, pointer);
        _instance = instance;
        _container = item;
        _source = view;

        // Every part makes gaps of this row's height; this one keeps the row's place for now
        foreach (var other in Views()) if (other.Stack is { } s) s.GapHeight = item.Bounds.Height;
        stack.Hide(item);
        _target = view;
        _targetIndex = -1;
        return true;
    }

    private bool Begin(InstanceCategoryHeader header, Point at, IPointer pointer)
    {
        _settle?.Invoke();
        if (header.DataContext is not InstanceGroupViewModel { IsCategory: true } group || header.FindAncestorOfType<InstanceGroupView>() is not { } view
            || _page() is null) return false;
        var host = header.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "Host") ?? (Control)header;
        if (host.TranslatePoint(default, _area) is not { } hostAt || host.Bounds.Width < 1) return false;

        Lift(host, hostAt, at, pointer);
        _category = group;
        _source = view;

        // It folds as it's lifted (not remembered: it unfolds again once it's put down), and the runs it can go
        // between make room for its header
        _wasOpen = group.IsOpen;
        group.IsLifted = true;
        group.IsOpen = false;
        foreach (var other in Views()) if (other.Stack is { } s) s.GapHeight = header.Bounds.Height;
        _target = view;
        _targetIndex = -1;
        return true;
    }

    /// <summary>The drag begins: the press is the area's, and the picture of <paramref name="host"/> is on the layer.</summary>
    private void Lift(Control host, Point hostAt, Point at, IPointer pointer)
    {
        pointer.Capture(_area); // the row's button lets go of the press: no click
        _dragging = true;
        _pointer = at;
        _top = TopLevel.GetTopLevel(_area);

        // The picture: the row as it looks now, on a card of its own that will cast the shadow
        _ghost = BuildGhost(host);
        _ghostX = hostAt.X;
        _grab = at - hostAt;
        Canvas.SetLeft(_ghost, hostAt.X);
        Canvas.SetTop(_ghost, hostAt.Y);
        _layer.Children.Add(_ghost);

        _area.Cursor = new Cursor(StandardCursorType.DragMove);
        // (Even when something else has taken Esc first: while a drag is on, Esc is the drag's)
        if (_top is not null) _top.AddHandler(InputElement.KeyDownEvent, OnKey, RoutingStrategies.Tunnel, handledEventsToo: true);
        _liftAt = _lastFrame = Now;
        RequestFrame();
    }

    private Panel BuildGhost(Control host)
    {
        var scale = _top?.RenderScaling ?? 1;
        var size = host.Bounds.Size;
        var bitmap = new RenderTargetBitmap(new PixelSize(Math.Max(1, (int)Math.Ceiling(size.Width * scale)), Math.Max(1, (int)Math.Ceiling(size.Height * scale))),
            new Vector(96 * scale, 96 * scale));
        bitmap.Render(host);

        _shadow = new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = Brush("ModalSurfaceBrush"),
            BoxShadow = BoxShadows.Parse("0 16 40 -8 #73000000, 0 4 12 -2 #40000000"),
            Opacity = 0,
        };
        var card = new Border
        {
            CornerRadius = new CornerRadius(12),
            ClipToBounds = true,
            Background = Brush("ModalSurfaceBrush"),
            BorderBrush = Brush("ModalBorderStrongBrush"),
            BorderThickness = new Thickness(1),
            Child = new Image { Source = bitmap, Width = size.Width, Height = size.Height, Stretch = Stretch.None },
        };
        return new Panel
        {
            Width = size.Width,
            Height = size.Height,
            IsHitTestVisible = false,
            RenderTransformOrigin = RelativePoint.Center,
            Children = { _shadow, card },
        };
    }

    private IBrush? Brush(string key) =>
        _area.TryFindResource(key, _area.ActualThemeVariant, out var value) ? value as IBrush : null;

    private static Control HostOf(ListBoxItem row) =>
        row.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Classes.Contains("row-host")) ?? (Control)row;

    /// <summary>The page's parts as shown (a category hidden by a search isn't one; an empty run is, with no height).</summary>
    private List<InstanceGroupView> Views() =>
        _groups.GetVisualDescendants().OfType<InstanceGroupView>().Where(v => v.IsEffectivelyVisible).ToList();

    private static InstanceGroupView? ViewOf(List<InstanceGroupView> views, InstanceGroupViewModel? group) =>
        group is null ? null : views.FirstOrDefault(v => ReferenceEquals(v.DataContext, group));

    // ------------------------------------------------------------------ following the pointer

    private void Follow()
    {
        if (_ghost is null || _source is null || _page() is not { } page) return;
        // The picture: under the pointer, kept to the list's height
        var top = Math.Clamp(_pointer.Y - _grab.Y, -_ghost.Height / 2, _area.Bounds.Height - _ghost.Height / 2);
        Canvas.SetLeft(_ghost, _ghostX);
        Canvas.SetTop(_ghost, top);

        var views = Views();
        if (views.Count == 0) return;
        var (view, index, header) = CarriesCategory ? LocateCategory(views, page) : LocateInstance(views, page);
        if (view is null) return;

        // A closed category springs open when an instance is held over (the middle of) its header for a moment
        if (header is not null && index == Into)
        {
            if (!ReferenceEquals(_springing, view)) { _springing = view; _springFrom = Now; }
        }
        else _springing = null;
        SetTarget(view, index);
    }

    /// <summary>The part under the pointer (above them all the first, below them all the last), and where it is.</summary>
    private (InstanceGroupView View, Point At) Under(List<InstanceGroupView> views)
    {
        foreach (var view in views)
        {
            if (view.TranslatePoint(default, _area) is not { } at) continue;
            if (_pointer.Y < at.Y + view.Bounds.Height) return (view, at);
        }
        return (views[^1], views[^1].TranslatePoint(default, _area) ?? default);
    }

    /// <summary>Where in a part's rows the pointer is (see <see cref="ThreadStack.IndexAt"/>).</summary>
    private int IndexIn(InstanceGroupView view, double y = double.NaN)
    {
        if (view.Stack is not { } stack) return 0;
        if (double.IsInfinity(y)) return stack.IndexAt(y);
        return _area.TranslatePoint(_pointer, stack) is { } p ? stack.IndexAt(p.Y) : stack.Children.Count;
    }

    /// <summary>Where an instance would go: a part, and its index there (-1: its own place; <see cref="Into"/>: into a closed category).</summary>
    private (InstanceGroupView? View, int Index, InstanceCategoryHeader? SpringHeader) LocateInstance(List<InstanceGroupView> views, LibraryViewModel page)
    {
        var (view, _) = Under(views);
        if (view.DataContext is not InstanceGroupViewModel group) return (null, 0, null);
        if (!group.IsCategory) return (view, IndexIn(view), null);

        var (before, after) = page.Around(group);
        var header = view.Header;
        if (header is not null && header.TranslatePoint(default, _area) is { } h && _pointer.Y >= h.Y && _pointer.Y < h.Y + header.Bounds.Height)
        {
            var share = (_pointer.Y - h.Y) / Math.Max(1, header.Bounds.Height);
            // Its top edge: just above the category; a closed one's bottom edge: just below it
            if (share < HeaderEdge && ViewOf(views, before) is { } above) return (above, IndexIn(above, double.PositiveInfinity), null);
            if (!group.IsOpen && share > 1 - HeaderEdge && ViewOf(views, after) is { } below) return (below, IndexIn(below, double.NegativeInfinity), null);
            return group.IsOpen ? (view, IndexIn(view, double.NegativeInfinity), null) : (view, Into, header);
        }
        // Under a closed category's header (its line): just below it
        if (!group.IsOpen) return ViewOf(views, after) is { } next ? (next, IndexIn(next, double.NegativeInfinity), null) : (view, Into, null);
        return (view, IndexIn(view), null);
    }

    /// <summary>Where a category would go: a run, and the index in it (the category's own view and -1: its own place).</summary>
    private (InstanceGroupView? View, int Index, InstanceCategoryHeader? SpringHeader) LocateCategory(List<InstanceGroupView> views, LibraryViewModel page)
    {
        var (view, at) = Under(views);
        if (view.DataContext is not InstanceGroupViewModel group || _category is null || _source is null) return (null, 0, null);
        if (ReferenceEquals(view, _source)) return (_source, -1, null);

        InstanceGroupView? run;
        int index;
        if (group.IsCategory)
        {
            // Over another category: above it or below it, by which half of it the pointer is in
            var (before, after) = page.Around(group);
            var aboveIt = _pointer.Y < at.Y + view.Bounds.Height / 2;
            run = ViewOf(views, aboveIt ? before : after);
            if (run is null) return (null, 0, null);
            index = IndexIn(run, aboveIt ? double.PositiveInfinity : double.NegativeInfinity);
        }
        else
        {
            run = view;
            index = IndexIn(run);
        }
        // Right before or right after itself is where it is
        var (ownBefore, ownAfter) = page.Around(_category);
        var count = run.Stack?.Children.Count ?? 0;
        if ((ReferenceEquals(run.DataContext, ownBefore) && index >= count) || (ReferenceEquals(run.DataContext, ownAfter) && index <= 0))
            return (_source, -1, null);
        return (run, index, null);
    }

    private void SetTarget(InstanceGroupView view, int index)
    {
        if (ReferenceEquals(view, _target) && index == _targetIndex) return;
        var previous = _target;
        if (previous is not null && !ReferenceEquals(previous, view))
        {
            if (!(CarriesCategory && ReferenceEquals(previous, _source))) previous.Stack?.ClearSlot();
            if (previous.DataContext is InstanceGroupViewModel old) old.IsDropTarget = false;
        }
        _target = view;
        _targetIndex = index;

        if (CarriesCategory)
        {
            // Its own place opens again over it, and gives way anywhere else
            var own = ReferenceEquals(view, _source);
            if (_source is not null) _source.Place.IsGivenUp = !own;
            if (!own) view.Stack?.ShowSlotAt(index);
            return;
        }

        // Away from its own part, the row gives its place up there
        if (!ReferenceEquals(view, _source)) _source?.Stack?.ClearSlot();
        if (view.DataContext is InstanceGroupViewModel group)
            group.IsDropTarget = group.IsCategory && !ReferenceEquals(view, _source);
        if (index == Into) view.Stack?.ClearSlot();
        else view.Stack?.ShowSlotAt(index);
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
        if (!_dragging || _ghost is null) return;
        var now = Now;
        var dt = Math.Clamp(now - _lastFrame, 0, 0.05);
        _lastFrame = now;

        // The lift: it rises a touch and its shadow comes in
        var lift = Motion.IsEnabled ? OutQuart((now - _liftAt) / LiftSeconds) : 1;
        var scale = 1 + (LiftScale - 1) * lift;
        _ghost.RenderTransform = new ScaleTransform(scale, scale);
        if (_shadow is not null) _shadow.Opacity = lift;

        // Near an edge of the list, it scrolls, faster the closer the pointer gets
        if (_scroller.TranslatePoint(default, _area) is { } s)
        {
            var fromTop = _pointer.Y - s.Y;
            var fromBottom = s.Y + _scroller.Bounds.Height - _pointer.Y;
            var speed = fromTop < EdgeZone ? -MostScroll * Math.Pow(1 - Math.Max(0, fromTop) / EdgeZone, 2)
                : fromBottom < EdgeZone ? MostScroll * Math.Pow(1 - Math.Max(0, fromBottom) / EdgeZone, 2) : 0;
            if (speed != 0)
            {
                var most = Math.Max(0, _scroller.Extent.Height - _scroller.Viewport.Height);
                var y = Math.Clamp(_scroller.Offset.Y + speed * dt, 0, most);
                if (Math.Abs(y - _scroller.Offset.Y) > 0.1)
                {
                    _scroller.Offset = new Vector(_scroller.Offset.X, y);
                    Follow();
                }
            }
        }

        // Held over a closed category: it opens, and the row can be placed in it
        if (_springing is { DataContext: InstanceGroupViewModel spring } && now - _springFrom >= SpringOpenSeconds)
        {
            _springing = null;
            spring.SetOpen(true);
            _targetIndex = int.MinValue; // look again once it's open
            Dispatcher.UIThread.Post(Follow, DispatcherPriority.Render);
        }

        RequestFrame();
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (!_dragging || e.Key != Key.Escape) return;
        e.Handled = true;
        Finish(cancel: true);
    }

    // ------------------------------------------------------------------ letting go

    private void Finish(bool cancel)
    {
        if (!_dragging) return;
        _dragging = false;
        _area.ClearValue(InputElement.CursorProperty);
        _top?.RemoveHandler(InputElement.KeyDownEvent, OnKey);

        // This drag's own state: what follows (the landing) uses only these, so the next drag can start at once
        var ghost = _ghost;
        var shadow = _shadow;
        var grab = _grab;
        var instance = _instance;
        var row = _container;
        var category = _category;
        var wasOpen = _wasOpen;
        var source = _source;
        var target = cancel ? source : _target ?? source;
        var index = cancel ? -1 : _targetIndex;
        var page = _page();
        Reset();

        var views = Views();
        foreach (var view in views)
            if (view.DataContext is InstanceGroupViewModel g) g.IsDropTarget = false;
        if (ghost is null || source is null || target is null || page is null || (instance is null || row is null) && category is null)
        {
            // Nothing to land: everything goes back as it was
            if (ghost is not null) _layer.Children.Remove(ghost);
            foreach (var view in views) view.Stack?.EndDrag();
            if (source is not null) source.Place.IsGivenUp = false;
            if (category is not null) { category.IsLifted = false; category.IsOpen = wasOpen; }
            return;
        }

        if (category is not null) FinishCategory(ghost, shadow, category, wasOpen, source, target, index, page, views);
        else FinishInstance(ghost, shadow, grab, instance!, row!, source, target, index, page, views);
    }

    private void FinishInstance(Panel ghost, Border? shadow, Vector grab, InstanceViewModel instance, ListBoxItem row,
        InstanceGroupView source, InstanceGroupView target, int index, LibraryViewModel page, List<InstanceGroupView> views)
    {
        var toGroup = target.DataContext as InstanceGroupViewModel;
        if (toGroup is null || (ReferenceEquals(target, source) && index == -1) || index == int.MinValue)
        {
            // Back to its own place: that opens again, every other gap closes, and the picture glides home
            foreach (var view in views) if (!ReferenceEquals(view, source)) view.Stack?.ClearSlot();
            source.Stack?.ShowSlotAt(-1);
            Land(ghost, shadow, () => RowBox(row), () => source.Stack?.EndDrag(), handOver: () => row.Opacity = 1);
            return;
        }

        if (index == Into)
        {
            // Into a closed category: the picture shrinks into its header, then it's filed there, last (and the chevron pops)
            var tile = target.Header?.GetVisualDescendants().OfType<Control>().FirstOrDefault(b => b.Name == "Tile");
            var into = tile?.TranslatePoint(new Point(tile.Bounds.Width / 2, tile.Bounds.Height / 2), _area) ?? new Point(_ghostX, _pointer.Y);
            source.Stack?.ClearSlot();
            IntoHeader(ghost, grab, into, () =>
            {
                page.PlaceInstance(instance, toGroup, Into);
                source.Stack?.EndDrag();
            });
            return;
        }

        // Into an open part: put there at once (its row takes the gap's place, so nothing moves), then the picture
        // glides onto the new row and hands over to it
        page.PlaceInstance(instance, toGroup, index);
        foreach (var view in views) view.Stack?.EndDrag();
        AfterLayout(ghost, () =>
        {
            if (page.GroupOf(instance) is not { } now || ViewOf(Views(), now) is not { } part
                || part.Rows.ContainerFromItem(instance) is not ListBoxItem fresh) return false;
            fresh.Opacity = 0;
            Land(ghost, shadow, () => RowBox(fresh), () => { }, handOver: () => fresh.Opacity = 1);
            return true;
        });
    }

    private void FinishCategory(Panel ghost, Border? shadow, InstanceGroupViewModel category, bool wasOpen,
        InstanceGroupView source, InstanceGroupView target, int index, LibraryViewModel page, List<InstanceGroupView> views)
    {
        void PutDown()
        {
            category.IsLifted = false;
            category.IsOpen = wasOpen; // it unfolds where it's landed
        }

        if (ReferenceEquals(target, source) || index == int.MinValue || target.DataContext is not InstanceGroupViewModel run)
        {
            foreach (var view in views) view.Stack?.ClearSlot();
            source.Place.IsGivenUp = false;
            Land(ghost, shadow, () => HeaderBox(source), () => { foreach (var view in Views()) view.Stack?.EndDrag(); }, handOver: PutDown);
            return;
        }

        // Put there at once (it takes the gap's place), then the picture glides onto its header
        page.PlaceCategory(category, run, index);
        foreach (var view in views) view.Stack?.EndDrag();
        source.Place.IsGivenUp = false;
        AfterLayout(ghost, () =>
        {
            if (ViewOf(Views(), category) is not { } moved) return false;
            Land(ghost, shadow, () => HeaderBox(moved), () => { }, handOver: PutDown);
            return true;
        }, PutDown);
    }

    /// <summary>
    /// Once the page has laid out what was just moved, <paramref name="land"/> lands the picture (false: there's nothing
    /// to land on, and it just goes). A new drag meanwhile settles it at once.
    /// </summary>
    private void AfterLayout(Panel ghost, Func<bool> land, Action? otherwise = null)
    {
        var waiting = true;
        void Drop()
        {
            _layer.Children.Remove(ghost);
            otherwise?.Invoke();
        }
        _settle = () => { waiting = false; _settle = null; Drop(); };
        Dispatcher.UIThread.Post(() =>
        {
            if (!waiting) return; // already settled by a new drag
            _settle = null;
            if (!land()) Drop();
        }, DispatcherPriority.Loaded);
    }

    /// <summary>Where a row's picture belongs: its button's box (or the row's), in the area's coordinates.</summary>
    private Rect? RowBox(ListBoxItem row)
    {
        var host = HostOf(row);
        return host.TranslatePoint(default, _area) is { } at ? new Rect(at, host.Bounds.Size) : null;
    }

    /// <summary>Where a category's picture belongs: its header's button.</summary>
    private Rect? HeaderBox(InstanceGroupView view)
    {
        var host = view.Header?.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "Host");
        return host?.TranslatePoint(default, _area) is { } at ? new Rect(at, host.Bounds.Size) : null;
    }

    /// <summary>
    /// Glides the picture to where <paramref name="where"/> says (asked again every frame, as the rows around it settle),
    /// lowers it back down, then shows what it stood for and fades the picture out over it.
    /// </summary>
    private void Land(Panel ghost, Border? shadow, Func<Rect?> where, Action done, Action handOver)
    {
        var fromX = Canvas.GetLeft(ghost);
        var fromY = Canvas.GetTop(ghost);
        var fromScale = (ghost.RenderTransform as ScaleTransform)?.ScaleX ?? 1;
        var fromShadow = shadow?.Opacity ?? 0;
        var start = Now;
        var landSeconds = Motion.IsEnabled ? LandSeconds : 0;
        var handSeconds = Motion.IsEnabled ? HandOverSeconds : 0;
        var top = TopLevel.GetTopLevel(_area);

        var over = false;
        var handedOver = false;
        void HandOver()
        {
            if (handedOver) return;
            handedOver = true;
            handOver();
        }
        Action? complete = null;
        complete = () =>
        {
            if (over) return;
            over = true;
            if (ReferenceEquals(_settle, complete)) _settle = null;
            HandOver();
            _layer.Children.Remove(ghost);
            done();
        };
        _settle = complete;

        void Frame()
        {
            if (over) return;
            var t = landSeconds <= 0 ? 1 : (Now - start) / landSeconds;
            var e = OutQuart(t);
            if (where() is { } box)
            {
                Canvas.SetLeft(ghost, fromX + (box.X - fromX) * e);
                Canvas.SetTop(ghost, fromY + (box.Y - fromY) * e);
            }
            var scale = fromScale + (1 - fromScale) * e;
            ghost.RenderTransform = new ScaleTransform(scale, scale);
            if (shadow is not null) shadow.Opacity = fromShadow * (1 - e);
            if (t < 1)
            {
                if (top is null) { Frame(); return; }
                top.RequestAnimationFrame(_ => Frame());
                return;
            }
            // Landed: what it stood for comes back and the picture fades away on top of it
            HandOver();
            var fadeFrom = Now;
            void Fade()
            {
                if (over) return;
                var f = handSeconds <= 0 ? 1 : (Now - fadeFrom) / handSeconds;
                ghost.Opacity = 1 - Math.Clamp(f, 0, 1);
                if (f < 1 && top is not null) { top.RequestAnimationFrame(_ => Fade()); return; }
                complete();
            }
            Fade();
        }
        Frame();
    }

    /// <summary>The picture shrinks and fades into a closed category's header.</summary>
    private void IntoHeader(Panel ghost, Vector grab, Point into, Action done)
    {
        var fromX = Canvas.GetLeft(ghost);
        var fromY = Canvas.GetTop(ghost);
        // Shrinking about the point under the pointer, which travels to the header's chevron
        var origin = new Point(grab.X, grab.Y);
        ghost.RenderTransformOrigin = new RelativePoint(origin.X / Math.Max(1, ghost.Width), origin.Y / Math.Max(1, ghost.Height), RelativeUnit.Relative);
        var fromScale = (ghost.RenderTransform as ScaleTransform)?.ScaleX ?? 1;
        var start = Now;
        var seconds = Motion.IsEnabled ? IntoHeaderSeconds : 0;
        var top = TopLevel.GetTopLevel(_area);

        var over = false;
        Action? complete = null;
        complete = () =>
        {
            if (over) return;
            over = true;
            if (ReferenceEquals(_settle, complete)) _settle = null;
            _layer.Children.Remove(ghost);
            done();
        };
        _settle = complete;

        void Frame()
        {
            if (over) return;
            var t = seconds <= 0 ? 1 : (Now - start) / seconds;
            var e = OutQuart(t);
            Canvas.SetLeft(ghost, fromX + (into.X - origin.X - fromX) * e);
            Canvas.SetTop(ghost, fromY + (into.Y - origin.Y - fromY) * e);
            var scale = fromScale + (0.35 - fromScale) * e;
            ghost.RenderTransform = new ScaleTransform(scale, scale);
            ghost.Opacity = 1 - Math.Clamp(t * 1.3 - 0.3, 0, 1);
            if (t < 1 && top is not null) { top.RequestAnimationFrame(_ => Frame()); return; }
            complete();
        }
        Frame();
    }

    private void Reset()
    {
        _ghost = null;
        _shadow = null;
        _instance = null;
        _container = null;
        _category = null;
        _source = null;
        _target = null;
        _targetIndex = int.MinValue;
        _springing = null;
        _top = null;
    }
}
