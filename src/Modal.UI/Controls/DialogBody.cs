using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Metadata;
using Avalonia.VisualTree;

namespace Modal.UI.Controls;

/// <summary>
/// The middle of a pop-up whose title and buttons stay put (see <see cref="DialogScroll"/>): it scrolls when there's no
/// room for all of it, and then a line runs from one edge of the pop-up to the other where it goes under the title and
/// the buttons. When all of it fits there are no lines, as there's nothing to separate.
/// <para>
/// It goes in the space between the two (a DockPanel's last child, a Grid's star row), inside the pop-up's own margin:
/// <see cref="Side"/> is that margin, which it takes back so the lines and the scroll bar reach the edges.
/// </para>
/// </summary>
public sealed class DialogBody : Control
{
    public static readonly StyledProperty<Control?> BodyProperty = AvaloniaProperty.Register<DialogBody, Control?>(nameof(Body));
    public static readonly StyledProperty<double> SideProperty = AvaloniaProperty.Register<DialogBody, double>(nameof(Side), 32);
    public static readonly StyledProperty<double> GapProperty = AvaloniaProperty.Register<DialogBody, double>(nameof(Gap), 24);
    public static readonly StyledProperty<bool> IsUnderTitleProperty = AvaloniaProperty.Register<DialogBody, bool>(nameof(IsUnderTitle), true);
    public static readonly StyledProperty<bool> IsOverButtonsProperty = AvaloniaProperty.Register<DialogBody, bool>(nameof(IsOverButtons), true);

    private const double LineHeight = 1;

    /// <summary>How much of the gap is inside what scrolls when all of it fits, so a focus ring or a hover isn't cut off there.</summary>
    private const double Air = 8;

    private readonly Border _above = new() { Classes = { "divider" }, IsVisible = false };
    private readonly Border _below = new() { Classes = { "divider" }, IsVisible = false };
    private readonly Border _padding = new();
    private readonly ScrollViewer _scroll;

    static DialogBody()
    {
        AffectsMeasure<DialogBody>(BodyProperty, SideProperty, GapProperty, IsUnderTitleProperty, IsOverButtonsProperty);
    }

    public DialogBody()
    {
        _scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _padding,
        };
        foreach (var part in new Control[] { _scroll, _above, _below })
        {
            LogicalChildren.Add(part);
            VisualChildren.Add(part);
        }
        Margin = new Thickness(-Side, 0);
    }

    [Content]
    public Control? Body
    {
        get => GetValue(BodyProperty);
        set => SetValue(BodyProperty, value);
    }

    /// <summary>The pop-up's margin at its sides.</summary>
    public double Side
    {
        get => GetValue(SideProperty);
        set => SetValue(SideProperty, value);
    }

    /// <summary>The space between it and what's above and below. With a line there's as much on either side of the line.</summary>
    public double Gap
    {
        get => GetValue(GapProperty);
        set => SetValue(GapProperty, value);
    }

    /// <summary>False: nothing stays put above it, so it starts at the pop-up's top, with no line there.</summary>
    public bool IsUnderTitle
    {
        get => GetValue(IsUnderTitleProperty);
        set => SetValue(IsUnderTitleProperty, value);
    }

    /// <summary>False: nothing stays put below it, so it runs to the pop-up's bottom, with no line there.</summary>
    public bool IsOverButtons
    {
        get => GetValue(IsOverButtonsProperty);
        set => SetValue(IsOverButtonsProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BodyProperty) _padding.Child = Body;
        else if (change.Property == SideProperty) Margin = new Thickness(-Side, 0);
    }

    private double Above(bool scrolls) => IsUnderTitle ? Gap + (scrolls ? LineHeight : -Air) : 0;
    private double Below(bool scrolls) => IsOverButtons ? Gap + (scrolls ? LineHeight : -Air) : 0;

    protected override Size MeasureOverride(Size availableSize)
    {
        // A second look when measuring it with other padding turned up content that had grown meanwhile
        var size = Fit(availableSize, out var settled);
        return settled ? size : Fit(availableSize, out _);
    }

    private Size Fit(Size availableSize, out bool settled)
    {
        // How tall it is by itself, whatever padding it has now: so whether it scrolls can't go back and forth
        _scroll.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        var content = _scroll.DesiredSize.Height - _padding.Padding.Top - _padding.Padding.Bottom;
        if (content <= 0 && IsUnderTitle && IsOverButtons)
        {
            // Nothing in it is shown, so there's only the space between the title and the buttons
            _above.IsVisible = _below.IsVisible = false;
            settled = true;
            return new Size(0, Gap);
        }
        var scrolls = content + 2 * Gap > availableSize.Height + 0.5;
        var padding = new Thickness(Side, !IsUnderTitle || scrolls ? Gap : Air, Side, !IsOverButtons || scrolls ? Gap : Air);
        settled = _padding.Padding == padding;
        if (!settled)
        {
            _padding.Padding = padding;
            for (Visual? above = _padding; above is not null && above != this; above = above.GetVisualParent())
                (above as Layoutable)?.InvalidateMeasure();
        }
        _above.IsVisible = scrolls && IsUnderTitle;
        _below.IsVisible = scrolls && IsOverButtons;
        _above.Measure(availableSize);
        _below.Measure(availableSize);

        var around = Above(scrolls) + Below(scrolls);
        _scroll.Measure(new Size(availableSize.Width, scrolls ? Math.Max(0, availableSize.Height - around) : double.PositiveInfinity));
        return new Size(_scroll.DesiredSize.Width, _scroll.DesiredSize.Height + around);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var scrolls = _above.IsVisible || _below.IsVisible;
        var top = Above(scrolls);
        var height = Math.Max(0, finalSize.Height - top - Below(scrolls));
        _scroll.Arrange(new Rect(0, top, finalSize.Width, height));
        _above.Arrange(new Rect(0, Math.Max(0, top - LineHeight), finalSize.Width, LineHeight));
        _below.Arrange(new Rect(0, top + height, finalSize.Width, LineHeight));
        return finalSize;
    }
}
