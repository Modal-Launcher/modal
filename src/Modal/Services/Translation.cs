using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Documents;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Modal.Services;

/// <summary>
/// Modal in other languages (Settings › Languages). Modal is written in English; Languages/&lt;code&gt;.tsv has each of
/// its texts beside the language's own (es-ES.tsv: Spanish (Spain)…). Every TextBlock, Run and placeholder Modal shows
/// goes through here, so a text in the file is shown in the language picked, and anything else (a project's name, a
/// text not translated yet) as it is. Some languages are derived from another by tools/languages/derive.py.
/// <para>
/// A text with something in it that changes is a pattern: "Played {0}" matches "Played 3 days ago", and what's in
/// {0} ("3 days ago") is looked up too.
/// </para>
/// </summary>
public static partial class Translation
{
    /// <summary>The languages besides English, as saved in the settings: each has its file in Languages.</summary>
    private static readonly string[] Columns =
    {
        "es-ES", "es-US", "fr-FR", "fr-CA", "de-DE", "de-AT", "de-CH", "pt-PT", "pt-BR",
        "hu-HU", "nl-NL", "sv-SE", "sv-FI", "cs-CZ", "bg-BG", "sk-SK", "sl-SI",
    };

    /// <summary>The language in use ("es-ES", "fr-FR"…), or null for English.</summary>
    public static string? Current { get; private set; }

    /// <summary>Changes with the language: what was translated for an older one is looked at again.</summary>
    public static int Version { get; private set; }

    private static Dictionary<string, string> _exact = new(StringComparer.Ordinal);
    private static List<Pattern> _patterns = new();

    private sealed record Pattern(string Prefix, string Suffix, Regex Match, string Into);

    /// <summary>Whether a saved language is one of this table's (otherwise it's English).</summary>
    public static bool IsTranslated(string? setting) => setting is not null && Columns.Contains(setting);

    /// <summary>Puts the language in use (null or anything not in the table: English), and changes what's on screen.</summary>
    public static void Use(string? setting)
    {
        var language = IsTranslated(setting) ? setting : null;
        if (language == Current) return;
        Current = language;
        Load(language);
        Version++;
        if (Dispatcher.UIThread.CheckAccess()) RefreshOpenWindows();
        else Dispatcher.UIThread.Post(RefreshOpenWindows);
    }

    private static void Load(string? language)
    {
        var exact = new Dictionary<string, string>(StringComparer.Ordinal);
        var patterns = new List<Pattern>();
        if (language is not null)
        {
            const int column = 1;
            using var stream = typeof(Translation).Assembly.GetManifestResourceStream($"Modal.Languages.{language}.tsv");
            if (stream is null) return;
            using var reader = new StreamReader(stream!, Encoding.UTF8);
            while (reader.ReadLine() is { } line)
            {
                if (line.Length == 0 || line.StartsWith('#')) continue;
                var cells = line.Split('\t');
                if (cells.Length <= column || cells[column].Length == 0) continue;
                var english = cells[0];
                var into = cells[column];
                if (Placeholder().IsMatch(english)) patterns.Add(Compile(english, into));
                else exact[english] = into;
            }
        }
        _exact = exact;
        // The longest first, so "Couldn't add {0} items" is tried before "Couldn't add {0}"
        _patterns = patterns.OrderByDescending(p => p.Prefix.Length + p.Suffix.Length).ToList();
    }

    /// <summary>
    /// {0}: anything. {0:n}: a number ("3", "12.5K"). {0:t}: a text that's in the table itself (so "Search {0:t}" turns
    /// "Search mods" but leaves a project's "Search for items" alone: projects' words go through here too).
    /// </summary>
    [GeneratedRegex(@"\{(\d)(?::([nt]))?\}")]
    private static partial Regex Placeholder();

    private static Pattern Compile(string english, string into)
    {
        var regex = new StringBuilder("^");
        var at = 0;
        foreach (Match ph in Placeholder().Matches(english))
        {
            regex.Append(Regex.Escape(english[at..ph.Index]));
            var name = (ph.Groups[2].Value == "t" ? "t" : "p") + ph.Groups[1].Value;
            regex.Append(ph.Groups[2].Value == "n" ? $"(?<{name}>[0-9][0-9.,]*[KMB]?)" : $"(?<{name}>.+?)");
            at = ph.Index + ph.Length;
        }
        regex.Append(Regex.Escape(english[at..])).Append('$');
        var first = Placeholder().Match(english);
        var last = Placeholder().Matches(english)[^1];
        return new Pattern(english[..first.Index], english[(last.Index + last.Length)..],
            new Regex(regex.ToString(), RegexOptions.Singleline | RegexOptions.CultureInvariant), into);
    }

    /// <summary>The text in the language in use (as it is when it isn't in the table, or Modal is in English).</summary>
    public static string? Text(string? text)
    {
        if ((Current is null && !MacWords.IsOn) || string.IsNullOrEmpty(text) || text.Length > 400) return text;
        var shown = Current is null ? text : Translate(text, depth: 0) ?? text;
        return MacWords.IsOn ? MacWords.For(text, shown) : shown;
    }

    /// <summary>The text translated, or null when the table doesn't have it ("Mods" is known even where it's the same).</summary>
    private static string? Translate(string text, int depth)
    {
        if (_exact.TryGetValue(text, out var exact)) return exact;
        // Spaces around it (a Run of "Add ") are kept as they are
        var trimmed = text.Trim();
        if (trimmed.Length != text.Length && trimmed.Length > 0 && _exact.TryGetValue(trimmed, out var inner))
            return text[..text.IndexOf(trimmed[0])] + inner + text[(text.IndexOf(trimmed[0]) + trimmed.Length)..];
        if (depth > 6) return null;
        foreach (var p in _patterns)
        {
            if (!text.StartsWith(p.Prefix, StringComparison.Ordinal) || !text.EndsWith(p.Suffix, StringComparison.Ordinal)) continue;
            var m = p.Match.Match(text);
            if (!m.Success) continue;
            var parts = new Dictionary<string, string>();
            var fits = true;
            foreach (Group g in m.Groups)
            {
                if (!g.Success || g.Name.Length < 2 || g.Name[0] is not ('p' or 't')) continue;
                var translated = Translate(g.Value, depth + 1);
                if (g.Name[0] == 't' && translated is null) fits = false; // must be one of Modal's own texts
                parts[g.Name[1..]] = translated ?? g.Value;
            }
            if (!fits) continue;
            return Placeholder().Replace(p.Into, ph => parts.TryGetValue(ph.Groups[1].Value, out var part) ? part : ph.Value);
        }
        return null;
    }

    // ------------------------------------------------------------ on screen
    //
    // A text set on a TextBlock, Run or placeholder is kept as it was given (in English: Source) and the translation is
    // shown in its place (SetCurrentValue, so bindings and the XAML's own value stay as they are and keep working). A new
    // value from a binding is translated in turn; a change of language puts every text back through from its Source.

    private static bool _installed;

    /// <summary>
    /// What Modal itself is showing a translation on just now: that change isn't a new text. Only that one: a TextBox's
    /// placeholder passes the translation on to its template's TextBlock, which must take it as a new text (or it would
    /// keep what it was given before, and show an older language's words after a change).
    /// </summary>
    private static AvaloniaObject? _showing;

    /// <summary>The text as Modal gave it, before translating.</summary>
    private static readonly AttachedProperty<string?> SourceProperty = AvaloniaProperty.RegisterAttached<AvaloniaObject, string?>("Source", typeof(Translation));

    /// <summary>Which language a control's words were last put in (so one shown again after a change catches up).</summary>
    private static readonly AttachedProperty<int> SeenProperty = AvaloniaProperty.RegisterAttached<Control, int>("Seen", typeof(Translation));

    /// <summary>Hooks Modal's text in: once, before the first window.</summary>
    public static void Install()
    {
        if (_installed) return;
        _installed = true;
        TextBlock.TextProperty.Changed.AddClassHandler<TextBlock>((o, e) => Given(o, TextBlock.TextProperty, e.NewValue as string));
        Run.TextProperty.Changed.AddClassHandler<Run>((o, e) => Given(o, Run.TextProperty, e.NewValue as string));
        TextBox.PlaceholderTextProperty.Changed.AddClassHandler<TextBox>((o, e) => Given(o, TextBox.PlaceholderTextProperty, e.NewValue as string));
        // A page kept while another is shown misses a change: it catches up when it's shown again
        Control.LoadedEvent.AddClassHandler<Control>((control, _) =>
        {
            if (control.GetValue(SeenProperty) != Version) Refresh(control);
        }, RoutingStrategies.Direct, handledEventsToo: true);
    }

    /// <summary>A new text was set (by the XAML, a binding or code).</summary>
    private static void Given(AvaloniaObject o, StyledProperty<string?> property, string? text)
    {
        if (ReferenceEquals(_showing, o)) return;
        if (Current is null && !MacWords.IsOn)
        {
            // English: shown as given. Only a text that was translated before needs forgetting.
            if (o.IsSet(SourceProperty)) o.ClearValue(SourceProperty);
            return;
        }
        o.SetValue(SourceProperty, text);
        Show(o, property, text);
    }

    private static void Show(AvaloniaObject o, StyledProperty<string?> property, string? source)
    {
        var shown = Text(source);
        if (shown == o.GetValue(property)) return;
        var outer = _showing;
        _showing = o;
        try
        {
            o.SetCurrentValue(property, shown);
        }
        finally
        {
            _showing = outer;
        }
    }

    /// <summary>Puts a text back through from what it was given (after a change of language).</summary>
    private static void Again(AvaloniaObject o, StyledProperty<string?> property)
    {
        var source = o.IsSet(SourceProperty) ? o.GetValue(SourceProperty) : o.GetValue(property);
        if (Current is not null || MacWords.IsOn) o.SetValue(SourceProperty, source);
        else o.ClearValue(SourceProperty);
        Show(o, property, source);
    }

    private static void RefreshOpenWindows()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            foreach (var window in desktop.Windows) RefreshTree(window);
        else if (AppServices.Current?.MainWindow is { } main) RefreshTree(main);
    }

    private static void RefreshTree(Visual root)
    {
        if (root is Control control) Refresh(control);
        foreach (var child in root.GetVisualDescendants().OfType<Control>()) Refresh(child);
    }

    private static void Refresh(Control control)
    {
        control.SetValue(SeenProperty, Version);
        switch (control)
        {
            case TextBlock block:
                if (block.Inlines is { Count: > 0 } inlines)
                    foreach (var run in inlines.OfType<Run>()) Again(run, Run.TextProperty);
                else
                    Again(block, TextBlock.TextProperty);
                break;
            case TextBox box:
                Again(box, TextBox.PlaceholderTextProperty);
                break;
        }
    }
}

