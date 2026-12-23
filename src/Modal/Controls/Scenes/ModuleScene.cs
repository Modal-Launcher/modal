using System.ComponentModel;
using Avalonia;
using Avalonia.Media;
using Modal.ViewModels;

namespace Modal.Controls.Scenes;

/// <summary>
/// The picture over a module's permissions: the module, in its own color with its own icon, over the place in Modal
/// it plugs into. That has a light for each thing it asks for, on when it's allowed and in the color its row has.
/// Allowing it plugs it in.
/// </summary>
public sealed class ModuleScene : BlockScene
{
    public static readonly StyledProperty<BlockArt?> BlockProperty = AvaloniaProperty.Register<ModuleScene, BlockArt?>(nameof(Block));
    public static readonly StyledProperty<IReadOnlyList<ModulePermissionViewModel>?> PermissionsProperty =
        AvaloniaProperty.Register<ModuleScene, IReadOnlyList<ModulePermissionViewModel>?>(nameof(Permissions));

    /// <summary>How long the pop-up stays once it was allowed.</summary>
    public static readonly TimeSpan Stays = TimeSpan.FromSeconds(0.6);

    private const double B = 0.42, Base = 0.98, Thick = 0.3, Deep = 0.42;
    private const int Most = 12;

    private readonly Glide _armed, _done;
    private Glide[] _lamps = Array.Empty<Glide>();

    public ModuleScene()
    {
        _armed = New();
        _done = New();
    }

    public BlockArt? Block { get => GetValue(BlockProperty); set => SetValue(BlockProperty, value); }
    public IReadOnlyList<ModulePermissionViewModel>? Permissions { get => GetValue(PermissionsProperty); set => SetValue(PermissionsProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PermissionsProperty)
        {
            foreach (var p in change.OldValue as IReadOnlyList<ModulePermissionViewModel> ?? Array.Empty<ModulePermissionViewModel>()) p.PropertyChanged -= OnPermission;
            var now = Permissions ?? Array.Empty<ModulePermissionViewModel>();
            foreach (var p in now) p.PropertyChanged += OnPermission;
            _lamps = now.Take(Most).Select(p => New(p is { IsGranted: true, IsAvailable: true } ? 1 : 0)).ToArray();
            Wake();
        }
        else if (change.Property == BlockProperty) Wake();
        else if (change.Property == IsArmedProperty && !IsDone) _armed.To(IsArmed ? 1 : 0, IsArmed ? 0.45 : 0.35);
        else if (change.Property == IsDoneProperty && IsDone) _done.To(1.2, 1.2, Curve.Linear);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        foreach (var p in Permissions ?? Array.Empty<ModulePermissionViewModel>()) p.PropertyChanged -= OnPermission;
    }

    private void OnPermission(object? sender, PropertyChangedEventArgs e)
    {
        for (var i = 0; i < _lamps.Length; i++)
        {
            var on = Permissions![i] is { IsGranted: true, IsAvailable: true } ? 1 : 0;
            if (_lamps[i].Target != on) _lamps[i].To(on, 0.3, Curve.OutCubic);
        }
    }

    internal override void Draw(Stage s)
    {
        if (Block is not { } block) return;
        s.Fit(2.06, 1.14);
        var t = Intro.Value;
        var arrive = Curve.Phase(t, 0.12, IntroLength);
        var floor = Curve.Phase(t, 0, 0.5);
        var armed = _armed.Value;
        var done = _done.Value;
        var into = Curve.Phase(done, 0, 0.28, Curve.In);
        var lit = done > 0.26 ? 1 - Curve.Phase(done, 0.26, 1.1) : 0;

        s.Plot(default, Base + 0.18, s.Accent, floor, Math.Max(Hover, armed), March);
        s.Pool(default, Base + 0.18, s.Accent, Math.Max(Hover * 0.8, Math.Max(armed, lit)));
        s.Ripple(default, Base, 1.6, s.Accent, Curve.Phase(done, 0.26, 0.95, Curve.Linear));

        using var fade = s.Faded(floor * 1.6);
        // Where it goes: a part of Modal, with a socket and its lights.
        var slab = BlockArt.Of(Color.Parse(s.IsLight ? "#C3CDD8" : "#46525F"));
        s.Block(slab, default, Base, Base, Thick, new Dress { Light = lit * 0.6 });
        var top = new Spot(0, 0, Thick);
        const double hole = B + 0.05;
        s.Hole(top, hole, 1, s.Accent);
        Lamps(s, lit);

        var high = 0.42 - 0.2 * armed + 0.035 * Bob() * Math.Max(Hover, armed) + 0.05 * Hover;
        var z = (high + Deep) * (1 - into) - Deep + (1 - arrive) * 0.7;
        s.Fill(Colors.Black.Faded(0.22 * arrive * (1 - into)), s.Square(top, B * (1 - 0.2 * high)));
        var dress = new Dress { Light = Math.Max(Hover * 0.6, lit * 1.4), Fade = Math.Clamp(arrive * 1.6, 0, 1) };
        if (z >= 0) s.Block(block, top + new Spot(0, 0, z), B, dress);
        else
            using (s.InHole(top, hole))
                s.Block(block, top + new Spot(0, 0, z), B, dress);
    }

    /// <summary>One for each thing it asks for, on the two sides of the base that can be seen.</summary>
    private void Lamps(Stage s, double lit)
    {
        if (Permissions is not { } asked || _lamps.Length == 0) return;
        var n = _lamps.Length;
        var left = (n + 1) / 2;
        for (var i = 0; i < n; i++)
        {
            var p = asked[i];
            var color = p.IsDanger ? s.Danger : p.IsWarning ? s.Warning : s.Accent;
            var (place, of) = i < left ? (i, left) : (i - left, n - left);
            var along = (place - (of - 1) / 2.0) * Math.Min(0.3, 1.7 / of);
            Point At(double dx, double dz) => i < left ? s.P(along + dx, Base, Thick / 2 + dz) : s.P(Base, -along - dx, Thick / 2 + dz);
            const double w = 0.075, h = 0.05;
            var shape = Stage.Shape(At(-w, h), At(w, h), At(w, -h), At(-w, -h));
            var on = _lamps[i].Value;
            if (on > 0) s.C.DrawEllipse(new SolidColorBrush(color.Faded(0.22 * on * (1 + lit))), null, At(0, 0), 0.16 * s.K * (1 + 0.3 * lit), 0.13 * s.K * (1 + 0.3 * lit));
            s.C.DrawGeometry(new SolidColorBrush(Colors.Black.Faded(s.IsLight ? 0.22 : 0.4).Towards(color, on)), null, shape);
        }
    }
}
