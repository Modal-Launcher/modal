using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Modal.ViewModels;

namespace Modal.Views;

/// <summary>
/// Modal itself, for one <see cref="MainWindowViewModel"/> (its DataContext): MainWindow shows the real one, and the
/// welcome tour a working one. The window's buttons and the tour go into <see cref="TitleBarContent"/> and
/// <see cref="Overlay"/>.
/// </summary>
public partial class LauncherShell : UserControl
{
    public static readonly StyledProperty<object?> TitleBarContentProperty =
        AvaloniaProperty.Register<LauncherShell, object?>(nameof(TitleBarContent));

    public static readonly StyledProperty<object?> OverlayProperty =
        AvaloniaProperty.Register<LauncherShell, object?>(nameof(Overlay));

    /// <summary>At the right of the strip along the top of the page (the window's buttons).</summary>
    public object? TitleBarContent { get => GetValue(TitleBarContentProperty); set => SetValue(TitleBarContentProperty, value); }

    /// <summary>Over the whole of Modal, under its dialogs (the welcome tour).</summary>
    public object? Overlay { get => GetValue(OverlayProperty); set => SetValue(OverlayProperty, value); }

    private readonly TransitioningContentControl? _pageHost;
    private DispatcherTimer? _releaseTimer;

    public LauncherShell()
    {
        AvaloniaXamlLoader.Load(this);
        // The narrow sidebar's names: one tip sliding from row to row
        _ = new Modal.Controls.SidebarTip(this.FindControl<Control>("Sidebar")!, this.FindControl<Canvas>("SidebarTipLayer")!,
            this.FindControl<Control>("SidebarTip")!, this.FindControl<Avalonia.Controls.Presenters.ContentPresenter>("SidebarTipText")!);
        if (this.FindControl<ListBox>("NavList") is { } nav)
        {
            Modal.Controls.NavDrag.Attach(nav, (from, to) => (DataContext as MainWindowViewModel)?.MoveNav(from, to));
            nav.AddHandler(PointerReleasedEvent, OnNavReleased, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        }

        // Any choice in the account menu (switch, sign out, add) closes it. The click event comes before the
        // button runs its command, and closing the menu first would cut the buttons off from their accounts
        // (their commands go blank), so the menu closes right after instead.
        var accountButton = this.FindControl<Button>("AccountButton");
        if (accountButton?.Flyout is Flyout { Content: Control menu } flyout)
            menu.AddHandler(Button.ClickEvent, (_, _) => Dispatcher.UIThread.Post(flyout.Hide));

        _pageHost = this.FindControl<TransitioningContentControl>("PageHost");
        if (_pageHost is not null)
            _pageHost.PropertyChanged += (_, e) =>
            {
                if (e.Property == ContentControl.ContentProperty) ScheduleRelease();
            };
        HideWhenFaded("LightboxLayer");
        HideWhenFaded("DialogLayer");
        WireSidebarResizer();
    }

    // ------------------------------------------------------------ Tab with a pop-up open

    private TopLevel? _top;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _top = TopLevel.GetTopLevel(this);
        _top?.AddHandler(KeyDownEvent, OnTab, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _top?.AddHandler(KeyDownEvent, OnEscape, Avalonia.Interactivity.RoutingStrategies.Bubble);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _top?.RemoveHandler(KeyDownEvent, OnTab);
        _top?.RemoveHandler(KeyDownEvent, OnEscape);
        _top = null;
    }

    /// <summary>
    /// Escape with nothing focused (a pressed Install button turns itself off, which takes its focus): the key then goes
    /// to the window and passes by the key bindings here, so an open pop-up is closed from here.
    /// </summary>
    private void OnEscape(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || e.Handled || !ReferenceEquals(e.Source, _top) || DataContext is not MainWindowViewModel { IsDialogOpen: true } vm) return;
        vm.DismissDialogCommand.Execute(null);
        e.Handled = true;
    }

    /// <summary>
    /// Tab goes into the pop-up that's open when the focus is still on the page behind it, and then goes round in it.
    /// A list or a menu that's open over it keeps its own keys.
    /// </summary>
    private void OnTab(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Tab || e.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Shift)) return;
        if (DataContext is not MainWindowViewModel { IsDialogOpen: true } vm || vm.Lightbox.IsOpen) return;
        if (this.FindControl<Control>("DialogCard") is not { } card) return;
        if (_top?.FocusManager?.GetFocusedElement() is Visual focused && focused != _top && (card.IsVisualAncestorOf(focused) || !this.IsVisualAncestorOf(focused))) return;
        var stops = card.GetVisualDescendants().OfType<InputElement>().Where(c => c is { Focusable: true, IsEffectivelyEnabled: true, IsEffectivelyVisible: true } && KeyboardNavigation.GetIsTabStop(c));
        if ((e.KeyModifiers == KeyModifiers.Shift ? stops.LastOrDefault() : stops.FirstOrDefault()) is not { } stop) return;
        stop.Focus(NavigationMethod.Tab);
        e.Handled = true;
    }

    // ------------------------------------------------------------ the Home easter egg

    /// <summary>Clicks on Home this close together count as one run of them.</summary>
    private static readonly TimeSpan HomeClickGap = TimeSpan.FromMilliseconds(700);

    /// <summary>Clicks in a run that play the egg.</summary>
    private const int HomeClicksForEgg = 7;

    private int _homeClicks;
    private DateTime _lastHomeClick;
    private Modal.Controls.HomeEgg? _egg;

    /// <summary>Counts clicks on Home (it's already open after the first, so nothing else answers them).</summary>
    private void OnNavReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left || DataContext is not MainWindowViewModel vm) return;
        if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is not NavItem item
            || !ReferenceEquals(item.Page, vm.Home))
        {
            _homeClicks = 0;
            return;
        }
        var now = DateTime.UtcNow;
        _homeClicks = now - _lastHomeClick <= HomeClickGap ? _homeClicks + 1 : 1;
        _lastHomeClick = now;
        if (_homeClicks < HomeClicksForEgg) return;
        _homeClicks = 0;
        PlayHomeEgg();
    }

    private void PlayHomeEgg()
    {
        if (_egg is not null || this.FindControl<Panel>("RootPanel") is not { } root) return;
        // Looked up for the theme on screen (a season's colors live in the theme's own dictionaries)
        Avalonia.Media.IBrush Brush(string key, Avalonia.Media.IBrush fallback) =>
            this.TryFindResource(key, ActualThemeVariant, out var value) && value is Avalonia.Media.IBrush brush ? brush : fallback;
        var accent = Brush("ModalAccentBrush", Avalonia.Media.Brushes.SteelBlue);
        var onAccent = Brush("ModalOnAccentBrush", Avalonia.Media.Brushes.Black);
        _egg = new Modal.Controls.HomeEgg(Services.SeasonalEvent.Now, this.FindControl<Control>("BrandLogo"), accent, onAccent) { ZIndex = 35 };
        _egg.Finished += () =>
        {
            root.Children.Remove(_egg);
            _egg = null;
        };
        root.Children.Add(_egg);
        Services.UsageLog.Note("egg", "home");
    }

    /// <summary>The parts of the strip along the top that drag the window (only MainWindow makes them do so).</summary>
    public IEnumerable<Control> DragAreas =>
        new[] { this.FindControl<Control>("BrandDragArea"), this.FindControl<Control>("TopDragArea") }.OfType<Control>();

    // ------------------------------------------------------------ sidebar width

    /// <summary>
    /// Dragging the sidebar's edge resizes it; the width is remembered when the drag ends, and a double-click puts it
    /// back. Positions are taken inside the interface-size zoom, so the edge follows the pointer at any size.
    /// </summary>
    private void WireSidebarResizer()
    {
        if (this.FindControl<Border>("SidebarResizer") is not { } resizer || this.FindControl<Panel>("RootPanel") is not { } root) return;
        double startX = 0, startWidth = 0;
        var dragging = false;
        resizer.PointerPressed += (_, e) =>
        {
            if (DataContext is not MainWindowViewModel vm || !e.GetCurrentPoint(resizer).Properties.IsLeftButtonPressed) return;
            dragging = true;
            startX = e.GetPosition(root).X;
            startWidth = vm.SidebarWidth;
            resizer.Classes.Add("dragging");
            e.Pointer.Capture(resizer);
            e.Handled = true;
        };
        resizer.PointerMoved += (_, e) =>
        {
            if (!dragging || DataContext is not MainWindowViewModel vm) return;
            // Narrow enough, and it snaps to icons only; dragged back out, it's a full sidebar again.
            vm.SidebarWidth = MainWindowViewModel.SidebarWidthFor(startWidth + e.GetPosition(root).X - startX);
        };
        void End(IPointer? pointer)
        {
            if (!dragging) return;
            dragging = false;
            resizer.Classes.Remove("dragging");
            pointer?.Capture(null);
            (DataContext as MainWindowViewModel)?.SaveSidebarWidth();
        }
        resizer.PointerReleased += (_, e) => End(e.Pointer);
        resizer.PointerCaptureLost += (_, _) => End(null);
        resizer.DoubleTapped += (_, _) =>
        {
            if (DataContext is not MainWindowViewModel vm) return;
            vm.SidebarWidth = MainWindowViewModel.DefaultSidebarWidth;
            vm.SaveSidebarWidth();
        };
    }

    /// <summary>
    /// The image viewer and dialog layers fade out by opacity, which leaves them (and whatever animates inside, like
    /// a loading skeleton) counted as visible and redrawn forever. Once a layer has faded out it's hidden for real.
    /// </summary>
    private void HideWhenFaded(string name)
    {
        if (this.FindControl<Panel>(name) is not { } layer) return;
        DispatcherTimer? hide = null;
        void Update()
        {
            if (layer.Classes.Contains("open"))
            {
                hide?.Stop();
                layer.IsVisible = true;
                return;
            }
            hide ??= new DispatcherTimer(TimeSpan.FromMilliseconds(350), DispatcherPriority.Background, (_, _) =>
            {
                hide!.Stop();
                if (!layer.Classes.Contains("open")) layer.IsVisible = false;
            });
            hide.Stop();
            hide.Start();
        }
        layer.Classes.CollectionChanged += (_, _) => Update();
        Update();
    }

    // ------------------------------------------------------------ memory

    /// <summary>
    /// The page host keeps the page it switched away from in a hidden slot, for its fade. Once the switch is over that
    /// whole page (its controls, pictures and drawing resources) would stay alive until the next switch, so it's let go.
    /// </summary>
    private void ScheduleRelease()
    {
        _releaseTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(450), DispatcherPriority.Background, (_, _) =>
        {
            _releaseTimer!.Stop();
            ReleaseHiddenPage();
        });
        _releaseTimer.Stop();
        _releaseTimer.Start();
    }

    public void ReleaseHiddenPage()
    {
        if (_pageHost is null) return;
        var current = _pageHost.Content;
        foreach (var presenter in _pageHost.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>())
        {
            if (presenter.TemplatedParent != _pageHost || presenter.Content is null || ReferenceEquals(presenter.Content, current)) continue;
            if (presenter.IsVisible && presenter.Opacity > 0.01) continue; // still fading out: next time
            presenter.Content = null;
        }
    }

    private void OnScrimPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm) vm.DismissDialogFromOutside();
    }
}
