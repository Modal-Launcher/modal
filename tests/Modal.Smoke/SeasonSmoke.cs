using Modal.Core.Settings;

namespace Modal.Smoke;

/// <summary>Which season Modal dresses up for on a date (Seasons), with the player's switches and the variables that force one.</summary>
internal static class SeasonSmoke
{
    private static int _failures;

    private static void Check(string what, Season? got, Season? want)
    {
        var ok = got == want;
        Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {what}{(ok ? "" : $": {got?.ToString() ?? "nothing"}, not {want?.ToString() ?? "nothing"}")}");
        if (!ok) _failures++;
    }

    public static int Run()
    {
        _failures = 0;
        var on = new LauncherSettings();
        static DateTime Day(int month, int day, int hour = 12, int minute = 0) => new(2026, month, day, hour, minute, 0, DateTimeKind.Local);

        Console.WriteLine("Dates");
        Check("30 October: nothing", Seasons.Showing(Day(10, 30, 23, 59), on), null);
        Check("31 October, midnight: Halloween", Seasons.Showing(Day(10, 31, 0), on), Season.Halloween);
        Check("31 October, 23:59: Halloween", Seasons.Showing(Day(10, 31, 23, 59), on), Season.Halloween);
        Check("1 November: nothing", Seasons.Showing(Day(11, 1, 0), on), null);
        Check("19 December, 23:59: nothing", Seasons.Showing(Day(12, 19, 23, 59), on), null);
        Check("20 December, midnight: Christmas", Seasons.Showing(Day(12, 20, 0), on), Season.Christmas);
        Check("25 December: Christmas", Seasons.Showing(Day(12, 25), on), Season.Christmas);
        Check("26 December, 23:59: Christmas", Seasons.Showing(Day(12, 26, 23, 59), on), Season.Christmas);
        Check("27 December, midnight: nothing", Seasons.Showing(Day(12, 27, 0), on), null);
        Check("20 November: nothing", Seasons.Showing(Day(11, 20), on), null);
        Check("the next year too", Seasons.Showing(new DateTime(2027, 12, 24), on), Season.Christmas);

        Console.WriteLine("Switches");
        var none = new LauncherSettings { SeasonalEvents = false };
        var noChristmas = new LauncherSettings { ChristmasEvent = false };
        var noHalloween = new LauncherSettings { HalloweenEvent = false };
        Check("seasonal events off: no Christmas", Seasons.Showing(Day(12, 24), none), null);
        Check("seasonal events off: no Halloween", Seasons.Showing(Day(10, 31), none), null);
        Check("Christmas off: no Christmas", Seasons.Showing(Day(12, 24), noChristmas), null);
        Check("Christmas off: still Halloween", Seasons.Showing(Day(10, 31), noChristmas), Season.Halloween);
        Check("Halloween off: no Halloween", Seasons.Showing(Day(10, 31), noHalloween), null);
        Check("Halloween off: still Christmas", Seasons.Showing(Day(12, 24), noHalloween), Season.Christmas);

        Console.WriteLine("Forced");
        static Func<Season, string?> Force(Season which, string value) => s => s == which ? value : null;
        Check("Christmas forced on in June", Seasons.Showing(Day(6, 1), on, Force(Season.Christmas, "1")), Season.Christmas);
        Check("Halloween forced on in June", Seasons.Showing(Day(6, 1), on, Force(Season.Halloween, "1")), Season.Halloween);
        Check("Christmas forced off on 24 December", Seasons.Showing(Day(12, 24), on, Force(Season.Christmas, "0")), null);
        Check("Halloween forced off on 31 October", Seasons.Showing(Day(10, 31), on, Force(Season.Halloween, "0")), null);
        Check("Christmas forced on over Halloween's day", Seasons.Showing(Day(10, 31), on, Force(Season.Christmas, "1")), Season.Christmas);
        Check("forced on, but switched off in Settings", Seasons.Showing(Day(6, 1), noChristmas, Force(Season.Christmas, "1")), null);
        return _failures;
    }
}
