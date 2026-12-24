using System.Globalization;
using System.Text;

namespace Modal.Core.Import;

/// <summary>
/// Reads the settings files Prism Launcher writes: Qt's kind of .ini (quoted values, "\x" escapes, sections), and the plainer
/// one with a "name=value" a line that MultiMC wrote before it and Prism still reads. Only the settings asked for are kept:
/// the launcher's own file has keys and tokens in it too, which are none of Modal's business.
/// </summary>
internal static class QtSettings
{
    private const string Version = "ConfigVersion";

    /// <summary>The <paramref name="wanted"/> settings that are in the file's main section, by name.</summary>
    public static Dictionary<string, string> Read(string text, params string[] wanted)
    {
        text = text.TrimStart('\uFEFF');
        var names = new HashSet<string>(wanted, StringComparer.Ordinal) { Version };
        var found = ReadQt(text, names);
        // Without a version it's the older kind, whose escapes and comments are its own
        if (!found.TryGetValue(Version, out var version)) found = ReadPlain(text, names);
        else if (version == "1.1")
        {
            // Written while the two kinds were being told apart: a value with quotes of its own inside Qt's
            foreach (var (name, value) in found.ToList()) found[name] = WithoutQuotes(value);
        }
        if (!wanted.Contains(Version)) found.Remove(Version);
        return found;
    }

    // ------------------------------------------------------------ Qt's

    private static Dictionary<string, string> ReadQt(string text, HashSet<string> names)
    {
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        var inMain = true;
        foreach (var line in Lines(text))
        {
            if (line[0] == '[')
            {
                var end = line.IndexOf(']');
                var section = (end < 0 ? line[1..] : line[1..end]).Trim();
                inMain = section.Equals("General", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            var equals = line.IndexOf('=');
            if (!inMain || equals <= 0) continue;
            var name = line[..equals].Trim();
            if (names.Contains(name) && Value(line[(equals + 1)..]) is { } value) found[name] = value;
        }
        return found;
    }

    /// <summary>
    /// The file's lines, without comments and empty ones. One goes on over a line break inside quotes or after a backslash,
    /// and ends at a ";" outside quotes.
    /// </summary>
    private static IEnumerable<string> Lines(string text)
    {
        var at = 0;
        while (at < text.Length)
        {
            var start = at;
            var quoted = false;
            for (; at < text.Length; at++)
            {
                var c = text[at];
                if (c == '\\')
                {
                    // The character after it, whatever it is (a line break can be two)
                    if (++at + 1 < text.Length && (text[at], text[at + 1]) is ('\r', '\n') or ('\n', '\r')) at++;
                }
                else if (c == '"') quoted = !quoted;
                else if (!quoted && c is '\n' or '\r' or ';') break;
            }
            at = Math.Min(at, text.Length);
            var line = text[start..at].Trim();
            if (at < text.Length && text[at] == ';')
                while (at < text.Length && text[at] is not ('\n' or '\r')) at++; // the rest of it is a comment
            at++;
            if (line.Length > 0) yield return line;
        }
    }

    /// <summary>A value as it was before it was written; null for one that says it's nothing.</summary>
    private static string? Value(string raw)
    {
        var value = new StringBuilder();
        var quoted = false;
        var solid = 0; // how much of it stays when spaces at the end go: those in quotes do
        for (var i = 0; i < raw.Length; i++)
        {
            var c = raw[i];
            if (c == '"') quoted = !quoted;
            else if (c == '\\' && i + 1 < raw.Length) value.Append(Escaped(raw, ref i));
            else if (quoted || value.Length > 0 || !char.IsWhiteSpace(c)) value.Append(c);
            else continue;
            if (quoted || c == '\\' || !char.IsWhiteSpace(c)) solid = value.Length;
        }
        value.Length = Math.Min(value.Length, solid);
        var text = value.ToString();
        // A first "@" is doubled, as "@Name(…)" is how Qt writes what isn't text
        if (text.StartsWith("@@", StringComparison.Ordinal)) return text[1..];
        if (text == "@Invalid()") return null;
        foreach (var kind in new[] { "@ByteArray(", "@String(" })
            if (text.StartsWith(kind, StringComparison.Ordinal) && text.EndsWith(')')) return text[kind.Length..^1];
        return text;
    }

    /// <summary>What a backslash and what follows it stand for. <paramref name="at"/> is left on the last of it.</summary>
    private static string Escaped(string raw, ref int at)
    {
        var c = raw[++at];
        switch (c)
        {
            case 'a': return "\a";
            case 'b': return "\b";
            case 'f': return "\f";
            case 'n': return "\n";
            case 'r': return "\r";
            case 't': return "\t";
            case 'v': return "\v";
            case '\r' or '\n':
                // A line that goes on in the next one (a line break can be two characters)
                if (at + 1 < raw.Length && raw[at + 1] is '\r' or '\n' && raw[at + 1] != c) at++;
                return "";
            case 'x':
            {
                var end = at + 1;
                while (end < raw.Length && end <= at + 4 && char.IsAsciiHexDigit(raw[end])) end++;
                if (end == at + 1) return "x";
                var code = int.Parse(raw.AsSpan(at + 1, end - at - 1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                at = end - 1;
                return ((char)code).ToString();
            }
            case >= '0' and <= '7':
            {
                var code = 0;
                var end = at;
                while (end < raw.Length && end < at + 3 && raw[end] is >= '0' and <= '7') code = code * 8 + (raw[end++] - '0');
                at = end - 1;
                return ((char)code).ToString();
            }
            default: return c.ToString();
        }
    }

    // ------------------------------------------------------------ the older kind

    private static Dictionary<string, string> ReadPlain(string text, HashSet<string> names)
    {
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var full in text.Split('\n'))
        {
            var line = full[..CommentIn(full)];
            var equals = line.IndexOf('=');
            if (equals <= 0) continue;
            var name = line[..equals].Trim();
            if (!names.Contains(name)) continue;
            var value = new StringBuilder();
            var raw = line[(equals + 1)..].Trim();
            for (var i = 0; i < raw.Length; i++)
            {
                if (raw[i] != '\\' || i + 1 == raw.Length) value.Append(raw[i]);
                else value.Append(raw[++i] switch { 'n' => '\n', 't' => '\t', var c => c });
            }
            found[name] = WithoutQuotes(value.ToString());
        }
        return found;
    }

    /// <summary>Where a line's comment starts (a "#" without a backslash before it), or its end.</summary>
    private static int CommentIn(string line)
    {
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '\\') i++;
            else if (line[i] == '#') return i;
        }
        return line.Length;
    }

    /// <summary>A value put in quotes for what's in it is taken out of them again.</summary>
    private static string WithoutQuotes(string value) =>
        value.Length > 1 && value[0] == '"' && value[^1] == '"' && value.AsSpan().IndexOfAny(';', '=', ',') >= 0 ? value[1..^1] : value;
}
