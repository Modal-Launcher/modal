using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Modal.UI.Controls;

/// <summary>
/// The Modal mark: a light-blue rounded tile holding an isometric block. Drawn in code so it stays
/// crisp at every size, from the 16px taskbar icon to the installer's hero.
/// </summary>
public class ModalLogo : Control
{
    public static readonly StyledProperty<bool> ShowTileProperty =
        AvaloniaProperty.Register<ModalLogo, bool>(nameof(ShowTile), true);

    private static readonly IBrush TileBrush = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
        GradientStops =
        {
            new GradientStop(Color.Parse("#A5E4FF"), 0),
            new GradientStop(Color.Parse("#5CC8FF"), 0.55),
            new GradientStop(Color.Parse("#2FA8EE"), 1),
        },
    };

    private static readonly Geometry Tile = Squircle.Create(new Rect(0, 0, 100, 100), new CornerRadius(24));

    private static readonly IBrush TopFace = new SolidColorBrush(Color.Parse("#FFFFFF"));
    private static readonly IBrush LeftFace = new SolidColorBrush(Color.Parse("#D2EFFF"));
    private static readonly IBrush RightFace = new SolidColorBrush(Color.Parse("#0C3550"));

    private static readonly IBrush BareTopFace = new SolidColorBrush(Color.Parse("#A5E4FF"));
    private static readonly IBrush BareLeftFace = new SolidColorBrush(Color.Parse("#5CC8FF"));
    private static readonly IBrush BareRightFace = new SolidColorBrush(Color.Parse("#2389C9"));

    /// <summary>Halloween's mark: the same block on a pumpkin-orange tile, its shaded side a night purple.</summary>
    public static readonly StyledProperty<bool> IsHalloweenProperty =
        AvaloniaProperty.Register<ModalLogo, bool>(nameof(IsHalloween));

    private static readonly IBrush PumpkinTileBrush = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
        GradientStops =
        {
            new GradientStop(Color.Parse("#FFC47A"), 0),
            new GradientStop(Color.Parse("#FF8A2B"), 0.55),
            new GradientStop(Color.Parse("#E2580C"), 1),
        },
    };

    private static readonly IBrush PumpkinTopFace = new SolidColorBrush(Color.Parse("#FFF6EA"));
    private static readonly IBrush PumpkinLeftFace = new SolidColorBrush(Color.Parse("#FFD7AE"));
    private static readonly IBrush PumpkinRightFace = new SolidColorBrush(Color.Parse("#3A1650"));

    private static readonly IBrush PumpkinBareTopFace = new SolidColorBrush(Color.Parse("#FFC47A"));
    private static readonly IBrush PumpkinBareLeftFace = new SolidColorBrush(Color.Parse("#FF8A2B"));
    private static readonly IBrush PumpkinBareRightFace = new SolidColorBrush(Color.Parse("#C24E0A"));

    /// <summary>Christmas's mark: the block in snow on a berry-red tile, its shaded side evergreen.</summary>
    public static readonly StyledProperty<bool> IsChristmasProperty =
        AvaloniaProperty.Register<ModalLogo, bool>(nameof(IsChristmas));

    private static readonly IBrush BerryTileBrush = new SolidColorBrush(Color.Parse("#B8324A"));
    private static readonly IBrush BerryTopFace = new SolidColorBrush(Color.Parse("#FFFFFF"));
    private static readonly IBrush BerryLeftFace = new SolidColorBrush(Color.Parse("#F3D3D6"));
    private static readonly IBrush BerryRightFace = new SolidColorBrush(Color.Parse("#123A2B"));

    private static readonly IBrush BerryBareTopFace = new SolidColorBrush(Color.Parse("#F0A3AE"));
    private static readonly IBrush BerryBareLeftFace = new SolidColorBrush(Color.Parse("#D4536A"));
    private static readonly IBrush BerryBareRightFace = new SolidColorBrush(Color.Parse("#8E2338"));

    static ModalLogo()
    {
        AffectsRender<ModalLogo>(ShowTileProperty, IsHalloweenProperty, IsChristmasProperty);
    }

    public bool IsHalloween
    {
        get => GetValue(IsHalloweenProperty);
        set => SetValue(IsHalloweenProperty, value);
    }

    public bool IsChristmas
    {
        get => GetValue(IsChristmasProperty);
        set => SetValue(IsChristmasProperty, value);
    }

    /// <summary>When false only the block is drawn (in accent colours), for use on top of other surfaces.</summary>
    public bool ShowTile
    {
        get => GetValue(ShowTileProperty);
        set => SetValue(ShowTileProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var size = Math.Min(Bounds.Width, Bounds.Height);
        if (size <= 0) return;

        var origin = new Point((Bounds.Width - size) / 2, (Bounds.Height - size) / 2);
        using var _ = context.PushTransform(Matrix.CreateScale(size / 100, size / 100) * Matrix.CreateTranslation(origin.X, origin.Y));

        var halloween = IsHalloween;
        var christmas = IsChristmas && !halloween;
        if (ShowTile)
            context.DrawGeometry(halloween ? PumpkinTileBrush : christmas ? BerryTileBrush : TileBrush, null, Tile);

        // Isometric block centred in the tile.
        var r = ShowTile ? 27.0 : 40.0;
        var c = new Point(50, 51);
        var dx = r * 0.866;
        var top = new Point(c.X, c.Y - r);
        var upperRight = new Point(c.X + dx, c.Y - r / 2);
        var lowerRight = new Point(c.X + dx, c.Y + r / 2);
        var bottom = new Point(c.X, c.Y + r);
        var lowerLeft = new Point(c.X - dx, c.Y + r / 2);
        var upperLeft = new Point(c.X - dx, c.Y - r / 2);

        var (topFace, leftFace, rightFace) = (ShowTile, halloween) switch
        {
            (true, false) when christmas => (BerryTopFace, BerryLeftFace, BerryRightFace),
            (false, false) when christmas => (BerryBareTopFace, BerryBareLeftFace, BerryBareRightFace),
            (true, false) => (TopFace, LeftFace, RightFace),
            (false, false) => (BareTopFace, BareLeftFace, BareRightFace),
            (true, true) => (PumpkinTopFace, PumpkinLeftFace, PumpkinRightFace),
            (false, true) => (PumpkinBareTopFace, PumpkinBareLeftFace, PumpkinBareRightFace),
        };
        context.DrawGeometry(topFace, null, Polygon(top, upperRight, c, upperLeft));
        context.DrawGeometry(leftFace, null, Polygon(upperLeft, c, bottom, lowerLeft));
        context.DrawGeometry(rightFace, null, Polygon(c, upperRight, lowerRight, bottom));
    }

    private static Geometry Polygon(params Point[] points)
    {
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(points[0], isFilled: true);
            for (var i = 1; i < points.Length; i++) ctx.LineTo(points[i]);
            ctx.EndFigure(isClosed: true);
        }
        return geometry;
    }
}
