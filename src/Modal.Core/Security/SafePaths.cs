using System.Text.RegularExpressions;

namespace Modal.Core.Security;

/// <summary>
/// Checks for names and paths that come from outside Modal (a modpack, an archive, a server's files, a website): that
/// they stay where they're meant to and can't climb out with "..", a drive letter or a network path.
/// </summary>
public static partial class SafePaths
{
    /// <summary>
    /// Case folding used by the file system here: Windows and the usual macOS volumes ignore case, while Linux does
    /// not. Comparing paths with the wrong rule can either reject a real file or treat two different files as one.
    /// </summary>
    public static StringComparison PathComparison =>
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>
    /// Whether <paramref name="path"/> is inside <paramref name="root"/> (not the root itself). Both are made full first,
    /// and the root ends in a separator, so "C:\Modal\instances-evil" isn't taken for inside "C:\Modal\instances".
    /// </summary>
    public static bool IsInside(string path, string root)
    {
        var full = Path.GetFullPath(path);
        var folder = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return full.StartsWith(folder, PathComparison);
    }

    /// <summary>
    /// Whether two paths name the same file here, and both are made full first so relative spellings compare correctly.
    /// </summary>
    public static bool SameFile(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), PathComparison);

    /// <summary>
    /// A path on another computer ("\\server\share"), however it's written: Windows takes either slash, in any mix, and
    /// "\??\UNC\server" too. Opening one signs in to that computer, giving it a hash of the player's Windows password.
    /// </summary>
    public static bool IsNetworkPath(string path)
        => (path.Length > 1 && path[0] is '\\' or '/' && path[1] is '\\' or '/') || path.StartsWith(@"\??\", StringComparison.Ordinal);

    /// <summary>
    /// One plain name for a file or folder: not empty, not "." or "..", no separators, no drive or stream (':'), none of
    /// the characters Windows forbids, and not ending in a dot or space (which Windows quietly drops).
    /// </summary>
    public static bool IsSafeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 255 || name is "." or "..") return false;
        if (name.EndsWith('.') || name.EndsWith(' ')) return false;
        return name.IndexOfAny(Forbidden) < 0;
    }

    private static readonly char[] Forbidden = Path.GetInvalidFileNameChars().Concat(new[] { '/', '\\', ':', '*', '?', '"', '<', '>', '|' }).Distinct().ToArray();

    /// <summary>
    /// A version as Minecraft, its loaders and servers write them ("1.21.1", "0.16.9", "47.2.0", "21.1.72-beta",
    /// "1.20.1-forge-47.2.0", "24w14a", "1.14 Pre-Release 2", "b1.1_01"): it goes into file names and download
    /// addresses, so nothing else is let through.
    /// </summary>
    public static bool IsSafeVersion(string? version)
        => version is { Length: > 0 and <= 96 } && Version().IsMatch(version) && !version.Contains("..")
           && !version.EndsWith('.') && !version.EndsWith(' ');

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._+ -]*\z")]
    private static partial Regex Version();

    /// <summary>Throws when <paramref name="version"/> isn't one <see cref="IsSafeVersion"/> accepts.</summary>
    public static string RequireVersion(string? version, string what = "version")
        => IsSafeVersion(version) ? version! : throw new InvalidDataException($"The {what} \"{Shorten(version)}\" isn't a valid version.");

    private static string Shorten(string? text) => text is null ? "" : text.Length > 40 ? text[..40] + "…" : text;
}
