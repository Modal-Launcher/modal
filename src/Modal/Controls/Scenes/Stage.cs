using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;

namespace Modal.Controls.Scenes;

/// <summary>A place in a scene: x and y run along the floor (down to the right, down to the left), z is up.</summary>
public readonly record struct Spot(double X, double Y, double Z)
{
    public static Spot operator +(Spot a, Spot b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Spot operator -(Spot a, Spot b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Spot operator *(Spot a, double by) => new(a.X * by, a.Y * by, a.Z * by);

    /// <summary>Nearer to whoever looks: drawn later.</summary>
    public double Depth => X + Y + Z;

    public static Spot Mix(Spot a, Spot b, double t) => a + (b - a) * t;
}

/// <summary>How a block looks besides what it's made of.</summary>
internal readonly record struct Dress()
{
    /// <summary>Turned about its upright axis, in radians (a head looking around).</summary>
    public double Yaw { get; init; }

    /// <summary>Turned on the picture itself, in radians (a piece tumbling).</summary>
    public double Spin { get; init; }

    /// <summary>Lit up, 0 to 1.</summary>
    public double Light { get; init; }

    public double Fade { get; init; } = 1;

    /// <summary>A color over all of it, as strong as its alpha.</summary>
    public Color Wash { get; init; } = Colors.Transparent;
}

/// <summary>
/// One piece of a block that comes apart: how far it is from its place, and its size there. <c>Inside</c> colors the
/// sides that aren't the block's own outside, as strongly as its alpha.
/// </summary>
internal readonly record struct Bit(Spot Away, double Size = 1, double Spin = 0, double Yaw = 0, double Fade = 1, double Light = 0, Color Inside = default, Color Wash = default);

/// <summary>
/// What a scene draws on: a view from above at the logo's angle (30°), with the pieces every scene is put together from.
/// Made anew for every frame.
/// </summary>
internal sealed class Stage
{
    private static readonly double Cos30 = Math.Cos(Math.PI / 6);

    private readonly BlockScene _scene;

    public Stage(DrawingContext context, BlockScene scene, double width, double height)
    {
        (C, _scene, W, H) = (context, scene, width, height);
        Accent = Find("ModalAccentColor", "#5CC8FF");
        OnAccent = Find("ModalOnAccentBrush", "#04131D");
        Surface = Find("ModalRaisedBrush", "#161C24");
        Danger = Find("ModalDangerBrush", "#FF847D");
        Success = Find("ModalSuccessBrush", "#4ECA7A");
        Warning = Find("ModalWarningBrush", "#E1A01D");
        Muted = Find("ModalTextMutedBrush", "#848D9B");
        Line = Find("ModalBorderStrongBrush", "#3A424C");
        IsLight = scene.ActualThemeVariant == ThemeVariant.Light;
        Fit(1.75, 1.1);
    }

    public DrawingContext C { get; }
    public double W { get; }
    public double H { get; }

    /// <summary>Pixels to one unit along an upright edge.</summary>
    public double K { get; private set; }
    private double _x, _y;

    public Color Accent { get; }
    public Color OnAccent { get; }
    public Color Surface { get; }
    public Color Danger { get; }
    public Color Success { get; }
    public Color Warning { get; }
    public Color Muted { get; }
    public Color Line { get; }
    public bool IsLight { get; }

    private Color Find(string key, string otherwise) => _scene.TryFindResource(key, _scene.ActualThemeVariant, out var found)
        ? found switch { Color c => c, ISolidColorBrush b => b.Color, _ => Color.Parse(otherwise) } : Color.Parse(otherwise);

    /// <summary>
    /// Makes room: <paramref name="above"/> units over the floor's middle and <paramref name="below"/> under it fill the
    /// picture, as long as the spots furthest to the side fit too (<paramref name="across"/> is their x less their y).
    /// </summary>
    public void Fit(double above, double below, double across = 0, double shift = 0)
    {
        const double edge = 4;
        K = (H - 2 * edge) / (above + below);
        if (across > 0) K = Math.Min(K, (W - 2 * edge) / (2 * across * Cos30));
        _x = W / 2 + shift * K;
        _y = H / 2 + (above - below) / 2 * K;
    }

    /// <summary>Where a spot is in the picture.</summary>
    public Point P(Spot s) => new(_x + (s.X - s.Y) * Cos30 * K, _y + ((s.X + s.Y) * 0.5 - s.Z) * K);
    public Point P(double x, double y, double z = 0) => P(new Spot(x, y, z));

    /// <summary>The spot on the floor under a point of the picture.</summary>
    public Spot Floor(Point p)
    {
        var a = (p.X - _x) / (Cos30 * K);
        var b = (p.Y - _y) / K * 2;
        return new Spot((a + b) / 2, (b - a) / 2, 0);
    }

    // ---- Shapes

    public static Geometry Shape(params Point[] corners) => Path(true, corners);

    public static Geometry Path(bool closed, params Point[] corners)
    {
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(corners[0], closed);
            foreach (var p in corners.AsSpan(1)) g.LineTo(p);
            g.EndFigure(closed);
        }
        return geometry;
    }

    public void Fill(Color color, params Point[] corners)
    {
        if (color.A > 0) C.DrawGeometry(new SolidColorBrush(color), null, Shape(corners));
    }

    public void Stroke(Color color, double width, params Point[] corners)
    {
        if (color.A > 0) C.DrawGeometry(null, new Pen(new SolidColorBrush(color), width, lineJoin: PenLineJoin.Round), Shape(corners));
    }

    public Point[] Square(Spot at, double half) => Square(at, half, half);

    public Point[] Square(Spot at, double halfX, double halfY) => new[]
    {
        P(at + new Spot(-halfX, -halfY, 0)), P(at + new Spot(halfX, -halfY, 0)), P(at + new Spot(halfX, halfY, 0)), P(at + new Spot(-halfX, halfY, 0)),
    };

    // ---- The floor

    /// <summary>
    /// A dashed square on the floor, like the sandbox's: where a block stands. <paramref name="lit"/> is the pointer (it
    /// brightens and its dashes march), <paramref name="there"/> how far it has come in.
    /// </summary>
    public void Plot(Spot at, double halfX, double halfY, Color color, double there = 1, double lit = 0, double march = 0, double fill = 0.05)
    {
        if (there <= 0) return;
        C.DrawGeometry(new SolidColorBrush(color.Faded(fill * there + 0.05 * lit)),
            new Pen(new SolidColorBrush(color.Faded((0.35 + 0.4 * lit) * there)), 1.2 + 0.3 * lit, new DashStyle(new double[] { 3, 3 }, -march)),
            Shape(Square(at, halfX, halfY)));
    }

    public void Plot(Spot at, double half, Color color, double there = 1, double lit = 0, double march = 0, double fill = 0.05) =>
        Plot(at, half, half, color, there, lit, march, fill);

    /// <summary>A pool of light on the floor, under what the pointer lifts.</summary>
    public void Pool(Spot at, double half, Color color, double strength)
    {
        if (strength <= 0.001) return;
        var glow = new RadialGradientBrush
        {
            GradientStops =
            {
                new GradientStop(color.Faded(0.32 * strength), 0),
                new GradientStop(color.Faded(0.1 * strength), 0.55),
                new GradientStop(color.Faded(0), 1),
            },
        };
        C.DrawEllipse(glow, null, P(at), half * Cos30 * K * 1.05, half * 0.5 * K * 1.05);
    }

    /// <summary>A block's shadow, smaller and lighter the higher it is.</summary>
    public void Shadow(Spot at, double half, double height, double strength = 1)
    {
        var size = half * Math.Max(0.3, 1 - height * 0.35);
        var dark = (IsLight ? 0.16 : 0.26) * strength * Math.Clamp(1 - height * 0.75, 0, 1);
        if (dark > 0.004) Fill(Colors.Black.Faded(dark), Square(at, size));
    }

    /// <summary>A ring going out from where something landed, <paramref name="t"/> from 0 to 1.</summary>
    public void Ripple(Spot at, double from, double to, Color color, double t)
    {
        if (t is <= 0 or >= 1) return;
        var half = Curve.Mix(from, to, Curve.OutCubic(t));
        Stroke(color.Faded(0.7 * (1 - t)), 2 * (1 - t) + 0.6, Square(at, half));
    }

    /// <summary>
    /// A hole in the floor with its two far walls, <paramref name="open"/> from 0 to 1. What goes down it is drawn
    /// inside <see cref="InHole"/>.
    /// </summary>
    public void Hole(Spot at, double half, double open, Color edge)
    {
        if (open <= 0.001) return;
        var h = half * open;
        const double deep = 0.55;
        var far = at + new Spot(-h, -h, 0);
        var (left, right, near) = (at + new Spot(-h, h, 0), at + new Spot(h, -h, 0), at + new Spot(h, h, 0));
        var down = new Spot(0, 0, -deep);
        var dark = IsLight ? Color.Parse("#2A3440") : Color.Parse("#05080B");
        using (C.PushGeometryClip(Shape(P(far), P(right), P(near), P(left))))
        {
            Fill(dark, P(far), P(right), P(near), P(left));
            Fill(edge.Faded(0.20), P(far), P(left), P(left + down), P(far + down));
            Fill(edge.Faded(0.11), P(far), P(right), P(right + down), P(far + down));
        }
        Stroke(edge.Faded(0.85), 1.4, P(far), P(right), P(near), P(left));
    }

    /// <summary>Draws only what's above the floor, or seen through the hole: the near edge hides the rest.</summary>
    public IDisposable InHole(Spot at, double half)
    {
        var (left, right, near) = (P(at + new Spot(-half, half, 0)), P(at + new Spot(half, -half, 0)), P(at + new Spot(half, half, 0)));
        return C.PushGeometryClip(Shape(new(left.X, -400), new(right.X, -400), right, near, left));
    }

    /// <summary>Draws only what's above the floor's line through <paramref name="at"/>: what comes up out of it.</summary>
    public IDisposable Behind(Spot at) =>
        C.PushGeometryClip(Shape(P(at + new Spot(-3, 0.06, 3.4)), P(at + new Spot(3, 0.06, 3.4)), P(at + new Spot(3, 0.06, 0)), P(at + new Spot(0.06, 0.06, 0)), P(at + new Spot(-3, 0.06, 0))));

    // ---- Blocks

    /// <summary>A block standing at <paramref name="at"/> (the middle of its underside).</summary>
    public void Block(BlockArt art, Spot at, double half) => Block(art, at, half, half, 2 * half, new Dress());

    public void Block(BlockArt art, Spot at, double half, Dress dress) => Block(art, at, half, half, 2 * half, dress);

    /// <summary>A block of any size: <paramref name="halfX"/> and <paramref name="halfY"/> each way, and as tall as said.</summary>
    public void Block(BlockArt art, Spot at, double halfX, double halfY, double tall, Dress dress)
    {
        if (dress.Fade <= 0.002 || halfX <= 0 || tall <= 0) return;
        using var fade = Faded(dress.Fade);
        using var spin = Turned(P(at + new Spot(0, 0, tall / 2)), dress.Spin);
        var (cos, sin) = (Math.Cos(dress.Yaw), Math.Sin(dress.Yaw));
        Point At(double x, double y, double z) => P(at + new Spot(x * cos - y * sin, x * sin + y * cos, z));
        var corners = new[] { (-halfX, halfY), (halfX, halfY), (halfX, -halfY), (-halfX, -halfY) };
        // Its sides: front (towards the viewer's left), right, back, left. Only the ones turned this way are drawn.
        for (var i = 0; i < 4; i++)
        {
            var (nx, ny) = i switch { 0 => (-sin, cos), 1 => (cos, sin), 2 => (sin, -cos), _ => (-cos, -sin) };
            if (nx + ny <= 0.004) continue;
            var (a, b) = (corners[i], corners[(i + 1) % 4]);
            var shade = Math.Clamp(nx / (nx + ny), 0, 1);
            Side(art.On(i), art.Left.Towards(art.Right, shade), 0.3 * shade, At(a.Item1, a.Item2, tall), At(b.Item1, b.Item2, tall), At(b.Item1, b.Item2, 0), At(a.Item1, a.Item2, 0), dress, 0.12);
        }
        Side(art.On(4), art.Top, art.IsHead ? 0 : -0.12, At(-halfX, -halfY, tall), At(halfX, -halfY, tall), At(halfX, halfY, tall), At(-halfX, halfY, tall), dress, 0.22);
        if (art.Over is { } over)
            Block(over, at - new Spot(0, 0, tall * 0.03), halfX * 1.07, halfY * 1.07, tall * 1.07, dress with { Fade = 1, Spin = 0 });
    }

    /// <summary>One side: its color, its picture shaded like it (negative: lit), then the light on it.</summary>
    private void Side(Bitmap? picture, Color color, double shade, Point topLeft, Point topRight, Point bottomRight, Point bottomLeft, Dress dress, double lit, Rect? part = null)
    {
        var shape = Shape(topLeft, topRight, bottomRight, bottomLeft);
        if (color.A > 0) C.DrawGeometry(new SolidColorBrush(color), new Pen(new SolidColorBrush(color), 0.5), shape);
        if (picture is not null)
        {
            const double u = BlockArt.Canvas;
            var from = part ?? new Rect(0, 0, 1, 1);
            var size = picture.PixelSize;
            var onto = new Matrix((topRight.X - topLeft.X) / u, (topRight.Y - topLeft.Y) / u, (bottomLeft.X - topLeft.X) / u, (bottomLeft.Y - topLeft.Y) / u, topLeft.X, topLeft.Y);
            using (C.PushTransform(onto))
            using (C.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality, EdgeMode = EdgeMode.Antialias }))
                C.DrawImage(picture, new Rect(from.X * size.Width, from.Y * size.Height, from.Width * size.Width, from.Height * size.Height), new Rect(0, 0, u, u));
            if (shade != 0 && color.A > 0) C.DrawGeometry(new SolidColorBrush(shade > 0 ? Colors.Black.Faded(shade) : Colors.White.Faded(-shade)), null, shape);
        }
        if (color.A == 0) return;
        if (dress.Wash.A > 0) C.DrawGeometry(new SolidColorBrush(dress.Wash), null, shape);
        if (dress.Light > 0.001) C.DrawGeometry(new SolidColorBrush(Colors.White.Faded(lit * dress.Light)), null, shape);
    }

    /// <summary>
    /// A block made of <paramref name="n"/>×<paramref name="n"/>×<paramref name="n"/> pieces, each wherever
    /// <paramref name="bit"/> says it is (null: it isn't there). Its picture is on the pieces, so it's whole when they
    /// are together.
    /// </summary>
    public void Pieces(BlockArt art, Spot at, double half, int n, Func<int, int, int, Bit?> bit)
    {
        var size = half / n;
        var list = new List<(double Depth, int X, int Y, int Z, Spot At, Bit Bit)>(n * n * n);
        for (var z = 0; z < n; z++)
        for (var y = 0; y < n; y++)
        for (var x = 0; x < n; x++)
        {
            if (bit(x, y, z) is not { } b || b.Size <= 0.01 || b.Fade <= 0.01) continue;
            var place = at + new Spot((2 * x - n + 1) * size, (2 * y - n + 1) * size, (2 * z + 1) * size) + b.Away;
            list.Add((place.Depth, x, y, z, place, b));
        }
        list.Sort((a, b) => a.Depth.CompareTo(b.Depth));
        foreach (var (_, x, y, z, place, b) in list) Piece(art, place, size * b.Size, n, x, y, z, b);
    }

    private void Piece(BlockArt art, Spot middle, double h, int n, int x, int y, int z, Bit bit)
    {
        using var fade = Faded(bit.Fade);
        using var spin = Turned(P(middle), bit.Spin);
        var (cos, sin) = (Math.Cos(bit.Yaw), Math.Sin(bit.Yaw));
        Point At(double dx, double dy, double dz) => P(middle + new Spot((dx * cos - dy * sin) * h, (dx * sin + dy * cos) * h, dz * h));
        var dress = new Dress { Light = bit.Light, Wash = bit.Wash };
        Color Inner(Color own, Color tone) => own.Shaded(0.16).Towards(Color.FromRgb(tone.R, tone.G, tone.B), bit.Inside.A / 255.0);
        var part = 1.0 / n;
        var up = (n - 1 - z) * part;
        // Sides that were on the inside have no picture, and are a little darker: that's where it broke.
        for (var i = 0; i < 4; i++)
        {
            var (nx, ny) = i switch { 0 => (-sin, cos), 1 => (cos, sin), 2 => (sin, -cos), _ => (-cos, -sin) };
            if (nx + ny <= 0.004) continue;
            var shade = Math.Clamp(nx / (nx + ny), 0, 1);
            var color = art.Left.Towards(art.Right, shade);
            var (ax, ay, bx, by, outside, from) = i switch
            {
                0 => (-1, 1, 1, 1, y == n - 1, x),
                1 => (1, 1, 1, -1, x == n - 1, n - 1 - y),
                2 => (1, -1, -1, -1, y == 0, n - 1 - x),
                _ => (-1, -1, -1, 1, x == 0, y),
            };
            Side(outside ? art.On(i) : null, outside ? color : Inner(color, bit.Inside.Shaded(0.3 * shade)), 0.3 * shade, At(ax, ay, 1), At(bx, by, 1), At(bx, by, -1), At(ax, ay, -1), dress, 0.12, new Rect(from * part, up, part, part));
        }
        var lid = z == n - 1;
        Side(lid ? art.On(4) : null, lid ? art.Top : Inner(art.Top, bit.Inside.Lit(0.2)), art.IsHead ? 0 : -0.12, At(-1, -1, 1), At(1, -1, 1), At(1, 1, 1), At(-1, 1, 1), dress, 0.22, new Rect(x * part, y * part, part, part));
    }

    /// <summary>
    /// Everything drawn while it's open, fainter as one: what's behind a block doesn't show through its near sides, as
    /// it would with each of them see-through (PushOpacity).
    /// </summary>
    public IDisposable? Faded(double there) => there >= 0.999 ? null
        : C.PushOpacityMask(new SolidColorBrush(Colors.White.Faded(Math.Max(0, there))), new Rect(-W, -H, 3 * W, 3 * H));

    private DrawingContext.PushedState? Turned(Point about, double angle) => angle == 0 ? null
        : C.PushTransform(Matrix.CreateTranslation(-about.X, -about.Y) * Matrix.CreateRotation(angle) * Matrix.CreateTranslation(about.X, about.Y));

    /// <summary>Only the edges of a block: where one will be, or was.</summary>
    public void Ghost(Spot at, double half, Color color, double there, double march = 0) => Ghost(at, half, half, 2 * half, color, there, march);

    public void Ghost(Spot at, double halfX, double halfY, double tall, Color color, double there, double march = 0)
    {
        if (there <= 0.002) return;
        var up = new Spot(0, 0, tall);
        var pen = new Pen(new SolidColorBrush(color.Faded(0.75 * there)), 1.3, new DashStyle(new double[] { 3, 3 }, -march));
        var (left, near, right, far) = (at + new Spot(-halfX, halfY, 0), at + new Spot(halfX, halfY, 0), at + new Spot(halfX, -halfY, 0), at + new Spot(-halfX, -halfY, 0));
        C.DrawGeometry(new SolidColorBrush(color.Faded(0.06 * there)), pen, Shape(P(far + up), P(right + up), P(right), P(near), P(left), P(left + up)));
        C.DrawGeometry(null, pen, Path(false, P(left + up), P(near + up), P(right + up)));
        C.DrawLine(pen, P(near + up), P(near));
    }

    /// <summary>A pane of glass, from one corner to the other and as tall as said.</summary>
    public void Glass(Spot from, Spot to, double tall, Color color, double there, double lit = 0)
    {
        if (there <= 0.002) return;
        var up = new Spot(0, 0, tall);
        C.DrawGeometry(new SolidColorBrush(color.Faded((0.10 + 0.22 * lit) * there)), new Pen(new SolidColorBrush(color.Faded((0.65 + 0.35 * lit) * there)), 1.4 + lit),
            Shape(P(from), P(to), P(to + up), P(from + up)));
    }

    /// <summary>Words lying on the floor, along the edge that runs down to the right. <paramref name="size"/> is in units.</summary>
    public void FloorText(string words, Spot at, Color color, double size)
    {
        if (words.Length == 0 || color.A == 0) return;
        var from = P(at);
        var text = new FormattedText(words, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold), 32, new SolidColorBrush(color));
        var by = size * K / 32 * 1.25;
        using (C.PushTransform(new Matrix(Cos30 * by, 0.5 * by, -Cos30 * by, 0.5 * by, from.X, from.Y)))
            C.DrawText(text, new Point(0, -4));
    }

    // ---- Lines and lights

    /// <summary>
    /// A light running along a line of spots, its tail behind it: from 0 (the start) to 1 (the end). Around a closed
    /// one it can go on past 1.
    /// </summary>
    public void Runner(IReadOnlyList<Spot> along, double head, double tail, Color color, double strength = 1, bool closed = true)
    {
        if (strength <= 0.01) return;
        const int pieces = 14;
        var points = along.Select(P).ToArray();
        for (var i = 0; i < pieces; i++)
        {
            var a = head - tail * (1 - (double)i / pieces);
            var b = head - tail * (1 - (double)(i + 1) / pieces);
            if (!closed && (b <= 0 || a >= 1)) continue;
            var s = (double)(i + 1) / pieces;
            var (from, to) = (Along(points, a, closed), Along(points, b, closed));
            C.DrawLine(new Pen(new SolidColorBrush(color.Faded(0.4 * s * strength)), 7 * s, lineCap: PenLineCap.Round), from, to);
            C.DrawLine(new Pen(new SolidColorBrush((IsLight ? color : Colors.White).Faded(s * strength)), 1 + 1.6 * s, lineCap: PenLineCap.Round), from, to);
        }
    }

    private static Point Along(Point[] line, double u, bool closed)
    {
        var sides = closed ? line.Length : line.Length - 1;
        u = closed ? u - Math.Floor(u) : Math.Clamp(u, 0, 1);
        u *= sides;
        var i = Math.Min((int)u, sides - 1);
        var (a, b) = (line[i], line[(i + 1) % line.Length]);
        return a + (b - a) * (u - i);
    }

    /// <summary>The corners of a square on the floor, for a light to run around.</summary>
    public static Spot[] Around(Spot at, double halfX, double halfY) => new[]
        { at + new Spot(-halfX, -halfY, 0), at + new Spot(halfX, -halfY, 0), at + new Spot(halfX, halfY, 0), at + new Spot(-halfX, halfY, 0) };

    /// <summary>A dashed line between two spots, drawn as far as <paramref name="there"/>.</summary>
    public void Dash(Spot from, Spot to, Color color, double there = 1, double march = 0, double width = 1.6)
    {
        if (there <= 0.002 || color.A == 0) return;
        C.DrawLine(new Pen(new SolidColorBrush(color), width, new DashStyle(new double[] { 3, 3 }, -march)), P(from), P(Spot.Mix(from, to, there)));
    }

    // ---- The badge

    /// <summary>
    /// The round badge stamped on a scene once it's done, its mark drawn on: a check or a cross.
    /// <paramref name="t"/> runs from 0 to 1 over about 0.65 seconds.
    /// </summary>
    public void Badge(Point at, Color color, Color ink, double t, bool cross = false, double radius = 15)
    {
        if (t <= 0) return;
        var pop = Curve.Phase(t, 0, 0.75);
        var mark = Curve.Phase(t, 0.3, 1);
        var scale = (0.85 + 0.15 * pop) * radius / 15;
        using (C.PushOpacity(pop))
        {
            C.DrawEllipse(new SolidColorBrush(color), new Pen(new SolidColorBrush(Surface), 3), at, 15 * scale, 15 * scale);
            if (mark <= 0) return;
            var pen = new Pen(new SolidColorBrush(ink), 2.4 * scale, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            if (cross)
            {
                Draw(pen, Curve.Phase(mark, 0, 0.5, Curve.Linear), at + new Point(-4.4, -4.4) * scale, at + new Point(4.4, 4.4) * scale);
                Draw(pen, Curve.Phase(mark, 0.5, 1, Curve.Linear), at + new Point(4.4, -4.4) * scale, at + new Point(-4.4, 4.4) * scale);
            }
            else Draw(pen, mark, at + new Point(-5.5, 0.2) * scale, at + new Point(-1.6, 4.1) * scale, at + new Point(5.8, -3.9) * scale);
        }
    }

    /// <summary>A line through some points, drawn as far as <paramref name="t"/> along it.</summary>
    public void Draw(IPen pen, double t, params Point[] through)
    {
        if (t <= 0.001) return;
        var lengths = through.Zip(through.Skip(1), (a, b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y))).ToArray();
        var left = lengths.Sum() * Math.Min(t, 1);
        var points = new List<Point> { through[0] };
        for (var i = 0; i < lengths.Length && left > 0; i++)
        {
            points.Add(left >= lengths[i] ? through[i + 1] : through[i] + (through[i + 1] - through[i]) * (left / lengths[i]));
            left -= lengths[i];
        }
        C.DrawGeometry(null, pen, Path(false, points.ToArray()));
    }
}
