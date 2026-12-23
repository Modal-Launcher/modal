using System.Diagnostics;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Modal.UI.Controls;

namespace Modal.Controls.Scenes;

/// <summary>
/// The picture at the top of a pop-up: blocks on a dashed floor, seen from above like Modal's logo and the sandbox's
/// picture (<see cref="SandboxScene"/>). Each one is made of what the pop-up is about and plays along with what's done
/// in it, so it says what will happen before the text does.
/// <para>
/// This is what they share: one clock, so every part stays in step; an entrance when the pop-up opens; the pointer
/// (what's under it lifts, the floor lights up, a press sinks the picture a little); and stopping by themselves once
/// nothing moves. With Reduce motion everything jumps to where it ends up. A scene says how it looks right now
/// (<see cref="Draw"/>), from its <see cref="Glide"/>s.
/// </para>
/// </summary>
public abstract class BlockScene : Control, Avalonia.Rendering.ICustomHitTest
{
    public static readonly StyledProperty<Control?> ArmedByProperty = AvaloniaProperty.Register<BlockScene, Control?>(nameof(ArmedBy));
    public static readonly StyledProperty<bool> IsArmedProperty = AvaloniaProperty.Register<BlockScene, bool>(nameof(IsArmed));
    public static readonly StyledProperty<bool> IsDoneProperty = AvaloniaProperty.Register<BlockScene, bool>(nameof(IsDone));

    /// <summary>How long the entrance takes, in seconds. A scene with more to show asks for more.</summary>
    protected const double IntroLength = 0.7;

    /// <summary>As tall as the sandbox's picture. In a low window it makes room for the words.</summary>
    private const double Tall = 168, Low = 112, LowWindow = 680;

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly List<Glide> _glides = new();
    private readonly Glide _hover, _press;
    private bool _requested, _parked, _pressed;
    private double _march, _last = double.NaN;
    private bool _skip, _inView;
    private static int _seen;
    private TopLevel? _top;

    protected BlockScene()
    {
        _hover = New();
        _press = New();
        Intro = New();
    }

    /// <summary>The button that does what the picture is about: on it, or tabbed to, the picture shows what's about to happen.</summary>
    public Control? ArmedBy { get => GetValue(ArmedByProperty); set => SetValue(ArmedByProperty, value); }

    /// <summary>It's about to happen (<see cref="ArmedBy"/>).</summary>
    public bool IsArmed { get => GetValue(IsArmedProperty); set => SetValue(IsArmedProperty, value); }

    /// <summary>It's been done: the picture plays it.</summary>
    public bool IsDone { get => GetValue(IsDoneProperty); set => SetValue(IsDoneProperty, value); }

    /// <summary>
    /// A scene can be seen right now, and moves: a pop-up that was answered stays up for its end. Otherwise (scrolled
    /// out of sight, Reduce motion, tests) there's nothing to wait for.
    /// </summary>
    public static bool IsWatched => _seen > 0 && !MotionReduced;

    /// <summary>For pictures of a certain moment (tests): seconds, in place of the clock.</summary>
    internal double? FixedTime { get; set; }

    internal static bool MotionReduced => Reveal.MotionReduced;

    protected double Now => FixedTime ?? _clock.Elapsed.TotalSeconds;

    /// <summary>Seconds since the picture came in, up to <see cref="IntroSeconds"/>.</summary>
    protected Glide Intro { get; }

    protected virtual double IntroSeconds => IntroLength;

    /// <summary>0 to 1: the pointer is on the picture.</summary>
    protected double Hover => _hover.Value;

    /// <summary>0 to 1: it's being pressed.</summary>
    protected double Press => _press.Value;

    protected bool IsHovered { get; private set; }

    /// <summary>Where the pointer is, in the control.</summary>
    protected Point Pointer { get; private set; }

    /// <summary>How far the floor's dashes have moved along: they march under the pointer, and while something works.</summary>
    protected double March => _march;

    /// <summary>Something goes on for as long as it takes (a download, waiting for the browser): it keeps moving.</summary>
    protected virtual bool IsWorking => false;

    /// <summary>A slow up and down, for what floats. Still with Reduce motion.</summary>
    protected double Bob(double offset = 0, double seconds = 2.6) => MotionReduced ? 0 : Math.Sin((Now / seconds + offset) * Math.PI * 2);

    /// <summary>A number that moves smoothly to where it's told, and keeps the picture going until it's there.</summary>
    protected Glide New(double value = 0)
    {
        var glide = new Glide(this, value);
        _glides.Add(glide);
        return glide;
    }

    /// <summary>How it looks right now.</summary>
    internal abstract void Draw(Stage s);

    // ---- The clock

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        PlayIntro();
    }

    internal void PlayIntro()
    {
        Intro.Set(0);
        Intro.To(IntroSeconds, IntroSeconds, Curve.Linear);
        OnIntro();
    }

    /// <summary>The pop-up has just opened.</summary>
    protected virtual void OnIntro() { }

    protected void Wake()
    {
        InvalidateVisual();
        if (FixedTime is null) NextFrame();
    }

    private void OnFrame()
    {
        _requested = false;
        var now = Now;
        var moving = Intro.IsRunning || _glides.Any(g => g.IsRunning) || (IsHovered && !MotionReduced);
        var working = IsWorking && !MotionReduced;
        // On and on is drawn 30 times a second, not 60: it's calm movement, and it can be minutes.
        _skip = !moving && working && !_skip;
        if (!_skip)
        {
            if (!double.IsNaN(_last) && !MotionReduced) _march += Math.Min(now - _last, 0.1) * 7 * Math.Max(Hover, IsWorking ? 1 : 0);
            _last = now;
            InvalidateVisual();
        }
        foreach (var glide in _glides) glide.Tell();
        if (!moving && !working)
        {
            _last = double.NaN;
            return;
        }
        // Out of sight (the window is minimized): it holds still, and goes on when it's drawn again.
        if (!IsEffectivelyVisible || !AnimationPause.MayContinue(this)) _parked = true;
        else NextFrame();
    }

    private void NextFrame()
    {
        if (_requested || TopLevel.GetTopLevel(this) is not { } top) return;
        _requested = true;
        top.RequestAnimationFrame(_ => OnFrame());
    }

    /// <summary>For pictures of a certain moment (tests): moves on to then, telling what happened on the way.</summary>
    internal void MoveTo(double seconds)
    {
        var step = Math.Max(0, seconds - (FixedTime ?? 0));
        FixedTime = seconds;
        if (!MotionReduced) _march += step * 7 * Math.Max(Hover, IsWorking ? 1 : 0);
        foreach (var glide in _glides) glide.Tell();
        InvalidateVisual();
    }

    // ---- The pointer

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        Pointer = e.GetPosition(this);
        Point(true);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        Pointer = e.GetPosition(this);
        OnPointed();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        Point(false);
        Release();
    }

    /// <summary>The pointer is on it, or has left.</summary>
    internal void Point(bool on, Point? at = null)
    {
        if (at is { } p) Pointer = p;
        IsHovered = on;
        _hover.To(on ? 1 : 0, on ? 0.45 : 0.5, Curve.OutCubic);
        OnPointed();
    }

    /// <summary>The pointer came, moved or left.</summary>
    protected virtual void OnPointed() { }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (MotionReduced || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _pressed = true;
        _press.To(1, 0.14, Curve.OutCubic);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        Release();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        Release();
    }

    /// <summary>Lets go of a press: back up with a little spring.</summary>
    private void Release()
    {
        if (!_pressed) return;
        _pressed = false;
        _press.To(0, 0.42, Curve.OutBack);
    }

    // The whole picture takes the pointer, not just what's drawn in it.
    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    // ---- Its place

    protected override Size MeasureOverride(Size availableSize)
    {
        var window = TopLevel.GetTopLevel(this)?.ClientSize.Height ?? double.PositiveInfinity;
        var width = double.IsInfinity(availableSize.Width) ? 376 : availableSize.Width;
        return new Size(width, window < LowWindow ? Low : Tall);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != ArmedByProperty) return;
        if (change.OldValue is Control was)
        {
            was.PointerEntered -= OnArming;
            was.PointerExited -= OnArming;
            was.GotFocus -= OnArming;
            was.LostFocus -= OnArming;
        }
        if (change.NewValue is Control now)
        {
            now.PointerEntered += OnArming;
            now.PointerExited += OnArming;
            now.GotFocus += OnArming;
            now.LostFocus += OnArming;
        }
        Arm();
    }

    private void OnArming(object? sender, RoutedEventArgs e) => Arm();

    /// <summary>Tabbed to counts too, but not just clicked (that has the focus as well).</summary>
    private void Arm() => SetCurrentValue(IsArmedProperty, ArmedBy is { } by && (by.IsPointerOver || ((IPseudoClasses)by.Classes).Contains(":focus-visible")));

    private void OnView(object? sender, Avalonia.Layout.EffectiveViewportChangedEventArgs e) =>
        SetInView(IsEffectivelyVisible && e.EffectiveViewport.Intersect(new Rect(Bounds.Size)).Height > Bounds.Height / 2);

    private void SetInView(bool on)
    {
        if (on == _inView) return;
        _inView = on;
        _seen += on ? 1 : -1;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        EffectiveViewportChanged += OnView;
        _top = TopLevel.GetTopLevel(this);
        if (_top is not null) _top.SizeChanged += OnWindowSized;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        EffectiveViewportChanged -= OnView;
        SetInView(false);
        if (_top is not null) _top.SizeChanged -= OnWindowSized;
        _top = null;
    }

    private void OnWindowSized(object? sender, SizeChangedEventArgs e)
    {
        if (e.PreviousSize.Height < LowWindow != e.NewSize.Height < LowWindow) InvalidateMeasure();
    }

    public sealed override void Render(DrawingContext context)
    {
        var (w, h) = (Bounds.Width, Bounds.Height);
        if (w <= 0 || h <= 0) return;
        if (_parked)
        {
            _parked = false;
            NextFrame();
        }
        // Pressed, the whole picture sinks a little into the card (and springs back up when let go).
        var give = 1 - 0.045 * Press;
        using (context.PushTransform(Matrix.CreateTranslation(-w / 2, -h / 2) * Matrix.CreateScale(give, give) * Matrix.CreateTranslation(w / 2, h / 2 + 2 * Press)))
            Draw(new Stage(context, this, w, h));
    }

    /// <summary>
    /// A number easing to a target. Told to go somewhere else on the way, it turns from where it is. With Reduce motion
    /// it's there at once.
    /// </summary>
    protected internal sealed class Glide(BlockScene scene, double value)
    {
        private double _from = value, _to = value, _start, _seconds;
        private Func<double, double> _ease = Curve.Linear;
        private Action? _then;

        public double Target => _to;

        public double Value
        {
            get
            {
                if (_seconds <= 0) return _to;
                var t = (scene.Now - _start) / _seconds;
                return t <= 0 ? _from : t >= 1 ? _to : _from + (_to - _from) * _ease(t);
            }
        }

        public bool IsRunning => _seconds > 0 && scene.Now < _start + _seconds || _then is not null;

        /// <summary><paramref name="then"/> once it's there (not if it's told to go somewhere else first).</summary>
        public void To(double target, double seconds, Func<double, double>? ease = null, double after = 0, Action? then = null)
        {
            if (MotionReduced) (seconds, after) = (0, 0);
            _from = Value;
            _to = target;
            _start = scene.Now + after;
            _seconds = seconds;
            _ease = ease ?? Curve.Out;
            _then = then;
            scene.Wake();
        }

        public void Set(double value)
        {
            (_from, _to, _seconds, _then) = (value, value, 0, null);
            scene.Wake();
        }

        internal void Tell()
        {
            if (_then is not { } then || (_seconds > 0 && scene.Now < _start + _seconds)) return;
            _then = null;
            then();
        }
    }
}

/// <summary>How things in a scene speed up and slow down (0 to 1 over 0 to 1).</summary>
internal static class Curve
{
    private static readonly Easing OutSpline = new SplineEasing(0.22, 1, 0.36, 1), InOutSpline = new SplineEasing(0.77, 0, 0.175, 1), InSpline = new SplineEasing(0.5, 0, 0.75, 0);

    /// <summary>Quick, then settling: what comes, and what answers.</summary>
    public static readonly Func<double, double> Out = t => t <= 0 ? 0 : t >= 1 ? 1 : OutSpline.Ease(t);

    /// <summary>What's already there and goes somewhere else.</summary>
    public static readonly Func<double, double> InOut = t => t <= 0 ? 0 : t >= 1 ? 1 : InOutSpline.Ease(t);

    /// <summary>What leaves or falls.</summary>
    public static readonly Func<double, double> In = t => t <= 0 ? 0 : t >= 1 ? 1 : InSpline.Ease(t);

    public static readonly Func<double, double> Linear = t => Math.Clamp(t, 0, 1);
    public static readonly Func<double, double> OutCubic = t => 1 - Math.Pow(1 - Math.Clamp(t, 0, 1), 3);
    public static readonly Func<double, double> OutBack = t => 1 + 2.7 * Math.Pow(t - 1, 3) + 1.7 * Math.Pow(t - 1, 2);

    /// <summary>0 to 1 while <paramref name="t"/> goes from <paramref name="from"/> to <paramref name="to"/>, eased.</summary>
    public static double Phase(double t, double from, double to, Func<double, double>? ease = null) => (ease ?? Out)(Math.Clamp((t - from) / (to - from), 0, 1));

    public static double Mix(double a, double b, double t) => a + (b - a) * t;
}
