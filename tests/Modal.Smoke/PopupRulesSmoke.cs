using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Modal.Smoke;

/// <summary>
/// Checks every pop-up's view against the rules in DESIGN-GUIDELINES.md (Pop-ups): its width comes from a size class,
/// its margins from "dialog-frame", and its title, X and buttons have the class that places them. None of it is set by
/// hand. Pop-ups with a layout of their own (the ones the guidelines list) are only checked for what they share.
/// </summary>
public static class PopupRulesSmoke
{
    /// <summary>The pop-ups in DESIGN-GUIDELINES.md (Pop-ups › A layout of their own). Keep the two in step.</summary>
    private static readonly HashSet<string> OwnSize = new(StringComparer.Ordinal) { "WhatsNewView" };
    private static readonly HashSet<string> OwnTitle = new(StringComparer.Ordinal) { "WhatsNewView", "LoginView" };

    /// <summary>Nothing to press at the bottom, or a button of their own there (the guidelines list them too).</summary>
    private static readonly HashSet<string> NoButtons = new(StringComparer.Ordinal) { "WhatsNewView", "ModpackVersionsView", "SandboxIntroView" };

    /// <summary>DialogButtons.Most (this project doesn't have the controls).</summary>
    private const int MostButtons = 2;

    private static readonly string[] Sizes = { "small", "large", "wide" };

    public static int Run()
    {
        var root = ButtonRulesSmoke.RepositoryRoot();
        var problems = new List<string>();
        var files = Directory.GetFiles(Path.Combine(root, "src", "Modal", "Views", "Dialogs"), "*View.axaml");
        foreach (var file in files)
        {
            var name = Path.GetFileNameWithoutExtension(file);
            var text = Regex.Replace(File.ReadAllText(file), "<!--.*?-->", m => new string('\n', m.Value.Count(c => c == '\n')), RegexOptions.Singleline);
            void Bad(int at, string what) => problems.Add($"{Path.GetRelativePath(root, file)}:{text[..at].Count(c => c == '\n') + 1}: {what}");

            var view = Tags(text, "UserControl").First();
            var classes = Classes(view.Attributes);
            if (!classes.Contains("dialog")) Bad(0, "the view needs the class \"dialog\"");
            if (Classes(view.Attributes, bound: false).Count(Sizes.Contains) > 1) Bad(0, "more than one size");
            if (!OwnSize.Contains(name))
                foreach (var own in new[] { "Width", "MaxWidth", "MinWidth", "Height", "MaxHeight", "MinHeight", "ui:DialogScroll.ShrinksTo" })
                    if (Attr(view.Attributes, own) is not null) Bad(0, $"sets its own {own} (use a size class)");

            var frames = Tags(text, @"\w+").Where(t => Classes(t.Attributes).Contains("dialog-frame")).ToList();
            if (frames.Count == 0) Bad(0, "no \"dialog-frame\" around what's in it");
            foreach (var frame in frames)
                if (Attr(frame.Attributes, "Margin") is not null || Attr(frame.Attributes, "Spacing") is not null && !Classes(frame.Attributes).Contains("picture"))
                    Bad(frame.At, "the frame sets its own margin or spacing");

            var titles = Tags(text, "TextBlock").Where(t => Classes(t.Attributes).Contains("dialog-title")).ToList();
            if (titles.Count == 0) Bad(0, "no \"dialog-title\"");
            foreach (var t in Tags(text, "TextBlock"))
            {
                var has = Classes(t.Attributes);
                if (has.Contains("h1") || has.Contains("h2")) Bad(t.At, "a page's title class in a pop-up (use \"dialog-title\")");
                if (has.Contains("big") && !OwnTitle.Contains(name)) Bad(t.At, "a big title is only for the pop-ups the guidelines name");
                if (has.Contains("dialog-title") || has.Contains("dialog-text"))
                    foreach (var own in new[] { "FontSize", "FontWeight", "LineHeight", "TextWrapping", "TextTrimming", "MaxLines", "Foreground" })
                        if (Attr(t.Attributes, own) is not null) Bad(t.At, $"a title or its text sets its own {own}");
            }

            foreach (var body in Tags(text, "ui:DialogBody"))
                foreach (var own in new[] { "Gap", "Side", "MaxHeight", "Height", "Margin" })
                    if (Attr(body.Attributes, own) is not null) Bad(body.At, $"DialogBody sets its own {own}");

            var buttons = Tags(text, "Button").ToList();
            foreach (var close in buttons.Where(b => Attr(b.Attributes, "ToolTip.Tip")?.StartsWith("Close", StringComparison.Ordinal) == true))
            {
                if (!Classes(close.Attributes).Contains("dialog-close")) Bad(close.At, "the X needs \"dialog-close\"");
                if (Attr(close.Attributes, "Margin") is not null) Bad(close.At, "the X sets its own margin");
            }
            if (classes.Contains("large") && !classes.Contains("small") || classes.Contains("wide"))
                if (!buttons.Any(b => Classes(b.Attributes).Contains("dialog-close"))) Bad(0, "a large or wide pop-up needs an X");

            // The buttons: a ui:DialogButtons with two places at most, each a button or a Panel of buttons that take turns
            foreach (var old in Tags(text, @"\w+").Where(t => Classes(t.Attributes).Overlaps(new[] { "dialog-buttons", "dialog-aside" }))) Bad(old.At, "a pop-up's buttons go in a ui:DialogButtons");
            if (!NoButtons.Contains(name) && !text.Contains("<ui:DialogButtons") && !text.Contains("dialog-answers")) Bad(0, "no ui:DialogButtons");
            foreach (var row in Tags(text, "ui:DialogButtons"))
            {
                foreach (var own in new[] { "Margin", "Width", "MaxWidth", "HorizontalAlignment" })
                    if (Attr(row.Attributes, own) is not null) Bad(row.At, $"the row of buttons sets its own {own}");
                var end = text.IndexOf("</ui:DialogButtons>", row.At, StringComparison.Ordinal);
                if (end < 0) continue; // the panel of a list of buttons (a module's pop-up)
                var places = XElement.Parse(Regex.Replace(text[row.At..end], @"(</?|\s)(\w+):", "$1$2_") + "</ui_DialogButtons>").Elements().Where(e => !e.Name.LocalName.Contains('.')).ToList();
                if (places.Count > MostButtons) Bad(row.At, $"{places.Count} buttons in the row, and {MostButtons} is the most (ones that take turns share a Panel; a third thing to do goes in the middle)");
                foreach (var place in places)
                {
                    if (place.Name.LocalName is not ("Button" or "Panel")) Bad(row.At, $"a {place.Name.LocalName} in the row of buttons");
                    if (place.Name.LocalName == "Panel" && place.Elements().Any(b => b.Name.LocalName != "Button" || b.Attribute("IsVisible") is null && b.Element("Button.IsVisible") is null))
                        Bad(row.At, "a place shared by buttons holds only buttons, each with its own IsVisible");
                }
                foreach (var b in buttons.Where(b => b.At > row.At && b.At < end))
                {
                    var has = Classes(b.Attributes);
                    if (has.Any(c => c is "small" or "large" or "tiny")) Bad(b.At, "a pop-up's buttons are medium");
                    if (has.Contains("ghost")) Bad(b.At, "a ghost button in the row (the way out is quiet)");
                    if (!has.Overlaps(new[] { "quiet", "accent", "danger" })) Bad(b.At, "a button in the row is quiet, accent or danger");
                    foreach (var own in new[] { "Width", "MinWidth", "MaxWidth", "Margin", "HorizontalAlignment" })
                        if (Attr(b.Attributes, own) is not null) Bad(b.At, $"a pop-up's button sets its own {own}");
                    if (has.Contains("danger") && Attr(b.Attributes, "IsDefault") is not null) Bad(b.At, "Enter must not press a danger button");
                }
                // The way out comes before what it's the way out of
                if (places.Count > 1 && places[1].DescendantsAndSelf("Button").Any(b => (string?)b.Attribute("Content") is "Cancel" or "Close" && (string?)b.Attribute("Classes") is "quiet")) Bad(row.At, "Cancel comes before the main button");
            }

            foreach (var notice in Regex.Matches(text, @"<ui:SquircleBorder\b[^>]*Classes=""notice.*?</ui:SquircleBorder>", RegexOptions.Singleline).Cast<Match>())
                foreach (Match own in Regex.Matches(notice.Value, @"<(?:TextBlock\b[^>]*\sFontSize|ui:LucideIcon\b[^>]*\sSize)=""", RegexOptions.Singleline))
                    Bad(notice.Index + own.Index, "text or an icon in a notice sets its own size");
        }

        // Every yes-or-no question has a picture of what it's about (Pop-ups › Pictures)
        foreach (var file in Directory.GetFiles(Path.Combine(root, "src", "Modal"), "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")) continue;
            var text = File.ReadAllText(file);
            foreach (Match call in Regex.Matches(text, @"ConfirmViewModel\.ShowAsync\("))
                if (!Arguments(text, call.Index + call.Length).Contains("picture:", StringComparison.Ordinal))
                    problems.Add($"{Path.GetRelativePath(root, file)}:{text[..call.Index].Count(c => c == '\n') + 1}: a question without a picture");
        }

        foreach (var p in problems) Console.WriteLine("  FAIL " + p);
        Console.WriteLine(problems.Count == 0 ? $"popups: all {files.Length} pop-ups follow the rules" : $"popups: {problems.Count} FAILED ({files.Length} pop-ups checked)");
        return problems.Count == 0 ? 0 : 1;
    }

    /// <summary>What's between a call's parentheses, from just after the first one.</summary>
    private static string Arguments(string text, int from)
    {
        var (at, depth) = (from, 1);
        for (; at < text.Length && depth > 0; at++) depth += text[at] switch { '(' => 1, ')' => -1, _ => 0 };
        return text[from..at];
    }

    private readonly record struct Tag(string Name, string Attributes, int At);

    private static IEnumerable<Tag> Tags(string text, string name)
        => Regex.Matches(text, $@"<({name})(?=[\s/>])((?:[^>""]|""[^""]*"")*?)/?>", RegexOptions.Singleline).Select(m => new Tag(m.Groups[1].Value, m.Groups[2].Value, m.Index));

    private static string? Attr(string attributes, string name)
        => Regex.Match(attributes, @"\s" + Regex.Escape(name) + @"=""([^""]*)""") is { Success: true } m ? m.Groups[1].Value : null;

    private static HashSet<string> Classes(string attributes, bool bound = true)
    {
        var all = (Attr(attributes, "Classes") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        if (bound) all.UnionWith(Regex.Matches(attributes, @"\sClasses\.([\w-]+)=").Select(m => m.Groups[1].Value));
        return all;
    }
}
