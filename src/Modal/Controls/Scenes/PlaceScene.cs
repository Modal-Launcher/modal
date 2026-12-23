using Avalonia;

namespace Modal.Controls.Scenes;

/// <summary>
/// The picture over "where does it go?": the instances it can go into and, for a new one, an empty place. What's being
/// installed floats over the one that's picked and moves along when another is; installing puts it in.
/// </summary>
public sealed class PlaceScene : BlockScene
{
    public static readonly StyledProperty<BlockArt?> PackProperty = AvaloniaProperty.Register<PlaceScene, BlockArt?>(nameof(Pack));
    public static readonly StyledProperty<IReadOnlyList<BlockArt?>?> PlacesProperty = AvaloniaProperty.Register<PlaceScene, IReadOnlyList<BlockArt?>?>(nameof(Places));
    public static readonly StyledProperty<int> SelectedProperty = AvaloniaProperty.Register<PlaceScene, int>(nameof(Selected));

    /// <summary>How long the pop-up stays once Install was pressed.</summary>
    public static readonly TimeSpan Stays = TimeSpan.FromSeconds(0.5);

    /// <summary>More than these don't fit beside each other.</summary>
    public const int Most = 5;

    private const double B = 0.42, Small = 0.33, Apart = 1.3, Plot = 0.64;

    private readonly Glide _at, _armed, _done, _hop, _come, _land;
    private IReadOnlyList<BlockArt?>? _before;

    public PlaceScene()
    {
        _at = New();
        _armed = New();
        _done = New();
        _hop = New(1);
        _come = New(1);
        _land = New(1);
    }

    /// <summary>What's being installed.</summary>
    public BlockArt? Pack { get => GetValue(PackProperty); set => SetValue(PackProperty, value); }

    /// <summary>Where it can go, from the left. Null is an empty place: a new instance.</summary>
    public IReadOnlyList<BlockArt?>? Places { get => GetValue(PlacesProperty); set => SetValue(PlacesProperty, value); }
    public int Selected { get => GetValue(SelectedProperty); set => SetValue(SelectedProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PackProperty)
        {
            if (change.OldValue is BlockArt was) was.Changed -= Wake;
            if (change.NewValue is BlockArt now) now.Changed += Wake;
            // What it is had to be looked up first.
            if (change.OldValue is null && Intro.Value > 0)
            {
                _come.Set(0);
                _come.To(1, 0.55);
            }
            Wake();
        }
        else if (change.Property == PlacesProperty)
        {
            _before = change.OldValue as IReadOnlyList<BlockArt?>;
            // Another instance in a place: it comes down where the last one stood.
            if (_before?.Count == Places?.Count && Intro.Value > 0)
            {
                _land.Set(0);
                _land.To(1, 0.45);
            }
            Wake();
        }
        else if (change.Property == SelectedProperty)
        {
            if (Intro.Value <= 0) _at.Set(Selected);
            else
            {
                _at.To(Selected, 0.4, Curve.InOut);
                _hop.Set(0);
                _hop.To(1, 0.4, Curve.Linear);
            }
        }
        else if (change.Property == IsArmedProperty && !IsDone) _armed.To(IsArmed ? 1 : 0, IsArmed ? 0.4 : 0.35);
        else if (change.Property == IsDoneProperty && IsDone) _done.To(1.2, 1.2, Curve.Linear);
    }

    private bool IsNew(int i) => _before is { } before && i < before.Count && !ReferenceEquals(before[i], Places![i]);

    /// <summary>How high the top of place <paramref name="i"/> is.</summary>
    private double Top(int i)
    {
        i = Math.Clamp(i, 0, Places!.Count - 1);
        static double Of(BlockArt? place) => place is null ? 0 : 2 * B;
        return IsNew(i) ? Curve.Mix(Of(_before![i]), Of(Places[i]), _land.Value) : Of(Places[i]);
    }

    internal override void Draw(Stage s)
    {
        if (Places is not { Count: > 0 } places) return;
        s.Fit(2.35, 0.95, (places.Count - 1) * Apart + 2 * Plot);
        var t = Intro.Value;
        var armed = _armed.Value;
        var done = _done.Value;
        var into = Curve.Phase(done, 0, 0.26, Curve.In);
        var landed = Curve.Phase(done, 0.24, 0.95, Curve.Linear);

        Spot Place(double i) => new((i - (places.Count - 1) / 2.0) * Apart, -(i - (places.Count - 1) / 2.0) * Apart, 0);
        var over = _at.Value;
        for (var i = 0; i < places.Count; i++)
        {
            var at = Place(i);
            var come = Curve.Phase(t, 0.05 * i, 0.05 * i + 0.5);
            var land = IsNew(i) ? _land.Value : 1;
            var near = Math.Clamp(1 - Math.Abs(over - i), 0, 1); // the pack is over it
            var lit = near * Math.Max(0.55, Math.Max(Hover, armed));
            s.Plot(at, Plot, near > 0.5 ? s.Accent : s.Accent.Towards(s.Muted, 0.6 * (1 - near)), come, lit, March);
            s.Pool(at, Plot, s.Accent, near * (0.5 + 0.5 * Math.Max(armed, Hover)));
            if (i == Selected) s.Ripple(at, B, 1.05, s.Accent, landed);
            using var fade = s.Faded(come * 1.6);
            if (places[i] is { } place)
            {
                // Taking it in: a small breath, and light.
                var breath = i == Selected && done > 0.22 ? Math.Sin(Math.PI * Curve.Phase(done, 0.22, 0.5, Curve.Linear)) * 0.045 : 0;
                var flash = i == Selected && done > 0.22 ? 1 - Curve.Phase(done, 0.22, 0.8) : 0;
                var up = (1 - come) * 0.5 + (1 - land) * 0.4;
                s.Shadow(at, B, up, come * land);
                s.Block(place, at + new Spot(0, 0, up), B * (1 + breath), new Dress { Light = Math.Max(near * 0.45, flash * 1.7), Fade = Math.Clamp(land * 1.8, 0, 1) });
            }
            else s.Ghost(at, B, s.Accent.Towards(s.Muted, 0.6 * (1 - near)), come * (0.45 + 0.55 * near) * (i == Selected ? 1 - into : 1), March * near);
        }

        if (Pack is not { } pack) return;
        var arrive = Curve.Phase(t, 0.22, IntroLength) * _come.Value;
        // Its height goes from one place's to the next's as it moves across, with a little arc over the way.
        var (from, to) = ((int)Math.Floor(over), (int)Math.Ceiling(over));
        var part = over - from;
        var top = Curve.Mix(Top(from), Top(to), part);
        var arc = Math.Sin(Math.PI * _hop.Value) * 0.16;
        var high = 0.36 - 0.18 * armed + 0.04 * Bob() * Math.Max(Hover, armed) + 0.06 * Hover;
        var where = Place(over);
        var empty = places[Math.Clamp(Selected, 0, places.Count - 1)] is null;
        var z = top + (high + arc) * (1 - into) + (1 - arrive) * 0.7;
        if (empty)
        {
            // It becomes the new instance: as big as one.
            var size = Curve.Mix(Small, B, into);
            s.Shadow(where, size, Math.Max(0, z), arrive);
            s.Block(pack, where + new Spot(0, 0, z), size, new Dress { Light = Math.Max(Hover * 0.6, done > 0.2 ? 1 - Curve.Phase(done, 0.24, 0.8) : 0), Fade = Math.Clamp(arrive * 1.6, 0, 1) });
        }
        else if (into < 1)
        {
            // It goes in through the top.
            var size = Small * (1 - 0.75 * Curve.Phase(done, 0.1, 0.26, Curve.Linear));
            if (top > 0.4) s.Fill(Avalonia.Media.Colors.Black.Faded(0.2 * arrive * (1 - high)), s.Square(where + new Spot(0, 0, top), size));
            else s.Shadow(where, size, z, arrive);
            s.Block(pack, where + new Spot(0, 0, z), size, new Dress { Light = Hover * 0.6, Fade = Math.Clamp(arrive * 1.6, 0, 1) });
        }
    }
}
