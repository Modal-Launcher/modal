using Avalonia;
using Avalonia.Input;
using Avalonia.Media;

namespace Modal.Controls.Scenes;

/// <summary>
/// The picture over the note about the font exploit: letters on their way to the game. A bad one breaks against the
/// glass in front of it, a good one goes through. It plays once when the pop-up opens, and again when it's pressed.
/// </summary>
public sealed class FontScene : BlockScene
{
    private const double B = 0.44, Wall = 0.86, Length = 3.6;

    private static readonly BlockArt Game = Grass();
    private readonly Glide _play;
    private BlockArt? _bad, _good;
    private Color _badColor, _goodColor;

    public FontScene() => _play = New();

    protected override void OnIntro() => _play.To(Length, Length, Curve.Linear, 0.55);

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (MotionReduced || _play.IsRunning) return;
        _play.Set(0);
        _play.To(Length, Length, Curve.Linear);
    }

    internal override void Draw(Stage s)
    {
        s.Fit(1.42, 1.85, shift: 0.42);
        var arrive = Curve.Phase(Intro.Value, 0, 0.55);
        var floor = Curve.Phase(Intro.Value, 0.12, IntroLength);
        var t = _play.Value;
        Colors_(s);

        // The way in, from the left, and the ground the game stands on.
        s.Dash(new Spot(0, 3.1, 0), new Spot(0, Wall, 0), s.Accent.Faded(0.35), floor, March);
        s.Plot(default, Wall, s.Accent, floor, Hover, March);
        s.Pool(default, Wall, s.Accent, Hover);

        var lift = (1 - arrive) * 0.7 + Hover * (0.08 + 0.02 * Bob()) * (1 - Press);
        s.Shadow(default, B, lift, floor);
        using (s.Faded(arrive * 1.6)) s.Block(Game, new Spot(0, -0.12, lift), B, new Dress { Light = Hover * 0.7 });

        // The good one, after the bad one is gone: through the glass and up to the game.
        const double come = 1.75, through = 2.5;
        var walk = Curve.Phase(t, come, through + 0.3, Curve.InOut);
        var good = Spot.Mix(new Spot(0, 2.75, 0), new Spot(0, 0.58, 0), walk);
        var inside = good.Y < Wall;
        if (inside) Letter(s, _good!, good, Curve.Phase(t, come, come + 0.25), 0);

        // The glass: it lights up when it's hit, and a little when it lets one through.
        const double hit = 1.02;
        var struck = t < hit ? 0 : 1 - Curve.Phase(t, hit, hit + 0.7);
        var passed = Math.Max(0, 1 - Math.Abs(good.Y - Wall) / 0.35) * (walk is > 0 and < 1 ? 1 : 0);
        var tone = s.Accent.Towards(s.Danger, struck);
        s.Glass(new Spot(-Wall, Wall, 0), new Spot(Wall, Wall, 0), 1.25, tone, floor, Math.Max(struck, passed * 0.7));

        if (!inside && t > come) Letter(s, _good!, good, Curve.Phase(t, come, come + 0.25), 0);

        // The bad one: faster and faster, into the glass.
        var run = Curve.Phase(t, 0.2, hit, x => x * x * (1.6 - 0.6 * x));
        if (t < hit) Letter(s, _bad!, Spot.Mix(new Spot(0, 2.95, 0), new Spot(0, Wall + 0.12, 0), run), Curve.Phase(t, 0.2, 0.42), 0);
        else if (t < hit + 0.95)
        {
            var after = t - hit;
            s.Ripple(new Spot(0, Wall + 0.12, 0), 0.2, 0.7, s.Danger, Curve.Phase(after, 0, 0.5, Curve.Linear));
            s.Pieces(_bad!, new Spot(0, Wall + 0.22, 0), 0.27, 3, (x, y, z) =>
            {
                var bit = ConfirmScene.Loose(x, y, z, 1, after, 3);
                // It bounces back the way it came.
                return bit with { Away = new Spot(bit.Away.X * 0.6, Math.Abs(bit.Away.Y) * 0.75 + 0.15 * (1 - Math.Exp(-6 * after)), bit.Away.Z * 0.6) };
            });
        }
        s.Badge(s.P(Wall, -Wall * 0.1, 1.02), s.Success, s.IsLight ? Colors.White : s.OnAccent, Curve.Phase(t, through + 0.2, through + 0.85, Curve.Linear), radius: 13);
    }

    private static void Letter(Stage s, BlockArt art, Spot at, double there, double high)
    {
        if (there <= 0) return;
        var hop = Math.Abs(Math.Sin(at.Y * Math.PI * 1.6)) * 0.12;
        s.Shadow(at, 0.27, hop, there);
        s.Block(art, at + new Spot(0, 0, hop + high), 0.27, new Dress { Fade = there });
    }

    private void Colors_(Stage s)
    {
        if (_bad is null || _badColor != s.Danger) _bad = BlockArt.Glyph("a", _badColor = s.Danger);
        if (_good is null || _goodColor != s.Accent) _good = BlockArt.Glyph("a", _goodColor = s.Accent);
    }

    /// <summary>A block of ground, in Modal's own squares (the ones of the block icons).</summary>
    private static BlockArt Grass()
    {
        Color C(string hex) => Color.Parse(hex);
        return BlockArt.Squares(C("#79C24A"), C("#8F6239"),
            (x, y) => new[] { C("#79C24A"), C("#6AB23F"), C("#8ACF58") }[Grain(x, y)],
            (x, y) => y < 2 + Grain(x, 1) % 2 ? new[] { C("#62A93A"), C("#578F33") }[Grain(x, y) % 2] : new[] { C("#8F6239"), C("#7E5431"), C("#9B6E44") }[Grain(x, y)]);
    }

    private static int Grain(int x, int y) => (int)(ConfirmScene.Chance(x * 7 + y * 13 + 3) * 3);
}
