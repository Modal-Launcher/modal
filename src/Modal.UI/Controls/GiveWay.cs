using Avalonia;
using Avalonia.Controls;

namespace Modal.UI.Controls;

/// <summary>
/// Takes its content's height, or gives it up (<see cref="IsGivenUp"/>): the height glides to nothing and back, as
/// quickly as room is made for something dragged (ThreadStack), so a category carried elsewhere leaves its place the
/// same way a row does. Only the height moves; what's inside is clipped, not faded. At once with Reduce motion.
/// </summary>
public sealed class GiveWay : Decorator
{
    public static readonly StyledProperty<bool> IsGivenUpProperty =
        AvaloniaProperty.Register<GiveWay, bool>(nameof(IsGivenUp));

    private const double Seconds = 0.2;

    private Tween _size = new(1);
    private bool _frameRequested;

    public bool IsGivenUp
    {
        get => GetValue(IsGivenUpProperty);
        set => SetValue(IsGivenUpProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != IsGivenUpProperty) return;
        var to = change.GetNewValue<bool>() ? 0 : 1;
        if (!Motion.IsEnabled || TopLevel.GetTopLevel(this) is null) _size.Snap(to);
        else _size.To(to, Motion.Now, Seconds, Ease.OutCubic);
        Frame();
    }

    private void Frame()
    {
        _frameRequested = false;
        var now = Motion.Now;
        ClipToBounds = _size.Value(now) < 1;
        InvalidateMeasure();
        if (_size.IsRunning(now)) Motion.NextFrame(this, ref _frameRequested, Frame);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Child is not { } child) return default;
        child.Measure(availableSize);
        var size = _size.Value(Motion.Now);
        return new Size(child.DesiredSize.Width, size >= 1 ? child.DesiredSize.Height : Math.Round(child.DesiredSize.Height * size));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Child?.Arrange(new Rect(0, 0, finalSize.Width, Child.DesiredSize.Height));
        return finalSize;
    }
}
