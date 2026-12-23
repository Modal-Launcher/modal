using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Modal.Core.Loaders;
using Modal.Core.Mods;

namespace Modal.Core.Sharing;

/// <summary>One mod of a shared list: this project, this version. Its name, file and hash come from the platform.</summary>
public sealed record SharedMod(ModSource Source, string ProjectId, string VersionId);

/// <summary>A mod no platform has. Friends only get to know its name.</summary>
public sealed record SharedOther(string Title, string Version, string ModId);

/// <summary>
/// An instance's mods as friends get them. <see cref="Time"/> is when it was shared: <see cref="ShareClient.PublishAsync"/>
/// sets it (what's in it before that isn't sent), and it's signed with the rest.
/// </summary>
public sealed record SharedList(string Name, string By, string Game, LoaderType Loader, string LoaderVersion, DateTimeOffset Time, string Note,
    IReadOnlyList<SharedMod> Mods, IReadOnlyList<SharedOther> Others)
{
    public const int MostMods = 500;
    public const int MostOthers = 50;
    public const int MaxName = 60;
    public const int MaxBy = 40;
    public const int MaxNote = 300;
}

/// <summary>What the player is told when sharing doesn't work; shown as it is.</summary>
public sealed class ShareException(string message) : Exception(message);

/// <summary>
/// A list as the JSON that is sealed, and back. What comes back is somebody else's, signed or not, so it's checked as if
/// it came from anywhere. Modal never writes what's refused here, so a list with something odd in it is refused whole:
/// one with a few mods missing would look as if the friend had removed them.
/// </summary>
internal static partial class ShareJson
{
    private const int Format = 1;
    private const int MaxOther = 60;
    private const int MaxOtherVersion = 40;

    private static readonly JsonSerializerOptions Writing = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly LoaderType[] Loaders = [LoaderType.Fabric, LoaderType.Forge, LoaderType.NeoForge, LoaderType.Quilt];

    // (\z and not $, which lets a line break at the end through)
    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9 ._+-]{0,39}\z")]
    private static partial Regex Version();

    [GeneratedRegex(@"\A[A-Za-z0-9]{1,40}\z")]
    private static partial Regex ModrinthId();

    [GeneratedRegex(@"\A[1-9][0-9]{0,9}\z")]
    private static partial Regex CurseForgeId();

    public static byte[] Write(SharedList list)
    {
        if (!Loaders.Contains(list.Loader)) throw new ShareException("Only an instance with a mod loader can be shared.");
        if (!IsVersion(list.Game) || list.LoaderVersion.Length > 0 && !IsVersion(list.LoaderVersion)) throw new ShareException("This instance's Minecraft or mod loader version can't be shared.");
        if (list.Mods.FirstOrDefault(m => !IsMod(m)) is not null) throw new ShareException("One of this instance's mods can't be shared.");
        var mods = list.Mods.DistinctBy(m => (m.Source, m.ProjectId)).ToList();
        if (mods.Count > SharedList.MostMods) throw new ShareException($"A list can have {SharedList.MostMods} mods at most. This one has {mods.Count}.");
        var others = Tidy(list.Others);
        if (mods.Count + others.Count == 0) throw new ShareException("There are no mods in this instance to share.");
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            v = Format,
            name = Line(list.Name, SharedList.MaxName),
            by = Line(list.By, SharedList.MaxBy),
            game = list.Game,
            loader = list.Loader.ToString(),
            loaderVersion = list.LoaderVersion,
            note = Line(list.Note, SharedList.MaxNote),
            mods = mods.Select(m => new[] { m.Source is ModSource.CurseForge ? "c" : "m", m.ProjectId, m.VersionId }),
            others = others.Select(o => new[] { o.Title, o.Version, o.ModId }),
        }, Writing);
    }

    /// <summary>Throws ShareException for a newer Modal's list, and all sorts of others for one that isn't right.</summary>
    public static SharedList Read(byte[] json, DateTimeOffset time)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 4 });
        var e = doc.RootElement;
        var format = e.GetProperty("v").GetInt32();
        if (format > Format) throw new ShareException("That list was made by a newer Modal. Update Modal, then try again.");
        if (format != Format) throw new InvalidDataException();

        string Text(string name) => e.GetProperty(name).GetString() ?? throw new InvalidDataException();
        var (game, loaderVersion, loaderName) = (Text("game"), Text("loaderVersion"), Text("loader"));
        if (!IsVersion(game) || loaderVersion.Length > 0 && !IsVersion(loaderVersion)) throw new InvalidDataException();
        // (compared with the names: Enum.Parse would take a number too)
        var loader = Loaders.FirstOrDefault(l => l.ToString() == loaderName, LoaderType.Vanilla);
        if (loader is LoaderType.Vanilla) throw new InvalidDataException();

        var (modItems, otherItems) = (e.GetProperty("mods"), e.GetProperty("others"));
        if (modItems.GetArrayLength() > SharedList.MostMods || otherItems.GetArrayLength() > SharedList.MostOthers) throw new InvalidDataException();
        var mods = new List<SharedMod>();
        var seen = new HashSet<(ModSource, string)>();
        foreach (var item in modItems.EnumerateArray())
        {
            var part = Three(item);
            var mod = new SharedMod(part[0] switch { "m" => ModSource.Modrinth, "c" => ModSource.CurseForge, _ => throw new InvalidDataException() }, part[1], part[2]);
            if (!IsMod(mod)) throw new InvalidDataException();
            if (seen.Add((mod.Source, mod.ProjectId))) mods.Add(mod);
        }
        var others = Tidy(otherItems.EnumerateArray().Select(Three).Select(p => new SharedOther(p[0], p[1], p[2])));
        if (mods.Count + others.Count == 0) throw new InvalidDataException();
        var name = Line(Text("name"), SharedList.MaxName);
        return new SharedList(name.Length > 0 ? name : "An instance", Line(Text("by"), SharedList.MaxBy), game, loader, loaderVersion, time,
            Line(Text("note"), SharedList.MaxNote), mods, others);
    }

    private static string[] Three(JsonElement item) => item.GetArrayLength() == 3
        ? item.EnumerateArray().Select(p => p.GetString() ?? throw new InvalidDataException()).ToArray() : throw new InvalidDataException();

    // These go into file names and download addresses
    private static bool IsVersion(string text) => Version().IsMatch(text) && !text.Contains("..") && !text.EndsWith('.') && !text.EndsWith(' ');

    private static bool IsMod(SharedMod mod)
    {
        var id = mod.Source switch { ModSource.Modrinth => ModrinthId(), ModSource.CurseForge => CurseForgeId(), _ => null };
        return id is not null && id.IsMatch(mod.ProjectId) && id.IsMatch(mod.VersionId);
    }

    private static List<SharedOther> Tidy(IEnumerable<SharedOther> others) => others
        .Select(o => new SharedOther(Line(o.Title, MaxOther), Line(o.Version, MaxOtherVersion), Line(o.ModId, MaxOther)))
        .Select(o => o.Title.Length > 0 ? o : o with { Title = o.ModId })
        .Where(o => o.Title.Length > 0).Take(SharedList.MostOthers).ToList();

    /// <summary>
    /// One line of plain text, at most <paramref name="max"/> characters: nothing invisible, nothing that turns the text
    /// around it, and no piles of accents that reach into the lines above.
    /// </summary>
    internal static string Line(string? text, int max)
    {
        var line = new StringBuilder();
        var marks = 0;
        foreach (var rune in (text ?? "").EnumerateRunes())
        {
            var kind = Rune.GetUnicodeCategory(rune);
            if (Rune.IsWhiteSpace(rune) || kind is UnicodeCategory.Control)
            {
                if (line.Length > 0 && line[^1] != ' ') line.Append(' ');
                marks = 0;
                continue;
            }
            // (the two joiners stay: emoji and some languages are written with them)
            if (kind is UnicodeCategory.Format && rune.Value is not (0x200C or 0x200D) || kind is UnicodeCategory.PrivateUse) continue;
            marks = kind is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark ? marks + 1 : 0;
            if (marks <= 3) line.Append(rune.ToString());
        }
        var clean = line.ToString().TrimEnd();
        if (clean.All(c => c is '\u200C' or '\u200D' or ' ')) return "";
        if (clean.Length <= max) return clean;
        var cut = char.IsHighSurrogate(clean[max - 2]) ? max - 2 : max - 1;
        return clean[..cut].TrimEnd() + "…";
    }
}
