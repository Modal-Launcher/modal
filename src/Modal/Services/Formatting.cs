using System.Globalization;

namespace Modal.Services;

public static class Formatting
{
    public static string Relative(DateTimeOffset time)
    {
        var delta = DateTimeOffset.Now - time;
        if (delta < TimeSpan.FromMinutes(1)) return "just now";
        if (delta < TimeSpan.FromHours(1)) return Plural((int)delta.TotalMinutes, "minute") + " ago";
        if (delta < TimeSpan.FromDays(1)) return Plural((int)delta.TotalHours, "hour") + " ago";
        if (delta < TimeSpan.FromDays(2)) return "yesterday";
        if (delta < TimeSpan.FromDays(30)) return Plural((int)delta.TotalDays, "day") + " ago";
        return "on " + Date(time.ToLocalTime().DateTime, d => d.Short, "MMM d, yyyy");
    }

    /// <summary>
    /// A date written the way Modal's language writes it (<see cref="LanguageDates"/>), or with
    /// <paramref name="english"/> when Modal is in English.
    /// </summary>
    public static string Date(DateTime time, Func<LanguageDates, string> pattern, string english)
        => LanguageDates.For(Translation.Current) is { } dates
            ? time.ToString(pattern(dates), dates.Culture)
            : time.ToString(english, CultureInfo.InvariantCulture);

    /// <summary>
    /// How long ago, broadly, in the largest whole unit: "today", "yesterday", "3 days ago", "a week ago",
    /// "2 weeks ago", "a month ago", "5 months ago", "a year ago", "2 years ago". Today and yesterday are calendar days.
    /// </summary>
    public static string Age(DateTimeOffset time)
    {
        var calendarDays = (DateTime.Now.Date - time.ToLocalTime().Date).Days;
        if (calendarDays <= 0) return "today";
        if (calendarDays == 1) return "yesterday";
        var days = (DateTimeOffset.Now - time).TotalDays;
        if (days < 7) return $"{Math.Max(2, (int)days)} days ago";
        if (days < 30) return Ago((int)(days / 7), "week");
        if (days < 365) return Ago(Math.Max(1, (int)(days / 30.44)), "month");
        return Ago((int)(days / 365.25), "year");

        static string Ago(int n, string unit) => n == 1 ? $"a {unit} ago" : $"{n} {unit}s ago";
    }

    /// <summary>The full date and time, for hovering over an <see cref="Age"/>.</summary>
    public static string FullDate(DateTimeOffset time)
        => Date(time.ToLocalTime().DateTime, d => d.Full, "dddd, d MMMM yyyy 'at' HH:mm");

    public static string Playtime(long seconds)
    {
        if (seconds < 60) return "No playtime yet";
        var t = TimeSpan.FromSeconds(seconds);
        if (t.TotalHours < 1) return $"{(int)t.TotalMinutes} min played";
        return t.TotalHours < 10 ? $"{t.TotalHours:0.#} h played" : $"{(int)t.TotalHours} h played";
    }

    /// <summary>"999", "1.2K", "603.4K", "1M": a count that would round up to 1000 of a unit goes to the next one.</summary>
    public static string Count(long n)
    {
        if (n < 1_000) return n.ToString(CultureInfo.InvariantCulture);
        var units = new[] { "K", "M", "B" };
        double value = n;
        var unit = -1;
        while (value >= 999.95 && unit < units.Length - 1)
        {
            value /= 1_000;
            unit++;
        }
        return value.ToString("0.#", CultureInfo.InvariantCulture) + units[unit];
    }

    /// <summary>A loader or platform as its makers write it: "NeoForge", "OptiFine", otherwise just capitalized.</summary>
    public static string Platform(string id) => id.ToLowerInvariant() switch
    {
        "neoforge" => "NeoForge",
        "optifine" => "OptiFine",
        "liteloader" => "LiteLoader",
        "modloader" => "ModLoader",
        "bungeecord" => "BungeeCord",
        "datapack" => "Data pack",
        _ => id.Length == 0 ? id : char.ToUpperInvariant(id[0]) + id[1..].Replace('-', ' '),
    };

    public static string Bytes(long bytes) => bytes switch
    {
        >= 1L << 40 => $"{bytes / (double)(1L << 40):0.#} TB",
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.#} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.#} MB",
        >= 1L << 10 => $"{bytes / (double)(1L << 10):0} KB",
        _ => $"{bytes} B",
    };

    /// <summary>A running time: "42s", "12m 05s", "3h 07m", "2d 4h".</summary>
    public static string Duration(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        if (t.TotalMinutes < 1) return $"{t.Seconds}s";
        if (t.TotalHours < 1) return $"{t.Minutes}m {t.Seconds:00}s";
        if (t.TotalDays < 1) return $"{(int)t.TotalHours}h {t.Minutes:00}m";
        return $"{(int)t.TotalDays}d {t.Hours}h";
    }

    public static string Memory(int mb) => mb >= 1024 ? $"{mb / 1024d:0.#} GB" : $"{mb} MB";

    private static string Plural(int n, string unit) => n == 1 ? $"1 {unit}" : $"{n} {unit}s";
}
