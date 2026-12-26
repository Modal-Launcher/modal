using Avalonia;
using Avalonia.Media;

namespace Modal.Controls.Scenes;

/// <summary>
/// The picture over an install that was stopped for malware: what was going to be installed, as a block with its own
/// picture. A light goes down through it and what's bad comes up red, all of it or the pieces of it that are. Then a
/// glass box shuts around it, like the sandbox's, and a cross is stamped on. Under the pointer the block throws itself
/// at the glass. Closing the pop-up breaks it up, and the place it was meant for stays empty.
/// </summary>
public sealed class BlockedScene : BlockScene
{
    public static readonly StyledProperty<BlockArt?> BlockProperty = AvaloniaProperty.Register<BlockedScene, BlockArt?>(nameof(Block));
    public static readonly StyledProperty<int> PartsProperty = AvaloniaProperty.Register<BlockedScene, int>(nameof(Parts));
    public static readonly StyledProperty<int> PointedProperty = AvaloniaProperty.Register<BlockedScene, int>(nameof(Pointed), -1);

    public static readonly TimeSpan Stays = TimeSpan.FromSeconds(0.6);

    // The box is 2·Box wide and Tall high, the block 2·Half on each side: the sandbox's own sizes.
    private const double Box = 1, Tall = 1.15, Half = 0.42;

    // The entrance, in seconds.
    private const double ScanFrom = 0.5, ScanTo = 1.1, WallsFrom = 1.1, WallsTo = 1.6, LidFrom = 1.5, LidTo = 1.85, RoundTo = 2.6, StampFrom = 1.95, StampTo = 2.6;

    /// <summary>How long one go at the glass takes under the pointer, and when in it the glass is hit.</summary>
    private const double Go = 1.3, Hit = 0.3;

    /// <summary>Which pieces are bad when it isn't all of it, on the sides that are seen, and the way each comes out.</summary>
    private static readonly (int X, int Y, int Z, Spot Out)[] Bad =
    {
        (1, 2, 1, new(0, 1, 0)), (2, 0, 1, new(1, 0, 0)), (1, 0, 2, new(0, 0, 1)), (0, 2, 0, new(0, 1, 0)), (2, 2, 2, new(1, 0, 0)),
    };

    private readonly Glide _armed, _done;
    private readonly Glide[] _pointed;

    public BlockedScene()
    {
        _armed = New();
        _done = New();
        _pointed = Bad.Select(_ => New()).ToArray();
    }

    /// <summary>What was going to be installed.</summary>
    public BlockArt? Block { get => GetValue(BlockProperty); set => SetValue(BlockProperty, value); }

    /// <summary>How many things in it are malware, or 0 when it's malware itself.</summary>
    public int Parts { get => GetValue(PartsProperty); set => SetValue(PartsProperty, value); }

    /// <summary>The one in the list under the pointer, or -1.</summary>
    public int Pointed { get => GetValue(PointedProperty); set => SetValue(PointedProperty, value); }

    protected override double IntroSeconds => RoundTo + 0.3;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BlockProperty)
        {
            if (change.OldValue is BlockArt was) was.Changed -= Wake;
            if (change.NewValue is BlockArt now) now.Changed += Wake;
            Wake();
        }
        else if (change.Property == PartsProperty) Wake();
        else if (change.Property == IsArmedProperty && !IsDone) _armed.To(IsArmed ? 1 : 0, IsArmed ? 0.5 : 0.32);
        else if (change.Property == PointedProperty)
            for (var i = 0; i < _pointed.Length; i++)
            {
                var on = i == Pointed ? 1 : 0;
                if (_pointed[i].Target != on) _pointed[i].To(on, on == 1 ? 0.28 : 0.35, Curve.OutCubic);
            }
        else if (change.Property == IsDoneProperty && IsDone)
        {
            _armed.To(1, 0.1);
            _done.To(1, 1, Curve.Linear);
        }
    }

    internal override void Draw(Stage s)
    {
        s.Fit(Tall + Box + 0.2, Box + 0.25);
        var t = Intro.Value;
        var done = _done.Value;
        var open = Curve.Phase(done, 0.05, 0.5, Curve.InOut); // the box goes away with what was in it
        var floor = Curve.Phase(t, 0.1, IntroLength);
        var drop = Curve.Phase(t, 0, 0.55);
        var found = Curve.Phase(t, ScanTo - 0.15, ScanTo + 0.25);
        var walls = Curve.Phase(t, WallsFrom, WallsTo, Curve.InOut) * (1 - open);
        var lid = Curve.Phase(t, LidFrom, LidTo) * (1 - Curve.Phase(done, 0, 0.3));
        // The glass lights up as the lid lands, then settles
        var flash = t >= LidTo - 0.05 ? 1 - Curve.Phase(t, LidTo - 0.05, LidTo + 0.5) : 0;
        var tint = Math.Min(1, Curve.Phase(t, LidTo, LidTo + 0.6) + flash * 0.9);
        var color = s.Accent.Towards(s.Danger, found * (1 - open));

        // Under the pointer it goes for the two near walls in turn: a run-up, the hit, and back to the middle
        var turn = MotionReduced ? 0 : March / 7 / Go;
        var run = turn - Math.Floor(turn);
        var right = (long)Math.Floor(turn) % 2 == 0;
        var free = Hover * walls * (1 - _armed.Value) * (1 - Press);
        var far = (run < Hit ? Curve.Phase(run, 0, Hit, Curve.In) : 1 - Curve.Phase(run, Hit, 0.85, Curve.OutCubic)) * free * (Box - Half - 0.03);
        var hit = run < Hit ? 0 : (1 - Curve.Phase(run, Hit, 0.75)) * free;
        // Caught: it shakes while the walls come up around it
        var shiver = Math.Sin(t * 58) * 0.03 * found * (1 - Curve.Phase(t, WallsFrom, LidTo, Curve.Linear)) * (1 - open);
        var all = Parts <= 0;
        var lift = (all ? 0.16 * _pointed[0].Value * lid : 0) + 0.05 * Math.Sin(Math.PI * Math.Min(1, run / Hit)) * free;
        var at = new Spot((right ? far : 0) + shiver, (right ? 0 : far) - shiver, lift + (1 - drop) * 0.7);

        s.Plot(default, Box, color, floor, Math.Max(Hover, _armed.Value * 0.6) * (1 - open), March, 0.05 + 0.05 * tint * (1 - open));
        s.Pool(at with { Z = 0 }, 0.95, s.Danger, found * (1 - open) * (0.75 + 0.25 * Hover));
        s.Ripple(default, Half, Box, s.Danger, Curve.Phase(t, ScanTo - 0.05, ScanTo + 0.5, Curve.Linear));

        var up = new Spot(0, 0, Tall * walls);
        var lit = 0.25 * tint + 0.15 * Hover;
        s.Glass(new Spot(-Box, -Box, 0), new Spot(-Box, Box, 0), up.Z, color, walls * 0.55, lit);
        s.Glass(new Spot(-Box, -Box, 0), new Spot(Box, -Box, 0), up.Z, color, walls * 0.55, lit);

        s.Shadow(at with { Z = 0 }, Half, at.Z, drop * (1 - Curve.Phase(done, 0, 0.3)));
        if (Block is { } block)
            using (s.Faded(drop * 1.6)) Middle(s, block, at, t, done);

        s.Glass(new Spot(-Box, Box, 0), new Spot(Box, Box, 0), up.Z, color, walls, lit + (right ? 0 : 0.7 * hit));
        s.Glass(new Spot(Box, -Box, 0), new Spot(Box, Box, 0), up.Z, color, walls, lit + (right ? 0.7 * hit : 0));
        // The moving rim is the brightest line while it rises or sinks
        if (walls is > 0.001 and < 0.999) s.Stroke((s.IsLight ? s.Danger : Colors.White).Faded((0.7 * (1 - walls) + 0.2) * Math.Min(1, walls * 6)), 1.6, s.Square(up, Box));
        if (lid > 0.001)
        {
            var top = s.Square(new Spot(0, 0, up.Z + 0.8 * (1 - lid)), Box);
            s.Fill(color.Faded((0.1 + 0.08 * tint) * lid), top);
            s.Stroke(color.Faded(0.85 * lid), 1.4, top);
        }

        // Shut: a light runs once around the seal
        if (t > LidTo && t < RoundTo + 0.3 && open <= 0)
            s.Runner(Stage.Around(new Spot(0, 0, Tall), Box, Box), Curve.Phase(t, LidTo, RoundTo, Curve.InOut), Math.Min(0.32, Curve.Phase(t, LidTo, RoundTo, Curve.InOut)),
                s.Danger, 1 - Curve.Phase(t, RoundTo, RoundTo + 0.3));
        using (s.Faded(1 - Curve.Phase(done, 0, 0.2)))
            s.Badge(s.P(Box, Box, Tall * 0.45), s.Danger, s.IsLight ? Colors.White : s.OnAccent, Curve.Phase(t, StampFrom, StampTo, Curve.Linear), cross: true);
    }

    /// <summary>The block, with the light going down through it: what's above the light has been looked at.</summary>
    private void Middle(Stage s, BlockArt block, Spot at, double t, double done)
    {
        const double over = 0.24;
        var height = Curve.Mix(2 * Half + over, -0.02, Curve.Phase(t, ScanFrom, ScanTo, Curve.InOut));
        var glow = Curve.Phase(t, ScanFrom, ScanFrom + 0.12) * (1 - Curve.Phase(t, ScanTo, ScanTo + 0.15));
        if (glow <= 0.001)
        {
            One(s, block, at, t >= ScanTo ? 1 : 0, t, done);
            return;
        }

        One(s, block, at, 0, t, done);
        var level = new Spot(at.X, at.Y, at.Z + height);
        var sheet = s.Square(level, 0.68);
        s.Fill(s.Accent.Faded(0.3 * glow), sheet);
        s.Stroke(s.Accent.Faded(0.95 * glow), 1.6, sheet);
        if (height >= 2 * Half) return;
        // Above it, once more and over it: that part is nearer than the light
        const double h = Half + 0.01;
        var (low, high) = (level.Z, at.Z + 2 * Half + 0.02);
        Point P(double x, double y, double z) => s.P(at.X + x, at.Y + y, z);
        using (s.C.PushGeometryClip(Stage.Shape(P(-h, h, low), P(h, h, low), P(h, -h, low), P(h, -h, high), P(-h, -h, high), P(-h, h, high))))
            One(s, block, at, 1, t, done);
    }

    /// <summary>All of the block, <paramref name="seen"/> or not yet.</summary>
    private void One(Stage s, BlockArt block, Spot at, double seen, double t, double done)
    {
        var armed = _armed.Value;
        // (On a dark theme the danger color is a pale one, for text: over a picture it takes a deeper one to look red)
        var deep = s.IsLight ? s.Danger : s.Danger.Shaded(0.2);
        var red = deep.Faded(0.74 * seen);
        if (seen <= 0 && armed <= 0.001)
        {
            s.Block(block, at, Half);
            return;
        }
        if (Parts <= 0)
        {
            if (armed <= 0.001) s.Block(block, at, Half, new Dress { Wash = red, Light = 0.5 * _pointed[0].Value + 0.35 * Hover * seen });
            else s.Pieces(block, at, Half, 3, (x, y, z) => Loose(x, y, z) with { Wash = red, Light = 0.35 * Hover });
            return;
        }
        // The ones that are bad come out a little, one after the other
        s.Pieces(block, at, Half, 3, (x, y, z) =>
        {
            var bit = armed > 0.001 ? Loose(x, y, z) : new Bit(default);
            for (var i = 0; i < Bad.Length && i < Parts; i++)
            {
                if (Bad[i] is var bad && (bad.X, bad.Y, bad.Z) != (x, y, z)) continue;
                var away = Curve.OutBack(Curve.Phase(t, ScanTo + 0.06 * i, ScanTo + 0.06 * i + 0.4, Curve.Linear)) * 0.1 * seen + 0.1 * _pointed[i].Value;
                return bit with { Away = bit.Away + Bad[i].Out * away, Wash = deep.Faded(0.84 * seen), Light = 0.6 * _pointed[i].Value };
            }
            return bit with { Light = 0.2 * Hover };
        });

        Bit Loose(int x, int y, int z)
        {
            var bit = ConfirmScene.Loose(x, y, z, armed * 0.8, done, 3);
            return bit with { Away = new Spot(bit.Away.X * 0.7, bit.Away.Y * 0.7, bit.Away.Z) };
        }
    }
}
