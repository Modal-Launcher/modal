using System.Globalization;
using System.Text;

namespace Modal.Core.Files;

/// <summary>
/// A YAML config file (a server's bukkit.yml, a plugin's or mod's config) read so its settings can be shown as switches
/// and fields, and written back changing only what was edited: each value is replaced where it stands, so comments,
/// blank lines, spacing, key order and quoting all stay exactly as they were.
/// <para>
/// It understands what configs are made of: nested keys, plain values (true/false, numbers, text, quoted or not) and
/// lists of plain values. Anything fancier (multi-line blocks, lists of maps, anchors, inline maps) is shown as-is to be
/// edited as text, and left untouched otherwise.
/// </para>
/// </summary>
public sealed class YamlConfig : IConfigDocument
{
    private readonly List<string> _lines;
    private readonly string _newline;
    private readonly bool _endsWithNewline;

    public IReadOnlyList<ConfigEntry> Entries { get; }

    private YamlConfig(List<string> lines, string newline, bool endsWithNewline, List<ConfigEntry> entries)
    {
        _lines = lines;
        _newline = newline;
        _endsWithNewline = endsWithNewline;
        Entries = entries;
    }

    IConfigDocument IConfigDocument.SetValue(ConfigEntry entry, string value)
    {
        SetValue(entry, value);
        return this;
    }

    IConfigDocument IConfigDocument.SetList(ConfigEntry entry, IReadOnlyList<string> values) => SetList(entry, values);

    public string ToText()
    {
        var text = string.Join(_newline, _lines);
        return _endsWithNewline ? text + _newline : text;
    }

    // ------------------------------------------------------------ reading

    public static YamlConfig Parse(string text)
    {
        var newline = text.Contains("\r\n") ? "\r\n" : "\n";
        var endsWithNewline = text.EndsWith('\n');
        var body = endsWithNewline ? text[..^(text.EndsWith("\r\n") ? 2 : 1)] : text;
        var lines = body.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        if (text.Length == 0) lines.Clear();

        var entries = new List<ConfigEntry>();
        var stack = new List<ConfigEntry>(); // the keys the current line sits under
        var comments = new List<string>();
        var blockIndent = -1; // inside a | or > block: its lines are text, not keys
        ConfigEntry? going = null; // what the last line's value belongs to: text can go on on the next, deeper line
        var goingIndent = 0;

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var trimmed = line.TrimStart(' ');
            var indent = line.Length - trimmed.Length;

            if (blockIndent >= 0)
            {
                if (trimmed.Length == 0 || indent > blockIndent) continue;
                blockIndent = -1;
            }
            if (trimmed.Length == 0)
            {
                comments.Clear(); // a blank line ends a comment that belongs to what follows it
                continue;
            }
            if (trimmed.StartsWith('#'))
            {
                var c = trimmed.TrimStart('#').Trim();
                if (c.Length > 0 && !c.All(ch => ch is '-' or '=' or '#' or '*')) comments.Add(c); // not a ruler
                continue;
            }
            if (trimmed.StartsWith("---") || trimmed.StartsWith("...") || trimmed.StartsWith('%') || trimmed.StartsWith('\t'))
            {
                comments.Clear();
                continue;
            }

            // Inside something taken as a whole (a list of groups): its lines are part of it, not settings of their own.
            if (stack.Count > 0 && stack[^1].Type == ConfigEntryType.Raw && (indent > stack[^1].Indent || (indent == stack[^1].Indent && trimmed.StartsWith('-'))))
            {
                comments.Clear();
                continue;
            }

            // A list item: "- value", under the key above (which may sit at the same indent).
            if (trimmed == "-" || trimmed.StartsWith("- "))
            {
                while (stack.Count > 0 && stack[^1].Indent > indent) stack.RemoveAt(stack.Count - 1);
                comments.Clear();
                going = null;
                if (stack.Count == 0) continue;
                var owner = stack[^1];
                if (owner.Type == ConfigEntryType.Raw) continue;
                if (owner.Type == ConfigEntryType.Section && owner._items.Count == 0 && !entries.Any(e => e.Path.StartsWith(owner.Path + ".")))
                    owner.Type = ConfigEntryType.List;
                if (owner.Type != ConfigEntryType.List)
                    continue;
                var itemStart = indent + 1 + (trimmed.Length > 1 ? 1 : 0);
                var itemText = line[itemStart..];
                var (raw, rawEnd) = SplitComment(itemText);
                if (raw.Length == 0 || LooksLikeMap(raw) || GoesOn(raw) || raw.StartsWith('[') || raw.StartsWith('{') || raw.StartsWith('|') || raw.StartsWith('>'))
                {
                    owner.Type = ConfigEntryType.Raw; // a list of maps (or nested lists): beyond a simple list
                    owner.RawValue = "(a list of groups)";
                    continue;
                }
                var (value, quote) = Unquote(raw);
                if (value.Contains('\n') || value.Contains('\r'))
                {
                    owner.Type = ConfigEntryType.Raw; // edited one item a line, it would come apart
                    owner.RawValue = "(several lines of text)";
                    continue;
                }
                (going, goingIndent) = (owner, indent);
                owner._items.Add(new ConfigListItem
                {
                    Line = i, Value = value, Quote = quote, ValueStart = itemStart, ValueEnd = itemStart + rawEnd,
                });
                continue;
            }

            // A key.
            if (!TryKey(trimmed, out var key, out var afterColon))
            {
                comments.Clear();
                if (going is not null && indent > goingIndent)
                {
                    going.Type = ConfigEntryType.Raw; // only its first line would be changed, and the rest left behind it
                    going.RawValue = "(several lines of text)";
                }
                continue;
            }
            going = null;
            while (stack.Count > 0 && stack[^1].Indent >= indent) stack.RemoveAt(stack.Count - 1);
            var parentPath = stack.Count > 0 ? stack[^1].Path + "." : "";
            var rest = trimmed[afterColon..];
            var leading = rest.Length - rest.TrimStart(' ').Length;
            var valueStart = indent + afterColon + leading;
            var (valueRaw, valueEnd) = SplitComment(line[valueStart..]);
            var inlineComment = line.Length > valueStart + valueEnd ? line[(valueStart + valueEnd)..].Trim().TrimStart('#').Trim() : "";
            if (inlineComment.Length > 0) comments.Add(inlineComment);

            var entry = new ConfigEntry
            {
                Key = key,
                Path = parentPath + key,
                Depth = stack.Count,
                Comment = comments.Count > 0 ? string.Join(" ", comments) : null,
                Line = i,
                Indent = indent,
                ValueStart = valueStart,
                ValueEnd = valueStart + valueEnd,
                RawValue = valueRaw,
            };
            comments.Clear();
            entries.Add(entry);

            if (valueRaw.Length == 0)
            {
                entry.Type = ConfigEntryType.Section; // keys follow (or list items: it turns into a List then)
                stack.Add(entry);
            }
            else if (valueRaw.StartsWith('|') || valueRaw.StartsWith('>'))
            {
                entry.Type = ConfigEntryType.Raw;
                entry.RawValue = "(several lines of text)";
                blockIndent = indent;
            }
            else if (valueRaw.StartsWith('[') && valueRaw.EndsWith(']') && !valueRaw[1..^1].Any(c => c is '[' or ']' or '{' or '}'))
            {
                entry.Type = ConfigEntryType.List;
                entry.InlineList = true;
                foreach (var part in SplitInline(valueRaw[1..^1]))
                {
                    var (value, quote) = Unquote(part.Trim());
                    if (value.Length > 0 || quote != '\0') entry._items.Add(new ConfigListItem { Line = i, Value = value, Quote = quote, Raw = part.Trim() });
                }
                if (entry._items.Any(item => item.Value.Contains('\n') || item.Value.Contains('\r'))) entry.Type = ConfigEntryType.Raw; // (as above)
            }
            else if (valueRaw[0] is '[' or '{' or '&' or '*' or '!' || GoesOn(valueRaw))
            {
                entry.Type = ConfigEntryType.Raw; // an inline map, an anchor or tag, a quote that goes on to the next line
                if (valueRaw[0] is not ('&' or '!')) stack.Add(entry); // the deeper lines after it are its own
            }
            else
            {
                entry.Type = ConfigEntryType.Value;
                var (value, quote) = Unquote(valueRaw);
                entry.Value = value;
                entry.Quote = quote;
                entry.Kind = quote != '\0' ? ConfigValueKind.Text : KindOf(value);
                if (entry.Kind == ConfigValueKind.Null) entry.Value = ""; // "~" or "null" shows as an empty field
                if (quote == '\0') (going, goingIndent) = (entry, indent);
            }
        }

        // "key:" with nothing under it is an empty value (null), not a heading.
        foreach (var entry in entries.Where(e => e.Type == ConfigEntryType.Section && IsEmpty(lines, e)))
        {
            entry.Type = ConfigEntryType.Value;
            entry.Kind = ConfigValueKind.Null;
        }
        return new YamlConfig(lines, newline, endsWithNewline, entries);
    }

    /// <summary>Whether nothing belongs under a "key:" line: the next line that says anything is no deeper (and not its list).</summary>
    private static bool IsEmpty(List<string> lines, ConfigEntry entry)
    {
        for (var j = entry.Line + 1; j < lines.Count; j++)
        {
            var trimmed = lines[j].TrimStart(' ');
            if (trimmed.Length == 0 || trimmed.StartsWith('#')) continue;
            var indent = lines[j].Length - trimmed.Length;
            return indent < entry.Indent || (indent == entry.Indent && !(trimmed == "-" || trimmed.StartsWith("- ")));
        }
        return true;
    }

    private static ConfigValueKind KindOf(string plain)
    {
        if (plain is "~" or "null" or "Null" or "NULL") return ConfigValueKind.Null;
        if (plain.Equals("true", StringComparison.OrdinalIgnoreCase) || plain.Equals("false", StringComparison.OrdinalIgnoreCase))
            return ConfigValueKind.Bool;
        if (long.TryParse(plain, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _)) return ConfigValueKind.Integer;
        if (plain.Any(char.IsDigit) && !plain.StartsWith('.') && !plain.EndsWith('.')
            && double.TryParse(plain, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            return ConfigValueKind.Number;
        return ConfigValueKind.Text;
    }

    /// <summary>"key: ...", "'quoted key': ...". Not "- item", "http://x" or text that merely contains a colon.</summary>
    private static bool TryKey(string trimmed, out string key, out int afterColon)
    {
        key = "";
        afterColon = 0;
        if (trimmed[0] is '"' or '\'')
        {
            var close = trimmed.IndexOf(trimmed[0], 1);
            if (close < 0 || close + 1 >= trimmed.Length || trimmed[close + 1] != ':') return false;
            key = trimmed[1..close];
            afterColon = close + 2;
            return afterColon == trimmed.Length || trimmed[afterColon] == ' ';
        }
        for (var i = 0; i < trimmed.Length; i++)
        {
            if (trimmed[i] == '#' && i > 0 && trimmed[i - 1] == ' ') return false;
            if (trimmed[i] != ':' || (i + 1 < trimmed.Length && trimmed[i + 1] != ' ')) continue;
            key = trimmed[..i].TrimEnd();
            afterColon = i + 1;
            return key.Length > 0;
        }
        return false;
    }

    private static bool LooksLikeMap(string item)
    {
        if (item[0] is '"' or '\'') return false;
        return TryKey(item, out _, out _);
    }

    /// <summary>The value part of the rest of a line (before a " #" comment that isn't in quotes), and where it ends.</summary>
    private static (string Value, int End) SplitComment(string rest)
    {
        var quote = '\0';
        for (var i = 0; i < rest.Length; i++)
        {
            var c = rest[i];
            if (quote != '\0')
            {
                // In YAML a backslash escapes the next character in "...", and '' is an escaped quote in '...'.
                if (quote == '"' && c == '\\' && i + 1 < rest.Length) { i++; continue; }
                if (c == quote)
                {
                    if (quote == '\'' && i + 1 < rest.Length && rest[i + 1] == '\'') { i++; continue; }
                    quote = '\0';
                }
                continue;
            }
            if ((c is '"' or '\'') && (i == 0 || rest[i - 1] is ' ' or '[' or ',')) quote = c;
            else if (c == '#' && (i == 0 || rest[i - 1] is ' ' or '\t'))
            {
                var value = rest[..i].TrimEnd();
                return (value, value.Length);
            }
        }
        var all = rest.TrimEnd();
        return (all, all.Length);
    }

    private static IEnumerable<string> SplitInline(string inner)
    {
        var start = 0;
        var quote = '\0';
        for (var i = 0; i < inner.Length; i++)
        {
            var c = inner[i];
            if (quote == '"' && c == '\\') { i++; continue; }
            if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
            if (c is '"' or '\'' && inner[start..i].Trim().Length == 0) quote = c; // (one inside a word is a plain letter)
            else if (c == ',')
            {
                yield return inner[start..i];
                start = i + 1;
            }
        }
        if (inner[start..].Trim().Length > 0) yield return inner[start..];
    }

    /// <summary>Whether a value starts with a quote that isn't closed on its line.</summary>
    private static bool GoesOn(string raw) => raw[0] is '"' or '\'' && Unquote(raw).Quote == '\0';

    /// <summary>A value without its quotes; Quote is '\0' when it wasn't quoted (or the quote isn't closed).</summary>
    private static (string Value, char Quote) Unquote(string raw)
    {
        if (raw.Length >= 2 && raw[0] == '"' && raw[^1] == '"' && Unescape(raw[1..^1]) is { } text)
            return (text, '"');
        if (raw.Length >= 2 && raw[0] == '\'' && raw[^1] == '\'')
            return (raw[1..^1].Replace("''", "'"), '\'');
        return (raw, '\0');
    }

    /// <summary>What's between double quotes, its escapes read (\n, \u00a7…); null when the last one escapes the quote after it.</summary>
    private static string? Unescape(string text)
    {
        if (!text.Contains('\\')) return text;
        var sb = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '\\')
            {
                sb.Append(text[i]);
                continue;
            }
            if (++i >= text.Length) return null;
            var digits = text[i] switch { 'x' => 2, 'u' => 4, 'U' => 8, _ => 0 };
            if (digits > 0)
            {
                if (i + digits < text.Length && int.TryParse(text.AsSpan(i + 1, digits), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code)
                    && (digits < 8 || Rune.IsValid(code)))
                {
                    if (digits == 8) sb.Append(new Rune(code).ToString());
                    else sb.Append((char)code);
                    i += digits;
                }
                else sb.Append('\\').Append(text[i]);
                continue;
            }
            sb.Append(text[i] switch
            {
                '0' => "\0", 'a' => "\a", 'b' => "\b", 't' or '\t' => "\t", 'n' => "\n", 'v' => "\v", 'f' => "\f", 'r' => "\r", 'e' => "\u001b",
                'N' => "\u0085", '_' => "\u00a0", 'L' => "\u2028", 'P' => "\u2029",
                '"' or '\\' or '/' or ' ' => text[i].ToString(),
                var other => "\\" + other, // not one of YAML's: as it's written
            });
        }
        return sb.ToString();
    }

    // ------------------------------------------------------------ writing

    /// <summary>Sets a value. Text keeps its quotes (or gets some when it needs them); true/false and numbers are plain.</summary>
    public void SetValue(ConfigEntry entry, string value)
    {
        if (entry.Type != ConfigEntryType.Value) throw new InvalidOperationException("Not a single value: " + entry.Path);
        var written = entry.Kind switch
        {
            ConfigValueKind.Bool => value.Equals("true", StringComparison.OrdinalIgnoreCase)
                ? (char.IsUpper(entry.Value.FirstOrDefault()) ? "True" : "true")
                : (char.IsUpper(entry.Value.FirstOrDefault()) ? "False" : "false"),
            ConfigValueKind.Integer or ConfigValueKind.Number => value.Trim(),
            ConfigValueKind.Null => value.Length == 0 ? entry.RawValue : Plain(value) ?? Quoted(value, '"'),
            _ => entry.Quote != '\0' ? Quoted(value, entry.Quote, Escapes(entry.RawValue)) : (NeedsQuotes(value) ? Quoted(value, '"') : value),
        };
        var line = _lines[entry.Line];
        if (entry.ValueStart > 0 && entry.ValueStart == entry.ValueEnd && line[entry.ValueStart - 1] == ':' && written.Length > 0)
        {
            // "key:" gets its value after a space.
            line = line[..entry.ValueStart] + " " + line[entry.ValueStart..];
            entry.ValueStart++;
            entry.ValueEnd++;
        }
        _lines[entry.Line] = line[..entry.ValueStart] + written + line[entry.ValueEnd..];
        entry.ValueEnd = entry.ValueStart + written.Length;
        entry.RawValue = written;
        entry.Value = value;
    }

    /// <summary>
    /// Replaces a list's items. A block list keeps its own indent and dash style; an inline one stays on its line.
    /// Lines after it move, so the file is read again: take the entries from what this returns.
    /// </summary>
    public YamlConfig SetList(ConfigEntry entry, IReadOnlyList<string> values)
    {
        if (entry.Type != ConfigEntryType.List) throw new InvalidOperationException("Not a list: " + entry.Path);
        var lines = new List<string>(_lines);
        var old = entry._items;
        // A number or true/false is written plain in a list that has plain ones: in quotes it would be text
        var plain = old.Any(i => i.Quote == '\0' && Plain(i.Value) is not null);
        string Item(string v, char quote, bool escaped = false) =>
            quote != '\0' ? Quoted(v, quote, escaped) : plain && Plain(v) is { } p ? p : NeedsQuotes(v) ? Quoted(v, '"') : v;
        // New ones are quoted when all the others are
        var quoteStyle = old.Count > 0 && old.All(i => i.Quote != '\0') ? old[0].Quote : '\0';
        // Only what changed is written: the others stay as they are, and so do the comments beside and between them.
        var (start, gone, added) = ConfigListItem.Difference(old, values);

        if (entry.InlineList || entry._items.Count == 0)
        {
            var line = lines[entry.Line];
            // (In a list on one line a comma ends an item, and brackets are the list's own)
            string Inline(string v, char quote, bool escaped = false) => Item(v, quote, escaped) is var item && quote == '\0' && item == v && v.IndexOfAny(new[] { ',', '[', ']', '{', '}' }) >= 0 ? Quoted(v, '"') : item;
            var written = "[" + string.Join(", ", values.Select((v, i) =>
                i < start ? old[i].Raw
                : i >= start + added ? old[i - added + gone].Raw
                : i < start + gone ? Inline(v, old[i].Quote, Escapes(old[i].Raw))
                : Inline(v, quoteStyle))) + "]";
            if (entry._items.Count == 0 && !entry.InlineList)
            {
                // "key:" with nothing under it yet: the items go on the next lines.
                var dash = new string(' ', entry.Indent + 2) + "- ";
                lines.InsertRange(entry.Line + 1, values.Select(v => dash + Item(v, quoteStyle)));
            }
            else
            {
                lines[entry.Line] = line[..entry.ValueStart] + written + line[entry.ValueEnd..];
            }
        }
        else
        {
            var prefix = lines[old[0].Line][..old[0].ValueStart]; // "  - "
            for (var i = start; i < start + Math.Min(gone, added); i++)
            {
                var line = lines[old[i].Line];
                lines[old[i].Line] = line[..old[i].ValueStart] + Item(values[i], old[i].Quote, Escapes(line[old[i].ValueStart..old[i].ValueEnd])) + line[old[i].ValueEnd..];
            }
            for (var i = start + gone - 1; i >= start + added; i--) lines.RemoveAt(old[i].Line); // (from the last: the lines before it stay where they are)
            if (added > gone)
            {
                var at = start + gone < old.Count ? old[start + gone].Line : old[^1].Line + 1;
                lines.InsertRange(at, values.Skip(start + gone).Take(added - gone).Select(v => prefix + Item(v, quoteStyle)));
            }
            if (values.Count == 0)
            {
                var line = lines[entry.Line];
                lines[entry.Line] = line[..entry.ValueStart].TrimEnd() + " []" + line[entry.ValueEnd..];
            }
        }
        var text = string.Join(_newline, lines);
        return Parse(_endsWithNewline ? text + _newline : text);
    }

    /// <summary>A value that reads as itself unquoted (a number or true/false), or null.</summary>
    private static string? Plain(string value) => KindOf(value) is ConfigValueKind.Bool or ConfigValueKind.Integer or ConfigValueKind.Number ? value : null;

    /// <summary>Text that would read as something else (or break the line) without quotes.</summary>
    private static bool NeedsQuotes(string value) =>
        value.Length == 0
        || value != value.Trim()
        || KindOf(value) != ConfigValueKind.Text
        || "-?:,[]{}#&*!|>'\"%@`".Contains(value[0])
        || value.Contains(": ")
        || value.Contains(" #")
        || value.EndsWith(':')
        || value.Any(char.IsControl);

    /// <summary>Whether text in double quotes is written with escapes for letters beyond ASCII (\u00a7): then it stays that way.</summary>
    private static bool Escapes(string raw) =>
        raw.StartsWith('"') && (raw.Contains("\\u", StringComparison.OrdinalIgnoreCase) || raw.Contains("\\x")) && raw.All(char.IsAscii);

    private static string Quoted(string value, char quote, bool ascii = false)
    {
        // (Between single quotes nothing is escaped, so a line end can't be written there)
        if (quote == '\'' && !value.Any(char.IsControl)) return "'" + value.Replace("'", "''") + "'";
        var sb = new StringBuilder(value.Length + 2).Append('"');
        foreach (var c in value)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (char.IsControl(c) || (ascii && !char.IsAscii(c))) sb.Append("\\u").Append(((int)c).ToString("x4"));
                    else sb.Append(c);
                    break;
            }
        }
        return sb.Append('"').ToString();
    }
}
