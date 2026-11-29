using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace Modal.UI.Controls;

/// <summary>What <see cref="UpdateGlyph"/> shows.</summary>
public enum UpdateGlyphState
{
    /// <summary>Getting it: a ring filling with <see cref="UpdateGlyph.Progress"/> around an arrow.</summary>
    Downloading,

    /// <summary>Got it: the ring closes, fills, and a tick draws itself on.</summary>
    Done,

    /// <summary>Putting it in: an arc going round.</summary>
    Working,
}

/// <summary>
/// The update's mark in the sidebar, drawn and animated in code. While downloading, an accent ring fills around an
/// arrow, gliding to each new percentage rather than jumping. When the download is done the ring closes, the accent
/// blooms in from the middle, the arrow gives way to a tick drawn on stroke by stroke, and a ring ripples out once.
/// Working (putting the update in) is an arc going round. Reduce motion (<see cref="Motion.IsEnabled"/>) shows each
/// state as it ends.
/// </summary>
public sealed class UpdateGlyph : Control
{
    public static readonly StyledProperty<UpdateGlyphState> StateProperty =
        AvaloniaProperty.Register<UpdateGlyph, UpdateGlyphState>(nameof(State));

    /// <summary>How far the download is, 0 to 1 (below 0: not known yet, the ring turns instead).</summary>
    public static readonly StyledProperty<double> ProgressProperty =
        AvaloniaProperty.Register<UpdateGlyph, double>(nameof(Progress), -1);

    public static readonly StyledProperty<IBrush?> AccentBrushProperty =
        AvaloniaProperty.Register<UpdateGlyph, IBrush?>(nameof(AccentBrush));

    /// <summary>The ring's empty part.</summary>
    public static readonly StyledProperty<IBrush?> TrackBrushProperty =
        AvaloniaProperty.Register<UpdateGlyph, IBrush?>(nameof(TrackBrush));

    /// <summary>The tick, on the accent.</summary>
    public static readonly StyledProperty<IBrush?> MarkBrushProperty =
        AvaloniaProperty.Register<UpdateGlyph, IBrush?>(nameof(MarkBrush));

    public UpdateGlyphState State { get => GetValue(StateProperty); set => SetValue(StateProperty, value); }
    public double Progress { get => GetValue(ProgressProperty); set => SetValue(ProgressProperty, value); }
    public IBrush? AccentBrush { get => GetValue(AccentBrushProperty); set => SetValue(AccentBrushProperty, value); }
    public IBrush? TrackBrush { get => GetValue(TrackBrushProperty); set => SetValue(TrackBrushProperty, value); }
    public IBrush? MarkBrush { get => GetValue(MarkBrushProperty); set => SetValue(MarkBrushProperty, value); }

    static UpdateGlyph()
    {
        AffectsRender<UpdateGlyph>(AccentBrushProperty, TrackBrushProperty, MarkBrushProperty);
    }

    // Seconds. Progress glides (downloads report in steps); the done sequence overlaps so it reads as one motion:
    // the ring closes, the fill blooms just before it's closed, the tick follows the fill, the ring ripples last.
    private const double Glide = 0.45, Close = 0.3, FillIn = 0.24, FillDelay = 0.18, MarkIn = 0.3, MarkDelay = 0.3;
    private const double Pop = 0.42, PopDelay = 0.26, Ripple = 0.7, RippleDelay = 0.34, ArrowOut = 0.16, SpinTurn = 1.1;

    private static readonly Color Accent = Color.Parse("#5CC8FF");

    /// <summary>Room around the ring for the ripple (drawn outside the bounds it would be clipped); give as much negative margin.</summary>
    public const double Bleed = 6;

    private Tween _ring = new(0), _fill = new(0), _check = new(0), _arrow = new(1), _pop = new(1), _ripple = new(1);
    private bool _rendered, _frameRequested;
    private double _spinStart = Motion.Now;

    private static readonly Point TickStart = new(0.27, 0.52), TickCorner = new(0.43, 0.67), TickEnd = new(0.73, 0.36);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != StateProperty && change.Property != ProgressProperty) return;
        Apply(_rendered && Motion.IsEnabled, Motion.Now);
        InvalidateVisual();
    }

    private void Apply(bool animate, double now)
    {
        if (State == UpdateGlyphState.Done)
        {
            if (_check.Target >= 1) return;
            if (!animate)
            {
                _ring.Snap(1);
                _fill.Snap(1);
                _check.Snap(1);
                _arrow.Snap(0);
                return;
            }
            _ring.To(1, now, Close, Ease.OutCubic);
            _arrow.To(0, now, ArrowOut, Ease.OutCubic);
            _fill.To(1, now, FillIn, Ease.OutCubic, delay: FillDelay);
            _check.To(1, now, MarkIn, Ease.OutQuart, delay: MarkDelay);
            _pop.Snap(0);
            _pop.To(1, now, Pop, t => t, delay: PopDelay);
            _ripple.Snap(0);
            _ripple.To(1, now, Ripple, Ease.OutCubic, delay: RippleDelay);
            return;
        }

        // Downloading or working: no fill or tick (a new download after one finished starts clean).
        _fill.Snap(0);
        _check.Snap(0);
        _ripple.Snap(1);
        _pop.Snap(1);
        if (State == UpdateGlyphState.Working)
        {
            _arrow.Snap(0);
            _spinStart = now;
            return;
        }
        if (_arrow.Target < 1)
        {
            if (animate) _arrow.To(1, now, ArrowOut, Ease.OutCubic);
            else _arrow.Snap(1);
        }
        var progress = Math.Clamp(Progress, 0, 1);
        if (Progress < 0) _ring.Snap(0);
        else if (animate && progress > _ring.Value(now)) _ring.To(progress, now, Glide, Ease.OutCubic);
        else _ring.Snap(progress);
    }

    /// <summary>The tick's pop over its time (0 to 1): a dip, then a spring back past full size, settling at 1.</summary>
    private static double PopCurve(double t) => t < 0.3 ? 1 - 0.12 * Ease.OutCubic(t / 0.3) : 0.88 + 0.12 * Ease.OutBack((t - 0.3) / 0.7, 2.4);

    private bool IsSpinning => State == UpdateGlyphState.Working
                               || State == UpdateGlyphState.Downloading && Progress < 0;

    private bool IsMoving(double now) =>
        IsSpinning || _ring.IsRunning(now) || _fill.IsRunning(now) || _check.IsRunning(now) || _arrow.IsRunning(now)
        || _pop.IsRunning(now) || _ripple.IsRunning(now);

    public override void Render(DrawingContext context)
    {
        if (!_rendered)
        {
            // Its first look isn't animated: an update found before the sidebar drew shows where it is.
            _rendered = true;
            Apply(false, Motion.Now);
        }
        var size = Math.Min(Bounds.Width, Bounds.Height) - Bleed * 2;
        if (size <= 0) return;
        var now = Motion.Now;
        var box = new Rect((Bounds.Width - size) / 2, (Bounds.Height - size) / 2, size, size);
        var center = box.Center;
        var accent = Motion.ColorOf(AccentBrush, Accent);
        var accentBrush = new ImmutableSolidColorBrush(accent);
        var stroke = Math.Max(1.5, size * 0.1);
        var radius = (size - stroke) / 2;

        var fill = Math.Clamp(_fill.Value(now), 0, 1);
        var check = Math.Clamp(_check.Value(now), 0, 1);
        var arrow = Math.Clamp(_arrow.Value(now), 0, 1);
        var ripple = _ripple.Value(now);

        // The ripple, once, behind everything: a ring growing out and fading.
        if (ripple < 1)
        {
            var pen = new Pen(new ImmutableSolidColorBrush(Motion.WithAlpha(accent, (1 - ripple) * (1 - ripple) * 0.5)), 1.5);
            context.DrawEllipse(null, pen, center, radius + stroke / 2 + ripple * Bleed, radius + stroke / 2 + ripple * Bleed);
        }

        using (context.PushTransform(ScaleAbout(center, PopCurve(Math.Clamp(_pop.Value(now), 0, 1)))))
        {
            // The track, until the fill covers it.
            if (fill < 1)
                context.DrawEllipse(null, new Pen(TrackBrush ?? new ImmutableSolidColorBrush(Motion.WithAlpha(accent, 0.2)), stroke), center, radius, radius);

            if (IsSpinning)
            {
                // A quarter of the ring going round, a full turn every SpinTurn seconds (linear: it's constant motion).
                var turn = (now - _spinStart) / SpinTurn % 1;
                context.DrawGeometry(null, ArcPen(accentBrush, stroke), Arc(center, radius, turn, 0.28));
            }
            else
            {
                var ring = Math.Clamp(_ring.Value(now), 0, 1);
                if (ring >= 0.999) context.DrawEllipse(null, ArcPen(accentBrush, stroke), center, radius, radius);
                else if (ring > 0.001) context.DrawGeometry(null, ArcPen(accentBrush, stroke), Arc(center, radius, 0, ring));
            }

            // The fill blooms from the middle, quickly opaque so it reads as one shape growing.
            if (fill > 0)
            {
                using (context.PushOpacity(Math.Min(1, fill * 2.5)))
                    context.DrawEllipse(accentBrush, null, center, (radius + stroke / 2) * (0.3 + 0.7 * fill), (radius + stroke / 2) * (0.3 + 0.7 * fill));
            }

            // The arrow (downloading) drops out as the tick comes.
            if (arrow > 0.001)
            {
                var length = size * 0.36;
                var drop = (1 - arrow) * size * 0.12;
                var top = new Point(center.X, center.Y - length / 2 + drop);
                var tip = new Point(center.X, center.Y + length / 2 + drop);
                var wing = length * 0.42;
                using (context.PushOpacity(arrow))
                {
                    var pen = ArcPen(accentBrush, stroke * 0.9);
                    context.DrawLine(pen, top, tip);
                    context.DrawLine(pen, new Point(tip.X - wing, tip.Y - wing), tip);
                    context.DrawLine(pen, new Point(tip.X + wing, tip.Y - wing), tip);
                }
            }

            if (check > 0.001)
                context.DrawGeometry(null, ArcPen(MarkBrush ?? Brushes.White, size * 0.11), Motion.Tick(box, TickStart, TickCorner, TickEnd, check));
        }

        if (IsMoving(now)) Motion.NextFrame(this, ref _frameRequested, () =>
        {
            _frameRequested = false;
            InvalidateVisual();
        });
    }

    /// <summary>Part of the ring: from <paramref name="start"/> (turns, 0 at the top) clockwise for <paramref name="sweep"/> turns.</summary>
    private static Geometry Arc(Point center, double radius, double start, double sweep)
    {
        Point At(double turns)
        {
            var angle = (turns - 0.25) * Math.PI * 2;
            return new Point(center.X + radius * Math.Cos(angle), center.Y + radius * Math.Sin(angle));
        }
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(At(start), false);
            g.ArcTo(At(start + sweep), new Size(radius, radius), 0, sweep > 0.5, SweepDirection.Clockwise);
            g.EndFigure(false);
        }
        return geometry;
    }

    private static Matrix ScaleAbout(Point center, double scale) =>
        Matrix.CreateTranslation(-center.X, -center.Y) * Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(center.X, center.Y);

    private static Pen ArcPen(IBrush brush, double thickness) => new(brush, thickness, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
}
