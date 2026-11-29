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
        // Items stay what they were: text in quotes, unless the list held only numbers (or true/false) and still does.
        var plainItems = entry._items.Count > 0 && entry.Quote == '\0';
        var quote = entry.Quote == '\0' ? '"' : entry.Quote;
        var items = values.Select(v => plainItems && IsPlain(v) ? v : Quote(v, quote)).ToList();

        string written;
        var raw = _text[entry.ValueStart..entry.ValueEnd];
        if (items.Count == 0)
        {
            written = "[]";
        }
        else if (raw.Contains('\n') && entry._items.Count > 0)
        {
            // One per line, indented like the first item, the bracket where it was.
            var newline = _text.Contains("\r\n") ? "\r\n" : "\n";
            var itemIndent = IndentBefore(entry._items[0].ValueStart);
            var closeIndent = IndentBefore(entry.ValueEnd - 1);
            written = "[" + newline + string.Join("," + newline, items.Select(i => itemIndent + i)) + newline + closeIndent + "]";
        }
        else
        {
            written = "[" + string.Join(raw.Contains(", ") || entry._items.Count < 2 ? ", " : ",", items) + "]";
        }
        return Parse(_text[..entry.ValueStart] + written + _text[entry.ValueEnd..]);
    }

    /// <summary>The spaces (or tabs) from the start of the line to <paramref name="at"/>, when only those are there.</summary>
    private string IndentBefore(int at)
    {
        var lineStart = _text.LastIndexOf('\n', Math.Max(0, at - 1)) + 1;
        var before = _text[lineStart..at];
        return before.All(c => c is ' ' or '\t') ? before : "";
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
            if (entry.Type == ConfigEntryType.Raw && entry.RawValue.StartsWith('[')) entry.RawValue = entry.RawValue.Contains('{') ? "(a list of groups)" : "(lists in a list)";
        }

        /// <summary>An array of plain values becomes a list; with objects or arrays in it, it's left whole.</summary>
        private void Array(ConfigEntry entry)
        {
            _i++; // [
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
