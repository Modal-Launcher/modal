using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using Modal.Services;

namespace Modal.Controls;

/// <summary>
/// A wrapping, selectable text block whose links are part of the text (so they wrap like words) and open in the
/// default browser when clicked. Drag to select; right-click to copy, select all, copy the whole description, or
/// open / copy the link under the pointer. Links are tracked as character ranges of the inline text.
/// </summary>
public class RichTextBlock : SelectableTextBlock
{
    private readonly List<(int Start, int End, string Url)> _links = new();
    private int _length;
    private string? _linkUnderMenu;
    private Point _pressedAt;

    public RichTextBlock()
    {
        TextWrapping = TextWrapping.Wrap;
        TextTrimming = TextTrimming.None;
        Inlines = new InlineCollection();
        ContextFlyout = BuildMenu();
    }

    protected override Type StyleKeyOverride => typeof(SelectableTextBlock);

    /// <summary>Text length so far; callers use it to know whether the block has content.</summary>
    public int Length => _length;

    /// <summary>Opens a link; the default browser unless something else is wired up.</summary>
    public static Action<string> OpenLink { get; set; } = Platform.OpenUrl;

    /// <summary>Everything this block belongs to (the whole description), for "Copy all".</summary>
    public Func<string>? AllText { get; set; }

    /// <summary>
    /// The description-wide selection this block is part of. With one, dragging selects across blocks (the scope
    /// handles the pointer); without, the block selects on its own.
    /// </summary>
    internal TextSelectionScope? Scope { get; set; }

    /// <summary>The caret position nearest to a point in this block.</summary>
    internal int IndexAt(Point point)
    {
        var hit = TextLayout.HitTestPoint(point - new Point(Padding.Left, Padding.Top));
        return Math.Clamp(hit.CharacterHit.FirstCharacterIndex + hit.CharacterHit.TrailingLength, 0, _length);
    }

    public void AddRun(Run run)
    {
        Inlines!.Add(run);
        _length += run.Text?.Length ?? 0;
    }

    public void AddLink(Run run, string url)
    {
        var start = _length;
        AddRun(run);
        _links.Add((start, _length, url));
    }

    public string? LinkAt(Point point)
    {
        if (_links.Count == 0) return null;
        // The link's own drawn rectangles (one per line it spans). The layout's "is it inside" answer is false on
        // every wrapped line after the first, which made only first-line links clickable.
        var local = point - new Point(Padding.Left, Padding.Top);
        foreach (var (start, end, url) in _links)
            foreach (var rect in TextLayout.HitTestTextRange(start, end - start))
                if (rect.Inflate(new Thickness(0, 1)).Contains(local)) return url;
        return null;
    }

    /// <summary>What the pointer shows over a point: a hand on a link, the text cursor on text, else the arrow.</summary>
    internal Cursor CursorAt(Point point) =>
        LinkAt(point) is not null ? TextCursors.Link : TextCursors.IsOverText(this, point) ? TextCursors.Text : TextCursors.Arrow;

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (Scope is null) base.OnPointerMoved(e);
        // (Mid-drag with a scope, the scope picks the cursor.)
        if (Scope is not { IsDragging: true }) TextCursors.Set(this, CursorAt(e.GetPosition(this)));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        _pressedAt = e.GetPosition(this);
        if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed) _linkUnderMenu = LinkAt(_pressedAt);
        if (Scope is null) base.OnPointerPressed(e);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (Scope is not null) return; // the scope selects and opens links
        base.OnPointerReleased(e);
        if (e.InitialPressMouseButton != MouseButton.Left) return;
        // A click opens the link; a drag that started on one selects text instead.
        var moved = e.GetPosition(this) - _pressedAt;
        if (Math.Abs(moved.X) > 4 || Math.Abs(moved.Y) > 4) return;
        if (LinkAt(e.GetPosition(this)) is { } url)
        {
            ClearSelection();
            OpenLink(url);
            e.Handled = true;
        }
    }

    private MenuFlyout BuildMenu()
    {
        var copy = new MenuItem { Header = "Copy", InputGesture = Modal.UI.Controls.CommandKey.Copy };
        copy.Click += (_, _) =>
        {
            if (Scope is { } scope) scope.Copy();
            else Copy();
        };
        var selectAll = new MenuItem { Header = "Select all", InputGesture = Modal.UI.Controls.CommandKey.SelectAll };
        selectAll.Click += (_, _) =>
        {
            if (Scope is { } scope) scope.SelectAll();
            else SelectAll();
        };
        var openLink = new MenuItem { Header = "Open link" };
        openLink.Click += (_, _) => { if (_linkUnderMenu is { } url) OpenLink(url); };
        var copyLink = new MenuItem { Header = "Copy link" };
        copyLink.Click += async (_, _) => { if (_linkUnderMenu is { } url) await Platform.CopyAsync(url); };
        var linkSeparator = new Separator();
        var copyAll = new MenuItem { Header = "Copy all text" };
        copyAll.Click += async (_, _) => await Platform.CopyAsync(Scope?.AllText ?? AllText?.Invoke() ?? Inlines?.Text ?? "");

        var menu = new MenuFlyout { Items = { copy, selectAll, linkSeparator, openLink, copyLink, new Separator(), copyAll } };
        menu.Opening += (_, _) =>
        {
            copy.IsEnabled = Scope?.HasSelection ?? SelectionStart != SelectionEnd;
            var onLink = _linkUnderMenu is not null;
            openLink.IsVisible = copyLink.IsVisible = linkSeparator.IsVisible = onLink;
        };
        menu.Closed += (_, _) => _linkUnderMenu = null;
        return menu;
    }
}
