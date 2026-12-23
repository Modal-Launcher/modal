using Avalonia;
using Avalonia.Controls;

namespace Modal.UI.Controls;

/// <summary>
/// Tiles of one size in rows: as many equal columns as fit (each at least <see cref="MinItemWidth"/> wide), every tile
/// with the same shape (<see cref="Ratio"/>). As the cells are all alike, where a tile goes depends only on its number,
/// so a loading state made of the same grid stands exactly where the pictures will.
/// <para>
/// Tiles can be dragged about in it: the ones lifted (<see cref="Lift"/>) leave their cells empty, or give them up when
/// a cell opens for them somewhere else in the grid (<see cref="Gap"/>). It only lays them out; what moves is animated
/// by who changes it (Glide).
/// </para>
/// </summary>
public sealed class TileGrid : Panel
{
    public static readonly StyledProperty<double> MinItemWidthProperty =
        AvaloniaProperty.Register<TileGrid, double>(nameof(MinItemWidth), 260);

    public static readonly StyledProperty<double> SpacingProperty =
        AvaloniaProperty.Register<TileGrid, double>(nameof(Spacing), 16);

    public static readonly StyledProperty<double> RatioProperty =
        AvaloniaProperty.Register<TileGrid, double>(nameof(Ratio), 16.0 / 9);

    private readonly HashSet<Control> _lifted = new();
    private readonly HashSet<Control> _over = new();
    private int _gap = -1, _limit;

    static TileGrid()
    {
        AffectsMeasure<TileGrid>(MinItemWidthProperty, SpacingProperty, RatioProperty);
    }

    public double MinItemWidth { get => GetValue(MinItemWidthProperty); set => SetValue(MinItemWidthProperty, value); }
    public double Spacing { get => GetValue(SpacingProperty); set => SetValue(SpacingProperty, value); }

    /// <summary>A tile's width over its height.</summary>
    public double Ratio { get => GetValue(RatioProperty); set => SetValue(RatioProperty, value); }

    /// <summary>How many columns of at least <paramref name="min"/> fit in <paramref name="width"/>.</summary>
    public static int ColumnsIn(double width, double min = 260, double spacing = 16) =>
        // (A hair over: a width that came from multiplying columns out again must give the same number back)
        double.IsInfinity(width) || double.IsNaN(width) ? 1 : Math.Max(1, (int)((width + spacing) / (min + spacing) + 0.001));

    // ------------------------------------------------------------------ dragging

    /// <summary>Tiles picked up to be dragged: they disappear, and their cells stay empty until <see cref="Gap"/> says otherwise.</summary>
    public void Lift(IEnumerable<Control> tiles)
    {
        foreach (var tile in tiles)
        {
            _lifted.Add(tile);
            tile.Opacity = 0;
        }
        InvalidateMeasure();
    }

    /// <summary>
    /// The cell kept open for what's being dragged, counted without the lifted tiles, which then give up their own cells.
    /// -1: none (the lifted ones' cells stay).
    /// </summary>
    public int Gap
    {
        get => _gap;
        set
        {
            if (_gap == value) return;
            _gap = value;
            InvalidateMeasure();
        }
    }

    /// <summary>
    /// The most cells it has while a gap is open (0: any number): when only some of the tiles there are show, the last
    /// one steps out for the gap instead of starting a new row.
    /// </summary>
    public int Limit
    {
        get => _limit;
        set
        {
            if (_limit == value) return;
            _limit = value;
            InvalidateMeasure();
        }
    }

    /// <summary>The drag is over: every tile shows in its own cell again.</summary>
    public void Drop()
    {
        foreach (var tile in _lifted) tile.Opacity = 1;
        _lifted.Clear();
        _gap = -1;
        _limit = 0;
        InvalidateMeasure();
    }

    /// <summary>The cell under a point of the grid (its own coordinates), counted along the rows; the nearest one to it outside them.</summary>
    public int CellAt(Point point)
    {
        var (columns, width, height) = Metrics(Bounds.Width);
        var column = Math.Clamp((int)Math.Floor((point.X + Spacing / 2) / (width + Spacing)), 0, columns - 1);
        var row = Math.Max(0, (int)Math.Floor((point.Y + Spacing / 2) / (height + Spacing)));
        return row * columns + column;
    }

    /// <summary>A cell's box, in the grid's coordinates.</summary>
    public Rect Cell(int index)
    {
        var (columns, width, height) = Metrics(Bounds.Width);
        return new Rect(index % columns * (width + Spacing), index / columns * (height + Spacing), width, height);
    }

    /// <summary>How many tiles it has without the lifted ones.</summary>
    public int Staying => Children.Count(c => c.IsVisible && !_lifted.Contains(c));

    /// <summary>The number of a tile's own cell (all of them counted).</summary>
    public int CellOf(Control tile) => Children.Where(c => c.IsVisible).TakeWhile(c => !ReferenceEquals(c, tile)).Count();

    // ------------------------------------------------------------------ layout

    private (int Columns, double Width, double Height) Metrics(double available)
    {
        if (double.IsInfinity(available)) return (1, MinItemWidth, MinItemWidth / Ratio);
        var columns = ColumnsIn(available, MinItemWidth, Spacing);
        var width = Math.Max(0, (available - Spacing * (columns - 1)) / columns);
        return (columns, width, width / Math.Max(0.01, Ratio));
    }

    /// <summary>Every visible tile with its cell's number, and how many cells there are.</summary>
    private (List<(Control Tile, int Cell)> Placed, int Cells) Flow()
    {
        var placed = new List<(Control, int)>(Children.Count);
        var cell = 0;
        foreach (var child in Children)
        {
            if (!child.IsVisible) continue;
            if (_gap >= 0)
            {
                if (cell == _gap) cell++;
                if (_lifted.Contains(child))
                {
                    placed.Add((child, _gap));
                    continue;
                }
            }
            placed.Add((child, cell++));
        }
        if (_gap >= cell) cell = _gap + 1;
        if (_gap >= 0 && _limit > 0) cell = Math.Min(cell, _limit);
        return (placed, cell);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var (columns, width, height) = Metrics(availableSize.Width);
        foreach (var child in Children) child.Measure(new Size(width, height));
        var rows = (Flow().Cells + columns - 1) / columns;
        return new Size(double.IsInfinity(availableSize.Width) ? width : availableSize.Width,
            rows == 0 ? 0 : rows * height + (rows - 1) * Spacing);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (columns, width, height) = Metrics(finalSize.Width);
        var (placed, cells) = Flow();
        foreach (var (tile, cell) in placed)
        {
            tile.Arrange(new Rect(cell % columns * (width + Spacing), cell / columns * (height + Spacing), width, height));
            if (_lifted.Contains(tile)) continue;
            if (cell >= cells && _over.Add(tile)) tile.Opacity = 0;
            else if (cell < cells && _over.Remove(tile)) tile.Opacity = 1;
        }
        return finalSize;
    }
}
