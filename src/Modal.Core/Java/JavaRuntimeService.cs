using System.Text.Json;
using System.Text.Json.Nodes;
using Modal.Core.Net;
using Modal.Core.Security;
using Modal.Core.Util;

namespace Modal.Core.Java;

public sealed record JavaRuntime(string ExecutablePath, int MajorVersion, string Source);

/// <summary>
/// Downloads and caches the Java runtimes Mojang publishes for the official launcher, so every
/// Minecraft version runs on the Java it was built for without the player installing anything.
/// </summary>
public sealed class JavaRuntimeService
{
    public const string RuntimeIndexUrl =
        "https://launchermeta.mojang.com/v1/products/java-runtime/2ec0cc96c44e5a76b9c8b7c39df7210883d12871/all.json";

    private readonly ModalPaths _paths;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private string? _index;
    private DateTime _indexFetchedAt;

    public JavaRuntimeService(ModalPaths paths)
    {
        _paths = paths;
    }

    /// <summary>Fetches Mojang's list of Java runtimes ahead of time, so the next start doesn't wait on it.</summary>
    public async Task WarmUpAsync(CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            if (_index is not null && DateTime.UtcNow - _indexFetchedAt < TimeSpan.FromMinutes(15)) return;
            _index = await ModalHttp.GetStringAsync(RuntimeIndexUrl, ct);
            _indexFetchedAt = DateTime.UtcNow;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Component used when a version file doesn't name one (very old versions): Java 8.</summary>
    public const string LegacyComponent = "jre-legacy";

    /// <summary>The Mac this is, or null (tests give a made-up one).</summary>
    internal Mac.MacHost? MacHost { get; set; } = Mac.MacHost.Current;

    /// <param name="intel">On a Mac: the game only runs on an Intel Java (<see cref="Mac.MacLaunch.NeedsIntel"/>).</param>
    public async Task<JavaRuntime> EnsureRuntimeAsync(string component, int majorVersion,
        IProgress<DownloadProgress>? progress, CancellationToken ct, bool intel = false)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var dir = Path.Combine(_paths.Runtimes, component);
            var marker = Path.Combine(dir, ".modal-runtime.json");
            var executable = MacHost is null ? ExecutablePath(dir) : MacExecutablePath(dir);
            // Until Mojang's list says which one it is (offline it can't): the one that's here.
            var isIntel = MacHost is { IsAppleSilicon: true } && (intel || !File.Exists(executable));
            if (isIntel) Use(component + Mac.MacHost.IntelSuffix);
            void Use(string folder)
            {
                dir = Path.Combine(_paths.Runtimes, folder);
                marker = Path.Combine(dir, ".modal-runtime.json");
                executable = MacHost is null ? ExecutablePath(dir) : MacExecutablePath(dir);
            }

            // Mojang has no Java for Linux on ARM64: Eclipse Adoptium's build of the same OpenJDK.
            if (OperatingSystem.IsLinux() && System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64)
                return await AdoptiumJava.EnsureAsync(_paths.Runtimes, _paths.Cache, majorVersion, progress, ct);

            var platform = OsInfo.JavaRuntimePlatform
                ?? throw new PlatformNotSupportedException("Modal can't download Java for this platform. Set a custom Java path in Settings.");

            JsonNode? index = null;
            try
            {
                // Asked again at most every 15 minutes (like the version list): a second start soon after doesn't wait on it.
                if (_index is null || DateTime.UtcNow - _indexFetchedAt > TimeSpan.FromMinutes(15) || DateTime.UtcNow < _indexFetchedAt)
                {
                    _index = await ModalHttp.GetStringAsync(RuntimeIndexUrl, ct);
                    _indexFetchedAt = DateTime.UtcNow;
                }
                index = JsonNode.Parse(_index);
            }
            catch (Exception) when (!ct.IsCancellationRequested && File.Exists(executable))
            {
                // Offline but already installed: use what we have.
                if (isIntel && MacHost?.RunsIntel == false) throw new PlatformNotSupportedException(Mac.MacHost.RosettaMissing);
                return new JavaRuntime(executable, majorVersion, $"Mojang {component}");
            }

            if (MacHost is { } mac)
            {
                (platform, var folder) = mac.JavaFor(index, component, intel);
                Use(folder);
                if (platform == "mac-os" && !mac.RunsIntel) throw new PlatformNotSupportedException(Mac.MacHost.RosettaMissing);
            }

            var entry = index?[platform]?[component]?.AsArray().FirstOrDefault()
                ?? throw new InvalidOperationException(
                    $"Mojang doesn't provide Java runtime '{component}' for {platform}. Set a custom Java path for this instance.");

            var manifestUrl = entry["manifest"]?["url"]?.GetValue<string>() ?? throw new InvalidDataException("Runtime has no manifest URL.");
            var manifestSha1 = entry["manifest"]?["sha1"]?.GetValue<string>() ?? "";

            if (File.Exists(marker) && File.Exists(executable))
            {
                var installed = JsonNode.Parse(await File.ReadAllTextAsync(marker, ct))?["manifestSha1"]?.GetValue<string>();
                if (installed == manifestSha1)
                    return new JavaRuntime(executable, majorVersion, $"Mojang {component}");
            }

            // The file list says what every file's hash is, so it's checked against the hash Mojang's index gives for it.
            var manifestBytes = await ModalHttp.GetBytesAsync(manifestUrl, ct);
            if (manifestSha1.Length > 0 && !string.Equals(Hashing.Sha1Bytes(manifestBytes), manifestSha1, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Java's file list for {component} didn't match its checksum. Try again later.");
            var manifest = JsonNode.Parse(manifestBytes)?["files"]?.AsObject()
                ?? throw new InvalidDataException("Runtime manifest has no files.");

            var downloads = new List<DownloadItem>();
            var executables = new List<string>();
            var links = new List<(string Path, string Target)>();

            foreach (var (relative, node) in manifest)
            {
                if (node is null) continue;
                var target = Path.GetFullPath(Path.Combine(dir, relative));
                if (!SafePaths.IsInside(target, dir)) continue;

                switch (node["type"]?.GetValue<string>())
                {
                    case "directory":
                        Directory.CreateDirectory(target);
                        break;
                    case "file":
                        var raw = node["downloads"]?["raw"];
                        if (raw is null) continue;
                        downloads.Add(new DownloadItem(
                            raw["url"]!.GetValue<string>(), target,
                            raw["sha1"]?.GetValue<string>(), raw["size"]?.GetValue<long>()));
                        if (node["executable"]?.GetValue<bool>() == true) executables.Add(target);
                        break;
                    case "link":
                        links.Add((target, node["target"]?.GetValue<string>() ?? ""));
                        break;
                }
            }

            await Downloader.DownloadAsync(downloads, progress, ct);

            if (!OperatingSystem.IsWindows())
            {
                foreach (var file in executables)
                {
                    File.SetUnixFileMode(file, File.GetUnixFileMode(file)
                        | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
                }
                foreach (var (path, target) in links)
                {
                    if (File.Exists(path) || Directory.Exists(path)) continue;
                    // Links point at other files of the runtime, never elsewhere on the PC.
                    if (Path.IsPathRooted(target) || !SafePaths.IsInside(Path.Combine(Path.GetDirectoryName(path)!, target), dir)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.CreateSymbolicLink(path, target);
                }
            }

            var version = entry["version"]?["name"]?.GetValue<string>() ?? "";
            await File.WriteAllTextAsync(marker,
                JsonSerializer.Serialize(new { manifestSha1, version, component }), ct);

            if (!File.Exists(executable))
                throw new FileNotFoundException($"Java was downloaded but {executable} is missing.");

            return new JavaRuntime(executable, majorVersion, $"Mojang {component} ({version})");
        }
        finally
        {
            _lock.Release();
        }
    }

    private static string MacExecutablePath(string runtimeDir) => Path.Combine(runtimeDir, "jre.bundle", "Contents", "Home", "bin", "java");

    public static string ExecutablePath(string runtimeDir)
    {
        if (OperatingSystem.IsWindows()) return Path.Combine(runtimeDir, "bin", "java.exe");
        if (OperatingSystem.IsMacOS()) return MacExecutablePath(runtimeDir);
        return Path.Combine(runtimeDir, "bin", "java");
    }

    /// <summary>Best-effort major version of a user-supplied Java, read from its <c>release</c> file.</summary>
    public static int DetectMajorVersion(string javaExecutable)
    {
        try
        {
            var home = Path.GetDirectoryName(Path.GetDirectoryName(javaExecutable));
            var release = home is null ? null : Path.Combine(home, "release");
            if (release is not null && File.Exists(release))
            {
                foreach (var line in File.ReadLines(release))
                {
                    if (!line.StartsWith("JAVA_VERSION=", StringComparison.Ordinal)) continue;
                    var value = line["JAVA_VERSION=".Length..].Trim('"');
                    var parts = value.Split('.');
                    if (parts[0] == "1" && parts.Length > 1 && int.TryParse(parts[1], out var legacy)) return legacy;
                    if (int.TryParse(parts[0], out var major)) return major;
                }
            }
        }
        catch
        {
            // fall through
        }
        return 0;
    }
}
