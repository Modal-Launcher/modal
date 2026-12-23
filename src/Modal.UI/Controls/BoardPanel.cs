using Avalonia;
using Avalonia.Controls;

namespace Modal.UI.Controls;

/// <summary>
/// Blocks in lines on a page of columns: each stands on a line, from a column, as many columns wide as it's given. A line
/// is as high as its tallest block, and all of them get that height. The columns are the same as a <see cref="TileGrid"/>
/// as wide as the board has, so tiles inside the blocks line up with those outside them.
/// </summary>
public sealed class BoardPanel : Panel
{
    public static readonly StyledProperty<int> ColumnsProperty =
        AvaloniaProperty.Register<BoardPanel, int>(nameof(Columns), 1);

    public static readonly StyledProperty<double> SpacingProperty =
        AvaloniaProperty.Register<BoardPanel, double>(nameof(Spacing), 16);

    public static readonly AttachedProperty<int> LineProperty =
        AvaloniaProperty.RegisterAttached<BoardPanel, Control, int>("Line");

    public static readonly AttachedProperty<int> ColumnProperty =
        AvaloniaProperty.RegisterAttached<BoardPanel, Control, int>("Column");

    public static readonly AttachedProperty<int> SpanProperty =
        AvaloniaProperty.RegisterAttached<BoardPanel, Control, int>("Span", 1);

    static BoardPanel()
    {
        AffectsMeasure<BoardPanel>(ColumnsProperty, SpacingProperty);
        AffectsParentMeasure<BoardPanel>(LineProperty, ColumnProperty, SpanProperty);
    }

    /// <summary>The page's columns.</summary>
    public int Columns { get => GetValue(ColumnsProperty); set => SetValue(ColumnsProperty, value); }
    public double Spacing { get => GetValue(SpacingProperty); set => SetValue(SpacingProperty, value); }

    public static int GetLine(Control c) => c.GetValue(LineProperty);
    public static void SetLine(Control c, int value) => c.SetValue(LineProperty, value);
    public static int GetColumn(Control c) => c.GetValue(ColumnProperty);
    public static void SetColumn(Control c, int value) => c.SetValue(ColumnProperty, value);
    public static int GetSpan(Control c) => c.GetValue(SpanProperty);
    public static void SetSpan(Control c, int value) => c.SetValue(SpanProperty, value);

    /// <summary>A column and the space after it.</summary>
    private double Step(double width) => (width + Spacing) / Math.Max(1, Columns);

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 800 : availableSize.Width;
        var step = Step(width);
        double height = 0;
        foreach (var line in Children.Where(c => c.IsVisible).GroupBy(GetLine))
        {
            double tallest = 0;
            foreach (var child in line)
            {
                child.Measure(new Size(Math.Max(0, GetSpan(child) * step - Spacing), double.PositiveInfinity));
                tallest = Math.Max(tallest, child.DesiredSize.Height);
            }
            height += tallest;
        }
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var step = Step(finalSize.Width);
        double y = 0;
        foreach (var line in Children.Where(c => c.IsVisible).GroupBy(GetLine).OrderBy(g => g.Key))
        {
            var tallest = line.Max(c => c.DesiredSize.Height);
            foreach (var child in line)
                child.Arrange(new Rect(GetColumn(child) * step, y, Math.Max(0, GetSpan(child) * step - Spacing), tallest));
            y += tallest;
        }
        return finalSize;
    }
}
