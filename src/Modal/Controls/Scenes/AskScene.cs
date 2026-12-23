using Avalonia;
using Avalonia.Media;
using Modal.UI.Icons;

namespace Modal.Controls.Scenes;

/// <summary>What a request does once it's let through.</summary>
public enum AskAct
{
    /// <summary>It goes into what's there and changes something about it.</summary>
    Into,

    /// <summary>It becomes something that isn't there yet.</summary>
    New,

    /// <summary>What's there is deleted for good.</summary>
    Break,

    /// <summary>What's there goes, and can be put back: the floor opens and it drops through, whole.</summary>
    Drop,
}

/// <summary>
/// A module's request as a picture: an icon for what it wants (or <paramref name="What"/>, the thing itself), what that
/// would happen to, and what it does to it.
/// </summary>
public sealed record AskPicture(LucideIconKind Icon, BlockArt Target, AskAct Act = AskAct.Into, BlockArt? What = null)
{
    private static readonly Color Slate = Color.Parse("#566474");
    private static BlockArt? _website, _modpack, _screenshot;

    /// <summary>A website, a modpack that's only an address, and a screenshot until it's read.</summary>
    public static BlockArt Website => _website ??= BlockArt.For(LucideIconKind.Globe, Slate);
    public static BlockArt Modpack => _modpack ??= BlockArt.For(LucideIconKind.Package, Slate);
    public static BlockArt Screenshot => _screenshot ??= BlockArt.For(LucideIconKind.Image, Slate);
}

/// <summary>
/// The picture over a module's question. The module on the left has sent a request to the thing on the right, and Modal
/// holds it in the middle, behind glass. On the button the glass starts to go down; saying yes lets the request through.
/// </summary>
public sealed class AskScene : BlockScene
{
    public static readonly StyledProperty<BlockArt?> BlockProperty = AvaloniaProperty.Register<AskScene, BlockArt?>(nameof(Block));
    public static readonly StyledProperty<AskPicture?> PictureProperty = AvaloniaProperty.Register<AskScene, AskPicture?>(nameof(Picture));
    public static readonly StyledProperty<bool> IsDangerProperty = AvaloniaProperty.Register<AskScene, bool>(nameof(IsDanger));

    /// <summary>How long the pop-up stays once it was allowed. What was allowed is already being done.</summary>
    public static readonly TimeSpan Stays = TimeSpan.FromSeconds(0.7);

    private static readonly Spot Asks = new(-1.55, 1.55, 0), Gate = default, There = new(1.55, -1.55, 0);
    private const double Room = 0.78, B = 0.44, Small = 0.25, Box = 0.42, Tall = 0.86, Lands = 0.4, Lift = 0.26;

    private readonly Glide _armed, _done;
    private (Color Color, BlockArt Art)? _request;

    public AskScene()
    {
        _armed = New();
        _done = New();
    }

    /// <summary>The module: its icon on its color.</summary>
    public BlockArt? Block { get => GetValue(BlockProperty); set => SetValue(BlockProperty, value); }
    public AskPicture? Picture { get => GetValue(PictureProperty); set => SetValue(PictureProperty, value); }

    /// <summary>Modal warns about it in red.</summary>
    public bool IsDanger { get => GetValue(IsDangerProperty); set => SetValue(IsDangerProperty, value); }

    protected override double IntroSeconds => 1.05;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PictureProperty)
        {
            if (change.OldValue is AskPicture was) Watch(was, false);
            if (change.NewValue is AskPicture now) Watch(now, true);
            _request = null;
            Wake();
        }
        else if (change.Property == BlockProperty || change.Property == IsDangerProperty) Wake();
        else if (change.Property == IsArmedProperty && !IsDone) _armed.To(IsArmed ? 1 : 0, IsArmed ? 0.45 : 0.32);
        else if (change.Property == IsDoneProperty && IsDone)
        {
            _armed.To(1, 0.12);
            _done.To(1.4, 1.4, Curve.Linear);
        }
    }

    private void Watch(AskPicture picture, bool on)
    {
        foreach (var art in new[] { picture.Target, picture.What })
            if (art is null) continue;
            else if (on) art.Changed += Wake;
            else art.Changed -= Wake;
    }

    internal override void Draw(Stage s)
    {
        if (Block is not { } block || Picture is not { } picture) return;
        s.Fit(1.45, 1.0, 4.75);
        var t = Intro.Value;
        var floor = Curve.Phase(t, 0, 0.5);
        var armed = _armed.Value;
        var done = _done.Value;
        var tone = IsDanger ? s.Danger : s.Accent;
        var landed = Curve.Phase(done, Lands, Lands + 0.7, Curve.Linear);
        var flash = done > Lands ? 1 - Curve.Phase(done, Lands, Lands + 0.6) : 0;
        var breaks = picture.Act == AskAct.Break;
        var drops = picture.Act == AskAct.Drop;
        var gone = breaks || drops ? Curve.Phase(done, Lands, Lands + 0.5) : 0;

        // The floor: the module's place, Modal's in the middle, and the thing it's about.
        s.Plot(Asks, Room, s.Muted, floor, Hover * 0.6, March);
        s.Plot(Gate, 0.62, tone, Curve.Phase(t, 0.1, 0.6), Math.Max(Hover, armed), March);
        s.Pool(Gate, 0.62, tone, Math.Max(0.35, Math.Max(Hover, armed)) * floor * (1 - Curve.Phase(done, 0.2, 0.6)));
        var end = s.Muted.Towards(tone, armed);
        s.Plot(There, Room, end, floor * (1 - gone), armed, March);
        s.Pool(There, Room, tone, Math.Max(armed * 0.6, flash) * (1 - gone));

        var way = There - Asks;
        Spot At(double part) => Asks + way * part;
        s.Dash(At(0.255), At(0.395), tone.Faded(0.9), Curve.Phase(t, 0.3, 0.7), March, 2);
        s.Dash(At(0.605), At(0.745), end.Faded(0.9), Curve.Phase(t, 0.45, 0.8), March * armed, 2);
        if (breaks || picture.Act == AskAct.Into) s.Ripple(There, B, Room * 1.25, tone, landed);

        // Who asks.
        var arrive = Curve.Phase(t, 0, 0.5);
        var lift = Hover * (1 - Press) * (0.1 + 0.03 * Bob());
        using (s.Faded(arrive * 1.6))
        {
            var z = lift + (1 - arrive) * 0.7;
            s.Shadow(Asks, B, z, floor);
            s.Block(block, Asks + new Spot(0, 0, z), B, new Dress { Light = Hover * 0.6 });
        }

        // The request: out of the module and into the glass, and from there on once it's allowed.
        var comes = Curve.Phase(t, 0.32, 0.8, Curve.InOut);
        var goes = Curve.Phase(done, 0.08, Lands, Curve.InOut);
        var isNew = picture.Act == AskAct.New;
        var top = isNew ? 0 : 2 * B + (drops ? Lift : 0);
        var hop = 0.42 * Math.Sin(Math.PI * comes) * (comes < 1 ? 1 : 0) + 0.5 * Math.Sin(Math.PI * goes);
        var rests = 0.16 + 0.03 * Bob(0.4) + 0.14 * armed * (1 - goes);
        var where = goes > 0 ? Spot.Mix(Gate, There, goes) : Spot.Mix(Asks, Gate, comes);
        var high = hop + (goes > 0 ? Curve.Mix(rests, top, goes) : rests * comes);
        var size = isNew ? Curve.Mix(Small, B, Curve.Phase(done, 0.2, Lands + 0.05)) : Small * (1 - 0.6 * Curve.Phase(done, 0.3, Lands, Curve.Linear));
        var isThere = comes > 0 && (done < Lands || isNew);
        void Request()
        {
            if (!isThere) return;
            s.Shadow(where, size, high, 1);
            var art = isNew && done >= 0.2 ? picture.Target : picture.What ?? Icon(picture, tone);
            s.Block(art, where + new Spot(0, 0, high), size, new Dress { Light = Math.Max(armed * 0.5, flash), Fade = Math.Clamp(comes * 4, 0, 1) });
        }

        // Its glass: the two sides behind it, it, and the two in front.
        var up = Tall * Curve.Phase(t, 0.72, 1.05) * (1 - 0.42 * armed * (1 - Curve.Phase(done, 0, 0.16))) * (1 - Curve.Phase(done, 0, 0.16));
        var (far, left, right, near) = (Gate + new Spot(-Box, -Box, 0), Gate + new Spot(-Box, Box, 0), Gate + new Spot(Box, -Box, 0), Gate + new Spot(Box, Box, 0));
        var glass = up > 0.01 ? 1.0 : 0;
        s.Glass(far, left, up, tone, 0.55 * glass, 0);
        s.Glass(far, right, up, tone, 0.55 * glass, 0);
        if (goes <= 0) Request();
        s.Glass(left, near, up, tone, glass, 0.25 * Hover);
        s.Glass(right, near, up, tone, glass * 0.85, 0.25 * Hover);

        // What it's about.
        var comesTo = Curve.Phase(t, 0.1, 0.6);
        using (s.Faded(comesTo * 1.6))
        {
            if (isNew) s.Ghost(There, B, end, 0.9 * (1 - Curve.Phase(done, 0.2, Lands)), March * armed);
            else if (breaks && done > Lands)
            {
                var since = done - Lands;
                if (since < 1) s.Pieces(picture.Target, There, B, 3, (x, y, k) => ConfirmScene.Loose(x, y, k, 1, since, 3));
            }
            else if (drops)
            {
                const double hole = B + 0.16;
                var falls = Curve.Phase(done, Lands, Lands + 0.3, Curve.In);
                s.Shadow(There, B, (1 - comesTo) * 0.7, floor * (1 - armed));
                s.Hole(There, hole, armed * (1 - Curve.Phase(done, Lands + 0.25, Lands + 0.55, Curve.InOut)), tone);
                var z = (1 - comesTo) * 0.7 + Lift * armed - (2 * B + 1.1) * falls;
                if (z >= 0) s.Block(picture.Target, There + new Spot(0, 0, z), B, new Dress { Light = armed * 0.35 });
                else if (falls < 1)
                    using (s.InHole(There, hole))
                        s.Block(picture.Target, There + new Spot(0, 0, z), B, new Dress { Light = flash * 0.6 });
            }
            else
            {
                var fall = (1 - comesTo) * 0.7;
                var breath = done > Lands ? Math.Sin(Math.PI * Curve.Phase(done, Lands, Lands + 0.28, Curve.Linear)) * 0.05 : 0;
                s.Shadow(There, B, fall, floor);
                if (breaks && armed > 0.001) s.Pieces(picture.Target, There + new Spot(0, 0, fall), B, 3, (x, y, k) => ConfirmScene.Loose(x, y, k, armed, 0, 3));
                else s.Block(picture.Target, There + new Spot(0, 0, fall), B * (1 + breath), new Dress { Light = Math.Max(flash * 1.4, armed * 0.35) });
            }
        }
        if (goes > 0) Request();
    }

    private BlockArt Icon(AskPicture picture, Color tone)
    {
        if (_request is not { } made || made.Color != tone) _request = made = (tone, BlockArt.For(picture.Icon, tone));
        return made.Art;
    }
}
