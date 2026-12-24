using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Modal.Core.Util;

namespace Modal.Core.Settings;

/// <summary>
/// A theme the player made: a dark or light base and the handful of colours everything else is worked out from
/// (hover and pressed shades, soft accents, outlines, the stock controls). Colours are "#RRGGBB".
/// </summary>
public sealed partial class CustomTheme
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "My theme";

    /// <summary>Built on the light theme (dark text on light surfaces) rather than the dark one.</summary>
    public bool IsLight { get; set; }

    public string Accent { get; set; } = "#5CC8FF";

    /// <summary>The window behind everything.</summary>
    public string Background { get; set; } = "#0F1318";

    public string Sidebar { get; set; } = "#070A0F";

    /// <summary>Cards, panels, buttons and dialogs.</summary>
    public string Surface { get; set; } = "#181D24";

    /// <summary>Outlines and the Lines layout's lines.</summary>
    public string Border { get; set; } = "#2A313B";

    public string Text { get; set; } = "#E4E8EE";
    public string SecondaryText { get; set; } = "#A1ACBC";

    /// <summary>
    /// The one colour everything was made from ("One colour" in the editor), or null when the colours were picked one
    /// by one. Kept so the theme opens the way it was made.
    /// </summary>
    public string? Seed { get; set; }

    /// <summary>
    /// The theme's font: null for Modal's own (Onest), one of Modal's other fonts by key ("rubik", "inter"…), or "file" for
    /// <see cref="FontFile"/>.
    /// </summary>
    public string? Font { get; set; }

    /// <summary>A font file the player picked, kept in Modal's fonts folder under this name (with Font = "file").</summary>
    public string? FontFile { get; set; }

    /// <summary>Moves a picked font's letters down (positive) or up beside icons, in steps of 2% of the text size.</summary>
    public int FontOffset { get; set; }

    public DateTimeOffset Created { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset Modified { get; set; } = DateTimeOffset.Now;

    public CustomTheme Copy(string? name = null, bool newId = true) => new()
    {
        Id = newId ? Guid.NewGuid().ToString("N") : Id,
        Name = name ?? Name,
        IsLight = IsLight,
        Accent = Accent,
        Background = Background,
        Sidebar = Sidebar,
        Surface = Surface,
        Border = Border,
        Text = Text,
        SecondaryText = SecondaryText,
        Seed = Seed,
        Font = Font,
        FontFile = FontFile,
        FontOffset = FontOffset,
        Created = newId ? DateTimeOffset.Now : Created,
        Modified = DateTimeOffset.Now,
    };

    /// <summary>The colours by their part, for loops (export checks, the editor).</summary>
    public IEnumerable<string> Colors => new[] { Accent, Background, Sidebar, Surface, Border, Text, SecondaryText };

    public static bool IsHexColor(string? value) => value is not null && HexColor().IsMatch(value.Trim());

    /// <summary>"#abc", "aabbcc" and "#AABBCC" all become "#AABBCC"; null when it isn't a colour.</summary>
    public static string? NormalizeHex(string? value)
    {
        if (value is null) return null;
        var v = value.Trim().TrimStart('#');
        if (v.Length == 3 && Regex.IsMatch(v, "^[0-9a-fA-F]{3}$")) v = string.Concat(v.Select(c => $"{c}{c}"));
        if (v.Length == 8 && Regex.IsMatch(v, "^[0-9a-fA-F]{8}$")) v = v[2..]; // #AARRGGBB: themes are opaque
        return Regex.IsMatch(v, "^[0-9a-fA-F]{6}$") ? "#" + v.ToUpperInvariant() : null;
    }

    [GeneratedRegex("^#?(?:[0-9a-fA-F]{3}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})$")]
    private static partial Regex HexColor();
}

/// <summary>The player's themes, kept in themes.json; and the .modaltheme files they're shared as.</summary>
public sealed class CustomThemeStore
{
    public const string FileExtension = ".modaltheme";
    private const string Format = "modal-theme";

    private readonly string _path;
    private readonly List<CustomTheme> _themes;

    public CustomThemeStore(ModalPaths paths)
    {
        _path = Path.Combine(paths.Root, "themes.json");
        _themes = Load();
    }

    public event Action? Changed;

    public IReadOnlyList<CustomTheme> Themes => _themes;

    public CustomTheme? Find(string? id) => id is null ? null : _themes.FirstOrDefault(t => t.Id == id);

    public void Save(CustomTheme theme)
    {
        theme.Modified = DateTimeOffset.Now;
        var index = _themes.FindIndex(t => t.Id == theme.Id);
        if (index >= 0) _themes[index] = theme;
        else _themes.Add(theme);
        Persist();
    }

    public void Remove(CustomTheme theme)
    {
        if (_themes.RemoveAll(t => t.Id == theme.Id) > 0) Persist();
    }

    /// <summary>A name not used yet: "Ocean", then "Ocean 2", "Ocean 3"…</summary>
    public string UniqueName(string name, string? exceptId = null)
    {
        name = string.IsNullOrWhiteSpace(name) ? "My theme" : name.Trim();
        bool Taken(string n) => _themes.Any(t => t.Id != exceptId && string.Equals(t.Name, n, StringComparison.CurrentCultureIgnoreCase));
        if (!Taken(name)) return name;
        var stem = Regex.Replace(name, @"\s+\d+$", "");
        for (var i = 2; ; i++)
            if (!Taken($"{stem} {i}")) return $"{stem} {i}";
    }

    // ------------------------------------------------------------ sharing

    public static void Export(CustomTheme theme, string path)
    {
        var json = new JsonObject
        {
            ["format"] = Format,
            ["version"] = 1,
            ["name"] = theme.Name,
            ["base"] = theme.IsLight ? "light" : "dark",
            ["colors"] = new JsonObject
            {
                ["accent"] = theme.Accent,
                ["background"] = theme.Background,
                ["sidebar"] = theme.Sidebar,
                ["surface"] = theme.Surface,
                ["border"] = theme.Border,
                ["text"] = theme.Text,
                ["secondaryText"] = theme.SecondaryText,
            },
        };
        if (theme.Seed is { } seed) json["seed"] = seed;
        File.WriteAllText(path, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>Reads a shared theme (a new id, so importing it twice gives two). Throws with a readable reason.</summary>
    public static CustomTheme Import(string path)
    {
        JsonNode? json;
        try
        {
            json = JsonNode.Parse(File.ReadAllText(path));
        }
        catch (JsonException)
        {
            throw new InvalidDataException("This isn't a Modal theme file (it isn't valid JSON).");
        }
        if (json?["format"]?.GetValue<string>() != Format)
            throw new InvalidDataException("This isn't a Modal theme file.");
        var colors = json["colors"] as JsonObject ?? throw new InvalidDataException("The theme file has no colours.");
        string Color(string key)
        {
            var value = NormalizeOrThrow(colors[key]?.GetValue<string>(), key);
            return value;
        }
        static string NormalizeOrThrow(string? value, string key) =>
            CustomTheme.NormalizeHex(value) ?? throw new InvalidDataException($"The theme's {key} colour isn't a colour (\"{value}\").");

        return new CustomTheme
        {
            Name = Shorten(json["name"]?.GetValue<string>() is { Length: > 0 } name ? name.Trim() : Path.GetFileNameWithoutExtension(path)),
            IsLight = string.Equals(json["base"]?.GetValue<string>(), "light", StringComparison.OrdinalIgnoreCase),
            Accent = Color("accent"),
            Background = Color("background"),
            Sidebar = Color("sidebar"),
            Surface = Color("surface"),
            Border = Color("border"),
            Text = Color("text"),
            SecondaryText = Color("secondaryText"),
            Seed = CustomTheme.NormalizeHex(json["seed"]?.GetValue<string>()),
        };
    }

    // ------------------------------------------------------------

    private static string Shorten(string name) => name.Length > 60 ? name[..60] : name;

    private void Persist()
    {
        // (Held by another program as Modal started: the ones in it are here from now on)
        if (ModalJson.IsUnread(_path)) _themes.AddRange(Load().Where(saved => _themes.All(t => t.Id != saved.Id)).ToList());
        ModalJson.WriteFile(_path, _themes);
        Changed?.Invoke();
    }

    private List<CustomTheme> Load()
    {
        try
        {
            // A damaged file is copied aside before a save goes over it; a theme that can't be read doesn't take the others
            if (ModalJson.ReadKeptList<CustomTheme>(_path) is { } themes)
                return themes.Where(t => t.Colors.All(c => CustomTheme.NormalizeHex(c) is not null)).ToList();
        }
        catch
        {
            // start without themes
        }
        return new List<CustomTheme>();
    }
}
