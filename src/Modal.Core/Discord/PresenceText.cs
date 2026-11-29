using System.Text;
using System.Text.RegularExpressions;

namespace Modal.Core.Discord;

/// <summary>
/// Fills in a line of Discord status text. Words in braces are replaced ({instance}, {version}, {loader}, {modpack},
/// {server}, {world}); a part in square brackets shows only when every word in it is known, so
/// "{loader} {version}[ · on {server}]" reads "Fabric 1.21.1 · on mc.example.net" on a server and "Fabric 1.21.1"
/// otherwise.
/// </summary>
public static partial class PresenceText
{
    /// <summary>The words that can be used, in the order they're offered.</summary>
    public static readonly IReadOnlyList<string> Words = new[] { "instance", "version", "loader", "modpack", "server", "world" };

    /// <summary>The word for the lines shown while you're in Modal and not playing: the screen you're on ("Discover").</summary>
    public const string ScreenWord = "screen";

    /// <summary>Discord's limits for a line.</summary>
    public const int MinLength = 2, MaxLength = 128;

    [GeneratedRegex(@"\[([^\[\]]*)\]")]
    private static partial Regex Optional();

    [GeneratedRegex(@"\{(\w+)\}")]
    private static partial Regex Word();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    /// <summary>The line with its words filled in; null when nothing is left to show (Discord wants 2 to 128 characters).</summary>
    public static string? Fill(string? template, IReadOnlyDictionary<string, string?> values)
    {
        if (string.IsNullOrWhiteSpace(template)) return null;
        string? Value(string word) => values.TryGetValue(word.ToLowerInvariant(), out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;

        var text = Optional().Replace(template, m =>
            Word().Matches(m.Groups[1].Value).All(w => !IsKnown(w.Groups[1].Value) || Value(w.Groups[1].Value) is not null)
                ? m.Groups[1].Value
                : "");
        // A word Modal doesn't know stays as typed, so a typo shows in the preview instead of vanishing.
        text = Word().Replace(text, m => IsKnown(m.Groups[1].Value) ? Value(m.Groups[1].Value) ?? "" : m.Value);
        text = Spaces().Replace(text, " ").Trim().Trim('·', '-', '|', ',', ':').Trim();

        if (text.Length < MinLength) return null;
        if (text.Length <= MaxLength) return text;
        var cut = new StringBuilder(text[..(MaxLength - 1)].TrimEnd()).Append('…');
        return cut.ToString();
    }

    private static bool IsKnown(string word) => Words.Contains(word.ToLowerInvariant()) || word.Equals(ScreenWord, StringComparison.OrdinalIgnoreCase);
}
