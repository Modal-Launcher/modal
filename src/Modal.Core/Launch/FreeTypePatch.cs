using System.IO.Compression;
using System.Runtime.InteropServices;
using Modal.Core.Minecraft;
using Modal.Core.Net;
using Modal.Core.Util;

namespace Modal.Core.Launch;

/// <summary>
/// The fix for the FreeType font exploit ("minecraft2shell", November 2026): a server's resource pack with a crafted
/// TrueType font could run code on the player's PC through the FreeType library the game loads. Mojang rebuilt
/// FreeType (2.15.0) as <c>lwjgl-freetype 3.4.3-mojang-2.15.0</c>, but only put it in the newest versions; 1.20.5 to
/// 1.21.11 still list the vulnerable 3.3.3 (and snapshots 3.3.2, 3.3.6, 3.4.2). Every game that loads FreeType gets
/// Mojang's patched library from Modal instead, through LWJGL's <c>org.lwjgl.freetype.libname</c> setting: only the
/// native library changes, so the game's own LWJGL code (3.3.2 and later, checked) stays as it is.
/// </summary>
public static class FreeTypePatch
{
    /// <summary>Mojang's patched build, from the 26.3 version file.</summary>
    public const string Version = "3.4.3-mojang-2.15.0";

    /// <summary>The JVM setting LWJGL reads for where FreeType is.</summary>
    public const string LibraryProperty = "org.lwjgl.freetype.libname";

    private const string Artifact = "org.lwjgl:lwjgl-freetype:";

    /// <summary>One platform's natives jar: its classifier, checksum and size (Mojang's), and the library inside it.</summary>
    private sealed record Native(string Classifier, string Sha1, long Size, string Entry);

    // Exactly as Mojang's 26.3 version file lists them (libraries.minecraft.net). Mojang has no build for 32-bit
    // Windows, or for Linux on ARM.
    private static readonly Native WindowsX64 = new("natives-windows", "f85d0f5acaa594f9e93d657f8feff85d6a427b6a", 1190826,
        "windows/x64/org/lwjgl/freetype/freetype.dll");
    private static readonly Native WindowsArm64 = new("natives-windows-arm64", "5f475c76490bb368f235017985d8d9dc6b5b5121", 1043884,
        "windows/arm64/org/lwjgl/freetype/freetype.dll");
    private static readonly Native LinuxX64 = new("natives-linux", "f20ae220999240d484896d839694b02c2a655608", 1423204,
        "linux/x64/org/lwjgl/freetype/libfreetype.so");
    private static readonly Native MacX64 = new("natives-macos", "6a46815640d9ce43533200986a330642a96e9590", 1225020,
        "macos/x64/org/lwjgl/freetype/libfreetype.dylib");
    private static readonly Native MacArm64 = new("natives-macos-arm64", "95ef1d3420179187f0b5e1ba947329b539e73412", 1125234,
        "macos/arm64/org/lwjgl/freetype/libfreetype.dylib");

    private static Native? For(Architecture arch)
    {
        if (OperatingSystem.IsWindows()) return arch switch { Architecture.X64 => WindowsX64, Architecture.Arm64 => WindowsArm64, _ => null };
        if (OperatingSystem.IsMacOS()) return arch switch { Architecture.X64 => MacX64, Architecture.Arm64 => MacArm64, _ => null };
        if (OperatingSystem.IsLinux()) return arch == Architecture.X64 ? LinuxX64 : null;
        return null;
    }

    /// <summary>The lwjgl-freetype version a game loads ("3.3.3"), or null for one without FreeType (1.20.4 and older).</summary>
    public static string? ShippedVersion(IEnumerable<ResolvedLibrary> libraries) =>
        libraries.Select(l => l.Name)
            .Where(n => n.StartsWith(Artifact, StringComparison.Ordinal))
            .Select(n => n[Artifact.Length..].Split(':')[0])
            .FirstOrDefault(v => v.Length > 0);

    /// <summary>
    /// Puts Mojang's patched FreeType on this PC (downloaded once, checked against Mojang's checksum) and returns the
    /// library's path for <see cref="LibraryProperty"/>, or null when Mojang has no build for this system.
    /// </summary>
    /// <param name="javaPath">The Java the game runs on: the library has to match its architecture, not just the PC's.</param>
    public static async Task<string?> EnsureAsync(GameFiles files, string nativesRoot, string javaPath, CancellationToken ct)
    {
        if (For(JavaArchitecture(javaPath)) is not { } native) return null;

        var relative = $"org/lwjgl/lwjgl-freetype/{Version}/lwjgl-freetype-{Version}-{native.Classifier}.jar";
        var jar = files.LibraryPath(relative);
        if (!Matches(jar, native.Sha1))
            await Downloader.DownloadFileAsync(new DownloadItem(GameFiles.MojangLibraries + relative, jar, native.Sha1, native.Size), ct);
        if (!Matches(jar, native.Sha1))
            throw new InvalidDataException($"The patched FreeType download doesn't match Mojang's checksum ({native.Classifier}).");

        // Unpacked once per platform, and replaced only when it isn't exactly the jar's (a running game holds it open).
        var directory = Path.Combine(nativesRoot, "freetype-" + Version, native.Classifier);
        var target = Path.Combine(directory, Path.GetFileName(native.Entry));
        using var zip = ZipFile.OpenRead(jar);
        var entry = zip.GetEntry(native.Entry) ?? throw new InvalidDataException($"The patched FreeType jar has no {native.Entry}.");
        byte[] bytes;
        await using (var stream = entry.Open())
        using (var buffer = new MemoryStream())
        {
            await stream.CopyToAsync(buffer, ct);
            bytes = buffer.ToArray();
        }
        var wanted = Hashing.Sha1Bytes(bytes);
        if (!File.Exists(target) || !string.Equals(Hashing.Sha1File(target), wanted, StringComparison.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(directory);
            var temp = target + "." + Path.GetRandomFileName();
            await File.WriteAllBytesAsync(temp, bytes, ct);
            File.Move(temp, target, overwrite: true);
        }
        return target;
    }

    private static bool Matches(string path, string sha1) => File.Exists(path) && Hashing.Sha1Matches(path, sha1);

    /// <summary>
    /// The architecture a Java runs as. On Windows it's read from java.exe itself (an x64 Java on an ARM PC runs
    /// emulated and needs the x64 library), and on a Mac from java too (Rosetta); on Linux it's taken to be the PC's.
    /// </summary>
    public static Architecture JavaArchitecture(string javaPath)
    {
        var fallback = RuntimeInformation.OSArchitecture;
        if (OperatingSystem.IsMacOS())
            return Mac.MacBinary.Read(javaPath) is not { Count: > 0 } made ? fallback
                : made.Contains(Architecture.Arm64) && Mac.MacHost.Current?.IsAppleSilicon == true ? Architecture.Arm64 : Architecture.X64;
        if (!OperatingSystem.IsWindows()) return fallback;
        try
        {
            using var file = File.OpenRead(javaPath);
            using var reader = new BinaryReader(file);
            file.Position = 0x3C;
            var header = reader.ReadInt32();
            file.Position = header;
            if (reader.ReadUInt32() != 0x00004550) return fallback; // "PE\0\0"
            return reader.ReadUInt16() switch
            {
                0x8664 => Architecture.X64,
                0xAA64 => Architecture.Arm64,
                0x014C => Architecture.X86,
                _ => fallback,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or EndOfStreamException)
        {
            return fallback;
        }
    }
}
