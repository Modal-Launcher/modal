using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Modal.UI.Controls;

/// <summary>
/// A vertical stack of rows that opens and closes like an accordion and makes room for a row being dragged in.
/// <list type="bullet">
/// <item>Opening: its height glides open (ease-out) while the rows fade in and settle down from just above, one after
/// another. Closing is quicker and eases both ways, the rows fading with the height, all together.</item>
/// <item>Dragging (see <see cref="Hide"/>, <see cref="ShowSlotAt"/>): the row being dragged keeps its place until the
/// pointer heads elsewhere, and then gives it up as a gap opens where the row will land. A faint slot marks it.</item>
/// <item>With <see cref="ShowThread"/>, the rows hang from a thread line, as replies do under a comment: a trunk coming
/// down from the header above, and a rounded elbow out to each row. The trunk stops at the last row's elbow.</item>
/// </list>
/// Everything is laid out for real (not just moved), so whatever is below follows smoothly. With Reduce motion
/// (<see cref="Motion.IsEnabled"/> off) every change happens at once.
/// </summary>
public sealed class ThreadStack : Panel
{
    public static readonly StyledProperty<bool> IsOpenProperty =
        AvaloniaProperty.Register<ThreadStack, bool>(nameof(IsOpen), true);

    public static readonly StyledProperty<bool> ShowThreadProperty =
        AvaloniaProperty.Register<ThreadStack, bool>(nameof(ShowThread));

    public static readonly StyledProperty<double> ThreadXProperty =
        AvaloniaProperty.Register<ThreadStack, double>(nameof(ThreadX), 48);

    public static readonly StyledProperty<double> ElbowYProperty =
        AvaloniaProperty.Register<ThreadStack, double>(nameof(ElbowY), 44);

    public static readonly StyledProperty<double> ElbowEndXProperty =
        AvaloniaProperty.Register<ThreadStack, double>(nameof(ElbowEndX), 64);

    public static readonly StyledProperty<double> ElbowRadiusProperty =
        AvaloniaProperty.Register<ThreadStack, double>(nameof(ElbowRadius), 10);

    public static readonly StyledProperty<double> ThreadThicknessProperty =
        AvaloniaProperty.Register<ThreadStack, double>(nameof(ThreadThickness), 1.5);

    public static readonly StyledProperty<IBrush?> ThreadBrushProperty =
        AvaloniaProperty.Register<ThreadStack, IBrush?>(nameof(ThreadBrush));

    public static readonly StyledProperty<IBrush?> SlotBrushProperty =
        AvaloniaProperty.Register<ThreadStack, IBrush?>(nameof(SlotBrush));

    public static readonly StyledProperty<IBrush?> SlotBorderBrushProperty =
        AvaloniaProperty.Register<ThreadStack, IBrush?>(nameof(SlotBorderBrush));

    /// <summary>Where the slot sits in a row's box: where the row's own hover pill is.</summary>
    public static readonly StyledProperty<Thickness> SlotMarginProperty =
        AvaloniaProperty.Register<ThreadStack, Thickness>(nameof(SlotMargin), new Thickness(16, 8));

    public static readonly StyledProperty<double> SlotRadiusProperty =
        AvaloniaProperty.Register<ThreadStack, double>(nameof(SlotRadius), 12);

    // Opening is an accordion: it arrives (ease-out), a little longer than closing, which eases both ways so it
    // doesn't snap shut. The rows come in one after another, a few at most, so a long list doesn't keep you waiting.
    private const double OpenSeconds = 0.28, CloseSeconds = 0.22;
    private const double RowSeconds = 0.22, RowStagger = 0.03, RowRise = 8;
    private const int MostStaggered = 5;
    // Room being made, or given up, while a row is dragged: quick enough to keep up with the pointer.
    private const double MakeRoomSeconds = 0.2;

    private sealed class Gap
    {
        public int Index;
        public Tween Size;
    }

    private Tween _open = new(1);
    private double _openedAt = double.NegativeInfinity;
    private bool _settled;
    private bool _frameRequested;
    private readonly List<Gap> _gaps = new();
    private Control? _hidden;
    private Tween _hiddenSize = new(1);
    private Tween _slot = new(0);   // how strongly the landing slot shows (it fades in as a drag starts)
    private readonly List<(double Top, double Height, double Full, bool Slot)> _entries = new();
    private readonly HashSet<Control> _touched = new();

    private static readonly HashSet<AvaloniaProperty> Looks = new()
    {
        ShowThreadProperty, ThreadXProperty, ElbowYProperty, ElbowEndXProperty, ElbowRadiusProperty, ThreadThicknessProperty,
        ThreadBrushProperty, SlotBrushProperty, SlotBorderBrushProperty, SlotMarginProperty, SlotRadiusProperty,
    };

    public bool IsOpen { get => GetValue(IsOpenProperty); set => SetValue(IsOpenProperty, value); }
    public bool ShowThread { get => GetValue(ShowThreadProperty); set => SetValue(ShowThreadProperty, value); }
    public double ThreadX { get => GetValue(ThreadXProperty); set => SetValue(ThreadXProperty, value); }
    public double ElbowY { get => GetValue(ElbowYProperty); set => SetValue(ElbowYProperty, value); }
    public double ElbowEndX { get => GetValue(ElbowEndXProperty); set => SetValue(ElbowEndXProperty, value); }
    public double ElbowRadius { get => GetValue(ElbowRadiusProperty); set => SetValue(ElbowRadiusProperty, value); }
    public double ThreadThickness { get => GetValue(ThreadThicknessProperty); set => SetValue(ThreadThicknessProperty, value); }
    public IBrush? ThreadBrush { get => GetValue(ThreadBrushProperty); set => SetValue(ThreadBrushProperty, value); }
    public IBrush? SlotBrush { get => GetValue(SlotBrushProperty); set => SetValue(SlotBrushProperty, value); }
    public IBrush? SlotBorderBrush { get => GetValue(SlotBorderBrushProperty); set => SetValue(SlotBorderBrushProperty, value); }
    public Thickness SlotMargin { get => GetValue(SlotMarginProperty); set => SetValue(SlotMarginProperty, value); }
    public double SlotRadius { get => GetValue(SlotRadiusProperty); set => SetValue(SlotRadiusProperty, value); }

    /// <summary>How open it is as shown, 0 to 1.</summary>
    public double OpenProgress => _open.Value(Motion.Now);

    /// <summary>The height a gap opens to: the dragged row's.</summary>
    public double GapHeight { get; set; }

    // ------------------------------------------------------------------ dragging

    /// <summary>A row lifted out to be dragged: it disappears (what's dragged is its picture), keeping its place for now.</summary>
    public void Hide(Control child)
    {
        _hidden = child;
        child.Opacity = 0;
        _hiddenSize.Snap(1);
        _slot.To(1, Motion.Now, Motion.IsEnabled ? MakeRoomSeconds : 0, Ease.OutCubic);
        Animate();
    }

    /// <summary>
    /// Shows where a dragged row will land: before the child at <paramref name="index"/> (the stack's own children,
    /// the dragged one among them; <see cref="Children"/>.Count for the end), or, with -1, back in the dragged row's
    /// own place. Whatever room was made elsewhere closes again.
    /// </summary>
    public void ShowSlotAt(int index)
    {
        var now = Motion.Now;
        var seconds = Motion.IsEnabled ? MakeRoomSeconds : 0;
        if (index < 0 && _hidden is null) index = Children.Count;
        _hiddenSize.To(index < 0 ? 1 : 0, now, seconds, Ease.OutCubic);
        if (index >= 0 && !_gaps.Any(g => g.Index == index)) _gaps.Add(new Gap { Index = index, Size = new Tween(0) });
        foreach (var gap in _gaps)
        {
            var target = gap.Index == index ? 1 : 0;
            if (gap.Size.Target != target) gap.Size.To(target, now, seconds, Ease.OutCubic);
        }
        if (_hidden is null) _slot.To(index >= 0 ? 1 : 0, now, seconds, Ease.OutCubic);
        Animate();
    }

    /// <summary>Nothing will land here any more: room made for it closes (a row lifted from here gives its place up too).</summary>
    public void ClearSlot()
    {
        var now = Motion.Now;
        var seconds = Motion.IsEnabled ? MakeRoomSeconds : 0;
        foreach (var gap in _gaps) gap.Size.To(0, now, seconds, Ease.OutCubic);
        if (_hidden is not null) _hiddenSize.To(0, now, seconds, Ease.OutCubic);
        else _slot.To(0, now, seconds, Ease.OutCubic);
        Animate();
    }

    /// <summary>The drag is over and the lists are as they'll stay: every gap gone and the row shown, with nothing moving.</summary>
    public void EndDrag()
    {
        _gaps.Clear();
        if (_hidden is not null) _hidden.Opacity = 1;
        _hidden = null;
        _hiddenSize.Snap(1);
        _slot.Snap(0);
        InvalidateMeasure();
        Redraw();
    }

    /// <summary>
    /// Where something dragged to <paramref name="y"/> (in this stack's coordinates) would go: before the child at the
    /// index returned (<see cref="Children"/>.Count: at the end), or -1, back in the dragged row's own place. Worked out
    /// on the rows as they'll stand once the room being made now is made, so a gap opening under the pointer doesn't
    /// send it somewhere else: the pointer is over the gap, and that's where it stays.
    /// </summary>
    public int IndexAt(double y)
    {
        var gapAt = _gaps.FirstOrDefault(g => g.Size.Target >= 1)?.Index ?? -2;
        var hiddenAt = _hidden is null ? -1 : Children.IndexOf(_hidden);
        var ownKept = hiddenAt >= 0 && _hiddenSize.Target >= 1;
        int Own(int i) => hiddenAt >= 0 && (i == hiddenAt || i == hiddenAt + 1) ? -1 : i;
        var top = 0.0;
        for (var i = 0; i < Children.Count; i++)
        {
            if (i == gapAt) top += GapHeight;
            var height = Children[i].DesiredSize.Height;
            if (i == hiddenAt)
            {
                if (ownKept) top += height;
                continue;
            }
            if (y < top + height / 2) return Own(i);
            top += height;
        }
        return Own(Children.Count);
    }

    /// <summary>The box of the place a dragged row would land in now, in this stack's coordinates (null: none here).</summary>
    public Rect? SlotBox()
    {
        var y = 0.0;
        var width = Bounds.Width;
        for (var i = 0; i <= Children.Count; i++)
        {
            foreach (var gap in _gaps.Where(g => g.Index == i))
            {
                if (gap.Size.Target >= 1) return new Rect(0, y, width, GapHeight);
                y += GapHeight * gap.Size.Value(Motion.Now);
            }
            if (i == Children.Count) break;
            var child = Children[i];
            var height = child.DesiredSize.Height;
            if (ReferenceEquals(child, _hidden))
            {
                if (_hiddenSize.Target >= 1) return new Rect(0, y, width, height);
                height *= _hiddenSize.Value(Motion.Now);
            }
            y += height;
        }
        return null;
    }

    // ------------------------------------------------------------------ opening and closing

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (Looks.Contains(change.Property)) Redraw();
        if (change.Property != IsOpenProperty) return;
        var open = change.GetNewValue<bool>();
        if (!_settled || !Motion.IsEnabled)
        {
            _open.Snap(open ? 1 : 0);
            _openedAt = double.NegativeInfinity;
            InvalidateMeasure();
            return;
        }
        var now = Motion.Now;
        if (open)
        {
            _open.To(1, now, OpenSeconds, Ease.OutQuart);
            _openedAt = now;
        }
        else
        {
            _open.To(0, now, CloseSeconds, Ease.InOutCubic);
        }
        Animate();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // The first look isn't a change: it shows open or closed straight away.
        if (_settled) return;
        _settled = true;
        _open.Snap(IsOpen ? 1 : 0);
    }

    private bool Running(double now) =>
        _open.IsRunning(now) || now - _openedAt < RowSeconds + RowStagger * MostStaggered
        || _hiddenSize.IsRunning(now) || _slot.IsRunning(now) || _gaps.Any(g => g.Size.IsRunning(now));

    private void Animate()
    {
        InvalidateMeasure();
        Redraw();
        Motion.NextFrame(this, ref _frameRequested, OnFrame);
    }

    private void OnFrame()
    {
        _frameRequested = false;
        var now = Motion.Now;
        // Room that has closed again is forgotten
        _gaps.RemoveAll(g => g.Size.Target == 0 && !g.Size.IsRunning(now));
        InvalidateMeasure();
        Redraw();
        if (Running(now)) Motion.NextFrame(this, ref _frameRequested, OnFrame);
    }

    // ------------------------------------------------------------------ layout

    private double GapsAt(int index, double now) =>
        _gaps.Where(g => g.Index == index).Sum(g => GapHeight * g.Size.Value(now));

    protected override Size MeasureOverride(Size availableSize)
    {
        var now = Motion.Now;
        var width = 0.0;
        var height = 0.0;
        for (var i = 0; i < Children.Count; i++)
        {
            var child = Children[i];
            child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
            width = Math.Max(width, child.DesiredSize.Width);
            height += GapsAt(i, now) + child.DesiredSize.Height * (ReferenceEquals(child, _hidden) ? _hiddenSize.Value(now) : 1);
        }
        height += _gaps.Where(g => g.Index >= Children.Count).Sum(g => GapHeight * g.Size.Value(now));
        var open = _open.Value(now);
        return new Size(width, Math.Round(height * open));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var now = Motion.Now;
        var open = _open.Value(now);
        var opening = _open.Target >= 1;
        ClipToBounds = open < 1;
        _entries.Clear();
        var y = 0.0;
        var shown = 0;
        for (var i = 0; i <= Children.Count; i++)
        {
            foreach (var gap in _gaps.Where(g => i == Children.Count ? g.Index >= i : g.Index == i))
            {
                var size = GapHeight * gap.Size.Value(now);
                if (size > 0.5) _entries.Add((y, size, GapHeight, true));
                y += size;
            }
            if (i == Children.Count) break;

            var child = Children[i];
            var height = child.DesiredSize.Height;
            child.Arrange(new Rect(0, y, finalSize.Width, height));
            if (ReferenceEquals(child, _hidden))
            {
                var kept = height * _hiddenSize.Value(now);
                if (kept > 0.5) _entries.Add((y, kept, height, true));
                y += kept;
                continue;
            }
            _entries.Add((y, height, height, false));
            y += height;

            // Opening, the rows come in one after another; closing, they fade with the height, together.
            double reveal;
            if (opening)
            {
                var t = (now - _openedAt - Math.Min(shown, MostStaggered) * RowStagger) / RowSeconds;
                reveal = Ease.OutQuart(Math.Clamp(t, 0, 1));
            }
            else
            {
                reveal = Math.Clamp(open * 1.4 - 0.4, 0, 1);
            }
            shown++;
            // Only rows it's animating are touched: anyone else may set a row's opacity (a dragged row handing over)
            if (reveal >= 1)
            {
                if (_touched.Remove(child))
                {
                    child.Opacity = 1;
                    child.RenderTransform = null;
                }
            }
            else
            {
                _touched.Add(child);
                child.Opacity = reveal;
                child.RenderTransform = new TranslateTransform(0, -RowRise * (1 - reveal));
            }
        }
        Redraw();
        return finalSize;
    }

    // ------------------------------------------------------------------ the thread and the slot

    /// <summary>Something it draws changed (its layer, <see cref="ThreadStackLayer"/>, draws it again).</summary>
    public event Action? Drawn;

    private void Redraw() => Drawn?.Invoke();

    /// <summary>
    /// Draws the slot and the thread, in this stack's coordinates. (A panel can't draw under its own children, so a
    /// <see cref="ThreadStackLayer"/> behind it does, through this.)
    /// </summary>
    public void Draw(DrawingContext context)
    {
        var now = Motion.Now;
        var open = _open.Value(now);
        if (open <= 0 || _entries.Count == 0) return;

        // The slot a dragged row will land in
        var slotStrength = _slot.Value(now);
        if (slotStrength > 0)
        {
            var m = SlotMargin;
            foreach (var (top, height, full, slot) in _entries)
            {
                if (!slot || height < 2) continue;
                var box = new Rect(m.Left, top + m.Top * height / full, Math.Max(0, Bounds.Width - m.Left - m.Right),
                    Math.Max(0, height - (m.Top + m.Bottom) * height / full));
                if (box.Height < 1) continue;
                using (context.PushOpacity(slotStrength * Math.Clamp(height / full, 0, 1)))
                {
                    var pen = SlotBorderBrush is { } border ? new Pen(border, 1) : null;
                    context.DrawRectangle(SlotBrush, pen, box, SlotRadius, SlotRadius);
                }
            }
        }

        if (!ShowThread || ThreadBrush is not { } brush) return;
        var x = ThreadX;
        var r = ElbowRadius;
        var end = ElbowEndX;
        var pen2 = new Pen(brush, ThreadThickness, lineCap: PenLineCap.Round);
        var geometry = new StreamGeometry();
        var lastElbow = double.NaN;
        using (var g = geometry.Open())
        {
            foreach (var (top, height, full, _) in _entries)
            {
                var share = Math.Clamp(height / full, 0, 1);
                if (share < 0.02) continue;
                var elbow = top + ElbowY * share;
                lastElbow = elbow;
                g.BeginFigure(new Point(x, elbow - r), false);
                g.QuadraticBezierTo(new Point(x, elbow), new Point(x + r, elbow));
                g.LineTo(new Point(end, elbow));
                g.EndFigure(false);
            }
            if (!double.IsNaN(lastElbow))
            {
                // The trunk: from the top (where the header's own stem ends) down to the last elbow's bend
                g.BeginFigure(new Point(x, 0), false);
                g.LineTo(new Point(x, Math.Max(0, lastElbow - r)));
                g.EndFigure(false);
            }
        }
        using (context.PushOpacity(Math.Clamp(open * 1.4 - 0.4, 0, 1)))
            context.DrawGeometry(null, pen2, geometry);
    }
}

/// <summary>
/// Draws a <see cref="ThreadStack"/>'s thread and landing slot from behind it (put it under the list that holds the
/// stack, the same size), so the rows' own hover pills sit on top of them.
/// </summary>
public sealed class ThreadStackLayer : Control
{
    private ThreadStack? _stack;

    public ThreadStackLayer()
    {
        IsHitTestVisible = false;
    }

    public ThreadStack? Stack
    {
        get => _stack;
        set
        {
            if (ReferenceEquals(_stack, value)) return;
            if (_stack is not null) _stack.Drawn -= InvalidateVisual;
            _stack = value;
            if (_stack is not null) _stack.Drawn += InvalidateVisual;
            InvalidateVisual();
        }
    }

    public override void Render(DrawingContext context)
    {
        if (_stack is not { } stack || stack.TranslatePoint(default, this) is not { } at) return;
        using (context.PushTransform(Matrix.CreateTranslation(at.X, at.Y)))
            stack.Draw(context);
    }
}
