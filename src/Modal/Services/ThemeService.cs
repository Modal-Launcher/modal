using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Modal.Core.Settings;

namespace Modal.Services;

/// <summary>
/// Puts the theme on: a built-in one (dark, light, or following Windows), or one of the player's own, whose colours
/// go in as one dictionary over the built-in ones (and come out again the same way).
/// </summary>
public static class ThemeService
{
    private static ResourceDictionary? _custom;

    /// <summary>The player's theme on screen right now (while editing, the draft), or null for a built-in one.</summary>
    public static CustomTheme? Showing { get; private set; }

    public static event Action? Changed;

    /// <summary>A built-in theme (and the player's own off).</summary>
    public static void Apply(ThemePreference preference)
    {
        if (Application.Current is not { } app) return;
        RemoveCustom(app);
        FontService.Apply(null); // built-in themes are set in Modal's own font
        app.RequestedThemeVariant = preference switch
        {
            ThemePreference.Light => ThemeVariant.Light,
            ThemePreference.System => ThemeVariant.Default,
            _ => ThemeVariant.Dark,
        };
        RefreshSeasonal();
        Changed?.Invoke();
    }

    /// <summary>What the settings say: the player's own theme if one's picked (and still there), otherwise the built-in one.</summary>
    public static void ApplySaved(LauncherSettings settings, CustomThemeStore themes)
    {
        if (themes.Find(settings.CustomThemeId) is { } theme) ApplyCustom(theme);
        else Apply(settings.Theme);
    }

    /// <summary>One of the player's themes (or a draft being edited, for its live preview).</summary>
    public static void ApplyCustom(CustomTheme theme)
    {
        if (Application.Current is not { } app) return;
        var palette = ThemePalette.Build(theme);
        app.RequestedThemeVariant = ThemePalette.VariantOf(theme);
        // Swapped in one go: the new dictionary on, then the old one off.
        app.Resources.MergedDictionaries.Add(palette);
        if (_custom is not null) app.Resources.MergedDictionaries.Remove(_custom);
        _custom = palette;
        Showing = theme;
        FontService.Apply(theme);
        RefreshSeasonal();
        Changed?.Invoke();
    }

    private static void RemoveCustom(Application app)
    {
        if (_custom is not null) app.Resources.MergedDictionaries.Remove(_custom);
        _custom = null;
        Showing = null;
    }

    // ------------------------------------------------------------ the time of year

    private static ResourceDictionary? _seasonal;
    private static Season? _season;

    /// <summary>
    /// Puts a season's colors over the built-in themes while it lasts (see <see cref="SeasonalEvent"/>), and takes
    /// them off again. A theme of the player's own is theirs: it stays as they made it.
    /// </summary>
    public static void RefreshSeasonal()
    {
        if (Application.Current is not { } app) return;
        var want = _custom is null ? SeasonalEvent.Now : null;
        if (want == _season) return;
        var before = _seasonal;
        _season = want;
        _seasonal = want switch
        {
            Season.Halloween => HalloweenPalette(),
            Season.Christmas => ChristmasPalette(),
            _ => null,
        };
        if (_seasonal is not null) app.Resources.MergedDictionaries.Add(_seasonal);
        if (before is not null) app.Resources.MergedDictionaries.Remove(before);
        Changed?.Invoke();
    }

    /// <summary>
    /// Pumpkin orange over a night with a little purple in it; in the light theme, the same orange (deeper, to read) on
    /// warm paper. Both, so "follow Windows" switches between them as usual.
    /// </summary>
    private static ResourceDictionary HalloweenPalette() => Both(
        dark: ThemePalette.Tinted("Halloween", Color.Parse("#FF8A2B"), light: false, hue: 300, tint: 0.8),
        light: ThemePalette.Tinted("Halloween", Color.Parse("#E8670C"), light: true, hue: 75, tint: 0.8));

    /// <summary>
    /// A pale candle gold over evergreen; in the light theme, a deeper gold on snow with a little of the same green. The
    /// gold is paler than a warning's amber in the dark. Red is left to what deletes things, and to the logo.
    /// </summary>
    private static ResourceDictionary ChristmasPalette() => Both(
        dark: ThemePresets.Christmas(light: false), light: ThemePresets.Christmas(light: true));

    private static ResourceDictionary Both(CustomTheme dark, CustomTheme light)
    {
        var palette = new ResourceDictionary();
        palette.ThemeDictionaries[ThemeVariant.Dark] = ThemePalette.Build(dark);
        palette.ThemeDictionaries[ThemeVariant.Light] = ThemePalette.Build(light);
        return palette;
    }
}
