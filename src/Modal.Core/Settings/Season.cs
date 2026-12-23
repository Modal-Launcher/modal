namespace Modal.Core.Settings;

/// <summary>The times of the year Modal dresses up for.</summary>
public enum Season
{
    Halloween,
    Christmas,
}

/// <summary>When each season is, and whether the player wants it. One at a time.</summary>
public static class Seasons
{
    /// <summary>The season on a local date: Halloween is 31 October, Christmas 20 to 26 December.</summary>
    public static Season? On(DateTime local) => local switch
    {
        { Month: 10, Day: 31 } => Season.Halloween,
        { Month: 12, Day: >= 20 and <= 26 } => Season.Christmas,
        _ => null,
    };

    /// <summary>Whether the player lets it happen: seasonal events on, and this one among them (Settings, Appearance).</summary>
    public static bool Allows(LauncherSettings settings, Season season) => settings.SeasonalEvents && season switch
    {
        Season.Halloween => settings.HalloweenEvent,
        _ => settings.ChristmasEvent,
    };

    /// <summary>
    /// The season to show, if any. <paramref name="forced"/> is what a season's environment variable says: "1" is on
    /// whatever the date (and goes before one the date brings), "0" is off, anything else leaves it to the date.
    /// </summary>
    public static Season? Showing(DateTime local, LauncherSettings settings, Func<Season, string?>? forced = null)
    {
        var all = Enum.GetValues<Season>();
        Season? season = all.Where(s => forced?.Invoke(s) == "1").Select(s => (Season?)s).FirstOrDefault()
                         ?? (On(local) is { } today && forced?.Invoke(today) != "0" ? today : null);
        return season is { } s && Allows(settings, s) ? s : null;
    }
}
