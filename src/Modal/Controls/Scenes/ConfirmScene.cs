using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Modal.Controls.Scenes;

/// <summary>What saying yes does to the thing in the picture.</summary>
public enum ConfirmAct
{
    /// <summary>It's gone for good: it breaks into pieces.</summary>
    Break,

    /// <summary>It goes to the Recycle Bin: the floor opens and it drops through, whole.</summary>
    Recycle,

    /// <summary>Another one takes its place, and pushes it out through the floor.</summary>
    Swap,

    /// <summary>What was changed comes off it, and the rest stays.</summary>
    Shed,

    /// <summary>A player signs out: they turn and go.</summary>
    Leave,

    /// <summary>A player is thrown out.</summary>
    Kick,

    /// <summary>What it's joined to stays, but no longer joined.</summary>
    Cut,

    /// <summary>Something new lands on an empty place.</summary>
    Land,
}

/// <summary>A question's picture: what it's about, what saying yes does to it, and what comes instead (for a swap).</summary>
public sealed record ConfirmPicture(ConfirmAct Act, BlockArt Block, BlockArt? Next = null);

/// <summary>
/// The picture over a yes-or-no question. The thing it's about stands there as a block; with the pointer (or the
/// keyboard) on the button it shows what's about to happen, and takes it back when the pointer leaves; pressing the
/// button does it, while the pop-up is on its way out.
/// </summary>
public sealed class ConfirmScene : BlockScene
{
    public static readonly StyledProperty<ConfirmPicture?> PictureProperty = AvaloniaProperty.Register<ConfirmScene, ConfirmPicture?>(nameof(Picture));

    /// <summary>How long the pop-up stays for it after the button was pressed. What was asked for is already being done.</summary>
    public static readonly TimeSpan Stays = TimeSpan.FromSeconds(0.42);

    private const double B = 0.5, Room = 1.0, DoneLength = 1.0;

    private readonly Glide _armed, _done, _look;

    public ConfirmScene()
    {
        _armed = New();
        _done = New();
        _look = New();
    }

    public ConfirmPicture? Picture { get => GetValue(PictureProperty); set => SetValue(PictureProperty, value); }

    private bool IsHead => Picture?.Block.IsHead == true;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PictureProperty)
        {
            if (change.OldValue is ConfirmPicture was) Watch(was, false);
            if (change.NewValue is ConfirmPicture now) Watch(now, true);
            Wake();
        }
        else if (change.Property == IsArmedProperty)
        {
            if (IsDone) return;
            _armed.To(IsArmed ? 1 : 0, IsArmed ? 0.55 : 0.32);
            Look();
        }
        else if (change.Property == IsDoneProperty && IsDone)
        {
            _armed.To(1, 0.12);
            _done.To(DoneLength, DoneLength, Curve.Linear);
        }
    }

    private void Watch(ConfirmPicture picture, bool on)
    {
        foreach (var art in new[] { picture.Block, picture.Next })
            if (art is null) continue;
            else if (on) art.Changed += Wake;
            else art.Changed -= Wake;
    }

    protected override void OnPointed() => Look();

    /// <summary>A head follows the pointer, and turns to the way out when it's about to go.</summary>
    private void Look()
    {
        if (!IsHead) return;
        var to = IsArmed && Picture!.Act == ConfirmAct.Leave ? -Math.PI / 2
            : IsHovered ? -Math.PI / 4 - Math.Clamp((Pointer.X - Bounds.Width / 2) / 150, -1, 1) * 0.75
            : 0;
        if (Math.Abs(to - _look.Target) > 0.004) _look.To(to, IsHovered && !IsArmed ? 0.3 : 0.5, Curve.OutCubic);
    }

    internal override void Draw(Stage s)
    {
        if (Picture is not { } picture) return;
        var arrive = Curve.Phase(Intro.Value, 0, 0.55);
        var floor = Curve.Phase(Intro.Value, 0.12, IntroLength);
        var armed = _armed.Value;
        var t = _done.Value;
        // Under the pointer it lifts off the floor and bobs, until something is about to happen to it.
        var lift = (1 - armed) * (1 - Press) * Hover * (0.13 + 0.035 * Bob());
        var drop = (1 - arrive) * 0.7;
        using (s.Faded(arrive * 1.6))
            switch (picture.Act)
            {
                case ConfirmAct.Break: Break(s, picture, floor, armed, t, lift + drop); break;
                case ConfirmAct.Recycle: Recycle(s, picture, floor, armed, t, lift + drop); break;
                case ConfirmAct.Swap: Swap(s, picture, floor, armed, t, lift + drop); break;
                case ConfirmAct.Shed: Shed(s, picture, floor, armed, t, lift + drop); break;
                case ConfirmAct.Leave: Leave(s, picture, floor, armed, t, lift + drop); break;
                case ConfirmAct.Kick: Kick(s, picture, floor, armed, t, lift + drop); break;
                case ConfirmAct.Cut: Cut(s, picture, floor, armed, t, lift, drop); break;
                case ConfirmAct.Land: Land(s, picture, floor, armed, t, drop); break;
            }
    }

    private Dress Lit(double yaw = 0) => new() { Light = Hover * (1 - _armed.Value), Yaw = yaw };

    private void Break(Stage s, ConfirmPicture picture, double floor, double armed, double t, double z)
    {
        var gone = Curve.Phase(t, 0.05, 0.5);
        var color = s.Accent.Towards(s.Danger, armed);
        s.Plot(default, Room, color, floor * (1 - gone), Math.Max(Hover, armed), March);
        s.Pool(default, Room, color, Math.Max(Hover, armed * 0.8) * (1 - gone));
        s.Shadow(default, B * (1 + 0.1 * armed), z, floor * (1 - Curve.Phase(t, 0, 0.3)));
        if (t >= DoneLength) return;
        if (armed <= 0.001)
        {
            s.Block(picture.Block, new Spot(0, 0, z), B, Lit(_look.Value));
            return;
        }
        // It comes loose at the seams, with a shiver as it does, and bursts when told to.
        var shiver = MotionReduced ? 0 : Math.Sin(armed * 34) * (1 - armed) * 0.02;
        s.Pieces(picture.Block, new Spot(shiver, -shiver, z), B, 3, (x, y, k) => Loose(x, y, k, armed, t, 3));
    }

    /// <summary>One of the pieces of a block: a little apart, then thrown out, down to the floor and gone.</summary>
    internal static Bit Loose(int x, int y, int z, double apart, double t, int n)
    {
        var mid = (n - 1) / 2.0;
        var (dx, dy, dz) = (x - mid, y - mid, z - mid);
        var gap = 0.05 * apart;
        var away = new Spot(dx * gap, dy * gap, (dz + mid) * gap);
        if (t <= 0) return new Bit(away);
        var chance = Chance(x + 7 * y + 31 * z);
        var length = Math.Max(0.6, Math.Sqrt(dx * dx + dy * dy + dz * dz));
        var far = (0.75 + 0.75 * chance) * (1 - Math.Exp(-6.5 * t));
        var up = (0.8 + 1.5 * Chance(3 + x * 5 + y * 11 + z * 17)) * t - 5.4 * t * t;
        var floor = -(2 * z + 1) * (0.5 / n) + 0.06;
        var thrown = new Spot(dx / length * far + (Chance(x * 13 + z) - 0.5) * 0.5 * far, dy / length * far + (Chance(y * 17 + z + 5) - 0.5) * 0.5 * far, Math.Max(floor, dz * 0.25 * (1 - Math.Exp(-8 * t)) + up));
        var shrink = 1 - Curve.Phase(t, 0.2, 0.75 + 0.2 * chance, Curve.InOut);
        return new Bit(away + thrown, shrink, (chance - 0.5) * 5 * t, 0, 1 - Curve.Phase(t, 0.45, 0.9, Curve.Linear));
    }

    /// <summary>A number from 0 to 1 that looks random and is always the same for the same <paramref name="i"/>.</summary>
    internal static double Chance(int i)
    {
        var v = Math.Sin(i * 12.9898 + 4.1414) * 43758.5453;
        return v - Math.Floor(v);
    }

    private void Recycle(Stage s, ConfirmPicture picture, double floor, double armed, double t, double z)
    {
        const double hole = B + 0.2;
        var fall = Curve.Phase(t, 0, 0.34, Curve.In);
        var open = Curve.Out(armed) * (1 - Curve.Phase(t, 0.3, 0.6, Curve.InOut));
        var color = s.Accent.Towards(s.Danger, armed);
        s.Plot(default, Room, color, floor * (1 - Curve.Phase(t, 0.35, 0.8)), Math.Max(Hover, armed), March);
        s.Pool(default, Room, color, Hover * (1 - armed));
        s.Shadow(default, B, z, floor * (1 - armed));
        s.Hole(default, hole, open, color);
        var up = z + 0.32 * armed - (2 * B + 1.1) * fall;
        if (fall >= 1) return;
        if (up >= 0) s.Block(picture.Block, new Spot(0, 0, up), B, Lit(_look.Value));
        else
            using (s.InHole(default, hole))
                s.Block(picture.Block, new Spot(0, 0, up), B, Lit(_look.Value));
    }

    private void Swap(Stage s, ConfirmPicture picture, double floor, double armed, double t, double z)
    {
        s.Fit(2.5, 1.1);
        const double b = 0.5;
        var push = Curve.Phase(t, 0, 0.42, Curve.InOut);
        var landed = Curve.Phase(t, 0.36, 0.95, Curve.Linear);
        s.Plot(default, Room, s.Accent, floor, Math.Max(Hover, armed), March);
        s.Pool(default, Room, s.Accent, Math.Max(Hover, armed * 0.6));
        s.Ripple(default, b, Room * 1.25, s.Accent, landed);
        s.Shadow(default, b, z, floor);
        var top = 2 * b + 0.16;
        if (push < 1)
        {
            s.Hole(default, b + 0.03, push > 0 ? 1 : 0, s.Accent);
            using (push > 0 ? s.InHole(default, b + 0.03) : s.InHole(default, 9))
                s.Block(picture.Block, new Spot(0, 0, z - top * push), b, Lit());
        }
        if (picture.Next is { } next && armed > 0)
            s.Block(next, new Spot(0, 0, z + top * (1 - push) + 0.45 * (1 - armed)), b, new Dress { Fade = Math.Clamp(armed * 1.3, 0, 1) * (0.72 + 0.28 * push) });
    }

    // What isn't saved yet, on the block's top and on the sides that can be seen.
    private static readonly (Spot At, double Size)[] Extras =
    {
        (new(-0.24, -0.26, 2 * B), 0.13), (new(0.2, -0.1, 2 * B), 0.1), (new(-0.06, 0.24, 2 * B), 0.15),
        (new(-0.36, B + 0.1, 0.72), 0.1), (new(0.36, B + 0.08, 0.1), 0.08),
        (new(B + 0.12, 0.05, 0.34), 0.12), (new(B + 0.08, -0.3, 0.66), 0.08),
    };

    private void Shed(Stage s, ConfirmPicture picture, double floor, double armed, double t, double z)
    {
        s.Plot(default, Room, s.Accent, floor, Math.Max(Hover, armed * 0.4), March);
        s.Pool(default, Room, s.Accent, Hover);
        s.Shadow(default, B, z, floor);
        s.Block(picture.Block, new Spot(0, 0, z), B, Lit());
        var bit = BlockArt.Of(s.Accent.Towards(s.Danger, armed));
        for (var i = 0; i < Extras.Length; i++)
        {
            var (at, size) = Extras[i];
            // They come after the block, one by one, and leave the same way.
            var come = Curve.Phase(Intro.Value, 0.3 + 0.045 * i, 0.55 + 0.045 * i, Curve.OutBack);
            var way = at.Z >= 2 * B ? new Spot(at.X * 0.6, at.Y * 0.6, 1) : at.Y > B ? new Spot(0.1, 1, 0.35) : new Spot(1, 0.1, 0.35);
            var loose = way * (0.12 * armed + 0.03 * armed * Bob(i * 0.17, 1.8));
            var off = Math.Max(0, t - 0.025 * i);
            var thrown = way * (1.5 * (1 - Math.Exp(-5 * off))) + new Spot(0, 0, -2.6 * off * off);
            s.Block(bit, at + loose + thrown + new Spot(0, 0, z), size * Math.Min(come, 1.1), new Dress { Spin = (Chance(i) - 0.5) * 6 * off, Fade = 1 - Curve.Phase(off, 0.2, 0.55, Curve.Linear) });
        }
    }

    private void Leave(Stage s, ConfirmPicture picture, double floor, double armed, double t, double z)
    {
        // Two hops to the right and out of the picture.
        const double hop = 0.3;
        var steps = t / hop;
        var along = Math.Min(steps, 3) * 0.75;
        var high = t > 0 ? Math.Abs(Math.Sin(steps * Math.PI)) * 0.34 : 0;
        s.Plot(default, Room, s.Accent, floor * (1 - 0.35 * armed), Hover * (1 - armed), March);
        s.Pool(default, Room, s.Accent, Hover * (1 - armed));
        var at = new Spot(along, 0, 0);
        var fade = 1 - Curve.Phase(t, 0.3, 0.62, Curve.Linear);
        s.Shadow(at, B, z + high, floor * fade);
        s.Block(picture.Block, at + new Spot(0, 0, z + high), B, new Dress { Light = Hover * (1 - armed) * 0.6, Yaw = _look.Value, Fade = fade });
    }

    private void Kick(Stage s, ConfirmPicture picture, double floor, double armed, double t, double z)
    {
        var color = s.Accent.Towards(s.Danger, armed);
        s.Plot(default, Room, color, floor, Math.Max(Hover, armed), March);
        s.Pool(default, Room, color, Math.Max(Hover, armed * 0.6) * (1 - Curve.Phase(t, 0, 0.4)));
        // Pushed to the edge first, then off it.
        var edge = 0.42 * armed;
        var out_ = 2.6 * (1 - Math.Exp(-2.6 * t));
        var high = 3.1 * t - 5.6 * t * t;
        var at = new Spot(edge + out_, -(edge + out_) * 0.55, 0);
        s.Shadow(at, B, z + Math.Max(0, high), floor * (1 - Curve.Phase(t, 0.05, 0.3)));
        s.Block(picture.Block, at + new Spot(0, 0, z + high), B, new Dress
        {
            Light = Hover * (1 - armed) * 0.6, Yaw = _look.Value, Spin = 3.4 * t + 0.05 * armed, Fade = 1 - Curve.Phase(t, 0.35, 0.75, Curve.Linear),
        });
    }

    private static readonly Spot[] Copies = { new(0.05, -1.75, 0), new(1.25, -1.45, 0), new(1.6, -0.2, 0) };

    private void Cut(Stage s, ConfirmPicture picture, double floor, double armed, double t, double lift, double drop)
    {
        s.Fit(1.7, 1.55, 3.6);
        var from = new Spot(-1.05, 1.05, 0);
        var color = s.Accent.Towards(s.Danger, armed);
        s.Plot(from, 0.75, s.Accent, floor, Hover, March);
        // Each line opens in the middle, and draws back to both ends when it's cut.
        var gap = 0.12 * armed + 0.38 * Curve.Phase(t, 0, 0.35);
        var drawn = Curve.Phase(Intro.Value, 0.3, 0.75);
        for (var i = 0; i < Copies.Length; i++)
        {
            var to = Copies[i];
            var line = to - from;
            var (start, end) = (from + line * 0.3, from + line * 0.78);
            if (gap < 0.5)
            {
                s.Dash(start, Spot.Mix(start, end, 0.5 - gap), color.Faded(0.9), drawn, March);
                s.Dash(Spot.Mix(start, end, 0.5 + gap), end, color.Faded(0.9), drawn, March);
            }
        }
        s.Shadow(from, 0.42, lift + drop, floor);
        s.Block(picture.Block, from + new Spot(0, 0, lift + drop), 0.42, Lit());
        for (var i = 0; i < Copies.Length; i++)
        {
            var come = Curve.Phase(Intro.Value, 0.2 + 0.07 * i, 0.6 + 0.07 * i);
            s.Plot(Copies[i], 0.36, s.Accent, floor, 0, 0);
            s.Shadow(Copies[i], 0.2, (1 - come) * 0.5, floor);
            s.Block(picture.Block, Copies[i] + new Spot(0, 0, (1 - come) * 0.5), 0.2, new Dress { Fade = Math.Clamp(come * 1.6, 0, 1) });
        }
    }

    private void Land(Stage s, ConfirmPicture picture, double floor, double armed, double t, double drop)
    {
        s.Fit(2.2, 1.1);
        const double b = 0.46;
        var down = Curve.Phase(t, 0, 0.3, Curve.In);
        var high = (0.62 - 0.3 * armed + 0.035 * Bob() * Math.Max(Hover, armed)) * (1 - down);
        s.Plot(default, Room, s.Accent, floor, Math.Max(Hover, armed), March);
        s.Pool(default, Room, s.Accent, Math.Max(Hover, armed));
        s.Ghost(default, b, s.Accent, floor * (1 - down) * (0.6 + 0.4 * armed), March);
        s.Shadow(default, b, high, floor);
        s.Ripple(default, b, Room * 1.25, s.Accent, Curve.Phase(t, 0.28, 0.8, Curve.Linear));
        s.Block(picture.Block, new Spot(0, 0, high + drop), b, Lit());
    }
}
