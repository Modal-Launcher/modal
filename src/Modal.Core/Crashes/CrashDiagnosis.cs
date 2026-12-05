using Modal.Core.Instances;

namespace Modal.Core.Crashes;

/// <summary>What kind of problem it is (picks the popup's icon).</summary>
public enum CrashCategory
{
    Memory,
    Java,
    GameFiles,
    Mods,
    Graphics,
    Settings,
    World,
    System,
}

/// <summary>What the Fix button does.</summary>
public enum CrashFixKind
{
    /// <summary>Nothing Modal can do itself; the popup only explains.</summary>
    None,
    RaiseMemory,
    LowerMemory,
    ResetJvmArguments,
    UseBundledJava,
    RepairJava,
    RepairGameFiles,
    /// <summary>Delete broken files (<see cref="CrashFix.Targets"/>, full paths), then re-check the game files.</summary>
    DeleteAndRepair,
    DisableMods,
    /// <summary>Turn mods that are installed but off back on (<see cref="CrashFix.Targets"/>: their jar paths).</summary>
    EnableMods,
    /// <summary>Mod ids: turned back on when installed but off, otherwise installed from Modrinth or CurseForge.</summary>
    InstallMods,
    UpdateMods,
    UpdateLoader,
    ResetConfigFiles,
    ResetOptions,
    DisableShaders,
    ResetResourcePacks,
    LowerGraphics,
    DisableEarlyWindow,
    /// <summary>Turn off Settings › Game › Sandbox the game.</summary>
    TurnOffSandbox,
    /// <summary>Delete the instance's home folder in the sandbox (GameSandbox.DeleteHome).</summary>
    ResetSandboxHome,
    OpenUri,
    OpenFolder,
}

/// <param name="Kind">What to do.</param>
/// <param name="ButtonText">The button: "Give it 6 GB", "Turn off Sodium".</param>
/// <param name="Summary">What exactly will happen, under the explanation.</param>
/// <param name="Targets">
/// What it's done to: mod jar paths (turn off / update), mod ids (install), file paths (reset, delete), a URI or a folder.
/// </param>
/// <param name="Value">A number it needs (the memory to set, in MB).</param>
public sealed record CrashFix(CrashFixKind Kind, string ButtonText, string Summary, IReadOnlyList<string> Targets, int? Value = null)
{
    public static CrashFix None { get; } = new(CrashFixKind.None, "", "", Array.Empty<string>());

    /// <summary>Whether the button changes something (rather than opening a page or folder).</summary>
    public bool Repairs => Kind is not (CrashFixKind.None or CrashFixKind.OpenUri or CrashFixKind.OpenFolder);
}

/// <param name="Id">Which rule matched (for tests and logs).</param>
/// <param name="Title">One line: "Minecraft ran out of memory".</param>
/// <param name="Explanation">What happened, in plain English.</param>
/// <param name="Evidence">The log line it was recognised by, if one helps.</param>
public sealed record CrashDiagnosis(string Id, CrashCategory Category, string Title, string Explanation, CrashFix Fix, string? Evidence = null);

/// <summary>Everything known about the crash.</summary>
public sealed class CrashInput
{
    public required Instance Instance { get; init; }

    /// <summary>The game's output, the crash report and the JVM's crash file, one after another.</summary>
    public required string Text { get; init; }

    /// <summary>Just the crash report, when there is one (its "Description" and suspects are the best clue).</summary>
    public string? CrashReport { get; init; }

    /// <summary>The JVM's own crash file (hs_err_pid), when the game died outside Java.</summary>
    public string? JvmCrashLog { get; init; }

    public int ExitCode { get; init; }

    /// <summary>The memory the game had (MB).</summary>
    public int MemoryMb { get; init; }

    /// <summary>The computer's memory (MB), to know how much more there is to give.</summary>
    public int SystemMemoryMb { get; init; }

    /// <summary>The Java arguments in use (the instance's or the default ones).</summary>
    public string? JvmArguments { get; init; }

    /// <summary>The Java chosen by the player instead of the one Modal downloads, if any.</summary>
    public string? CustomJavaPath { get; init; }

    /// <summary>
    /// Why the game sandbox couldn't start the game, as its helper said it (Launch.GameSession.SandboxError): never
    /// read from the game's output or files, which a mod writes.
    /// </summary>
    public string? SandboxError { get; init; }
}
