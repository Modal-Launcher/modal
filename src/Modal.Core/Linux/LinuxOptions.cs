namespace Modal.Core.Linux;

/// <summary>What the game draws its window through on Linux.</summary>
public enum LinuxDisplay
{
    /// <summary>Whatever Minecraft picks (X11 in the game sandbox).</summary>
    Automatic,
    X11,
    Wayland,
}

/// <summary>
/// Settings › Linux, and an instance's own choices in their place. Everything is off or automatic to begin with: a game
/// started that way gets nothing it wouldn't get from a terminal, except the faster graphics card on a laptop with two.
/// </summary>
public sealed class LinuxOptions
{
    /// <summary>Kept in <see cref="GraphicsCard"/> to leave the choice to the desktop and its drivers.</summary>
    public const string System = "system";

    /// <summary>The graphics card: null (Modal picks), <see cref="System"/>, or a card's PCI address ("0000:01:00.0").</summary>
    public string? GraphicsCard { get; set; }

    /// <summary>Feral's GameMode for as long as the game runs.</summary>
    public bool GameMode { get; set; }

    /// <summary>MangoHud over the game.</summary>
    public bool MangoHud { get; set; }

    /// <summary>OpenGL through Vulkan, with Mesa's Zink driver.</summary>
    public bool Zink { get; set; }

    public LinuxDisplay Display { get; set; }

    // The libraries Minecraft opens its window and plays its sound with: null (its own), "system", or a file.
    public string? Glfw { get; set; }
    public string? OpenAl { get; set; }
    public string? Sdl { get; set; }

    /// <summary>Environment variables for the game, one NAME=value a line.</summary>
    public string? Environment { get; set; }

    /// <summary>A command the game is started through ("gamescope -f --", "prime-run").</summary>
    public string? Wrapper { get; set; }

    public LinuxOptions Copy() => (LinuxOptions)MemberwiseClone();
}
