namespace Modal.Core.Files;

/// <summary>
/// A config file (JSON or YAML) read so its settings can be shown as switches and fields, and written back changing
/// only what was edited: comments, spacing, key order and quoting stay exactly as they were.
/// </summary>
public interface IConfigDocument
{
    IReadOnlyList<ConfigEntry> Entries { get; }

    string ToText();

    /// <summary>Sets a single value. Returns the document to use from now on (the same one, or the file read again).</summary>
    IConfigDocument SetValue(ConfigEntry entry, string value);

    /// <summary>Replaces a list's items. Returns the file read again: entries further down have moved.</summary>
    IConfigDocument SetList(ConfigEntry entry, IReadOnlyList<string> values);
}

public static class ConfigDocument
{
    /// <summary>Files shown as settings: JSON (with JSON5's comments and such) and YAML.</summary>
    public static bool IsSettingsFile(string name) => IsJson(name) || IsYaml(name);

    public static bool IsJson(string name) =>
        name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".json5", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".jsonc", StringComparison.OrdinalIgnoreCase);

    public static bool IsYaml(string name) =>
        name.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase);

    public static IConfigDocument Parse(string name, string text) => IsJson(name) ? JsonConfig.Parse(text) : YamlConfig.Parse(text);

    /// <summary>The RFC 8259 number grammar. Unlike double.TryParse, this rejects NaN, Infinity and bare signs.</summary>
    public static bool IsJsonNumber(string value)
    {
        if (value.Length == 0) return false;
        var i = 0;
        if (value[i] == '-') i++;
        if (i >= value.Length) return false;
        if (value[i] == '0')
        {
            i++;
        }
        else if (value[i] is >= '1' and <= '9')
        {
            while (i < value.Length && char.IsAsciiDigit(value[i])) i++;
        }
        else return false;

        if (i < value.Length && value[i] == '.')
        {
            i++;
            if (i >= value.Length || !char.IsAsciiDigit(value[i])) return false;
            while (i < value.Length && char.IsAsciiDigit(value[i])) i++;
        }
        if (i < value.Length && value[i] is 'e' or 'E')
        {
            i++;
            if (i < value.Length && value[i] is '+' or '-') i++;
            if (i >= value.Length || !char.IsAsciiDigit(value[i])) return false;
            while (i < value.Length && char.IsAsciiDigit(value[i])) i++;
        }
        return i == value.Length;
    }
}

public enum ConfigEntryType
{
    /// <summary>A key holding more keys under it.</summary>
    Section,

    /// <summary>A key with one value.</summary>
    Value,

    /// <summary>A key holding a list of plain values.</summary>
    List,

    /// <summary>Something this editor doesn't take apart (a multi-line block, a list of groups): edit it as text.</summary>
    Raw,
}

public enum ConfigValueKind
{
    Bool,
    Integer,
    Number,
    Text,
    Null,
}

/// <summary>A place in the file that can be shown as a setting.</summary>
public sealed class ConfigEntry
{
    public required string Key { get; init; }

    /// <summary>Its keys from the top, joined with dots ("chunks.auto-save-interval").</summary>
    public required string Path { get; init; }

    /// <summary>How deep it sits (0 at the top).</summary>
    public int Depth { get; init; }

    public ConfigEntryType Type { get; internal set; }

    /// <summary>The comment above it (and after it on its line), as plain text: the setting's own description, usually.</summary>
    public string? Comment { get; internal set; }

    public ConfigValueKind Kind { get; internal set; }

    /// <summary>The value as text, without its quotes.</summary>
    public string Value { get; internal set; } = "";

    /// <summary>The value as written ("Raw" entries show this).</summary>
    public string RawValue { get; internal set; } = "";

    public IReadOnlyList<string> Items => _items.Select(i => i.Value).ToList();

    // Where it is in the file (YAML: a line and columns in it; JSON: character offsets in the whole text).
    internal int Line;
    internal int Indent;
    internal char Quote;
    internal int ValueStart, ValueEnd;
    internal bool InlineList;
    internal bool ListHasComments, HasLines;
    internal readonly List<ConfigListItem> _items = new();
}

internal sealed class ConfigListItem
{
    public int Line;
    public string Value = "";
    public char Quote;
    public int ValueStart, ValueEnd;

    /// <summary>JSON: where the comma after it is, or -1.</summary>
    public int Comma = -1;

    /// <summary>YAML's lists on one line: as it's written there.</summary>
    public string Raw = "";

    /// <summary>
    /// What changed between a list's items and the ones it gets: the first <c>Start</c> stay as they're written, then
    /// <c>Old</c> of them make way for <c>New</c> new ones, and the rest stay too. (The list is typed one item a line,
    /// so spaces around one don't tell it apart.)
    /// </summary>
    public static (int Start, int Old, int New) Difference(IReadOnlyList<ConfigListItem> items, IReadOnlyList<string> values)
    {
        bool Same(ConfigListItem item, string value) => item.Value == value || item.Value.Trim() == value;
        var start = 0;
        while (start < items.Count && start < values.Count && Same(items[start], values[start])) start++;
        var end = 0;
        while (end < items.Count - start && end < values.Count - start && Same(items[^(end + 1)], values[^(end + 1)])) end++;
        return (start, items.Count - start - end, values.Count - start - end);
    }
}
