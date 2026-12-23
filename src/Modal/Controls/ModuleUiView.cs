using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Modal.Core.Modules;
using Modal.Services;
using Modal.UI.Controls;
using Modal.UI.Icons;
using Modal.ViewModels;

namespace Modal.Controls;

/// <summary>
/// What a module drew (<see cref="ModuleNode"/>), laid out with Modal's own parts: its text styles, buttons, cards and
/// badges. A press goes back to the module by the function's number, on the surface it was drawn for.
/// </summary>
public sealed partial class ModuleUiView : ContentControl
{
    public static readonly StyledProperty<ModuleNode?> NodeProperty = AvaloniaProperty.Register<ModuleUiView, ModuleNode?>(nameof(Node));
    public static readonly StyledProperty<ModuleViewModel?> ModuleProperty = AvaloniaProperty.Register<ModuleUiView, ModuleViewModel?>(nameof(Module));
    public static readonly StyledProperty<string> SurfaceProperty = AvaloniaProperty.Register<ModuleUiView, string>(nameof(Surface), "page");

    public ModuleNode? Node
    {
        get => GetValue(NodeProperty);
        set => SetValue(NodeProperty, value);
    }

    public ModuleViewModel? Module
    {
        get => GetValue(ModuleProperty);
        set => SetValue(ModuleProperty, value);
    }

    public string Surface
    {
        get => GetValue(SurfaceProperty);
        set => SetValue(SurfaceProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == NodeProperty || change.Property == ModuleProperty) Content = Node is { } node ? Build(node) : null;
    }

    private Control Build(ModuleNode node) => node.Type switch
    {
        "text" => Text(node),
        "button" => Button(node),
        "row" => new WrapPanel { ItemSpacing = 8, LineSpacing = 8 }.Also(p => p.Children.AddRange(Many(node.Children))),
        "list" => Stack(node.Children, 8),
        "card" => Card(node),
        "image" => Image(Module, node.Url, node.Width ?? 160, node.Height ?? 90, 12),
        "badge" => new SquircleBorder { Classes = { "badge" }, HorizontalAlignment = HorizontalAlignment.Left, Child = new TextBlock { Text = node.Text } },
        "divider" => new Border { Classes = { "divider" } },
        "progress" => Progress(node),
        "section" => Section(node),
        "grid" => TileGrid(node),
        "hero" => Hero(node),
        "stat" => Stat(node),
        "ring" => Ring(node),
        "chart" => Chart(node),
        "tabs" => Tabs(node),
        "rows" => Rows(node),
        "item" => Item(node),
        "notice" => Notice(node),
        "empty" => Empty(node),
        "switch" => Switch(node),
        "select" => Select(node),
        "input" => Input(node),
        "number" => Number(node),
        "slider" => SliderPart(node),
        "color" => ColorPart(node),
        "table" => Table(node),
        "lines" => Lines(node),
        "sortable" => Sortable(node),
        "markdown" => Markdown(node),
        "code" => CodeBlock(node.Text),
        "details" => Details(node),
        "spinner" => Spinner(node),
        "drop" => DropPart(node),
        _ => Stack(node.Children, 16),
    };

    private IEnumerable<Control> Many(IEnumerable<ModuleNode> nodes) => nodes.Select(Build);

    private StackPanel Stack(IEnumerable<ModuleNode> nodes, double spacing)
    {
        var stack = new StackPanel { Spacing = spacing };
        stack.Children.AddRange(Many(nodes));
        return stack;
    }

    private static TextBlock Text(ModuleNode node)
    {
        var text = new TextBlock { Text = node.Text, TextWrapping = TextWrapping.Wrap };
        switch (node.Style)
        {
            case "title": text.Classes.Add("h1"); break;
            case "heading": text.Classes.Add("h3"); break;
            case "caption": text.Classes.AddRange(new[] { "secondary", "caption" }); break;
            case "muted": text.Classes.AddRange(new[] { "muted", "caption" }); break;
            default: text.Classes.Add("secondary"); break;
        }
        return text;
    }

    private Control Button(ModuleNode node)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (node.Icon is { } icon) content.Children.Add(new LucideIcon { Kind = ModuleViewModel.IconFor(icon), Size = 16 });
        content.Children.Add(new TextBlock { Text = node.Text, VerticalAlignment = VerticalAlignment.Center });
        var button = new Button { Content = content, HorizontalAlignment = HorizontalAlignment.Left, IsEnabled = node.OnPress is not null };
        if (node.Style == "primary") button.Classes.Add("accent");
        else if (node.Style == "ghost") button.Classes.Add("ghost");
        else if (node.Style == "danger") button.Classes.Add("danger");
        button.Click += (_, _) => Clicked(node.OnPress);
        return button;
    }

    private Control Card(ModuleNode node)
    {
        var text = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        if (node.Title is { Length: > 0 } title) text.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (node.Text.Length > 0) text.Children.Add(new TextBlock { Text = node.Text, Classes = { "secondary", "caption" }, TextWrapping = TextWrapping.Wrap });
        if (node.Badges.Count > 0)
        {
            var badges = new WrapPanel { ItemSpacing = 8, LineSpacing = 8, Margin = new Thickness(0, 4, 0, 0) };
            badges.Children.AddRange(node.Badges.Select(b => new SquircleBorder { Classes = { "badge" }, Child = new TextBlock { Text = b } }));
            text.Children.Add(badges);
        }
        if (node.Children.Count > 0) text.Children.Add(Stack(node.Children, 8).Also(s => s.Margin = new Thickness(0, 8, 0, 0)));

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 16 };
        if (node.Url is { } url) row.Children.Add(Image(Module, url, 48, 48, 12).Also(i => i.VerticalAlignment = VerticalAlignment.Top));
        else if (node.Icon is { } icon) row.Children.Add(Tile(icon));
        Grid.SetColumn(text, 1);
        row.Children.Add(text);

        var card = new SquircleBorder { Classes = { "card" }, Padding = new Thickness(16), Child = row };
        if (node.OnPress is not { } fn) return card;
        var button = new Button { Theme = Application.Current?.FindResource("ModalCardButton") as Avalonia.Styling.ControlTheme, Content = card,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        card.Classes.Add("lift");
        button.Click += (_, _) => Clicked(fn);
        return button;
    }

    private static Control Tile(string icon)
    {
        var tile = new SquircleBorder { Width = 40, Height = 40, CornerRadius = new CornerRadius(12), VerticalAlignment = VerticalAlignment.Top };
        tile.Bind(SquircleBorder.BackgroundProperty, tile.GetResourceObservable("ModalAccentSoftBrush"));
        tile.Child = new LucideIcon { Kind = ModuleViewModel.IconFor(icon), Classes = { "accent" }, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        return tile;
    }

    /// <summary>A label, a value at the right if it has one, and a bar in the part's colour.</summary>
    private Control Progress(ModuleNode node)
    {
        var stack = new StackPanel { Spacing = 8 };
        if (node.Text.Length > 0 || node.Aside is not null)
        {
            var labels = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 16 };
            labels.Children.Add(new TextBlock { Text = node.Text, Classes = { "secondary", "caption" }, TextTrimming = TextTrimming.CharacterEllipsis });
            if (node.Aside is { } aside)
            {
                var right = new TextBlock { Text = aside, FontWeight = FontWeight.SemiBold, FontSize = 12.5 };
                Grid.SetColumn(right, 1);
                labels.Children.Add(right);
            }
            stack.Children.Add(labels);
        }
        var bar = new ProgressBar { Classes = { "thin" }, Minimum = 0, Maximum = 1, Value = Math.Clamp(node.Value ?? 0, 0, 1) };
        if (node.Color is { } color) bar.Bind(ProgressBar.ForegroundProperty, bar.GetResourceObservable(BrushKey(color)));
        stack.Children.Add(bar);
        return stack;
    }

    private static string BrushKey(string? color) => color switch
    {
        "success" => "ModalSuccessBrush",
        "warning" => "ModalWarningBrush",
        "danger" => "ModalDangerBrush",
        _ => "ModalAccentBrush",
    };

    private static string SoftBrushKey(string? color) => color switch
    {
        "success" => "ModalSuccessSoftBrush",
        "warning" => "ModalWarningSoftBrush",
        "danger" => "ModalDangerSoftBrush",
        _ => "ModalAccentSoftBrush",
    };

    /// <summary>An icon on a soft square of the part's colour.</summary>
    private static Control ColoredTile(string? icon, string? color, double size = 36, double iconSize = 18)
    {
        var tile = new SquircleBorder { Width = size, Height = size, CornerRadius = new CornerRadius(size * 0.3), VerticalAlignment = VerticalAlignment.Top };
        tile.Bind(SquircleBorder.BackgroundProperty, tile.GetResourceObservable(SoftBrushKey(color)));
        var glyph = new LucideIcon { Kind = ModuleViewModel.IconFor(icon), Size = iconSize, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        glyph.Bind(LucideIcon.ForegroundProperty, glyph.GetResourceObservable(color is "success" or "warning" or "danger" ? BrushKey(color) : "ModalAccentTextBrush"));
        tile.Child = glyph;
        return tile;
    }

    /// <summary>A heading (with a line under it and a value at the right, if it has them) and what belongs to it.</summary>
    private Control Section(ModuleNode node)
    {
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 16 };
        var titles = new StackPanel { Spacing = 4 };
        titles.Children.Add(new TextBlock { Text = node.Title ?? "", Classes = { "h2" }, TextWrapping = TextWrapping.Wrap });
        if (node.Subtitle is { } subtitle) titles.Children.Add(new TextBlock { Text = subtitle, Classes = { "secondary", "caption" }, TextWrapping = TextWrapping.Wrap });
        header.Children.Add(titles);
        if (node.Aside is { } aside)
        {
            var right = new TextBlock { Text = aside, Classes = { "muted", "caption" }, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(right, 1);
            header.Children.Add(right);
        }
        var stack = new StackPanel { Spacing = 16, Margin = new Thickness(0, 8, 0, 0) };
        stack.Children.Add(header);
        stack.Children.AddRange(Many(node.Children));
        return stack;
    }

    private Control TileGrid(ModuleNode node)
    {
        var grid = new AdaptiveGrid { MinItemWidth = node.Width ?? 180, ColumnSpacing = 16, RowSpacing = 16 };
        grid.Children.AddRange(Many(node.Children));
        return grid;
    }

    /// <summary>The big card a page opens with: a ring or a tile, its title, and what goes with it.</summary>
    private Control Hero(ModuleNode node)
    {
        var text = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        if (node.Title is { Length: > 0 } title) text.Children.Add(new TextBlock { Text = title, Classes = { "h1" }, TextWrapping = TextWrapping.Wrap });
        if (node.Subtitle is { } subtitle) text.Children.Add(new TextBlock { Text = subtitle, Classes = { "secondary" }, TextWrapping = TextWrapping.Wrap });
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 24 };
        var rings = node.Children.Where(c => c.Type == "ring").ToList();
        if (rings.Count > 0) row.Children.Add(Ring(rings[0]));
        else if (node.Icon is { } icon) row.Children.Add(ColoredTile(icon, node.Color, 56, 28));
        var rest = node.Children.Where(c => c.Type != "ring").ToList();
        if (rest.Count > 0) text.Children.Add(Stack(rest, 8).Also(s => s.Margin = new Thickness(0, 8, 0, 0)));
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        return new SquircleBorder { Classes = { "card" }, Padding = new Thickness(24), Child = row };
    }

    /// <summary>A number that matters: its label, big value, and a line under it.</summary>
    private Control Stat(ModuleNode node)
    {
        var text = new StackPanel { Spacing = 4 };
        text.Children.Add(new TextBlock { Text = node.Title ?? "", Classes = { "muted", "caption" }, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock { Text = node.Text, FontSize = 20, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        if (node.Subtitle is { } subtitle) text.Children.Add(new TextBlock { Text = subtitle, Classes = { "secondary", "caption" }, TextTrimming = TextTrimming.CharacterEllipsis });
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 16 };
        if (node.Icon is { } icon) row.Children.Add(ColoredTile(icon, node.Color));
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        ToolTip.SetTip(row, node.Subtitle is null ? $"{node.Title}: {node.Text}" : $"{node.Title}: {node.Text}. {node.Subtitle}");
        return new SquircleBorder { Classes = { "card" }, Padding = new Thickness(16), Child = row };
    }

    /// <summary>A round gauge with its value in the middle.</summary>
    private Control Ring(ModuleNode node)
    {
        var size = node.Width ?? 116;
        var panel = new Panel { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        var track = new Avalonia.Controls.Shapes.Arc { StartAngle = -90, SweepAngle = 360, StrokeThickness = 10, Stretch = Stretch.None, Width = size, Height = size };
        track.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, track.GetResourceObservable("ModalSubtleFillHoverBrush"));
        var value = new Avalonia.Controls.Shapes.Arc { StartAngle = -90, SweepAngle = 360 * Math.Clamp(node.Value ?? 0, 0, 1), StrokeThickness = 10, StrokeLineCap = PenLineCap.Round, Width = size, Height = size };
        value.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, value.GetResourceObservable(BrushKey(node.Color)));
        var middle = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = size - 26 };
        middle.Children.Add(new TextBlock { Text = node.Text, FontSize = 18, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        if (node.Subtitle is { } subtitle) middle.Children.Add(new TextBlock { Text = subtitle, Classes = { "muted", "caption" }, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        panel.Children.Add(track);
        panel.Children.Add(value);
        panel.Children.Add(middle);
        return panel;
    }

    /// <summary>Bars side by side, each with its label under it and its details on hover; picked-out ones in full colour.</summary>
    private Control Chart(ModuleNode node)
    {
        var height = node.Height ?? 120;
        var bars = node.Children.Where(c => c.Type == "bar").ToList();
        var grid = new Grid { ColumnSpacing = 8 };
        for (var i = 0; i < bars.Count; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            var bar = bars[i];
            var fill = new SquircleBorder
            {
                Height = Math.Max(4, Math.Clamp(bar.Value ?? 0, 0, 1) * height),
                CornerRadius = new CornerRadius(6),
                VerticalAlignment = VerticalAlignment.Bottom,
            };
            fill.Bind(SquircleBorder.BackgroundProperty, fill.GetResourceObservable(bar.Selected ? BrushKey(bar.Color) : SoftBrushKey(bar.Color)));
            var column = new StackPanel { Spacing = 8 };
            column.Children.Add(new Panel { Height = height, Background = Brushes.Transparent, Children = { fill } });
            column.Children.Add(new TextBlock { Text = bar.Text, Classes = { "muted", "caption" }, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            if (bar.Title is { } tip) ToolTip.SetTip(column, tip);
            Grid.SetColumn(column, i);
            grid.Children.Add(column);
        }
        return new SquircleBorder { Classes = { "card" }, Padding = new Thickness(16, 16), Child = grid };
    }

    /// <summary>Modal's own segmented tabs; picking one runs its function.</summary>
    private Control Tabs(ModuleNode node)
    {
        var tabs = node.Children.Where(c => c.Type == "tab").ToList();
        var list = new ListBox { ItemsSource = tabs.Select(t => t.Text).ToList(), HorizontalAlignment = HorizontalAlignment.Left };
        if (Application.Current?.FindResource("ModalSegmented") is Avalonia.Styling.ControlTheme theme) list.Theme = theme;
        list.SelectedIndex = tabs.FindIndex(t => t.Selected);
        // (Selecting one mustn't scroll the page down to the tabs as the page opens)
        list.AddHandler(RequestBringIntoViewEvent, (_, e) => e.Handled = true);
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedIndex >= 0 && !tabs[list.SelectedIndex].Selected) Press(tabs[list.SelectedIndex].OnPress);
        };
        return list;
    }

    /// <summary>Rows in one box with a line between them, like Settings' own.</summary>
    private Control Rows(ModuleNode node)
    {
        var stack = new StackPanel();
        var first = true;
        foreach (var child in node.Children)
        {
            if (!first) stack.Children.Add(new Border { Classes = { "divider" } });
            first = false;
            var built = Build(child);
            if (child.Type is not "item") built.Margin = new Thickness(16, 16);
            stack.Children.Add(built);
        }
        return new SquircleBorder { Classes = { "card" }, ClipToBounds = true, Child = stack };
    }

    /// <summary>One row: a tile, its title and details, a value at the right, and its buttons.</summary>
    private Control Item(ModuleNode node)
    {
        var text = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        if (node.Title is { Length: > 0 } title) text.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (node.Text.Length > 0) text.Children.Add(new TextBlock { Text = node.Text, Classes = { "secondary", "caption" }, TextWrapping = TextWrapping.Wrap });
        if (node.Badges.Count > 0)
        {
            var badges = new WrapPanel { ItemSpacing = 8, LineSpacing = 8, Margin = new Thickness(0, 4, 0, 0) };
            badges.Children.AddRange(node.Badges.Select(b => new SquircleBorder { Classes = { "badge" }, Child = new TextBlock { Text = b } }));
            text.Children.Add(badges);
        }
        var below = node.Children.Where(c => c.Type is not ("button" or "switch")).ToList();
        if (below.Count > 0) text.Children.Add(Stack(below, 8).Also(s => s.Margin = new Thickness(0, 8, 0, 0)));

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), Margin = new Thickness(16, 16) };
        // (The space is beside what's there: a row without a tile starts at the edge)
        var tile = node.Url is { } url ? Image(Module, url, 40, 40, 11).Also(i => i.VerticalAlignment = VerticalAlignment.Top) : node.Icon is { } icon ? ColoredTile(icon, node.Color) : null;
        if (tile is not null)
        {
            tile.Margin = new Thickness(0, 0, 16, 0);
            row.Children.Add(tile);
        }
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        if (node.Aside is { } aside)
        {
            var right = new TextBlock { Text = aside, FontWeight = FontWeight.SemiBold, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
            Grid.SetColumn(right, 2);
            row.Children.Add(right);
        }
        var buttons = node.Children.Where(c => c.Type is "button" or "switch").ToList();
        if (buttons.Count > 0)
        {
            var trailing = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
            trailing.Children.AddRange(Many(buttons));
            Grid.SetColumn(trailing, 3);
            row.Children.Add(trailing);
        }
        if (node.OnPress is not { } fn) return row;
        var button = new Button { Theme = Application.Current?.FindResource("ModalCardButton") as Avalonia.Styling.ControlTheme, Content = row,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        button.Click += (_, _) => Clicked(fn);
        return button;
    }

    /// <summary>Modal's notice: information, or in the warning or danger colours.</summary>
    private static Control Notice(ModuleNode node)
    {
        var box = new SquircleBorder { Classes = { "notice" } };
        if (node.Color is "warning" or "danger") box.Classes.Add(node.Color);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8 };
        row.Children.Add(new LucideIcon { Kind = node.Icon is { } icon ? ModuleViewModel.IconFor(icon) : node.Color is "warning" or "danger" ? LucideIconKind.TriangleAlert : LucideIconKind.Info, Size = 16, VerticalAlignment = VerticalAlignment.Top });
        var text = new StackPanel { Spacing = 4 };
        if (node.Title is { Length: > 0 } title) text.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, FontSize = 13, TextWrapping = TextWrapping.Wrap });
        text.Children.Add(new TextBlock { Text = node.Text, FontSize = 12.5, TextWrapping = TextWrapping.Wrap });
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        box.Child = row;
        return box;
    }

    private static Control Empty(ModuleNode node)
    {
        var stack = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 24), MaxWidth = 420 };
        stack.Children.Add(new LucideIcon { Kind = ModuleViewModel.IconFor(node.Icon), Size = 30, StrokeThickness = 1.5, Classes = { "muted" }, HorizontalAlignment = HorizontalAlignment.Center });
        stack.Children.Add(new TextBlock { Text = node.Title ?? "", Classes = { "h3" }, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap });
        if (node.Text.Length > 0) stack.Children.Add(new TextBlock { Text = node.Text, Classes = { "secondary", "caption" }, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap });
        return stack;
    }

    private static Grid SettingRow(ModuleNode node, Control control)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 16 };
        var text = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = node.Title ?? "", FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (node.Subtitle is { } subtitle) text.Children.Add(new TextBlock { Text = subtitle, Classes = { "secondary", "caption" }, TextWrapping = TextWrapping.Wrap });
        row.Children.Add(text);
        Grid.SetColumn(control, 1);
        control.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(control);
        return row;
    }

    private Control Switch(ModuleNode node)
    {
        var toggle = new ToggleSwitch { IsChecked = node.Selected, IsEnabled = node.OnPress is not null };
        toggle.IsCheckedChanged += (_, _) => Press(node.OnPress, toggle.IsChecked == true ? "true" : "false");
        return string.IsNullOrEmpty(node.Title) ? toggle : SettingRow(node, toggle);
    }

    private Control Select(ModuleNode node)
    {
        var box = new ComboBox { ItemsSource = node.Choices, SelectedItem = node.Choice ?? node.Choices.FirstOrDefault(), MinWidth = 150, MaxWidth = 260, IsEnabled = node.OnPress is not null };
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedItem is string choice && choice != node.Choice) Press(node.OnPress, System.Text.Json.JsonSerializer.Serialize(choice));
        };
        return SettingRow(node, box);
    }

    /// <summary>
    /// A box to type in, with its label above it. What's typed goes to the module when you leave the box (or press Enter
    /// in a one-line box), not with every key, so its page isn't drawn again under your fingers.
    /// </summary>
    private Control Input(ModuleNode node)
    {
        var multiline = node.Style == "multiline";
        var box = new TextBox
        {
            Text = node.Text,
            PlaceholderText = node.Placeholder,
            AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            MinHeight = multiline ? 96 : 0,
            MaxLength = ModuleNode.MaxInput,
            IsEnabled = node.OnPress is not null,
        };
        var sent = node.Text;
        void Commit()
        {
            if (box.Text is not { } typed || typed == sent) return;
            sent = typed;
            Press(node.OnPress, System.Text.Json.JsonSerializer.Serialize(typed));
        }
        box.LostFocus += (_, _) => Commit();
        if (!multiline)
            box.KeyDown += (_, e) =>
            {
                if (e.Key == Avalonia.Input.Key.Enter) Commit();
            };
        if (string.IsNullOrEmpty(node.Title)) return box;
        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(new TextBlock { Text = node.Title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (node.Subtitle is { } subtitle) stack.Children.Add(new TextBlock { Text = subtitle, Classes = { "secondary", "caption" }, TextWrapping = TextWrapping.Wrap });
        stack.Children.Add(box);
        return stack;
    }

    /// <summary>
    /// A picture from one of the module's sites (once agreed), loaded the way its requests are; anything else, or one
    /// that won't load, is a plain placeholder.
    /// </summary>
    internal static Control Image(ModuleViewModel? module, string? url, double width, double height, double radius)
    {
        var box = new SquircleBorder { Width = width, Height = height, CornerRadius = new CornerRadius(radius), ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Left };
        box.Bind(SquircleBorder.BackgroundProperty, box.GetResourceObservable("ModalSubtleFillHoverBrush"));
        var placeholder = new LucideIcon { Kind = LucideIconKind.Image, Size = Math.Min(28, height / 2), Classes = { "muted" },
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        box.Child = placeholder;
        if (module is null || string.IsNullOrEmpty(url)) return box;
        _ = Load();
        return box;

        async Task Load()
        {
            if (await ModuleHost.LoadImageAsync(module, url, (int)Math.Ceiling(width * 2)) is { } bitmap)
                box.Child = new Image { Source = bitmap, Stretch = Stretch.UniformToFill };
        }
    }

    private void Press(int? fn, string? valueJson = null)
    {
        if (fn is { } id) Module?.Press(Surface, id, valueJson);
    }

    private void Clicked(int? fn)
    {
        if (fn is { } id) Module?.Press(Surface, id, clicked: true);
    }
}

internal static class ControlExtensions
{
    public static T Also<T>(this T value, Action<T> action)
    {
        action(value);
        return value;
    }
}
