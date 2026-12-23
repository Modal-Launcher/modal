using System.Text.Json;

namespace Modal.Core.Modules;

/// <summary>
/// What a module shows (its page, its Discover results, a pop-up) is data, not drawing: a tree of a few kinds of part
/// (text, buttons, cards, images…) that Modal lays out with its own controls. A module can't draw anything else, can't
/// look like something other than Modal's parts, and a tree too big or too deep is cut short.
/// </summary>
public sealed class ModuleNode
{
    public const int MaxNodes = 800;
    public const int MaxDepth = 10;
    public const int MaxText = 1000;
    public const int MaxInput = 4000;

    /// <summary>The kinds of part: see <see cref="Types"/>.</summary>
    public string Type { get; init; } = "column";

    /// <summary>What it says (an input: what's typed in it, up to 4000 characters).</summary>
    public string Text { get; init; } = "";

    /// <summary>text: title, heading, body, caption, muted · button: primary, secondary, ghost, danger · input: multiline.</summary>
    public string? Style { get; init; }

    public string? Title { get; init; }

    /// <summary>A second line (section, hero, stat, item) or a value at the right (aside).</summary>
    public string? Subtitle { get; init; }
    public string? Aside { get; init; }

    /// <summary>accent, success, warning or danger.</summary>
    public string? Color { get; init; }

    /// <summary>A switch that's on, a tab that's open, a chart's bar to pick out.</summary>
    public bool Selected { get; init; }

    /// <summary>A select's choices, and which is picked.</summary>
    public IReadOnlyList<string> Choices { get; init; } = Array.Empty<string>();
    public string? Choice { get; init; }
    public string? Icon { get; init; }

    /// <summary>input: the grey hint in an empty box.</summary>
    public string? Placeholder { get; init; }

    /// <summary>button, badge in a page's header or on a row: more about it, when the pointer rests on it.</summary>
    public string? Tip { get; init; }

    public string? Url { get; init; }
    public double? Value { get; init; }
    public double? Width { get; init; }
    public double? Height { get; init; }

    /// <summary>slider, number: what it goes from, to, and by.</summary>
    public double? Min { get; init; }
    public double? Max { get; init; }
    public double? Step { get; init; }

    /// <summary>table: its columns, and each row's texts (as many as there are columns).</summary>
    public IReadOnlyList<string> Columns { get; init; } = Array.Empty<string>();
    public IReadOnlyList<IReadOnlyList<string>> Cells { get; init; } = Array.Empty<IReadOnlyList<string>>();

    /// <summary>line (in a "lines" chart): its values, left to right.</summary>
    public IReadOnlyList<double> Numbers { get; init; } = Array.Empty<double>();

    /// <summary>sortable: what a child is called when the new order is told to the module.</summary>
    public string? Id { get; init; }

    public const int MaxRows = 500;
    public const int MaxColumns = 10;
    public const int MaxPoints = 400;

    /// <summary>The module's function for a press (a button, a card), by the number its sandbox gave it.</summary>
    public int? OnPress { get; init; }

    public IReadOnlyList<string> Badges { get; init; } = Array.Empty<string>();
    public IReadOnlyList<ModuleNode> Children { get; init; } = Array.Empty<ModuleNode>();

    private static readonly HashSet<string> Types = new()
    {
        "text", "button", "row", "column", "list", "card", "image", "badge", "divider", "progress",
        "section", "grid", "hero", "stat", "ring", "chart", "bar", "tabs", "tab", "rows", "item", "notice", "empty", "switch", "select", "input",
        "number", "slider", "color", "table", "lines", "line", "sortable", "markdown", "code", "details", "spinner", "drop",
    };

    /// <summary>A tree as the sandbox wrote it (JSON); parts Modal doesn't know are left out.</summary>
    /// <param name="maxNodes">At most this many parts (a part in another screen is kept smaller than a page).</param>
    public static ModuleNode Parse(string json, int maxNodes = MaxNodes)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 64 });
        var budget = Math.Min(maxNodes, MaxNodes);
        return Read(doc.RootElement, 0, ref budget) ?? new ModuleNode();
    }

    internal static ModuleNode? Read(JsonElement e, int depth, ref int budget)
    {
        if (e.ValueKind == JsonValueKind.String) return new ModuleNode { Type = "text", Text = Clip(e.GetString()) };
        if (e.ValueKind != JsonValueKind.Object || depth > MaxDepth || budget <= 0) return null;
        var type = Str(e, "type") ?? "column";
        if (!Types.Contains(type)) return null;
        budget--;
        var cells = type == "table" ? Table(e, ref budget) : Array.Empty<IReadOnlyList<string>>();
        var children = new List<ModuleNode>();
        if (e.TryGetProperty("children", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var child in list.EnumerateArray())
                if (Read(child, depth + 1, ref budget) is { } node) children.Add(node);
        return new ModuleNode
        {
            Type = type,
            Text = Clip(Str(e, "text"), type switch { "input" => MaxInput, "markdown" or "code" => MaxLong, _ => MaxText }, trim: type is not "code"),
            Style = Str(e, "style"),
            Title = Str(e, "title") is { } t ? Clip(t, 120) : null,
            Subtitle = Str(e, "subtitle") is { } sub ? Clip(sub, 300) : null,
            Aside = Str(e, "aside") is { } aside ? Clip(aside, 60, trim: type is not ("slider" or "lines")) : null, // (after a number, " GB" keeps its space)
            Color = Str(e, "color"),
            Selected = e.TryGetProperty("selected", out var selected) && selected.ValueKind == JsonValueKind.True,
            Choices = e.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array
                ? choices.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Take(40).Select(x => Clip(x.GetString(), 60)).ToList()
                : Array.Empty<string>(),
            Choice = Str(e, "choice") is { } choice ? Clip(choice, 60) : null,
            Icon = Str(e, "icon"),
            Placeholder = Str(e, "placeholder") is { } hint ? Clip(hint, 80) : null,
            Tip = Str(e, "tip") is { } tip ? Clip(tip, 160) : null,
            Url = Str(e, "url") ?? Str(e, "image"),
            Value = Num(e, "value"),
            Width = Num(e, "width") is { } w ? Math.Clamp(w, 8, 800) : null,
            Height = Num(e, "height") is { } h ? Math.Clamp(h, 8, 600) : null,
            Min = Num(e, "min"),
            Max = Num(e, "max"),
            Step = Num(e, "step") is > 0 and var step ? step : null,
            Id = Str(e, "id") is { } id ? Clip(id, 100) : null,
            Columns = type == "table" ? Strings(e, "columns", MaxColumns, 40) : Array.Empty<string>(),
            Cells = cells,
            Numbers = type == "line" && e.TryGetProperty("values", out var values) && values.ValueKind == JsonValueKind.Array
                ? values.EnumerateArray().Take(MaxPoints).Select(v => v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d) ? d : 0).ToList()
                : Array.Empty<double>(),
            OnPress = Fn(e, "onPress"),
            Badges = e.TryGetProperty("badges", out var b) && b.ValueKind == JsonValueKind.Array
                ? b.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Take(6).Select(x => Clip(x.GetString(), 30)).ToList()
                : Array.Empty<string>(),
            Children = children,
        };
    }

    private const int MaxLong = 20_000;

    private static List<string> Strings(JsonElement e, string name, int count, int length) =>
        e.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Take(count).Select(x => Clip(x.ValueKind is JsonValueKind.String or JsonValueKind.Number ? x.ToString() : "", length)).ToList()
            : new List<string>();

    /// <summary>A table's rows: each counts as a part, and is as wide as the table's columns.</summary>
    private static IReadOnlyList<IReadOnlyList<string>> Table(JsonElement e, ref int budget)
    {
        var width = Strings(e, "columns", MaxColumns, 40).Count;
        var rows = new List<IReadOnlyList<string>>();
        if (width == 0 || !e.TryGetProperty("rows", out var list) || list.ValueKind != JsonValueKind.Array) return rows;
        foreach (var row in list.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Array) continue;
            if (rows.Count >= MaxRows || budget <= 0) break;
            budget--;
            var texts = row.EnumerateArray().Take(width).Select(x => Clip(x.ValueKind is JsonValueKind.String or JsonValueKind.Number ? x.ToString() : "", 200)).ToList();
            while (texts.Count < width) texts.Add("");
            rows.Add(texts);
        }
        return rows;
    }

    internal static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.String or JsonValueKind.Number ? v.ToString() : null;

    private static double? Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d) ? d : null;

    /// <summary>A function the sandbox swapped for its number ({"__fn": 12}).</summary>
    internal static int? Fn(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object && v.TryGetProperty("__fn", out var id) && id.TryGetInt32(out var n) ? n : null;

    /// <summary>One string, no control characters but line breaks, at most <paramref name="max"/> long.</summary>
    public static string Clip(string? text, int max = MaxText, bool trim = true)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var clean = new string(text.Where(c => c == '\n' || c == '\t' && !trim || !char.IsControl(c)).ToArray());
        clean = trim ? clean.Trim() : clean.TrimEnd();
        return clean.Length <= max ? clean : clean[..(max - 1)] + "…";
    }
}

/// <summary>One result in a module's Discover tab.</summary>
public sealed record ModuleResult(string Title, string Text, string? Author, string? Image, string? Icon, IReadOnlyList<string> Badges,
    int? OnPress, IReadOnlyList<ModuleAction> Actions)
{
    public const int MaxResults = 100;

    /// <summary>{"items": [...]} as the sandbox wrote it.</summary>
    public static IReadOnlyList<ModuleResult> ParseList(string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 64 });
        if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) return Array.Empty<ModuleResult>();
        var list = new List<ModuleResult>();
        foreach (var e in items.EnumerateArray().Take(MaxResults))
        {
            if (e.ValueKind != JsonValueKind.Object) continue;
            var title = ModuleNode.Clip(ModuleNode.Str(e, "title"), 120);
            if (title.Length == 0) continue;
            var actions = e.TryGetProperty("actions", out var a) && a.ValueKind == JsonValueKind.Array
                ? a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).Take(2)
                    .Select(x => new ModuleAction(ModuleNode.Clip(ModuleNode.Str(x, "text"), 24), ModuleNode.Str(x, "style"), ModuleNode.Fn(x, "onPress")))
                    .Where(x => x.Text.Length > 0).ToList()
                : new List<ModuleAction>();
            list.Add(new ModuleResult(
                title,
                ModuleNode.Clip(ModuleNode.Str(e, "text"), 300),
                ModuleNode.Str(e, "author") is { } author ? ModuleNode.Clip(author, 60) : null,
                ModuleNode.Str(e, "image"),
                ModuleNode.Str(e, "icon"),
                e.TryGetProperty("badges", out var b) && b.ValueKind == JsonValueKind.Array
                    ? b.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Take(4).Select(x => ModuleNode.Clip(x.GetString(), 30)).ToList()
                    : Array.Empty<string>(),
                ModuleNode.Fn(e, "onPress"),
                actions));
        }
        return list;
    }
}

/// <param name="Stays">In a pop-up: it stays open when this is pressed.</param>
public sealed record ModuleAction(string Text, string? Style, int? OnPress, bool Stays = false);

/// <summary>A module's pop-up: a title, some text or parts, and up to three buttons (two in its row; Modal adds the X).</summary>
public sealed record ModulePopup(string Title, string Text, ModuleNode? Body, IReadOnlyList<ModuleAction> Buttons, bool Wide = false)
{
    public static ModulePopup Parse(string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 64 });
        var e = doc.RootElement;
        var budget = ModuleNode.MaxNodes;
        var body = e.TryGetProperty("body", out var b) ? ModuleNode.Read(b, 0, ref budget) : null;
        var buttons = e.TryGetProperty("buttons", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).Take(3)
                .Select(x => new ModuleAction(ModuleNode.Clip(ModuleNode.Str(x, "text"), 24), ModuleNode.Str(x, "style"), ModuleNode.Fn(x, "onPress"), Is(x, "stays")))
                .Where(x => x.Text.Length > 0).ToList()
            : new List<ModuleAction>();
        return new ModulePopup(ModuleNode.Clip(ModuleNode.Str(e, "title"), 80), ModuleNode.Clip(ModuleNode.Str(e, "text"), 600), body, buttons, Is(e, "wide"));

        static bool Is(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
    }
}
