namespace Modal.Services;

/// <summary>
/// Halloween: on 31 October (in this PC's own time zone) Modal dresses up a little. The built-in themes turn pumpkin
/// orange over a night-purple dark (ThemeService), the logo goes orange, a moon and a few bats sit in the sidebar,
/// Home says so, and the offline game becomes Haunted Hollow. A theme the player made themselves is left as it is.
/// </summary>
public sealed class Halloween : SeasonalEvent
{
    public static Halloween Current { get; } = new();
}
