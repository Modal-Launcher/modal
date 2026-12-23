using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Modal.UI.Controls;

namespace Modal.Controls;

/// <summary>
/// Shows a skeleton exactly as big as its content while there's nothing to see yet, and then the content in its place,
/// so a page's loading state is the page itself and nothing moves when it's done. It waits while
/// <see cref="IsLoadingProperty"/> is set on something around it (the page), or <see cref="IsWaiting"/> on itself (its
/// own picture isn't there yet). When a whole page is done, its parts come in from the top left to the bottom right,
/// quickly; with Reduce motion, all at once.
/// </summary>
public sealed class Boned : Panel
{
    /// <summary>Set on a page's content while it loads: every <see cref="Boned"/> in it shows its skeleton.</summary>
    public static readonly AttachedProperty<bool> IsLoadingProperty =
        AvaloniaProperty.RegisterAttached<Boned, Control, bool>("IsLoading", inherits: true);

    public static readonly StyledProperty<bool> IsWaitingProperty =
        AvaloniaProperty.Register<Boned, bool>(nameof(IsWaiting));

    public static readonly StyledProperty<CornerRadius> CornerRadiusProperty =
        AvaloniaProperty.Register<Boned, CornerRadius>(nameof(CornerRadius), new CornerRadius(5));

    /// <summary>The skeleton's height, in the middle of the content's (a line of text: less than its line). NaN: all of it.</summary>
    public static readonly StyledProperty<double> BoneHeightProperty =
        AvaloniaProperty.Register<Boned, double>(nameof(BoneHeight), double.NaN);

    private static readonly TimeSpan Fade = TimeSpan.FromMilliseconds(200);

    private readonly Skeleton _bone = new() { IsHitTestVisible = false };
    private bool _bare; // the skeleton shows
    private double _bareSince;
    private int _turn;

    static Boned()
    {
        IsLoadingProperty.Changed.AddClassHandler<Boned>((b, _) => b.Update(paged: true));
        IsWaitingProperty.Changed.AddClassHandler<Boned>((b, _) => b.Update(paged: false));
    }

    public Boned()
    {
        Children.Add(_bone); // under the content, which comes in over it
    }

    public static bool GetIsLoading(Control c) => c.GetValue(IsLoadingProperty);
    public static void SetIsLoading(Control c, bool value) => c.SetValue(IsLoadingProperty, value);

    public bool IsWaiting { get => GetValue(IsWaitingProperty); set => SetValue(IsWaitingProperty, value); }
    public CornerRadius CornerRadius { get => GetValue(CornerRadiusProperty); set => SetValue(CornerRadiusProperty, value); }
    public double BoneHeight { get => GetValue(BoneHeightProperty); set => SetValue(BoneHeightProperty, value); }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _bone.CornerRadius = CornerRadius;
        if (!double.IsNaN(BoneHeight))
        {
            _bone.Height = BoneHeight;
            _bone.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        }
        Set(GetValue(IsLoadingProperty) || IsWaiting, TimeSpan.Zero, animate: false);
    }

    private void Update(bool paged)
    {
        if (!this.IsAttachedToVisualTree()) return;
        var bare = GetValue(IsLoadingProperty) || IsWaiting;
        if (bare == _bare)
        {
            if (paged) Look(bare); // (what waits for its own picture can be clicked, once the page is there)
            return;
        }
        var delay = TimeSpan.Zero;
        if (!bare && paged && TopLevel.GetTopLevel(this) is { } top && this.TranslatePoint(default, top) is { } at)
            delay = TimeSpan.FromMilliseconds(Math.Clamp((at.X / 260 + at.Y / 180) * 24, 0, 240));
        // (Bare for less than a frame, nobody saw it: a picture that was in memory after all)
        Set(bare, delay, animate: !Reveal.MotionReduced && Motion.Now - _bareSince > 0.03);
    }

    private void Set(bool bare, TimeSpan delay, bool animate)
    {
        if (bare && !_bare) _bareSince = Motion.Now;
        _bare = bare;
        var turn = ++_turn;
        if (bare || !animate)
        {
            Fading(false);
            Look(bare);
            return;
        }
        if (delay <= TimeSpan.Zero) Uncover();
        else DispatcherTimer.RunOnce(Uncover, delay);

        void Uncover()
        {
            if (turn != _turn) return;
            Fading(true);
            foreach (var child in Contents())
            {
                child.Opacity = 1;
                child.IsHitTestVisible = true;
            }
            _bone.Opacity = 0;
            // (Gone, not just clear: a skeleton that's there keeps shimmering)
            DispatcherTimer.RunOnce(() =>
            {
                if (turn != _turn) return;
                Fading(false);
                Look(false);
            }, Fade);
        }
    }

    private void Look(bool bare)
    {
        var loading = GetValue(IsLoadingProperty);
        foreach (var child in Contents())
        {
            child.Opacity = bare ? 0 : 1;
            child.IsHitTestVisible = !(bare && loading);
        }
        _bone.Opacity = bare ? 1 : 0;
        _bone.IsVisible = bare;
    }

    private IEnumerable<Control> Contents() => Children.Where(c => !ReferenceEquals(c, _bone));

    private void Fading(bool on)
    {
        foreach (var child in Children)
            child.Transitions = on ? new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = Fade } } : null;
    }
}
