using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Modal.UI.Controls;

/// <summary>
/// Moves things to where a change puts them. The change is made and laid out at once; whatever was on screen before and
/// still is then starts from where it was and glides to its new place, even into another list, and what's new fades in.
/// Another change halfway carries on from where everything is at that moment. Only transforms move, so it costs no
/// layout per frame. With Reduce motion the change simply happens.
/// <para>What moves is marked with <c>Glide.Key</c>: the thing it stands for (its view model), the same before and after.</para>
/// </summary>
public sealed class Glide
{
    public static readonly AttachedProperty<object?> KeyProperty =
        AvaloniaProperty.RegisterAttached<Glide, Control, object?>("Key");

    public static object? GetKey(Control c) => c.GetValue(KeyProperty);
    public static void SetKey(Control c, object? value) => c.SetValue(KeyProperty, value);

    /// <summary>Where something sets off from: its top-left corner in the area, and its size next to its own.</summary>
    public readonly record struct From(Point At, double Scale = 1);

    private const double Seconds = 0.28, FadeSeconds = 0.2;

    private sealed class Move
    {
        public Vector Offset;
        public double Scale = 1;
        public double Start;
        public bool FadesIn;
        public List<Control>? Raised;
    }

    private readonly Control _area;
    private readonly Dictionary<Control, Move> _moves = new();
    private bool _frameRequested;

    /// <param name="area">What's moved is inside it, and only what shows in its box is animated.</param>
    public Glide(Control area)
    {
        _area = area;
    }

    public bool IsMoving => _moves.Count > 0;

    /// <summary>
    /// Makes <paramref name="change"/> and glides everything to where it ends up. <paramref name="from"/>: things that set
    /// off from somewhere else than where they stood (dropped after a drag: from under the pointer), above the others.
    /// </summary>
    public void Run(Action change, IReadOnlyDictionary<object, From>? from = null)
    {
        if (!Motion.IsEnabled || !_area.IsEffectivelyVisible || _area.Bounds.Width <= 0)
        {
            Settle();
            change();
            return;
        }
        var view = new Rect(_area.Bounds.Size);
        var before = new Dictionary<object, From>();
        foreach (var (key, control) in Things())
            if (control.TranslatePoint(default, _area) is { } at && view.Intersects(new Rect(at, control.Bounds.Size)))
                before[key] = new From(at, _moves.TryGetValue(control, out var move) ? CurrentScale(move) : 1);

        Settle();
        change();
        _area.UpdateLayout();

        var now = Motion.Now;
        foreach (var (key, control) in Things())
        {
            if (control.TranslatePoint(default, _area) is not { } at || !view.Intersects(new Rect(at, control.Bounds.Size))) continue;
            if (from is not null && from.TryGetValue(key, out var start))
                _moves[control] = new Move { Offset = start.At - at, Scale = start.Scale, Start = now, Raised = Raise(control) };
            else if (!before.TryGetValue(key, out start))
                _moves[control] = new Move { Start = now, FadesIn = true };
            else if (Math.Abs(start.At.X - at.X) > 0.5 || Math.Abs(start.At.Y - at.Y) > 0.5 || start.Scale < 0.999)
                _moves[control] = new Move { Offset = start.At - at, Scale = start.Scale, Start = now };
        }
        foreach (var control in _moves.Keys) control.RenderTransformOrigin = RelativePoint.TopLeft;
        Draw(now);
        if (_moves.Count > 0) RequestFrame();
    }

    /// <summary>Everything still on its way is where it's going, now.</summary>
    public void Settle()
    {
        foreach (var (control, move) in _moves) Rest(control, move);
        _moves.Clear();
    }

    private static void Rest(Control control, Move move)
    {
        control.RenderTransform = null;
        if (move.FadesIn) control.Opacity = 1;
        if (move.Raised is not null) foreach (var c in move.Raised) c.ZIndex = 0;
    }

    /// <summary>Above everything it passes: it and what holds it, up to the area.</summary>
    private List<Control> Raise(Control control)
    {
        var raised = new List<Control>();
        for (Visual? v = control; v is not null && !ReferenceEquals(v, _area); v = v.GetVisualParent())
            if (v is Control { ZIndex: 0 } c)
            {
                c.ZIndex = 1;
                raised.Add(c);
            }
        return raised;
    }

    private static double CurrentScale(Move move) =>
        move.Scale + (1 - move.Scale) * Ease.OutQuart(Math.Clamp((Motion.Now - move.Start) / Seconds, 0, 1));

    /// <summary>What's marked in the area and shows (nothing marked is inside something marked).</summary>
    private IEnumerable<(object Key, Control Control)> Things()
    {
        var stack = new Stack<Visual>();
        stack.Push(_area);
        while (stack.Count > 0)
        {
            var visual = stack.Pop();
            if (!visual.IsVisible || visual.Opacity <= 0) continue;
            if (visual is Control control && GetKey(control) is { } key)
            {
                yield return (key, control);
                continue;
            }
            foreach (var child in visual.GetVisualChildren()) stack.Push(child);
        }
    }

    private void Draw(double now)
    {
        List<Control>? done = null;
        foreach (var (control, move) in _moves)
        {
            var t = (now - move.Start) / (move.FadesIn ? FadeSeconds : Seconds);
            if (t >= 1 || !control.IsAttachedToVisualTree())
            {
                Rest(control, move);
                (done ??= new()).Add(control);
                continue;
            }
            var left = 1 - Ease.OutQuart(Math.Clamp(t, 0, 1));
            if (move.FadesIn)
            {
                control.Opacity = 1 - left;
                continue;
            }
            var scale = 1 + (move.Scale - 1) * left;
            control.RenderTransform = new MatrixTransform(new Matrix(scale, 0, 0, scale, move.Offset.X * left, move.Offset.Y * left));
        }
        if (done is not null) foreach (var control in done) _moves.Remove(control);
    }

    private void RequestFrame()
    {
        if (_frameRequested || TopLevel.GetTopLevel(_area) is not { } top) return;
        _frameRequested = true;
        top.RequestAnimationFrame(_ =>
        {
            _frameRequested = false;
            Draw(Motion.Now);
            if (_moves.Count > 0) RequestFrame();
        });
    }
}
