using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Modal.UI.Controls;
using Modal.ViewModels.Pages;
using Modal.Views.Components;

namespace Modal.Views.Pages;

public partial class ScreenshotsView : UserControl
{
    private readonly ScrollViewer _scroller;
    private readonly Panel _ruler;
    private readonly Glide _glide;
    private readonly Action<Action> _run;
    private ScreenshotsViewModel? _page;
    private TopLevel? _top;

    public ScreenshotsView()
    {
        AvaloniaXamlLoader.Load(this);
        var area = this.FindControl<Panel>("Area")!;
        _scroller = this.FindControl<ScrollViewer>("ShotScroller")!;
        _ruler = this.FindControl<Panel>("Ruler")!;
        _glide = new Glide(area);
        _run = change => _glide.Run(change);
        ScreenshotDrag.Attach(area, _scroller, this.FindControl<Canvas>("DragLayer")!, this.FindControl<Control>("Shelf")!,
            this.FindControl<ItemsControl>("ShelfSpots")!, this.FindControl<Control>("Picked")!, _glide, () => DataContext as ScreenshotsViewModel);

        // The next page of screenshots arrives as the end of the grid comes into view.
        _scroller.ScrollChanged += (_, _) =>
        {
            if (DataContext is ScreenshotsViewModel { HasMore: true } vm
                && _scroller.Extent.Height - _scroller.Viewport.Height - _scroller.Offset.Y < 700)
                vm.LoadMore();
        };
        _ruler.SizeChanged += (_, _) => CountColumns();
    }

    /// <summary>Esc lets the picked ones go, wherever the focus is; what's over the page (a pop-up, the viewer) has it first.</summary>
    private void OnWindowKey(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || _page is not { HasSelection: true } page || page.IsCovered) return;
        page.ClearSelection();
        e.Handled = true;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Join(DataContext as ScreenshotsViewModel);
        _top = TopLevel.GetTopLevel(this);
        // (Even when a tooltip that's open has taken the key to close itself)
        _top?.AddHandler(KeyDownEvent, OnWindowKey, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Join(null);
        _top?.RemoveHandler(KeyDownEvent, OnWindowKey);
        _top = null;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (this.IsAttachedToVisualTree()) Join(DataContext as ScreenshotsViewModel);
    }

    /// <summary>The page's changes are animated here while this shows it (a new view is made each time the page opens).</summary>
    private void Join(ScreenshotsViewModel? page)
    {
        if (ReferenceEquals(page, _page)) return;
        if (_page is not null)
        {
            if (_page.Glider == _run) _page.Glider = null; // (the next view may be there already)
            _page.Made -= Show;
        }
        _page = page;
        if (page is null) return;
        page.Glider = _run;
        page.Made += Show;
        CountColumns();
    }

    private void CountColumns()
    {
        if (_page is not null && _ruler.Bounds.Width > 0) _page.Columns = TileGrid.ColumnsIn(_ruler.Bounds.Width);
    }

    /// <summary>A new category is on the board: it's brought into sight.</summary>
    private void Show(ScreenshotCategoryViewModel made) => Dispatcher.UIThread.Post(() =>
        this.GetVisualDescendants().OfType<ScreenshotCategoryView>().FirstOrDefault(v => ReferenceEquals(v.DataContext, made))?.BringIntoView(),
        DispatcherPriority.Loaded);
}
