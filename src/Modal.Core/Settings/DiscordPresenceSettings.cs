namespace Modal.Core.Settings;

/// <summary>
/// Discord's activity status ("rich presence") for Modal: whether it's on, and what it says under "Modal Launcher". The
/// lines are written with words in braces that are filled in (see <see cref="Modal.Core.Discord.PresenceText"/>).
/// </summary>
public sealed class DiscordPresenceSettings
{
    public const string DefaultDetails = "{instance}";
    public const string DefaultState = "{loader} {version}[ · on {server}]";
    public const string DefaultIdle = "Picking what to play";

    public bool Enabled { get; set; }

    /// <summary>The first line under the name, while a game runs.</summary>
    public string Details { get; set; } = DefaultDetails;

    /// <summary>The second line, while a game runs.</summary>
    public string State { get; set; } = DefaultState;

    /// <summary>The time since the game started ("12:34 elapsed").</summary>
    public bool ShowElapsed { get; set; } = true;

    /// <summary>While Modal is open and nothing is running: show what's written for the screen you're on, rather than nothing.</summary>
    public bool ShowWhileIdle { get; set; }

    /// <summary>What it says anywhere in Modal (and on a screen with nothing of its own in <see cref="ScreenTexts"/>).</summary>
    public string IdleText { get; set; } = DefaultIdle;

    /// <summary>
    /// What it says on one screen instead, by the screen's key ("home", "instances", "discover", "skins", "screenshots",
    /// "servers", "settings"). A screen missing here, or left empty, says <see cref="IdleText"/>.
    /// </summary>
    public Dictionary<string, string> ScreenTexts { get; set; } = new();

    /// <summary>What it says on <paramref name="screen"/>: its own line, else the one for anywhere.</summary>
    public string IdleTextFor(string? screen) =>
        screen is not null && ScreenTexts.TryGetValue(screen, out var own) && !string.IsNullOrWhiteSpace(own) ? own : IdleText;
}
