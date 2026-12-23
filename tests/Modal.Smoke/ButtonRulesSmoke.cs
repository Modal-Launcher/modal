using System.Text.RegularExpressions;

namespace Modal.Smoke;

/// <summary>
/// Checks every view against the button rules in DESIGN-GUIDELINES.md: a regular button takes its size and look from
/// its classes alone (no height, padding, font size or corner radius of its own, no sized icon), with one variant and
/// one size at most. Buttons with a look of their own (the components the guidelines list) aren't checked.
/// </summary>
public static class ButtonRulesSmoke
{
    /// <summary>The component buttons in DESIGN-GUIDELINES.md (Buttons › Components). Keep the two in step.</summary>
    public static readonly HashSet<string> Components = new(StringComparer.Ordinal)
    {
        "account", "active-filter", "bar", "big", "byline", "caption", "chip", "color-swatch", "command", "creator",
        "crumb", "file-row", "filter-chip", "filter-header", "filters-toggle", "first-picture", "glass", "like", "link",
        "look", "mark", "member", "menu-row", "microsoft", "nav", "navtip", "pick", "picker", "preset", "quick",
        "quick-color", "row", "row-host", "split-menu", "swatch", "switch-row", "tool", "version-picker",
    };

    private static readonly string[] Variants = { "accent", "quiet", "soft", "ghost", "danger" };
    private static readonly string[] Sizes = { "tiny", "small", "large" };
    private static readonly string[] OwnSizing = { "Height", "MinHeight", "Padding", "FontSize", "FontWeight", "CornerRadius" };

    private static readonly Regex OpenTag = new(@"<Button(?=[\s/>])((?:[^>""]|""[^""]*"")*?)(/?)>", RegexOptions.Singleline);
    private static readonly Regex AnyButton = new(@"<(/?)Button(?=[\s/>])((?:[^>""]|""[^""]*"")*?)(/?)>", RegexOptions.Singleline);
    private static readonly Regex SizedIcon = new(@"<ui:LucideIcon\b[^>]*\sSize=""", RegexOptions.Singleline);

    public static int Run()
    {
        var root = RepositoryRoot();
        var problems = new List<string>();
        var checkedCount = 0;
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.axaml", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                || file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")) continue;
            var text = File.ReadAllText(file);
            foreach (Match m in OpenTag.Matches(text))
            {
                var attrs = m.Groups[1].Value;
                if (Attr(attrs, "Theme") is not null || Attr(attrs, "HorizontalContentAlignment") == "Stretch") continue;
                var classes = (Attr(attrs, "Classes") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
                // Classes switched on by a binding: a component one still makes it a component, but they don't count
                // towards one variant (two bound ones can take turns)
                var bound = Regex.Matches(attrs, @"\sClasses\.([\w-]+)=").Select(c => c.Groups[1].Value).ToList();
                if (classes.Concat(bound).Any(Components.Contains)) continue;
                checkedCount++;
                var where = $"{Path.GetRelativePath(root, file)}:{text[..m.Index].Count(c => c == '\n') + 1}";
                var icon = classes.Contains("icon");

                foreach (var name in OwnSizing.Concat(icon ? new[] { "Width" } : Array.Empty<string>()))
                    if (Attr(attrs, name) is not null) problems.Add($"{where}: sets its own {name} (use a size class)");
                if (classes.Count(Variants.Contains) > 1) problems.Add($"{where}: more than one variant ({string.Join(' ', classes)})");
                if (classes.Count(Sizes.Contains) > 1) problems.Add($"{where}: more than one size ({string.Join(' ', classes)})");
                if (classes.Contains("tiny") && !icon) problems.Add($"{where}: tiny is for icon buttons only");
                if (icon && Attr(attrs, "ToolTip.Tip") is null && Attr(attrs, "controls:Spell.Tip") is null && Attr(attrs, "AutomationProperties.Name") is null)
                    problems.Add($"{where}: an icon-only button needs a tooltip that names what it does");

                if (m.Groups[2].Value.Length == 0)
                {
                    // Only the button's own content: not its menus, nor buttons inside it (checked on their own)
                    var body = OwnContent(text[m.Index..End(text, m.Index)]);
                    // Icons the button sizes: alone in it, or in its icon-and-label row
                    foreach (Match child in Regex.Matches(body, @"^\s*<Button(?=[\s/>])(?:[^>""]|""[^""]*"")*>\s*(<ui:LucideIcon\b[^>]*>)", RegexOptions.Singleline))
                        if (SizedIcon.IsMatch(child.Groups[1].Value)) problems.Add($"{where}: its icon sets a Size (the button sizes it)");
                    foreach (Match label in Regex.Matches(body, @"<StackPanel\b[^>]*Classes=""[^""]*\blabel\b[^""]*""[^>]*>(.*?)</StackPanel>", RegexOptions.Singleline))
                        if (SizedIcon.IsMatch(label.Groups[1].Value)) problems.Add($"{where}: its icon sets a Size (the button sizes it)");
                    foreach (Match row in Regex.Matches(body, @"<StackPanel\b(?![^>]*Classes=""[^""]*\blabel)[^>]*Orientation=""Horizontal""[^>]*>\s*<ui:LucideIcon\b[^>]*/>\s*<TextBlock\b[^>]*/>\s*</StackPanel>", RegexOptions.Singleline))
                        problems.Add($"{where}: an icon and a label belong in a StackPanel with Classes=\"label\"");
                }
            }
        }

        foreach (var p in problems) Console.WriteLine("  FAIL " + p);
        Console.WriteLine(problems.Count == 0
            ? $"buttons: all {checkedCount} regular buttons follow the rules"
            : $"buttons: {problems.Count} FAILED ({checkedCount} regular buttons checked)");
        return problems.Count == 0 ? 0 : 1;
    }

    private static string OwnContent(string element)
    {
        var open = OpenTag.Match(element);
        var inner = element[(open.Index + open.Length)..];
        inner = Regex.Replace(inner, @"<Button\.(Flyout|ContextFlyout|ContextMenu)>.*?</Button\.\1>", "", RegexOptions.Singleline);
        while (OpenTag.Match(inner) is { Success: true } nested)
            inner = inner[..nested.Index] + inner[Math.Min(inner.Length, nested.Groups[2].Value.Length > 0 ? nested.Index + nested.Length : nested.Index + End(inner[nested.Index..], 0))..];
        return open.Value + inner;
    }

    private static string? Attr(string attrs, string name)
    {
        var m = Regex.Match(attrs, @"\s" + Regex.Escape(name) + @"=""([^""]*)""");
        return m.Success ? m.Groups[1].Value : null;
    }

    /// <summary>Just past the &lt;/Button&gt; that closes the button opened at <paramref name="start"/>.</summary>
    private static int End(string text, int start)
    {
        var depth = 0;
        foreach (Match m in AnyButton.Matches(text, start))
        {
            if (m.Groups[1].Value == "/")
            {
                if (--depth == 0) return m.Index + m.Length;
            }
            else if (m.Groups[3].Value.Length == 0) depth++;
        }
        return text.Length;
    }

    internal static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Modal.sln"))) return dir.FullName;
        throw new InvalidOperationException("Run this from inside Modal's repository (Modal.sln wasn't found above it).");
    }
}
