using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Modal.Core.Util;

namespace Modal.Core.Modules;

/// <summary>
/// A module's module.json: who it is, what it may do and the options it offers. Checked against the limits below when
/// it's read, so everything shown about a module has a known size.
/// </summary>
public sealed class ModuleManifest
{
    /// <summary>The module API this Modal offers. A module made for a newer one can be added, but stays off.</summary>
    public const int ApiVersion = 4;

    public const int MaxIdLength = 64;
    public const int MaxNameLength = 40;
    public const int MaxAuthorLength = 40;
    public const int MaxVersionLength = 24;
    public const int MaxDescriptionLength = 240;
    public const int MaxOptions = 16;
    public const int MaxChoices = 12;
    public const int MaxLabelLength = 40;

    /// <summary>
    /// What a module can ask for (module API 4), in the order the install window shows them. Everything that only
    /// touches the module itself (its options, its data, timers, its log, drawing) needs no permission at all.
    /// </summary>
    public static readonly IReadOnlyList<string> KnownPermissions = new[]
    {
        // Shows things in Modal, always with its name on them
        "notify", "popup", "home", "sidebar", "sidebar.line", "discover", "settings", "instance.tab", "screens", "menus", "themes",
        // Hears what happens, and uses Modal's own services
        "events", "launch.check", "platforms", "clipboard", "links", "files.user",
        // Changes and removes parts of Modal's pages, only the ones it names (yellow)
        "components",
        // Reaches your data, your instances and the internet (yellow)
        "network", "signin", "modules", "multiplayer", "discord", "account", "skins", "clipboard.read", "system",
        "instances.read", "instances.files", "instances.edit", "instances.mods", "instances.organize", "instances.snapshots",
        "instances.play", "instances.add", "instances.delete",
        "worlds", "worlds.manage", "screenshots", "screenshots.manage", "logs", "servers.read", "servers.control", "servers.manage",
        // Past Modal's protection (red)
        "unsafe",
    };

    /// <summary>
    /// Asked for with a yellow warning: the internet (the sites it reaches see your IP address), who you are, and reaching
    /// into your instances, worlds and servers; and changing how Modal's own pages look. None of them gets out of Modal: no programs, no files outside the
    /// instances, no Java arguments.
    /// </summary>
    public static readonly IReadOnlyList<string> WarningPermissions = new[]
    {
        "components",
        "network", "signin", "modules", "multiplayer", "discord", "account", "skins", "clipboard.read", "system",
        "instances.read", "instances.files", "instances.edit", "instances.mods", "instances.organize", "instances.snapshots",
        "instances.play", "instances.add", "instances.delete",
        "worlds", "worlds.manage", "screenshots", "screenshots.manage", "logs", "servers.read", "servers.control", "servers.manage",
    };

    /// <summary>
    /// Asked for in red: it reaches past the rules the others keep. JAR files and Java arguments run as programs on this
    /// PC, so nothing stands between such a module and the PC except the consent window Modal shows for each thing it does.
    /// </summary>
    public static readonly IReadOnlyList<string> DangerPermissions = new[] { "unsafe" };

    /// <summary>
    /// What reads something about you or your PC: with one of <see cref="SendsOut"/> as well, it could pass that on, and
    /// the install window says so.
    /// </summary>
    public static readonly IReadOnlyList<string> ReadsYourData = new[]
    {
        "account", "instances.read", "instances.files", "instances.mods", "worlds", "screenshots", "logs", "servers.read", "events",
        "clipboard.read", "system", "multiplayer", "servers.manage",
    };

    /// <summary>
    /// Every way something can leave this PC, or reach another module that may have one: its sites, an address it pings
    /// (looking a name up already tells whoever owns it), your Discord status and other modules.
    /// </summary>
    public static readonly IReadOnlyList<string> SendsOut = new[] { "network", "multiplayer", "discord", "modules" };

    /// <summary>
    /// Modules made for API 1 to 3 asked for these by older names: they're read as the API 4 ones (and "storage", which
    /// every module has now, as nothing). A grant saved under an old name counts for the new one.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string?> OldNames = new Dictionary<string, string?>
    {
        ["storage"] = null,
        ["home.card"] = "home",
        ["sidebar.edit"] = "sidebar.line",
        ["settings.tab"] = "settings",
        ["instances.manage"] = "instances.edit",
        ["instances.launch"] = "instances.play",
        ["console"] = "servers.read",
        ["instances.unsafe"] = "unsafe",
    };

    /// <summary>
    /// The places in Modal's own screens a module can add parts to (with "screens", listed in its module.json as
    /// "slots"). Each part shows with the module's name on it, and the player can hide it there.
    /// </summary>
    public static readonly IReadOnlyList<string> KnownSlots = new[]
    {
        "home", "instances", "instance.content", "instance.logs", "instance.settings", "servers", "server", "screenshots", "skins", "project", "discover",
        // One or two buttons beside Modal's own, at the top of a page
        "home.buttons", "instances.buttons", "instance.buttons", "servers.buttons", "server.buttons", "screenshots.buttons",
        "skins.buttons", "discover.buttons", "project.buttons",
        // A label or two after a name in a list
        "instance.row", "mod.row", "world.row", "server.row", "result.row",
    };

    /// <summary>A place for buttons beside Modal's own ("instance.buttons").</summary>
    public static bool IsButtons(string slot) => slot.EndsWith(".buttons", StringComparison.Ordinal);

    /// <summary>A place on every row of a list, after its name ("mod.row").</summary>
    public static bool IsRow(string slot) => slot.EndsWith(".row", StringComparison.Ordinal);

    /// <summary>
    /// A row tells the module what's in the list, so it needs a permission to see that as well: one of these (none for
    /// the places that aren't rows).
    /// </summary>
    public static IReadOnlyList<string> NeededFor(string slot) => slot switch
    {
        "instance.row" => new[] { "instances.read" },
        "mod.row" => new[] { "instances.read", "instances.mods" },
        "world.row" => new[] { "worlds" },
        "server.row" => new[] { "servers.read" },
        "result.row" => new[] { "platforms" },
        _ => Array.Empty<string>(),
    };

    /// <summary>A permission under its API 4 name (null: one every module has now).</summary>
    public static string? Current(string permission) => OldNames.TryGetValue(permission, out var now) ? now : permission;

    public const int MaxHosts = 8;
    public const int MaxFiles = 64;
    public const int MaxTalksTo = 8;
    public const int MaxReasonLength = 140;

    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string? Author { get; set; }
    public string? Description { get; set; }
    public int Api { get; set; }
    public string Main { get; set; } = "main.js";

    /// <summary>A Lucide icon's name ("flame", "book-open"); a package if it isn't one Modal has.</summary>
    public string? Icon { get; set; }

    public List<string> Permissions { get; set; } = new();
    public List<ModuleOption> Options { get; set; } = new();

    /// <summary>
    /// What it may ask for later, when it's needed (<c>modal.permissions.request</c>): off until the player says yes to
    /// Modal's window, and named when the module is added.
    /// </summary>
    public List<string> Optional { get; set; } = new();

    /// <summary>Why it wants a permission, in its own words (permission → a sentence), shown as a quote of the module's.</summary>
    public Dictionary<string, string> Reasons { get; set; } = new();

    /// <summary>Its other files: more code (<c>require</c>), pictures, texts and translations, by path ("img/logo.png").</summary>
    public List<string> Files { get; set; } = new();

    /// <summary>An https address that says what its newest version is ({"version", "url"}), for "Check for an update".</summary>
    public string? Updates { get; set; }

    /// <summary>With "modules": the modules it talks to, by id (both have to name each other, and be allowed).</summary>
    public List<string> TalksTo { get; set; } = new();

    /// <summary>Everything it could ever be allowed: what it asks for when it's added, and what it may ask for later.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IEnumerable<string> Everything => Permissions.Concat(Optional);

    /// <summary>With "network": the only sites it may reach ("api.example.com"), shown when it's added.</summary>
    public List<string> Network { get; set; } = new();

    /// <summary>With "sidebar": its page in the sidebar (declared, so it's known before it's added).</summary>
    public ModuleSurface? Sidebar { get; set; }

    /// <summary>With "discover": its tab in Discover.</summary>
    public ModuleSurface? Discover { get; set; }

    /// <summary>With "settings": its section in Settings.</summary>
    public ModuleSurface? Settings { get; set; }

    /// <summary>With "instance.tab": its tab on every instance's page.</summary>
    public ModuleSurface? InstanceTab { get; set; }

    /// <summary>With "screens": the places in Modal's screens it adds parts to (<see cref="KnownSlots"/>).</summary>
    public List<string> Slots { get; set; } = new();

    /// <summary>With "components": the parts of Modal's pages it changes or removes (<see cref="ModuleParts"/>), named before it's added.</summary>
    public List<string> Components { get; set; } = new();

    /// <summary>Whether this Modal can run it: made for this API or an older one, asking only for what's offered.</summary>
    public bool IsSupported => Api <= ApiVersion && Everything.All(KnownPermissions.Contains);

    /// <summary>What it asks for that this Modal can't give (empty when it's supported).</summary>
    public IEnumerable<string> UnknownPermissions => Everything.Where(p => !KnownPermissions.Contains(p));

    private static readonly Regex IdPattern = new(@"^[a-z0-9]+([.\-_][a-z0-9]+)+$", RegexOptions.CultureInvariant);
    private static readonly Regex KeyPattern = new(@"^[a-zA-Z][a-zA-Z0-9_]{0,31}$", RegexOptions.CultureInvariant);

    /// <summary>Reads and checks module.json; the message says, in words, what's wrong with it.</summary>
    public static ModuleManifest Parse(string json)
    {
        ModuleManifest? manifest;
        try
        {
            manifest = ModalJson.Deserialize<ModuleManifest>(json);
        }
        catch (JsonException)
        {
            throw new ModuleException("Its module.json isn't valid JSON.");
        }
        if (manifest is null) throw new ModuleException("Its module.json is empty.");
        manifest.Check();
        return manifest;
    }

    private void Check()
    {
        Id = Id?.Trim() ?? "";
        Name = Clean(Name);
        Version = Clean(Version);
        Author = string.IsNullOrWhiteSpace(Author) ? null : Clean(Author);
        Description = string.IsNullOrWhiteSpace(Description) ? null : Clean(Description);
        Permissions = (Permissions ?? new()).Select(p => p?.Trim() ?? "").Where(p => p.Length > 0).ToList();
        // Made for API 1 to 3: its permissions under their API 4 names
        if (Api is >= 1 and < 4) Permissions = Permissions.Select(Current).OfType<string>().ToList();
        Permissions = Permissions.Distinct().ToList();
        Optional = (Optional ?? new()).Select(p => p?.Trim() ?? "").Where(p => p.Length > 0).Distinct().Except(Permissions).ToList();
        Reasons = (Reasons ?? new()).Where(r => r.Value is not null && Everything.Contains(r.Key)).ToDictionary(r => r.Key, r => Clean(r.Value));
        TalksTo = (TalksTo ?? new()).Select(t => t?.Trim() ?? "").Where(t => t.Length > 0 && t != Id).Distinct().ToList();
        Options ??= new();

        if (Id.Length == 0) Missing("id");
        if (Id.Length > MaxIdLength || !IdPattern.IsMatch(Id))
            throw new ModuleException($"Its id, \"{Shorten(Id)}\", isn't one: use lowercase words joined by dots, like \"dev.yourname.module\".");
        if (Name.Length == 0) Missing("name");
        if (Version.Length == 0) Missing("version");
        if (Api < 1) Missing("api");
        TooLong("name", Name, MaxNameLength);
        TooLong("author", Author, MaxAuthorLength);
        TooLong("version", Version, MaxVersionLength);
        TooLong("description", Description, MaxDescriptionLength);
        // A plain file name: no folders, and nothing Windows reads as a drive or a stream (":")
        if (string.IsNullOrWhiteSpace(Main) || Main.Length > 64 || Main.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|']) >= 0
            || Main.Contains("..") || Main.Any(char.IsControl) || !Main.EndsWith(".js", StringComparison.Ordinal) || Main == "module.json")
            throw new ModuleException("Its \"main\" has to name a .js file at the top of the module.");
        CheckFiles();
        foreach (var reason in Reasons.Values) TooLong("reason", reason, MaxReasonLength);
        if (Everything.Count() > 48) throw new ModuleException("It asks for more permissions than any module could have.");
        if (Options.Count > MaxOptions) throw new ModuleException($"It has more than {MaxOptions} options.");
        // Made for a newer Modal: its rules may differ, and it stays off anyway (what it declares is still shown)
        if (Api <= ApiVersion) CheckSurfaces();
        else
        {
            Network = (Network ?? new()).Take(MaxHosts).Select(h => Shorten(h ?? "")).ToList();
            Slots = (Slots ?? new()).Take(KnownSlots.Count).Select(h => Shorten(h ?? "")).ToList();
            Components = (Components ?? new()).Take(ModuleParts.MostPerModule).Select(h => Shorten(h ?? "")).ToList();
        }
        var keys = new HashSet<string>();
        foreach (var option in Options)
        {
            if (option is null || !KeyPattern.IsMatch(option.Key ?? "") || !keys.Add(option.Key!))
                throw new ModuleException("One of its options has no key, the same key as another, or one with spaces or symbols.");
            option.Label = Clean(option.Label);
            if (option.Label.Length == 0) option.Label = option.Key!;
            TooLong("option label", option.Label, MaxLabelLength);
            switch (option.Type)
            {
                case "choice":
                    option.Choices = (option.Choices ?? new()).Select(Clean).Where(c => c.Length > 0).Distinct().ToList();
                    if (option.Choices.Count is 0 or > MaxChoices) throw new ModuleException($"Its option \"{option.Label}\" needs 1 to {MaxChoices} choices.");
                    foreach (var choice in option.Choices) TooLong("choice", choice, MaxLabelLength);
                    break;
                case "toggle":
                case "text":
                    break;
                case "color":
                    if (option.Default is { ValueKind: JsonValueKind.String } color && !ColorPattern.IsMatch(color.GetString()!))
                        throw new ModuleException($"Its option \"{option.Label}\" starts at something that isn't a colour (\"#5CC8FF\").");
                    break;
                case "number":
                    if (option.Min is { } min && option.Max is { } max && !(min < max)) throw new ModuleException($"Its option \"{option.Label}\" has a \"min\" that isn't below its \"max\".");
                    if (option.Step is <= 0) throw new ModuleException($"Its option \"{option.Label}\" needs a \"step\" above 0.");
                    break;
                default:
                    throw new ModuleException($"Its option \"{option.Label}\" is a \"{Shorten(option.Type ?? "")}\", which isn't a kind Modal knows (choice, toggle, number, text or color).");
            }
        }
    }

    private static readonly Regex HostPattern = new(@"^(?=.{4,253}$)([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,63}$", RegexOptions.CultureInvariant);

    /// <summary>The sites, page and tab: each declared only with its permission, and the other way round.</summary>
    private void CheckSurfaces()
    {
        Network = (Network ?? new()).Select(h => (h ?? "").Trim().ToLowerInvariant()).Where(h => h.Length > 0).Distinct().ToList();
        if (Everything.Contains("network") != Network.Count > 0)
            throw new ModuleException("Asking for \"network\" and listing the sites it reaches (\"network\": [\"api.example.com\"]) go together.");
        if (Network.Count > MaxHosts) throw new ModuleException($"It lists more than {MaxHosts} sites.");
        // Names only, on the public internet: no addresses, no "localhost", no names that only mean something at home
        foreach (var host in Network)
            if (!HostPattern.IsMatch(host) || host.EndsWith(".local") || host.EndsWith(".localhost") || host.EndsWith(".internal") || host.EndsWith(".lan") || host.EndsWith(".home.arpa"))
                throw new ModuleException($"\"{Shorten(host)}\" isn't a site on the internet it can be allowed to reach.");
        CheckIcon(Icon, false);
        Check(Sidebar, "sidebar", "a page in the sidebar");
        Check(Discover, "discover", "a tab in Discover");
        Check(Settings, "settings", "a tab in Settings");
        Check(InstanceTab, "instance.tab", "a tab on each instance's page", "instanceTab");
        Slots = (Slots ?? new()).Select(s => (s ?? "").Trim()).Where(s => s.Length > 0).Distinct().ToList();
        if (Everything.Contains("signin") && !Everything.Contains("network"))
            throw new ModuleException("\"signin\" needs \"network\" too: signing in happens on one of its sites.");
        if (Everything.Contains("modules") != TalksTo.Count > 0)
            throw new ModuleException("Asking for \"modules\" and naming the ones it talks to (\"talksTo\": [\"dev.someone.module\"]) go together.");
        if (TalksTo.Count > MaxTalksTo) throw new ModuleException($"It names more than {MaxTalksTo} modules to talk to.");
        foreach (var other in TalksTo)
            if (other.Length > MaxIdLength || !IdPattern.IsMatch(other)) throw new ModuleException($"\"{Shorten(other)}\" isn't a module's id.");
        if (Updates is not null && (Updates.Length > 300 || !IsSiteAddress(Updates))) throw new ModuleException("Its \"updates\" has to be an https:// address.");
        if (Everything.Contains("screens") != Slots.Count > 0)
            throw new ModuleException("Asking for \"screens\" and listing where it adds parts (\"slots\": [\"home\"]) go together.");
        foreach (var slot in Slots)
            if (!KnownSlots.Contains(slot)) throw new ModuleException($"\"{Shorten(slot)}\" isn't a place in Modal's screens (there's {string.Join(", ", KnownSlots)}).");
            else if (NeededFor(slot) is { Count: > 0 } needed && !needed.Any(Everything.Contains))
                throw new ModuleException($"\"{slot}\" needs {string.Join(" or ", needed.Select(n => $"\"{n}\""))} too: it shows the module what's in that list.");
        Components = (Components ?? new()).Select(s => (s ?? "").Trim()).Where(s => s.Length > 0).Distinct().ToList();
        if (Everything.Contains("components") != Components.Count > 0)
            throw new ModuleException("Asking for \"components\" and naming the parts of Modal it changes (\"components\": [\"home.recent\"]) go together.");
        if (Components.Count > ModuleParts.MostPerModule) throw new ModuleException($"It names more than {ModuleParts.MostPerModule} of Modal's parts to change.");
        foreach (var part in Components)
            if (ModuleParts.Find(part) is null)
                throw new ModuleException($"\"{Shorten(part)}\" isn't a part of Modal a module can change. The sidebar, Settings, Modal's pop-ups and what deletes things never are.");

        // One of Modal's icons by name (a package, if Modal has none by it), or for the sidebar a drawing of its own
        void CheckIcon(string? icon, bool own)
        {
            if (!ModuleIcon.IsFile(icon)) return;
            if (!own) throw new ModuleException($"Its icon \"{Shorten(icon!)}\" is a file. Only its page in the sidebar can have an icon of its own: elsewhere, name one of Modal's.");
            if (!icon!.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) throw new ModuleException($"Its sidebar icon \"{Shorten(icon)}\" has to be one of Modal's icons, or a .json file with the shapes of its own.");
            if (!Files.Contains(icon)) throw new ModuleException($"Its sidebar icon \"{Shorten(icon)}\" isn't listed in its \"files\".");
        }

        void Check(ModuleSurface? surface, string permission, string what, string? field = null)
        {
            if (Everything.Contains(permission) != surface is not null)
                throw new ModuleException($"Asking for \"{permission}\" and describing {what} (\"{field ?? permission}\": {{ \"title\": … }}) go together.");
            if (surface is null) return;
            surface.Title = Clean(surface.Title);
            surface.Placeholder = string.IsNullOrWhiteSpace(surface.Placeholder) ? null : Clean(surface.Placeholder);
            if (surface.Title.Length == 0) throw new ModuleException($"Its {what} needs a title.");
            TooLong($"{field ?? permission} title", surface.Title, 24);
            CheckIcon(surface.Icon, permission == "sidebar");
            TooLong($"{field ?? permission} placeholder", surface.Placeholder, 40);
        }
    }

    /// <summary>An https:// address of a site by its name, on the usual port, with no sign-in in it.</summary>
    public static bool IsSiteAddress(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0 && uri.IsDefaultPort
        && HostPattern.IsMatch(uri.IdnHost.ToLowerInvariant());

    private static readonly Regex ColorPattern = new("^#[0-9a-fA-F]{6}$", RegexOptions.CultureInvariant);

    // Plain folders and file names: letters, digits, "-", "_" and ".", with "/" between, never starting with a dot
    private static readonly Regex FilePattern = new(@"^[A-Za-z0-9_-][A-Za-z0-9_.-]*(/[A-Za-z0-9_-][A-Za-z0-9_.-]*){0,4}$", RegexOptions.CultureInvariant);

    // Names Windows gives a meaning of its own, whatever comes after the dot
    private static readonly Regex DeviceName = new(@"^(con|prn|aux|nul|com[0-9]|lpt[0-9])(\.|$)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>The kinds of file a module can bring: code, texts and pictures. Nothing that Windows would run.</summary>
    public static readonly IReadOnlySet<string> FileKinds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".js", ".json", ".txt", ".md", ".csv", ".png", ".jpg", ".jpeg", ".webp", ".gif",
    };

    private void CheckFiles()
    {
        Files = (Files ?? new()).Select(f => (f ?? "").Trim()).Where(f => f.Length > 0).ToList();
        if (Files.Count > MaxFiles) throw new ModuleException($"It lists more than {MaxFiles} files.");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "module.json", "module.sig", Main };
        foreach (var file in Files)
        {
            if (file.Length > 120 || !FilePattern.IsMatch(file) || file.EndsWith('.') || file.Contains("./") || file.Split('/').Any(part => DeviceName.IsMatch(part)))
                throw new ModuleException($"\"{Shorten(file)}\" isn't a file name a module can have (one like \"img/logo.png\" is).");
            if (!FileKinds.Contains(Path.GetExtension(file)))
                throw new ModuleException($"\"{Shorten(file)}\" isn't a kind of file a module can bring ({string.Join(", ", FileKinds)}).");
            if (!seen.Add(file)) throw new ModuleException($"It lists \"{Shorten(file)}\" twice.");
        }
        // A folder and a file can't share a name
        foreach (var file in Files)
            for (var at = file.IndexOf('/'); at >= 0; at = file.IndexOf('/', at + 1))
                if (seen.Contains(file[..at])) throw new ModuleException($"\"{Shorten(file[..at])}\" can't be a file and a folder.");
    }

    /// <summary>One line, no control characters (a name can't push the rows below it down or hide text).</summary>
    private static string Clean(string? text) =>
        string.Join(' ', new string((text ?? "").Select(c => char.IsControl(c) ? ' ' : c).ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private static string Shorten(string text) => text.Length > 40 ? text[..40] + "…" : text;

    private static void Missing(string field) => throw new ModuleException($"Its module.json has no \"{field}\".");

    private static void TooLong(string field, string? value, int max)
    {
        if (value is not null && value.Length > max) throw new ModuleException($"Its {field} is longer than {max} characters.");
    }
}

/// <summary>One of a module's options, changed in Settings › Modules and read by the module as <c>modal.options</c>.</summary>
public sealed class ModuleOption
{
    public string? Key { get; set; }
    public string Label { get; set; } = "";

    /// <summary>"choice" (one of <see cref="Choices"/>), "toggle" (on or off), "number", "text" or "color" ("#5CC8FF").</summary>
    public string? Type { get; set; }

    /// <summary>number: the least and most it can be, and how much one step is.</summary>
    public double? Min { get; set; }
    public double? Max { get; set; }
    public double? Step { get; set; }

    /// <summary>text: the grey hint in an empty box.</summary>
    public string? Placeholder { get; set; }

    public const int MaxText = 500;

    public List<string>? Choices { get; set; }
    public JsonElement? Default { get; set; }

    /// <summary>The value it starts at: its default, or the first choice, off, the lowest number, nothing.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string DefaultValue => Type switch
    {
        "toggle" => Default is { ValueKind: JsonValueKind.True } ? "true" : "false",
        "number" => Clamp(Default is { ValueKind: JsonValueKind.Number } n ? n.GetDouble() : Min ?? 0).ToString(CultureInfo.InvariantCulture),
        "text" => Default is { ValueKind: JsonValueKind.String } t ? Limit(t.GetString()!) : "",
        "color" => Default is { ValueKind: JsonValueKind.String } c ? c.GetString()! : "#5CC8FF",
        _ => Default is { ValueKind: JsonValueKind.String } d && Choices?.Contains(d.GetString()!) == true ? d.GetString()! : Choices?.FirstOrDefault() ?? "",
    };

    private double Clamp(double value)
    {
        value = double.IsFinite(value) ? value : 0;
        if (Min is { } min && value < min) return min;
        return Max is { } max && value > max ? max : value;
    }

    private static string Limit(string text) => text.Length <= MaxText ? text : text[..MaxText];

    /// <summary>A saved value as the script reads it (<c>modal.options</c>): its own type, and never one it can't be.</summary>
    public object Read(string value) => Type switch
    {
        "toggle" => value == "true",
        "number" => Clamp(double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : 0),
        "text" => Limit(value),
        "color" => value.Length == 7 && value[0] == '#' && value.Skip(1).All(Uri.IsHexDigit) ? value : DefaultValue,
        _ => Choices?.Contains(value) == true ? value : DefaultValue,
    };
}

/// <summary>A module's page in the sidebar or tab in Discover, as module.json describes it.</summary>
public sealed class ModuleSurface
{
    public string Title { get; set; } = "";

    /// <summary>
    /// A Lucide icon's name; a module's own icon if it isn't one Modal has. In the sidebar it can be one of the module's
    /// files too ("img/bell.json"): a drawing of its own, with its own animations (<see cref="ModuleIcon"/>).
    /// </summary>
    public string? Icon { get; set; }

    /// <summary>Discover: the search box's hint ("Search plugins").</summary>
    public string? Placeholder { get; set; }
}

/// <summary>A module that couldn't be read, added or run; its message is shown as it is.</summary>
public sealed class ModuleException(string message) : Exception(message);
