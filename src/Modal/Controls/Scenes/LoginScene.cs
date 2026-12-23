using Avalonia;
using Avalonia.Media;
using Modal.ViewModels.Dialogs;

namespace Modal.Controls.Scenes;

/// <summary>
/// The picture over signing in, one for all its steps: Modal's block; then the browser (or another device) beside it,
/// with a light running over to it while it waits for you there, and back while Modal signs in; and at the end, you:
/// your own head where the block was.
/// </summary>
public sealed class LoginScene : BlockScene
{
    public static readonly StyledProperty<LoginStep> StepProperty = AvaloniaProperty.Register<LoginScene, LoginStep>(nameof(Step));
    public static readonly StyledProperty<BlockArt?> HeadProperty = AvaloniaProperty.Register<LoginScene, BlockArt?>(nameof(Head));

    private const double B = 0.5, Side = 1.15, Round = 1.3;

    /// <summary>A little off facing you, so a head still looks like a block.</summary>
    private const double Rest = -Math.PI / 4 + 0.32;

    private readonly Glide _apart, _device, _failed, _you, _look;
    private BlockArt? _page, _phone;
    private (bool, Color) _painted;
    private bool _wasDevice;
    private double _since;

    public LoginScene()
    {
        _apart = New();
        _device = New();
        _failed = New();
        _you = New();
        _look = New(Rest);
    }

    public LoginStep Step { get => GetValue(StepProperty); set => SetValue(StepProperty, value); }

    /// <summary>Who signed in.</summary>
    public BlockArt? Head { get => GetValue(HeadProperty); set => SetValue(HeadProperty, value); }

    protected override bool IsWorking => Step is LoginStep.Browser or LoginStep.DeviceCode or LoginStep.Working;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == HeadProperty)
        {
            if (change.OldValue is BlockArt was) was.Changed -= Wake;
            if (change.NewValue is BlockArt now) now.Changed += Wake;
            Wake();
            return;
        }
        if (change.Property != StepProperty) return;
        _since = Now;
        if (Step is LoginStep.DeviceCode) _wasDevice = true;
        else if (Step is LoginStep.Browser or LoginStep.Intro) _wasDevice = false;
        // Working before there's a code is still on its way to it: the block waits alone.
        var beside = Step is LoginStep.Browser or LoginStep.DeviceCode or LoginStep.Error || Step == LoginStep.Working && _apart.Target > 0;
        var started = Intro.Value > 0;
        void To(Glide glide, double to, double seconds, double after = 0)
        {
            if (glide.Target == to) return;
            if (started) glide.To(to, seconds, Curve.InOut, after);
            else glide.Set(to);
        }
        To(_apart, beside ? 1 : 0, 0.55);
        To(_device, _wasDevice ? 1 : 0, 0.3);
        To(_failed, Step == LoginStep.Error ? 1 : 0, 0.3);
        if (Step == LoginStep.Success) _you.To(1.3, 1.3, Curve.Linear, 0.12);
        else if (_you.Target > 0) _you.Set(0);
        Wake();
    }

    protected override void OnPointed()
    {
        var to = Rest - (IsHovered ? Math.Clamp((Pointer.X - Bounds.Width / 2) / 150, -1, 1) * 0.75 : 0);
        if (Math.Abs(to - _look.Target) > 0.004) _look.To(to, 0.3, Curve.OutCubic);
    }

    internal override void Draw(Stage s)
    {
        s.Fit(1.78, 1.1);
        Repaint(s);
        var t = Intro.Value;
        var arrive = Curve.Phase(t, 0, 0.55);
        var floor = Curve.Phase(t, 0.12, IntroLength);
        var apart = _apart.Value;
        var failed = _failed.Value;
        var you = _you.Value;
        var mine = new Spot(-Side, Side, 0) * apart;
        var there = new Spot(Side, -Side, 0);

        s.Plot(mine, 0.95 - 0.12 * apart, s.Accent, floor, Math.Max(Hover, you > 0 ? 1 : 0), March);
        s.Pool(mine, 0.95 - 0.12 * apart, s.Accent, Math.Max(Hover, Math.Min(1, you)));

        // The page Microsoft's sign-in is on, coming up out of its place on the floor.
        var page = Curve.Phase(apart, 0.35, 1);
        if (page > 0)
        {
            s.Plot(there, 0.83, s.Accent.Towards(s.Muted, 0.5), page, 0, March);
            var (start, end) = (mine + new Spot(0.62, -0.62, 0), there + new Spot(-0.62, 0.62, 0));
            var line = s.Accent.Towards(s.Danger, failed);
            var back = Step == LoginStep.Working;
            s.Dash(start, end, line.Faded(0.8), page, back ? -March : March, 2);
            if (IsWorking && !MotionReduced)
                s.Runner(back ? new[] { end, start } : new[] { start, end }, (Now - _since) % Round / Round * 1.6, 0.6, s.Accent, page, closed: false);
            var device = _device.Value;
            var bob = IsWorking ? 0.03 * (1 + Bob(0, 3)) : 0;
            s.Shadow(there, 0.4, bob, page);
            // A window turns into a phone, or back, by dropping out of sight and coming up again.
            var turn = Math.Abs(device - 0.5) * 2;
            var up = page * Math.Clamp(turn, 0, 1);
            var (halfX, tall) = device < 0.5 ? (0.74, 1.12) : (0.36, 1.2);
            using (s.Behind(there))
                s.Block(device < 0.5 ? _page! : _phone!, there + new Spot(0, 0, bob - (tall + 0.4) * (1 - up)), halfX, 0.055, tall, new Dress { Light = back ? 0 : 0.35 * (1 + Bob(0, 3)) * (IsWorking ? 1 : 0) });
            if (failed > 0) s.Badge(s.P(Spot.Mix(start, end, 0.5)), s.Danger, s.IsLight ? Colors.White : s.OnAccent, failed, cross: true, radius: 11);
        }

        // Modal's block. It makes way for you.
        var leave = Curve.Phase(you, 0, 0.3, Curve.In);
        var lift = Hover * (1 - Press) * (0.12 + 0.03 * Bob()) * (1 - apart * 0.5);
        if (leave < 1)
        {
            s.Shadow(mine, B, lift + (1 - arrive) * 0.7, floor * (1 - leave));
            s.Block(BlockArt.Logo, mine + new Spot(0, 0, lift + (1 - arrive) * 0.7 + 0.7 * leave), B, new Dress { Light = Hover, Fade = Math.Clamp(arrive * 1.6, 0, 1) * (1 - leave) });
        }
        if (you <= 0.24) return;
        var come = Curve.Phase(you, 0.24, 0.72);
        var head = Head ?? BlockArt.DefaultHead;
        s.Ripple(mine, B, 1.5, s.Success, Curve.Phase(you, 0.5, 1.15, Curve.Linear));
        s.Shadow(mine, B, 0.8 * (1 - come) + lift, come);
        s.Block(head, mine + new Spot(0, 0, 0.8 * (1 - come) + lift), B + 0.04, new Dress { Yaw = head.TopSide is null ? 0 : _look.Value, Fade = Math.Clamp(come * 1.6, 0, 1) });
        s.Badge(s.P(mine + new Spot(0.55, -0.35, 0.12)), s.Success, s.IsLight ? Colors.White : s.OnAccent, Curve.Phase(you, 0.6, 1.25, Curve.Linear));
    }

    private void Repaint(Stage s)
    {
        if (_page is not null && _painted == (s.IsLight, s.Accent)) return;
        _painted = (s.IsLight, s.Accent);
        var (paper, ink) = s.IsLight ? (Color.Parse("#E9EDF2"), Color.Parse("#A3AEBA")) : (Color.Parse("#3A4552"), Color.Parse("#8592A1"));
        _page = BlockArt.Page(paper, ink, s.Accent, false);
        _phone = BlockArt.Page(paper, ink, s.Accent, true);
    }
}
