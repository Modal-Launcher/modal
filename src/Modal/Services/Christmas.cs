namespace Modal.Services;

/// <summary>
/// Christmas: from 20 to 26 December (in this PC's own time zone) the built-in themes turn evergreen and gold
/// (ThemeService), the logo goes berry red, snow falls on a few firs in the sidebar, and Home says so. A theme the
/// player made themselves is left as it is.
/// </summary>
public sealed class Christmas : SeasonalEvent
{
    public static Christmas Current { get; } = new();
}
