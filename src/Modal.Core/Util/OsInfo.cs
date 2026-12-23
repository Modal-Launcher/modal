using System.Runtime.InteropServices;

namespace Modal.Core.Util;

/// <summary>Operating system facts in the vocabulary used by Mojang's version files.</summary>
public static class OsInfo
{
    /// <summary><c>windows</c>, <c>osx</c> or <c>linux</c>.</summary>
    public static string MojangName { get; internal set; } =
        OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "osx" : "linux";

    public static string Version { get; } = Environment.OSVersion.Version.ToString();

    public static string ClasspathSeparator => MojangName == "windows" ? ";" : ":";

    /// <summary>Value substituted for <c>${arch}</c> in legacy natives classifiers.</summary>
    public static string NativesArch => Environment.Is64BitOperatingSystem ? "64" : "32";

    public static bool MatchesArch(string arch) => arch.ToLowerInvariant() switch
    {
        "x86" => RuntimeInformation.OSArchitecture == Architecture.X86,
        "x86_64" or "amd64" or "x64" => RuntimeInformation.OSArchitecture == Architecture.X64,
        "arm64" or "aarch64" => RuntimeInformation.OSArchitecture == Architecture.Arm64,
        "arm" or "arm32" => RuntimeInformation.OSArchitecture == Architecture.Arm,
        _ => false,
    };

    /// <summary>Platform key used by Mojang's Java runtime index, or null when unsupported.</summary>
    public static string? JavaRuntimePlatform
    {
        get
        {
            var arch = RuntimeInformation.OSArchitecture;
            if (OperatingSystem.IsWindows())
                return arch switch { Architecture.X64 => "windows-x64", Architecture.X86 => "windows-x86", Architecture.Arm64 => "windows-arm64", _ => null };
            if (OperatingSystem.IsMacOS())
                return Mac.MacHost.Current?.IsAppleSilicon == true ? "mac-os-arm64" : "mac-os";
            if (OperatingSystem.IsLinux())
                return arch switch { Architecture.X64 => "linux", Architecture.X86 => "linux-i386", _ => null };
            return null;
        }
    }

    /// <summary>Total physical memory in megabytes (best effort; falls back to 8 GB).</summary>
    public static int TotalMemoryMb
    {
        get
        {
            try
            {
                var bytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
                if (bytes > 0) return (int)(bytes / (1024 * 1024));
            }
            catch
            {
                // ignored - fall through to default
            }
            return 8192;
        }
    }
}
