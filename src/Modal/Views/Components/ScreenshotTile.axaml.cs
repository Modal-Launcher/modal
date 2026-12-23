using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Modal.ViewModels.Pages;

namespace Modal.Views.Components;

/// <summary>A screenshot in a grid (see the .axaml). With Ctrl or Shift held, a click picks it instead of opening it.</summary>
public partial class ScreenshotTile : UserControl
{
    private KeyModifiers _held;

    public ScreenshotTile()
    {
        AvaloniaXamlLoader.Load(this);
        var host = this.FindControl<Button>("Host")!;
        host.AddHandler(PointerReleasedEvent, (_, e) => _held = e.KeyModifiers, RoutingStrategies.Tunnel);
        host.AddHandler(KeyDownEvent, (_, e) => _held = e.KeyModifiers, RoutingStrategies.Tunnel);
        host.AddHandler(KeyUpEvent, (_, e) => _held = e.KeyModifiers, RoutingStrategies.Tunnel);
        // Before its command runs: handled, it doesn't open
        host.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (!ReferenceEquals(e.Source, host) || (_held & (KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Meta)) == 0) return;
            e.Handled = true;
            (DataContext as ScreenshotItemViewModel)?.PickWith(range: _held.HasFlag(KeyModifiers.Shift));
        });
    }
}
