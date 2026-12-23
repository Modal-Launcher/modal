using System.Text.Json;
using System.Text.RegularExpressions;

namespace Modal.Core.Modules;

/// <summary>What kind of thing one of Modal's parts is, which decides what a module can change about it.</summary>
public enum ModulePartKind
{
    /// <summary>A button with words on it.</summary>
    Button,

    /// <summary>A button that's only its icon.</summary>
    IconButton,

    /// <summary>A heading or a line of text.</summary>
    Text,

    /// <summary>A search box: its text is what it says while it's empty.</summary>
    Field,

    /// <summary>A part of a page under a heading.</summary>
    Section,

    /// <summary>A part of a page with no heading of its own.</summary>
    Area,
}

/// <summary>One of Modal's own parts a module can change, and in most cases remove.</summary>
/// <param name="Page">Where it is, in words, for the player ("An instance's page").</param>
/// <param name="Name">What it is there ("Play").</param>
/// <param name="Stays">It's what its page is for (Play, New instance…): it can look different, but not be taken away.</param>
/// <param name="LiveTip">Its tip says something that changes, so a module leaves it alone.</param>
public sealed record ModulePart(string Id, ModulePartKind Kind, string Page, string Name, bool Stays = false, bool LiveTip = false)
{
    /// <summary>What can be given for it, besides "hidden".</summary>
    public IReadOnlyList<string> Properties => Kind switch
    {
        ModulePartKind.Button => LiveTip ? ["text", "icon", "background"] : ["text", "icon", "background", "tip"],
        ModulePartKind.IconButton => LiveTip ? ["icon", "background"] : ["icon", "background", "tip"],
        ModulePartKind.Text => ["text", "color", "tip"],
        ModulePartKind.Field or ModulePartKind.Section => ["text"],
        _ => [],
    };

    /// <summary>Characters at most. Play and Start share their page's header with a name, which comes first in a small window.</summary>
    public int MostText => Id is "instance.play" or "server.start" ? 12 : Kind == ModulePartKind.Button ? 16 : 40;
}

/// <summary>
/// The parts of Modal's pages a module can change or remove with "components", each named in its module.json. Only what's
/// in this list can be: the sidebar, Settings, Modal's pop-ups and questions, notifications, the window's own buttons and
/// everything that deletes something aren't here, and never will be.
/// </summary>
public static class ModuleParts
{
    /// <summary>A module names this many at most, so none can take on all of Modal.</summary>
    public const int MostPerModule = 24;

    public const int MostTip = 80;

    public static readonly IReadOnlyList<ModulePart> All = new ModulePart[]
    {
        new("home.greeting", ModulePartKind.Text, "Home", "the greeting"),
        new("home.featured", ModulePartKind.Area, "Home", "the big instance"),
        new("home.play", ModulePartKind.Button, "Home", "Play"),
        new("home.manage", ModulePartKind.Button, "Home", "Manage"),
        new("home.recent", ModulePartKind.Section, "Home", "Recent instances"),
        new("home.viewAll", ModulePartKind.Button, "Home", "View all"),
        new("home.worlds", ModulePartKind.Section, "Home", "Worlds"),
        new("home.quick", ModulePartKind.Section, "Home", "Quick actions"),
        new("home.recommended", ModulePartKind.Section, "Home", "Recommended for you"),
        new("home.newPicks", ModulePartKind.Button, "Home", "New picks"),

        new("instances.search", ModulePartKind.Field, "Instances", "the search"),
        new("instances.new", ModulePartKind.Button, "Instances", "New", Stays: true),
        new("instances.play", ModulePartKind.IconButton, "Instances", "Play beside each one"),

        new("instance.version", ModulePartKind.IconButton, "An instance's page", "the version picker"),
        new("instance.share", ModulePartKind.IconButton, "An instance's page", "Share with friends", LiveTip: true),
        new("instance.more", ModulePartKind.IconButton, "An instance's page", "More"),
        new("instance.play", ModulePartKind.Button, "An instance's page", "Play", Stays: true),
        new("instance.search", ModulePartKind.Field, "An instance's content", "the search"),
        new("instance.folder", ModulePartKind.IconButton, "An instance's content", "Open folder"),
        new("instance.refresh", ModulePartKind.IconButton, "An instance's content", "Refresh"),
        new("instance.add", ModulePartKind.Button, "An instance's content", "the add button", Stays: true),
        new("instance.logSearch", ModulePartKind.Field, "An instance's log", "the search"),
        new("instance.logCopy", ModulePartKind.IconButton, "An instance's log", "Copy"),
        new("instance.logFiles", ModulePartKind.IconButton, "An instance's log", "Log files"),
        new("instance.crashReports", ModulePartKind.IconButton, "An instance's log", "Crash reports"),

        new("servers.search", ModulePartKind.Field, "My servers", "the search"),
        new("servers.import", ModulePartKind.Button, "My servers", "Import"),
        new("servers.new", ModulePartKind.Button, "My servers", "New server", Stays: true),
        new("servers.start", ModulePartKind.Button, "My servers", "Start beside each one"),

        new("server.folder", ModulePartKind.IconButton, "A server's page", "Open server folder"),
        new("server.restart", ModulePartKind.IconButton, "A server's page", "Restart"),
        new("server.start", ModulePartKind.Button, "A server's page", "Start", Stays: true),
        new("server.stats", ModulePartKind.Area, "A server's page", "the numbers"),
        new("server.console", ModulePartKind.Section, "A server's page", "the console"),
        new("server.openConsole", ModulePartKind.Button, "A server's page", "Open console"),
        new("server.join", ModulePartKind.Section, "A server's page", "How to join"),
        new("server.details", ModulePartKind.Section, "A server's page", "Details"),

        new("screenshots.refresh", ModulePartKind.IconButton, "Screenshots", "Refresh"),
        new("screenshots.folder", ModulePartKind.Button, "Screenshots", "Open folder"),
        new("screenshots.category", ModulePartKind.Button, "Screenshots", "New category"),
        new("screenshots.filters", ModulePartKind.Area, "Screenshots", "the instances to pick from"),
        new("screenshots.count", ModulePartKind.Text, "Screenshots", "the count"),

        new("skins.add", ModulePartKind.Button, "Skins", "Add", Stays: true),
        new("skins.turn", ModulePartKind.IconButton, "Skins", "Turn around"),
        new("skins.wear", ModulePartKind.Button, "Skins", "Wear this skin", Stays: true),
        new("skins.edit", ModulePartKind.Button, "Skins", "Edit"),
        new("skins.capes", ModulePartKind.Section, "Skins", "Cape"),

        new("discover.search", ModulePartKind.Field, "Discover", "the search", Stays: true),
        new("discover.sort", ModulePartKind.Area, "Discover", "the sorting"),
        new("discover.install", ModulePartKind.Button, "Discover", "Install beside each result"),
        new("discover.details", ModulePartKind.Button, "Discover", "Details beside each result"),

        new("project.install", ModulePartKind.Button, "A project's page", "Install", Stays: true),
        new("project.like", ModulePartKind.IconButton, "A project's page", "the like button", LiveTip: true),
        new("project.website", ModulePartKind.Button, "A project's page", "the website button"),
        new("project.compatibility", ModulePartKind.Section, "A project's page", "Compatibility"),
        new("project.links", ModulePartKind.Section, "A project's page", "Links"),
        new("project.creators", ModulePartKind.Section, "A project's page", "Creators"),
        new("project.details", ModulePartKind.Section, "A project's page", "Details"),
    };

    private static readonly Dictionary<string, ModulePart> ById = All.ToDictionary(p => p.Id);

    public static ModulePart? Find(string? id) => id is not null && ById.TryGetValue(id, out var part) ? part : null;
}

/// <summary>What a module wants one of Modal's parts to be: gone, or with other words, another icon or another colour.</summary>
public sealed record ModulePartChange(bool Hidden = false, string? Text = null, string? Icon = null, string? Color = null, string? Background = null, string? Tip = null)
{
    /// <summary>The colours by name; anything else is a "#RRGGBB", but not a red: that's how Modal says something is deleted.</summary>
    public static readonly IReadOnlyList<string> Colors = ["accent", "success", "warning"];

    private static readonly Regex Hex = new("^#[0-9a-fA-F]{6}$", RegexOptions.CultureInvariant);

    /// <summary>Reads what a module gave (<c>{ text, icon, background… }</c>); the message says what it can't do, and why.</summary>
    public static ModulePartChange Parse(ModulePart part, JsonElement o)
    {
        if (o.ValueKind != JsonValueKind.Object) throw new ModuleException($"What about \"{part.Id}\"? {{ {string.Join(", ", part.Properties.Prepend("hidden"))} }}");
        var change = new ModulePartChange();
        foreach (var property in o.EnumerateObject())
        {
            if (property.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) continue;
            if (property.Name == "hidden")
            {
                if (property.Value.ValueKind != JsonValueKind.True) continue;
                if (part.Stays) throw new ModuleException($"\"{part.Id}\" can look different, but it stays: it's what that page is for.");
                change = change with { Hidden = true };
                continue;
            }
            if (!part.Properties.Contains(property.Name))
                throw new ModuleException($"\"{part.Id}\" has no \"{Short(property.Name)}\" to change (it has {string.Join(", ", part.Properties.Prepend("hidden"))}).");
            if (property.Value.ValueKind != JsonValueKind.String) throw new ModuleException($"\"{property.Name}\" has to be text.");
            var value = Clean(property.Value.GetString()!);
            change = property.Name switch
            {
                "text" => change with { Text = Words(value, "text", part.MostText) },
                "tip" => change with { Tip = Words(value, "tip", ModuleParts.MostTip) },
                "icon" => change with { Icon = value.Contains("trash", StringComparison.OrdinalIgnoreCase) ? throw new ModuleException("The trash icon is only for what deletes something.") : value },
                "color" => change with { Color = Colour(value) },
                _ => change with { Background = Colour(value) },
            };
        }
        if (change == new ModulePartChange()) throw new ModuleException($"Nothing about \"{part.Id}\" would change. To put Modal's back, use components.restore.");
        return change;

        static string Words(string value, string what, int most) =>
            !value.Any(char.IsLetterOrDigit) ? throw new ModuleException($"\"{what}\" needs a letter or a number in it.")
            : value.Length > most ? throw new ModuleException($"\"{what}\" is {value.Length} characters long there; {most} is the most.")
            : value;

        static string Colour(string value) => Hex.IsMatch(value) && IsRed(value) ? throw new ModuleException($"{value} is a red. Those are only for Modal's own warnings, and what deletes something.") : Colors.Contains(value) || Hex.IsMatch(value) ? value
            : throw new ModuleException($"\"{Short(value)}\" isn't a colour it can use: {string.Join(", ", Colors)}, or one like \"#5CC8FF\".");
    }

    /// <summary>A colour anyone would call red (not a brown, a pink or a dark grey with some red in it).</summary>
    public static bool IsRed(string hex)
    {
        var (r, g, b) = (Convert.ToInt32(hex[1..3], 16) / 255.0, Convert.ToInt32(hex[3..5], 16) / 255.0, Convert.ToInt32(hex[5..7], 16) / 255.0);
        var (max, min) = (Math.Max(r, Math.Max(g, b)), Math.Min(r, Math.Min(g, b)));
        if (max != r || max < 0.35 || max - min < 0.35 * max) return false;
        var hue = 60 * (g - b) / (max - min); // around 0, below it towards pink
        return hue is > -20 and < 16;
    }

    // One line, and nothing in it that can't be seen or that turns the text around
    private static string Clean(string text) =>
        string.Join(' ', new string(text.Where(c => char.IsWhiteSpace(c) || !char.IsControl(c) && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format).ToArray())
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string Short(string text) => text.Length > 40 ? text[..40] + "…" : text;
}
