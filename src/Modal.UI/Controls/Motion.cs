using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Modal.UI.Controls;

/// <summary>The clock and switch for the small animations controls draw themselves (check boxes, switches).</summary>
public static class Motion
{
    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    /// <summary>False (Reduce motion) jumps straight to the end of every change.</summary>
    public static bool IsEnabled { get; set; } = true;

    /// <summary>Seconds, for how far along an animation is.</summary>
    public static double Now => Clock.Elapsed.TotalSeconds;

    internal static Color Mix(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromArgb(
            (byte)Math.Round(a.A + (b.A - a.A) * t), (byte)Math.Round(a.R + (b.R - a.R) * t),
            (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));
    }

    internal static Color ColorOf(IBrush? brush, Color fallback) => brush is ISolidColorBrush solid
        ? Color.FromArgb((byte)Math.Round(solid.Color.A * solid.Opacity), solid.Color.R, solid.Color.G, solid.Color.B)
        : fallback;

    internal static Color WithAlpha(Color color, double alpha) =>
        Color.FromArgb((byte)Math.Round(Math.Clamp(alpha, 0, 1) * color.A), color.R, color.G, color.B);

    /// <summary>
    /// A tick (start, down to the corner, up to the end) drawn as far as <paramref name="progress"/> along it, so it
    /// can draw itself on and be rubbed out again. Points are in a box 1 wide, placed in <paramref name="box"/>.
    /// </summary>
    internal static Geometry Tick(Rect box, Point start, Point corner, Point end, double progress)
    {
        Point At(Point unit) => new(box.X + unit.X * box.Width, box.Y + unit.Y * box.Height);
        Point Lerp(Point a, Point b, double t) => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
        double Distance(Point a, Point b) => Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
        var (s, c, e) = (At(start), At(corner), At(end));
        var first = Distance(s, c);
        var drawn = progress * (first + Distance(c, e));

        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(s, false);
            if (drawn <= first)
            {
                g.LineTo(Lerp(s, c, drawn / first));
            }
            else
            {
                g.LineTo(c);
                g.LineTo(Lerp(c, e, (drawn - first) / Distance(c, e)));
            }
            g.EndFigure(false);
        }
        return geometry;
    }

    /// <summary>
    /// Asks for one more frame (while it's visible and the window isn't minimized); <paramref name="frame"/> redraws.
    /// </summary>
    internal static void NextFrame(Visual visual, ref bool requested, Action frame)
    {
        if (requested || !visual.IsEffectivelyVisible || !AnimationPause.MayContinue(visual)) return;
        if (TopLevel.GetTopLevel(visual) is not { } top) return;
        requested = true;
        top.RequestAnimationFrame(_ => frame());
    }
}

/// <summary>Easing curves (t from 0 to 1).</summary>
public static class Ease
{
    public static double OutCubic(double t) => 1 - Math.Pow(1 - t, 3);

    public static double OutQuart(double t) => 1 - Math.Pow(1 - t, 4);

    public static double InCubic(double t) => t * t * t;

    public static double InOutCubic(double t) => t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;

    /// <summary>Overshoots the end a little and settles back: <paramref name="overshoot"/> says how far.</summary>
    public static double OutBack(double t, double overshoot)
    {
        var c = overshoot + 1;
        return 1 + c * Math.Pow(t - 1, 3) + overshoot * Math.Pow(t - 1, 2);
    }
}

/// <summary>
/// A number on its way to a target. Retargeting starts from wherever it is at that moment, so a change of mind
/// halfway (clicking again mid-animation) turns smoothly instead of jumping.
/// </summary>
internal struct Tween
{
    private double _from, _to, _start, _delay, _duration;
    private Func<double, double>? _ease;

    public Tween(double value)
    {
        _from = _to = value;
        _start = _delay = _duration = 0;
        _ease = null;
    }

    public readonly double Target => _to;

    public void Snap(double value)
    {
        _from = _to = value;
        _duration = 0;
    }

    public void To(double target, double now, double seconds, Func<double, double> ease, double delay = 0)
    {
        _from = Value(now);
        _to = target;
        _start = now;
        _delay = delay;
        _duration = seconds;
        _ease = ease;
        if (seconds <= 0) _from = target;
    }

    public readonly double Value(double now)
    {
        if (_duration <= 0) return _to;
        var t = (now - _start - _delay) / _duration;
        if (t <= 0) return _from;
        if (t >= 1) return _to;
        return _from + (_to - _from) * _ease!(t);
    }

    public readonly bool IsRunning(double now) => _duration > 0 && now < _start + _delay + _duration;
}
