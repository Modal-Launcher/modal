using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia.Threading;

namespace Modal.Services;

/// <summary>The English Modal is written in (Settings › Languages).</summary>
public enum EnglishVariant
{
    /// <summary>English (United States): color, customize, license.</summary>
    US,
    /// <summary>English (United Kingdom): colour, customise, licence.</summary>
    UK,
}

/// <summary>
/// US or UK spelling for Modal's own words. Modal's text is written once; the words that are spelt differently are
/// swapped, whole words only and keeping their capitals, either way. Only Modal's own text goes through here (by
/// <see cref="Apply"/> or <c>Spell</c> in the views): projects' names and descriptions are their authors', and names
/// like Mojang's "End User License Agreement" stay as they are.
/// </summary>
public sealed partial class Spelling : INotifyPropertyChanged
{
    /// <summary>US and UK spellings of the same word. Each is changed into the other, so either can be in the source.</summary>
    private static readonly (string Us, string Uk)[] Words =
    {
        ("color", "colour"), ("colors", "colours"), ("colored", "coloured"), ("coloring", "colouring"),
        ("recolor", "recolour"), ("recolors", "recolours"), ("recolored", "recoloured"),
        ("favorite", "favourite"), ("favorites", "favourites"),
        ("customize", "customise"), ("customized", "customised"), ("customizing", "customising"), ("customization", "customisation"),
        ("personalize", "personalise"), ("personalized", "personalised"),
        ("organize", "organise"), ("organized", "organised"),
        ("optimize", "optimise"), ("optimized", "optimised"), ("optimization", "optimisation"),
        ("minimize", "minimise"), ("minimized", "minimised"), ("maximize", "maximise"), ("maximized", "maximised"),
        ("recognize", "recognise"), ("recognized", "recognised"),
        ("analyze", "analyse"), ("behavior", "behaviour"), ("gray", "grey"), ("center", "centre"),
        ("license", "licence"), ("canceled", "cancelled"), ("canceling", "cancelling"),
        ("learned", "learnt"), ("toward", "towards"), ("catalog", "catalogue"),
    };

    private static readonly Dictionary<string, string> ToUk = Words.ToDictionary(w => w.Us, w => w.Uk, StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> ToUs = Words.ToDictionary(w => w.Uk, w => w.Us, StringComparer.OrdinalIgnoreCase);

    [GeneratedRegex(@"\b[A-Za-z]+\b")]
    private static partial Regex Word();

    public static Spelling Instance { get; } = new();

    private Spelling()
    {
    }

    public static EnglishVariant Current { get; private set; } = EnglishVariant.US;

    /// <summary>Changes as the variant does, so a binding to it is told to look again.</summary>
    public int Version { get; private set; }

    /// <summary>The variant changed (raised on the UI thread).</summary>
    public static event Action? Changed;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The variant for a saved setting ("en-US", "en-GB"); none saved: what this PC's language suggests.</summary>
    public static EnglishVariant FromSetting(string? setting) => setting switch
    {
        "en-GB" => EnglishVariant.UK,
        "en-US" => EnglishVariant.US,
        // Every translation table is keyed by Modal's US English, whatever this PC's locale says
        _ when Translation.IsTranslated(setting) => EnglishVariant.US,
        _ => CultureInfo.CurrentUICulture.Name is "en-GB" or "en-IE" or "en-AU" or "en-NZ" or "en-ZA" or "en-IN"
            ? EnglishVariant.UK
            : EnglishVariant.US,
    };

    public static string ToSetting(EnglishVariant variant) => variant == EnglishVariant.UK ? "en-GB" : "en-US";

    public static void Use(EnglishVariant variant)
    {
        if (Current == variant) return;
        Current = variant;
        Instance.Version++;
        void Raise()
        {
            Instance.PropertyChanged?.Invoke(Instance, new PropertyChangedEventArgs(nameof(Version)));
            Changed?.Invoke();
        }
        if (Dispatcher.UIThread.CheckAccess()) Raise();
        else Dispatcher.UIThread.Post(Raise);
    }

    /// <summary>The text in the current variant's spelling.</summary>
    public static string Apply(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        var map = Current == EnglishVariant.UK ? ToUk : ToUs;
        return Word().Replace(text, m => map.TryGetValue(m.Value, out var other) ? MatchCase(m.Value, other) : m.Value);
    }

    /// <summary>The other spelling, with the first one's capitals ("Colour" → "Color", "LICENSE" → "LICENCE").</summary>
    private static string MatchCase(string from, string to)
    {
        if (from.All(c => !char.IsLetter(c) || char.IsUpper(c)) && from.Length > 1) return to.ToUpperInvariant();
        return char.IsUpper(from[0]) ? char.ToUpperInvariant(to[0]) + to[1..] : to;
    }
}
