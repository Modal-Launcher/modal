using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Modal.Controls;

public enum ChristmasArtKind
{
    /// <summary>A fir with a star on top and a few baubles, on a 100 × 100 square.</summary>
    Tree,

    /// <summary>A few firs on a hill with snow coming down, on a 200 × 120 strip: for an empty corner (the sidebar's).</summary>
    Woods,
}

/// <summary>
/// Christmas's drawings (see <see cref="Services.Christmas"/>), in code like Halloween's so they stay crisp at any size.
/// One color, the theme's (<see cref="Ink"/>), scaled to fit and centered.
/// </summary>
public sealed class ChristmasArt : Control
{
    public static readonly StyledProperty<ChristmasArtKind> KindProperty =
        AvaloniaProperty.Register<ChristmasArt, ChristmasArtKind>(nameof(Kind));

    public static readonly StyledProperty<IBrush?> InkProperty =
        AvaloniaProperty.Register<ChristmasArt, IBrush?>(nameof(Ink));

    /// <summary>
    /// A list this lies behind (the sidebar's pages). In a low window the drawing gets smaller to stay under its last row,
    /// and goes when there's hardly any room.
    /// </summary>
    public static readonly StyledProperty<ItemsControl?> UnderProperty =
        AvaloniaProperty.Register<ChristmasArt, ItemsControl?>(nameof(Under));

    private const double LeastHeight = 40;

    /// <summary>How much of the top the list's rows take.</summary>
    private double _taken;

    static ChristmasArt()
    {
        AffectsRender<ChristmasArt>(KindProperty, InkProperty);
    }

    public ChristmasArt()
    {
        LayoutUpdated += (_, _) => MakeRoom();
    }

    private void MakeRoom()
    {
        var taken = Under is { ItemCount: > 0 } list && list.ContainerFromIndex(list.ItemCount - 1) is { } last
            && last.TranslatePoint(new Point(0, last.Bounds.Height), this) is { } end
            ? Math.Clamp(end.Y + 8, 0, Bounds.Height) : 0;
        if (Math.Abs(taken - _taken) < 0.5) return;
        _taken = taken;
        InvalidateVisual();
    }

    public ItemsControl? Under
    {
        get => GetValue(UnderProperty);
        set => SetValue(UnderProperty, value);
    }

    public ChristmasArtKind Kind
    {
        get => GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    public IBrush? Ink
    {
        get => GetValue(InkProperty);
        set => SetValue(InkProperty, value);
    }

    /// <summary>A fir 20 wide and 30 tall, standing on (0, 0).</summary>
    private static readonly Geometry Fir = Geometry.Parse(
        "M0 -30 L4.6 -21.5 L2.8 -21.5 L7.4 -13 L5 -13 L10 -4 Q0 -2 -10 -4 L-5 -13 L-7.4 -13 L-2.8 -21.5 L-4.6 -21.5 Z M-1.4 -2.6 L1.4 -2.6 L1.4 0 L-1.4 0 Z");

    /// <summary>A star with four points, 1 from its middle to each.</summary>
    private static readonly Geometry Star = Geometry.Parse("M0 -1 Q0.16 -0.16 1 0 Q0.16 0.16 0 1 Q-0.16 0.16 -1 0 Q-0.16 -0.16 0 -1 Z");

    /// <summary>The tree's baubles, cut out of it.</summary>
    private static readonly Geometry TreeShape = new CombinedGeometry(GeometryCombineMode.Exclude,
        Geometry.Parse("M50 20 L64 43 L58 43 L72 65 L65 65 L82 88 Q50 95 18 88 L35 65 L28 65 L42 43 L36 43 Z M45 93 L55 93 L55 99 L45 99 Z"),
        new GeometryGroup
        {
            Children =
            {
                new EllipseGeometry(new Rect(47, 46, 9, 9)), new EllipseGeometry(new Rect(37, 63, 9, 9)),
                new EllipseGeometry(new Rect(58, 73, 9, 9)),
            },
        });

    /// <summary>The hill the firs stand on.</summary>
    private static readonly Geometry Hill = Geometry.Parse("M0 116 Q50 98 104 106 T200 108 L200 120 L0 120 Z");

    /// <summary>A snowflake's lines, 1 from its middle to each tip (also the Home easter egg's).</summary>
    internal static readonly Geometry Flake = MakeFlake();

    private static Geometry MakeFlake()
    {
        var flake = new StreamGeometry();
        using var ctx = flake.Open();
        Point At(double angle, double r) => new(Math.Cos(angle) * r, Math.Sin(angle) * r);
        void Line(Point from, Point to)
        {
            ctx.BeginFigure(from, isFilled: false);
            ctx.LineTo(to);
            ctx.EndFigure(isClosed: false);
        }
        for (var i = 0; i < 6; i++)
        {
            var a = Math.PI / 3 * i - Math.PI / 2;
            Line(default, At(a, 1));
            Line(At(a, 0.5), At(a - 0.42, 0.82));
            Line(At(a, 0.5), At(a + 0.42, 0.82));
        }
        return flake;
    }

    public override void Render(DrawingContext context)
    {
        if (Bounds.Width <= 0 || Bounds.Height <= 0) return;
        var (w, h) = Kind == ChristmasArtKind.Woods ? (200.0, 120.0) : (100.0, 100.0);
        var height = Bounds.Height - _taken;
        if (_taken > 0 && height < LeastHeight) return;
        var scale = Math.Min(Bounds.Width / w, height / h);
        var origin = new Point((Bounds.Width - w * scale) / 2, _taken + (height - h * scale) / 2);
        using var _ = context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(origin.X, origin.Y));
        var ink = Ink ?? Brushes.White;
        if (Kind == ChristmasArtKind.Woods) DrawWoods(context, ink);
        else
        {
            context.DrawGeometry(ink, null, TreeShape);
            DrawAt(context, ink, Star, 50, 11, 11);
        }
    }

    private static void DrawWoods(DrawingContext context, IBrush ink)
    {
        // The firs further back are fainter; the nearest one has the star
        foreach (var (x, y, size, strength) in new[] { (22.0, 110.0, 1.3, 0.55), (92, 107, 1.5, 0.55), (178, 110, 1.4, 0.55), (52, 108, 2.0, 1), (142, 109, 2.5, 1) })
            using (context.PushOpacity(strength))
                DrawAt(context, ink, Fir, x, y, size);
        DrawAt(context, ink, Star, 142, 27, 7);
        using (context.PushOpacity(0.55)) context.DrawGeometry(ink, null, Hill);
        foreach (var (x, y, r) in new[] { (12.0, 34.0, 1.5), (34, 12, 1.2), (50, 34, 1.1), (76, 22, 1.7), (100, 44, 1.4), (108, 10, 1.2), (118, 70, 1.1), (166, 14, 1.5), (174, 52, 1.2), (192, 34, 1.4), (18, 64, 1.1), (78, 66, 1.2) })
            context.DrawEllipse(ink, null, new Point(x, y), r, r);
    }

    private static void DrawAt(DrawingContext context, IBrush ink, Geometry shape, double x, double y, double size)
    {
        using var _ = context.PushTransform(Matrix.CreateScale(size, size) * Matrix.CreateTranslation(x, y));
        context.DrawGeometry(ink, null, shape);
    }
}
