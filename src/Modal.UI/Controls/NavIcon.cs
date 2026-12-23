using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using Modal.UI.Icons;

namespace Modal.UI.Controls;

/// <summary>
/// A sidebar icon that answers the pointer. When the pointer comes onto its row, the icon makes one small gesture of
/// its own, about what its page is for, and comes back to rest; pressing the row dips it, and letting go springs it
/// back. Otherwise it is drawn exactly like <see cref="LucideIcon"/> (and styled like one: same style key).
/// <para>
/// Each gesture moves parts of Modal's own drawing, not the whole icon: Home's roof hops while its door swings,
/// Instances' layers spread apart, Discover's needle swings and settles, the Skins face blinks, the Screenshots sun
/// rises over the hills, My servers' lights flicker in turn, Settings' gear turns one tooth (60°, so it lands looking
/// the same) and Check for updates' arrows go half a turn (the same again). Any other icon (a module's page) hops,
/// and a module can bring an icon of its own, with gestures of its own (<see cref="Drawing"/>).
/// </para>
/// <para>
/// The sidebar is used many times a day, so every hover gesture is small and short (about a third of a second; the
/// needle, a damped swing, three quarters) and plays once per visit of the pointer: running the pointer down the
/// sidebar doesn't restart one that's still going.
/// </para>
/// <para>
/// Clicking a row plays a longer piece, about two seconds, while its page is already open (nothing waits for it):
/// Home's door opens, its roof floats up and drops back onto the walls; Instances' layers fan out and snap back;
/// Discover's needle spins and swings to rest; the Skins face looks left and right, blinks twice and grins; the
/// Screenshots picture blanks like a shutter and the sun climbs up from behind the hills; My servers boots, its lights
/// blinking in turn; Settings' gear spins and locks; Check for updates' arrows spin twice; a module's icon jumps. A
/// drag (moving a row) plays nothing. Clicking another row brings one still playing back to rest in a fifth of a
/// second, so only one ever plays.
/// </para>
/// <para>
/// Only a mouse or pen plays any of it (a tap's hover is not a hover); keyboard navigation plays nothing. With Reduce
/// motion on (<see cref="Motion.IsEnabled"/>) nothing moves. Frames are asked for only while something is moving, and
/// not while the window is minimized.
/// </para>
/// </summary>
public sealed class NavIcon : LucideIcon
{
    protected override Type StyleKeyOverride => typeof(LucideIcon);

    private const double GridSize = 24;
    private const double PressScale = 0.88;

    /// <summary>An icon that isn't one of Modal's (a module's own), drawn and moved in place of <see cref="LucideIcon.Kind"/>.</summary>
    public static readonly StyledProperty<IconDrawing?> DrawingProperty = AvaloniaProperty.Register<NavIcon, IconDrawing?>(nameof(Drawing));

    /// <summary>Counts up each time the page's module asks for the click piece, with nobody clicking.</summary>
    public static readonly StyledProperty<int> PlaysProperty = AvaloniaProperty.Register<NavIcon, int>(nameof(Plays));

    static NavIcon() => AffectsRender<NavIcon>(DrawingProperty);

    public IconDrawing? Drawing
    {
        get => GetValue(DrawingProperty);
        set => SetValue(DrawingProperty, value);
    }

    public int Plays
    {
        get => GetValue(PlaysProperty);
        set => SetValue(PlaysProperty, value);
    }

    private const double Overhang = 4; // how far past its own box a module's icon may draw

    private Gesture HoverNow => Drawing?.Hover ?? GestureFor(Kind);
    private Gesture ClickNow => Drawing?.Click ?? ClickFor(Kind);

    private const double SettleSeconds = 0.2;
    private const double DragDistance = 4;

    private double _playedAt = double.NegativeInfinity;  // when the current hover gesture started
    private double _clickedAt = double.NegativeInfinity; // when the current click piece started
    private bool _clickWaiting; // clicked, and its piece starts at the next frame drawn
    private double _settleAt = double.NegativeInfinity;  // when it began going back to rest early
    private Point? _pressedAt;
    private static NavIcon? _playing; // the one icon whose click piece is playing
    private Tween _press = new(1);
    private bool _frameRequested;
    private InputElement? _row;
    private InputElement? _surface; // where its row's releases arrive (see OnAttachedToVisualTree)
    private IPen? _pen;

    // ------------------------------------------------------------ the row it belongs to

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // The whole row is the target, not just the icon's lines: a sidebar row or a sidebar button
        var item = this.FindAncestorOfType<ListBoxItem>();
        _row = item ?? (InputElement?)this.FindAncestorOfType<Button>() ?? this;
        // A sidebar list's rows can be dragged to move them (NavDrag), so pressing one hands the pointer to the list:
        // the release, and the end of the capture, arrive at the list, not at the row. Listen where they arrive.
        _surface = item?.FindAncestorOfType<ListBox>() ?? _row;
        _row.AddHandler(PointerEnteredEvent, OnEntered, handledEventsToo: true);
        _row.AddHandler(PointerPressedEvent, OnPressed, handledEventsToo: true);
        _surface.AddHandler(PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        _surface.AddHandler(PointerCaptureLostEvent, OnReleased, handledEventsToo: true);
        if (_surface != _row) _row.AddHandler(PointerCaptureLostEvent, OnReleased, handledEventsToo: true);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_row is null) return;
        _row.RemoveHandler(PointerEnteredEvent, OnEntered);
        _row.RemoveHandler(PointerPressedEvent, OnPressed);
        _row.RemoveHandler(PointerCaptureLostEvent, OnReleased);
        _surface?.RemoveHandler(PointerReleasedEvent, OnReleased);
        _surface?.RemoveHandler(PointerCaptureLostEvent, OnReleased);
        _row = _surface = null;
        _press.Snap(1);
        _playedAt = _clickedAt = _settleAt = double.NegativeInfinity;
        _clickWaiting = false;
        _pressedAt = null;
        if (_playing == this) _playing = null;
    }

    private void OnEntered(object? sender, PointerEventArgs e)
    {
        if (e.Pointer.Type == PointerType.Touch) return;
        Play();
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!Motion.IsEnabled || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.Pointer.Type != PointerType.Touch) _pressedAt = e.GetPosition(_row);
        _press.To(PressScale, Motion.Now, 0.1, Ease.OutCubic);
        InvalidateVisual();
    }

    private void OnReleased(object? sender, RoutedEventArgs e)
    {
        // (Every icon in a list hears its releases: only the one whose row was pressed answers)
        if (_pressedAt is null && _press.Target == 1) return;
        // A click: let go on the row, near where it was pressed (further is a drag, moving the row). Only the release
        // says so: the list lets go of the pointer, ending its capture, just before the release reaches it.
        if (e is PointerReleasedEventArgs up)
        {
            if (_pressedAt is { } from && _row is { } row)
            {
                var at = up.GetPosition(row);
                var inside = new Rect(row.Bounds.Size).Contains(at);
                if (inside && Math.Abs(at.X - from.X) < DragDistance && Math.Abs(at.Y - from.Y) < DragDistance) PlayClick();
            }
            _pressedAt = null;
        }
        if (_press.Target == 1) return;
        // Back with a little spring: it overshoots a touch and settles
        if (Motion.IsEnabled) _press.To(1, Motion.Now, 0.32, t => Ease.OutBack(t, 2.2));
        else _press.Snap(1);
        InvalidateVisual();
    }

    /// <summary>Plays the icon's gesture, unless it's already playing (or Reduce motion is on).</summary>
    public void Play()
    {
        if (!Motion.IsEnabled || !IsEffectivelyVisible) return;
        var now = Motion.Now;
        if (now - _playedAt < HoverNow.Seconds) return;
        _playedAt = now;
        InvalidateVisual();
    }

    /// <summary>Plays the icon's click piece (about two seconds), bringing any other one still playing to rest.</summary>
    public void PlayClick()
    {
        if (!Motion.IsEnabled || !IsEffectivelyVisible) return;
        var now = Motion.Now;
        if (IsClickPlaying(now) && double.IsNegativeInfinity(_settleAt)) return; // already playing: let it finish
        if (_playing is { } other && other != this) other.Settle();
        _playing = this;
        // Its clock starts with the first frame drawn, not now: opening the page can keep the window busy for a
        // moment after the click, and the piece mustn't have half played by the time it's seen
        _clickWaiting = true;
        _clickedAt = now;
        _settleAt = double.NegativeInfinity;
        _playedAt = double.NegativeInfinity;
        InvalidateVisual();
    }

    /// <summary>Back to rest in a fifth of a second, from wherever the click piece has got to.</summary>
    private void Settle()
    {
        var now = Motion.Now;
        if (!IsClickPlaying(now) || !double.IsNegativeInfinity(_settleAt)) return;
        _settleAt = now;
        InvalidateVisual();
    }

    private bool IsClickPlaying(double now) => now - _clickedAt < ClickNow.Seconds && now >= _clickedAt;

    // ------------------------------------------------------------ drawing

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ForegroundProperty || change.Property == StrokeThicknessProperty) _pen = null;
        if (change.Property == KindProperty || change.Property == DrawingProperty)
        {
            _playedAt = _clickedAt = _settleAt = double.NegativeInfinity;
            _clickWaiting = false;
        }
        // (Only while it's on screen, and never cutting short the piece of a row that was really clicked)
        if (change.Property == PlaysProperty && change.GetNewValue<int>() > change.GetOldValue<int>() && _row is not null
            && (_playing is not { } other || other == this || !other.IsClickPlaying(Motion.Now))) PlayClick();
    }

    public override void Render(DrawingContext context)
    {
        var now = Motion.Now;
        var motion = Motion.IsEnabled;
        if (_clickWaiting)
        {
            _clickWaiting = false;
            _clickedAt = now;
        }

        // What's playing: the click piece (going back to rest, if cut short), else the hover gesture
        Gesture? gesture = null;
        double t = 0, rest = 0;
        if (motion && IsClickPlaying(now))
        {
            gesture = ClickNow;
            t = now - _clickedAt;
            if (!double.IsNegativeInfinity(_settleAt))
            {
                rest = Math.Clamp((now - _settleAt) / SettleSeconds, 0, 1);
                if (rest >= 1)
                {
                    gesture = null;
                    _clickedAt = _settleAt = double.NegativeInfinity;
                    if (_playing == this) _playing = null;
                }
            }
        }
        if (gesture is null && motion && now - _playedAt is var h && h >= 0 && h < HoverNow.Seconds)
        {
            gesture = HoverNow;
            t = h;
        }

        var press = motion ? _press.Value(now) : 1;
        var pressing = _press.IsRunning(now) || Math.Abs(press - 1) > 0.0001;

        // At rest it's an ordinary icon
        if (Foreground is null || Size <= 0) return;
        if (gesture is null && !pressing && Drawing is null)
        {
            base.Render(context);
            return;
        }

        var scale = Size / GridSize;
        var centre = new Point(Bounds.Width / 2, Bounds.Height / 2);
        var place = Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation((Bounds.Width - Size) / 2, (Bounds.Height - Size) / 2)
            * Matrix.CreateTranslation(-centre.X, -centre.Y) * Matrix.CreateScale(press, press) * Matrix.CreateTranslation(centre.X, centre.Y);
        _pen ??= new Pen(Foreground, StrokeThickness * ModalIconData.Stroke / 2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);

        // A module's icon keeps to its place: however far it moves, it can't draw over the names or the rows around it
        using var kept = Drawing is null ? default(DrawingContext.PushedState?)
            : context.PushClip(new Rect((Bounds.Width - Size) / 2, (Bounds.Height - Size) / 2, Size, Size).Inflate(Overhang));

        if (gesture is null) DrawPose(context, HoverNow, place, null, 1);
        else if (rest <= 0) DrawPose(context, gesture, place, t, 1);
        else
        {
            // Cut short: the pose it had got to fades into the icon at rest
            DrawPose(context, gesture, place, t, 1 - rest);
            DrawPose(context, gesture, place, null, rest);
        }

        if (gesture is not null || _press.IsRunning(now))
            Motion.NextFrame(this, ref _frameRequested, () =>
            {
                _frameRequested = false;
                InvalidateVisual();
            });
    }

    /// <summary>Draws every part of a gesture at a time into it (null: at rest), at an overall opacity.</summary>
    private void DrawPose(DrawingContext context, Gesture gesture, Matrix place, double? t, double opacity)
    {
        using var faded = opacity < 1 ? context.PushOpacity(opacity) : default(DrawingContext.PushedState?);
        foreach (var part in gesture.Parts)
        {
            var move = t is { } at && part.Move is { } m ? m(at) : Matrix.Identity;
            var alpha = t is { } at2 && part.Alpha is { } a ? Math.Clamp(a(at2), 0, 1) : part.Rest;
            var drawn = t is { } at3 && part.Drawn is { } d ? Math.Clamp(d(at3), 0, 1) : 1;
            if (alpha <= 0 || drawn <= 0) continue;
            using (context.PushTransform(move * place))
            using (alpha < 1 ? context.PushOpacity(alpha) : default(DrawingContext.PushedState?))
            {
                if (part.Solid) context.DrawGeometry(Foreground, null, part.Geometry);
                else if (drawn < 1 && part.Figures is { } figures)
                {
                    // The start of each of its lines, as far as it has been drawn
                    foreach (var figure in figures)
                        if (figure.TryGetSegment(0, figure.ContourLength * drawn, true, out var start)) context.DrawGeometry(null, _pen, start);
                }
                else context.DrawGeometry(null, _pen, part.Geometry);
            }
        }
    }

    // ------------------------------------------------------------ the gestures

    /// <summary>One piece of an icon's drawing, and how it moves (and fades) at a time into the gesture.</summary>
    internal sealed record Part(Geometry Geometry, bool Solid, Func<double, Matrix>? Move = null, Func<double, double>? Alpha = null)
    {
        /// <summary>How much it shows at rest (a module's icon can hide a part until it moves).</summary>
        public double Rest { get; init; } = 1;

        /// <summary>How much of its line is there at a time, and the lines (its <see cref="Figures"/>) one by one.</summary>
        public Func<double, double>? Drawn { get; init; }
        public Geometry[]? Figures { get; init; }
    }

    internal sealed record Gesture(double Seconds, Part[] Parts);

    private static readonly Dictionary<LucideIconKind, Gesture> Gestures = new();
    private static readonly Dictionary<LucideIconKind, Gesture> Clicks = new();

    private static Gesture ClickFor(LucideIconKind kind)
    {
        lock (Clicks)
        {
            if (!Clicks.TryGetValue(kind, out var gesture)) Clicks[kind] = gesture = BuildClick(kind);
            return gesture;
        }
    }

    private static Gesture GestureFor(LucideIconKind kind)
    {
        lock (Gestures)
        {
            if (!Gestures.TryGetValue(kind, out var gesture)) Gestures[kind] = gesture = Build(kind);
            return gesture;
        }
    }

    // On the icon's own 24 grid
    private static Matrix Move(double x, double y) => Matrix.CreateTranslation(x, y);
    private static Matrix Turn(double degrees, double cx, double cy) =>
        Matrix.CreateTranslation(-cx, -cy) * Matrix.CreateRotation(degrees * Math.PI / 180) * Matrix.CreateTranslation(cx, cy);
    private static Matrix Stretch(double sx, double sy, double cx, double cy) =>
        Matrix.CreateTranslation(-cx, -cy) * Matrix.CreateScale(sx, sy) * Matrix.CreateTranslation(cx, cy);

    /// <summary>
    /// Out and back: 0 → 1 over <paramref name="outSeconds"/>, then back to 0 over <paramref name="backSeconds"/>,
    /// starting <paramref name="delay"/> in. Out eases out (it answers at once); back settles with a little overshoot
    /// when <paramref name="settle"/> is above 0.
    /// </summary>
    private static double There(double t, double outSeconds, double backSeconds, double settle = 0, double delay = 0)
    {
        t -= delay;
        if (t <= 0) return 0;
        if (t < outSeconds) return Ease.OutCubic(t / outSeconds);
        t -= outSeconds;
        if (t >= backSeconds) return 0;
        var p = t / backSeconds;
        return 1 - (settle > 0 ? Ease.OutBack(p, settle) : Ease.InOutCubic(p));
    }

    /// <summary>One key of a <see cref="Keys"/> track: a value at a time, reached from the key before with an ease.</summary>
    private readonly record struct Key(double At, double Value, Func<double, double>? Ease = null);

    private static Key K(double at, double value, Func<double, double>? ease = null) => new(at, value, ease);
    private static Func<double, double> Back(double overshoot) => p => Ease.OutBack(p, overshoot);

    /// <summary>
    /// A value along a track of keys: the first key's value before it, the last one's after it, and in between eased
    /// from each key to the next by the next key's ease (in and out, if it has none).
    /// </summary>
    private static double Keys(double t, params Key[] keys)
    {
        if (t <= keys[0].At) return keys[0].Value;
        for (var i = 1; i < keys.Length; i++)
        {
            var (a, b) = (keys[i - 1], keys[i]);
            if (t >= b.At) continue;
            var p = b.At > a.At ? (t - a.At) / (b.At - a.At) : 1;
            return a.Value + (b.Value - a.Value) * (b.Ease ?? Ease.InOutCubic)(p);
        }
        return keys[^1].Value;
    }

    /// <summary>A swing that dies away, like a needle finding north: starts at 0, ends (very nearly) at 0.</summary>
    private static double Swing(double t, double seconds, double hertz, double decay)
    {
        if (t <= 0 || t >= seconds) return 0;
        var fade = Math.Exp(-t * decay) * (1 - t / seconds); // and to exactly 0 at the end
        return Math.Sin(2 * Math.PI * hertz * t) * fade;
    }

    internal const double HopSeconds = 0.37;
    internal const double JumpSeconds = 1.7;

    /// <summary>What an icon with no gesture of its own does on a hover: a small hop.</summary>
    internal static Matrix Hop(double t) => Move(0, -1.9 * There(t, 0.13, 0.24, settle: 1.8));

    /// <summary>And on a click: a jump, squashing down first, stretching up, landing squashed, and a smaller bounce after.</summary>
    internal static Matrix Jump(double t)
    {
        var y = Keys(t, K(0.12, 0), K(0.42, -4.5, Ease.OutCubic), K(0.7, 0, Ease.InCubic), K(0.9, 0), K(1.1, -1.6, Ease.OutCubic), K(1.3, 0, Ease.InCubic));
        var sy = Keys(t, K(0, 1), K(0.12, 0.82, Ease.OutCubic), K(0.25, 1.12, Ease.OutCubic), K(0.45, 1), K(0.7, 1), K(0.78, 0.86, Ease.OutCubic),
            K(1.0, 1, Back(2)), K(1.3, 1), K(1.36, 0.94, Ease.OutCubic), K(1.55, 1, Back(1.5)));
        return Stretch(2 - sy, sy, 12, 21) * Move(0, y);
    }

    private static Gesture Build(LucideIconKind kind)
    {
        var lines = Split(ModalIconData.GetPathData(kind));
        var solids = Split(ModalIconData.GetFillData(kind));
        Part Line(int i, Func<double, Matrix>? move = null, Func<double, double>? alpha = null) => new(lines[i], false, move, alpha);
        Part Solid(int i, Func<double, Matrix>? move = null, Func<double, double>? alpha = null) => new(solids[i], true, move, alpha);
        bool Has(int lineCount, int solidCount) => lines.Count == lineCount && solids.Count == solidCount;
        IEnumerable<Part> StillLines() => lines.Select(g => new Part(g, false));

        switch (kind)
        {
            // The roof hops while the door swings open on its hinge and shuts again
            case LucideIconKind.House when Has(2, 1):
                return new(0.42, new[]
                {
                    Line(0, t => Move(0, -2.1 * There(t, 0.14, 0.26, settle: 1.8))),
                    Line(1),
                    Solid(0, t => Stretch(1 - 0.6 * There(t, 0.16, 0.22, delay: 0.04), 1, 10.5, 18.9)),
                });

            // The two layers spread apart and come back together
            case LucideIconKind.Layers when Has(1, 1):
                return new(0.4, new[]
                {
                    Line(0, t => { var s = There(t, 0.15, 0.25, settle: 1.4); return Move(-1.4 * s, -1.4 * s); }),
                    Solid(0, t => { var s = There(t, 0.15, 0.25, settle: 1.4); return Move(1.1 * s, 1.1 * s); }),
                });

            // The needle swings round and settles back on its bearing
            case LucideIconKind.Compass when solids.Count == 1:
                return new(0.75, StillLines().Append(Solid(0, t => Turn(-34 * Swing(t, 0.75, 2.1, 4.2), 12, 12))).ToArray());

            // The face blinks
            case LucideIconKind.Shirt when Has(2, 2):
            {
                Matrix Blink(double t) => Stretch(1, 1 - 0.85 * There(t, 0.08, 0.16, delay: 0.03), 12, 10.375);
                return new(0.3, new[] { Line(0), Line(1), Solid(0, Blink), Solid(1, Blink) });
            }

            // The sun rises over the hills and sets again
            case LucideIconKind.Images when Has(1, 2):
                return new(0.44, new[]
                {
                    Line(0),
                    Solid(0),
                    Solid(1, t => { var s = There(t, 0.16, 0.28, settle: 1.2); return Move(-0.6 * s, -2.1 * s); }),
                });

            // The lights flicker, top then bottom, like a drive at work
            case LucideIconKind.Server when solids.Count == 2:
            {
                double Flicker(double t, double delay) => 1 - 0.8 * There(t, 0.07, 0.15, delay: delay);
                return new(0.33, StillLines().Append(Solid(0, alpha: t => Flicker(t, 0))).Append(Solid(1, alpha: t => Flicker(t, 0.1))).ToArray());
            }

            // The gear turns one tooth (it has six, so 60° lands looking the same)
            case LucideIconKind.Settings when Has(1, 1):
                return new(0.5, new[]
                {
                    Line(0, t => Turn(60 * Ease.OutBack(Math.Clamp(t / 0.5, 0, 1), 1.2), 12, 12)),
                    Solid(0),
                });

            // The arrows go half a turn (the icon is the same upside down)
            case LucideIconKind.RefreshCw when lines.Count + solids.Count > 0:
            {
                Matrix Round(double t) => Turn(180 * Ease.OutBack(Math.Clamp(t / 0.52, 0, 1), 1.1), 12, 12);
                return new(0.52, lines.Select(g => new Part(g, false, Round)).Concat(solids.Select(g => new Part(g, true, Round))).ToArray());
            }
        }

        // Anything else (a module's own icon, or an icon Modal's pack doesn't draw yet): a small hop
        var whole = new List<Part>();
        var outline = ModalIconData.GetPathData(kind) ?? (ModalIconData.GetFillData(kind) is null ? LucideIconData.GetPathData(kind) : null);
        if (outline is not null) whole.Add(new Part(Geometry.Parse(outline), false, Hop));
        if (ModalIconData.GetFillData(kind) is { } fill) whole.Add(new Part(Geometry.Parse(fill), true, Hop));
        return new(HopSeconds, whole.ToArray());
    }

    // ------------------------------------------------------------ the click pieces (about two seconds each)

    private static Gesture BuildClick(LucideIconKind kind)
    {
        var lines = Split(ModalIconData.GetPathData(kind));
        var solids = Split(ModalIconData.GetFillData(kind));
        bool Has(int lineCount, int solidCount) => lines.Count == lineCount && solids.Count == solidCount;
        var outCubic = (Func<double, double>)Ease.OutCubic;
        var inCubic = (Func<double, double>)Ease.InCubic;

        switch (kind)
        {
            // The door swings open and the roof floats up, wobbling; it drops back onto the walls, which give a little
            // under it, bounces once, and the door shuts behind
            case LucideIconKind.House when Has(2, 1):
            {
                Matrix Walls(double t) => Stretch(1, Keys(t, K(1.25, 1), K(1.32, 0.88, outCubic), K(1.55, 1, Back(1.6))), 12, 20.75);
                Matrix Roof(double t)
                {
                    var y = Keys(t, K(0.1, 0), K(0.45, -3.2, outCubic), K(0.95, -3.2), K(1.25, 0, inCubic),
                        K(1.38, -0.9, outCubic), K(1.52, 0, inCubic), K(1.6, -0.25, outCubic), K(1.68, 0, inCubic));
                    var tilt = Keys(t, K(0.45, 0), K(0.6, -7, outCubic), K(0.75, 5), K(0.9, 0));
                    return Turn(tilt, 12, 7) * Move(0, y);
                }
                Matrix Door(double t) => Stretch(Keys(t, K(0.12, 1), K(0.4, 0.2, outCubic), K(1.3, 0.2), K(1.55, 1, Back(1.6))), 1, 10.5, 18.9) * Walls(t);
                return new(2.0, new[] { new Part(lines[0], false, Roof), new Part(lines[1], false, Walls), new Part(solids[0], true, Door) });
            }

            // The layers fan apart, tilting, float there a moment, snap back together and tap down
            case LucideIconKind.Layers when Has(1, 1):
            {
                double Apart(double t, double from) => Keys(t, K(from, 0), K(from + 0.3, 1, outCubic), K(0.9, 1), K(1.22, 0, Back(1.3)));
                Matrix Tap(double t) => Stretch(Keys(t, K(1.28, 1), K(1.4, 0.9, outCubic), K(1.7, 1, Back(2))), Keys(t, K(1.28, 1), K(1.4, 0.9, outCubic), K(1.7, 1, Back(2))), 12, 12);
                Matrix Back_(double t) { var s = Apart(t, 0.06); return Turn(-6 * s, 9.6, 9.6) * Move(-2.1 * s, -2.1 * s) * Tap(t); }
                Matrix Front(double t)
                {
                    var s = Apart(t, 0);
                    var float_ = t is > 0.3 and < 0.9 ? 0.35 * Math.Sin((t - 0.3) / 0.6 * Math.PI * 2) * s : 0;
                    return Turn(10 * s, 14.5, 14.5) * Move(2.8 * s, 2.8 * s + float_) * Tap(t);
                }
                return new(2.0, new[] { new Part(lines[0], false, Back_), new Part(solids[0], true, Front) });
            }

            // The needle winds back, spins a turn and a half, and swings to rest on its bearing (it looks the same
            // either way up); the ring gives a little as it starts and as it finds north
            case LucideIconKind.Compass when solids.Count == 1:
            {
                Matrix Needle(double t)
                {
                    var spin = Keys(t, K(0, 0), K(0.14, -24, outCubic), K(1.0, 540, Ease.OutQuart));
                    return Turn(spin + 28 * Swing(t - 1.0, 1.0, 2.0, 3.6), 12, 12);
                }
                Matrix Ring(double t)
                {
                    var s = Keys(t, K(0, 1), K(0.1, 0.92, outCubic), K(0.36, 1, Back(2)), K(1.0, 1), K(1.1, 1.05, outCubic), K(1.35, 1, Back(1.5)));
                    return Stretch(s, s, 12, 12);
                }
                return new(2.0, lines.Select(g => new Part(g, false, Ring)).Append(new Part(solids[0], true, Needle)).ToArray());
            }

            // The face looks left, then right, tilting with its eyes, blinks twice and grins
            case LucideIconKind.Shirt when Has(2, 2):
            {
                Matrix Tilt(double t) => Turn(Keys(t, K(0, 0), K(0.18, -5, outCubic), K(0.45, -5), K(0.62, 5), K(0.9, 5), K(1.05, 0)), 12, 12);
                Matrix Eyes(double t)
                {
                    var x = Keys(t, K(0, 0), K(0.18, -1.3, outCubic), K(0.45, -1.3), K(0.62, 1.3), K(0.9, 1.3), K(1.05, 0));
                    var shut = Keys(t, K(1.15, 1), K(1.22, 0.12, outCubic), K(1.32, 1, outCubic), K(1.4, 1), K(1.47, 0.12, outCubic), K(1.6, 1, outCubic));
                    return Stretch(1, shut, 12, 10.375) * Move(x, 0) * Tilt(t);
                }
                Matrix Mouth(double t)
                {
                    var wide = Keys(t, K(1.55, 1), K(1.72, 1.55, outCubic), K(1.95, 1, Back(1.4)));
                    return Stretch(wide, 1, 12, 15) * Tilt(t);
                }
                return new(2.0, new[] { new Part(lines[0], false, Tilt), new Part(lines[1], false, Mouth), new Part(solids[0], true, Eyes), new Part(solids[1], true, Eyes) });
            }

            // A shutter: the picture blanks, the hills rise back in, then the sun climbs up from behind them and glows
            case LucideIconKind.Images when Has(1, 2):
            {
                Matrix Shutter(double t) { var s = Keys(t, K(0, 1), K(0.1, 0.88, outCubic), K(0.32, 1, Back(2))); return Stretch(s, s, 12, 12); }
                Matrix Hills(double t) => Move(0, Keys(t, K(0, 0), K(0.1, 2.5, outCubic), K(0.35, 2.5), K(0.75, 0, Back(1.2)))) * Shutter(t);
                double HillsShown(double t) => Keys(t, K(0, 1), K(0.08, 0, outCubic), K(0.35, 0), K(0.6, 1, outCubic));
                Matrix Sun(double t)
                {
                    var glow = Keys(t, K(1.4, 1), K(1.55, 1.3, outCubic), K(1.85, 1, Back(1.5)));
                    var y = Keys(t, K(0, 0), K(0.1, 6, outCubic), K(0.55, 6), K(1.25, 0, Back(1.3)));
                    return Stretch(glow, glow, 15.75, 10.1) * Move(0, y) * Shutter(t);
                }
                double SunShown(double t) => Keys(t, K(0, 1), K(0.08, 0, outCubic), K(0.55, 0), K(0.62, 1, outCubic));
                // The sun is drawn first, so the hills hide it until it's up
                return new(2.0, new[] { new Part(lines[0], false, Shutter), new Part(solids[1], true, Sun, SunShown), new Part(solids[0], true, Hills, HillsShown) });
            }

            // It powers on with a jolt, its lights blink in turn as it boots, then both stretch out: ready
            case LucideIconKind.Server when solids.Count == 2:
            {
                Matrix Case(double t) => Move(0, Keys(t, K(0, 0), K(0.06, 0.8, outCubic), K(0.28, 0, Back(2))));
                double Light(double t, double d) => Keys(t, K(0, 1), K(0.08, 0.15), K(0.3 + d, 0.15), K(0.36 + d, 1), K(0.46 + d, 0.2), K(0.56 + d, 1),
                    K(0.66 + d, 0.2), K(0.76 + d, 1), K(1.3 + d, 1), K(1.36 + d, 0.3), K(1.46 + d, 1));
                Matrix Ready(double t, double cy) => Stretch(Keys(t, K(1.5, 1), K(1.62, 1.3, outCubic), K(1.85, 1, Back(1.5))), 1, 8.5, cy) * Case(t);
                return new(2.0, lines.Select(g => new Part(g, false, Case))
                    .Append(new Part(solids[0], true, t => Ready(t, 7.625), t => Light(t, 0)))
                    .Append(new Part(solids[1], true, t => Ready(t, 16.375), t => Light(t, 0.18))).ToArray());
            }

            // The gear winds back, spins seven teeth (420°, so it lands looking the same) and locks, its centre
            // pulsing as it starts and as it stops
            case LucideIconKind.Settings when Has(1, 1):
            {
                Matrix Gear(double t) => Turn(Keys(t, K(0, 0), K(0.12, -14, outCubic), K(1.35, 428, outCubic), K(1.6, 420)), 12, 12);
                Matrix Hub(double t)
                {
                    var s = Keys(t, K(0, 1), K(0.12, 0.6, outCubic), K(0.45, 1, Back(2)), K(1.35, 1), K(1.48, 1.3, outCubic), K(1.75, 1, Back(1.6)));
                    return Stretch(s, s, 12, 12);
                }
                return new(2.0, new[] { new Part(lines[0], false, Gear), new Part(solids[0], true, Hub) });
            }

            // The arrows wind back, spin twice round and settle
            case LucideIconKind.RefreshCw when lines.Count + solids.Count > 0:
            {
                Matrix Round(double t) => Turn(Keys(t, K(0, 0), K(0.14, -26, outCubic), K(1.4, 732), K(1.75, 720, outCubic)), 12, 12);
                return new(2.0, lines.Select(g => new Part(g, false, Round)).Concat(solids.Select(g => new Part(g, true, Round))).ToArray());
            }
        }

        // Anything else: a jump
        var whole = new List<Part>();
        var outline = ModalIconData.GetPathData(kind) ?? (ModalIconData.GetFillData(kind) is null ? LucideIconData.GetPathData(kind) : null);
        if (outline is not null) whole.Add(new Part(Geometry.Parse(outline), false, Jump));
        if (ModalIconData.GetFillData(kind) is { } fill) whole.Add(new Part(Geometry.Parse(fill), true, Jump));
        return new(JumpSeconds, whole.ToArray());
    }

    /// <summary>An icon's path data, one geometry per figure (each "M" starts one), keeping a fill's rule.</summary>
    private static List<Geometry> Split(string? data)
    {
        var parts = new List<Geometry>();
        if (string.IsNullOrWhiteSpace(data)) return parts;
        var rule = "";
        if (data.StartsWith("F1 ") || data.StartsWith("F0 "))
        {
            rule = data[..3];
            data = data[3..];
        }
        var start = 0;
        for (var i = 1; i <= data.Length; i++)
        {
            if (i < data.Length && data[i] != 'M') continue;
            var figure = data[start..i].Trim();
            if (figure.Length > 0) parts.Add(Geometry.Parse(rule + figure));
            start = i;
        }
        return parts;
    }
}
