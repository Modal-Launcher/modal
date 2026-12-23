using System.Text.RegularExpressions;

namespace Modal.Core.Mods;

/// <summary>
/// A mod's version as people say it: "mc1.21.1-0.15.4-fabric" is 0.15.4. The platforms' names often repeat the Minecraft
/// version and the loader, and the name in the mod's own file doesn't, so the two don't look like the same thing.
/// </summary>
public static partial class ModVersionText
{
    [GeneratedRegex(@"([-+_ ]+)")]
    private static partial Regex Separators();

    public static string Short(string? version, string gameVersion)
    {
        if (string.IsNullOrWhiteSpace(version)) return "";
        var numbers = gameVersion.Split('.');
        var family = numbers.Length > 2 ? string.Join('.', numbers[..2]) : gameVersion; // "1.21", also written "1.21.x"
        bool Extra(string part)
        {
            var plain = part.StartsWith("mc", StringComparison.OrdinalIgnoreCase) ? part[2..] : part;
            return part.ToLowerInvariant() is "fabric" or "forge" or "neoforge" or "quilt" or "mc" || plain == gameVersion || plain == family || plain == family + ".x";
        }
        // Parts at even places, what was between them at odd ones
        var parts = Separators().Split(version.Trim());
        var text = "";
        for (var i = 0; i < parts.Length; i += 2)
            if (parts[i].Length > 0 && !Extra(parts[i])) text += (text.Length > 0 && i > 0 ? parts[i - 1] : "") + parts[i];
        return text.Any(char.IsAsciiDigit) ? text : version.Trim();
    }

    /// <summary>Both the short way, unless that hides what's different about them.</summary>
    public static (string Was, string Now) Pair(string? was, string? now, string gameVersion)
    {
        var (a, b) = (Short(was, gameVersion), Short(now, gameVersion));
        return a == b && was?.Trim() != now?.Trim() ? (was?.Trim() ?? "", now?.Trim() ?? "") : (a, b);
    }
}
