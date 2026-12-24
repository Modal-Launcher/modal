using System.Text.Json.Nodes;
using Modal.Core.Launch;
using Modal.Core.Net;
using Modal.Core.Security;
using Modal.Core.Util;

namespace Modal.Core.Loaders;

/// <summary>Forge and NeoForge: both ship an installer jar whose profile Modal executes itself.</summary>
public sealed class ForgeProvider : ILoaderProvider
{
    private const string ForgeMetadataUrl = "https://files.minecraftforge.net/net/minecraftforge/forge/maven-metadata.json";
    private const string ForgePromotionsUrl = "https://files.minecraftforge.net/net/minecraftforge/forge/promotions_slim.json";
    private const string ForgeMaven = "https://maven.minecraftforge.net/net/minecraftforge/forge";
    private const string NeoForgeVersionsUrl = "https://maven.neoforged.net/api/maven/versions/releases/net/neoforged/neoforge";
    private const string NeoForgeMaven = "https://maven.neoforged.net/releases/net/neoforged/neoforge";

    private ForgeProvider(LoaderType type)
    {
        Type = type;
    }

    public static ForgeProvider Forge() => new(LoaderType.Forge);
    public static ForgeProvider NeoForge() => new(LoaderType.NeoForge);

    public LoaderType Type { get; }

    public Task<IReadOnlyList<LoaderVersion>> GetVersionsAsync(string minecraftVersion, CancellationToken ct = default)
        => Type == LoaderType.Forge ? GetForgeVersionsAsync(minecraftVersion, ct) : GetNeoForgeVersionsAsync(minecraftVersion, ct);

    private static async Task<IReadOnlyList<LoaderVersion>> GetForgeVersionsAsync(string mc, CancellationToken ct)
    {
        var metadata = JsonNode.Parse(await ModalHttp.GetStringAsync(ForgeMetadataUrl, ct));
        var entries = metadata?[mc]?.AsArray();
        if (entries is null) return Array.Empty<LoaderVersion>();

        string? recommended = null, latest = null;
        try
        {
            var promos = JsonNode.Parse(await ModalHttp.GetStringAsync(ForgePromotionsUrl, ct))?["promos"];
            recommended = promos?[$"{mc}-recommended"]?.GetValue<string>();
            latest = promos?[$"{mc}-latest"]?.GetValue<string>();
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Promotions are a nicety; the version list is enough.
        }

        var prefix = mc + "-";
        return entries
            .Select(e => e?.GetValue<string>())
            .Where(v => v is not null && v.StartsWith(prefix, StringComparison.Ordinal))
            .Select(v => v![prefix.Length..])
            .OrderByDescending(v => v, VersionComparer.Instance)
            .Select(v =>
            {
                var core = v.Split('-')[0];
                return new LoaderVersion(v, Stable: true, Recommended: core == recommended || (recommended is null && core == latest));
            })
            .ToList();
    }

    private static async Task<IReadOnlyList<LoaderVersion>> GetNeoForgeVersionsAsync(string mc, CancellationToken ct)
    {
        var prefix = NeoForgePrefix(mc);
        if (prefix is null) return Array.Empty<LoaderVersion>();

        var node = JsonNode.Parse(await ModalHttp.GetStringAsync(NeoForgeVersionsUrl, ct));
        var versions = node?["versions"]?.AsArray()
            .Select(v => v?.GetValue<string>())
            .Where(v => v is not null && v.StartsWith(prefix, StringComparison.Ordinal))
            .Select(v => v!)
            .OrderByDescending(v => v, VersionComparer.Instance)
            .ToList() ?? new List<string>();

        var list = versions
            .Select(v => new LoaderVersion(v, Stable: !v.Contains("beta", StringComparison.OrdinalIgnoreCase) && !v.Contains("alpha", StringComparison.OrdinalIgnoreCase)))
            .ToList();
        var recommended = list.FirstOrDefault(v => v.Stable) ?? list.FirstOrDefault();
        return list.Select(v => v == recommended ? v with { Recommended = true } : v).ToList();
    }

    /// <summary>
    /// NeoForge versions encode the Minecraft version: 1.21.1 → "21.1.", 1.21 → "21.0.",
    /// and from 26.1 on the full Minecraft version is used: 26.1 → "26.1.0.", 26.1.2 → "26.1.2.".
    /// NeoForge for 1.20.1 used a different artifact and is not supported.
    /// </summary>
    public static string? NeoForgePrefix(string mc)
    {
        var parts = mc.Split('.');
        if (parts.Any(p => !int.TryParse(p, out _))) return null; // snapshots

        if (parts[0] == "1")
        {
            if (parts.Length < 2) return null;
            var minor = int.Parse(parts[1]);
            var patch = parts.Length > 2 ? int.Parse(parts[2]) : 0;
            if (minor < 20 || (minor == 20 && patch < 2)) return null;
            return $"{minor}.{patch}.";
        }

        // Year-based versions (26.1, 26.1.2, ...)
        return parts.Length switch
        {
            2 => $"{parts[0]}.{parts[1]}.0.",
            3 => $"{parts[0]}.{parts[1]}.{parts[2]}.",
            _ => null,
        };
    }

    /// <summary>
    /// Forge's own name for a version. Up to Minecraft 1.12.2 there can be something behind the number ("10.13.4.1614-1.7.10"),
    /// which packs and other launchers leave out.
    /// </summary>
    private static async Task<string> ForgeNameAsync(string mc, string version, CancellationToken ct)
    {
        if (!Version.TryParse(mc, out var game) || game >= new Version(1, 13)) return version;
        try
        {
            return NameIn((await GetForgeVersionsAsync(mc, ct)).Select(v => v.Version).ToList(), version);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return version; // the download says what's wrong
        }
    }

    /// <summary>The name in a list that's this version's: the same, or the same with something behind it.</summary>
    internal static string NameIn(IReadOnlyList<string> names, string version) =>
        names.Contains(version) ? version : names.FirstOrDefault(n => n.StartsWith(version + "-", StringComparison.Ordinal)) ?? version;

    public async Task<string> InstallAsync(string minecraftVersion, string loaderVersion, LoaderInstallContext context, CancellationToken ct = default)
    {
        var name = LoaderInfo.DisplayName(Type);
        // Both go into the address and name of an installer that's then run: only plain versions (a modpack could name
        // "../../something").
        SafePaths.RequireVersion(minecraftVersion, "Minecraft version");
        SafePaths.RequireVersion(loaderVersion, name + " version");
        context.Progress?.Report(new LaunchProgress($"Downloading {name} installer"));

        string url, file;
        if (Type == LoaderType.Forge)
        {
            var full = $"{minecraftVersion}-{await ForgeNameAsync(minecraftVersion, loaderVersion, ct)}";
            url = $"{ForgeMaven}/{full}/forge-{full}-installer.jar";
            file = $"forge-{full}-installer.jar";
        }
        else
        {
            url = $"{NeoForgeMaven}/{loaderVersion}/neoforge-{loaderVersion}-installer.jar";
            file = $"neoforge-{loaderVersion}-installer.jar";
        }

        var installer = Path.Combine(context.Paths.Cache, "installers", file);
        await Downloader.DownloadAsync(new[] { new DownloadItem(url, installer) }, null, ct);

        context.Progress?.Report(new LaunchProgress($"Installing {name} {loaderVersion}"));
        return await ForgeInstallerRunner.InstallAsync(installer, minecraftVersion, context, ct);
    }
}
