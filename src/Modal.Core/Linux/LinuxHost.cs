using System.Runtime.InteropServices;

namespace Modal.Core.Linux;

/// <summary>
/// The Linux computer Modal runs on, as its files and environment describe it. Everything Modal asks about Linux goes
/// through here, so a test can hand it a made-up computer (a folder in place of "/").
/// </summary>
public sealed class LinuxHost
{
    private readonly string _root;
    private readonly Func<string, string?> _environment;

    public LinuxHost(string root = "/", Func<string, string?>? environment = null, Architecture? architecture = null)
    {
        _root = root;
        _environment = environment ?? global::System.Environment.GetEnvironmentVariable;
        Architecture = architecture ?? RuntimeInformation.OSArchitecture;
    }

    public static LinuxHost Current { get; } = new();

    public Architecture Architecture { get; }

    /// <summary>Where a path of that computer is ("/sys/class/drm" stays as it is, except in a test).</summary>
    public string At(string path) => _root == "/" ? path : Path.Combine(_root, path.TrimStart('/').Replace('/', Path.DirectorySeparatorChar).Replace(':', Colon));

    // (a test on Windows can't have ":" in the made-up computer's file names, as in "0000:01:00.0")
    private static readonly char Colon = OperatingSystem.IsWindows() ? '\uA789' : ':';

    /// <summary>An environment variable, or null when it isn't set or is empty.</summary>
    public string? Variable(string name) => _environment(name) is { Length: > 0 } value ? value : null;

    public bool FileExists(string path) => File.Exists(At(path));
    public bool FolderExists(string path) => Directory.Exists(At(path));

    /// <summary>A small text file's contents without the line break at its end, or null.</summary>
    public string? Read(string path)
    {
        try { return File.Exists(At(path)) ? File.ReadAllText(At(path)).Trim() : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The names in a folder, in order; none when it isn't there or can't be read.</summary>
    public IReadOnlyList<string> Names(string folder)
    {
        try
        {
            return Directory.Exists(At(folder))
                ? Directory.EnumerateFileSystemEntries(At(folder)).Select(p => Path.GetFileName(p)!.Replace(Colon, ':')).Order(StringComparer.Ordinal).ToList()
                : Array.Empty<string>();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
    }

    /// <summary>Modal runs as a Flatpak, which sees the Flatpak's files instead of the computer's.</summary>
    public bool IsFlatpak => FileExists("/.flatpak-info");

    /// <summary>
    /// Steam Deck's Game Mode and others like it: gamescope is the whole desktop. It shows one window at a time, so
    /// menus and tooltips in windows of their own would take Modal's place or not show at all.
    /// </summary>
    public bool IsGamescope =>
        string.Equals(Variable("XDG_CURRENT_DESKTOP"), "gamescope", StringComparison.OrdinalIgnoreCase)
        || string.Equals(Variable("XDG_SESSION_DESKTOP"), "gamescope", StringComparison.OrdinalIgnoreCase)
        || (Variable("SteamGamepadUI") is not null && Variable("GAMESCOPE_WAYLAND_DISPLAY") is not null);

    /// <summary>There's a Wayland desktop the game could draw to.</summary>
    public bool HasWayland => Variable("WAYLAND_DISPLAY") is not null;

    /// <summary>There's an X server (on a Wayland desktop: XWayland).</summary>
    public bool HasX11 => Variable("DISPLAY") is not null;

    /// <summary>The full path of a command, from PATH; null when it isn't installed. A path is taken as it is.</summary>
    public string? FindCommand(string name)
    {
        if (name.Contains('/')) return FileExists(name) ? name : null;
        return (Variable("PATH") ?? "/usr/local/bin:/usr/bin:/bin").Split(':', StringSplitOptions.RemoveEmptyEntries)
            .Where(folder => folder.StartsWith('/'))
            .Select(folder => folder.TrimEnd('/') + "/" + name)
            .FirstOrDefault(FileExists);
    }

    /// <summary>Folders shared libraries are in, the ones for this processor first.</summary>
    public IEnumerable<string> LibraryFolders()
    {
        var triplet = Architecture switch
        {
            Architecture.X64 => "x86_64-linux-gnu",
            Architecture.Arm64 => "aarch64-linux-gnu",
            Architecture.X86 => "i386-linux-gnu",
            Architecture.Arm => "arm-linux-gnueabihf",
            _ => null,
        };
        var folders = new List<string>();
        if (Variable("LD_LIBRARY_PATH") is { } own) folders.AddRange(own.Split(':').Where(f => f.StartsWith('/')));
        if (IsFlatpak) folders.Add("/app/lib");
        folders.Add("/usr/local/lib");
        if (triplet is not null) folders.AddRange(new[] { "/usr/local/lib/" + triplet, "/usr/lib/" + triplet, "/lib/" + triplet });
        folders.AddRange(new[] { "/usr/lib64", "/lib64", "/usr/lib", "/lib", "/run/current-system/sw/lib" });
        return folders.Select(f => f.TrimEnd('/')).Distinct();
    }

    /// <summary>The first of these libraries that's installed for this processor, or null.</summary>
    public string? FindLibrary(params string[] names) =>
        names.SelectMany(name => LibraryFolders().Select(folder => folder + "/" + name)).FirstOrDefault(FitsProcessor);

    /// <summary>An ELF library made for this processor (a 32-bit one can sit in the very same place on some distributions).</summary>
    public bool FitsProcessor(string path)
    {
        try
        {
            if (!FileExists(path)) return false;
            using var file = File.OpenRead(At(path));
            Span<byte> header = stackalloc byte[20];
            if (file.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) < header.Length) return false;
            if (!header[..4].SequenceEqual("\u007fELF"u8)) return false;
            return (header[18] | header[19] << 8) == Architecture switch
            {
                Architecture.X64 => 62,
                Architecture.Arm64 => 183,
                Architecture.X86 => 3,
                Architecture.Arm => 40,
                _ => -1,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// Whether the drive a folder is on refuses to run anything from it (mounted "noexec", as some hardened systems do
    /// with /tmp and /home).
    /// </summary>
    public bool IsNoExec(string folder)
    {
        var path = folder.TrimEnd('/') + "/";
        (int Length, bool NoExec) nearest = (-1, false);
        foreach (var line in (Read("/proc/self/mounts") ?? "").Split('\n'))
        {
            var parts = line.Split(' ');
            if (parts.Length < 4) continue;
            var mount = Unescape(parts[1]).TrimEnd('/') + "/";
            // (the last of several at one place is the one on top)
            if (path.StartsWith(mount, StringComparison.Ordinal) && mount.Length >= nearest.Length)
                nearest = (mount.Length, parts[3].Split(',').Contains("noexec"));
        }
        return nearest.NoExec;
    }

    // Spaces and tabs in /proc/self/mounts are written as \040 and \011.
    private static string Unescape(string text) => global::System.Text.RegularExpressions.Regex.Replace(text, @"\\([0-7]{3})",
        m => ((char)Convert.ToInt32(m.Groups[1].Value, 8)).ToString());
}
