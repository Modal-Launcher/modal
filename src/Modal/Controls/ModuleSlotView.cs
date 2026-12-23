using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Modal.Core.Mods;
using Modal.Core.Modules;
using Modal.Services;
using Modal.UI.Controls;
using Modal.UI.Icons;
using Modal.ViewModels;
using Modal.ViewModels.Pages;

namespace Modal.Controls;

/// <summary>
/// A place in one of Modal's own screens where modules can add a part ("screens", with the place listed in their
/// module.json). Each module's part sits in a frame of Modal's with the module's name on it and "Hide here", so it's
/// never taken for Modal's own and can always be put away; it's kept small (a few hundred parts at most, and it scrolls
/// past a certain height). With nothing to show, the place takes no room at all.
/// </summary>
public sealed class ModuleSlotView : ContentControl
{
    public static readonly StyledProperty<string> SlotProperty = AvaloniaProperty.Register<ModuleSlotView, string>(nameof(Slot), "");

    /// <summary>What the screen shows (an instance, a server, a project), told to the module; null for none.</summary>
    public static readonly StyledProperty<object?> ContextProperty = AvaloniaProperty.Register<ModuleSlotView, object?>(nameof(Context));

    private const double MaxPartHeight = 420;

    // All of them together: on a page that scrolls, about a screen; above a list with a fixed place, the smaller part of
    // what's there, so the list always keeps most of it however much modules add
    private const double MostHeight = 640;
    private const double ShareOfPage = 0.4;

    private readonly List<ModuleViewModel> _modules = new();
    private ModuleHost? _host;
    private string _context = "";
    private bool _rebuildQueued;

    public ModuleSlotView()
    {
        IsVisible = false;
    }

    public string Slot
    {
        get => GetValue(SlotProperty);
        set => SetValue(SlotProperty, value);
    }

    public object? Context
    {
        get => GetValue(ContextProperty);
        set => SetValue(ContextProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _host = AppServices.Current?.Modules;
        if (_host is null) return;
        _host.SurfacesUpdated += Sync;
        Sync();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_host is not null) _host.SurfacesUpdated -= Sync;
        foreach (var module in _modules) module.SlotDrawn -= OnDrawn;
        _modules.Clear();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if ((change.Property == SlotProperty || change.Property == ContextProperty) && _host is not null && VisualRoot is not null) Sync();
    }

    /// <summary>The modules with a part here now: each asked to draw it for what the screen shows.</summary>
    private void Sync()
    {
        if (_host is null || Slot.Length == 0) return;
        var about = Context as InstanceViewModel;
        var wanted = _host.ModulesIn(Slot).Where(m => about is null || m.Sees(about.Id)).ToList(); // (instances the player keeps it out of)
        foreach (var gone in _modules.Except(wanted).ToList())
        {
            gone.SlotDrawn -= OnDrawn;
            _modules.Remove(gone);
        }
        foreach (var added in wanted.Except(_modules).ToList())
        {
            added.SlotDrawn += OnDrawn;
            _modules.Add(added);
        }
        var (context, info) = Describe(Context);
        _context = context;
        foreach (var module in _modules) module.RenderSlot(Slot, context, info);
        Rebuild();
    }

    private void OnDrawn(string slot, string context)
    {
        if (slot != Slot || context != _context || _rebuildQueued) return;
        _rebuildQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _rebuildQueued = false;
            Rebuild();
        });
    }

    private void Rebuild()
    {
        var parts = _modules.Select(m => (Module: m, Node: m.SlotNode(Slot, _context))).Where(p => p.Node is not null).ToList();
        IsVisible = parts.Count > 0;
        if (parts.Count == 0)
        {
            Content = null;
            return;
        }
        var stack = new StackPanel { Spacing = 16 };
        foreach (var (module, node) in parts) stack.Children.Add(Frame(module, node!));
        Content = new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Content = stack };
    }

    protected override Size MeasureOverride(Size availableSize) => base.MeasureOverride(availableSize.WithHeight(
        double.IsInfinity(availableSize.Height) ? MostHeight : Math.Min(MostHeight, availableSize.Height * ShareOfPage)));

    /// <summary>Modal's frame around a module's part: its name, its check mark if it's verified (built in or signed), and "Hide here".</summary>
    private Control Frame(ModuleViewModel module, ModuleNode node)
    {
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,*,Auto"), ColumnSpacing = 8 };
        header.Children.Add(new SquircleBorder
        {
            Width = 20, Height = 20, CornerRadius = new CornerRadius(6), Background = module.Tint, VerticalAlignment = VerticalAlignment.Center,
            Child = new LucideIcon { Kind = module.Icon, Size = 12, Foreground = Avalonia.Media.Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        });
        var from = new TextBlock { Text = $"From {module.Name}", Classes = { "muted", "caption" }, VerticalAlignment = VerticalAlignment.Center, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
        Grid.SetColumn(from, 1);
        header.Children.Add(from);
        if (module.IsVerified)
        {
            var badge = new Views.Components.VerifiedBadge { VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(badge, 2);
            header.Children.Add(badge);
        }
        var hide = new Button
        {
            Classes = { "ghost" }, Padding = new Thickness(8, 4), MinHeight = 28,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children = { new LucideIcon { Kind = LucideIconKind.EyeOff, Size = 14 }, new TextBlock { Text = "Hide here", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center } },
            },
        };
        ToolTip.SetTip(hide, "Show it again in Settings › Modules");
        var slot = Slot;
        hide.Click += (_, _) => _host?.HideSlot(module, slot);
        Grid.SetColumn(hide, 4);
        header.Children.Add(hide);

        var body = new ScrollViewer
        {
            MaxHeight = MaxPartHeight,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = new ModuleUiView { Node = node, Module = module, Surface = $"slot:{slot}|{_context}" },
        };
        return new SquircleBorder
        {
            Classes = { "card", "module-slot" },
            Padding = new Thickness(16),
            Child = new StackPanel { Spacing = 8, Children = { header, body } },
        };
    }

    /// <summary>What a screen shows, as the module hears it: its id and a few plain facts (null: nothing in particular).</summary>
    internal static (string Id, string Json) Describe(object? context) => context switch
    {
        InstanceViewModel i => (i.Id, JsonSerializer.Serialize(new { id = i.Id, name = i.Name, version = i.GameVersion, loader = i.LoaderName, running = i.IsRunning })),
        ServerViewModel s => (s.Model.Id, JsonSerializer.Serialize(new { id = s.Model.Id, name = s.Name, version = s.VersionText, running = s.IsRunning })),
        ProjectDetailViewModel p => ($"{p.Hit.Source.ToString().ToLowerInvariant()}:{p.Hit.ProjectId}", JsonSerializer.Serialize(new
        {
            id = p.Hit.ProjectId, slug = p.Hit.Slug, title = p.Hit.Title, source = p.Hit.Source.ToString().ToLowerInvariant(), type = p.Hit.Type.ToString(),
        })),
        InstalledModViewModel m => ($"{m.Instance.Id}/Mod/{m.FileName}", JsonSerializer.Serialize(new
        {
            instance = m.Instance.Id, type = "Mod", file = m.FileName, title = m.FullName, version = m.Version, enabled = m.IsEnabled,
            project = m.Record?.ProjectId, source = m.Record?.Source.ToString().ToLowerInvariant(),
        })),
        ContentItemViewModel { Type: ContentType.World } w => World(w.Instance.Id, System.IO.Path.GetFileName(w.Content.Path), w.FullName, w.Content.Modified),
        ContentItemViewModel c => ($"{c.Instance.Id}/{c.Type}/{System.IO.Path.GetFileName(c.Content.Path)}", JsonSerializer.Serialize(new
        {
            instance = c.Instance.Id, type = c.Type.ToString(), file = System.IO.Path.GetFileName(c.Content.Path), title = c.FullName, version = c.Record?.VersionName, enabled = true,
            project = c.Record?.ProjectId, source = c.Record?.Source.ToString().ToLowerInvariant(),
        })),
        WorldCardViewModel w => World(w.Instance.Id, w.World.Folder, w.World.Name, w.World.LastPlayed),
        ModResultViewModel r => ($"{r.Hit.Source.ToString().ToLowerInvariant()}:{r.Hit.ProjectId}", JsonSerializer.Serialize(new
        {
            id = r.Hit.ProjectId, slug = r.Hit.Slug, title = r.Hit.Title, source = r.Hit.Source.ToString().ToLowerInvariant(), type = r.Hit.Type.ToString(),
        })),
        _ => ("", "{}"),
    };

    private static (string, string) World(string instance, string folder, string name, DateTimeOffset played) =>
        ($"{instance}/World/{folder}", JsonSerializer.Serialize(new { instance, folder, name, lastPlayed = played.ToString("o") }));

    /// <summary>The instance something is in, by its id: a module may be kept out of it (null: it isn't about one).</summary>
    internal static string? InstanceOf(object? context) => context switch
    {
        InstanceViewModel i => i.Id,
        ContentRowViewModel c => c.Instance.Id,
        WorldCardViewModel w => w.Instance.Id,
        _ => null,
    };

    /// <summary>An instance's content list has its worlds in it too, and a world's row is a place of its own.</summary>
    internal static string SlotFor(string slot, object? context) => slot == "mod.row" && context is ContentItemViewModel { Type: ContentType.World } ? "world.row" : slot;
}
