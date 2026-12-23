using System.Collections;
using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Modal.Services;
using Modal.ViewModels;

namespace Modal.Controls;

/// <summary>
/// One text selection across a list of lines (a log), as in a terminal: drag from a character on one line to a
/// character on another and everything between is selected, scrolling when the drag holds past the top or bottom.
/// Each line is its own <see cref="SelectableTextBlock"/> and the list only builds the lines on screen, so the
/// selection is kept by item (a line and a character at each end) and shown on whichever lines are built.
/// Double-click selects a word, triple-click a line, Ctrl+A everything, Ctrl+C copies.
/// </summary>
public static class LineSelection
{
    public static readonly AttachedProperty<bool> IsEnabledProperty =
        AvaloniaProperty.RegisterAttached<ListBox, bool>("IsEnabled", typeof(LineSelection));

    public static bool GetIsEnabled(ListBox list) => list.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(ListBox list, bool value) => list.SetValue(IsEnabledProperty, value);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ListBox, Controller> Controllers = new();

    static LineSelection()
    {
        IsEnabledProperty.Changed.AddClassHandler<ListBox>((list, e) =>
        {
            if (e.NewValue is true && !Controllers.TryGetValue(list, out _)) Controllers.Add(list, new Controller(list));
        });
    }

    /// <summary>The selected text of a list (empty without a selection), for tests and menus.</summary>
    public static string SelectedText(ListBox list) => Controllers.TryGetValue(list, out var c) ? c.SelectedText : "";

    private sealed class Controller
    {
        private readonly ListBox _list;
        private object? _anchorItem, _focusItem;
        private int _anchorChar, _focusChar;
        private bool _dragging;
        private Point _pressedAt;
        private Point _lastInViewer;
        private ScrollViewer? _viewer;
        private DispatcherTimer? _edgeScroll;
        private INotifyCollectionChanged? _items;
        private bool _applyQueued;
        private readonly MenuFlyout _menu;

        public Controller(ListBox list)
        {
            _list = list;
            // Focused on a click, so Ctrl+A and Ctrl+C reach it (the theme's list isn't focusable on its own).
            list.Focusable = true;
            list.AddHandler(InputElement.PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel);
            list.AddHandler(InputElement.PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
            list.AddHandler(InputElement.PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
            list.AddHandler(InputElement.PointerCaptureLostEvent, (_, _) => StopDragging(), RoutingStrategies.Bubble);
            list.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
            list.ContainerPrepared += (_, _) => QueueApply();
            list.PropertyChanged += (_, e) => { if (e.Property == ItemsControl.ItemsSourceProperty) Watch(); };
            Watch();

            var copy = new MenuItem { Header = "Copy", InputGesture = Modal.UI.Controls.CommandKey.Copy };
            copy.Click += (_, _) => Copy();
            var selectAll = new MenuItem { Header = "Select all", InputGesture = Modal.UI.Controls.CommandKey.SelectAll };
            selectAll.Click += (_, _) => SelectAll();
            _menu = new MenuFlyout { Items = { copy, selectAll } };
            _menu.Opening += (_, _) => copy.IsEnabled = HasSelection;
        }

        private IList? Items => _list.ItemsSource as IList;

        private bool HasSelection => _anchorItem is not null && _focusItem is not null
                                     && (!ReferenceEquals(_anchorItem, _focusItem) || _anchorChar != _focusChar);

        private void Watch()
        {
            if (_items is not null) _items.CollectionChanged -= OnItemsChanged;
            _items = _list.ItemsSource as INotifyCollectionChanged;
            if (_items is not null) _items.CollectionChanged += OnItemsChanged;
        }

        private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            // Cleared (a new launch): nothing left to select.
            if (e.Action == NotifyCollectionChangedAction.Reset) _anchorItem = _focusItem = null;
            QueueApply();
        }

        // ------------------------------------------------------------ pointer

        private void OnPressed(object? sender, PointerPressedEventArgs e)
        {
            var point = e.GetCurrentPoint(_list);
            if (IsOnScrollBar(e.Source as Visual)) return;
            if (point.Properties.IsRightButtonPressed) { _list.Focus(); return; }
            if (!point.Properties.IsLeftButtonPressed || HitTest(point.Position) is not { } at) return;

            _list.Focus();
            _pressedAt = point.Position;
            switch (e.ClickCount)
            {
                case 2:
                    (_anchorItem, _anchorChar, _focusItem, _focusChar) = Word(at.Item, at.Char);
                    break;
                case >= 3:
                    (_anchorItem, _anchorChar, _focusItem, _focusChar) = (at.Item, 0, at.Item, TextOf(at.Item).Length);
                    break;
                default:
                    if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && _anchorItem is not null) (_focusItem, _focusChar) = at;
                    else (_anchorItem, _anchorChar, _focusItem, _focusChar) = (at.Item, at.Char, at.Item, at.Char);
                    break;
            }
            Apply();
            _dragging = e.ClickCount == 1;
            _viewer = _list.FindDescendantOfType<ScrollViewer>();
            if (_dragging)
            {
                // Captured, the pointer belongs to the list, so the list shows the cursor for what's under it.
                TextCursors.Set(_list, CursorAt(point.Position));
                e.Pointer.Capture(_list);
            }
            // The list doesn't select the row, and the line doesn't start a selection of its own.
            e.Handled = true;
        }

        private void OnMoved(object? sender, PointerEventArgs e)
        {
            if (!_dragging) return;
            var position = e.GetPosition(_list);
            if (_viewer is not null) _lastInViewer = e.GetPosition(_viewer);
            Extend(position);
            TextCursors.Set(_list, CursorAt(position));
            UpdateEdgeScroll();
        }

        private void OnReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (!_dragging) return;
            e.Pointer.Capture(null);
            StopDragging();
        }

        private void StopDragging()
        {
            if (_dragging) _list.Cursor = null;
            _dragging = false;
            _edgeScroll?.Stop();
        }

        private void Extend(Point position)
        {
            if (HitTest(position) is not { } at || (ReferenceEquals(at.Item, _focusItem) && at.Char == _focusChar)) return;
            (_focusItem, _focusChar) = at;
            Apply();
        }

        private static bool IsOnScrollBar(Visual? source)
        {
            for (var v = source; v is not null; v = v.GetVisualParent())
                if (v is Avalonia.Controls.Primitives.ScrollBar) return true;
            return false;
        }

        /// <summary>The text cursor only right on a line's text; the arrow anywhere else.</summary>
        private Cursor CursorAt(Point position)
        {
            foreach (var (_, block, rect) in Lines())
            {
                if (!rect.Contains(position)) continue;
                return _list.TranslatePoint(position, block) is { } local && TextCursors.IsOverText(block, local)
                    ? TextCursors.Text : TextCursors.Arrow;
            }
            return TextCursors.Arrow;
        }

        /// <summary>Holding the drag above or below the list scrolls it, faster the further out the pointer is.</summary>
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
                _viewer.Offset = new Vector(_viewer.Offset.X,
                    Math.Clamp(_viewer.Offset.Y + step, 0, Math.Max(0, _viewer.Extent.Height - _viewer.Viewport.Height)));
                // The lines now under the pointer are built on the next layout pass.
                _list.UpdateLayout();
                if (_viewer.TranslatePoint(_lastInViewer, _list) is { } inList) Extend(inList);
            });
            if (!_edgeScroll.IsEnabled) _edgeScroll.Start();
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
                Copy();
                e.Handled = true;
            }
        }

        private void SelectAll()
        {
            if (Items is not { Count: > 0 } items) return;
            (_anchorItem, _anchorChar) = (items[0], 0);
            (_focusItem, _focusChar) = (items[^1], TextOf(items[^1]).Length);
            Apply();
            _list.Focus();
        }

        private void Copy() => _ = Platform.CopyAsync(SelectedText);

        // ------------------------------------------------------------ the selection

        /// <summary>The selected text, one line per log line.</summary>
        public string SelectedText
        {
            get
            {
                if (!HasSelection || Items is not { } items || Range() is not { } r) return "";
                var parts = new List<string>();
                for (var i = r.StartLine; i <= r.EndLine; i++)
                {
                    var text = TextOf(items[i]);
                    var from = i == r.StartLine ? Math.Min(r.StartChar, text.Length) : 0;
                    var to = i == r.EndLine ? Math.Min(r.EndChar, text.Length) : text.Length;
                    parts.Add(text[from..Math.Max(from, to)]);
                }
                return string.Join(Environment.NewLine, parts);
            }
        }

        /// <summary>
        /// Start and end in reading order. A line that has scrolled out of the log (it keeps the newest lines)
        /// counts as the first one still there.
        /// </summary>
        private (int StartLine, int StartChar, int EndLine, int EndChar)? Range()
        {
            if (_anchorItem is null || _focusItem is null || Items is not { Count: > 0 } items) return null;
            int anchor = IndexOf(items, _anchorItem), focus = IndexOf(items, _focusItem);
            var anchorChar = _anchorChar;
            var focusChar = _focusChar;
            if (anchor < 0) (anchor, anchorChar) = (0, 0);
            if (focus < 0) (focus, focusChar) = (0, 0);
            return (anchor, anchorChar).CompareTo((focus, focusChar)) <= 0
                ? (anchor, anchorChar, focus, focusChar)
                : (focus, focusChar, anchor, anchorChar);
        }

        // Lines are records, so equal text would be "equal": the very line is looked for.
        private static int IndexOf(IList items, object item)
        {
            for (var i = items.Count - 1; i >= 0; i--)
                if (ReferenceEquals(items[i], item)) return i;
            return -1;
        }

        private void QueueApply()
        {
            if (_applyQueued) return;
            _applyQueued = true;
            Dispatcher.UIThread.Post(() => { _applyQueued = false; Apply(); }, DispatcherPriority.Loaded);
        }

        /// <summary>Shows the selection on the lines that are built.</summary>
        private void Apply()
        {
            var range = HasSelection ? Range() : null;
            foreach (var (index, block, _) in Lines())
            {
                block.ContextFlyout = _menu;
                int from = 0, to = 0;
                if (range is { } r && index >= r.StartLine && index <= r.EndLine)
                {
                    var length = block.Text?.Length ?? 0;
                    from = index == r.StartLine ? Math.Min(r.StartChar, length) : 0;
                    to = index == r.EndLine ? Math.Min(r.EndChar, length) : length;
                }
                if (block.SelectionStart != from) block.SelectionStart = from;
                if (block.SelectionEnd != to) block.SelectionEnd = to;
            }
        }

        /// <summary>The built lines, top to bottom: their index, text block and bounds in the list.</summary>
        private List<(int Index, SelectableTextBlock Block, Rect Rect)> Lines()
        {
            var lines = new List<(int, SelectableTextBlock, Rect)>();
            foreach (var container in _list.GetRealizedContainers())
            {
                if (!container.IsVisible) continue;
                var index = _list.IndexFromContainer(container);
                if (index < 0 || container.FindDescendantOfType<SelectableTextBlock>() is not { } block) continue;
                if (container.TranslatePoint(default, _list) is not { } topLeft) continue;
                lines.Add((index, block, new Rect(topLeft, container.Bounds.Size)));
            }
            lines.Sort((a, b) => a.Item1.CompareTo(b.Item1));
            return lines;
        }

        /// <summary>
        /// The line and character under a point (in the list's coordinates). Between or beside lines it's the nearest;
        /// above the built lines, the start of the first; below, the end of the last.
        /// </summary>
        private (object Item, int Char)? HitTest(Point point)
        {
            if (Items is not { } items) return null;
            (object, int)? best = null;
            foreach (var (index, block, rect) in Lines())
            {
                if (index >= items.Count) continue;
                var item = items[index]!;
                if (point.Y < rect.Top) return best ?? (item, 0);
                if (point.Y <= rect.Bottom) return (item, IndexAt(block, _list.TranslatePoint(point, block) ?? default));
                best = (item, TextOf(item).Length);
            }
            return best;
        }

        private static int IndexAt(SelectableTextBlock block, Point point)
        {
            var length = block.Text?.Length ?? 0;
            var local = point - new Point(block.Padding.Left, block.Padding.Top);
            // Left of the text is its start (the hit test would say so too, but not above or below it).
            if (local.X <= 0) return local.Y > block.Bounds.Height ? length : 0;
            var hit = block.TextLayout.HitTestPoint(local);
            return Math.Clamp(hit.CharacterHit.FirstCharacterIndex + hit.CharacterHit.TrailingLength, 0, length);
        }

        private static string TextOf(object? item) => item switch
        {
            LogLineViewModel line => line.Text,
            null => "",
            _ => item.ToString() ?? "",
        };

        /// <summary>The word around a character (letters and digits; anything else is a word of its own).</summary>
        private static (object, int, object, int) Word(object item, int index)
        {
            var text = TextOf(item);
            if (text.Length == 0) return (item, 0, item, 0);
            var i = Math.Clamp(index, 0, text.Length - 1);
            if (!char.IsLetterOrDigit(text[i]) && i > 0 && char.IsLetterOrDigit(text[i - 1])) i--;
            if (!char.IsLetterOrDigit(text[i])) return (item, i, item, i + 1);
            int start = i, end = i;
            while (start > 0 && char.IsLetterOrDigit(text[start - 1])) start--;
            while (end < text.Length && char.IsLetterOrDigit(text[end])) end++;
            return (item, start, item, end);
        }
    }
}
