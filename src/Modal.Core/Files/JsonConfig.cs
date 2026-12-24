using System.Globalization;
using System.Text;

namespace Modal.Core.Files;

/// <summary>
/// A JSON config file (most mods' settings: Sodium, Iris, Xaero's, mod menus…) read so its settings can be shown as
/// switches and fields, and written back changing only the value that was edited: indentation, key order, spacing and
/// comments stay exactly as they were.
/// <para>
/// Reads what mods actually write, which is often looser than JSON: comments (// and /* */, taken as the descriptions of
/// the keys under them), trailing commas, unquoted keys and 'single quotes' (JSON5). Objects become headings, true/false,
/// numbers and text become fields, and arrays of plain values become lists; arrays of objects (or of arrays) are shown
/// as-is, to be edited as text.
/// </para>
/// </summary>
public sealed class JsonConfig : IConfigDocument
{
    private readonly string _text;

    public IReadOnlyList<ConfigEntry> Entries { get; }

    private JsonConfig(string text, List<ConfigEntry> entries)
    {
        _text = text;
        Entries = entries;
    }

    public string ToText() => _text;

    public static JsonConfig Parse(string text)
    {
        var parser = new Parser(text);
        try
        {
            parser.Document();
        }
        catch (FormatException)
        {
            // What was read before the mistake still shows; the rest can be fixed as text.
        }
        return new JsonConfig(text, parser.Entries);
    }

    // ------------------------------------------------------------ writing

    public IConfigDocument SetValue(ConfigEntry entry, string value)
    {
        if (entry.Type != ConfigEntryType.Value) throw new InvalidOperationException("Not a single value: " + entry.Path);
        var written = entry.Kind switch
        {
            ConfigValueKind.Bool => value.Equals("true", StringComparison.OrdinalIgnoreCase) ? "true" : "false",
            // (A field that was empty and got a number can still be typed over with text: then it's written as text.)
            ConfigValueKind.Integer or ConfigValueKind.Number => IsPlain(value.Trim()) ? value.Trim() : Quote(value, '"'),
            ConfigValueKind.Null => value.Length == 0 ? "null" : IsPlain(value) ? value : Quote(value, '"'),
            _ => Quote(value, entry.Quote == '\0' ? '"' : entry.Quote),
        };
        return Parse(_text[..entry.ValueStart] + written + _text[entry.ValueEnd..]);
    }

    public IConfigDocument SetList(ConfigEntry entry, IReadOnlyList<string> values)
    {
        if (entry.Type != ConfigEntryType.List) throw new InvalidOperationException("Not a list: " + entry.Path);
        // New items are text in quotes, unless the list holds only numbers (or true/false); one that's changed stays what it was.
        var old = entry._items;
        var plainItems = old.Count > 0 && entry.Quote == '\0';
        var quote = entry.Quote == '\0' ? '"' : entry.Quote;
        string Written(string value, ConfigListItem? was) => (was is null ? plainItems : was.Quote == '\0') && IsPlain(value)
            ? value : Quote(value, was is null or { Quote: '\0' } ? quote : was.Quote);

        var raw = _text[entry.ValueStart..entry.ValueEnd];
        if (values.Count == 0 && !entry.ListHasComments) return Parse(_text[..entry.ValueStart] + "[]" + _text[entry.ValueEnd..]);
        if (old.Count == 0)
        {
            var all = string.Join(", ", values.Select(v => Written(v, null)));
            return Parse(_text[..(entry.ValueStart + 1)] + all + (entry.ListHasComments ? _text[(entry.ValueStart + 1)..] : "]" + _text[entry.ValueEnd..]));
        }

        // Only what changed is written: the others keep their quotes, and the comments between them stay where they are.
        var (start, gone, added) = ConfigListItem.Difference(old, values);
        var edits = new List<(int From, int To, string Text)>();
        for (var i = 0; i < Math.Min(gone, added); i++)
            edits.Add((old[start + i].ValueStart, old[start + i].ValueEnd, Written(values[start + i], old[start + i])));
        if (added > gone)
        {
            var fresh = values.Skip(start + gone).Take(added - gone).Select(v => Written(v, null)).ToList();
            var at = start + gone; // before this one of the old items, or after the last
            var newline = _text.Contains("\r\n") ? "\r\n" : "\n";
            var gap = raw.Contains(", ") || old.Count < 2 ? ", " : ",";
            if (at < old.Count)
            {
                var next = old[at].ValueStart;
                var between = OwnLine(next) ? "," + newline + _text[LineStart(next)..next] : gap;
                edits.Add((next, next, string.Concat(fresh.Select(f => f + between))));
            }
            else
            {
                var last = old[^1];
                var after = last.Comma >= 0 ? last.Comma + 1 : last.ValueEnd;
                var lineEnd = LineEnd(after);
                // On a line of its own: the new ones on theirs, after what's said beside it
                if (OwnLine(last.ValueStart) && lineEnd < entry.ValueEnd - 1 && OnlyComment(after, lineEnd))
                {
                    if (last.Comma < 0) edits.Add((last.ValueEnd, last.ValueEnd, ","));
                    var indent = _text[LineStart(last.ValueStart)..last.ValueStart];
                    edits.Add((lineEnd, lineEnd, newline + string.Join("," + newline, fresh.Select(f => indent + f)) + (last.Comma >= 0 ? "," : "")));
                }
                else
                {
                    edits.Add((last.ValueEnd, last.ValueEnd, string.Concat(fresh.Select(f => gap + f))));
                }
            }
        }
        else if (gone > added)
        {
            var from = start + added;
            var to = start + gone; // these go: from "from" up to "to"
            for (var i = from; i < to; i++)
            {
                var item = old[i];
                var after = item.Comma >= 0 ? item.Comma + 1 : item.ValueEnd;
                var lineEnd = LineEnd(after);
                if (OwnLine(item.ValueStart) && lineEnd < entry.ValueEnd - 1 && OnlyComment(after, lineEnd))
                    edits.Add((LineStart(item.ValueStart), Math.Min(_text.Length, lineEnd + (_text[lineEnd] == '\r' ? 2 : 1)), "")); // its whole line, with what's said beside it
                else if (i + 1 < old.Count && !HasComment(after, old[i + 1].ValueStart))
                    edits.Add((item.ValueStart, old[i + 1].ValueStart, ""));
                else
                    edits.Add((item.ValueStart, after, ""));
            }
            // The one that's last now has no comma after it (unless the last one had): strict JSON doesn't take one
            if (to == old.Count && from > 0 && old[^1].Comma < 0 && old[from - 1] is { Comma: >= 0 } last)
            {
                if (_text.IndexOf('\n', last.Comma, old[from].ValueStart - last.Comma) < 0 && !HasComment(last.Comma, old[from].ValueStart)) edits.Add((last.Comma, old[from].ValueStart, ""));
                else edits.Add((last.Comma, last.Comma + 1, ""));
            }
        }
        var text = _text;
        edits.Reverse(); // from the end back (two at one place: the later one goes after)
        foreach (var (from, to, with) in edits.OrderByDescending(e => e.From)) text = text[..from] + with + text[to..];
        return Parse(text);
    }

    private int LineStart(int at) => _text.LastIndexOf('\n', Math.Max(0, at - 1)) + 1;

    /// <summary>Where the line <paramref name="at"/> is on ends (before its line end).</summary>
    private int LineEnd(int at)
    {
        var end = _text.IndexOf('\n', at);
        if (end < 0) return _text.Length;
        return end > at && _text[end - 1] == '\r' ? end - 1 : end;
    }

    /// <summary>Whether only spaces (or tabs) are before <paramref name="at"/> on its line.</summary>
    private bool OwnLine(int at) => _text[LineStart(at)..at].All(c => c is ' ' or '\t');

    private bool HasComment(int from, int to) => _text[from..to].Contains('/');

    /// <summary>Whether the rest of a line holds nothing, or one comment that ends with it.</summary>
    private bool OnlyComment(int from, int to)
    {
        var rest = _text[from..to].Trim();
        return rest.Length == 0 || rest.StartsWith("//") || (rest.StartsWith("/*") && rest.IndexOf("*/", 2, StringComparison.Ordinal) == rest.Length - 2);
    }

    /// <summary>A JSON number, true/false or null: written without quotes.</summary>
    private static bool IsPlain(string value) =>
        value is "true" or "false" or "null" || ConfigDocument.IsJsonNumber(value);

    private static string Quote(string value, char quote)
    {
        var sb = new StringBuilder(value.Length + 2).Append(quote);
        foreach (var c in value)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c == quote) sb.Append('\\').Append(c);
                    else if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4"));
                    else sb.Append(c);
                    break;
            }
        }
        return sb.Append(quote).ToString();
    }

    // ------------------------------------------------------------ reading

    private sealed class Parser(string text)
    {
        private int _i;
        private bool _sawComment;
        private readonly List<string> _comments = new();

        public List<ConfigEntry> Entries { get; } = new();

        public void Document()
        {
            Trivia();
            if (_i < text.Length && text[_i] == '{') Object("", 0);
            // An array or a single value at the top: nothing to show as settings.
        }

        private void Object(string prefix, int depth)
        {
            _i++; // {
            while (true)
            {
                Trivia();
                if (_i >= text.Length) throw new FormatException("The file ends inside { }.");
                if (text[_i] == '}')
                {
                    _i++;
                    _comments.Clear();
                    return;
                }
                if (text[_i] == ',')
                {
                    _i++;
                    continue;
                }
                var comment = _comments.Count > 0 ? string.Join(" ", _comments) : null;
                _comments.Clear();
                var key = Key();
                Trivia();
                if (_i >= text.Length || text[_i] != ':') throw new FormatException("A key without a value: " + key);
                _i++;
                Trivia();
                _comments.Clear(); // between the colon and the value: not the next key's
                var entry = new ConfigEntry { Key = key, Path = prefix + key, Depth = depth, Comment = comment };
                Entries.Add(entry);
                Value(entry, depth);
                TrailingComment(entry);
            }
        }

        /// <summary>A comment after the value on the same line ("speed": 2, // in blocks a second) describes it too.</summary>
        private void TrailingComment(ConfigEntry entry)
        {
            var j = _i;
            while (j < text.Length && text[j] is ' ' or '\t' or ',') j++;
            if (j + 1 >= text.Length || text[j] != '/' || text[j + 1] is not ('/' or '*')) return;
            _i = j;
            var before = _comments.Count;
            Comment();
            var said = string.Join(" ", _comments.Skip(before));
            _comments.RemoveRange(before, _comments.Count - before);
            if (said.Length > 0) entry.Comment = entry.Comment is null ? said : entry.Comment + " " + said;
        }

        private string Key()
        {
            if (text[_i] is '"' or '\'') return String(out _);
            var start = _i;
            while (_i < text.Length && (char.IsLetterOrDigit(text[_i]) || text[_i] is '_' or '$' or '-' or '.')) _i++;
            if (_i == start) throw new FormatException($"Unexpected '{text[_i]}'.");
            return text[start.._i];
        }

        private void Value(ConfigEntry entry, int depth)
        {
            if (_i >= text.Length) throw new FormatException("The file ends before a value.");
            var start = _i;
            entry.ValueStart = start;
            switch (text[_i])
            {
                case '{':
                    entry.Type = ConfigEntryType.Section;
                    Object(entry.Path + ".", depth + 1);
                    break;
                case '[':
                    Array(entry);
                    break;
                case '"' or '\'':
                    entry.Type = ConfigEntryType.Value;
                    entry.Kind = ConfigValueKind.Text;
                    entry.Quote = text[_i];
                    entry.Value = String(out _);
                    break;
                default:
                    var token = Literal();
                    entry.Type = ConfigEntryType.Value;
                    entry.Kind = KindOf(token) ?? ConfigValueKind.Text;
                    entry.Value = entry.Kind == ConfigValueKind.Null ? "" : token; // null shows as an empty field
                    if (KindOf(token) is null) entry.Type = ConfigEntryType.Raw; // something JSON5 allows that isn't a plain value
                    break;
            }
            entry.ValueEnd = _i;
            entry.RawValue = text[start.._i];
            if (entry.HasLines) entry.RawValue = "(several lines of text)";
            else if (entry.Type == ConfigEntryType.Raw && entry.RawValue.StartsWith('[')) entry.RawValue = entry.RawValue.Contains('{') ? "(a list of groups)" : "(lists in a list)";
        }

        /// <summary>An array of plain values becomes a list; with objects or arrays in it, it's left whole.</summary>
        private void Array(ConfigEntry entry)
        {
            _i++; // [
            _sawComment = false;
            var plain = true;
            var anyText = false;
            while (true)
            {
                Trivia();
                if (_i >= text.Length) throw new FormatException("The file ends inside [ ].");
                var c = text[_i];
                if (c == ']')
                {
                    _i++;
                    break;
                }
                if (c == ',')
                {
                    if (entry._items.Count > 0 && entry._items[^1].Comma < 0) entry._items[^1].Comma = _i;
                    _i++;
                    continue;
                }
                var itemStart = _i;
                if (c is '{' or '[')
                {
                    plain = false;
                    Skip();
                    continue;
                }
                string value;
                var quote = '\0';
                if (c is '"' or '\'')
                {
                    quote = c;
                    value = String(out _);
                    anyText = true;
                }
                else
                {
                    value = Literal();
                }
                entry._items.Add(new ConfigListItem { Value = value, Quote = quote, ValueStart = itemStart, ValueEnd = _i });
            }
            _comments.Clear();
            entry.ListHasComments = _sawComment;
            // (A list is edited one item a line: text of several lines in it would come apart)
            entry.HasLines = plain && entry._items.Any(i => i.Value.Contains('\n') || i.Value.Contains('\r'));
            if (entry.HasLines) plain = false;
            entry.Type = plain ? ConfigEntryType.List : ConfigEntryType.Raw;
            entry.Quote = anyText ? entry._items.First(i => i.Quote != '\0').Quote : '\0';
            if (!plain) entry._items.Clear();
        }

        /// <summary>Steps over a whole object or array (inside an array of groups).</summary>
        private void Skip()
        {
            var depth = 0;
            while (_i < text.Length)
            {
                var c = text[_i];
                if (c is '"' or '\'')
                {
                    String(out _);
                    continue;
                }
                if (c == '/' && _i + 1 < text.Length && text[_i + 1] is '/' or '*')
                {
                    Comment();
                    continue;
                }
                _i++;
                if (c is '{' or '[') depth++;
                else if (c is '}' or ']' && --depth == 0) return;
            }
            throw new FormatException("The file ends inside a value.");
        }

        private string Literal()
        {
            var start = _i;
            while (_i < text.Length && text[_i] is not (',' or '}' or ']' or ' ' or '\t' or '\r' or '\n' or '/')) _i++;
            if (_i == start) throw new FormatException($"Unexpected '{text[_i]}'.");
            return text[start.._i];
        }

        private static ConfigValueKind? KindOf(string token)
        {
            if (token is "true" or "false") return ConfigValueKind.Bool;
            if (token == "null") return ConfigValueKind.Null;
            if (long.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _)) return ConfigValueKind.Integer;
            if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) return ConfigValueKind.Number;
            return null;
        }

        private string String(out char quote)
        {
            quote = text[_i++];
            var sb = new StringBuilder();
            while (_i < text.Length)
            {
                var c = text[_i++];
                if (c == quote) return sb.ToString();
                if (c != '\\')
                {
                    sb.Append(c);
                    continue;
                }
                if (_i >= text.Length) break;
                var e = text[_i++];
                switch (e)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'u' when _i + 4 <= text.Length && int.TryParse(text.AsSpan(_i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code):
                        sb.Append((char)code);
                        _i += 4;
                        break;
                    case '\r' or '\n': break; // JSON5: a line continued
                    default: sb.Append(e); break;
                }
            }
            throw new FormatException("A text value isn't closed.");
        }

        /// <summary>Spaces, line ends and comments. A blank line ends a comment that belongs to what follows it.</summary>
        private void Trivia()
        {
            while (_i < text.Length)
            {
                var c = text[_i];
                if (c == '\n')
                {
                    _i++;
                    var j = _i;
                    while (j < text.Length && text[j] is ' ' or '\t' or '\r') j++;
                    if (j < text.Length && text[j] == '\n') _comments.Clear();
                }
                else if (char.IsWhiteSpace(c) || c == '﻿')
                {
                    _i++;
                }
                else if (c == '/' && _i + 1 < text.Length && text[_i + 1] is '/' or '*')
                {
                    Comment();
                }
                else
                {
                    return;
                }
            }
        }

        private void Comment()
        {
            _sawComment = true;
            if (text[_i + 1] == '/')
            {
                var end = text.IndexOf('\n', _i);
                if (end < 0) end = text.Length;
                Add(text[(_i + 2)..end]);
                _i = end;
                return;
            }
            var close = text.IndexOf("*/", _i + 2, StringComparison.Ordinal);
            if (close < 0) close = text.Length;
            foreach (var line in text[(_i + 2)..close].Split('\n')) Add(line.Trim().TrimStart('*'));
            _i = Math.Min(text.Length, close + 2);
        }

        private void Add(string comment)
        {
            var c = comment.Trim();
            if (c.Length > 0 && !c.All(ch => ch is '-' or '=' or '*' or '/')) _comments.Add(c);
        }
    }
}
