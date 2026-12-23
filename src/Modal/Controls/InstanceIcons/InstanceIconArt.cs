using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Modal.Core.Loaders;

namespace Modal.Controls.InstanceIcons;

/// <summary>The kinds of icon an instance without one of its own can have (Modal uses Letter).</summary>
public enum InstanceIconStyle
{
    Letter,
    Block,
    Items,
    Landscapes,
    Patterns,
}

/// <summary>
/// A default icon, ready to draw: flat shapes on a 64 × 64 canvas, or a small pixel picture. Modal draws all of these
/// itself, so there's nothing to download. Each one is made once and shared by everything showing it.
/// </summary>
public sealed class InstanceIconArt
{
    public const double Canvas = 64;

    public IReadOnlyList<(IImmutableBrush Brush, Geometry Shape)> Shapes { get; private init; } = Array.Empty<(IImmutableBrush, Geometry)>();
    public Bitmap? Pixels { get; private init; }

    /// <summary>Letter icons: the colour the instance's first letter is drawn in, over <see cref="Shapes"/>.</summary>
    public IImmutableBrush? LetterBrush { get; private init; }

    /// <summary>
    /// Letter icons' colours, by hue: the tiles are all as dark and as strong as each other, and so are the letters (OKLCH;
    /// the same numbers in RGB would make the green shout and the blue sink).
    /// </summary>
    private static readonly (Color Tile, Color Letter)[] LetterColours = new double[]
    {
        250, // blue
        195, // teal
        150, // green
        80, // amber
        48, // orange
        15, // rose
        295, // violet
        340, // pink
    }.Select(h => (Services.ThemePalette.FromOklch(0.38, 0.09, h), Services.ThemePalette.FromOklch(0.87, 0.075, h))).ToArray();

    /// <summary>Which one's in use: every icon on screen redraws when it changes.</summary>
    public static InstanceIconStyle Current
    {
        get => _current;
        set
        {
            if (_current == value) return;
            _current = value;
            CurrentChanged?.Invoke();
        }
    }

    private static InstanceIconStyle _current = InstanceIconStyle.Letter;

    public static event Action? CurrentChanged;

    private static readonly Dictionary<(InstanceIconStyle, string), InstanceIconArt> Cache = new();

    /// <summary>
    /// The icon for this seed (an instance's id, so renaming it doesn't change its icon). The block goes by loader
    /// instead; a letter icon's letter is drawn by whatever shows it (it changes with the name).
    /// </summary>
    public static InstanceIconArt For(InstanceIconStyle style, string seed, LoaderType loader)
    {
        var number = Hash(seed);
        var key = style switch
        {
            InstanceIconStyle.Letter => (number % LetterColours.Length).ToString(),
            InstanceIconStyle.Block => loader.ToString(),
            InstanceIconStyle.Items => (number % IconArtItems.Count).ToString(),
            _ => seed,
        };
        if (Cache.TryGetValue((style, key), out var art)) return art;
        art = style switch
        {
            InstanceIconStyle.Letter => Letter(LetterColours[number % LetterColours.Length]),
            InstanceIconStyle.Block => FromShapes(IconArtBlock.Draw(loader)),
            InstanceIconStyle.Items => FromPixels(IconArtItems.Rows((int)(number % IconArtItems.Count))),
            InstanceIconStyle.Landscapes => FromShapes(IconArtLandscapes.Draw(number)),
            _ => FromShapes(IconArtPatterns.Draw(number)),
        };
        Cache[(style, key)] = art;
        return art;
    }

    /// <summary>The same number on every PC and every run (FNV-1a), unlike a string's own hash code.</summary>
    private static uint Hash(string text)
    {
        var hash = 2166136261u;
        foreach (var c in text) hash = (hash ^ c) * 16777619u;
        return hash ^ (hash >> 15);
    }

    private static InstanceIconArt FromShapes(IconCanvas canvas) => new() { Shapes = canvas.Finish() };

    private static InstanceIconArt Letter((Color Tile, Color Letter) colours)
    {
        var canvas = new IconCanvas();
        canvas.Rect(colours.Tile, 0, 0, Canvas, Canvas);
        return new InstanceIconArt { Shapes = canvas.Finish(), LetterBrush = new ImmutableSolidColorBrush(colours.Letter) };
    }

    private static InstanceIconArt FromPixels(string[] rows)
    {
        var pixels = new byte[16 * 16 * 4];
        for (var y = 0; y < 16; y++)
        for (var x = 0; x < 16; x++)
        {
            var color = IconArtItems.Color(rows[y][x]);
            var at = (y * 16 + x) * 4;
            pixels[at] = (byte)(color.B * color.A / 255);
            pixels[at + 1] = (byte)(color.G * color.A / 255);
            pixels[at + 2] = (byte)(color.R * color.A / 255);
            pixels[at + 3] = color.A;
        }
        var bitmap = new WriteableBitmap(new PixelSize(16, 16), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var buffer = bitmap.Lock())
            for (var y = 0; y < 16; y++)
                System.Runtime.InteropServices.Marshal.Copy(pixels, y * 64, buffer.Address + y * buffer.RowBytes, 64);
        return new InstanceIconArt { Pixels = bitmap };
    }
}

/// <summary>Flat shapes, painted in order, each in one colour; runs of the same colour share one shape so an icon stays a few draw calls.</summary>
internal sealed class IconCanvas
{
    private readonly List<(Color Color, List<Point[]> Polygons)> _layers = new();

    /// <summary>A shape with any number of corners, on top of everything so far.</summary>
    public void Polygon(Color color, params Point[] points)
    {
        if (_layers.Count == 0 || _layers[^1].Color != color) _layers.Add((color, new List<Point[]>()));
        _layers[^1].Polygons.Add(points);
    }

    public void Rect(Color color, double x, double y, double w, double h) =>
        Polygon(color, new(x, y), new(x + w, y), new(x + w, y + h), new(x, y + h));

    public void Circle(Color color, double cx, double cy, double r) => Arc(color, cx, cy, r, 0, 360, closeToCentre: false);

    /// <summary>A slice of a circle, in degrees (0 is to the right, going clockwise).</summary>
    public void Arc(Color color, double cx, double cy, double r, double from, double to, bool closeToCentre = true)
    {
        var steps = Math.Max(6, (int)(Math.Abs(to - from) / 10));
        var points = new List<Point>(steps + 2);
        if (closeToCentre) points.Add(new Point(cx, cy));
        for (var i = 0; i <= steps; i++)
        {
            var a = (from + (to - from) * i / steps) * Math.PI / 180;
            points.Add(new Point(cx + r * Math.Cos(a), cy + r * Math.Sin(a)));
        }
        Polygon(color, points.ToArray());
    }

    public IReadOnlyList<(IImmutableBrush, Geometry)> Finish()
    {
        var shapes = new List<(IImmutableBrush, Geometry)>(_layers.Count);
        foreach (var (color, polygons) in _layers)
        {
            var geometry = new StreamGeometry();
            using (var context = geometry.Open())
            {
                context.SetFillRule(FillRule.NonZero);
                foreach (var polygon in polygons)
                {
                    context.BeginFigure(polygon[0], true);
                    for (var i = 1; i < polygon.Length; i++) context.LineTo(polygon[i]);
                    context.EndFigure(true);
                }
            }
            shapes.Add((new ImmutableSolidColorBrush(color), geometry));
        }
        return shapes;
    }

    public static Color C(string hex) => Avalonia.Media.Color.Parse(hex);
}
