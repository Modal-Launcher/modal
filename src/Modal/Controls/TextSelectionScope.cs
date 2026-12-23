using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Modal.Services;

namespace Modal.Controls;

/// <summary>
/// One text selection across a whole description, as in a browser: drag from anywhere to anywhere and every
/// paragraph, heading, list item and code block in between is selected. Each block is its own text control, so
/// this keeps the selection (a start and an end, each a block and a character) and shows the right part in each.
/// Double-click selects a word, triple-click a paragraph, Ctrl+A everything, Ctrl+C copies; dragging past the top
/// or bottom of the page scrolls it.
/// </summary>
internal sealed class TextSelectionScope
{
    private readonly Control _root;
    private readonly List<RichTextBlock> _blocks = new();
    private (int Block, int Index) _anchor, _focus;
    private bool _hasSelection;
    private bool _dragging;
    private Point _pressedAt;
    private Point _lastInViewer;
    private ScrollViewer? _viewer;
    private DispatcherTimer? _edgeScroll;

    public TextSelectionScope(Control root)
    {
        _root = root;
        root.Focusable = true;
        root.AddHandler(InputElement.PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel);
        root.AddHandler(InputElement.PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        root.AddHandler(InputElement.PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        root.AddHandler(InputElement.PointerCaptureLostEvent, (_, _) => StopDragging(), RoutingStrategies.Bubble);
        root.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Bubble);
        // Pressing focuses the description (for Ctrl+A / Ctrl+C), and focus asks to bring the whole of it into view,
        // which scrolled the page under the pointer: a link moved away mid-click and the click missed it.
        root.AddHandler(Control.RequestBringIntoViewEvent, (_, e) =>
        {
            if (e.TargetObject == root) e.Handled = true;
        }, RoutingStrategies.Bubble);
    }

    public bool HasSelection => _hasSelection && _anchor != _focus;

    public void Clear()
    {
        _blocks.Clear();
        _hasSelection = false;
    }

    /// <summary>Blocks register as they're built, which is reading order.</summary>
    public void Register(RichTextBlock block)
    {
        block.Scope = this;
        _blocks.Add(block);
    }

    // ------------------------------------------------------------ pointer

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        var point = e.GetCurrentPoint(_root);
        if (!point.Properties.IsLeftButtonPressed || _blocks.Count == 0) return;
        // Buttons inside the description (pictures that are links, collapsible headers) keep their clicks, and a
        // video its own (its bars are dragged).
        if (IsInsideInteractive(e.Source as Visual)) return;

        var hit = HitTest(point.Position);
        if (hit is not { } at) return;
        _root.Focus();
        _pressedAt = point.Position;
        switch (e.ClickCount)
        {
            case 2:
                (_anchor, _focus) = Word(at);
                break;
            case >= 3:
                (_anchor, _focus) = ((at.Block, 0), (at.Block, _blocks[at.Block].Length));
                break;
            default:
                if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && _hasSelection) _focus = at;
                else _anchor = _focus = at;
                break;
        }
        _hasSelection = true;
        Apply();
        _dragging = e.ClickCount == 1;
        _viewer = _root.FindAncestorOfType<ScrollViewer>();
        if (_dragging)
        {
            // While dragging, the pointer belongs to the whole description, so it takes over the cursor: what's under
            // the pointer, starting with what was pressed (a click on a link stays a hand, never flashing the text cursor).
            _cursorBeforeDrag = _root.Cursor;
            _root.Cursor = CursorAt(point.Position, pressing: true);
            e.Pointer.Capture(_root);
        }
        e.Handled = true;
    }

    public bool IsDragging => _dragging;

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (!_dragging) return;
        var position = e.GetPosition(_root);
        if (_viewer is not null) _lastInViewer = e.GetPosition(_viewer);
        Extend(position);
        TextCursors.Set(_root, CursorAt(position, pressing: IsClick(position)));
        UpdateEdgeScroll();
    }

    /// <summary>Still within a click of where it was pressed (not yet a drag).</summary>
    private bool IsClick(Point position)
    {
        var moved = position - _pressedAt;
        return Math.Abs(moved.X) <= 4 && Math.Abs(moved.Y) <= 4;
    }

    /// <summary>
    /// The cursor for a point mid-drag: the text cursor only right on text, the arrow elsewhere; a hand over a link
    /// while it's still a click (once it's a drag, links are just text being selected).
    /// </summary>
    private Cursor CursorAt(Point position, bool pressing)
    {
        foreach (var i in VisibleBlocks())
        {
            var block = _blocks[i];
            if (_root.TranslatePoint(position, block) is not { } local) continue;
            if (!new Rect(block.Bounds.Size).Contains(local)) continue;
            var cursor = block.CursorAt(local);
            return cursor == TextCursors.Link && !pressing ? TextCursors.Text : cursor;
        }
        return TextCursors.Arrow;
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_dragging) return;
        var position = e.GetPosition(_root);
        e.Pointer.Capture(null);
        StopDragging();

        // A click without a drag on a link opens it.
        if (IsClick(position) && HitTest(position) is { } at)
        {
            var block = _blocks[at.Block];
            if (block.LinkAt(_root.TranslatePoint(position, block) ?? default) is { } url)
            {
                _hasSelection = false;
                Apply();
                RichTextBlock.OpenLink(url);
            }
        }
    }

    private Cursor? _cursorBeforeDrag;

    private void StopDragging()
    {
        if (_dragging) _root.Cursor = _cursorBeforeDrag;
        _dragging = false;
        _edgeScroll?.Stop();
    }

    private void Extend(Point position)
    {
        if (HitTest(position) is not { } at || at == _focus) return;
        _focus = at;
        Apply();
    }

    /// <summary>Holding the drag above or below the page scrolls it, faster the further out the pointer is.</summary>
    private void UpdateEdgeScroll()
    {
        if (_viewer is null) return;
        var outside = _lastInViewer.Y < 0 || _lastInViewer.Y > _viewer.Viewport.Height;
        if (!outside)
        {
            _edgeScroll?.Stop();
            return;
        }
        _edgeScroll ??= new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Input, (_, _) =>
        {
            if (!_dragging || _viewer is null) return;
            var over = _lastInViewer.Y < 0 ? _lastInViewer.Y : _lastInViewer.Y - _viewer.Viewport.Height;
            if (over == 0) return;
            var step = Math.Sign(over) * Math.Min(60, 2 + Math.Abs(over) * 0.35);
            _viewer.Offset = new Vector(_viewer.Offset.X, Math.Clamp(_viewer.Offset.Y + step, 0, Math.Max(0, _viewer.Extent.Height - _viewer.Viewport.Height)));
            if (_viewer.TranslatePoint(_lastInViewer, _root) is { } inRoot) Extend(inRoot);
        });
        if (!_edgeScroll.IsEnabled) _edgeScroll.Start();
    }

    private bool IsInsideInteractive(Visual? source)
    {
        for (var v = source; v is not null && v != _root; v = v.GetVisualParent())
            if (v is Button or TextBox or Avalonia.Controls.Primitives.ScrollBar or SelectableTextBlock and not RichTextBlock or VideoEmbed) return true;
        return false;
    }

    // ------------------------------------------------------------ keyboard

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (!Modal.UI.Controls.CommandKey.IsHeld(e.KeyModifiers)) return;
        if (e.Key == Key.A)
        {
            SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.C && HasSelection)
        {
            _ = Platform.CopyAsync(SelectedText);
            e.Handled = true;
        }
    }

    // ------------------------------------------------------------ the selection

    public void SelectAll()
    {
        var visible = VisibleBlocks().ToList();
        if (visible.Count == 0) return;
        _anchor = (visible[0], 0);
        _focus = (visible[^1], _blocks[visible[^1]].Length);
        _hasSelection = true;
        Apply();
        _root.Focus();
    }

    public void Copy() => _ = Platform.CopyAsync(SelectedText);

    /// <summary>The selected text, paragraphs separated by blank lines.</summary>
    public string SelectedText
    {
        get
        {
            if (!HasSelection) return "";
            var parts = new List<string>();
            foreach (var block in _blocks)
                if (block.SelectionStart != block.SelectionEnd && block.SelectedText is { Length: > 0 } text) parts.Add(text);
            return string.Join(Environment.NewLine + Environment.NewLine, parts);
        }
    }

    /// <summary>All of it (for "Copy all text").</summary>
    public string AllText => string.Join(Environment.NewLine + Environment.NewLine,
        _blocks.Select(b => b.Inlines?.Text?.Trim() ?? "").Where(t => t.Length > 0));

    private void Apply()
    {
        var (start, end) = Compare(_anchor, _focus) <= 0 ? (_anchor, _focus) : (_focus, _anchor);
        for (var i = 0; i < _blocks.Count; i++)
        {
            var block = _blocks[i];
            int from = 0, to = 0;
            if (_hasSelection && i >= start.Block && i <= end.Block)
            {
                from = i == start.Block ? start.Index : 0;
                to = i == end.Block ? end.Index : block.Length;
            }
            if (block.SelectionStart != from) block.SelectionStart = from;
            if (block.SelectionEnd != to) block.SelectionEnd = to;
        }
    }

    private static int Compare((int Block, int Index) a, (int Block, int Index) b)
        => a.Block != b.Block ? a.Block.CompareTo(b.Block) : a.Index.CompareTo(b.Index);

    private IEnumerable<int> VisibleBlocks()
    {
        for (var i = 0; i < _blocks.Count; i++)
            if (_blocks[i].IsEffectivelyVisible && _blocks[i].Bounds.Height > 0) yield return i;
    }

    /// <summary>
    /// The block and character under a point (in the root's coordinates). Between blocks, it's the end of the one
    /// above; above everything, the very start; below, the very end.
    /// </summary>
    private (int Block, int Index)? HitTest(Point point)
    {
        (int Block, int Index)? best = null;
        foreach (var i in VisibleBlocks())
        {
            var block = _blocks[i];
            if (block.TranslatePoint(default, _root) is not { } topLeft) continue;
            var rect = new Rect(topLeft, block.Bounds.Size);
            if (point.Y < rect.Top)
                return best ?? (i, 0);
            if (point.Y <= rect.Bottom && point.X >= rect.Left - 24 && point.X <= rect.Right + 24)
                return (i, block.IndexAt(point - topLeft));
            best = (i, point.Y > rect.Bottom ? block.Length : block.IndexAt(point - topLeft));
        }
        return best;
    }

    /// <summary>The word around a character (letters and digits; anything else is a word of its own).</summary>
    private ((int, int), (int, int)) Word((int Block, int Index) at)
    {
        var text = _blocks[at.Block].Inlines?.Text ?? "";
        if (text.Length == 0) return (at, at);
        var i = Math.Clamp(at.Index, 0, text.Length - 1);
        if (!char.IsLetterOrDigit(text[i]) && i > 0 && char.IsLetterOrDigit(text[i - 1])) i--;
        if (!char.IsLetterOrDigit(text[i])) return ((at.Block, i), (at.Block, i + 1));
        int start = i, end = i;
        while (start > 0 && char.IsLetterOrDigit(text[start - 1])) start--;
        while (end < text.Length && char.IsLetterOrDigit(text[end])) end++;
        return ((at.Block, start), (at.Block, end));
    }
}
