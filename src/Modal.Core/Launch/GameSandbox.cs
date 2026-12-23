using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Modal.Core.Launch;

/// <summary>
/// Running the game in an OS sandbox (Settings › Game › Sandbox): Windows AppContainer, macOS Seatbelt, or on Linux
/// Bubblewrap or the Flatpak portal. The work is done by <c>modal-sandbox</c>, a small helper shipped next to Modal
/// that's built on Modrinth's <c>modrinth-sandbox</c> library (MIT OR Apache-2.0; see THIRD-PARTY-NOTICES.md).
/// </summary>
/// <remarks>
/// In the sandbox the game can change only its instance folder and a home folder of that instance's own, and can't
/// read the rest of the user's files (browser data, other launchers' logins, documents, other instances). It gets a
/// stand-in for the account's access token, so a mod can't steal the login, and the sandbox's service only signs the
/// game's own requests with the real one (joining servers, chat keys), never account changes. Each instance has its own
/// home folder, only one sandboxed game runs at a time, and on Windows the local network is out of reach unless the
/// player allows it, and it can't log the player off or change system settings. On Linux it can't reach the host's
/// abstract sockets (the session bus among them) where the kernel has Landlock's scoping (6.12), and doesn't start
/// where the session bus is one and the kernel can't. Folders an instance shares through Settings › Sync are its game's
/// to change too. Mods that read files outside the instance may not work.
/// </remarks>
public static class GameSandbox
{
    /// <summary>
    /// The helper's exit code when the sandbox can't run on this computer. Its error line is
    /// <c>[Modal sandbox &lt;tag&gt;] why</c>, with the launch's <see cref="Launch.ErrorTag"/>: the game never sees the
    /// tag, so a mod can't fake the sandbox failing. What the game can change (its home) is repaired before use, so a
    /// mod can't make it fail either.
    /// </summary>
    public const int SandboxFailedExitCode = 87;

    /// <summary>The helper's exit code when another game is already running in the same sandbox (tagged as above).</summary>
    public const int SandboxBusyExitCode = 88;

    /// <summary>The helper's exit code when this launch's files couldn't be prepared (tagged as above).</summary>
    public const int LaunchFilesFailedExitCode = 89;

    /// <summary>
    /// The helper's exit code when it declined to start the game because of something on this computer the game could
    /// reach, or could have set up itself (tagged as above). Turning the sandbox off isn't offered for it.
    /// </summary>
    public const int SandboxRefusedExitCode = 91;

    /// <summary>
    /// The helper's exit code when access an earlier sandboxed game was given couldn't be taken back (Windows, where
    /// every game shares the sandbox), so this one didn't start (tagged as above).
    /// </summary>
    public const int AccessNotRevokedExitCode = 90;

    public const string ErrorPrefix = "[Modal sandbox";

    /// <summary>A new tag for a launch's error lines.</summary>
    public static string NewErrorTag() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    /// <summary>The helper's own error, when <paramref name="line"/> is one (it carries the launch's tag); else null.</summary>
    public static string? HelperError(string line, string tag)
    {
        if (tag.Length == 0) return null;
        var prefix = $"{ErrorPrefix} {tag}] ";
        return line.StartsWith(prefix, StringComparison.Ordinal) ? line[prefix.Length..].Trim() : null;
    }

    private static string HelperName => OperatingSystem.IsWindows() ? "modal-sandbox.exe" : "modal-sandbox";

    /// <summary>The helper next to Modal, or null when this build doesn't have one.</summary>
    public static string? FindHelper()
    {
        var path = Path.Combine(AppContext.BaseDirectory, HelperName);
        return File.Exists(path) ? path : null;
    }

    /// <summary>
    /// An instance's home folder in the sandbox (mods keep global settings there), its own so that one instance's mods
    /// can't change what another's read.
    /// </summary>
    public static string HomeDirectory(ModalPaths paths, Instances.Instance instance) =>
        Path.Combine(paths.Root, "sandbox", "homes", instance.Id);

    /// <summary>
    /// Deletes an instance's sandbox home, whatever the game did to it: links in it are removed (not followed), and
    /// files and folders it made read-only are made deletable first. True when it's gone.
    /// </summary>
    public static bool DeleteHome(ModalPaths paths, Instances.Instance instance) =>
        DeleteFolder(HomeDirectory(paths, instance)) & DeleteFolder(Path.Combine(paths.Root, "sandbox", "assets", instance.Id));

    /// <summary>
    /// The assets folder an instance's sandboxed game is given: links to Modal's own assets (indexes, objects, log
    /// settings), which the game can only read, and a skins folder of the instance's own, the one thing the game writes
    /// there. Kept between launches.
    /// </summary>
    public static string AssetsView(ModalPaths paths, Instances.Instance instance)
    {
        var view = Path.Combine(paths.Root, "sandbox", "assets", instance.Id);
        Directory.CreateDirectory(view);
        if (Directory.Exists(paths.Assets))
        {
            foreach (var folder in Directory.EnumerateDirectories(paths.Assets))
            {
                var name = Path.GetFileName(folder);
                if (name == "skins" || Util.SafeFiles.IsLink(folder)) continue;
                var link = Path.Combine(view, name);
                if (Util.SafeFiles.IsLink(link) || Directory.Exists(link)) continue;
                Instances.InstanceSync.CreateLink(link, folder);
            }
        }
        Directory.CreateDirectory(Path.Combine(view, "skins"));
        return view;
    }

    /// <summary>The home every sandboxed game shared before 1.4.0 (left over from its betas); deleted at a launch.</summary>
    public static void DeleteOldSharedHome(ModalPaths paths) => DeleteFolder(Path.Combine(paths.Root, "sandbox", "home"));

    private static bool DeleteFolder(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return true;
            if (Util.SafeFiles.IsLink(folder)) { Directory.Delete(folder); return true; }
            Instances.InstanceSync.RemoveLinks(folder);
            foreach (var dir in Util.SafeFiles.FoldersIn(folder, recursive: true, ignoreInaccessible: true).Prepend(folder))
            {
                if (OperatingSystem.IsWindows()) File.SetAttributes(dir, FileAttributes.Normal);
                else File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            if (OperatingSystem.IsWindows())
                foreach (var file in Util.SafeFiles.FilesIn(folder, recursive: true, ignoreInaccessible: true))
                    File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(folder, recursive: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// The AppContainer every sandboxed game runs in on Windows. Its file access is the sum of what its running games
    /// were given, so only one sandboxed game runs at a time (the helper holds a lock for it): two would reach each
    /// other's files. One container per instance would need Windows' permission for localhost (the login proxy) per
    /// instance, a prompt each.
    /// </summary>
    public const string WindowsContainerName = "ModalMinecraftSandbox";

    /// <summary>
    /// The sandbox's name for an instance: on Windows the one AppContainer; elsewhere one per instance (the app id the
    /// desktop's portals know the game by, so files handed to one instance aren't open to another's).
    /// </summary>
    public static string ContainerName(Instances.Instance instance)
    {
        if (OperatingSystem.IsWindows()) return WindowsContainerName;
        var hash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(instance.Id));
        return "ModalGame" + Convert.ToHexString(hash, 0, 8);
    }

    /// <summary>
    /// The Java runtime folder the sandbox opens up (all of it, for reading) and runs <c>bin/java</c> from: two folders
    /// above the executable, and only when that's really a Java installation (its <c>release</c> file and its class
    /// library), so a custom Java elsewhere (a java.exe in Documentsin) can't open up a whole folder of the player's.
    /// </summary>
    public static string? JavaHome(string executable)
    {
        var bin = Path.GetDirectoryName(Path.GetFullPath(executable));
        var home = Path.GetDirectoryName(bin);
        if (bin is null || home is null || !string.Equals(Path.GetFileName(bin), "bin", StringComparison.OrdinalIgnoreCase)) return null;
        if (Path.GetPathRoot(home) is { } root && string.Equals(Path.TrimEndingDirectorySeparator(home), Path.TrimEndingDirectorySeparator(root), StringComparison.OrdinalIgnoreCase)) return null;
        var java = OperatingSystem.IsWindows() ? "java.exe" : "java";
        if (!File.Exists(Path.Combine(bin, java))) return null;
        var isJava = File.Exists(Path.Combine(home, "release"))
                     && (File.Exists(Path.Combine(home, "lib", "modules")) || File.Exists(Path.Combine(home, "lib", "rt.jar"))
                         || File.Exists(Path.Combine(home, "jre", "lib", "rt.jar")));
        if (!isJava) return null;
        // Nor the player's own folders, even with a Java unpacked straight into them.
        var personal = new[]
        {
            Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.Desktop,
            Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData,
        }.Select(Environment.GetFolderPath).Where(p => p.Length > 0)
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var trimmed = Path.TrimEndingDirectorySeparator(home);
        return personal.Any(p => string.Equals(Path.TrimEndingDirectorySeparator(p), trimmed, comparison)) ? null : home;
    }

    /// <summary>
    /// Linux with an X display, which the sandbox has to give the game (Minecraft draws through X11, on a Wayland
    /// desktop through XWayland). X11 lets any program see keys pressed in other X11 windows and type into them, which
    /// no sandbox can stop; on a Wayland desktop that's the X11 apps (Modal among them), on an X11 desktop all of them.
    /// </summary>
    public static bool SharesX11Desktop(Linux.LinuxOptions? options = null) =>
        OperatingSystem.IsLinux() && Linux.LinuxHost.Current is { HasX11: true } host
        && !(options?.Display == Linux.LinuxDisplay.Wayland && host.HasWayland);

    /// <summary>Where the helper keeps the files it runs the game with; the game can't write here.</summary>
    public static string LauncherFilesDirectory(ModalPaths paths) => Path.Combine(paths.Root, "sandbox", "launcher");

    public sealed class Launch
    {
        public required string JavaHome { get; init; }
        public required List<string> Classpath { get; init; }
        public required string Natives { get; init; }
        public required string Assets { get; init; }
        public required string Instance { get; init; }
        public required string Home { get; init; }
        public required string LauncherFiles { get; init; }
        public string? LoggingConfig { get; init; }
        public string? LoggingArgument { get; init; }
        public required List<string> ReadOnly { get; init; }

        /// <summary>More folders the game may change: the ones the instance shares with others (Settings › Sync).</summary>
        public List<string> ReadWrite { get; init; } = new();
        public required List<string> JvmArgs { get; init; }
        public required string MainClass { get; init; }
        public required List<string> GameArgs { get; init; }
        public required string TokenPlaceholder { get; init; }
        public required string AccountUuid { get; init; }
        public required string AccessToken { get; init; }

        /// <summary>Marks the helper's own error lines (<see cref="HelperError"/>).</summary>
        public required string ErrorTag { get; init; }

        /// <summary>The sandbox's name (<see cref="GameSandbox.ContainerName"/>); one game runs under it at a time.</summary>
        public required string ContainerName { get; init; }

        /// <summary>Other devices on the local network can be reached, and connections accepted (Windows; Linux always can).</summary>
        public bool AllowLocalNetwork { get; init; }

        /// <summary>Variables for the game beside the ones the sandbox passes on by itself (Linux).</summary>
        public Dictionary<string, string> Environment { get; init; } = new();

        /// <summary>Files the game may never be handed, not even through a file dialog: Modal's logins and settings.</summary>
        public required List<string> Blocked { get; init; }

        /// <summary>Folders the game can't be handed once it runs (Modal's own); what it starts with may be inside.</summary>
        public required List<string> SoftBlocked { get; init; }
    }

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>One line of JSON, as the helper reads it.</summary>
    public static string Serialize(Launch launch) => JsonSerializer.Serialize(launch, Options);
}
