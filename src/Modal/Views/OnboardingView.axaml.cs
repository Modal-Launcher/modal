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

    public OnboardingView()
    {
        AvaloniaXamlLoader.Load(this);
        // → or Enter for Next, ← for Back (not while typing, signing in, choosing in a segmented control, or using
        // the working Modal).
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        _demoFrame = this.FindControl<Control>("DemoFrame");
        if (_demoFrame is not null) _demoFrame.SizeChanged += (_, e) => FitDemo(e.NewSize);
    }

    private void FitDemo(Size frame)
    {
        if (this.FindControl<LayoutTransformControl>("DemoZoom") is not { } zoom || frame.Width <= 2) return;
        var scale = Math.Min(1, (frame.Width - 2) / DemoMinWidth); // (inside its 1 px edge)
        zoom.LayoutTransform = scale >= 1 ? null : new Avalonia.Media.ScaleTransform(scale, scale);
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
        Grid.SetColumnSpan(steps, narrow ? 2 : 1);
        steps.HorizontalAlignment = narrow ? Avalonia.Layout.HorizontalAlignment.Center : Avalonia.Layout.HorizontalAlignment.Left;
        // The words start a fixed way down for the window's height (higher in a short window), the same on every step.
        // In a low one everything around them moves closer, so the longest step still fits.
        var low = e.NewSize.Height < LowWindow;
        if (this.FindControl<Control>("Words") is { } words)
            words.Margin = new Thickness(64, low ? 24 : Math.Clamp((e.NewSize.Height - 420) * 0.3, 40, 220), 56, 0);
        if (this.FindControl<Control>("Brand") is { } brand) brand.Margin = new Thickness(64, low ? 24 : 40, 0, 0);
        if (this.FindControl<Control>("Ways") is { } ways) ways.Margin = new Thickness(48, low ? 8 : 0, 56, low ? 16 : 48);
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (DataContext is not OnboardingViewModel vm || vm.IsSigningIn) return;
        if (e.Source is TextBox || (e.Source as Visual)?.FindAncestorOfType<ListBox>(includeSelf: true) is not null) return;
        if (_demoFrame is not null && e.Source is Visual source && _demoFrame.IsVisualAncestorOf(source)) return;
        switch (e.Key)
        {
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
