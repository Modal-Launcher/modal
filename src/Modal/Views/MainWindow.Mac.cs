using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Modal.UI.Controls;

namespace Modal.Views;

/// <summary>
/// The window on a Mac: macOS's own red, yellow and green buttons at the top left in place of Modal's, with the sidebar's
/// logo below them, and closing it keeps Modal running in the Dock.
/// </summary>
public partial class MainWindow
{
    /// <summary>The room the window's buttons take above the logo.</summary>
    private const double MacButtonsHeight = 24;

    private double _brandHeight = double.NaN;

    /// <summary>Before the window opens. (tests/Modal.Smoke looks at the result on any system.)</summary>
    internal void UseMacChrome()
    {
        WindowDecorations = WindowDecorations.Full;
        if (_shell is not null) _shell.TitleBarContent = null;
        // The tour covers the window and has buttons of its own
        if (this.FindControl<Panel>("OnboardingLayer") is { } tour)
            foreach (var buttons in tour.Children.OfType<StackPanel>()) buttons.IsVisible = false;
        if (this.FindControl<Control>("OnboardingDragArea") is { } drag) drag.Margin = default;
        MakeRoomForMacButtons();
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty) MakeRoomForMacButtons();
            // Closed to the Dock: endless animations hold still, as when it's minimized
            else if (e.Property == IsVisibleProperty) AnimationPause.IsPaused = !IsVisible || WindowState == WindowState.Minimized;
        };
        Closing += OnMacClosing;
    }

    private void MakeRoomForMacButtons()
    {
        if (_shell?.FindControl<SquircleBorder>("BrandDragArea") is not { } brand) return;
        if (double.IsNaN(_brandHeight)) _brandHeight = brand.Height;
        // Full screen has no buttons (they come down with the menu bar)
        var room = WindowState == WindowState.FullScreen ? 0 : MacButtonsHeight;
        brand.Height = _brandHeight + room;
        brand.Padding = new Thickness(0, room, 0, 0);
    }

    /// <summary>The red button and ⌘W put the window away; Modal, its games and its servers go on until ⌘Q.</summary>
    private void OnMacClosing(object? sender, WindowClosingEventArgs e)
    {
        if (e.CloseReason != WindowCloseReason.WindowClosing) return;
        e.Cancel = true;
        if (WindowState != WindowState.FullScreen)
        {
            Hide();
            return;
        }
        // macOS keeps an empty black screen for a window hidden while it fills one: it leaves full screen first.
        WindowState = WindowState.Normal;
        DispatcherTimer.RunOnce(Hide, TimeSpan.FromSeconds(1));
    }

    /// <summary>Back from the Dock, in front.</summary>
    public void ShowFromDock()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }
}
