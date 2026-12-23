using System.Text;
using System.Text.RegularExpressions;

namespace Modal.Services;

/// <summary>
/// Modal's texts as a Mac says them: "your Mac" for "your PC", Finder, the Trash and ⌘. MacWords.tsv has each text that
/// differs beside its Mac version, so a project's own words are never touched. The same words are changed in translations.
/// </summary>
public static class MacWords
{
    public static bool IsOn { get; set; } = OperatingSystem.IsMacOS();

    private static readonly Lazy<(Dictionary<string, string> Exact, List<(Regex Match, string Into)> Patterns)> Table = new(Load);

    /// <param name="english">The text as Modal's code has it.</param>
    /// <param name="shown">What it's about to be shown as (its translation, or the same).</param>
    public static string For(string english, string shown)
    {
        var mac = OnMac(english);
        return mac is null ? shown : shown == english ? mac : Swap(shown);
    }

    private static string? OnMac(string english)
    {
        var (exact, patterns) = Table.Value;
        if (exact.TryGetValue(english, out var mac)) return mac;
        foreach (var (match, into) in patterns)
            if (match.Match(english) is { Success: true } m)
                return Regex.Replace(into, @"\{(\d)\}", p => m.Groups["p" + p.Groups[1].Value].Value);
        return null;
    }

    /// <summary>The words that differ, in any language (their translators kept "PC" and "Ctrl").</summary>
    public static string Swap(string text)
    {
        text = Regex.Replace(text, @"Ctrl\s?\+\s?Shift\s?\+\s?", "⇧⌘");
        text = Regex.Replace(text, @"Ctrl\s?\+\s?(?=[A-Z−+](?![a-z]))", "⌘");
        text = text.Replace("Ctrl", "⌘", StringComparison.Ordinal);
        return Regex.Replace(text, @"\bPC\b", "Mac");
    }

    private static (Dictionary<string, string>, List<(Regex, string)>) Load()
    {
        var exact = new Dictionary<string, string>(StringComparer.Ordinal);
        var patterns = new List<(Regex, string)>();
        using var stream = typeof(MacWords).Assembly.GetManifestResourceStream("Modal.MacWords.tsv");
        if (stream is null) return (exact, patterns);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (reader.ReadLine() is { } line)
        {
            var cells = line.Split('\t');
            if (line.StartsWith('#') || cells.Length != 2) continue;
            if (!Regex.IsMatch(cells[0], @"\{\d\}")) { exact[cells[0]] = cells[1]; continue; }
            var pattern = Regex.Replace(Regex.Escape(cells[0]), @"\\\{(\d)}", "(?<p$1>.+?)");
            patterns.Add((new Regex("^" + pattern + "$", RegexOptions.Singleline | RegexOptions.CultureInvariant), cells[1]));
        }
        return (exact, patterns);
    }
}
