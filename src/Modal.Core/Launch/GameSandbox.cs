using System.Text.Json;
using System.Text.Json.Serialization;

namespace Modal.Core.Launch;

/// <summary>
/// Running the game in an OS sandbox (Settings › Game › Sandbox): Windows AppContainer, macOS Seatbelt, or on Linux
/// Bubblewrap or the Flatpak portal. The work is done by <c>modal-sandbox</c>, a small helper shipped next to Modal
/// that's built on Modrinth's <c>modrinth-sandbox</c> library (MIT OR Apache-2.0; see THIRD-PARTY-NOTICES.md).
/// </summary>
/// <remarks>
/// In the sandbox the game can change only its instance folder and a shared home folder of its own, and can't read
/// the rest of the user's files (browser data, other launchers' logins, documents). It gets a stand-in for the
/// account's access token, so a mod can't steal the login. Mods that read files outside the instance may not work.
/// </remarks>
public static class GameSandbox
{
    /// <summary>The helper's exit code when the sandbox (not the game) failed; its error line starts with <see cref="ErrorPrefix"/>.</summary>
    public const int SandboxFailedExitCode = 87;

    public const string ErrorPrefix = "[Modal sandbox]";

    private static string HelperName => OperatingSystem.IsWindows() ? "modal-sandbox.exe" : "modal-sandbox";

    /// <summary>The helper next to Modal, or null when this build doesn't have one.</summary>
    public static string? FindHelper()
    {
        var path = Path.Combine(AppContext.BaseDirectory, HelperName);
        return File.Exists(path) ? path : null;
    }

    /// <summary>The game's home folder in the sandbox, shared by every sandboxed instance (mods keep global settings there).</summary>
    public static string HomeDirectory(ModalPaths paths) => Path.Combine(paths.Root, "sandbox", "home");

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
        public required List<string> JvmArgs { get; init; }
        public required string MainClass { get; init; }
        public required List<string> GameArgs { get; init; }
        public required string TokenPlaceholder { get; init; }
        public required string AccountUuid { get; init; }
        public required string AccessToken { get; init; }
    }

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>One line of JSON, as the helper reads it.</summary>
    public static string Serialize(Launch launch) => JsonSerializer.Serialize(launch, Options);
}
