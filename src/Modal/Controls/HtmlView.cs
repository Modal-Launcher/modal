using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using HtmlAgilityPack;
using Markdig;
using Modal.UI.Controls;

namespace Modal.Controls;

/// <summary>
/// Renders a project description (Modrinth Markdown or CurseForge HTML) as native controls in Modal's style:
/// headings, paragraphs with clickable links, images (side by side when they're in a row, like badges),
/// lists, quotes, code, tables, collapsible sections and video links. Unknown tags just show their content.
/// </summary>
public sealed partial class HtmlView : Decorator
{
    public static readonly StyledProperty<string?> HtmlProperty =
        AvaloniaProperty.Register<HtmlView, string?>(nameof(Html));

    public static readonly StyledProperty<string?> MarkdownProperty =
        AvaloniaProperty.Register<HtmlView, string?>(nameof(Markdown));

    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseEmphasisExtras()
        .UsePipeTables()
        .UseAutoLinks()
        .UseTaskLists()
        .Build();

    private static readonly HashSet<string> BlockTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "p", "div", "h1", "h2", "h3", "h4", "h5", "h6", "ul", "ol", "li", "blockquote", "pre", "hr", "table", "details",
        "center", "section", "article", "header", "footer", "figure", "iframe", "summary", "nav", "main", "aside", "dl", "dd", "dt",
    };

    private readonly TextSelectionScope _selection;

    public HtmlView()
    {
        // Colours are resolved while building, so rebuild when the theme changes.
        ActualThemeVariantChanged += (_, _) => Rebuild();
        // Text selects across the whole description, not one paragraph at a time.
        _selection = new TextSelectionScope(this);
    }

    public string? Html { get => GetValue(HtmlProperty); set => SetValue(HtmlProperty, value); }
    public string? Markdown { get => GetValue(MarkdownProperty); set => SetValue(MarkdownProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == HtmlProperty || change.Property == MarkdownProperty) Rebuild();
    }

    private void Rebuild()
    {
        var html = Html;
        var fromMarkdown = false;
        if (string.IsNullOrWhiteSpace(html) && !string.IsNullOrWhiteSpace(Markdown))
        {
            html = Markdig.Markdown.ToHtml(Markdown, Pipeline);
            fromMarkdown = true;
        }

        // A background, so presses between paragraphs start a selection too.
        var root = new StackPanel { Spacing = 16, Background = Brushes.Transparent };
        _selection.Clear();
        if (!string.IsNullOrWhiteSpace(html))
        {
            var doc = new HtmlDocument();
            doc.LoadHtml(html);
            new Builder(fromMarkdown, () => PlainText(root), _selection).Blocks(doc.DocumentNode.ChildNodes, root, HorizontalAlignment.Left);
        }
        if (root.Children.Count == 0)
            root.Children.Add(new TextBlock { Text = "No description.", Classes = { "muted" } });
        Child = root;
    }

    /// <summary>All the text, block by block (for "Copy all text": selection itself stays within a paragraph).</summary>
    private static string PlainText(Control root)
    {
        var parts = new List<string>();
        void Walk(ILogical node)
        {
            switch (node)
            {
                case TextBlock { Inlines.Count: > 0 } rich:
                    parts.Add(rich.Inlines.Text ?? "");
                    return;
                case TextBlock { Text: { Length: > 0 } text }:
                    parts.Add(text);
                    return;
            }
            foreach (var child in node.LogicalChildren) Walk(child);
        }
        Walk(root);
        return string.Join(Environment.NewLine + Environment.NewLine, parts.Where(p => p.Trim().Length > 0).Select(p => p.Trim()));
    }

    /// <summary>Turns HTML nodes into controls. One instance per render (and per nested block).</summary>
    private sealed class Builder(bool markdown, Func<string> allText, TextSelectionScope selection)
    {
        private RichTextBlock? _text;
        private WrapPanel? _imageRow;
        private Panel? _target;
        private HorizontalAlignment _align;

        /// <summary>A builder for a nested block (list item, quote, table cell…), sharing the document's settings.</summary>
        private Builder Sub() => new(markdown, allText, selection);

        /// <summary>
        /// Descriptions often wrap Markdown in HTML (<c>&lt;details&gt;</c>, <c>&lt;center&gt;</c>, aligned
        /// <c>&lt;div&gt;</c>s) without the blank lines Markdown needs to see it, so it would come out as plain text
        /// with stray asterisks. For Markdown sources, the inside of such a block is read as Markdown once more.
        /// </summary>
        private IEnumerable<HtmlNode> MarkdownInside(IEnumerable<HtmlNode> nodes)
        {
            var list = nodes.ToList();
            if (!markdown || !list.Any(n => n.NodeType == HtmlNodeType.Text && n.InnerText.Trim().Length > 0)) return list;

            var raw = string.Concat(list.Select(n => n.OuterHtml));
            var lines = raw.Replace("\r\n", "\n").Split('\n');
            var indent = lines.Where(l => l.Trim().Length > 0).Select(l => l.Length - l.TrimStart().Length).DefaultIfEmpty(0).Min();
            // Dedent, and pull HTML tags to the margin so indented markup can't turn into a code block.
            var text = string.Join("\n", lines.Select(l => l.Length >= indent ? l[indent..] : l.TrimStart())
                .Select(l => l.TrimStart().StartsWith('<') ? l.TrimStart() : l));
            var doc = new HtmlDocument();
            doc.LoadHtml(Markdig.Markdown.ToHtml(text, Pipeline));
            return doc.DocumentNode.ChildNodes.ToList();
        }

        public void Blocks(IEnumerable<HtmlNode> nodes, Panel target, HorizontalAlignment align)
        {
            var (prevText, prevRow, prevTarget, prevAlign) = (_text, _imageRow, _target, _align);
            _text = null;
            _imageRow = null;
            _target = target;
            _align = align;

            foreach (var node in nodes) Node(node, Style.Plain);
            Flush();

            (_text, _imageRow, _target, _align) = (prevText, prevRow, prevTarget, prevAlign);
        }

        private record struct Style(bool Bold = false, bool Italic = false, bool Underline = false, bool Strike = false,
            bool Code = false, string? Link = null, double Size = 14)
        {
            // Not `new Style()`: on a record struct that skips the defaults above and gives a font size of 0.
            public static readonly Style Plain = new(Size: 14);
        }

        private void Node(HtmlNode node, Style style)
        {
            switch (node.NodeType)
            {
                case HtmlNodeType.Comment:
                    return;
                case HtmlNodeType.Text:
                    Text(WebUtility.HtmlDecode(node.InnerText), style);
                    return;
                case HtmlNodeType.Document:
                    foreach (var child in node.ChildNodes) Node(child, style);
                    return;
            }

            var tag = node.Name.ToLowerInvariant();
            switch (tag)
            {
                case "script" or "style" or "head" or "title" or "meta" or "link" or "noscript":
                    return;
                case "br":
                    if (_text is { Length: > 0 }) _text.AddRun(new Run("\n"));
                    _afterBreak = true;
                    return;
                case "img":
                    Image(node, style.Link);
                    return;
                case "b" or "strong":
                    Children(node, style with { Bold = true });
                    return;
                case "i" or "em":
                    Children(node, style with { Italic = true });
                    return;
                case "u" or "ins":
                    Children(node, style with { Underline = true });
                    return;
                case "s" or "del" or "strike":
                    Children(node, style with { Strike = true });
                    return;
                case "code" or "kbd" or "samp":
                    Children(node, style with { Code = true });
                    return;
                case "a":
                    var href = node.GetAttributeValue("href", "");
                    Children(node, style with { Link = IsWebLink(href) ? href : style.Link });
                    return;
                case "sup" or "sub" or "small":
                    Children(node, style with { Size = Math.Max(11, style.Size - 2) });
                    return;
            }

            if (!BlockTags.Contains(tag))
            {
                Children(node, style); // span, font, label, ... behave like plain text
                return;
            }

            Flush();
            switch (tag)
            {
                case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                    var size = tag switch { "h1" => 22, "h2" => 19, "h3" => 16.5, _ => 15 };
                    var heading = NewText(size);
                    heading.FontWeight = FontWeight.SemiBold;
                    heading.Margin = new Thickness(0, tag is "h1" or "h2" ? 10 : 4, 0, 0);
                    _text = heading;
                    Children(node, style with { Size = size, Bold = true });
                    Flush();
                    return;
                case "hr":
                    Add(new SquircleBorder { Classes = { "divider" }, Margin = new Thickness(0, 4) });
                    return;
                case "ul" or "ol":
                    List(node, ordered: tag == "ol");
                    return;
                case "li":
                    // A stray <li> outside a list: render as a bullet line.
                    List(node.ParentNode, ordered: false, single: node);
                    return;
                case "blockquote":
                    var quote = new StackPanel { Spacing = 8 };
                    Sub().Blocks(node.ChildNodes, quote, HorizontalAlignment.Left);
                    Add(new SquircleBorder
                    {
                        BorderBrush = Brush("ModalAccentBrush"),
                        BorderThickness = new Thickness(3, 0, 0, 0),
                        Background = Brush("ModalSubtleFillBrush"),
                        CornerRadius = new CornerRadius(0, 8, 8, 0),
                        Padding = new Thickness(16, 8),
                        Child = quote,
                    });
                    return;
                case "pre":
                    Add(CodeBlock(node.InnerText));
                    return;
                case "table":
                    Table(node);
                    return;
                case "details":
                    Details(node);
                    return;
                case "iframe":
                    Video(node);
                    return;
                case "center":
                    Nested(node, HorizontalAlignment.Center);
                    return;
                default:
                    Nested(node, AlignmentOf(node) ?? _align);
                    return;
            }
        }

        private void Children(HtmlNode node, Style style)
        {
            foreach (var child in node.ChildNodes) Node(child, style);
        }

        /// <summary>A block whose children may use a different alignment (center, align="center").</summary>
        private void Nested(HtmlNode node, HorizontalAlignment align)
        {
            var children = node.Name is "div" or "center" ? MarkdownInside(node.ChildNodes) : node.ChildNodes;
            if (align == _align)
            {
                foreach (var child in children) Node(child, Style.Plain);
                Flush();
                return;
            }
            var panel = new StackPanel { Spacing = 16, HorizontalAlignment = HorizontalAlignment.Stretch };
            Sub().Blocks(children, panel, align);
            if (panel.Children.Count > 0) Add(panel);
        }

        private static HorizontalAlignment? AlignmentOf(HtmlNode node)
        {
            var align = node.GetAttributeValue("align", "").ToLowerInvariant();
            var css = node.GetAttributeValue("style", "").ToLowerInvariant();
            if (align == "center" || css.Contains("text-align:center") || css.Contains("text-align: center")) return HorizontalAlignment.Center;
            if (align == "right" || css.Contains("text-align:right") || css.Contains("text-align: right")) return HorizontalAlignment.Right;
            return null;
        }

        // ------------------------------------------------------------ text

        /// <summary>A line was just broken: the space the next text starts with isn't shown, as in a browser.</summary>
        private bool _afterBreak;

        private void Text(string text, Style style)
        {
            text = Whitespace().Replace(text, " ");
            if (_afterBreak) text = text.TrimStart();
            if (text.Length == 0) return;
            _afterBreak = false;
            if (_text is null)
            {
                text = text.TrimStart();
                if (text.Length == 0) return;
                FlushImages();
                _text = NewText(style.Size);
            }

            var run = new Run(text)
            {
                FontWeight = style.Bold ? FontWeight.SemiBold : FontWeight.Normal,
                FontStyle = style.Italic ? FontStyle.Italic : FontStyle.Normal,
            };
            if (style.Size != 14) run.FontSize = style.Size;
            if (style.Code)
            {
                run.FontFamily = new FontFamily("Cascadia Mono, Consolas, Menlo, monospace");
                run.FontSize = Math.Max(11, style.Size - 1.5);
                run.Background = Brush("ModalSubtleFillHoverBrush");
            }
            var decorations = new TextDecorationCollection();
            if (style.Underline || style.Link is not null) decorations.AddRange(TextDecorations.Underline);
            if (style.Strike) decorations.AddRange(TextDecorations.Strikethrough);
            if (decorations.Count > 0) run.TextDecorations = decorations;

            if (style.Link is { } url)
            {
                run.Foreground = Brush("ModalAccentTextBrush");
                _text.AddLink(run, url);
            }
            else
            {
                _text.AddRun(run);
            }
        }

        private RichTextBlock NewText(double size)
        {
            var text = new RichTextBlock
            {
                FontSize = size,
                LineHeight = size * 1.5,
                Foreground = size > 14.5 ? Brush("ModalTextBrush") : Brush("ModalTextSecondaryBrush"),
                SelectionBrush = Brush("ModalSelectionBrush"),
                AllText = allText,
                TextAlignment = _align switch
                {
                    HorizontalAlignment.Center => TextAlignment.Center,
                    HorizontalAlignment.Right => TextAlignment.Right,
                    _ => TextAlignment.Left,
                },
            };
            selection.Register(text);
            return text;
        }

        // ------------------------------------------------------------ images

        private void Image(HtmlNode node, string? link)
        {
            var src = node.GetAttributeValue("src", "");
            if (!IsWebLink(src)) return;
            // Shield badges are SVG; they can't be shown, so skip them instead of leaving empty boxes.
            if (src.Contains("shields.io", StringComparison.OrdinalIgnoreCase) || src.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)) return;

            FlushText();
            // A picture's width and height attributes say how big it may be and its shape, never a fixed size: CurseForge
            // writes every picture's full pixel size into its HTML (width="2048" height="918" for a banner), which as a
            // fixed size would run far past a narrow column and leave a tall empty box. The picture fits the width it
            // has, up to the size it asks for, and keeps its own proportions.
            var width = ParseSize(node.GetAttributeValue("width", ""));
            var height = ParseSize(node.GetAttributeValue("height", ""));
            var largest = Math.Min(width ?? 860, 860);
            var image = new Image
            {
                Stretch = Stretch.Uniform,
                StretchDirection = StretchDirection.DownOnly,
                MaxWidth = largest,
                MaxHeight = width is null ? height ?? 600 : double.PositiveInfinity,
                HorizontalAlignment = _align,
            };
            RemoteImage.SetDecodeWidth(image, (int)Math.Min(1200, Math.Max(64, width ?? 900)));

            // Squircle corners (scaled down for small pictures) and a skeleton in the picture's shape while it loads.
            var skeleton = new AspectBox
            {
                Ratio = width is { } w && height is { } h ? w / h : 16.0 / 9,
                MaxWidth = width is null ? 360 : largest,
                Children = { new Skeleton { CornerRadius = new CornerRadius(12) } },
            };
            var frame = new SquircleBorder
            {
                CornerRadius = new CornerRadius(12),
                ClipToBounds = true,
                HorizontalAlignment = _align,
                Child = new Panel { Children = { skeleton, image } },
            };
            image.PropertyChanged += (_, e) =>
            {
                if (e.Property != RemoteImage.IsLoadedProperty || !RemoteImage.GetIsLoaded(image)) return;
                skeleton.IsVisible = false;
                if (image.Source is { } source) frame.CornerRadius = new CornerRadius(Math.Clamp(source.Size.Height / 8, 2, 12));
                // One that couldn't be loaded (gone, or a format that can't be shown) leaves no empty box behind.
                else if (RemoteImage.GetUrl(image) is not null) frame.IsVisible = false;
            };
            RemoteImage.SetUrl(image, src);

            Control element = frame;
            if (link is not null)
            {
                var button = new Button
                {
                    Classes = { "ghost" },
                    Padding = new Thickness(0),
                    Content = frame,
                    HorizontalAlignment = _align,
                };
                ToolTip.SetTip(button, link);
                button.Click += (_, _) => RichTextBlock.OpenLink?.Invoke(link);
                element = button;
            }

            _imageRow ??= new WrapPanel { ItemSpacing = 8, LineSpacing = 8, HorizontalAlignment = _align };
            _imageRow.Children.Add(element);
        }

        private static double? ParseSize(string value)
        {
            var m = Regex.Match(value, @"^\s*(\d+(?:\.\d+)?)\s*(px)?\s*$");
            return m.Success && double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var v) && v > 0 ? v : null;
        }

        // ------------------------------------------------------------ blocks

        private void List(HtmlNode list, bool ordered, HtmlNode? single = null)
        {
            var panel = new StackPanel { Spacing = 8 };
            var number = 1;
            var items = single is not null ? new[] { single } : list.ChildNodes.Where(n => n.Name.Equals("li", StringComparison.OrdinalIgnoreCase));
            foreach (var li in items)
            {
                var content = new StackPanel { Spacing = 8 };
                Sub().Blocks(li.ChildNodes, content, HorizontalAlignment.Left);
                var marker = new TextBlock
                {
                    Text = ordered ? $"{number++}." : "•",
                    Foreground = Brush("ModalAccentTextBrush"),
                    FontWeight = FontWeight.SemiBold,
                    MinWidth = ordered ? 22 : 14,
                    Margin = new Thickness(0, 0, 8, 0),
                    LineHeight = 21,
                };
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
                row.Children.Add(marker);
                Grid.SetColumn(content, 1);
                row.Children.Add(content);
                panel.Children.Add(row);
            }
            if (panel.Children.Count > 0) Add(panel);
        }

        private Control CodeBlock(string code)
        {
            // Part of the description's selection like any paragraph, but kept on its lines.
            var text = new RichTextBlock
            {
                FontFamily = new FontFamily("Cascadia Mono, Consolas, Menlo, monospace"),
                FontSize = 12.5,
                // The box is dark in the light theme as well, like the game's log: so is its text's colour the log's
                Foreground = new SolidColorBrush(Color.Parse("#C9D4DF")),
                SelectionBrush = Brush("ModalSelectionBrush"),
                TextWrapping = TextWrapping.NoWrap,
                AllText = allText,
                // The box's padding, inside what scrolls: the scroll bar runs along the box's edge, not over the code
                Margin = new Thickness(16),
            };
            text.AddRun(new Run(WebUtility.HtmlDecode(code).TrimEnd('\n', '\r')));
            selection.Register(text);
            return new SquircleBorder
            {
                Background = Brush("ModalConsoleBrush"),
                CornerRadius = new CornerRadius(10),
                ClipToBounds = true,
                Child = new ScrollViewer
                {
                    HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                    VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                    Content = text,
                },
            };
        }

        private void Table(HtmlNode table)
        {
            var rows = table.Descendants("tr").ToList();
            if (rows.Count == 0) return;
            var columns = rows.Max(r => r.ChildNodes.Count(c => c.Name is "td" or "th"));
            if (columns == 0) return;

            var grid = new Grid();
            for (var c = 0; c < columns; c++) grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            for (var r = 0; r < rows.Count; r++)
            {
                grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                var col = 0;
                foreach (var cell in rows[r].ChildNodes.Where(c => c.Name is "td" or "th"))
                {
                    var content = new StackPanel { Spacing = 8 };
                    Sub().Blocks(cell.ChildNodes, content, HorizontalAlignment.Left);
                    var border = new SquircleBorder
                    {
                        Padding = new Thickness(16, 8),
                        BorderBrush = Brush("ModalBorderBrush"),
                        BorderThickness = new Thickness(0, 0, 0, r == rows.Count - 1 ? 0 : 1),
                        Background = cell.Name == "th" ? Brush("ModalSubtleFillBrush") : null,
                        Child = content,
                    };
                    Grid.SetRow(border, r);
                    Grid.SetColumn(border, col++);
                    grid.Children.Add(border);
                }
            }
            var scroller = new ScrollViewer
            {
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                Content = grid,
            };
            // Too wide for the page: room under the last row for the scroll bar, instead of the bar over the row
            scroller.PropertyChanged += (_, e) =>
            {
                if (e.Property == ScrollViewer.ExtentProperty || e.Property == ScrollViewer.ViewportProperty)
                    grid.Margin = new Thickness(0, 0, 0, scroller.Extent.Width > scroller.Viewport.Width + 0.5 ? 16 : 0);
            };
            Add(new SquircleBorder
            {
                BorderBrush = Brush("ModalBorderBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                ClipToBounds = true,
                HorizontalAlignment = HorizontalAlignment.Left,
                Child = scroller,
            });
        }

        /// <summary>A collapsible section, with everything Markdown allows inside it (see <see cref="Collapsible"/>).</summary>
        private void Details(HtmlNode node)
        {
            var summary = node.ChildNodes.FirstOrDefault(n => n.Name.Equals("summary", StringComparison.OrdinalIgnoreCase));
            var body = new StackPanel { Spacing = 16 };
            Sub().Blocks(MarkdownInside(node.ChildNodes.Where(n => n != summary)), body, HorizontalAlignment.Left);
            var title = Whitespace().Replace(WebUtility.HtmlDecode(summary?.InnerText ?? "Details"), " ").Trim();
            Add(new Collapsible(title.Length > 0 ? title : "Details", body) { HorizontalAlignment = HorizontalAlignment.Stretch });
        }

        /// <summary>An embedded video player (see <see cref="VideoEmbed"/>).</summary>
        private void Video(HtmlNode node)
        {
            var title = WebUtility.HtmlDecode(node.GetAttributeValue("title", ""));
            if (VideoEmbed.FromIframe(node.GetAttributeValue("src", ""), title) is not { } embed) return;
            embed.HorizontalAlignment = _align == HorizontalAlignment.Left ? HorizontalAlignment.Stretch : _align;
            Add(embed);
        }

        // ------------------------------------------------------------ plumbing

        private void Add(Control control)
        {
            FlushText();
            FlushImages();
            _target!.Children.Add(control);
        }

        private void Flush()
        {
            FlushText();
            FlushImages();
        }

        private void FlushText()
        {
            var text = _text;
            _text = null;
            if (text is null || text.Length == 0) return;
            // Drop trailing spaces / line breaks.
            while (text.Inlines!.LastOrDefault() is Run { Text: { } t } last && string.IsNullOrWhiteSpace(t))
                text.Inlines.Remove(last);
            if (text.Inlines.Count == 0) return;
            FlushImages();
            _target!.Children.Add(text);
        }

        private void FlushImages()
        {
            var row = _imageRow;
            _imageRow = null;
            if (row is null || row.Children.Count == 0) return;
            _target!.Children.Add(row.Children.Count == 1 ? Detach(row) : row);
        }

        private static Control Detach(WrapPanel row)
        {
            var only = row.Children[0];
            row.Children.Clear();
            return only;
        }

        private static IBrush? Brush(string key)
            => Application.Current?.TryGetResource(key, Application.Current.ActualThemeVariant, out var value) == true ? value as IBrush : null;

        private static bool IsWebLink(string url)
            => url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
