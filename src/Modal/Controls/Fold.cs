using Avalonia;
using Avalonia.Controls;

namespace Modal.Controls;

/// <summary>
/// Shows or hides its content by gliding its height open or shut (with the content fading and settling into place),
/// like <see cref="Collapsible"/>'s sections but driven by a binding. Opens and closes at once with Reduce motion.
/// </summary>
public sealed class Fold : Decorator
{
    public static readonly StyledProperty<bool> IsOpenProperty =
        AvaloniaProperty.Register<Fold, bool>(nameof(IsOpen), true);

    private static readonly TimeSpan OpenDuration = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan CloseDuration = TimeSpan.FromMilliseconds(220);

    private double _progress = 1;
    private double _from;
    private TimeSpan? _start;
    private bool _frameRequested;

    public bool IsOpen
    {
        get => GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != IsOpenProperty) return;
        if (!Collapsible.Animate || TopLevel.GetTopLevel(this) is null || !IsEffectivelyVisible)
        {
            _progress = IsOpen ? 1 : 0;
            Apply();
            return;
        }
        _from = _progress;
        _start = null;
        RequestFrame();
    }

    private void RequestFrame()
    {
        if (_frameRequested || TopLevel.GetTopLevel(this) is not { } top) return;
        _frameRequested = true;
        top.RequestAnimationFrame(now =>
        {
            _frameRequested = false;
            _start ??= now;
            var duration = IsOpen ? OpenDuration : CloseDuration;
            var t = Math.Clamp((now - _start.Value).TotalMilliseconds / duration.TotalMilliseconds, 0, 1);
            var eased = IsOpen ? 1 - Math.Pow(1 - t, 3) : t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
            _progress = _from + ((IsOpen ? 1 : 0) - _from) * eased;
            Apply();
            if (t < 1) RequestFrame();
        });
    }

    private void Apply()
    {
        // Only on its way: open, what glides in from outside (a screenshot put somewhere else) must not be cut off
        ClipToBounds = _progress < 1;
        if (Child is { } child)
        {
            child.Opacity = Math.Clamp(_progress * 1.6 - 0.4, 0, 1);
            child.RenderTransform = _progress >= 1 ? null : new Avalonia.Media.TranslateTransform(0, -6 * (1 - _progress));
            child.IsVisible = _progress > 0 || IsOpen;
        }
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Child is not { IsVisible: true } child) return default;
        child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        return new Size(child.DesiredSize.Width, Math.Round(child.DesiredSize.Height * _progress));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Child?.Arrange(new Rect(0, 0, finalSize.Width, Child.DesiredSize.Height));
        return finalSize;
    }
}
