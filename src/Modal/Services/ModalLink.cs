using System.Text.RegularExpressions;
using Modal.Core.Install;
using Modal.Core.Mods;

namespace Modal.Services;

/// <summary>
/// A <c>modal://</c> link, as a website opens Modal with ("Install with Modal"):
/// <code>modal://install/&lt;project&gt;[?version=&lt;version&gt;][&amp;source=modrinth|curseforge]</code>
/// On Modrinth (the default) the project is its id or slug ("AANobbMI" or "sodium") and the version one of its version
/// ids; on CurseForge both are numbers (the project's id, and a file's id). Without a version Modal picks the newest
/// that fits. Nothing in a link installs anything by itself: Modal always shows what it is and asks first.
/// </summary>
public sealed partial record ModalLink(string ProjectId, string? VersionId, ModSource Source = ModSource.Modrinth)
{
    // Modrinth ids and slugs: letters, digits, '-', '_' and '.', at most 64 characters. CurseForge's: digits.
    // Anything else isn't a link Modal acts on.
    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,64}\z")]
    private static partial Regex ModrinthId();

    [GeneratedRegex(@"^[0-9]{1,12}\z")]
    private static partial Regex CurseForgeId();

    public static bool IsLink(string? text) =>
        text is not null && text.StartsWith(InstallInfo.Protocol + ":", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The full path of a module's file Modal was opened with (double-clicked; some desktops hand it over as a file://
    /// address), or null. Only that it's there and named like one: what's in it is read, shown and asked about later.
    /// </summary>
    public static string? ModuleFile(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 2000) return null;
        try
        {
            if (text.StartsWith("file://", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(text, UriKind.Absolute, out var uri)) text = uri.LocalPath;
            return Core.Modules.ModuleStore.IsPackage(text) && File.Exists(text) ? Path.GetFullPath(text) : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            return null;
        }
    }

    /// <summary>Reads a link; null for anything that isn't a valid install link.</summary>
    public static ModalLink? Parse(string? text)
    {
        if (!IsLink(text) || !Uri.TryCreate(text!.Trim(), UriKind.Absolute, out var uri)) return null;
        if (!uri.Host.Equals("install", StringComparison.OrdinalIgnoreCase)) return null;

        var query = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2))
            .Where(p => p.Length == 2)
            .GroupBy(p => Uri.UnescapeDataString(p[0]).ToLowerInvariant())
            .ToDictionary(g => g.Key, g => Uri.UnescapeDataString(g.First()[1].Replace('+', ' ')));

        var source = ModSource.Modrinth;
        if (query.TryGetValue("source", out var named))
        {
            if (named.Equals("curseforge", StringComparison.OrdinalIgnoreCase)) source = ModSource.CurseForge;
            else if (!named.Equals("modrinth", StringComparison.OrdinalIgnoreCase)) return null;
        }
        var id = source == ModSource.CurseForge ? CurseForgeId() : ModrinthId();

        // The project in the path (modal://install/sodium), or as ?project= for sites that prefer that.
        var project = Uri.UnescapeDataString(uri.AbsolutePath.Trim('/'));
        if (project.Length == 0 && query.TryGetValue("project", out var given)) project = given;
        if (!id.IsMatch(project)) return null;

        query.TryGetValue("version", out var version);
        if (string.IsNullOrEmpty(version)) version = null;
        else if (!id.IsMatch(version)) return null;

        return new ModalLink(project, version, source);
    }

    /// <summary>The link to a friend's list of mods: <c>modal://mods/&lt;code&gt;</c>.</summary>
    public static string ForMods(string code) => $"{InstallInfo.Protocol}://mods/{code}";

    /// <summary>
    /// The same as an address that can be clicked in a chat: a page of Modal's website that opens <see cref="ForMods"/>, or
    /// says how to get Modal. The code comes after the #, which browsers keep to themselves: the website never gets it.
    /// </summary>
    public static string ForFriends(string code) => "https://modallauncher.com/join#" + code;

    /// <summary>Whether a link is one of those (what's behind its code is looked up, shown and asked about before anything is used).</summary>
    public static bool IsForMods(string? text) => text is { Length: <= 2000 } && text.TrimStart().StartsWith(ForMods(""), StringComparison.OrdinalIgnoreCase);

    /// <summary>The platform's name, as Modal shows it.</summary>
    public string SourceName => Source == ModSource.CurseForge ? "CurseForge" : "Modrinth";

    public override string ToString()
    {
        var query = new List<string>();
        if (VersionId is not null) query.Add("version=" + VersionId);
        if (Source == ModSource.CurseForge) query.Add("source=curseforge");
        return $"{InstallInfo.Protocol}://install/{ProjectId}{(query.Count > 0 ? "?" + string.Join("&", query) : "")}";
    }
}
