using Avalonia;
using Avalonia.Input;

namespace Modal.Controls.Scenes;

/// <summary>
/// A version's number built from small blocks, beside its name in What's new. They fall into place when the pop-up
/// opens (and again when it's pressed), and lean away from the pointer.
/// </summary>
public sealed class VersionScene : BlockScene
{
    public static readonly StyledProperty<string> VersionProperty = AvaloniaProperty.Register<VersionScene, string>(nameof(Version), "");

    private const double Half = 0.1, Step = 2 * Half;
    private const int High = 5;

    private static readonly Dictionary<char, string[]> Signs = new()
    {
        ['0'] = new[] { "###", "# #", "# #", "# #", "###" },
        ['1'] = new[] { "## ", " # ", " # ", " # ", "###" },
        ['2'] = new[] { "###", "  #", "###", "#  ", "###" },
        ['3'] = new[] { "###", "  #", "###", "  #", "###" },
        ['4'] = new[] { "# #", "# #", "###", "  #", "  #" },
        ['5'] = new[] { "###", "#  ", "###", "  #", "###" },
        ['6'] = new[] { "###", "#  ", "###", "# #", "###" },
        ['7'] = new[] { "###", "  #", "  #", "  #", "  #" },
        ['8'] = new[] { "###", "# #", "###", "# #", "###" },
        ['9'] = new[] { "###", "# #", "###", "  #", "###" },
        ['.'] = new[] { " ", " ", " ", " ", "#" },
    };

    private IReadOnlyList<(int X, int Z)> _blocks = Array.Empty<(int, int)>();
    private int _wide;

    /// <summary>"2.0". Anything that isn't a digit or a dot is left out.</summary>
    public string Version { get => GetValue(VersionProperty); set => SetValue(VersionProperty, value); }

    protected override double IntroSeconds => 1.7;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != VersionProperty) return;
        var blocks = new List<(int, int)>();
        _wide = 0;
        foreach (var c in Version)
        {
            if (!Signs.TryGetValue(c, out var rows)) continue;
            if (_wide > 0) _wide++;
            for (var z = 0; z < High; z++)
            for (var x = 0; x < rows[z].Length; x++)
                if (rows[z][x] == '#') blocks.Add((_wide + x, High - 1 - z));
            _wide += rows[0].Length;
        }
        _blocks = blocks;
        Wake();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!MotionReduced && !Intro.IsRunning) PlayIntro();
    }

    internal override void Draw(Stage s)
    {
        if (_blocks.Count == 0) return;
        var half = _wide * Half;
        // It stands along the floor's edge that runs down to the right, facing left.
        s.Fit(High * Step + half * 0.5 + 0.16, half * 0.5 + 0.34, half + 0.5);
        var t = Intro.Value;
        s.Plot(default, half + 0.24, 0.34, s.Accent, Curve.Phase(t, 0, 0.5), Hover, March);
        s.Pool(default, Math.Min(half, 0.9), s.Accent, Hover);
        foreach (var (x, z) in _blocks.OrderBy(b => b.X + b.Z))
        {
            // Column by column, the lowest first.
            var start = 0.1 + 0.055 * x + 0.05 * z;
            var fall = Curve.Phase(t, start, start + 0.5, Curve.OutCubic);
            if (fall <= 0) continue;
            var land = Curve.Phase(t, start + 0.3, start + 0.85);
            var at = new Spot((x + 0.5) * Step - half, 0, z * Step);
            if (z == 0) s.Shadow(at, Half * 1.1, 1 - fall, fall);
            var p = s.P(at + new Spot(0, 0, Half));
            var dx = p.X - Pointer.X;
            var dy = p.Y - Pointer.Y;
            var near = Math.Max(0, 1 - Math.Sqrt(dx * dx + dy * dy) / 46);
            var push = Hover * near * near * (3 - 2 * near);
            s.Block(BlockArt.Logo, at + new Spot(0, -0.22 * push, 1.1 * (1 - fall)), Half,
                new Dress { Fade = Math.Clamp(fall * 2, 0, 1), Light = Math.Max(1.2 * (1 - land), push * 1.2) });
        }
    }
}
