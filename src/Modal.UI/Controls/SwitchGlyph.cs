using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace Modal.UI.Controls;

/// <summary>
/// A switch's track and knob, drawn and animated in code (the ToggleSwitch template uses it).
/// A flat pill with a round white knob. Pressed, the knob stretches towards where it's going; let go, it glides across
/// with a slight spring while the track fills with the accent, and a small tick draws itself on the knob. Turning off
/// rubs the tick out and lets the colour drain. Only changes the player makes animate.
/// <para>
/// Held down and dragged sideways, the knob stretches after the pointer, its other end staying put: the further the
/// pointer goes, the longer it gets, ever more reluctantly (as Apple's switches do), and it springs back when let go.
/// </para>
/// </summary>
public sealed class SwitchGlyph : Control
{
    public static readonly StyledProperty<bool?> IsOnProperty =
        AvaloniaProperty.Register<SwitchGlyph, bool?>(nameof(IsOn), false);

    public static readonly StyledProperty<bool> IsHoveredProperty =
        AvaloniaProperty.Register<SwitchGlyph, bool>(nameof(IsHovered));

    public static readonly StyledProperty<bool> IsPressedProperty =
        AvaloniaProperty.Register<SwitchGlyph, bool>(nameof(IsPressed));

    public static readonly StyledProperty<bool> ShowFocusProperty =
        AvaloniaProperty.Register<SwitchGlyph, bool>(nameof(ShowFocus));

    public static readonly StyledProperty<IBrush?> TrackOffBrushProperty =
        AvaloniaProperty.Register<SwitchGlyph, IBrush?>(nameof(TrackOffBrush));

    public static readonly StyledProperty<IBrush?> TrackOffHoverBrushProperty =
        AvaloniaProperty.Register<SwitchGlyph, IBrush?>(nameof(TrackOffHoverBrush));

    public static readonly StyledProperty<IBrush?> TrackOnBrushProperty =
        AvaloniaProperty.Register<SwitchGlyph, IBrush?>(nameof(TrackOnBrush));

    public static readonly StyledProperty<IBrush?> TrackOnHoverBrushProperty =
        AvaloniaProperty.Register<SwitchGlyph, IBrush?>(nameof(TrackOnHoverBrush));

    public static readonly StyledProperty<IBrush?> KnobBrushProperty =
        AvaloniaProperty.Register<SwitchGlyph, IBrush?>(nameof(KnobBrush));

    /// <summary>The tick on the knob, when on.</summary>
    public static readonly StyledProperty<IBrush?> TickBrushProperty =
        AvaloniaProperty.Register<SwitchGlyph, IBrush?>(nameof(TickBrush));

    public bool? IsOn { get => GetValue(IsOnProperty); set => SetValue(IsOnProperty, value); }
    public bool IsHovered { get => GetValue(IsHoveredProperty); set => SetValue(IsHoveredProperty, value); }
    public bool IsPressed { get => GetValue(IsPressedProperty); set => SetValue(IsPressedProperty, value); }
    public bool ShowFocus { get => GetValue(ShowFocusProperty); set => SetValue(ShowFocusProperty, value); }
    public IBrush? TrackOffBrush { get => GetValue(TrackOffBrushProperty); set => SetValue(TrackOffBrushProperty, value); }
    public IBrush? TrackOffHoverBrush { get => GetValue(TrackOffHoverBrushProperty); set => SetValue(TrackOffHoverBrushProperty, value); }
    public IBrush? TrackOnBrush { get => GetValue(TrackOnBrushProperty); set => SetValue(TrackOnBrushProperty, value); }
    public IBrush? TrackOnHoverBrush { get => GetValue(TrackOnHoverBrushProperty); set => SetValue(TrackOnHoverBrushProperty, value); }
    public IBrush? KnobBrush { get => GetValue(KnobBrushProperty); set => SetValue(KnobBrushProperty, value); }
    public IBrush? TickBrush { get => GetValue(TickBrushProperty); set => SetValue(TickBrushProperty, value); }

    static SwitchGlyph()
    {
        AffectsRender<SwitchGlyph>(TrackOffBrushProperty, TrackOffHoverBrushProperty, TrackOnBrushProperty,
            TrackOnHoverBrushProperty, KnobBrushProperty, TickBrushProperty);
    }

    /// <summary>
    /// Room around the track inside the control's bounds, for the focus ring and the knob's shadow. The template gives
    /// the control as much negative margin, so it takes the track's room in the layout.
    /// </summary>
    public const double Bleed = 5;

    private const double Inset = 3;   // between the track's edge and the knob
    private const double Stretch = 5; // how much wider the knob gets while pressed
    private const double PullMax = 8.0 / 3; // the most the knob stretches after a dragging pointer (a third of the 8 it was)
    private const double PullScale = 70;   // pointer travel at which it has stretched half of that
    private const double PullPastEdge = 2; // how far it may stretch into the track's own inset

    // How each part moves (seconds).
    private const double Glide = 0.36, ColourIn = 0.22, TickIn = 0.22, TickOut = 0.1, TickDelay = 0.16;
    private const double PressDown = 0.12, Release = 0.26, HoverFade = 0.14;

    private static readonly Color Accent = Color.Parse("#5CC8FF");
    private static readonly BoxShadows KnobShadow = new(new BoxShadow { OffsetY = 1, Blur = 3, Color = Color.FromArgb(80, 0, 0, 0) });
    private static readonly BoxShadows KnobShadowHover = new(new BoxShadow { OffsetY = 1.5, Blur = 5, Color = Color.FromArgb(96, 0, 0, 0) });

    private Tween _position = new(0), _colour = new(0), _tick = new(0), _stretch = new(0), _hover = new(0), _focus = new(0), _pull = new(0);
    private bool _rendered, _frameRequested;
    private InputElement? _owner;
    private Point? _pressedAt;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (TemplatedParent is not InputElement owner) return;
        _owner = owner;
        // The switch captures the pointer while it's held, so its moves arrive even far outside it.
        owner.AddHandler(PointerPressedEvent, OnOwnerPressed, handledEventsToo: true);
        owner.AddHandler(PointerMovedEvent, OnOwnerMoved, handledEventsToo: true);
        owner.AddHandler(PointerReleasedEvent, OnOwnerReleased, handledEventsToo: true);
        owner.AddHandler(PointerCaptureLostEvent, OnOwnerReleased, handledEventsToo: true);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_owner is not { } owner) return;
        owner.RemoveHandler(PointerPressedEvent, OnOwnerPressed);
        owner.RemoveHandler(PointerMovedEvent, OnOwnerMoved);
        owner.RemoveHandler(PointerReleasedEvent, OnOwnerReleased);
        owner.RemoveHandler(PointerCaptureLostEvent, OnOwnerReleased);
        _owner = null;
    }

    private void OnOwnerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) _pressedAt = e.GetPosition(this);
    }

    private void OnOwnerMoved(object? sender, PointerEventArgs e)
    {
        if (_pressedAt is not { } start || !Motion.IsEnabled) return;
        // Stretching, with resistance that grows with the distance: it never gets far, however far the pointer goes.
        var dx = e.GetPosition(this).X - start.X;
        _pull.Snap(Math.Sign(dx) * PullMax * (1 - 1 / (1 + Math.Abs(dx) / PullScale)));
        InvalidateVisual();
    }

    private void OnOwnerReleased(object? sender, RoutedEventArgs e)
    {
        if (_pressedAt is null) return;
        _pressedAt = null;
        if (_rendered && Motion.IsEnabled) _pull.To(0, Motion.Now, Release, t => Ease.OutBack(t, 1.4));
        else _pull.Snap(0);
        InvalidateVisual();
    }

    // The knob's tick, in a knob 1 wide.
    private static readonly Point TickStart = new(0.3, 0.52), TickCorner = new(0.44, 0.66), TickEnd = new(0.71, 0.37);

    private bool IsInteracting => IsHovered || IsPressed || ShowFocus || TemplatedParent is InputElement { IsFocused: true };

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        var now = Motion.Now;
        var animate = _rendered && Motion.IsEnabled;
        if (change.Property == IsOnProperty)
        {
            var on = IsOn == true ? 1 : 0;
            if (!animate || !IsInteracting)
            {
                _position.Snap(on);
                _colour.Snap(on);
                _tick.Snap(on);
            }
            else
            {
                // A small spring at the end of the glide; the colour follows a touch quicker, the tick once it's there.
                _position.To(on, now, Glide, t => Ease.OutBack(t, 1.25));
                _colour.To(on, now, ColourIn, Ease.InOutCubic);
                if (on == 1) _tick.To(1, now, TickIn, Ease.OutQuart, delay: TickDelay);
                else _tick.To(0, now, TickOut, Ease.InCubic);
            }
        }
        else if (change.Property == IsHoveredProperty)
        {
            if (animate) _hover.To(IsHovered ? 1 : 0, now, HoverFade, Ease.OutCubic);
            else _hover.Snap(IsHovered ? 1 : 0);
        }
        else if (change.Property == IsPressedProperty)
        {
            if (!animate) _stretch.Snap(0);
            else if (IsPressed) _stretch.To(1, now, PressDown, Ease.OutCubic);
            else _stretch.To(0, now, Release, Ease.OutCubic);
        }
        else if (change.Property == ShowFocusProperty)
        {
            if (animate) _focus.To(ShowFocus ? 1 : 0, now, HoverFade, Ease.OutCubic);
            else _focus.Snap(ShowFocus ? 1 : 0);
        }
        else
        {
            return;
        }
        InvalidateVisual();
    }

    private bool IsMoving(double now) =>
        _position.IsRunning(now) || _colour.IsRunning(now) || _tick.IsRunning(now) || _stretch.IsRunning(now)
        || _hover.IsRunning(now) || _focus.IsRunning(now) || _pull.IsRunning(now);

    public override void Render(DrawingContext context)
    {
        _rendered = true;
        var w = Bounds.Width - Bleed * 2;
        var h = Bounds.Height - Bleed * 2;
        if (w <= h || h <= 0) return;
        using var _ = context.PushTransform(Matrix.CreateTranslation(Bleed, Bleed));
        var now = Motion.Now;

        var position = _position.Value(now); // can pass 0..1 a little: the spring
        var colour = Math.Clamp(_colour.Value(now), 0, 1);
        var tick = Math.Clamp(_tick.Value(now), 0, 1);
        var stretch = Math.Clamp(_stretch.Value(now), 0, 1);
        var hover = Math.Clamp(_hover.Value(now), 0, 1);
        var focus = Math.Clamp(_focus.Value(now), 0, 1);

        var track = new Rect(0, 0, w, h);
        var off = Motion.Mix(Motion.ColorOf(TrackOffBrush, Colors.Gray), Motion.ColorOf(TrackOffHoverBrush, Colors.Gray), hover);
        var on = Motion.Mix(Motion.ColorOf(TrackOnBrush, Accent), Motion.ColorOf(TrackOnHoverBrush, Accent), hover);
        context.DrawRectangle(new ImmutableSolidColorBrush(Motion.Mix(off, on, colour)), null, new RoundedRect(track, h / 2));

        // The knob: anchored on the side it's on, so pressing stretches it towards the middle.
        var knobHeight = h - Inset * 2;
        var knobWidth = knobHeight + Stretch * stretch;
        var x = Inset + position * (w - Inset * 2 - knobWidth);
        // Stretched after a dragging pointer: the end towards it reaches out (a little into the track's inset at most),
        // the other stays where it is.
        var left = x;
        var right = x + knobWidth;
        var pull = _pull.Value(now);
        if (pull < 0) left = Math.Min(left, Math.Max(left + pull, Inset - PullPastEdge));
        else right = Math.Max(right, Math.Min(right + pull, w - Inset + PullPastEdge));
        var knob = new Rect(left, Inset, right - left, knobHeight);
        context.DrawRectangle(KnobBrush ?? Brushes.White, null, new RoundedRect(knob, knobHeight / 2), hover > 0.5 ? KnobShadowHover : KnobShadow);

        if (tick > 0.001)
        {
            // On the round part of the knob that leads (it stays put as the knob stretches).
            var face = new Rect(knob.Right - knobHeight, knob.Y, knobHeight, knobHeight);
            var pen = new Pen(TickBrush ?? new ImmutableSolidColorBrush(Accent), knobHeight * 0.13, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            context.DrawGeometry(null, pen, Motion.Tick(face, TickStart, TickCorner, TickEnd, tick));
        }

        if (focus > 0)
        {
            var pen = new Pen(new ImmutableSolidColorBrush(Motion.WithAlpha(Motion.ColorOf(TrackOnBrush, Accent), 0.6 * focus)), 2);
            context.DrawRectangle(null, pen, new RoundedRect(track.Inflate(3.5), h / 2 + 3.5));
        }

        if (IsMoving(now)) Motion.NextFrame(this, ref _frameRequested, () =>
        {
            _frameRequested = false;
            InvalidateVisual();
        });
    }
}
