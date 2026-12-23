using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Modal.Core.Modules;

/// <summary>
/// An icon a module draws itself for its page in the sidebar, with the movements it makes when the pointer comes onto
/// its row (<c>hover</c>) and when the row is clicked (<c>click</c>): a .json file of the module's, named by
/// <c>"sidebar": { "icon": "img/bell.json" }</c>.
/// <para>
/// It's only shapes and numbers, on the same 24×24 grid as Modal's icons: it says no colours and no line weight, so it
/// looks right in every theme, and it runs no code. Everything in it is checked and limited here, when the module is
/// read, so a mistake is said when the module is added and never found out in the sidebar.
/// </para>
/// </summary>
public sealed record ModuleIcon(IReadOnlyList<ModuleIconPart> Parts)
{
    public const int MaxBytes = 64 * 1024;
    public const int MaxParts = 16;
    public const int MaxPathLength = 4000;
    public const int MaxKeys = 32;
    public const double MaxHoverSeconds = 1.5;
    public const double MaxClickSeconds = 4;

    /// <summary>An icon named in module.json (or by a script) that's a file, not one of Modal's icons.</summary>
    public static bool IsFile(string? icon) => icon is not null && (icon.Contains('.') || icon.Contains('/'));

    /// <summary>The icon in one of the module's files; what's wrong with it is said by a <see cref="ModuleException"/>.</summary>
    public static ModuleIcon Read(string file, IReadOnlyList<KeyValuePair<string, byte[]>> files)
    {
        var bytes = files.FirstOrDefault(f => f.Key == file).Value ?? throw new ModuleException($"Its icon {Short(file)} isn't one of its \"files\".");
        if (!file.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) throw new ModuleException($"Its icon {Short(file)} has to be a .json file.");
        if (bytes.Length > MaxBytes) throw new ModuleException($"Its icon {Short(file)} is bigger than {MaxBytes / 1024} KB.");
        try
        {
            return Parse(Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'));
        }
        catch (ModuleException ex)
        {
            throw new ModuleException($"Its icon {Short(file)}: {ex.Message}");
        }
    }

    public static ModuleIcon Parse(string json)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8, AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        }
        catch (JsonException)
        {
            throw new ModuleException("it isn't valid JSON.");
        }
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("parts", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() == 0)
                throw new ModuleException("it needs \"parts\": [{ \"path\": \"M…\" }].");
            if (list.GetArrayLength() > MaxParts) throw new ModuleException($"it has more than {MaxParts} parts.");
            var parts = list.EnumerateArray().Select((p, i) => ReadPart(p, i + 1)).ToList();
            if (parts.All(p => p.Opacity <= 0)) throw new ModuleException("every part of it is invisible at rest.");
            return new ModuleIcon(parts);
        }
    }

    private static ModuleIconPart ReadPart(JsonElement e, int number)
    {
        ModuleException Wrong(string what) => new($"part {number} {what}");
        if (e.ValueKind != JsonValueKind.Object) throw Wrong("isn't { \"path\": \"M…\" }.");
        var path = e.TryGetProperty("path", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString()!.Trim() : "";
        if (path.Length == 0) throw Wrong("has no \"path\" (what an SVG calls \"d\").");
        if (path.Length > MaxPathLength) throw Wrong($"has a path longer than {MaxPathLength} characters.");
        if (ModuleIconPath.Problem(path) is { } problem) throw Wrong($"has a path Modal can't draw: {problem}.");

        var (fill, evenOdd) = (false, false);
        if (e.TryGetProperty("fill", out var f))
            (fill, evenOdd) = f.ValueKind switch
            {
                JsonValueKind.True => (true, false),
                JsonValueKind.False or JsonValueKind.Null => (false, false),
                JsonValueKind.String when f.GetString() == "evenodd" => (true, true),
                _ => throw Wrong("has a \"fill\" that isn't true, false or \"evenodd\" (an icon has no colours of its own: it takes the sidebar's)."),
            };

        var opacity = 1.0;
        if (e.TryGetProperty("opacity", out var o))
            opacity = Number(o) is { } shown and >= 0 and <= 1 ? shown : throw Wrong("has an \"opacity\" that isn't from 0 to 1.");

        var (x, y) = (12.0, 12.0);
        if (e.TryGetProperty("origin", out var at))
        {
            if (at.ValueKind != JsonValueKind.Array || at.GetArrayLength() != 2 || Number(at[0]) is not { } ox || Number(at[1]) is not { } oy || Math.Abs(ox) > 48 || Math.Abs(oy) > 48)
                throw Wrong("has an \"origin\" that isn't a point like [12, 12].");
            (x, y) = (ox, oy);
        }
        return new ModuleIconPart(path, fill, evenOdd, opacity, x, y, Motion("hover", MaxHoverSeconds), Motion("click", MaxClickSeconds));

        ModuleIconMotion? Motion(string name, double longest)
        {
            if (!e.TryGetProperty(name, out var m) || m.ValueKind == JsonValueKind.Null) return null;
            if (m.ValueKind != JsonValueKind.Object) throw Wrong($"has a \"{name}\" that isn't like {{ \"turn\": [[0, 0], [0.2, 15], [0.5, 0]] }}.");
            var tracks = new Dictionary<string, IReadOnlyList<ModuleIconKey>>();
            foreach (var track in m.EnumerateObject())
            {
                // How far each can go, and where it has to end so the icon is back as it was
                (double Least, double Most, double? End) limits = track.Name switch
                {
                    "x" or "y" => (-24, 24, 0),
                    "turn" => (-1440, 1440, null), // (a gear can stop a tooth further on)
                    "scale" or "scaleX" or "scaleY" => (0, 3, 1),
                    "opacity" => (0, 1, opacity),
                    "draw" when !fill => (0, 1, 1),
                    "draw" => throw Wrong("is filled, and \"draw\" is for lines."),
                    _ => throw Wrong($"moves by \"{Short(track.Name)}\", which isn't x, y, turn, scale, scaleX, scaleY, opacity or draw."),
                };
                tracks[track.Name] = Track(track.Value, $"{name} \"{track.Name}\"", limits.Least, limits.Most, limits.End, longest);
            }
            return tracks.Count == 0 ? null : new ModuleIconMotion(tracks);
        }

        IReadOnlyList<ModuleIconKey> Track(JsonElement list, string what, double least, double most, double? rest, double longest)
        {
            if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() is < 2 or > MaxKeys)
                throw Wrong($"needs 2 to {MaxKeys} steps in its {what}, like [[0, 0], [0.2, 1], [0.5, 0]].");
            var keys = new List<ModuleIconKey>();
            foreach (var step in list.EnumerateArray())
            {
                if (step.ValueKind != JsonValueKind.Array || step.GetArrayLength() is < 2 or > 3 || Number(step[0]) is not { } seconds || Number(step[1]) is not { } value)
                    throw Wrong($"has a step in its {what} that isn't [seconds, value] or [seconds, value, \"out\"].");
                var ease = ModuleIconEase.InOut;
                if (step.GetArrayLength() == 3)
                    ease = (step[2].ValueKind == JsonValueKind.String ? step[2].GetString() : null) switch
                    {
                        "linear" => ModuleIconEase.Linear,
                        "in" => ModuleIconEase.In,
                        "out" => ModuleIconEase.Out,
                        "inOut" => ModuleIconEase.InOut,
                        "spring" => ModuleIconEase.Spring,
                        _ => throw Wrong($"has an ease in its {what} that isn't linear, in, out, inOut or spring."),
                    };
                if (seconds < 0 || seconds > longest) throw Wrong($"has a step in its {what} that isn't from 0 to {Plain(longest)} seconds in.");
                if (keys.Count > 0 && seconds < keys[^1].Seconds) throw Wrong($"has steps in its {what} that aren't in order.");
                if (value < least || value > most) throw Wrong($"has a value in its {what} that isn't from {Plain(least)} to {Plain(most)}.");
                keys.Add(new(seconds, value, ease));
            }
            if (rest is { } end && Math.Abs(keys[^1].Value - end) > 0.001) throw Wrong($"has to end its {what} at {Plain(end)}, where it rests.");
            return keys;
        }
    }

    private static double? Number(JsonElement e) => e.ValueKind == JsonValueKind.Number && e.TryGetDouble(out var n) && double.IsFinite(n) ? n : null;

    private static string Plain(double n) => n.ToString(CultureInfo.InvariantCulture);

    private static string Short(string text) => text.Length > 40 ? text[..40] + "…" : text;
}

/// <summary>
/// One shape of an icon: an SVG path, drawn as a line or filled, and what it does on a hover and a click.
/// <paramref name="OriginX"/>, <paramref name="OriginY"/>: the point it turns and grows about.
/// </summary>
public sealed record ModuleIconPart(string Path, bool Fill, bool EvenOdd, double Opacity, double OriginX, double OriginY, ModuleIconMotion? Hover, ModuleIconMotion? Click);

/// <summary>How a part moves: a track of steps for each of x, y, turn, scale, scaleX, scaleY, opacity and draw it uses.</summary>
public sealed record ModuleIconMotion(IReadOnlyDictionary<string, IReadOnlyList<ModuleIconKey>> Tracks);

/// <summary>A value at a time, and how it's come to from the step before.</summary>
public readonly record struct ModuleIconKey(double Seconds, double Value, ModuleIconEase Ease);

public enum ModuleIconEase { Linear, In, Out, InOut, Spring }

/// <summary>Reads an SVG path only to say whether it's one: each command with the numbers it needs, none of them huge.</summary>
internal static class ModuleIconPath
{
    private const double FarOff = 200;

    /// <summary>What's wrong with it, or null.</summary>
    public static string? Problem(string d)
    {
        var at = 0;
        var first = true;
        while (Skip() < d.Length)
        {
            var command = d[at++];
            var needs = char.ToUpperInvariant(command) switch
            {
                'M' or 'L' or 'T' => 2,
                'H' or 'V' => 1,
                'S' or 'Q' => 4,
                'C' => 6,
                'A' => 7,
                'Z' => 0,
                _ => -1,
            };
            if (needs < 0) return $"character {at} isn't one of a path's letters";
            if (first && command is not ('M' or 'm')) return "it has to start with M";
            first = false;
            if (needs == 0) continue;
            do
            {
                for (var i = 0; i < needs; i++)
                {
                    // An arc's two flags are one digit each, and can be written with nothing between them
                    if (needs == 7 && i is 3 or 4 && command is 'A' or 'a')
                    {
                        if (Skip() >= d.Length || d[at] is not ('0' or '1')) return $"the arc at character {at + 1} has a flag that isn't 0 or 1";
                        at++;
                    }
                    else if (Number() is not { } n) return $"\"{command}\" is missing a number at character {at + 1}";
                    else if (Math.Abs(n) > FarOff) return "a number in it is far off the 24×24 grid";
                }
            } while (Skip() < d.Length && (char.IsAsciiDigit(d[at]) || d[at] is '-' or '+' or '.'));
        }
        return first ? "it's empty" : null;

        int Skip()
        {
            while (at < d.Length && d[at] is ' ' or '\t' or '\r' or '\n' or ',') at++;
            return at;
        }

        void Digits(ref int count)
        {
            while (at < d.Length && char.IsAsciiDigit(d[at]))
            {
                at++;
                count++;
            }
        }

        double? Number()
        {
            var from = Skip();
            if (at < d.Length && d[at] is '-' or '+') at++;
            var digits = 0;
            Digits(ref digits);
            if (at < d.Length && d[at] == '.')
            {
                at++;
                Digits(ref digits);
            }
            if (digits == 0) return null;
            if (at < d.Length && d[at] is 'e' or 'E')
            {
                var before = at++;
                if (at < d.Length && d[at] is '-' or '+') at++;
                var power = 0;
                Digits(ref power);
                if (power == 0) at = before;
            }
            return double.TryParse(d.AsSpan(from, at - from), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : null;
        }
    }
}
