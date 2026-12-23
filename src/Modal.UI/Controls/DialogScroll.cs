using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;

namespace Modal.UI.Controls;

/// <summary>
/// What every pop-up is shown in: one that's taller than the window lets it be scrolls, so nothing in it can end up out
/// of reach, and one that's wider gets narrower. Pop-ups need nothing for that.
/// <para>
/// A long one is nicer with its title and buttons staying put: lay it out with a <see cref="DialogBody"/> in the middle
/// (a DockPanel's last child, or a Grid's star row). Down to <see cref="Least"/> it's that middle that scrolls, in a
/// window lower still all of it does. One that scrolls some other way (Settings) gives its own <c>ShrinksTo</c>.
/// </para>
/// </summary>
public sealed class DialogScroll : ScrollViewer
{
    public static readonly StyledProperty<object?> DialogProperty = AvaloniaProperty.Register<DialogScroll, object?>(nameof(Dialog));

    public static readonly AttachedProperty<double> ShrinksToProperty = AvaloniaProperty.RegisterAttached<DialogScroll, Control, double>("ShrinksTo", double.NaN);

    /// <summary>How low a pop-up with a <see cref="DialogBody"/> gets before all of it scrolls.</summary>
    private const double Least = 360;

    private readonly ContentControl _host = new();
    private Control? _view;

    public DialogScroll()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        Content = _host;
    }

    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    /// <summary>The pop-up open now (its view model).</summary>
    public object? Dialog
    {
        get => GetValue(DialogProperty);
        set => SetValue(DialogProperty, value);
    }

    public static double GetShrinksTo(Control view) => view.GetValue(ShrinksToProperty);
    public static void SetShrinksTo(Control view, double value) => view.SetValue(ShrinksToProperty, value);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != DialogProperty) return;
        _host.Content = change.NewValue;
        Offset = default; // each starts at its top
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        Fit(availableSize);
        var size = base.MeasureOverride(availableSize);
        // A new pop-up's view is only made while measuring: once more, now that there's one to fit
        return Fit(availableSize) ? base.MeasureOverride(availableSize) : size;
    }

    /// <summary>Tells the view how much room there is; true when that's news to it.</summary>
    private bool Fit(Size room)
    {
        if (_view is null || !_view.IsAttachedToVisualTree() || !this.IsVisualAncestorOf(_view))
            _view = _host.GetVisualDescendants().OfType<UserControl>().FirstOrDefault();
        if (_view is not { } view) return false;
        var width = room.Width;
        var least = GetShrinksTo(view);
        if (double.IsNaN(least) && view.GetLogicalDescendants().OfType<DialogBody>().Any()) least = Least;
        var height = double.IsNaN(least) ? double.PositiveInfinity : Math.Max(least, room.Height);
        if (view.MaxWidth == width && view.MaxHeight == height) return false;
        view.MaxWidth = width;
        view.MaxHeight = height;
        for (Visual? above = view; above is not null && above != this; above = above.GetVisualParent())
            (above as Avalonia.Layout.Layoutable)?.InvalidateMeasure();
        return true;
    }
}
