using Avalonia;
using Avalonia.Media;

namespace Modal.UI.Controls;

/// <summary>
/// An icon that isn't one of Modal's: shapes on the 24×24 grid with a hover gesture and a click piece of their own, for
/// <see cref="NavIcon.Drawing"/>. Drawn in the row's colour at Modal's line weight, like every other icon. A hover or
/// click it says nothing about gets the same small hop or jump any icon does.
/// </summary>
public sealed class IconDrawing
{
    public enum Easing { Linear, In, Out, InOut, Spring }

    /// <summary>A value at a time, reached from the step before with an ease.</summary>
    public readonly record struct Step(double Seconds, double Value, Easing Ease);

    /// <summary>How a shape moves, by "x", "y", "turn", "scale", "scaleX", "scaleY", "opacity" and "draw" (how much of its line is there).</summary>
    public sealed record Moves(IReadOnlyDictionary<string, IReadOnlyList<Step>> Tracks);

    /// <summary>One shape: an SVG path, its opacity at rest, and the point it turns and grows about.</summary>
    public sealed record Shape(string Path, bool Solid, bool EvenOdd, double Opacity, Point Origin, Moves? Hover, Moves? Click);

    internal NavIcon.Gesture Hover { get; }
    internal NavIcon.Gesture Click { get; }

    /// <summary>How long its hover gesture and its click piece last.</summary>
    public double HoverSeconds => Hover.Seconds;
    public double ClickSeconds => Click.Seconds;

    /// <summary>(Throws on a path that can't be read.)</summary>
    public IconDrawing(IReadOnlyList<Shape> shapes)
    {
        // Parsed as paths, whose figures can each be drawn part of the way ("draw")
        var geometries = shapes.Select(s => PathGeometry.Parse((s.Solid && !s.EvenOdd ? "F1 " : "F0 ") + s.Path)).ToList();
        Hover = Build(shapes, geometries, s => s.Hover, NavIcon.HopSeconds, NavIcon.Hop);
        Click = Build(shapes, geometries, s => s.Click, NavIcon.JumpSeconds, NavIcon.Jump);
    }

    private static NavIcon.Gesture Build(IReadOnlyList<Shape> shapes, List<PathGeometry> geometries, Func<Shape, Moves?> which, double usualSeconds, Func<double, Matrix> usual)
    {
        var moving = shapes.Select(which).OfType<Moves>().SelectMany(m => m.Tracks.Values).ToList();
        var seconds = moving.Count == 0 ? usualSeconds : Math.Max(0.05, moving.Max(t => t[^1].Seconds));
        return new(seconds, shapes.Select((s, i) =>
        {
            var tracks = which(s)?.Tracks;
            Func<double, double>? Track(string name) => tracks is not null && tracks.TryGetValue(name, out var steps) ? t => At(steps, t) : null;
            var (x, y, turn, all, wide, tall) = (Track("x"), Track("y"), Track("turn"), Track("scale"), Track("scaleX"), Track("scaleY"));
            var draw = Track("draw");
            Matrix Placed(double t)
            {
                var size = all?.Invoke(t) ?? 1;
                return Matrix.CreateTranslation(-s.Origin.X, -s.Origin.Y)
                    * Matrix.CreateScale(size * (wide?.Invoke(t) ?? 1), size * (tall?.Invoke(t) ?? 1))
                    * Matrix.CreateRotation((turn?.Invoke(t) ?? 0) * Math.PI / 180)
                    * Matrix.CreateTranslation(s.Origin.X + (x?.Invoke(t) ?? 0), s.Origin.Y + (y?.Invoke(t) ?? 0));
            }
            return new NavIcon.Part(geometries[i], s.Solid, moving.Count == 0 ? usual : Placed, Track("opacity"))
            {
                Rest = s.Opacity,
                Drawn = draw,
                Figures = draw is null ? null : Figures(geometries[i]),
            };
        }).ToArray());
    }

    private static Geometry[] Figures(PathGeometry whole) =>
        whole.Figures is { } figures ? figures.Select(f => (Geometry)new PathGeometry { Figures = new PathFigures { f } }).ToArray() : Array.Empty<Geometry>();

    private static double At(IReadOnlyList<Step> steps, double t)
    {
        if (t <= steps[0].Seconds) return steps[0].Value;
        for (var i = 1; i < steps.Count; i++)
        {
            var (a, b) = (steps[i - 1], steps[i]);
            if (t >= b.Seconds) continue;
            var p = (t - a.Seconds) / (b.Seconds - a.Seconds);
            p = b.Ease switch
            {
                Easing.Linear => p,
                Easing.In => Ease.InCubic(p),
                Easing.Out => Ease.OutCubic(p),
                Easing.Spring => Ease.OutBack(p, 1.7),
                _ => Ease.InOutCubic(p),
            };
            return a.Value + (b.Value - a.Value) * p;
        }
        return steps[^1].Value;
    }
}
