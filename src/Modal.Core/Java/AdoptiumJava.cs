using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Modal.Core.Net;
using Modal.Core.Security;

namespace Modal.Core.Java;

/// <summary>
/// Java for Linux on ARM64, which Mojang has none for: Eclipse Adoptium's builds of the same OpenJDK, from their own
/// servers and checked against the SHA-256 they give.
/// </summary>
internal static class AdoptiumJava
{
    public static string AssetsUrl(int major) =>
        $"https://api.adoptium.net/v3/assets/latest/{major}/hotspot?architecture=aarch64&image_type=jre&os=linux&vendor=eclipse";

    /// <summary>The version to take where Adoptium has no long-supported one of that number (16, which 1.17 names).</summary>
    public static int Nearest(int major) => major switch { <= 8 => 8, < 17 => 17, < 21 => major == 17 ? 17 : 21, < 25 => major == 21 ? 21 : 25, _ => major };

    public static async Task<JavaRuntime> EnsureAsync(string runtimes, string cache, int wanted, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        var major = Nearest(wanted);
        var folder = Path.Combine(runtimes, $"adoptium-{major}");
        var marker = Path.Combine(folder, ".modal-runtime.json");
        var executable = Path.Combine(folder, "bin", "java");
        var source = $"Eclipse Adoptium {major}";

        JsonNode? package;
        try
        {
            package = JsonNode.Parse(await ModalHttp.GetStringAsync(AssetsUrl(major), ct))?[0]?["binary"]?["package"];
        }
        catch (Exception) when (!ct.IsCancellationRequested && File.Exists(marker) && File.Exists(executable))
        {
            return new JavaRuntime(executable, major, source); // offline, or their server is down: the one that's here
        }
        var url = package?["link"]?.GetValue<string>();
        var sha256 = package?["checksum"]?.GetValue<string>();
        if (url is null || sha256 is not { Length: 64 } || !url.StartsWith("https://", StringComparison.Ordinal))
            throw new InvalidOperationException($"Eclipse Adoptium has no Java {major} for this computer. Install one and pick it as this instance's Java.");

        if (File.Exists(marker) && File.Exists(executable)
            && JsonNode.Parse(await File.ReadAllTextAsync(marker, ct))?["sha256"]?.GetValue<string>() == sha256)
            return new JavaRuntime(executable, major, source);

        Directory.CreateDirectory(cache);
        var archive = Path.Combine(cache, $"java-{major}-{Path.GetRandomFileName()}.tar.gz");
        var fresh = folder + "." + Path.GetRandomFileName();
        try
        {
            await Downloader.DownloadAsync(new[] { new DownloadItem(url, archive, null, package!["size"]?.GetValue<long>()) }, progress, ct);
            await using (var file = File.OpenRead(archive))
                if (!Convert.ToHexString(await SHA256.HashDataAsync(file, ct)).Equals(sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"The download of Java {major} didn't match its checksum. Try again later.");

            await UnpackAsync(archive, fresh, ct);
            if (!File.Exists(Path.Combine(fresh, "bin", "java"))) throw new InvalidDataException($"The download of Java {major} has no java in it.");
            await File.WriteAllTextAsync(Path.Combine(fresh, ".modal-runtime.json"),
                JsonSerializer.Serialize(new { sha256, version = package["name"]?.GetValue<string>(), component = $"adoptium-{major}" }), ct);
            // Whole or not at all: only a Java that's all there takes the old one's place.
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
            Directory.Move(fresh, folder);
        }
        finally
        {
            try { File.Delete(archive); } catch (IOException) { }
            try { if (Directory.Exists(fresh)) Directory.Delete(fresh, recursive: true); } catch (IOException) { }
        }
        return new JavaRuntime(executable, major, source);
    }

    /// <summary>Unpacks a .tar.gz without the one folder everything in it is in.</summary>
    internal static async Task UnpackAsync(string archive, string folder, CancellationToken ct)
    {
        Directory.CreateDirectory(folder);
        await using var file = File.OpenRead(archive);
        await using var unzipped = new GZipStream(file, CompressionMode.Decompress);
        await using var tar = new TarReader(unzipped);
        while (await tar.GetNextEntryAsync(copyData: false, ct) is { } entry)
        {
            var name = entry.Name.Replace('\\', '/').TrimStart('.', '/');
            var inner = name.IndexOf('/') is >= 0 and var at ? name[(at + 1)..] : "";
            if (inner.Length == 0) continue;
            var target = Path.GetFullPath(Path.Combine(folder, inner));
            if (!SafePaths.IsInside(target, folder)) continue;
            switch (entry.EntryType)
            {
                case TarEntryType.Directory:
                    Directory.CreateDirectory(target);
                    break;
                case TarEntryType.RegularFile or TarEntryType.V7RegularFile:
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    await entry.ExtractToFileAsync(target, overwrite: true, ct); // (with its permissions)
                    break;
                case TarEntryType.SymbolicLink when !OperatingSystem.IsWindows():
                    // Links point at other files of this Java, never elsewhere on the computer.
                    if (Path.IsPathRooted(entry.LinkName) || !SafePaths.IsInside(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(target)!, entry.LinkName)), folder)) break;
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.CreateSymbolicLink(target, entry.LinkName);
                    break;
            }
        }
    }
}
