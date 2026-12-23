using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Modal.Core.Modules;
using Modal.Services;
using Modal.UI.Controls;
using Modal.UI.Icons;
using Modal.ViewModels;

namespace Modal.Controls;

/// <summary>
/// What modules add inside something Modal already shows: a button or two beside the page's own ("instance.buttons"), or
/// a label after a name in a list ("mod.row"). Modal draws them, in the module's colour and with its name in the tip,
/// and right-clicking one hides it there. They only ever take room that's left over: two buttons at most, one on a narrow page (more
/// go in one menu), three labels, and a label that doesn't fit is only its icon. With nothing to show, it takes no room and does nothing.
/// </summary>
public sealed class ModulePieces : Decorator
{
    public static readonly StyledProperty<string> SlotProperty = AvaloniaProperty.Register<ModulePieces, string>(nameof(Slot), "");

    /// <summary>Buttons: what the page shows (an instance, a server, a project). A row's labels are about its own data.</summary>
    public static readonly StyledProperty<object?> AboutProperty = AvaloniaProperty.Register<ModulePieces, object?>(nameof(About));

    /// <summary>As tall as the page's own buttons are (44 rather than 40).</summary>
    public static readonly StyledProperty<bool> LargeProperty = AvaloniaProperty.Register<ModulePieces, bool>(nameof(Large));

    /// <summary>Over the instance's banner, where Modal's own buttons are dark glass.</summary>
    public static readonly StyledProperty<bool> OnBannerProperty = AvaloniaProperty.Register<ModulePieces, bool>(nameof(OnBanner));

    public const int MostButtons = 2;
    /// <summary>A page (or side panel) narrower than this has room for one button: Modal's own and the name come first.</summary>
    public const double NarrowBelow = 800;
    public const int MostLabels = 3;
    public const int MostPerModule = 2;
    public const int MostText = 24;

    private readonly List<ModuleViewModel> _modules = new();
    private ModuleHost? _host;
    private INotifyPropertyChanged? _followed;
    private Control? _page;
    private bool _narrow;
    private string _slot = "", _context = "", _json = "";
    private bool _rebuildQueued, _syncQueued;

    public ModulePieces() => IsVisible = false;

    public string Slot { get => GetValue(SlotProperty); set => SetValue(SlotProperty, value); }
    public object? About { get => GetValue(AboutProperty); set => SetValue(AboutProperty, value); }
    public bool Large { get => GetValue(LargeProperty); set => SetValue(LargeProperty, value); }
    public bool OnBanner { get => GetValue(OnBannerProperty); set => SetValue(OnBannerProperty, value); }

    private bool IsRow => ModuleManifest.IsRow(Slot);
    private object? What => IsRow ? DataContext : About;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _host = AppServices.Current?.Modules;
        if (_host is null) return;
        _host.SurfacesUpdated += SyncAll;
        if (!IsRow && this.FindAncestorOfType<UserControl>() is { } page)
        {
            _page = page;
            _page.SizeChanged += OnPageResized;
            _narrow = page.Bounds.Width is > 0 and < NarrowBelow;
        }
        Sync(again: true);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_host is not null) _host.SurfacesUpdated -= SyncAll;
        _host = null;
        if (_page is not null) _page.SizeChanged -= OnPageResized;
        _page = null;
        LetGo();
    }

    private void OnPageResized(object? sender, SizeChangedEventArgs e)
    {
        var narrow = e.NewSize.Width < NarrowBelow;
        if (narrow == _narrow) return;
        _narrow = narrow;
        if (_modules.Count > 0) Dispatcher.UIThread.Post(Rebuild); // (not while the page is being laid out)
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (IsRow) Sync();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SlotProperty || change.Property == AboutProperty) Sync();
        else if ((change.Property == LargeProperty || change.Property == OnBannerProperty) && _modules.Count > 0) Rebuild();
    }

    private void SyncAll() => Sync(again: true);

    /// <summary>The modules with something here now, each asked for it when what's shown has changed.</summary>
    /// <param name="again">Ask even when it hasn't (a module started, stopped or was allowed more).</param>
    private void Sync(bool again = false)
    {
        if (_host is null || Slot.Length == 0) return;
        var what = What;
        var slot = ModuleSlotView.SlotFor(Slot, what);
        var instance = ModuleSlotView.InstanceOf(what);
        var wanted = IsRow && what is null ? new List<ModuleViewModel>()
            : _host.ModulesIn(slot).Where(m => instance is null || m.Sees(instance)).ToList(); // (instances the player keeps it out of)
        if (wanted.Count == 0)
        {
            LetGo();
            return;
        }
        var (context, json) = ModuleSlotView.Describe(what);
        var moved = slot != _slot || context != _context;
        if (moved) LetGo();
        foreach (var gone in _modules.Except(wanted).ToList()) Leave(gone);
        var added = wanted.Except(_modules).ToList();
        foreach (var module in added)
        {
            module.SlotDrawn += OnDrawn;
            _modules.Add(module);
        }
        var changed = moved || again || json != _json;
        (_slot, _context, _json) = (slot, context, json);
        Follow(what as INotifyPropertyChanged);
        foreach (var module in changed ? _modules : added) module.RenderSlot(slot, context, json);
        Rebuild();
    }

    private void Leave(ModuleViewModel module)
    {
        module.SlotDrawn -= OnDrawn;
        if (IsRow) module.ForgetRow(_slot, _context);
        _modules.Remove(module);
    }

    private void LetGo()
    {
        Follow(null);
        foreach (var module in _modules.ToList()) Leave(module);
        _slot = _context = _json = "";
        Child = null;
        IsVisible = false;
    }

    /// <summary>What it's about can change while it shows (a game starts, a mod is turned off): asked for again then.</summary>
    private void Follow(INotifyPropertyChanged? what)
    {
        if (ReferenceEquals(what, _followed)) return;
        if (_followed is not null) _followed.PropertyChanged -= OnChanged;
        _followed = what;
        if (what is not null) what.PropertyChanged += OnChanged;
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_syncQueued) return;
        _syncQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _syncQueued = false;
            if (_modules.Count > 0) Sync();
        }, DispatcherPriority.Background);
    }

    private void OnDrawn(string slot, string context)
    {
        if (slot != _slot || context != _context || _rebuildQueued) return;
        _rebuildQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _rebuildQueued = false;
            Rebuild();
        });
    }

    private sealed record Piece(ModuleViewModel Module, ModuleNode Node)
    {
        public string Text => ModuleNode.Clip(Node.Text, MostText);
        public LucideIconKind Icon => Node.Icon is { } icon ? ModuleViewModel.IconFor(icon) : Module.Icon;
    }

    private void Rebuild()
    {
        var kind = IsRow ? "badge" : "button";
        var pieces = _modules.SelectMany(m => Flat(m.SlotNode(_slot, _context), 0)
            .Where(n => n.Type == kind && n.Text.Length > 0 && (IsRow || n.OnPress is not null)).Take(MostPerModule).Select(n => new Piece(m, n))).ToList();
        IsVisible = pieces.Count > 0;
        Child = pieces.Count == 0 ? null : IsRow ? Labels(pieces) : Buttons(pieces);
    }

    private static IEnumerable<ModuleNode> Flat(ModuleNode? node, int depth) =>
        node is null ? Array.Empty<ModuleNode>()
        : node.Type is "row" or "column" or "list" && depth < 2 ? node.Children.SelectMany(c => Flat(c, depth + 1))
        : new[] { node };

    private void Press(Piece piece)
    {
        if (piece.Node.OnPress is { } fn) piece.Module.Press($"slot:{_slot}|{_context}", fn, _json, clicked: true);
    }

    // ------------------------------------------------------------ buttons

    private Control Buttons(List<Piece> pieces)
    {
        if (pieces.Count > (_narrow ? 1 : MostButtons)) return Many(pieces);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var piece in pieces)
        {
            var button = Button(new LucideIcon { Kind = piece.Icon, Foreground = piece.Module.Tint }, piece.Text);
            ToolTip.SetTip(button, Tip(piece.Text, piece.Node.Tip, piece.Module));
            button.Click += (_, _) => Press(piece);
            HidesOnRightClick(button, piece.Module);
            row.Children.Add(button);
        }
        return row;
    }

    private Button Button(LucideIcon icon, string name)
    {
        var button = new Button { Classes = { "icon", "module-piece" }, Content = icon, VerticalAlignment = VerticalAlignment.Center };
        if (Large) button.Classes.Add("large");
        if (OnBanner) button.Classes.Add("on-banner");
        AutomationProperties.SetName(button, name);
        return button;
    }

    /// <summary>More than there's room for: one button, with a menu of them under each module's name.</summary>
    private Control Many(List<Piece> pieces)
    {
        var button = Button(new LucideIcon { Kind = LucideIconKind.Puzzle }, "From your modules");
        ToolTip.SetTip(button, "From your modules");
        var rows = new StackPanel { Width = 240, Spacing = 4 };
        MenuRows.SetClosesOnClick(rows, true);
        foreach (var group in pieces.GroupBy(p => p.Module))
        {
            if (rows.Children.Count > 0) rows.Children.Add(new Border { Classes = { "divider" }, Margin = new Thickness(8, 4) });
            rows.Children.Add(Caption(group.Key.Name));
            foreach (var piece in group)
            {
                var row = MenuRow(piece.Icon, piece.Text, piece.Module.Tint);
                if (piece.Node.Tip is { } tip) ToolTip.SetTip(row, tip);
                row.Click += (_, _) => Press(piece);
                HidesOnRightClick(row, piece.Module);
                rows.Children.Add(row);
            }
        }
        button.Flyout = Menu(new ScrollViewer { MaxHeight = 400, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = rows }, PlacementMode.BottomEdgeAlignedRight);
        return button;
    }

    // ------------------------------------------------------------ labels

    private Control Labels(List<Piece> pieces)
    {
        var row = new LabelsPanel();
        var more = pieces.Count > MostLabels ? pieces.Skip(MostLabels - 1).ToList() : new List<Piece>();
        foreach (var piece in pieces.Take(pieces.Count - more.Count))
        {
            var icon = new LucideIcon { Kind = piece.Icon, Size = 12, Foreground = piece.Module.Tint, VerticalAlignment = VerticalAlignment.Center };
            var text = new TextBlock { Text = piece.Text, FontSize = 11.5, FontWeight = FontWeight.Medium, VerticalAlignment = VerticalAlignment.Center };
            text.Bind(TextBlock.ForegroundProperty, text.GetResourceObservable(piece.Node.Color switch
            {
                "accent" => "ModalAccentTextBrush", "success" => "ModalSuccessBrush", "warning" => "ModalWarningBrush", "danger" => "ModalDangerBrush",
                _ => "ModalTextSecondaryBrush",
            }));
            var label = new SquircleBorder
            {
                Classes = { "badge" }, Padding = new Thickness(8, 0), Height = 20,
                Child = new IconThenText { Children = { icon, text } },
            };
            Control shown = label;
            if (piece.Node.OnPress is not null)
            {
                var button = new Button { Theme = Application.Current?.FindResource("ModalCardButton") as ControlTheme, Classes = { "module-label" }, Content = label };
                AutomationProperties.SetName(button, piece.Text);
                button.Click += (_, e) =>
                {
                    e.Handled = true; // the row under it stays closed
                    Press(piece);
                };
                shown = button;
            }
            ToolTip.SetTip(shown, Tip(piece.Text, piece.Node.Tip, piece.Module));
            HidesOnRightClick(shown, piece.Module);
            row.Shrinks.Add(shown);
            row.Children.Add(shown);
        }
        if (more.Count > 0)
        {
            var rest = new SquircleBorder { Classes = { "badge" }, Padding = new Thickness(8, 0), Height = 20, Child = new TextBlock { Text = $"+{more.Count}", VerticalAlignment = VerticalAlignment.Center } };
            ToolTip.SetTip(rest, string.Join("\n", more.Select(p => $"{p.Text} · {p.Module.Name}")));
            row.Children.Add(rest);
        }
        return row;
    }

    // ------------------------------------------------------------ whose it is, and hiding it

    private static Control Tip(string title, string? more, ModuleViewModel module)
    {
        var tip = new StackPanel { Spacing = 4, MaxWidth = 280, Children = { new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap } } };
        if (more is { Length: > 0 }) tip.Children.Add(new TextBlock { Text = more, TextWrapping = TextWrapping.Wrap });
        tip.Children.Add(new TextBlock { Text = $"From {module.Name}. Right-click to hide it.", Classes = { "muted", "caption" }, TextWrapping = TextWrapping.Wrap });
        return tip;
    }

    private static TextBlock Caption(string text) =>
        new() { Text = text, Classes = { "muted", "caption" }, Margin = new Thickness(8, 4), TextTrimming = TextTrimming.CharacterEllipsis };

    private static Button MenuRow(LucideIconKind kind, string title, IBrush? tint = null)
    {
        var icon = new LucideIcon { Kind = kind, Size = 16 };
        if (tint is not null) icon.Foreground = tint;
        else icon.Bind(LucideIcon.ForegroundProperty, icon.GetResourceObservable("ModalTextBrush"));
        var text = new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 170 };
        text.Bind(TextBlock.ForegroundProperty, text.GetResourceObservable("ModalTextBrush"));
        return new Button { Classes = { "menu-row" }, Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { icon, text } } };
    }

    private static Flyout Menu(Control content, PlacementMode placement)
    {
        var menu = new Flyout { Placement = placement, VerticalOffset = placement == PlacementMode.Pointer ? 0 : 6, Content = content };
        menu.FlyoutPresenterClasses.Add("menu");
        return menu;
    }

    /// <summary>Right-click (or the menu key): "Hide here". Made only when it's asked for; a list has many of these.</summary>
    private void HidesOnRightClick(Control control, ModuleViewModel module) => control.ContextRequested += (_, e) =>
    {
        if (_host is not { } host) return;
        e.Handled = true; // not the row's own menu
        var slot = _slot;
        var hide = MenuRow(LucideIconKind.EyeOff, "Hide here");
        ToolTip.SetTip(hide, "Show it again in Settings › Modules");
        hide.Click += (_, _) => host.HideSlot(module, slot);
        var rows = new StackPanel { Width = 220, Spacing = 4, Children = { Caption($"From {module.Name}"), hide } };
        MenuRows.SetClosesOnClick(rows, true);
        Menu(rows, PlacementMode.Pointer).ShowAt(control, showAtPointer: true);
    };
}

/// <summary>An icon and a few words, or the icon alone where there's no room for all the words.</summary>
internal sealed class IconThenText : Panel
{
    private const double Gap = 4;
    private bool _short;

    protected override Size MeasureOverride(Size available)
    {
        var (icon, text) = (Children[0], Children[1]);
        icon.Measure(Size.Infinity);
        text.Measure(Size.Infinity);
        var whole = icon.DesiredSize.Width + Gap + text.DesiredSize.Width;
        _short = whole > available.Width + 0.5;
        return new Size(_short ? icon.DesiredSize.Width : whole, Math.Max(icon.DesiredSize.Height, _short ? 0 : text.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size final)
    {
        var (icon, text) = (Children[0], Children[1]);
        icon.Arrange(new Rect(0, 0, icon.DesiredSize.Width, final.Height));
        text.Opacity = _short ? 0 : 1;
        text.Arrange(new Rect(icon.DesiredSize.Width + Gap, 0, text.DesiredSize.Width, final.Height));
        return final;
    }
}

/// <summary>Labels in one line. Without room for all of them the last ones shrink to their icons first, and only then are left out.</summary>
internal sealed class LabelsPanel : Panel
{
    private const double Gap = 8, IconOnly = 28; // (the icon, and the label's padding)

    public LabelsPanel() => ClipToBounds = true;

    /// <summary>The ones that still say something as an icon.</summary>
    public HashSet<Control> Shrinks { get; } = new();
    private int _shown;

    protected override Size MeasureOverride(Size available)
    {
        foreach (var child in Children) child.Measure(Size.Infinity);
        double Width(int count) => Children.Take(count).Sum(c => c.DesiredSize.Width) + Gap * Math.Max(0, count - 1);
        for (var n = Children.Count - 1; n >= 0 && Width(Children.Count) > available.Width; n--)
            if (Shrinks.Contains(Children[n])) Children[n].Measure(new Size(IconOnly, double.PositiveInfinity));
        _shown = Children.Count;
        while (_shown > 0 && Width(_shown) > available.Width) _shown--;
        return new Size(Width(_shown), Children.Take(_shown).Select(c => c.DesiredSize.Height).DefaultIfEmpty().Max());
    }

    protected override Size ArrangeOverride(Size final)
    {
        var x = 0.0;
        for (var n = 0; n < Children.Count; n++)
        {
            if (n >= _shown) { Children[n].Arrange(new Rect(0, 0, 0, 0)); continue; }
            Children[n].Arrange(new Rect(x, 0, Children[n].DesiredSize.Width, final.Height));
            x += Children[n].DesiredSize.Width + Gap;
        }
        return final;
    }
}

/// <summary>
/// A name with modules' labels after it. The name comes first: it keeps at least three fifths of the width (all of it,
/// with no labels), the labels share what's left, and the line is exactly as tall as the name alone, so no row in a list
/// ever grows because of a module.
/// </summary>
public sealed class NameRow : Panel
{
    private const double Gap = 8, NamesShare = 0.6;

    private IEnumerable<Control> Labels => Children.Skip(1).Where(c => c.IsVisible);

    protected override Size MeasureOverride(Size available)
    {
        if (Children.Count == 0) return default;
        var name = Children[0];
        name.Measure(new Size(double.PositiveInfinity, available.Height));
        var left = Math.Max(0, available.Width - Math.Min(name.DesiredSize.Width, available.Width * NamesShare));
        var taken = 0.0;
        foreach (var label in Labels)
        {
            label.Measure(new Size(Math.Max(0, left - taken - Gap), double.PositiveInfinity));
            if (label.DesiredSize.Width > 0) taken += label.DesiredSize.Width + Gap;
        }
        name.Measure(new Size(Math.Max(0, available.Width - taken), available.Height));
        return new Size(Math.Min(available.Width, name.DesiredSize.Width + taken), name.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        if (Children.Count == 0) return final;
        var name = Children[0];
        var labels = Labels.Where(l => l.DesiredSize.Width > 0).ToList();
        var width = labels.Count == 0 ? final.Width : Math.Min(name.DesiredSize.Width, Math.Max(0, final.Width - labels.Sum(l => l.DesiredSize.Width + Gap)));
        name.Arrange(new Rect(0, 0, width, final.Height));
        var x = width + Gap;
        foreach (var label in labels)
        {
            label.Arrange(new Rect(x, (final.Height - label.DesiredSize.Height) / 2, label.DesiredSize.Width, label.DesiredSize.Height));
            x += label.DesiredSize.Width + Gap;
        }
        return final;
    }
}
