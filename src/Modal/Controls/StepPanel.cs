using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Modal.Controls.Scenes;

namespace Modal.Controls;

/// <summary>
/// Shows one of its children at a time: the one whose <c>StepPanel.IsShown</c> is on. When that's another one, the one
/// going clears out quickly, the next one fades and rises in after it, and the height glides from the one's to the
/// other's, so a pop-up with steps changes size smoothly. It changes at once with Reduce motion.
/// </summary>
public sealed class StepPanel : Panel
{
    public static readonly AttachedProperty<bool> IsShownProperty = AvaloniaProperty.RegisterAttached<StepPanel, Control, bool>("IsShown");

    private const double Leaves = 0.12, Comes = 0.42, Glides = 0.36;

    private Control? _current, _last;
    private double _t = double.PositiveInfinity, _fromHeight, _fromOpacity = 1;
    private TimeSpan? _start;
    private bool _requested, _settling;

    static StepPanel() => IsShownProperty.Changed.AddClassHandler<Control>((child, _) => (child.Parent as StepPanel)?.Settle());

    public static bool GetIsShown(Control child) => child.GetValue(IsShownProperty);
    public static void SetIsShown(Control child, bool value) => child.SetValue(IsShownProperty, value);

    protected override void ChildrenChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        base.ChildrenChanged(sender, e);
        Settle();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Settle();
    }

    /// <summary>
    /// Works out which child it is now. Bindings change one after the other, so for a moment there can be none or two:
    /// it's looked at once they all have.
    /// </summary>
    private void Settle()
    {
        if (!IsLoaded || Collapsible.Animate is false)
        {
            Show(animated: false);
            return;
        }
        if (_settling) return;
        _settling = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            _settling = false;
            Show(animated: IsEffectivelyVisible);
        }, Avalonia.Threading.DispatcherPriority.Render);
    }

    private void Show(bool animated)
    {
        var next = Children.FirstOrDefault(GetIsShown);
        if (next == _current && (animated || _t >= Comes))
        {
            if (!animated) Finish();
            return;
        }
        if (_last is not null && _last != next) Hide(_last);
        // From how it looks right now, also when it was still on its way to another one.
        (_fromHeight, _fromOpacity) = (DesiredSize.Height, _current?.Opacity ?? 0);
        _last = animated ? _current : null;
        if (!animated && _current is { } gone && gone != next) Hide(gone);
        _current = next;
        _start = null;
        _t = animated ? 0 : double.PositiveInfinity;
        if (animated)
        {
            Apply();
            NextFrame();
        }
        else Finish();
    }

    private static void Hide(Control child)
    {
        child.IsVisible = false;
        child.Opacity = 1;
        child.RenderTransform = null;
        child.IsHitTestVisible = true;
    }

    private void Finish()
    {
        foreach (var child in Children)
        {
            Hide(child);
            child.IsVisible = child == _current;
        }
        _last = null;
        ClipToBounds = false;
        InvalidateMeasure();
    }

    private void NextFrame()
    {
        if (_requested || TopLevel.GetTopLevel(this) is not { } top) return;
        _requested = true;
        top.RequestAnimationFrame(now =>
        {
            _requested = false;
            if (double.IsPositiveInfinity(_t)) return;
            _start ??= now;
            _t = (now - _start.Value).TotalSeconds;
            if (_t >= Comes)
            {
                _t = double.PositiveInfinity;
                Finish();
                return;
            }
            Apply();
            NextFrame();
        });
    }

    private void Apply()
    {
        ClipToBounds = true; // (only on the way: a focus ring may lie a little outside)
        if (_last is { } last)
        {
            last.IsVisible = _t < Leaves;
            last.Opacity = _fromOpacity * (1 - Curve.Phase(_t, 0, Leaves, Curve.Linear));
            last.IsHitTestVisible = false;
        }
        if (_current is { } now)
        {
            var come = Curve.Phase(_t, Leaves, Comes);
            now.IsVisible = true;
            now.Opacity = come;
            now.RenderTransform = new TranslateTransform(0, 6 * (1 - come));
        }
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = 0, now = 0;
        foreach (var child in Children)
        {
            if (!child.IsVisible) continue;
            child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
            width = Math.Max(width, child.DesiredSize.Width);
            if (child == _current) now = child.DesiredSize.Height;
        }
        return new Size(width, double.IsPositiveInfinity(_t) ? now : Curve.Mix(_fromHeight, now, Curve.Phase(_t, 0, Glides, Curve.InOut)));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var child in Children)
            if (child.IsVisible) child.Arrange(new Rect(0, 0, finalSize.Width, child.DesiredSize.Height));
        return finalSize;
    }
}
