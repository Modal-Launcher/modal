using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Modal.UI.Icons;

namespace Modal.UI.Controls;

/// <summary>
/// Draws one of the app's icons (named by <see cref="LucideIconKind"/>): a 24×24 outline stroked with round caps and joins.
/// Every icon in the app uses the same <see cref="Size"/> (18px by default, set once in the theme)
/// and inherits <see cref="Foreground"/> from its parent, like text does.
/// <para>
/// Drawn from Modal's own pack (<see cref="ModalIconData"/>): lines at its heavier weight plus its solid parts. Kinds it
/// has no picture of yet fall back to Lucide's outline, drawn at Modal's weight so they sit together.
/// </para>
/// <para>
/// With the <c>spin</c> class it turns (a loading spinner). The turning is drawn rather than animated through a
/// property, so it only costs anything while the icon is actually being drawn: a spinner in a hidden button, an
/// unseen page or a minimized window does no work at all.
/// </para>
/// </summary>
public class LucideIcon : Control
{
    private const double GridSize = 24;
    private const double SpinSeconds = 0.9;

    private static readonly System.Diagnostics.Stopwatch SpinClock = System.Diagnostics.Stopwatch.StartNew();

    private IPen? _pen;
    private bool _frameRequested;

    public LucideIcon()
    {
        Classes.CollectionChanged += (_, _) =>
        {
            var spinning = Classes.Contains("spin");
            if (spinning == _spinning) return;
            _spinning = spinning;
            if (!spinning) Hidden.Remove(this);
            InvalidateVisual();
        };
    }

    private bool _spinning;

    /// <summary>Each kind's line geometry, parsed once (null: none).</summary>
    private static readonly Dictionary<LucideIconKind, Geometry?> Cache = new();

    private static string? PathData(LucideIconKind kind) => ModalIconData.GetPathData(kind) ?? (ModalIconData.GetFillData(kind) is null ? LucideIconData.GetPathData(kind) : null);

    public static readonly StyledProperty<LucideIconKind> KindProperty =
        AvaloniaProperty.Register<LucideIcon, LucideIconKind>(nameof(Kind));

    public static readonly StyledProperty<double> SizeProperty =
        AvaloniaProperty.Register<LucideIcon, double>(nameof(Size), 18);

    public static readonly StyledProperty<double> StrokeThicknessProperty =
        AvaloniaProperty.Register<LucideIcon, double>(nameof(StrokeThickness), 2);

    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        TextElement.ForegroundProperty.AddOwner<LucideIcon>();

    static LucideIcon()
    {
        AffectsRender<LucideIcon>(KindProperty, SizeProperty, StrokeThicknessProperty, ForegroundProperty);
        AffectsMeasure<LucideIcon>(SizeProperty);
    }

    public LucideIconKind Kind
    {
        get => GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    public double Size
    {
        get => GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    /// <summary>Stroke width on the 24px grid (Lucide's default is 2); it scales with <see cref="Size"/>.</summary>
    public double StrokeThickness
    {
        get => GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) => new(Size, Size);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ForegroundProperty || change.Property == StrokeThicknessProperty) _pen = null;
    }

    public override void Render(DrawingContext context)
    {
        if (Foreground is null || Size <= 0) return;
        var geometry = GetGeometry(Kind);
        var solid = GetFill(Kind);
        if (geometry is null && solid is null) return;

        var scale = Size / GridSize;
        var offsetX = (Bounds.Width - Size) / 2;
        var offsetY = (Bounds.Height - Size) / 2;
        // (StrokeThickness 2 is the reference: Modal draws its lines at its own weight in proportion to it.)
        _pen ??= new Pen(Foreground, StrokeThickness * ModalIconData.Stroke / 2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);

        var transform = Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(offsetX, offsetY);
        if (_spinning)
        {
            // Turned about its own centre, one full turn every 0.9 s; the next frame is asked for only from here,
            // so it stops by itself when nobody draws it.
            var angle = SpinClock.Elapsed.TotalSeconds % SpinSeconds / SpinSeconds * 2 * Math.PI;
            var centre = new Point(Bounds.Width / 2, Bounds.Height / 2);
            transform *= Matrix.CreateTranslation(-centre.X, -centre.Y) * Matrix.CreateRotation(angle) * Matrix.CreateTranslation(centre.X, centre.Y);
            RequestNextFrame();
        }
        using (context.PushTransform(transform))
        {
            if (geometry is null) { }
            else context.DrawGeometry(null, _pen, geometry);
            if (solid is not null) context.DrawGeometry(Foreground, null, solid);
        }
    }

    /// <summary>The icon drawn into something else's drawing, <paramref name="size"/> wide from the top left corner.</summary>
    public static void Draw(DrawingContext context, LucideIconKind kind, double size, IBrush brush)
    {
        using (context.PushTransform(Matrix.CreateScale(size / GridSize, size / GridSize)))
        {
            if (GetGeometry(kind) is { } lines)
                context.DrawGeometry(null, new Pen(brush, ModalIconData.Stroke, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), lines);
            if (GetFill(kind) is { } solid) context.DrawGeometry(brush, null, solid);
        }
    }

    private void RequestNextFrame()
    {
        Hidden.Remove(this); // being drawn: the frame loop carries it
        if (_frameRequested || !AnimationPause.MayContinue(this) || TopLevel.GetTopLevel(this) is not { } top) return;
        _frameRequested = true;
        top.RequestAnimationFrame(_ =>
        {
            _frameRequested = false;
            if (!_spinning) return;
            if (IsEffectivelyVisible) InvalidateVisual();
            else WatchUntilShown();
        });
    }

    // ------------------------------------------------------------ spinners that can't be seen

    // A spinner inside something hidden (a button that isn't showing, a page in the background) isn't drawn, so its
    // loop stops. Avalonia doesn't redraw it when the hidden parent shows again, so one shared check, a few times a
    // second and only while there are such spinners, starts them again once they can be seen.
    private static readonly HashSet<LucideIcon> Hidden = new();
    private static Avalonia.Threading.DispatcherTimer? _watch;

    private void WatchUntilShown()
    {
        if (!_spinning || TopLevel.GetTopLevel(this) is null) return;
        Hidden.Add(this);
        _watch ??= new Avalonia.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(200), Avalonia.Threading.DispatcherPriority.Background, (_, _) => CheckHidden());
        if (!_watch.IsEnabled) _watch.Start();
    }

    private static void CheckHidden()
    {
        if (AnimationPause.IsPaused) return; // minimized: nothing can be seen anyway
        List<LucideIcon>? shown = null;
        foreach (var icon in Hidden)
            if (icon.IsEffectivelyVisible) (shown ??= new()).Add(icon);
        if (shown is not null)
            foreach (var icon in shown)
            {
                Hidden.Remove(icon);
                icon.InvalidateVisual();
            }
        if (Hidden.Count == 0) _watch?.Stop();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // Created inside something hidden, it may never be drawn until that shows.
        if (_spinning) Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (_spinning && !IsEffectivelyVisible) WatchUntilShown();
        }, Avalonia.Threading.DispatcherPriority.Background);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Hidden.Remove(this);
    }

    /// <summary>Modal's own icons' solid parts, parsed once (null: none).</summary>
    private static readonly Dictionary<LucideIconKind, Geometry?> FillCache = new();

    private static Geometry? GetFill(LucideIconKind kind)
    {
        lock (FillCache)
        {
            if (!FillCache.TryGetValue(kind, out var geometry))
            {
                var data = ModalIconData.GetFillData(kind);
                geometry = data is null ? null : Geometry.Parse(data);
                FillCache[kind] = geometry;
            }
            return geometry;
        }
    }

    private static Geometry? GetGeometry(LucideIconKind kind)
    {
        lock (Cache)
        {
            if (!Cache.TryGetValue(kind, out var geometry))
            {
                var data = PathData(kind);
                geometry = data is null ? null : Geometry.Parse(data);
                Cache[kind] = geometry;
            }
            return geometry;
        }
    }
}
