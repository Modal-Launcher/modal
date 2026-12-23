using System.Text.RegularExpressions;
using Modal.Core.Net;
using Modal.Core.Util;

namespace Modal.Core.Minecraft;

/// <summary>
/// Minecraft on Linux with an ARM64 processor (a Raspberry Pi 5, an Ampere or Snapdragon computer, Asahi). Mojang only
/// lists the libraries' x86 builds there; LWJGL's makers publish ARM64 ones of the same versions on Maven Central,
/// and the game runs on those. LWJGL 2 (1.12.2 and older) never had any.
/// </summary>
public static class Arm64Libraries
{
    public const string MavenCentral = "https://repo1.maven.org/maven2/";

    /// <summary>LWJGL's first version with ARM64 builds. 1.14 to 1.18.2 name 3.2.2, and 1.13 3.1.6: they get this one.</summary>
    private static readonly Version First = new(3, 2, 3);

    /// <summary>Why a game can't run on ARM64, or null.</summary>
    public static string? ProblemOf(IEnumerable<ResolvedLibrary> libraries) =>
        libraries.Any(l => l.Name.StartsWith("org.lwjgl.lwjgl:", StringComparison.Ordinal))
            ? "Minecraft 1.12.2 and older can't run on this computer: LWJGL 2, which they draw with, was never made for ARM64 processors. 1.13 and newer work."
            : null;

    /// <summary>The same libraries with LWJGL's ARM64 builds in place of its x86 ones.</summary>
    public static IReadOnlyList<ResolvedLibrary> Swap(IReadOnlyList<ResolvedLibrary> libraries, Func<string, string> pathOf)
    {
        var result = new List<ResolvedLibrary>();
        var added = new HashSet<string>(StringComparer.Ordinal);
        foreach (var library in libraries)
        {
            var parts = library.Name.Split(':');
            if (parts.Length < 3 || parts[0] != "org.lwjgl") { result.Add(library); continue; }

            // "3.4.3-mojang" is Mojang's build of 3.4.3: the ARM64 half comes from LWJGL's own.
            var made = Version.Parse(Regex.Match(parts[2], @"^\d+\.\d+\.\d+").Value);
            var version = made < First ? First : made;
            var isNatives = library.IsNatives || (parts.Length > 3 && parts[3].StartsWith("natives-", StringComparison.Ordinal));
            if (!isNatives && made >= First)
            {
                result.Add(library); // the Java half is the same for every processor
                continue;
            }
            var classifier = isNatives ? "natives-linux-arm64" : parts.Length > 3 ? parts[3] : null;
            var name = $"org.lwjgl:{parts[1]}:{version}" + (classifier is null ? "" : ":" + classifier);
            if (!added.Add(name)) continue;
            var path = Maven.ToPath(name);
            // On the class path whatever the version: LWJGL unpacks what it needs from there.
            result.Add(new ResolvedLibrary(name, pathOf(path), MavenCentral + path, null, null, IsNatives: false, null));
        }
        return result;
    }

    /// <summary>
    /// Fills in the checksums Maven Central gives for the libraries from there, so a download cut short or damaged is
    /// noticed. Each is asked for once and kept beside its library.
    /// </summary>
    public static async Task<IReadOnlyList<ResolvedLibrary>> WithChecksumsAsync(IReadOnlyList<ResolvedLibrary> libraries, CancellationToken ct) =>
        await Task.WhenAll(libraries.Select(async library =>
        {
            if (library.Sha1 is not null || library.Url?.StartsWith(MavenCentral, StringComparison.Ordinal) != true) return library;
            var kept = library.Path + ".sha1";
            string text;
            if (File.Exists(kept)) text = await File.ReadAllTextAsync(kept, ct);
            else
            {
                text = await ModalHttp.GetStringAsync(library.Url + ".sha1", ct);
                Directory.CreateDirectory(Path.GetDirectoryName(kept)!);
                await File.WriteAllTextAsync(kept, text, ct);
            }
            var sha1 = Regex.Match(text, "^[0-9a-fA-F]{40}").Value;
            return sha1.Length == 40 ? library with { Sha1 = sha1.ToLowerInvariant() } : library;
        }));
}
