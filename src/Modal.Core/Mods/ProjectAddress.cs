using System.Text.RegularExpressions;

namespace Modal.Core.Mods;

/// <summary>
/// A project's web address on Modrinth or CurseForge, pasted where a search goes: which platform, the project (a slug,
/// or CurseForge's number), and what kind of project the address says it is (null: it doesn't say).
/// </summary>
public sealed partial record ProjectAddress(ModSource Source, string Project, ContentType? Type)
{
    /// <summary>
    /// A Modrinth plugin's address (modrinth.com/plugin/…). <see cref="Type"/> says mod for it, which is what Modrinth
    /// files plugins as and how an instance takes one; Discover shows it on its Plugins tab instead.
    /// </summary>
    public bool SaysPlugin { get; init; }

    // modrinth.com/mod/sodium, modrinth.com/modpack/fabulously-optimized/versions, modrinth.com/project/AANobbMI
    [GeneratedRegex(@"^(?:https?://)?(?:www\.)?modrinth\.com/(mod|modpack|resourcepack|shader|datapack|plugin|project)/([A-Za-z0-9_.\-]{1,64})(?:[/?#].*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex Modrinth();

    // curseforge.com/minecraft/mc-mods/jei/files, www.curseforge.com/minecraft/modpacks/all-the-mods-9
    [GeneratedRegex(@"^(?:https?://)?(?:[a-z]+\.)?curseforge\.com/minecraft/(mc-mods|modpacks|texture-packs|shaders|worlds|data-packs)/([A-Za-z0-9_\-]{1,128})(?:[/?#].*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex CurseForge();

    // curseforge.com/projects/238222 (an old-style address, by number)
    [GeneratedRegex(@"^(?:https?://)?(?:[a-z]+\.)?curseforge\.com/projects/(\d{1,10})(?:[/?#].*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex CurseForgeNumber();

    /// <summary>The link in <paramref name="text"/>, if all of it is one (with or without https://); otherwise null.</summary>
    public static ProjectAddress? Parse(string? text)
    {
        var t = text?.Trim();
        if (string.IsNullOrEmpty(t) || t.Contains(' ')) return null;
        if (Modrinth().Match(t) is { Success: true } m)
            return new ProjectAddress(ModSource.Modrinth, m.Groups[2].Value, m.Groups[1].Value.ToLowerInvariant() switch
            {
                "mod" or "plugin" => ContentType.Mod,
                "modpack" => ContentType.Modpack,
                "resourcepack" => ContentType.ResourcePack,
                "shader" => ContentType.Shader,
                "datapack" => ContentType.DataPack,
                _ => null,
            }) { SaysPlugin = m.Groups[1].Value.Equals("plugin", StringComparison.OrdinalIgnoreCase) };
        if (CurseForge().Match(t) is { Success: true } c)
            return new ProjectAddress(ModSource.CurseForge, c.Groups[2].Value, c.Groups[1].Value.ToLowerInvariant() switch
            {
                "modpacks" => ContentType.Modpack,
                "texture-packs" => ContentType.ResourcePack,
                "shaders" => ContentType.Shader,
                "worlds" => ContentType.World,
                "data-packs" => ContentType.DataPack,
                _ => ContentType.Mod,
            });
        if (CurseForgeNumber().Match(t) is { Success: true } n) return new ProjectAddress(ModSource.CurseForge, n.Groups[1].Value, null);
        return null;
    }

    /// <summary>The project the link is to, or null if the platform doesn't know it.</summary>
    public async Task<ModSearchHit?> ResolveAsync(ModrinthClient modrinth, CurseForgeClient curseForge, CancellationToken ct = default)
    {
        if (Source == ModSource.Modrinth) return (await modrinth.GetProjectsAsync(new[] { Project }, ct)).FirstOrDefault();
        if (Project.All(char.IsDigit)) return (await curseForge.GetProjectsAsync(new[] { Project }, ct)).FirstOrDefault();
        return await curseForge.FindBySlugAsync(Project, Type ?? ContentType.Mod, ct);
    }
}
