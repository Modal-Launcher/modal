using Avalonia;

namespace Modal.Controls.Scenes;

/// <summary>
/// The picture over a critical update: Modal's block with a corner missing, red where it's open. The download fills
/// the corner in, a piece for every tenth of it, and the block is whole when it's all there.
/// </summary>
public sealed class CriticalScene : BlockScene
{
    public static readonly StyledProperty<bool> IsDownloadingProperty = AvaloniaProperty.Register<CriticalScene, bool>(nameof(IsDownloading));
    public static readonly StyledProperty<double> PercentProperty = AvaloniaProperty.Register<CriticalScene, double>(nameof(Percent));

    private const double B = 0.62;
    private const int N = 3;

    // The missing corner, in the order it's filled: from the floor up, and what's further back first.
    private static readonly (int X, int Y, int Z)[] Missing =
        { (2, 2, 0), (2, 1, 1), (1, 2, 1), (2, 2, 1), (1, 1, 2), (2, 0, 2), (0, 2, 2), (2, 1, 2), (1, 2, 2), (2, 2, 2) };

    private readonly Glide _filled, _working, _whole;

    public CriticalScene()
    {
        _filled = New();
        _working = New();
        _whole = New();
    }

    public bool IsDownloading { get => GetValue(IsDownloadingProperty); set => SetValue(IsDownloadingProperty, value); }
    public double Percent { get => GetValue(PercentProperty); set => SetValue(PercentProperty, value); }

    protected override bool IsWorking => IsDownloading;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != IsDownloadingProperty && change.Property != PercentProperty) return;
        if (change.Property == IsDownloadingProperty) _working.To(IsDownloading ? 1 : 0, 0.4);
        // It didn't work out: the pieces go again.
        var to = IsDownloading ? Math.Clamp(Percent, 0, 100) / 100 * Missing.Length : 0;
        if (Math.Abs(to - _filled.Target) > 0.001) _filled.To(to, IsDownloading ? 0.5 : 0.35, IsDownloading ? Curve.OutCubic : Curve.InOut);
        var whole = IsDownloading && Percent >= 100;
        if (whole != _whole.Target > 0) _whole.To(whole ? 1.2 : 0, whole ? 1.2 : 0.2, Curve.Linear, whole ? 0.35 : 0);
    }

    internal override void Draw(Stage s)
    {
        s.Fit(2.05, 1.2);
        var t = Intro.Value;
        var arrive = Curve.Phase(t, 0, 0.55);
        var floor = Curve.Phase(t, 0.12, IntroLength);
        var filled = _filled.Value;
        var done = filled / Missing.Length;
        var open = Curve.Phase(t, 0.4, IntroLength) * (1 - done);
        var color = s.Danger.Towards(s.Accent, Math.Max(_working.Value * (0.35 + 0.65 * done), 0));
        var whole = _whole.Value;

        s.Plot(default, 1.12, color, floor, Math.Max(Hover, _working.Value), March);
        s.Pool(default, 1.12, color, Math.Max(Hover, 0.7 * _working.Value));
        if (IsDownloading) s.Runner(Stage.Around(default, 1.12, 1.12), Now / 2.4, 0.3, s.Accent, _working.Value);
        s.Ripple(default, B, 1.6, s.Accent, Curve.Phase(whole, 0, 0.7, Curve.Linear));

        using var fade = s.Faded(arrive * 1.6);
        var lift = (1 - arrive) * 0.7 + Hover * (1 - _working.Value) * (1 - Press) * (0.1 + 0.03 * Bob());
        s.Shadow(default, B, lift, floor);
        var flash = whole > 0 ? 1 - Curve.Phase(whole, 0, 0.8) : 0;
        if (whole > 0) s.Block(BlockArt.Logo, default, B, new Dress { Light = flash * 1.8 });
        else s.Pieces(BlockArt.Logo, new Spot(0, 0, lift), B, N, (x, y, z) =>
        {
            var i = Array.IndexOf(Missing, (x, y, z));
            var light = Math.Max(Hover * 0.6, flash * 1.8);
            // What the hole lays bare is red, less and less.
            if (i < 0) return new Bit(default, Light: light, Inside: s.Danger.Faded(open));
            var there = Curve.Phase(filled - i, 0, 1, Curve.OutCubic);
            if (there <= 0) return null;
            return new Bit(new Spot(0, 0, 0.9 * (1 - there)), Fade: Math.Clamp(there * 2.5, 0, 1), Light: Math.Max(light, 1 - there), Inside: s.Danger.Faded(open * there));
        });
        // The outline of what's missing.
        if (done < 1)
        {
            var third = 2 * B / N;
            var corner = new Spot(B - third, B - third, B * 2 - third + lift);
            s.Ghost(corner, third, third, third, s.Danger, open * 0.9, March);
        }
    }
}
