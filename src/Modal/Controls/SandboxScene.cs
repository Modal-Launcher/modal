using System.Diagnostics;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace Modal.Controls;

/// <summary>
/// The picture at the top of the "Turn on the sandbox?" dialog: Modal's block, drawn isometrically like the logo, with
/// the sandbox around it as a glass box.
/// <para>
/// When the dialog opens the block drops onto the box's outline (<see cref="PlayIntro"/>). When the sandbox is turned
/// on (<see cref="PlaySeal"/>) the walls rise around it, the lid comes down, a light runs once around the seal and a
/// check badge is stamped on the front: about four seconds, a rare moment, so it's allowed to take its time. Turned
/// back off (<see cref="PlayUnseal"/>) it comes undone from wherever it got to: the badge goes, the lid lifts away and
/// the walls sink back into the floor. Drawn frame by frame from one clock, so every part stays in step; with Reduce
/// motion it goes straight to the end.
/// </para>
/// <para>
/// Under the pointer the block lifts and bobs, a light pools under it and the outline marches; pressed (only while
/// the question is still open, <see cref="CanPress"/>) the whole picture sinks a little, and springs back when let go.
/// </para>
/// </summary>
public sealed class SandboxScene : Control, Avalonia.Rendering.ICustomHitTest
{
    public static readonly StyledProperty<bool> CanPressProperty =
        AvaloniaProperty.Register<SandboxScene, bool>(nameof(CanPress), true);

    /// <summary>Whether a press sinks the picture: only before the switch is turned on.</summary>
    public bool CanPress { get => GetValue(CanPressProperty); set => SetValue(CanPressProperty, value); }

    // The seal's timeline, in seconds.
    private const double WallsStart = 0.1, WallsEnd = 1.1, LidStart = 1.0, LidEnd = 1.7, SweepEnd = 2.9, TintEnd = 2.4;
    private const double BadgeStart = 2.7, BadgeEnd = 3.2, CheckStart = 2.9, CheckEnd = 3.35;
    public const double TextSwapAt = 3.0, Length = 4.0;
    private const double IntroLength = 0.7;
    // Coming undone: the badge goes first, then the lid lifts off and the walls sink.
    private const double UnsealLength = 1.05, UnsealRevertAt = 0.2;

    // Sizes in the scene's own units: the box is 2B wide and H tall, the block 2b on each side.
    private const double B = 1.0, H = 1.15, Bk = 0.42;
    private static readonly double Cos30 = Math.Cos(Math.PI / 6);

    private static readonly Easing EaseOut = new SplineEasing(0.22, 1, 0.36, 1);
    private static readonly Easing EaseInOut = new SplineEasing(0.77, 0, 0.175, 1);

    private static readonly IBrush BlockTop = new SolidColorBrush(Color.Parse("#A5E4FF"));
    private static readonly IBrush BlockLeft = new SolidColorBrush(Color.Parse("#5CC8FF"));
    private static readonly IBrush BlockRight = new SolidColorBrush(Color.Parse("#2389C9"));

    private readonly Stopwatch _clock = new();
    private double _introFrom = double.NaN, _sealFrom = double.NaN, _unsealFrom = double.NaN;
    private bool _ticking, _textSwapped, _done, _reverted;
    private Action? _onTextSwap, _onDone, _onRevert;
    private Look _unsealStart;

    // Hover and press, each easing towards where the pointer says it should be.
    private Tween _hover = new(0), _press = new(0);
    private bool _hovered, _pressed;
    private double _march, _lastFrame = double.NaN;

    /// <summary>Reduce motion (Settings): the scene shows its end state at once.</summary>
    public static bool MotionReduced => Reveal.MotionReduced;

    public void PlayIntro()
    {
        _clock.Start();
        _introFrom = MotionReduced ? double.NegativeInfinity : Now;
        Tick();
    }

    /// <summary>
    /// Runs the seal; <paramref name="onTextSwap"/> when the dialog should change its words, <paramref name="onDone"/>
    /// at the end. Started while it's coming undone, it carries on from where the walls and lid are.
    /// </summary>
    public void PlaySeal(Action onTextSwap, Action onDone)
    {
        _clock.Start();
        var from = Current();
        _onTextSwap = onTextSwap;
        _onDone = onDone;
        _onRevert = null;
        _done = _textSwapped = false;
        _unsealFrom = double.NaN;
        if (MotionReduced)
        {
            _sealFrom = Now - Length + 1.4; // the end state, held a moment to be read
            _introFrom = double.NegativeInfinity;
        }
        else
        {
            // Where on the seal's timeline the box already is: the lid if it's still there, otherwise the walls.
            var at = from.Lid > 0.001 ? Inverse(t => Phase(t, LidStart, LidEnd), from.Lid, LidStart, LidEnd)
                : from.Walls > 0.001 ? Inverse(t => Phase(t, WallsStart, WallsEnd, EaseInOut), from.Walls, WallsStart, WallsEnd)
                : 0;
            _sealFrom = Now - at;
        }
        Tick();
    }

    /// <summary>
    /// Undoes the seal from wherever it got to; <paramref name="onRevert"/> when the dialog should change its words
    /// back. The seal's own callbacks won't come any more.
    /// </summary>
    public void PlayUnseal(Action onRevert)
    {
        _clock.Start();
        _unsealStart = Current();
        _onTextSwap = _onDone = null;
        _onRevert = onRevert;
        _reverted = false;
        _sealFrom = double.NaN;
        _unsealFrom = MotionReduced ? Now - UnsealLength : Now;
        Tick();
    }

    /// <summary>Lets the seal play on but drops its callbacks (the switch went off; the undoing starts shortly).</summary>
    public void HoldSeal() => _onTextSwap = _onDone = null;

    private double Now => _clock.Elapsed.TotalSeconds;

    private void Tick()
    {
        if (_ticking) return;
        _ticking = true;
        RequestFrame();
    }

    private void RequestFrame()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null)
        {
            _ticking = false;
            // Not on a window (yet, or at all in tests): nothing to draw, but a seal still has to end.
            if (!double.IsNaN(_sealFrom)) Finish();
            if (!double.IsNaN(_unsealFrom)) Revert();
            return;
        }
        top.RequestAnimationFrame(_ => OnFrame());
    }

    private void OnFrame()
    {
        InvalidateVisual();
        var now = Now;
        // The outline marches only while the pointer is on it, at a speed that eases in and out with the hover.
        if (!double.IsNaN(_lastFrame) && !MotionReduced) _march += (now - _lastFrame) * 7 * _hover.Value(now);
        _lastFrame = now;

        var seal = SealTime;
        if (seal >= TextSwapAt && !_textSwapped)
        {
            _textSwapped = true;
            _onTextSwap?.Invoke();
        }
        var sealRunning = seal >= 0 && seal < Length;
        if (seal >= Length) Finish();

        var unsealing = !double.IsNaN(_unsealFrom);
        if (unsealing && now - _unsealFrom >= UnsealRevertAt) Revert();
        var unsealRunning = unsealing && now - _unsealFrom < UnsealLength;

        var pointerRunning = _hover.IsRunning(now) || _press.IsRunning(now) || (_hovered && !MotionReduced);
        if (IntroTime < IntroLength || sealRunning || unsealRunning || pointerRunning) RequestFrame();
        else
        {
            _ticking = false;
            _lastFrame = double.NaN;
        }
    }

    private void Revert()
    {
        if (_reverted) return;
        _reverted = true;
        _onRevert?.Invoke();
    }

    private void Finish()
    {
        if (_done) return;
        _done = true;
        if (!_textSwapped)
        {
            _textSwapped = true;
            _onTextSwap?.Invoke();
        }
        _onDone?.Invoke();
    }

    // ---- The pointer

    protected override void OnPointerEntered(Avalonia.Input.PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        _hovered = true;
        _hover.To(1, Now, MotionReduced ? 0 : 0.45, EaseOutCubic);
        StartClock();
    }

    protected override void OnPointerExited(Avalonia.Input.PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hovered = false;
        _hover.To(0, Now, MotionReduced ? 0 : 0.5, EaseOutCubic);
        Release();
    }

    protected override void OnPointerPressed(Avalonia.Input.PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!CanPress || MotionReduced || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _pressed = true;
        _press.To(1, Now, 0.14, EaseOutCubic);
        StartClock();
    }

    protected override void OnPointerReleased(Avalonia.Input.PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        Release();
    }

    protected override void OnPointerCaptureLost(Avalonia.Input.PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        Release();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == CanPressProperty && !CanPress) Release();
    }

    /// <summary>Lets go of a press: back up with a little spring.</summary>
    private void Release()
    {
        if (!_pressed) return;
        _pressed = false;
        _press.To(0, Now, 0.42, t => EaseOutBack(t, 1.7));
        StartClock();
    }

    private void StartClock()
    {
        _clock.Start();
        Tick();
    }

    // The whole picture takes the pointer, not just the lines drawn in it.
    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    private double IntroTime => double.IsNaN(_introFrom) ? 0 : Now - _introFrom;
    private double SealTime => double.IsNaN(_sealFrom) ? -1 : Now - _sealFrom;

    /// <summary>0 → 1 between <paramref name="from"/> and <paramref name="to"/>, eased.</summary>
    private static double Phase(double t, double from, double to, Easing? easing = null)
    {
        var p = Math.Clamp((t - from) / (to - from), 0, 1);
        return (easing ?? EaseOut).Ease(p);
    }

    /// <summary>How far along each part of the seal is, 0 to 1.</summary>
    private readonly record struct Look(double Walls, double Lid, double Tint, double Badge, double Check);

    /// <summary>The box as it stands right now, whether it's being sealed, undone or neither.</summary>
    private Look Current()
    {
        if (!double.IsNaN(_unsealFrom))
        {
            var u = Now - _unsealFrom;
            var s = _unsealStart;
            var away = 1 - Phase(u, 0, 0.22, EaseIn);
            return new Look(
                s.Walls * (1 - Phase(u, 0.3, UnsealLength, EaseInOut)),
                s.Lid * (1 - Phase(u, 0.08, 0.55, EaseIn)),
                s.Tint * (1 - Phase(u, 0, 0.5)),
                s.Badge * away,
                s.Check * away);
        }
        var t = SealTime;
        if (t < 0) return default;
        // The moment the lid lands the glass lights up, then settles
        var flash = t >= LidEnd - 0.05 ? 1 - Phase(t, LidEnd - 0.05, LidEnd + 0.5) : 0;
        return new Look(
            Phase(t, WallsStart, WallsEnd, EaseInOut),
            Phase(t, LidStart, LidEnd),
            Math.Min(1, Phase(t, LidEnd, TintEnd) + flash * 0.9),
            t >= BadgeStart ? Phase(t, BadgeStart, BadgeEnd) : 0,
            Phase(t, CheckStart, CheckEnd));
    }

    /// <summary>The time in [from, to] at which the rising curve <paramref name="f"/> reaches <paramref name="value"/>.</summary>
    private static double Inverse(Func<double, double> f, double value, double from, double to)
    {
        for (var i = 0; i < 30; i++)
        {
            var mid = (from + to) / 2;
            if (f(mid) < value) from = mid;
            else to = mid;
        }
        return (from + to) / 2;
    }

    private static readonly Easing EaseIn = new SplineEasing(0.5, 0, 0.75, 0);

    private static double EaseOutCubic(double t) => 1 - Math.Pow(1 - t, 3);

    private static double EaseOutBack(double t, double overshoot)
    {
        var c = overshoot + 1;
        return 1 + c * Math.Pow(t - 1, 3) + overshoot * Math.Pow(t - 1, 2);
    }

    /// <summary>A number easing towards a target, turning smoothly when the target changes halfway.</summary>
    private struct Tween(double value)
    {
        private double _from = value, _to = value, _start, _duration;
        private Func<double, double>? _ease;

        public void To(double target, double now, double seconds, Func<double, double> ease)
        {
            _from = Value(now);
            _to = target;
            _start = now;
            _duration = seconds;
            _ease = ease;
        }

        public readonly double Value(double now)
        {
            if (_duration <= 0) return _to;
            var t = (now - _start) / _duration;
            return t <= 0 ? _from : t >= 1 ? _to : _from + (_to - _from) * _ease!(t);
        }

        public readonly bool IsRunning(double now) => _duration > 0 && now < _start + _duration;
    }

    private Color Accent => this.TryFindResource("ModalAccentColor", ActualThemeVariant, out var c) && c is Color color ? color : Color.Parse("#5CC8FF");

    // The badge is drawn like an accent button: Modal's blue, its mark in the dark that sits on it.
    private Color OnAccent => this.TryFindResource("ModalOnAccentBrush", ActualThemeVariant, out var b) && b is ISolidColorBrush brush ? brush.Color : Color.Parse("#04131D");

    private Color Surface => this.TryFindResource("ModalRaisedBrush", ActualThemeVariant, out var b) && b is ISolidColorBrush brush ? brush.Color : Color.Parse("#161C24");

    private static Color WithAlpha(Color c, double a) => Color.FromArgb((byte)Math.Clamp(a * 255, 0, 255), c.R, c.G, c.B);

    public override void Render(DrawingContext context)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 0 || h <= 0) return;

        var now = Now;
        var hover = _hover.Value(now);
        var press = _press.Value(now);

        // Pressed, the whole picture sinks a little into the card (and springs back up when let go).
        using var sink = context.PushTransform(
            Matrix.CreateTranslation(-w / 2, -h / 2) * Matrix.CreateScale(1 - 0.045 * press, 1 - 0.045 * press) * Matrix.CreateTranslation(w / 2, h / 2 + 2 * press));

        // Projection: x and y run along the floor, z up. Scaled so the closed box fills the height with a margin.
        var k = (h - 28) / (2 * B + H);
        var cx = w / 2;
        var cy = h / 2 + (H / 2) * k - 2;
        Point P(double x, double y, double z) => new(cx + (x - y) * Cos30 * k, cy + ((x + y) * 0.5 - z) * k);

        var intro = Phase(IntroTime, 0, 0.55);
        var outline = Phase(IntroTime, 0.12, IntroLength);
        var look = Current();
        var t = SealTime;
        var walls = look.Walls;
        var lid = look.Lid;
        var tint = look.Tint;

        var accent = Accent;
        var wallH = H * walls;

        // Hovered, the block floats up off the floor and bobs; it settles as the walls close in around it, and a press
        // pushes it back down.
        var free = (1 - walls) * (1 - press);
        var bob = MotionReduced ? 0 : Math.Sin(now * Math.PI * 2 / 2.6) * 0.035;
        var lift = MotionReduced ? 0 : hover * free * (0.13 + bob);

        // The floor: the box's footprint, there from the start so the block has somewhere to land. Hovered, it lights
        // up and its outline marches round.
        var floor = Quad(P(-B, -B, 0), P(B, -B, 0), P(B, B, 0), P(-B, B, 0));
        context.DrawGeometry(new SolidColorBrush(WithAlpha(accent, 0.05 * outline + 0.05 * tint + 0.05 * hover)),
            new Pen(new SolidColorBrush(WithAlpha(accent, 0.35 * outline + 0.4 * hover * outline)), 1.2 + 0.3 * hover,
                new DashStyle(new double[] { 3, 3 }, -_march)), floor);

        // A pool of light on the floor under the hovered block.
        if (hover > 0.001)
        {
            var glow = new RadialGradientBrush
            {
                GradientStops =
                {
                    new GradientStop(WithAlpha(accent, 0.32 * hover), 0),
                    new GradientStop(WithAlpha(accent, 0.1 * hover), 0.55),
                    new GradientStop(WithAlpha(accent, 0), 1),
                },
            };
            var centre = P(0, 0, 0);
            context.DrawEllipse(glow, null, centre, B * Cos30 * k * 1.05, B * 0.5 * k * 1.05);
        }

        // Back walls, behind the block.
        if (walls > 0)
        {
            var back = new SolidColorBrush(WithAlpha(accent, 0.06 + 0.06 * tint + 0.03 * hover));
            var backEdge = new Pen(new SolidColorBrush(WithAlpha(accent, 0.3 + 0.15 * tint + 0.15 * hover)), 1.2);
            context.DrawGeometry(back, backEdge, Quad(P(-B, -B, 0), P(-B, B, 0), P(-B, B, wallH), P(-B, -B, wallH)));
            context.DrawGeometry(back, backEdge, Quad(P(-B, -B, 0), P(B, -B, 0), P(B, -B, wallH), P(-B, -B, wallH)));
        }

        // The block's shadow, then the block, dropping in as the dialog opens. The shadow shrinks and fades as it lifts.
        var drop = (1 - intro) * 0.7;
        var shadow = (0.85 + 0.15 * intro) * (1 - lift * 0.9);
        context.DrawGeometry(new SolidColorBrush(WithAlpha(Colors.Black, 0.22 * intro * (1 - lift * 2))), null,
            Quad(P(-Bk * shadow, -Bk * shadow, 0), P(Bk * shadow, -Bk * shadow, 0), P(Bk * shadow, Bk * shadow, 0), P(-Bk * shadow, Bk * shadow, 0)));
        using (context.PushOpacity(Math.Clamp(intro * 1.6, 0, 1)))
        {
            var z0 = drop + lift;
            var z1 = z0 + 2 * Bk;
            var top = Quad(P(-Bk, -Bk, z1), P(Bk, -Bk, z1), P(Bk, Bk, z1), P(-Bk, Bk, z1));
            var left = Quad(P(-Bk, Bk, z0), P(Bk, Bk, z0), P(Bk, Bk, z1), P(-Bk, Bk, z1));
            var right = Quad(P(Bk, -Bk, z0), P(Bk, Bk, z0), P(Bk, Bk, z1), P(Bk, -Bk, z1));
            context.DrawGeometry(BlockTop, null, top);
            context.DrawGeometry(BlockLeft, null, left);
            context.DrawGeometry(BlockRight, null, right);
            // Lit up under the pointer: the faces brighten, the top most.
            if (hover > 0.001)
            {
                context.DrawGeometry(new SolidColorBrush(WithAlpha(Colors.White, 0.22 * hover)), null, top);
                context.DrawGeometry(new SolidColorBrush(WithAlpha(Colors.White, 0.12 * hover)), null, left);
                context.DrawGeometry(new SolidColorBrush(WithAlpha(Colors.White, 0.08 * hover)), null, right);
            }
        }

        // Front walls, over the block, as glass.
        if (walls > 0)
        {
            var front = new SolidColorBrush(WithAlpha(accent, 0.08 + 0.08 * tint + 0.04 * hover));
            var frontEdge = new Pen(new SolidColorBrush(WithAlpha(accent, 0.6 + 0.25 * tint + 0.15 * hover)), 1.4);
            context.DrawGeometry(front, frontEdge, Quad(P(-B, B, 0), P(B, B, 0), P(B, B, wallH), P(-B, B, wallH)));
            context.DrawGeometry(front, frontEdge, Quad(P(B, -B, 0), P(B, B, 0), P(B, B, wallH), P(B, -B, wallH)));
            // The moving rim is the brightest line while it rises or sinks.
            if (walls < 1)
            {
                var rim = new Pen(new SolidColorBrush(WithAlpha(Colors.White, 0.7 * (1 - walls) + 0.2)), 1.6);
                context.DrawGeometry(null, rim, Quad(P(-B, -B, wallH), P(B, -B, wallH), P(B, B, wallH), P(-B, B, wallH)));
            }
        }

        // The lid, coming down onto the walls (or lifting away again).
        if (lid > 0)
        {
            var lz = H + 0.8 * (1 - lid);
            using (context.PushOpacity(lid))
            {
                context.DrawGeometry(new SolidColorBrush(WithAlpha(accent, 0.12 + 0.06 * tint + 0.05 * hover)),
                    new Pen(new SolidColorBrush(WithAlpha(accent, 0.85)), 1.4),
                    Quad(P(-B, -B, lz), P(B, -B, lz), P(B, B, lz), P(-B, B, lz)));
            }
        }

        // The seal: once the lid lands a light runs once around its rim, trailing off behind it.
        if (t >= LidEnd && t < SweepEnd + 0.3)
        {
            var head = Phase(t, LidEnd, SweepEnd, EaseInOut);
            var fade = 1 - Phase(t, SweepEnd, SweepEnd + 0.3);
            var rim = new[] { P(-B, -B, H), P(B, -B, H), P(B, B, H), P(-B, B, H) };
            const int Pieces = 18;
            const double Tail = 0.32;
            for (var i = 0; i < Pieces; i++)
            {
                var a = head - Tail * (1 - (double)i / Pieces);
                var b = head - Tail * (1 - (double)(i + 1) / Pieces);
                if (b <= 0) continue;
                var strength = (double)(i + 1) / Pieces;
                var from = Along(rim, Math.Max(a, 0));
                var to = Along(rim, b);
                context.DrawLine(new Pen(new SolidColorBrush(WithAlpha(accent, 0.45 * strength * fade)), 9 * strength, lineCap: PenLineCap.Round), from, to);
                context.DrawLine(new Pen(new SolidColorBrush(WithAlpha(Colors.White, strength * fade)), 1.4 + 2 * strength, lineCap: PenLineCap.Round), from, to);
            }
        }

        // The badge, stamped on the nearest edge: the sandbox is on.
        if (look.Badge > 0)
        {
            var pop = look.Badge;
            var scale = 0.85 + 0.15 * pop;
            var centre = P(B, B, H * 0.45);
            var r = 15 * scale;
            using (context.PushOpacity(pop))
            {
                context.DrawEllipse(new SolidColorBrush(accent), new Pen(new SolidColorBrush(Surface), 3), centre, r, r);
                var check = look.Check;
                if (check > 0)
                {
                    var p0 = centre + new Point(-5.5, 0.2) * scale;
                    var p1 = centre + new Point(-1.6, 4.1) * scale;
                    var p2 = centre + new Point(5.8, -3.9) * scale;
                    var l0 = Distance(p0, p1);
                    var l1 = Distance(p1, p2);
                    var drawn = check * (l0 + l1);
                    var pen = new Pen(new SolidColorBrush(OnAccent), 2.4, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
                    var geometry = new StreamGeometry();
                    using (var g = geometry.Open())
                    {
                        g.BeginFigure(p0, false);
                        if (drawn <= l0) g.LineTo(Lerp(p0, p1, drawn / l0));
                        else
                        {
                            g.LineTo(p1);
                            g.LineTo(Lerp(p1, p2, (drawn - l0) / l1));
                        }
                        g.EndFigure(false);
                    }
                    context.DrawGeometry(null, pen, geometry);
                }
            }
        }
    }

    /// <summary>The point <paramref name="u"/> (0–1) of the way around a closed loop of equal sides.</summary>
    private static Point Along(Point[] loop, double u)
    {
        u = Math.Clamp(u, 0, 1) * loop.Length;
        var i = Math.Min((int)u, loop.Length - 1);
        return Lerp(loop[i], loop[(i + 1) % loop.Length], u - i);
    }

    private static Point Lerp(Point a, Point b, double f) => new(a.X + (b.X - a.X) * f, a.Y + (b.Y - a.Y) * f);

    private static double Distance(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private static Geometry Quad(Point a, Point b, Point c, Point d)
    {
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(a, true);
            g.LineTo(b);
            g.LineTo(c);
            g.LineTo(d);
            g.EndFigure(true);
        }
        return geometry;
    }
}
