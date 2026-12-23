using Avalonia;
using Avalonia.Media;

namespace Modal.Controls.Scenes;

/// <summary>
/// The picture over "You're offline": whoever is about to play on the left, the internet on the right with its lights
/// out, and a line between them with a gap in it. Trying again sends a light along the line, which goes out at the gap
/// for as long as there's no connection.
/// </summary>
public sealed class OfflineScene : BlockScene
{
    public static readonly StyledProperty<BlockArt?> BlockProperty = AvaloniaProperty.Register<OfflineScene, BlockArt?>(nameof(Block));
    public static readonly StyledProperty<bool> IsTryingProperty = AvaloniaProperty.Register<OfflineScene, bool>(nameof(IsTrying));
    public static readonly StyledProperty<bool> IsOnlineProperty = AvaloniaProperty.Register<OfflineScene, bool>(nameof(IsOnline));

    /// <summary>How long the pop-up stays once the connection is back.</summary>
    public static readonly TimeSpan Stays = TimeSpan.FromSeconds(0.75);

    private static readonly Spot You = new(-1.5, 1.5, 0), Net = new(1.5, -1.5, 0);
    private const double Round = 1.1;

    private readonly Glide _turn, _rest, _back, _look;
    private BlockArt? _was;
    private double _since;

    public OfflineScene()
    {
        _turn = New(1);
        _rest = New();
        _back = New();
        _look = New(-Math.PI / 2 * 0.7);
    }

    /// <summary>Who plays: their head, or their name's letter.</summary>
    public BlockArt? Block { get => GetValue(BlockProperty); set => SetValue(BlockProperty, value); }
    public bool IsTrying { get => GetValue(IsTryingProperty); set => SetValue(IsTryingProperty, value); }
    public bool IsOnline { get => GetValue(IsOnlineProperty); set => SetValue(IsOnlineProperty, value); }

    protected override bool IsWorking => IsTrying && !IsOnline;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BlockProperty)
        {
            _was = change.OldValue as BlockArt;
            if (_was is not null) _was.Changed -= Wake;
            if (change.NewValue is BlockArt now) now.Changed += Wake;
            // Somebody else was picked: they come down where the last one stood.
            if (_was is not null && Intro.Value > 0)
            {
                _turn.Set(0);
                _turn.To(1, 0.42, Curve.Linear);
            }
            Wake();
        }
        else if (change.Property == IsTryingProperty)
        {
            if (IsTrying)
            {
                _since = Now;
                _rest.Set(0);
            }
            // No connection, and that can be known in no time: the light still goes out to the gap, so it's seen to try.
            else if (!MotionReduced)
            {
                var left = Round - (Now - _since) % Round;
                _rest.Set(left);
                _rest.To(0, left, Curve.Linear);
            }
            Wake();
        }
        else if (change.Property == IsOnlineProperty) _back.To(IsOnline ? 1 : 0, 0.7, Curve.Linear);
    }

    protected override void OnPointed()
    {
        // A head looks at the pointer; otherwise along the line, to where the internet should be.
        var to = IsHovered ? -Math.PI / 4 - Math.Clamp((Pointer.X - Bounds.Width * 0.3) / 150, -1, 1) * 0.75 : -Math.PI / 2 * 0.7;
        if (Math.Abs(to - _look.Target) > 0.004) _look.To(to, 0.35, Curve.OutCubic);
    }

    internal override void Draw(Stage s)
    {
        s.Fit(1.5, 1.15, 4.85);
        var t = Intro.Value;
        var arrive = Curve.Phase(t, 0, 0.55);
        var floor = Curve.Phase(t, 0.12, IntroLength);
        var back = _back.Value;
        var joined = Curve.Phase(back, 0, 0.35);
        var on = Curve.Phase(back, 0.3, 0.6);
        var off = s.Muted.Towards(s.Accent, on);

        s.Plot(You, 0.92, s.Accent, floor, Hover, March);
        s.Pool(You, 0.92, s.Accent, Math.Max(Hover, on));
        s.Plot(Net, 0.92, off, floor, on, March);
        s.Pool(Net, 0.92, s.Accent, on);

        // The line, and its gap.
        var line = Net - You;
        var (start, end) = (You + line * 0.27, You + line * 0.73);
        var gap = 0.16 * (1 - joined);
        var drawn = Curve.Phase(t, 0.25, IntroLength);
        s.Dash(start, Spot.Mix(start, end, 0.5 - gap), s.Accent.Faded(0.9), drawn, March, 2);
        s.Dash(end, Spot.Mix(end, start, 0.5 - gap), off.Faded(0.9), drawn, -March, 2);
        if ((IsTrying || _rest.Value > 0) && !MotionReduced && back <= 0)
        {
            var head = (Now - _since) % Round / Round * 1.5;
            s.Runner(new[] { start, Spot.Mix(start, end, 0.5 - gap) }, head, 0.7, s.Accent, (1 - Curve.Phase(head, 0.9, 1.5, Curve.Linear)), closed: false);
        }
        if (back > 0) s.Runner(new[] { start, end }, Curve.Phase(back, 0, 0.45, Curve.InOut) * 1.4, 0.5, s.Accent, 1, closed: false);
        // It stops here.
        var middle = s.P(Spot.Mix(start, end, 0.5));
        var none = Curve.Phase(t, 0.45, IntroLength) * (1 - joined);
        if (none > 0)
        {
            var x = 4.5 * (0.7 + 0.3 * none);
            var pen = new Pen(new SolidColorBrush(s.Danger.Faded(none)), 2.4, lineCap: PenLineCap.Round);
            s.C.DrawLine(pen, middle + new Point(-x, -x), middle + new Point(x, x));
            s.C.DrawLine(pen, middle + new Point(x, -x), middle + new Point(-x, x));
        }

        // The internet: two servers on top of each other, their lights out.
        using (s.Faded(Curve.Phase(t, 0.08, 0.4)))
        {
            var drop = (1 - Curve.Phase(t, 0.08, 0.6)) * 0.6;
            s.Shadow(Net, 0.5, drop, floor);
            var rack = BlockArt.Of(Color.Parse(s.IsLight ? "#9AA7B5" : "#56616E").Towards(s.Accent, 0.25 * on));
            for (var i = 0; i < 2; i++)
            {
                var z = drop + i * 0.46;
                s.Block(rack, Net + new Spot(0, 0, z), 0.5, 0.5, 0.4, new Dress { Light = on * 0.4 });
                for (var j = 0; j < 3; j++)
                {
                    var lamp = s.P(Net + new Spot(-0.32 + 0.2 * j, 0.5, z + 0.2));
                    var bright = on > 0 ? s.Success : j == 0 ? s.Danger.Faded(0.9) : Colors.Black.Faded(0.35);
                    s.C.DrawEllipse(new SolidColorBrush(bright), null, lamp, 0.05 * s.K, 0.055 * s.K);
                }
            }
        }

        // You.
        if (Block is not { } block) return;
        var lift = Hover * (1 - Press) * (0.12 + 0.03 * Bob()) + on * Math.Sin(Math.PI * Curve.Phase(back, 0.35, 0.7, Curve.Linear)) * 0.25;
        var turn = _turn.Value;
        const double b = 0.47;
        using (s.Faded(arrive * 1.6))
        {
            s.Shadow(You, b, lift + (1 - arrive) * 0.7, floor);
            var dress = new Dress { Light = Hover * 0.7 };
            if (turn < 0.45 && _was is { } was)
                s.Block(was, You + new Spot(0, 0, lift + 0.5 * Curve.Phase(turn, 0, 0.45, Curve.In)), b, dress with { Yaw = Look(was), Fade = 1 - Curve.Phase(turn, 0, 0.45, Curve.Linear) });
            else
            {
                var come = _was is null ? 1 : Curve.Phase(turn, 0.4, 1);
                s.Block(block, You + new Spot(0, 0, lift + (1 - arrive) * 0.7 + 0.5 * (1 - come)), b, dress with { Yaw = Look(block), Fade = Math.Clamp(come * 1.6, 0, 1) });
            }
        }
    }

    private double Look(BlockArt art) => art.IsHead && art.TopSide is not null ? _look.Value : 0;
}
