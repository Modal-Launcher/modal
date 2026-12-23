using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Modal.Core.Modules;
using Modal.Services;
using Modal.UI.Controls;
using Modal.UI.Icons;
using Modal.ViewModels;

namespace Modal.Controls;

/// <summary>The parts of a module's page that do more than say something: tables, sliders, colours, lists to put in order…</summary>
public sealed partial class ModuleUiView
{
    /// <summary>A label over a control, as the input boxes have.</summary>
    private static Control Labelled(ModuleNode node, Control control, string? aside = null, Action<TextBlock>? showAside = null)
    {
        if (string.IsNullOrEmpty(node.Title) && node.Subtitle is null && aside is null) return control;
        var stack = new StackPanel { Spacing = 8 };
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 16 };
        head.Children.Add(new TextBlock { Text = node.Title ?? "", FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (aside is not null)
        {
            var right = new TextBlock { Text = aside, FontWeight = FontWeight.SemiBold, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(right, 1);
            head.Children.Add(right);
            showAside?.Invoke(right);
        }
        stack.Children.Add(head);
        if (node.Subtitle is { } subtitle) stack.Children.Add(new TextBlock { Text = subtitle, Classes = { "secondary", "caption" }, TextWrapping = TextWrapping.Wrap });
        stack.Children.Add(control);
        return stack;
    }

    private static string Plain(double value) => Math.Round(value, 6).ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A number box: what it's set to goes to the module once it has rested a moment.</summary>
    private Control Number(ModuleNode node)
    {
        var value = Math.Clamp(node.Value ?? 0, -1e12, 1e12);
        var step = Math.Clamp(node.Step ?? 1, 1e-6, 1e12);
        var box = new NumericUpDown
        {
            Value = (decimal)value, Minimum = (decimal)Math.Clamp(node.Min ?? -1e12, -1e12, 1e12), Maximum = (decimal)Math.Clamp(node.Max ?? 1e12, -1e12, 1e12),
            Increment = (decimal)step, Width = 140, IsEnabled = node.OnPress is not null, FormatString = step % 1 == 0 ? "0.##" : "0.######", HorizontalAlignment = HorizontalAlignment.Left,
        };
        IDisposable? due = null;
        var sent = value;
        box.ValueChanged += (_, _) =>
        {
            due?.Dispose();
            due = DispatcherTimer.RunOnce(() =>
            {
                if (box.Value is not { } now || (double)now == sent) return;
                sent = (double)now;
                Press(node.OnPress, Plain(sent));
            }, TimeSpan.FromMilliseconds(500));
        };
        return string.IsNullOrEmpty(node.Title) ? box : SettingRow(node, box);
    }

    /// <summary>A slider with its value at the right; the module hears it when it's let go.</summary>
    private Control SliderPart(ModuleNode node)
    {
        var min = node.Min ?? 0;
        var max = Math.Max(min + 1e-6, node.Max ?? 100);
        var step = node.Step ?? (max - min >= 20 ? 1 : (max - min) / 100);
        var slider = new Slider { Minimum = min, Maximum = max, Value = Math.Clamp(node.Value ?? min, min, max), TickFrequency = step, IsSnapToTickEnabled = true, IsEnabled = node.OnPress is not null, Margin = new Thickness(0, -8) }; // (Fluent leaves room around it for tick marks)
        TextBlock? shown = null;
        var sent = slider.Value;
        IDisposable? due = null;
        void Send()
        {
            due?.Dispose();
            if (Math.Abs(slider.Value - sent) < 1e-9) return;
            sent = slider.Value;
            Press(node.OnPress, Plain(sent));
        }
        slider.ValueChanged += (_, _) =>
        {
            if (shown is not null) shown.Text = Plain(slider.Value) + (node.Aside ?? "");
            // (By keyboard there's no letting go: a moment after the last step)
            due?.Dispose();
            due = DispatcherTimer.RunOnce(Send, TimeSpan.FromMilliseconds(700));
        };
        slider.AddHandler(PointerReleasedEvent, (_, _) => Send(), Avalonia.Interactivity.RoutingStrategies.Tunnel | Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        return Labelled(node, slider, Plain(slider.Value) + (node.Aside ?? ""), t => shown = t);
    }

    private static readonly string[] QuickColors = { "#5CC8FF", "#5865F2", "#8B5CF6", "#D04F8E", "#D9534F", "#E07A3F", "#C49A2C", "#3FA37C", "#E7EDF3", "#212934" };

    /// <summary>A colour: a box for its code, what it looks like, and a few to start from.</summary>
    private Control ColorPart(ModuleNode node)
    {
        var start = Core.Settings.CustomTheme.NormalizeHex(node.Text) ?? "#5CC8FF";
        var swatch = new SquircleBorder { Width = 40, Height = 40, CornerRadius = new CornerRadius(12), Background = new SolidColorBrush(ThemePalette.Parse(start)) };
        var box = new TextBox { Text = start, MaxLength = 7, Width = 120, IsEnabled = node.OnPress is not null, VerticalAlignment = VerticalAlignment.Center };
        var sent = start;
        void Set(string? text)
        {
            if (Core.Settings.CustomTheme.NormalizeHex(text) is not { } hex) { box.Text = sent; return; }
            box.Text = hex;
            swatch.Background = new SolidColorBrush(ThemePalette.Parse(hex));
            if (hex == sent) return;
            sent = hex;
            Press(node.OnPress, JsonSerializer.Serialize(hex));
        }
        box.LostFocus += (_, _) => Set(box.Text);
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Set(box.Text); };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { swatch, box } };
        var quick = new WrapPanel { ItemSpacing = 8, LineSpacing = 8, VerticalAlignment = VerticalAlignment.Center };
        foreach (var hex in QuickColors)
        {
            var dot = new Button
            {
                Classes = { "ghost", "icon" }, Width = 28, Height = 28, MinHeight = 0, Padding = new Thickness(4), IsEnabled = node.OnPress is not null,
                Content = new Ellipse { Width = 20, Height = 20, Fill = new SolidColorBrush(ThemePalette.Parse(hex)) },
            };
            ToolTip.SetTip(dot, hex);
            dot.Click += (_, _) => Set(hex);
            quick.Children.Add(dot);
        }
        return Labelled(node, new StackPanel { Spacing = 8, Children = { row, quick } });
    }

    /// <summary>
    /// A table whose headings sort it (numbers as numbers). Pressing a row tells the module which it was, by its place in
    /// the rows it gave.
    /// </summary>
    private Control Table(ModuleNode node)
    {
        var body = new StackPanel();
        var columns = node.Columns.Count;
        if (columns == 0) return body;
        string Widths() => string.Join(",", Enumerable.Range(0, columns).Select(i => i == 0 ? "2*" : "*"));
        var order = Enumerable.Range(0, node.Cells.Count).ToList();
        int sorted = -1;
        var down = false;
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions(Widths()), ColumnSpacing = 16, Margin = new Thickness(16, 8) };
        var marks = new List<LucideIcon>();

        void Fill()
        {
            body.Children.Clear();
            foreach (var index in order)
            {
                if (body.Children.Count > 0) body.Children.Add(new Border { Classes = { "divider" } });
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions(Widths()), ColumnSpacing = 16, Margin = new Thickness(16, 8), MinHeight = 24 };
                for (var c = 0; c < columns; c++)
                {
                    var cell = new TextBlock { Text = node.Cells[index][c], TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
                    if (c > 0) cell.Classes.Add("secondary");
                    ToolTip.SetTip(cell, node.Cells[index][c].Length > 24 ? node.Cells[index][c] : null);
                    Grid.SetColumn(cell, c);
                    row.Children.Add(cell);
                }
                if (node.OnPress is not { } fn) { body.Children.Add(row); continue; }
                var button = new Button { Theme = Application.Current?.FindResource("ModalCardButton") as Avalonia.Styling.ControlTheme, Content = row,
                    HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
                var at = index;
                button.Click += (_, _) => Module?.Press(Surface, fn, at.ToString(System.Globalization.CultureInfo.InvariantCulture), clicked: true);
                body.Children.Add(button);
            }
        }

        void Sort(int column)
        {
            down = sorted == column && !down;
            sorted = column;
            order = order.OrderBy(i => node.Cells[i][column], Comparer<string>.Create((a, b) => CompareCells(a, b) * (down ? -1 : 1))).ToList();
            for (var i = 0; i < marks.Count; i++)
            {
                marks[i].IsVisible = i == column;
                marks[i].Kind = down ? LucideIconKind.ChevronDown : LucideIconKind.ChevronUp;
            }
            Fill();
        }

        for (var c = 0; c < columns; c++)
        {
            var mark = new LucideIcon { Kind = LucideIconKind.ChevronUp, Size = 14, IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
            marks.Add(mark);
            var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { new TextBlock { Text = node.Columns[c], Classes = { "muted", "caption" }, FontWeight = FontWeight.SemiBold }, mark } };
            var button = new Button { Theme = Application.Current?.FindResource("ModalCardButton") as Avalonia.Styling.ControlTheme, Content = label, HorizontalAlignment = HorizontalAlignment.Left };
            ToolTip.SetTip(button, "Sort by " + node.Columns[c]);
            var at = c;
            button.Click += (_, _) => Sort(at);
            Grid.SetColumn(button, c);
            header.Children.Add(button);
        }
        Fill();
        return new SquircleBorder { Classes = { "card" }, ClipToBounds = true, Child = new StackPanel { Children = { header, new Border { Classes = { "divider" } }, body } } };
    }

    private static int CompareCells(string a, string b)
    {
        static double? Lead(string text)
        {
            var m = Regex.Match(text, @"^\s*-?\d+(?:[.,]\d+)?");
            return m.Success && double.TryParse(m.Value.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : null;
        }
        return Lead(a) is { } x && Lead(b) is { } y && x != y ? x.CompareTo(y) : string.Compare(a, b, StringComparison.CurrentCultureIgnoreCase);
    }

    /// <summary>Lines over the same labels (playtime by day, players by hour), each in its colour, with a key under them.</summary>
    private Control Lines(ModuleNode node)
    {
        var series = node.Children.Where(c => c.Type == "line" && c.Numbers.Count > 0).Take(6).ToList();
        var height = node.Height ?? 160;
        var panel = new StackPanel { Spacing = 8 };
        if (node.Title is { Length: > 0 } title) panel.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold });
        if (series.Count > 0)
        {
            var most = series.Max(s => s.Numbers.Max());
            var least = Math.Min(0, series.Min(s => s.Numbers.Min()));
            if (most <= least) most = least + 1;
            var canvas = new Canvas { Height = height, ClipToBounds = true, Background = Brushes.Transparent };
            void Draw(double width)
            {
                canvas.Children.Clear();
                if (width <= 0) return;
                for (var i = 0; i <= 2; i++)
                {
                    var rule = new Line { StartPoint = new Point(0, 1 + (height - 2) * i / 2), EndPoint = new Point(width, 1 + (height - 2) * i / 2), StrokeThickness = 1 };
                    rule.Bind(Shape.StrokeProperty, rule.GetResourceObservable("ModalSubtleFillHoverBrush"));
                    canvas.Children.Add(rule);
                }
                foreach (var line in series)
                {
                    Point At(int i) => new(line.Numbers.Count == 1 ? width / 2 : 4 + (width - 8) * i / (line.Numbers.Count - 1), 4 + (height - 8) * (1 - (line.Numbers[i] - least) / (most - least)));
                    var path = new Polyline { Points = Enumerable.Range(0, line.Numbers.Count).Select(At).ToList(), StrokeThickness = 2, StrokeJoin = PenLineJoin.Round, StrokeLineCap = PenLineCap.Round };
                    path.Bind(Shape.StrokeProperty, path.GetResourceObservable(BrushKey(line.Color)));
                    canvas.Children.Add(path);
                }
            }
            canvas.SizeChanged += (_, e) => Draw(e.NewSize.Width);
            // The values under the pointer, by their label
            canvas.PointerMoved += (_, e) =>
            {
                var count = series.Max(s => s.Numbers.Count);
                var at = (int)Math.Clamp(Math.Round(e.GetPosition(canvas).X / Math.Max(1, canvas.Bounds.Width) * (count - 1)), 0, count - 1);
                var words = string.Join("\n", series.Where(s => at < s.Numbers.Count).Select(s => (s.Text.Length > 0 ? s.Text + ": " : "") + Plain(s.Numbers[at]) + (node.Aside ?? "")));
                ToolTip.SetTip(canvas, (at < node.Choices.Count ? node.Choices[at] + "\n" : "") + words);
            };
            panel.Children.Add(canvas);
            if (node.Choices.Count > 0)
            {
                var ends = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
                ends.Children.Add(new TextBlock { Text = node.Choices[0], Classes = { "muted", "caption" } });
                var last = new TextBlock { Text = node.Choices[^1], Classes = { "muted", "caption" } };
                Grid.SetColumn(last, 1);
                ends.Children.Add(last);
                panel.Children.Add(ends);
            }
        }
        if (series.Any(s => s.Text.Length > 0))
        {
            var key = new WrapPanel { ItemSpacing = 16, LineSpacing = 8 };
            foreach (var line in series.Where(s => s.Text.Length > 0))
            {
                var dot = new Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
                dot.Bind(Shape.FillProperty, dot.GetResourceObservable(BrushKey(line.Color)));
                key.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { dot, new TextBlock { Text = line.Text, Classes = { "secondary", "caption" } } } });
            }
            panel.Children.Add(key);
        }
        return new SquircleBorder { Classes = { "card" }, Padding = new Thickness(16), Child = panel };
    }

    /// <summary>
    /// Rows to put in order: by dragging the grip, or with the up and down keys on it. The module hears the ids in their
    /// new order once a row is let go.
    /// </summary>
    private Control Sortable(ModuleNode node)
    {
        var list = new StackPanel { Spacing = 8 };
        var start = node.Children.Select((c, i) => c.Id ?? i.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToList();
        var told = string.Join("\n", start);
        void Tell()
        {
            var now = list.Children.Select(c => (string)c.Tag!).ToList();
            if (string.Join("\n", now) == told) return;
            told = string.Join("\n", now);
            Press(node.OnPress, JsonSerializer.Serialize(now));
        }
        for (var i = 0; i < node.Children.Count; i++)
        {
            var grip = new Button { Classes = { "ghost", "icon" }, Content = new LucideIcon { Kind = LucideIconKind.GripHorizontal, Size = 16 }, Cursor = new Cursor(StandardCursorType.SizeNorthSouth), IsEnabled = node.OnPress is not null, VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(grip, "Drag to move it, or use the up and down keys");
            var content = Build(node.Children[i]);
            content.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(content, 1);
            var row = new SquircleBorder { Classes = { "card" }, Padding = new Thickness(8), Tag = start[i], Child = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8, Children = { grip, content } } };
            var dragging = false;
            grip.AddHandler(PointerPressedEvent, (_, e) =>
            {
                if (!e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) return;
                dragging = true;
                e.Pointer.Capture(grip);
                row.Opacity = 0.7;
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            grip.PointerMoved += (_, e) =>
            {
                if (!dragging) return;
                var y = e.GetPosition(list).Y;
                var from = list.Children.IndexOf(row);
                // Past the middle of the row above or below: change places with it
                if (from > 0 && y < list.Children[from - 1].Bounds.Center.Y) list.Children.Move(from, from - 1);
                else if (from < list.Children.Count - 1 && y > list.Children[from + 1].Bounds.Center.Y) list.Children.Move(from, from + 1);
            };
            void Drop()
            {
                if (!dragging) return;
                dragging = false;
                row.Opacity = 1;
                Tell();
            }
            grip.AddHandler(PointerReleasedEvent, (_, _) => Drop(), Avalonia.Interactivity.RoutingStrategies.Tunnel | Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
            grip.KeyDown += (_, e) =>
            {
                var from = list.Children.IndexOf(row);
                var to = e.Key switch { Key.Up => from - 1, Key.Down => from + 1, _ => -1 };
                if (to < 0 || to >= list.Children.Count) return;
                e.Handled = true;
                list.Children.Move(from, to);
                Dispatcher.UIThread.Post(() => grip.Focus(NavigationMethod.Directional));
                Tell();
            };
            list.Children.Add(row);
        }
        return list;
    }

    private static readonly Regex Inline = new(@"\*\*(.+?)\*\*|`([^`]+)`|\*(.+?)\*|\[([^\]]+)\]\([^)]*\)", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>
    /// Markdown's everyday part: headings, lists, bold, italic and code. A link shows its words only: opening pages is a
    /// button's job, with the permission for it.
    /// </summary>
    private static Control Markdown(ModuleNode node)
    {
        var stack = new StackPanel { Spacing = 8 };
        var lines = node.Text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd();
            if (line.StartsWith("```", StringComparison.Ordinal))
            {
                var code = new List<string>();
                while (++i < lines.Length && !lines[i].StartsWith("```", StringComparison.Ordinal)) code.Add(lines[i]);
                stack.Children.Add(CodeBlock(string.Join("\n", code)));
                continue;
            }
            if (line.Trim().Length == 0) continue;
            if (line.Trim() is "---" or "***") { stack.Children.Add(new Border { Classes = { "divider" } }); continue; }
            var level = line.TakeWhile(c => c == '#').Count();
            var text = new TextBlock { TextWrapping = TextWrapping.Wrap };
            if (level is > 0 and <= 6 && line.Length > level && line[level] == ' ')
            {
                text.Classes.Add(level == 1 ? "h2" : "h3");
                Words(text, line[(level + 1)..]);
            }
            else if (Regex.Match(line, @"^\s*(?:[-*]|(\d{1,3})[.)])\s+(.*)$") is { Success: true } item)
            {
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8 };
                row.Children.Add(new TextBlock { Text = item.Groups[1].Success ? item.Groups[1].Value + "." : "•", Classes = { "secondary" }, MinWidth = 16 });
                text.Classes.Add("secondary");
                Words(text, item.Groups[2].Value);
                Grid.SetColumn(text, 1);
                row.Children.Add(text);
                stack.Children.Add(row);
                continue;
            }
            else
            {
                text.Classes.Add("secondary");
                Words(text, line);
            }
            stack.Children.Add(text);
        }
        return stack;
    }

    private static void Words(TextBlock block, string text)
    {
        block.Inlines ??= new InlineCollection();
        var at = 0;
        try
        {
            foreach (Match m in Inline.Matches(text))
            {
                if (m.Index > at) block.Inlines.Add(new Run(text[at..m.Index]));
                block.Inlines.Add(m.Groups[1].Success ? new Run(m.Groups[1].Value) { FontWeight = FontWeight.SemiBold }
                    : m.Groups[2].Success ? new Run(m.Groups[2].Value) { FontFamily = Mono }
                    : m.Groups[3].Success ? new Run(m.Groups[3].Value) { FontStyle = FontStyle.Italic }
                    : new Run(m.Groups[4].Value));
                at = m.Index + m.Length;
            }
        }
        catch (RegexMatchTimeoutException)
        {
            // The rest as it's written
        }
        if (at < text.Length) block.Inlines.Add(new Run(text[at..]));
    }

    private static readonly FontFamily Mono = new("Cascadia Mono, Consolas, monospace");

    private static Control CodeBlock(string text)
    {
        var box = new SquircleBorder
        {
            CornerRadius = new CornerRadius(12), Padding = new Thickness(16),
            Child = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 320,
                Content = new SelectableTextBlock { Text = text, Classes = { "mono" }, FontSize = 12.5 },
            },
        };
        box.Bind(SquircleBorder.BackgroundProperty, box.GetResourceObservable("ModalSubtleFillBrush"));
        return box;
    }

    /// <summary>A heading that opens to show the rest.</summary>
    private Control Details(ModuleNode node)
    {
        var inside = Stack(node.Children, 8).Also(s => s.Margin = new Thickness(0, 8, 0, 0));
        inside.IsVisible = node.Selected;
        var mark = new LucideIcon { Kind = node.Selected ? LucideIconKind.ChevronDown : LucideIconKind.ChevronRight, Size = 16, VerticalAlignment = VerticalAlignment.Center };
        var head = new Button
        {
            Theme = Application.Current?.FindResource("ModalCardButton") as Avalonia.Styling.ControlTheme, HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { mark, new TextBlock { Text = node.Title ?? "", FontWeight = FontWeight.SemiBold } } },
        };
        head.Click += (_, _) =>
        {
            inside.IsVisible = !inside.IsVisible;
            mark.Kind = inside.IsVisible ? LucideIconKind.ChevronDown : LucideIconKind.ChevronRight;
            Press(node.OnPress, inside.IsVisible ? "true" : "false");
        };
        return new StackPanel { Children = { head, inside } };
    }

    private static Control Spinner(ModuleNode node) => new StackPanel
    {
        Orientation = Orientation.Horizontal, Spacing = 8,
        Children =
        {
            new ProgressBar { Classes = { "thin" }, IsIndeterminate = true, Width = 64, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center },
            new TextBlock { Text = node.Text, Classes = { "secondary", "caption" }, VerticalAlignment = VerticalAlignment.Center },
        },
    };

    /// <summary>
    /// A place to drop a text file, or click to choose one ("files.user"): dropping it there is choosing it. The module
    /// gets { name, text }.
    /// </summary>
    private Control DropPart(ModuleNode node)
    {
        var allowed = Module?.Has("files.user") == true && node.OnPress is not null;
        var box = new SquircleBorder
        {
            Classes = { "card" }, Padding = new Thickness(24),
            Child = new StackPanel
            {
                Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    new LucideIcon { Kind = ModuleViewModel.IconFor(node.Icon ?? "upload"), Size = 24, Classes = { "muted" }, HorizontalAlignment = HorizontalAlignment.Center },
                    new TextBlock { Text = node.Title is { Length: > 0 } t ? t : "Drop a file here, or choose one", FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center },
                    new TextBlock { Text = node.Subtitle ?? "", Classes = { "secondary", "caption" }, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, IsVisible = node.Subtitle is not null },
                },
            },
        };
        var button = new Button
        {
            Theme = Application.Current?.FindResource("ModalCardButton") as Avalonia.Styling.ControlTheme, Content = box, IsEnabled = allowed,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        async void Give(Func<ModuleViewModel, Task<string?>> read)
        {
            if (Module is not { } module || node.OnPress is not { } fn) return;
            if (await read(module) is { } json) module.Press(Surface, fn, json, clicked: true);
        }
        button.Click += (_, _) => Give(module => ModuleHost.ChooseTextFileAsync(module, node.Choices));
        if (allowed)
            FileDrop.Attach(button, paths => paths.Count == 1 && ModuleHost.IsUserTextFile(paths[0], node.Choices), over => box.Opacity = over ? 0.7 : 1,
                paths => Give(module => ModuleHost.ReadTextFileAsync(module, paths[0])));
        return button;
    }
}
