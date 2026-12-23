using Avalonia;
using Avalonia.Media;

namespace Modal.Controls.Scenes;

/// <summary>What happens to a mod in a picture of many.</summary>
public enum ModFate
{
    /// <summary>It's there before and after.</summary>
    Stays,

    /// <summary>It's there after, in another version.</summary>
    Changes,

    /// <summary>It's new.</summary>
    Comes,

    /// <summary>It's gone after, or left behind.</summary>
    Goes,
}

/// <summary>One mod in the picture. What it looks like is only made when it's one of those that are shown.</summary>
public sealed class ModCube(Func<BlockArt> art, ModFate fate)
{
    private BlockArt? _art;

    public ModCube(string name, string? iconUrl, ModFate fate) : this(() => BlockArt.FromUrl(iconUrl, BlockArt.For(name)), fate)
    {
    }

    public BlockArt Art => _art ??= art();
    public ModFate Fate { get; } = fate;
}

/// <summary>
/// What a change does to a lot of mods. With <see cref="From"/>, they move from one tray to another (another loader):
/// what doesn't come along stays behind, gray. Without it there's one tray, and they change on it.
/// </summary>
/// <param name="From">The first tray's color, or null for one tray.</param>
/// <param name="FromName">Written on its edge.</param>
public sealed record ModsPicture(Color? From, string FromName, Color To, string ToName, IReadOnlyList<ModCube> Mods);

/// <summary>
/// The picture over a list of changes to mods: each one is a small block with its own picture on it. It plays through
/// what will happen once, when the list is there; the rest is up to the button.
/// </summary>
public sealed class ModsScene : BlockScene
{
    public static readonly StyledProperty<ModsPicture?> PictureProperty = AvaloniaProperty.Register<ModsScene, ModsPicture?>(nameof(Picture));
    public static readonly StyledProperty<bool> IsLookingProperty = AvaloniaProperty.Register<ModsScene, bool>(nameof(IsLooking));

    /// <summary>How long the pop-up stays once the button was pressed.</summary>
    public static readonly TimeSpan Stays = TimeSpan.FromSeconds(0.4);

    /// <summary>With more mods than this, each block stands for more than one of them.</summary>
    public const int Most = 32;

    private const double Half = 0.165, Step = 0.4, Start = 0.85, Way = 0.55;

    private readonly Glide _play, _armed, _done, _looking;
    private IReadOnlyList<ModCube> _shown = Array.Empty<ModCube>();
    private double _wave;

    public ModsScene()
    {
        _play = New();
        _armed = New();
        _done = New();
        _looking = New();
    }

    public ModsPicture? Picture { get => GetValue(PictureProperty); set => SetValue(PictureProperty, value); }

    /// <summary>The mods are still being looked up.</summary>
    public bool IsLooking { get => GetValue(IsLookingProperty); set => SetValue(IsLookingProperty, value); }

    protected override bool IsWorking => IsLooking;

    private double Stagger => Math.Min(0.05, 0.9 / Math.Max(1, _shown.Count));
    private double Length => Start + Stagger * _shown.Count + Way + 0.5;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PictureProperty)
        {
            foreach (var cube in _shown) cube.Art.Changed -= Wake;
            var was = (change.OldValue as ModsPicture)?.Mods;
            _shown = Fewer(Picture?.Mods ?? Array.Empty<ModCube>());
            foreach (var cube in _shown) cube.Art.Changed += Wake;
            // It was played, and something in the list was changed since: how it ends up, without starting over.
            if (was is { Count: > 0 } && _shown.Count > 0) _play.Set(Length);
            else if (_shown.Count > 0)
            {
                _play.Set(0);
                _play.To(Length, Length, Curve.Linear, Intro.Value < 0.3 ? 0.3 : 0);
            }
            else _play.Set(0);
        }
        else if (change.Property == IsLookingProperty)
        {
            _looking.To(IsLooking ? 1 : 0, 0.35);
            Wake();
        }
        else if (change.Property == IsArmedProperty && !IsDone) _armed.To(IsArmed ? 1 : 0, IsArmed ? 0.4 : 0.35);
        else if (change.Property == IsDoneProperty && IsDone) _done.To(1, 1, Curve.Linear);
    }

    protected override void OnPointed() => _wave = Pointer.X;

    /// <summary>No more than fit, each kind still there and as big a part as it was.</summary>
    internal static IReadOnlyList<ModCube> Fewer(IReadOnlyList<ModCube> mods)
    {
        var order = new[] { ModFate.Changes, ModFate.Stays, ModFate.Comes, ModFate.Goes };
        var sorted = mods.OrderBy(m => Array.IndexOf(order, m.Fate)).ToList();
        if (sorted.Count <= Most) return sorted;
        return sorted.GroupBy(m => m.Fate).SelectMany(g =>
        {
            var all = g.ToList();
            var keep = Math.Max(1, (int)Math.Round((double)all.Count * Most / sorted.Count));
            return all.Take(keep);
        }).ToList();
    }

    /// <summary>A tray, in blocks each way. They lie in two layers at most.</summary>
    private static (int X, int Y) Tray(bool two) => two ? (4, 4) : (6, 4);

    private static Spot Cell(int i, (int X, int Y) tray, Spot middle)
    {
        var layer = i / (tray.X * tray.Y);
        i %= tray.X * tray.Y;
        // Filled from the back, so the last ones don't hide the first.
        var (x, y) = (i / tray.Y, i % tray.Y);
        return middle + new Spot((x - (tray.X - 1) / 2.0) * Step, (y - (tray.Y - 1) / 2.0) * Step, layer * (2 * Half + 0.02));
    }

    internal override void Draw(Stage s)
    {
        var picture = Picture;
        var two = picture?.From is not null;
        var tray = Tray(two || picture is null);
        var (halfX, halfY) = (tray.X * Step / 2 + 0.12, tray.Y * Step / 2 + 0.12);
        s.Fit(1.74, 1.3, (two ? 2 * 1.28 : 0) + halfX + halfY);
        if (picture is null) return;
        var floor = Curve.Phase(Intro.Value, 0.05, 0.55);
        var t = _play.Value;
        var armed = _armed.Value;
        var done = _done.Value;
        var over = Curve.Phase(t, Start + 0.2, Length - 0.5); // the change has gone through

        var apart = two ? 1.28 : 0;
        var (a, b) = (new Spot(-apart, apart, 0), new Spot(apart, -apart, 0));
        var looking = _looking.Value;
        if (picture.From is { } first)
        {
            var tone = first.Towards(s.Muted, 0.75 * over);
            s.Plot(a, halfX, halfY, tone, floor, looking, March, 0.07);
            s.FloorText(picture.FromName, a + new Spot(-halfX, halfY + 0.09, 0), tone.Faded(floor), 0.21);
            if (looking > 0) s.Runner(Stage.Around(a, halfX, halfY), Now / 2.4, 0.28, first, looking);
        }
        s.Plot(b, halfX, halfY, picture.To, floor, Math.Max(Math.Max(Hover * 0.6, armed), Math.Max(looking, over * 0.35)), March, 0.07);
        s.FloorText(picture.ToName, b + new Spot(-halfX, halfY + 0.09, 0), picture.To.Faded(floor), 0.21);
        s.Pool(b, Math.Max(halfX, halfY), picture.To, Math.Max(armed, Math.Max(Hover * 0.6, over * 0.4)));
        if (looking > 0) s.Runner(Stage.Around(b, halfX, halfY), Now / 2.4 + (two ? 0.5 : 0), 0.28, picture.To, looking);
        s.Ripple(b, Math.Max(halfX, halfY) * 0.8, Math.Max(halfX, halfY) * 1.35, picture.To, Curve.Phase(done, 0, 0.7, Curve.Linear));

        var cubes = new List<(double Depth, Action Draw)>(_shown.Count);
        var (left, right) = (0, 0);
        for (var i = 0; i < _shown.Count; i++)
        {
            var (art, fate) = (_shown[i].Art, _shown[i].Fate);
            var from = Cell(two ? left : i, tray, two ? a : b);
            var to = Cell(two ? right : i, tray, b);
            if (fate != ModFate.Comes) left++;
            if (fate != ModFate.Goes) right++;
            var come = Curve.Phase(t, 0.012 * i, 0.012 * i + 0.4);
            var move = Start + Stagger * i;
            Spot at;
            var dress = new Dress();
            var size = 1.0;
            var on = true; // stands on a tray: it has a shadow
            switch (fate)
            {
                case ModFate.Comes:
                    // From above, once the others have moved.
                    var fall = Curve.Phase(t, move, move + Way * 0.8);
                    if (fall <= 0) continue;
                    at = to + new Spot(0, 0, 0.7 * (1 - fall));
                    dress = dress with { Fade = Math.Clamp(fall * 1.8, 0, 1), Light = 1.4 * (1 - Curve.Phase(t, move + 0.2, move + 0.9)) };
                    break;
                case ModFate.Goes when two:
                    at = from + new Spot(0, 0, 0.35 * (1 - come));
                    var gray = Curve.Phase(t, move, move + 0.4);
                    dress = dress with { Fade = Math.Clamp(come * 1.6, 0, 1), Wash = s.Surface.Faded(0.62 * gray) };
                    break;
                case ModFate.Goes:
                    var lift = Curve.Phase(t, move, move + Way, Curve.In);
                    at = from + new Spot(0, 0, 0.35 * (1 - come) + 0.7 * lift);
                    dress = dress with { Fade = Math.Min(Math.Clamp(come * 1.6, 0, 1), 1 - lift), Wash = s.Danger.Faded(0.75 * Curve.Phase(t, move - 0.2, move + 0.1)) };
                    size = 1 - 0.3 * lift;
                    if (lift >= 1) continue;
                    break;
                default:
                    var way = two ? Curve.Phase(t, move, move + Way, Curve.InOut) : 0;
                    // On one tray, what changes hops where it is and lights up.
                    var hop = !two && fate == ModFate.Changes ? Curve.Phase(t, move, move + Way, Curve.Linear) : 0;
                    at = Spot.Mix(from, to, way) + new Spot(0, 0, Math.Sin(Math.PI * way) * 0.62 + Math.Sin(Math.PI * hop) * 0.3 + 0.35 * (1 - come));
                    var fresh = two ? move + Way * 0.8 : move + Way * 0.4;
                    dress = dress with { Fade = Math.Clamp(come * 1.6, 0, 1), Light = fate == ModFate.Changes && t > fresh ? 1.5 * (1 - Curve.Phase(t, fresh, fresh + 0.7)) : 0 };
                    on = way is 0 or 1;
                    break;
            }
            // Under the pointer they rise in a wave; when it's done they all jump at once.
            var near = 1 - Math.Min(1, Math.Abs(s.P(at).X - _wave) / 70);
            var rise = Hover * near * near * 0.14 * (fate == ModFate.Goes && two ? 0.3 : 1) + (fate != ModFate.Goes ? Math.Sin(Math.PI * Curve.Phase(done, 0, 0.35, Curve.Linear)) * 0.16 : 0);
            at += new Spot(0, 0, rise);
            var (spot, block, half, look) = (at, art, Half * size, dress);
            if (on && at.Z < 0.3) s.Shadow(new Spot(at.X, at.Y, 0), Half, at.Z, dress.Fade);
            cubes.Add((at.Depth, () => s.Block(block, spot, half, look)));
        }
        foreach (var (_, draw) in cubes.OrderBy(c => c.Depth)) draw();
    }
}
