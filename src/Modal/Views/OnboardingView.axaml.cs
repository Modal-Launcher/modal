using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.VisualTree;
using Modal.ViewModels;

namespace Modal.Views;

public partial class OnboardingView : UserControl
{
    /// <summary>Narrower than this, the picture steps aside and the words take the whole window.</summary>
    private const double PictureFrom = 980;

    /// <summary>Lower than this, there's less space above and below the words.</summary>
    private const double LowWindow = 640;

    /// <summary>
    /// The working Modal beside the words is laid out at least this wide (Modal's smallest window, so every page has
    /// the room it's made for) and scaled down to its frame; in a frame wider than that it's simply life size.
    /// </summary>
    private const double DemoMinWidth = 960;

    private readonly Control? _demoFrame;
    private readonly ScrollViewer? _words;
    private OnboardingViewModel? _tour;

    public OnboardingView()
    {
        AvaloniaXamlLoader.Load(this);
        // → or Enter for Next, ← for Back (not while typing, signing in, choosing in a segmented control, or using
        // the working Modal).
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        _demoFrame = this.FindControl<Control>("DemoFrame");
        if (_demoFrame is not null) _demoFrame.SizeChanged += (_, e) => FitDemo(e.NewSize);
        _words = this.FindControl<ScrollViewer>("WordsScroll");
        if (_words is not null) _words.ScrollChanged += (_, _) => ShowLines();
    }

    private void FitDemo(Size frame)
    {
        if (this.FindControl<LayoutTransformControl>("DemoZoom") is not { } zoom || frame.Width <= 2) return;
        var scale = Math.Min(1, (frame.Width - 2) / DemoMinWidth); // (inside its 1 px edge)
        zoom.LayoutTransform = scale >= 1 ? null : new Avalonia.Media.ScaleTransform(scale, scale);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_tour is not null) _tour.PropertyChanged -= OnTourChanged;
        _tour = DataContext as OnboardingViewModel;
        if (_tour is not null) _tour.PropertyChanged += OnTourChanged;
        CoverDemo();
    }

    /// <summary>While the Terms lie over it, the working Modal can't be clicked or reached with Tab.</summary>
    private void CoverDemo()
    {
        if (_demoFrame is null) return;
        var covered = _tour is { IsTermsStep: true };
        _demoFrame.IsHitTestVisible = !covered;
        KeyboardNavigation.SetTabNavigation(_demoFrame, covered ? KeyboardNavigationMode.None : KeyboardNavigationMode.Continue);
    }

    private void OnTourChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(OnboardingViewModel.Index) or nameof(OnboardingViewModel.Import))) return;
        CoverDemo();
        // The button that was pressed is gone on this step (Agree and continue): the keys still work
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is null or TopLevel) Focus();
        }, Avalonia.Threading.DispatcherPriority.Loaded);
        Place();
        // Each step starts at its top, however far down the one before was scrolled
        if (_words is not null) _words.Offset = default;
        ShowLines();
    }

    /// <summary>
    /// The words start a fixed way down for the window's height (higher in a short window), the same on every step. In a
    /// low one everything around them moves closer, so the longest step still fits.
    /// </summary>
    private void Place()
    {
        var low = Bounds.Height < LowWindow;
        // What scrolls stays clear of the logo and the buttons
        var clear = _tour is { IsPrismStep: true } or { IsTermsStep: true } ? low ? 8 : 16 : 0;
        if (this.FindControl<Control>("Room") is { } room) room.Margin = new Thickness(0, clear);
        if (this.FindControl<Control>("Words") is { } words)
            words.Margin = new Thickness(64, (low ? 24 : Math.Clamp((Bounds.Height - 420) * 0.3, 40, 220)) - clear, 56, 0);
        if (this.FindControl<Control>("Brand") is { } brand) brand.Margin = new Thickness(64, low ? 24 : 40, 0, 0);
        if (this.FindControl<Control>("Ways") is { } ways) ways.Margin = new Thickness(48, low ? 8 : 0, 56, low ? 16 : 48);
    }

    /// <summary>A line where the list goes on above, and one where it goes on below.</summary>
    private void ShowLines()
    {
        if (_words is null || this.FindControl<Control>("LineAbove") is not { } above || this.FindControl<Control>("LineBelow") is not { } below) return;
        var isList = _tour is { IsPrismStep: true } or { IsTermsStep: true };
        above.IsVisible = isList && _words.Offset.Y > 0.5;
        below.IsVisible = isList && _words.Offset.Y + _words.Viewport.Height < _words.Extent.Height - 0.5;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Avalonia.Threading.Dispatcher.UIThread.Post(() => Focus(), Avalonia.Threading.DispatcherPriority.Loaded);
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (this.FindControl<Control>("Art") is not { } art || this.FindControl<Control>("Steps") is not { } steps) return;
        var narrow = e.NewSize.Width < PictureFrom;
        art.IsVisible = !narrow;
        if (this.FindControl<Control>("TermsLink") is { } link) link.IsVisible = narrow;
        Grid.SetColumnSpan(steps, narrow ? 2 : 1);
        steps.HorizontalAlignment = narrow ? Avalonia.Layout.HorizontalAlignment.Center : Avalonia.Layout.HorizontalAlignment.Left;
        Place();
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (DataContext is not OnboardingViewModel vm || vm.IsSigningIn) return;
        if (vm.IsTermsStep) this.FindControl<Components.TermsText>("TermsText")?.ScrollWith(e);
        if (e.Handled) return;
        if (e.Source is TextBox || (e.Source as Visual)?.FindAncestorOfType<ListBox>(includeSelf: true) is not null) return;
        if (_demoFrame is not null && e.Source is Visual source && _demoFrame.IsVisualAncestorOf(source)) return;
        // Picking from Prism Launcher's instances, Enter ticks one or presses Import, whichever has the focus
        if (e.Key == Key.Enter && vm.IsPrismStep && (e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) is not null) return;
        switch (e.Key)
        {
            // (On the Terms, Enter only presses the button that has the focus: nobody agrees by accident)
            case Key.Right or Key.Enter or Key.Escape when vm.MustAgree:
                break;
            case Key.Right or Key.Enter when vm.IsTourStep:
                vm.NextCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Left when vm.CanGoBack:
                vm.BackCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Escape when vm.IsTourStep:
                vm.SkipTourCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }
}
