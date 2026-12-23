using Avalonia;
using Avalonia.Media;

namespace Modal.Controls.Scenes;

/// <summary>
/// The picture over a crash: the instance's block lands and breaks, and its corner lies around it on the floor. While
/// Modal fixes it the pieces are up in the air; once it's fixed they go back where they were, one after the other, and
/// it's whole again. If the fix fails they fall back down.
/// </summary>
public sealed class CrashScene : BlockScene
{
    public static readonly StyledProperty<BlockArt?> BlockProperty = AvaloniaProperty.Register<CrashScene, BlockArt?>(nameof(Block));
    public static readonly StyledProperty<bool> IsFixingProperty = AvaloniaProperty.Register<CrashScene, bool>(nameof(IsFixing));
    public static readonly StyledProperty<bool> IsFixedProperty = AvaloniaProperty.Register<CrashScene, bool>(nameof(IsFixed));

    private const double B = 0.5, FixLength = 1.6;
    private const int N = 3;

    /// <summary>The corner that came off, in the order it goes back on (from the bottom up), and where each piece lies.</summary>
    private static readonly (int X, int Y, int Z, Spot Lies, double Yaw)[] Off =
    {
        (2, 2, 0, new(0.98, 0.84, 0), 0.5),
        (2, 1, 1, new(1.22, 0.16, 0), -0.35),
        (1, 2, 1, new(-0.2, 1.02, 0), 0.7),
        (2, 2, 1, new(0.62, 1.7, 0), -0.6),
        (1, 1, 2, new(1.62, 0.7, 0), 0.25),
        (2, 0, 2, new(0.92, -0.72, 0), 0.65),
        (0, 2, 2, new(-0.98, 1.16, 0), -0.4),
        (2, 1, 2, new(1.86, -0.5, 0), -0.75),
        (1, 2, 2, new(0.2, 1.3, 0), 0.3),
        (2, 2, 2, new(1.42, 1.4, 0), 0.8),
    };

    private readonly Glide _up, _fix, _armed;

    public CrashScene()
    {
        _up = New();
        _fix = New();
        _armed = New();
    }

    public BlockArt? Block { get => GetValue(BlockProperty); set => SetValue(BlockProperty, value); }
    public bool IsFixing { get => GetValue(IsFixingProperty); set => SetValue(IsFixingProperty, value); }
    public bool IsFixed { get => GetValue(IsFixedProperty); set => SetValue(IsFixedProperty, value); }

    protected override double IntroSeconds => 1.3;
    protected override bool IsWorking => IsFixing;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BlockProperty)
        {
            if (change.OldValue is BlockArt was) was.Changed -= Wake;
            if (change.NewValue is BlockArt now) now.Changed += Wake;
            Wake();
        }
        else if (change.Property == IsFixingProperty)
        {
            if (IsFixing) _up.To(1, 0.7, Curve.InOut);
            // Stopped without being fixed: down again. (Fixed is said just before it stops.)
            else if (!IsFixed) _up.To(0, 0.45, Curve.In);
            Wake();
        }
        else if (change.Property == IsArmedProperty) _armed.To(IsArmed ? 1 : 0, IsArmed ? 0.45 : 0.4);
        else if (change.Property == IsFixedProperty && IsFixed) _fix.To(FixLength, FixLength, Curve.Linear);
    }

    internal override void Draw(Stage s)
    {
        if (Block is not { } block) return;
        s.Fit(1.62, 1.6);
        var t = Intro.Value;
        var arrive = Curve.Phase(t, 0, 0.42);
        var floor = Curve.Phase(t, 0.1, 0.6);
        var hit = Curve.Phase(t, 0.36, 0.95, Curve.Linear); // it breaks as it lands
        var fix = _fix.Value;
        var whole = Curve.Phase(fix, 0.62, 0.95);
        // On the button the pieces start to rise.
        var up = Math.Max(_up.Value, 0.32 * _armed.Value);
        var color = s.Danger.Towards(s.Accent, Math.Max(up, whole)).Towards(s.Accent, 1 - Curve.Phase(t, 0.3, 0.5));

        s.Plot(default, 1.3, color, floor, Math.Max(Math.Max(Hover * 0.8, up), 0), March);
        s.Pool(default, 1.3, color, Math.Max(Hover * 0.6, up * 0.7) * (1 - whole * 0.4));
        s.Ripple(default, B, 1.6, s.Danger, hit);
        if (IsFixing) s.Runner(Stage.Around(default, 1.3, 1.3), Now / 2.4, 0.3, s.Accent, up);

        using var fade = s.Faded(arrive * 1.6);
        var drop = (1 - arrive) * 0.7;
        s.Shadow(default, B, drop, floor);
        s.Ripple(default, B, 1.7, s.Success, Curve.Phase(fix, 0.62, 1.2, Curve.Linear));
        for (var i = 0; i < Off.Length; i++)
        {
            var (_, high, at) = Where(i, t, fix, up);
            s.Shadow(new Spot(at.X, at.Y, 0), B / N, high, floor * Math.Clamp(t * 3 - 1.1, 0, 1) * (1 - Curve.Phase(fix, 0.03 * i, 0.03 * i + 0.3)));
        }

        // The rest of the block shivers when it breaks.
        var shiver = MotionReduced ? 0 : Math.Sin(hit * 40) * (1 - hit) * (hit > 0 ? 0.025 : 0);
        var flash = Curve.Phase(fix, 0.6, 0.72) * (1 - Curve.Phase(fix, 0.72, 1.3));
        if (hit <= 0 || fix > 0.66) s.Block(block, new Spot(0, 0, drop), B, new Dress { Light = Math.Max(flash * 1.6, Hover * 0.5) });
        else s.Pieces(block, new Spot(shiver, -shiver, drop), B, N, (x, y, z) =>
        {
            var i = Array.FindIndex(Off, o => o.X == x && o.Y == y && o.Z == z);
            var light = Math.Max(flash * 1.6, Hover * 0.5);
            if (i < 0) return new Bit(default, Light: light);
            var (bit, _, _) = Where(i, t, fix, up);
            return bit with { Light = light };
        });
        if (fix > 0)
            s.Badge(s.P(B, B, 0.42), s.Success, s.IsLight ? Colors.White : s.OnAccent, Curve.Phase(fix, 0.75, 1.4, Curve.Linear));
    }

    /// <summary>Where a piece that came off is now, how high over the floor, and where on it.</summary>
    private (Bit Bit, double High, Spot At) Where(int i, double t, double fix, double up)
    {
        var (x, y, z, rest, yaw) = Off[i];
        const double h = B / N;
        var home = new Spot((2 * x - N + 1) * h, (2 * y - N + 1) * h, 2 * z * h);
        // Thrown out in an arc when it breaks.
        var thrown = Curve.Phase(t, 0.36 + 0.012 * i, 0.9 + 0.03 * i, Curve.OutCubic);
        var arc = Math.Sin(Math.PI * Math.Pow(thrown, 0.8)) * (0.35 + 0.3 * ConfirmScene.Chance(i));
        var at = Spot.Mix(home, rest, thrown) + new Spot(0, 0, thrown is > 0 and < 1 ? arc : 0);
        var turn = yaw * thrown;
        // Picked up while it's being fixed (or a little, under the pointer).
        var float_ = Spot.Mix(rest, home + new Spot(0.35, 0.35, 0.25), 0.5) + new Spot(0, 0, 0.25 + 0.05 * Bob(i * 0.23, 2.2));
        at = Spot.Mix(at, float_, up) + new Spot(0, 0, (1 - up) * Hover * Math.Max(0, 0.1 + 0.03 * Bob(i * 0.23, 2.2)) * thrown);
        turn = Curve.Mix(turn, yaw * 0.4, up);
        // Then home.
        var back = Curve.Phase(fix, 0.03 * i, 0.03 * i + 0.36, Curve.InOut);
        at = Spot.Mix(at, home, back) + new Spot(0, 0, Math.Sin(Math.PI * back) * 0.18 * (1 - up));
        turn *= 1 - back;
        return (new Bit(at - home, Yaw: turn), at.Z, at);
    }
}
