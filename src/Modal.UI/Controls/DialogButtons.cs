using Avalonia;
using Avalonia.Controls;

namespace Modal.UI.Controls;

/// <summary>
/// A pop-up's buttons: two at most, side by side at the same width, filling the row. One on its own takes all of it. When
/// the words of one don't fit in half the row, they go under each other, the main one (the last) on top.
/// <para>
/// Buttons that take turns (Fix, then Play again) share one place: a <see cref="Panel"/> with both in it, one shown at a
/// time. A place with nothing shown takes no room.
/// </para>
/// </summary>
public sealed class DialogButtons : Panel
{
    /// <summary>The most buttons a pop-up's row has.</summary>
    public const int Most = 2;

    private const double Gap = 8;

    private readonly List<Control> _shown = new();
    private bool _stacks;

    protected override Size MeasureOverride(Size availableSize)
    {
        // What each needs, to see which are there and whether they fit side by side
        _shown.Clear();
        foreach (var child in Children)
        {
            child.Measure(new Size(double.PositiveInfinity, availableSize.Height));
            if (child.DesiredSize.Width > 0) _shown.Add(child);
        }
        if (_shown.Count == 0) return default;

        var gaps = Gap * (_shown.Count - 1);
        var widest = _shown.Max(c => c.DesiredSize.Width);
        var row = double.IsInfinity(availableSize.Width) ? widest * _shown.Count + gaps : availableSize.Width;
        var each = (row - gaps) / _shown.Count;
        _stacks = _shown.Count > 1 && widest > each + 0.5;
        foreach (var child in _shown) child.Measure(new Size(_stacks ? row : each, availableSize.Height));
        return new Size(row, _stacks ? _shown.Sum(c => c.DesiredSize.Height) + gaps : _shown.Max(c => c.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (_shown.Count == 0) return finalSize;
        if (_stacks)
        {
            var y = 0.0;
            foreach (var child in Enumerable.Reverse(_shown))
            {
                child.Arrange(new Rect(0, y, finalSize.Width, child.DesiredSize.Height));
                y += child.DesiredSize.Height + Gap;
            }
            return finalSize;
        }
        var each = (finalSize.Width - Gap * (_shown.Count - 1)) / _shown.Count;
        for (var i = 0; i < _shown.Count; i++) _shown[i].Arrange(new Rect(i * (each + Gap), 0, each, finalSize.Height));
        return finalSize;
    }
}
