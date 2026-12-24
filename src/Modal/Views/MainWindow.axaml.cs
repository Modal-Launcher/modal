using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Modal.Services;
using Modal.UI.Controls;
using Modal.UI.Icons;
using Modal.ViewModels;

namespace Modal.Views;

public partial class MainWindow : Window
{
    // Sizes at 100%; the window grows with the interface size so pages keep the same room.
    private const double BaseWidth = 1200, BaseHeight = 780, BaseMinWidth = 900, BaseMinHeight = 560;

    private LucideIcon? _maximizeIcon;
    private LucideIcon? _onboardingMaximizeIcon;
    private Control? _zoomHost;
    private readonly LauncherShell? _shell;
    private bool _opened;
    private double _wheel;

    public MainWindow()
    {
        AvaloniaXamlLoader.Load(this);
        Modal.Styles.LayoutTokens.Follow(this);
        _maximizeIcon = this.FindControl<LucideIcon>("MaximizeIcon");
        _onboardingMaximizeIcon = this.FindControl<LucideIcon>("OnboardingMaximizeIcon");
        _zoomHost = this.FindControl<Control>("ZoomHost");
        _shell = this.FindControl<LauncherShell>("Shell");
        if (OperatingSystem.IsMacOS()) UseMacChrome();
        UpdateDragAreas();

        // Tunnel, so Ctrl + scroll zooms even over lists and pages that scroll themselves.
        AddHandler(PointerWheelChangedEvent, OnZoomWheel, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnZoomKey, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnFullScreenKey, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnModuleKey, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnPasteKey, RoutingStrategies.Bubble);
        UiScale.Changed += OnUiScaleChanged;
        OnUiScaleChanged();

        _trimTimer = new DispatcherTimer { Interval = DeactivatedTrimDelay };
        _trimTimer.Tick += (_, _) => TrimNow();

        // Clicks, keys and scrolling are "doing something": a few seconds after the last, what that left behind is
        // cleared (see CheckIdle). Any input at all, the pointer moving too, holds off giving pages back to Windows.
        AddHandler(PointerMovedEvent, (_, _) => NoteInput(acting: false), RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerPressedEvent, (_, _) => NoteInput(acting: true), RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerWheelChangedEvent, (_, _) => NoteInput(acting: true), RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, (_, _) => NoteInput(acting: true), RoutingStrategies.Tunnel, handledEventsToo: true);
        _idleTimer = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) => CheckIdle());
        _idleTimer.Start();

        AddHandler(PointerPressedEvent, OnPressedAnywhere, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    /// <summary>
    /// Clicking away from a text box leaves it, as everywhere else: its caret goes and the keyboard is free again.
    /// (Avalonia keeps the focus there when the click lands on something that can't take focus itself, like a page's
    /// background.) A click inside the box, or in a menu or list it opened, keeps it.
    /// </summary>
    private void OnPressedAnywhere(object? sender, PointerPressedEventArgs e)
    {
        if (FocusManager?.GetFocusedElement() is not Visual focused || focused.FindAncestorOfType<TextBox>(includeSelf: true) is not { } box
            || e.Source is not Visual target)
            return;
        if (target == box || box.IsVisualAncestorOf(target)
            || target.FindAncestorOfType<Avalonia.Controls.Primitives.OverlayPopupHost>(includeSelf: true) is not null)
            return;
        FocusManager.Focus(null); // (no element: nothing has the focus)
    }

    private readonly DispatcherTimer _idleTimer;
    private DateTime _lastInput = DateTime.UtcNow;
    private DateTime _lastAction = DateTime.UtcNow;
    private bool _settled;
    private bool _idleTidied;

    /// <summary>
    /// This long after the last click, key or scroll, what clicking around left behind is collected: pages and
    /// projects since left, pictures no longer shown. Short, so memory comes down while Modal is still being looked at.
    /// </summary>
    private static readonly TimeSpan SettleDelay = TimeSpan.FromSeconds(4);

    /// <summary>On screen but untouched this long, Modal also hands its unused pages back to Windows.</summary>
    private static readonly TimeSpan IdleTidyDelay = TimeSpan.FromSeconds(30);

    private void NoteInput(bool acting)
    {
        var now = DateTime.UtcNow;
        _lastInput = now;
        _idleTidied = false;
        if (!acting) return;
        _lastAction = now;
        _settled = false;
    }

    /// <summary>
    /// After clicking around, once things are quiet: the garbage it made is collected and the heap compacted, and
    /// decoded pictures not on screen are let go (nothing on screen is touched). Visible but untouched for longer, the
    /// pages Modal touched once go back to Windows too; the next click costs a few milliseconds more, once.
    /// </summary>
    private void CheckIdle()
    {
        if (WindowState == WindowState.Minimized) return;
        var now = DateTime.UtcNow;
        if (!_settled && now - _lastAction >= SettleDelay)
        {
            _settled = true;
            ReleaseHiddenPage();
            MemoryDiet.Settle();
        }
        if (!_idleTidied && now - _lastInput >= IdleTidyDelay)
        {
            _idleTidied = true;
            MemoryDiet.Tidy();
            MemoryDiet.TrimPages();
        }
    }

    // ------------------------------------------------------------ memory

    private void ReleaseHiddenPage() => _shell?.ReleaseHiddenPage();

    // While Modal is out of sight (minimized, or another window in front for a while, e.g. while playing), it gives back
    // the memory it can rebuild; it returns as needed when the window is used again.
    private static readonly TimeSpan MinimizedTrimDelay = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan DeactivatedTrimDelay = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan FollowUpDelay = TimeSpan.FromSeconds(60);

    /// <summary>Grown back this much since the last trim (background downloads finishing, a heap walk), trim again.</summary>
    private const long RegrowthAllowance = 8L * 1024 * 1024;

    private readonly DispatcherTimer _trimTimer;
    private bool _trimmed;
    private long _afterTrim;

    private void TrimNow()
    {
        if (!_trimmed)
        {
            ReleaseHiddenPage();
            MemoryDiet.Trim();
            _trimmed = true;
        }
        else if (MemoryDiet.Measure().PrivateWorkingSet > _afterTrim + RegrowthAllowance)
        {
            // Still out of sight, and something brought pages back in: hand them back again (nothing is dropped).
            MemoryDiet.TrimPages();
        }
        _afterTrim = MemoryDiet.Measure().PrivateWorkingSet;
        _trimTimer.Interval = FollowUpDelay;
    }

    private void ScheduleTrim(TimeSpan delay)
    {
        _trimmed = false;
        _trimTimer.Stop();
        _trimTimer.Interval = delay;
        _trimTimer.Start();
    }

    private void OnDeactivatedChanged(bool active)
    {
        if (active) _trimTimer.Stop();
        else if (WindowState != WindowState.Minimized) ScheduleTrim(DeactivatedTrimDelay);
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _opened = true;
        AutoHideTaskbar.Keep(this); // maximized isn't taken for full screen (the auto-hiding taskbar still comes up)
        FitToScreen();
    }

    /// <summary>Closing saves what's about to be saved, and asks first about edits only a button saves.</summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || DataContext is not MainWindowViewModel { CurrentPage: { } page } main) return;
        page.SaveNow();
        // Not when the PC shuts down or an update is going in, nor over a pop-up that has to stay up.
        if (e.CloseReason != WindowCloseReason.WindowClosing || !page.HasUnsavedChanges || main.Dialog is { Locks: true } && main.IsDialogOpen) return;
        e.Cancel = true;
        _ = AskThenCloseAsync(page);
    }

    private async System.Threading.Tasks.Task AskThenCloseAsync(PageViewModel page)
    {
        if (await page.DiscardChangesAsync()) Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        _idleTimer.Stop();
        _trimTimer.Stop();
        UiScale.Changed -= OnUiScaleChanged;
        base.OnClosed(e);
    }

    // ------------------------------------------------------------ interface size

    private void OnUiScaleChanged()
    {
        var scale = UiScale.Current;
        var (maxWidth, maxHeight) = WorkAreaSize();
        MinWidth = Math.Min(BaseMinWidth * scale, maxWidth);
        MinHeight = Math.Min(BaseMinHeight * scale, maxHeight);

        // Before the window opens this sets its starting size; afterwards zooming leaves the size to the player.
        if (_opened) return;
        Width = Math.Min(BaseWidth * scale, maxWidth);
        Height = Math.Min(BaseHeight * scale, maxHeight);
    }

    /// <summary>The usable screen area in window units, minus a small margin (unbounded if unknown).</summary>
    private (double Width, double Height) WorkAreaSize()
    {
        var screen = (_opened ? Screens.ScreenFromWindow(this) : null) ?? Screens.Primary;
        if (screen is null || screen.Scaling <= 0) return (double.PositiveInfinity, double.PositiveInfinity);
        return (screen.WorkingArea.Width / screen.Scaling - 16, screen.WorkingArea.Height / screen.Scaling - 16);
    }

    private void OnZoomWheel(object? sender, PointerWheelEventArgs e)
    {
        if (!CommandKey.IsHeld(e.KeyModifiers)) return;
        e.Handled = true;

        // Precision touchpads send many small deltas; step once per notch's worth.
        _wheel += e.Delta.Y;
        var steps = (int)_wheel;
        if (steps == 0) return;
        _wheel -= steps;
        UiScale.StepBy(steps);
    }

    /// <summary>What the window was before F11 made it full screen, to go back to.</summary>
    private WindowState _beforeFullScreen = WindowState.Normal;

    // F11: full screen and back, as in a browser.
    private void OnFullScreenKey(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.F11 || e.KeyModifiers != KeyModifiers.None) return;
        e.Handled = true;
        ToggleFullScreen();
    }

    public void ToggleFullScreen()
    {
        if (WindowState == WindowState.FullScreen)
        {
            WindowState = _beforeFullScreen;
        }
        else
        {
            _beforeFullScreen = WindowState == WindowState.Minimized ? WindowState.Normal : WindowState;
            WindowState = WindowState.FullScreen;
        }
    }

    /// <summary>Ctrl+Shift and a key one of the modules uses ("menus"), but never while a window of Modal's is asking something.</summary>
    private void OnModuleKey(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != (CommandKey.Modifier | KeyModifiers.Shift) || Services.AppServices.Current is not { } services) return;
        if (services.Dialogs.Current is null && services.Modules.TryShortcut(e.Key)) e.Handled = true;
    }

    /// <summary>Ctrl+V anywhere but in a text box, with a friend's link copied: their instance is shown, as if the link was clicked.</summary>
    private async void OnPasteKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.V || e.KeyModifiers is not (KeyModifiers.Control or KeyModifiers.Meta) || Services.AppServices.Current is not { } services) return;
        if (services.Dialogs.Current is null && await services.SharedMods.CopiedCodeAsync() is { } code && services.Dialogs.Current is null)
            (DataContext as ViewModels.MainWindowViewModel)?.OpenLink(Services.ModalLink.ForMods(code));
    }

    private void OnZoomKey(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != CommandKey.Modifier) return;
        switch (e.Key)
        {
            case Key.OemPlus or Key.Add:
                UiScale.StepBy(1);
                break;
            case Key.OemMinus or Key.Subtract:
                UiScale.StepBy(-1);
                break;
            case Key.D0 or Key.NumPad0:
                UiScale.Set(null);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    /// <summary>
    /// The default size is larger than some laptop screens (e.g. 1366×768 or 150% scaling), which would leave
    /// the bottom of every page below the taskbar. Shrink and re-centre the window to the screen's work area.
    /// </summary>
    private void FitToScreen()
    {
        if (Screens.ScreenFromWindow(this) is not { } screen || WindowState != WindowState.Normal) return;
        var scale = screen.Scaling;
        var area = screen.WorkingArea;
        var maxWidth = area.Width / scale - 16;
        var maxHeight = area.Height / scale - 16;
        if (Width <= maxWidth && Height <= maxHeight) return;

        MinWidth = Math.Min(MinWidth, maxWidth);
        MinHeight = Math.Min(MinHeight, maxHeight);
        Width = Math.Min(Width, maxWidth);
        Height = Math.Min(Height, maxHeight);
        Position = new PixelPoint(
            area.X + (int)((area.Width - Width * scale) / 2),
            area.Y + (int)((area.Height - Height * scale) / 2));
    }

    // Window chrome is pure view behaviour, so it lives here rather than in a view model.

    private void OnMinimize(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    // (From full screen, the button leaves it.)
    private void OnMaximize(object? sender, RoutedEventArgs e)
        => WindowState = WindowState is WindowState.Maximized or WindowState.FullScreen ? WindowState.Normal : WindowState.Maximized;

    private void OnClose(object? sender, RoutedEventArgs e) => Close();

    /// <summary>
    /// The top of the window drags it: Modal's brand and the strip over the page, and the tour's top strip. Full screen
    /// has no title bar to drag (dragging, or double-clicking, the top would put the window back), so then nothing does.
    /// </summary>
    private void UpdateDragAreas()
    {
        var areas = (_shell?.DragAreas ?? Enumerable.Empty<Control>()).Append(this.FindControl<Control>("OnboardingDragArea")).OfType<Control>();
        foreach (var area in areas)
        {
            if (WindowState == WindowState.FullScreen) area.ClearValue(Avalonia.Controls.Chrome.WindowDecorationProperties.ElementRoleProperty);
            else Avalonia.Controls.Chrome.WindowDecorationProperties.SetElementRole(area, WindowDecorationsElementRole.TitleBar);
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty)
        {
            var kind = WindowState is WindowState.Maximized or WindowState.FullScreen ? LucideIconKind.Copy : LucideIconKind.Square;
            if (_maximizeIcon is not null) _maximizeIcon.Kind = kind;
            if (_onboardingMaximizeIcon is not null) _onboardingMaximizeIcon.Kind = kind;
            UpdateDragAreas();
            // Minimized, nothing can be seen: endless animations (skeletons, spinners) hold still until it's back.
            AnimationPause.IsPaused = WindowState == WindowState.Minimized;
            if (WindowState == WindowState.Minimized) ScheduleTrim(MinimizedTrimDelay);
            else if (IsActive) _trimTimer.Stop();
        }
        if (change.Property == IsActiveProperty) OnDeactivatedChanged(IsActive);

        // A maximized window with a custom title bar extends past the screen edges by the resize border;
        // keep the content inside the visible area so nothing is cut off at the bottom or sides.
        // (Set outside the zoom so the margin isn't scaled with the interface.)
        if ((change.Property == OffScreenMarginProperty || change.Property == WindowStateProperty) && _zoomHost is not null)
            _zoomHost.Margin = WindowState == WindowState.Maximized ? OffScreenMargin : default;
    }
}
