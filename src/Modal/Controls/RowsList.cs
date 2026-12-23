using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;

namespace Modal.Controls;

/// <summary>
/// Rows inside something that scrolls. A very long list only makes the ones in view; any other makes them all, so what's
/// there to be read before saying yes is certain to be there.
/// </summary>
public sealed class RowsList : ItemsControl
{
    private const int MostAtOnce = 100;

    private static readonly FuncTemplate<Panel?> All = new(() => new StackPanel()), InView = new(() => new VirtualizingStackPanel());

    protected override Type StyleKeyOverride => typeof(ItemsControl);

    public RowsList() => ItemsPanel = All;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == ItemsSourceProperty)
        {
            var panel = change.NewValue is System.Collections.ICollection { Count: > MostAtOnce } ? InView : All;
            if (ItemsPanel != panel) ItemsPanel = panel;
        }
        base.OnPropertyChanged(change);
    }
}
