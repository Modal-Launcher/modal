using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Modal.Core.Settings;

namespace Modal.Services;

/// <summary>
/// Turns a theme's few colours into every colour Modal draws with: the surfaces' hover and pressed shades, the soft
/// accents, outlines, text tints, scroll bars, the Lines layout's lines, and the stock controls (text boxes, dropdowns,
/// switches, sliders) that Resources.axaml pins. Built as one dictionary, so a theme goes on (and off) in one change.
/// </summary>
public static class ThemePalette
{
    public static ResourceDictionary Build(CustomTheme theme)
    {
        var light = theme.IsLight;
        var accent = Parse(theme.Accent);
        var bg = Parse(theme.Background);
        var sidebar = Parse(theme.Sidebar);
        var surface = Parse(theme.Surface);
        var border = Parse(theme.Border);
        var text = Parse(theme.Text);
        var secondary = Parse(theme.SecondaryText);

        // Four layers: the sidebar, the page, what lies on it, and what floats over all of it. In the dark each is lighter
        // than the one under it; in the light a card is as light as it gets, and a pop-up stands out by the dimmed page behind it.
        var raised = light ? surface : Lift(surface, 0.025);
        var layers = new[] { bg, sidebar, surface, raised };
        var surfaceHover = Lift(surface, light ? -0.018 : 0.03);
        var surfacePressed = Lift(surface, light ? -0.036 : 0.055);
        var input = light ? surface : Mix(bg, surface, 0.25);
        var inputHover = Lift(input, light ? -0.01 : 0.015);
        var borderStrong = Lift(border, light ? -0.065 : 0.065);
        var muted = Readable(Mix(secondary, bg, 0.2), layers, light);
        var tooltip = light ? Mix(text, bg, 0.12) : Lift(surface, 0.08);
        var tooltipText = light ? bg : text;

        // The accent as a scale: hovering takes the next step down it, pressing the one after
        var (accentHover, accentPressed, onAccent) = Steps(accent);
        // Read on every layer, and on the accent's own soft fill over each (the sidebar's open page, badges)
        var soft = light ? 0x20 : 0x1F;
        var softHover = light ? 0x33 : 0x2E;
        var accentText = Readable(light ? accent : Lift(accent, 0.04), [.. layers, .. layers.Select(l => Mix(l, accent, soft / 255.0))], light);
        var onPicture = AtLeast(accent, 0.85);

        var r = new ResourceDictionary();
        void Brush(string key, Color color) => r[key] = new SolidColorBrush(color);

        // Surfaces and text
        Brush("ModalWindowBrush", bg);
        Brush("ModalSidebarBrush", sidebar);
        Brush("ModalSurfaceBrush", surface);
        Brush("ModalSurfaceHoverBrush", surfaceHover);
        Brush("ModalSurfacePressedBrush", surfacePressed);
        Brush("ModalRaisedBrush", raised);
        Brush("ModalInputBrush", input);
        Brush("ModalBorderBrush", border);
        Brush("ModalBorderStrongBrush", borderStrong);
        Brush("ModalSubtleFillBrush", WithAlpha(text, light ? 0x0A : 0x12));
        Brush("ModalSubtleFillHoverBrush", WithAlpha(text, light ? 0x12 : 0x1C));
        Brush("ModalQuietHoverBrush", WithAlpha(text, light ? 0x20 : 0x2E));
        Brush("ModalQuietPressedBrush", WithAlpha(text, light ? 0x17 : 0x24));
        Brush("ModalTextBrush", text);
        Brush("ModalTextSecondaryBrush", secondary);
        Brush("ModalTextMutedBrush", muted);
        Brush("ModalClearBrush", WithAlpha(bg, 0));
        Brush("ModalScrollThumbBrush", WithAlpha(text, 0x33));
        Brush("ModalScrollThumbHoverBrush", WithAlpha(text, 0x59));
        Brush("ModalScrollTrackBrush", WithAlpha(text, 0x0A));
        Brush("ModalSkeletonBrush", WithAlpha(text, light ? 0x0F : 0x12));
        Brush("ModalConsoleBrush", light ? Color.Parse("#0E141B") : Mix(bg, Colors.Black, 0.2));
        Brush("ModalConsoleRaisedBrush", light ? Color.Parse("#161E28") : Mix(bg, surface, 0.5));

        // The accent
        r["ModalAccentColor"] = accent;
        Brush("ModalAccentBrush", accent);
        Brush("ModalAccentHoverBrush", accentHover);
        Brush("ModalAccentPressedBrush", accentPressed);
        Brush("ModalOnAccentBrush", onAccent);
        Brush("ModalAccentTextBrush", accentText);
        Brush("ModalAccentSoftBrush", WithAlpha(accent, soft));
        Brush("ModalAccentSoftHoverBrush", WithAlpha(accent, softHover));
        Brush("ModalSelectionBrush", WithAlpha(accent, light ? 0x66 : 0x61));
        Brush("ModalSwitchTickBrush", light ? accent : AtMost(accent, 0.66));
        // Over a picture, which is darkened whatever the theme
        Brush("ModalAccentOnPictureBrush", onPicture);
        Brush("ModalAccentOnPictureSoftBrush", WithAlpha(onPicture, 0x40));
        Brush("ModalAccentGlassBrush", WithAlpha(accent, 0xD9));
        r["ModalAccentGradientBrush"] = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Lift(accent, 0.08), 0), new GradientStop(Lift(accent, -0.04), 1) },
        };

        // Check boxes and switches
        Brush("ModalCheckBoxBrush", input);
        Brush("ModalCheckOutlineBrush", Mix(border, text, 0.25));
        Brush("ModalCheckOutlineHoverBrush", Mix(border, text, 0.42));
        Brush("ModalSwitchTrackBrush", Mix(border, text, light ? 0.06 : 0.08));
        Brush("ModalSwitchTrackHoverBrush", Mix(border, text, light ? 0.12 : 0.15));
        Brush("ModalSwitchKnobBrush", light ? Colors.White : Mix(text, Colors.White, 0.4));

        // The Lines layout
        Brush("Lines.LineBrush", border);
        Brush("Lines.RowHoverBrush", WithAlpha(text, light ? 0x0A : 0x0F));
        Brush("Lines.RowSelectedBrush", WithAlpha(text, light ? 0x12 : 0x1A));
        Brush("Lines.ConsoleRegionBrush", light ? Color.Parse("#0E141B") : Mix(bg, surface, 0.5));

        // Fluent's stock controls, the way Resources.axaml pins them
        Brush("TextControlBackground", input);
        Brush("TextControlBackgroundPointerOver", inputHover);
        Brush("TextControlBackgroundFocused", input);
        Brush("TextControlBorderBrush", Mix(border, text, 0.04));
        Brush("TextControlBorderBrushPointerOver", borderStrong);
        Brush("TextControlBorderBrushFocused", accent);
        foreach (var key in new[] { "TextControlForeground", "TextControlForegroundPointerOver", "TextControlForegroundFocused",
                     "ComboBoxItemForegroundSelected", "ComboBoxItemForegroundSelectedPointerOver", "ComboBoxItemForegroundSelectedPressed" })
            Brush(key, text);
        foreach (var key in new[] { "TextControlPlaceholderForeground", "TextControlPlaceholderForegroundPointerOver", "TextControlPlaceholderForegroundFocused" })
            Brush(key, muted);
        Brush("ComboBoxBackground", input);
        Brush("ComboBoxBackgroundPointerOver", inputHover);
        Brush("ComboBoxBackgroundPressed", inputHover);
        Brush("ComboBoxBorderBrush", Mix(border, text, 0.04));
        Brush("ComboBoxBorderBrushPointerOver", borderStrong);
        Brush("ComboBoxBorderBrushPressed", accent);
        Brush("ComboBoxDropDownBackground", raised);
        Brush("ComboBoxDropDownBorderBrush", borderStrong);
        Brush("FlyoutPresenterBackground", raised);
        Brush("FlyoutBorderThemeBrush", borderStrong);
        Brush("MenuFlyoutPresenterBackground", raised);
        Brush("MenuFlyoutPresenterBorderBrush", borderStrong);
        Brush("ToolTipBackground", tooltip);
        Brush("ToolTipBorderBrush", light ? tooltip : Mix(tooltip, text, 0.08));
        Brush("ToolTipForeground", tooltipText);
        Brush("SliderTrackFill", Mix(border, text, 0.04));
        Brush("SliderTrackFillPointerOver", borderStrong);
        Brush("ToggleSwitchFillOff", input);
        Brush("ToggleSwitchStrokeOff", Mix(border, text, 0.2));
        foreach (var key in new[] { "ToggleSwitchKnobFillOn", "ToggleSwitchKnobFillOnPointerOver", "ToggleSwitchKnobFillOnPressed",
                     "CheckBoxCheckGlyphForegroundChecked", "CheckBoxCheckGlyphForegroundCheckedPointerOver", "CheckBoxCheckGlyphForegroundCheckedPressed" })
            Brush(key, onAccent);
        foreach (var (key, color) in new[] { ("", accent), ("PointerOver", accentHover), ("Pressed", accentPressed) })
        {
            Brush("ToggleSwitchFillOn" + key, color);
            Brush("ToggleSwitchStrokeOn" + key, color);
            Brush("CheckBoxCheckBackgroundFillChecked" + key, color);
            Brush("CheckBoxCheckBackgroundStrokeChecked" + key, color);
            Brush("SliderThumbBackground" + key, color);
            Brush("SliderTrackValueFill" + key, color);
        }
        foreach (var prefix in new[] { "ComboBoxItem", "ListBoxItem" })
        {
            Brush(prefix + "BackgroundPointerOver", WithAlpha(text, light ? 0x12 : 0x1C));
            Brush(prefix + "BackgroundPressed", WithAlpha(text, light ? 0x0A : 0x12));
            Brush(prefix + "BackgroundSelected", WithAlpha(accent, soft));
            Brush(prefix + "BackgroundSelectedPointerOver", WithAlpha(accent, softHover));
            Brush(prefix + "BackgroundSelectedPressed", WithAlpha(accent, soft));
        }
        Brush("ButtonBackgroundPressed", surfacePressed);
        Brush("RepeatButtonBackgroundPressed", surfacePressed);
        return r;
    }

    public static ThemeVariant VariantOf(CustomTheme theme) => theme.IsLight ? ThemeVariant.Light : ThemeVariant.Dark;

    // ------------------------------------------------------------ a whole theme from one colour

    /// <summary>
    /// Every colour of a theme from just one, worked out in OKLCH (lightness, chroma, hue: a colour space where equal
    /// steps look equally different, unlike RGB or HSL). The neutrals are Modal's own steps, tinted (see
    /// <see cref="Tinted"/>): a colour gives all of the tint, a greyish one less, and a grey plain greys.
    /// </summary>
    public static CustomTheme FromSeed(Color seed, bool light, string? name = null)
    {
        var (_, c, h) = ToOklch(seed);
        return Tinted(name ?? "My theme", seed, light, h, Math.Clamp(c / 0.08, 0, 1));
    }

    /// <summary>
    /// Modal's neutrals taken to another hue, for any accent. The steps between the layers stay as they are: about 0.04
    /// of lightness in the dark, where shades look more alike, and about half that in the light. Each neutral gets up to
    /// 0.02 of chroma, and 0.03 less lightness, so the colour has room to show.
    /// </summary>
    /// <param name="tint">How much, from 0 (plain greys) to 1.</param>
    internal static CustomTheme Tinted(string name, Color accent, bool light, double hue, double tint)
    {
        // Text takes half the drop, so it stays clean
        string N(double l, double share, double drop = 1) => Hex(FromOklch(l - 0.03 * tint * drop, 0.02 * tint * share, hue));
        var (al, ac, ah) = ToOklch(accent);
        return light
            ? new CustomTheme
            {
                Name = name, IsLight = true, Accent = Hex(FromOklch(Math.Clamp(al, 0.48, 0.54), ac, ah)),
                Background = N(0.972, 0.7), Sidebar = N(0.945, 1), Surface = N(1, 0.3, 0.35),
                Border = N(0.885, 1.4), Text = N(0.225, 1.2, 0.5), SecondaryText = N(0.45, 1.6),
            }
            : new CustomTheme
            {
                Name = name, IsLight = false, Accent = Hex(FromOklch(Math.Clamp(al, 0.72, 0.84), ac, ah)),
                Background = N(0.185, 0.9), Sidebar = N(0.145, 0.8), Surface = N(0.23, 1.1),
                Border = N(0.31, 1.5), Text = N(0.93, 0.6, 0.5), SecondaryText = N(0.74, 1.6),
            };
    }

    /// <summary>sRGB to OKLCH (L 0–1, C about 0–0.37, h in degrees).</summary>
    public static (double L, double C, double H) ToOklch(Color c)
    {
        static double Linear(byte v)
        {
            var s = v / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        double r = Linear(c.R), g = Linear(c.G), b = Linear(c.B);
        var l = Math.Cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
        var m = Math.Cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
        var s2 = Math.Cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
        var L = 0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s2;
        var A = 1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s2;
        var B = 0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s2;
        var h = Math.Atan2(B, A) * 180 / Math.PI;
        return (L, Math.Sqrt(A * A + B * B), h < 0 ? h + 360 : h);
    }

    /// <summary>OKLCH to sRGB. A colour the screen can't show keeps its lightness and hue and loses chroma until it can.</summary>
    public static Color FromOklch(double lightness, double chroma, double hue)
    {
        lightness = Math.Clamp(lightness, 0, 1);
        if (InGamut(lightness, chroma, hue, out var color)) return color;
        double low = 0, high = chroma;
        for (var i = 0; i < 24; i++)
        {
            var mid = (low + high) / 2;
            if (InGamut(lightness, mid, hue, out _)) low = mid;
            else high = mid;
        }
        InGamut(lightness, low, hue, out color);
        return color;
    }

    private static bool InGamut(double lightness, double chroma, double hue, out Color color)
    {
        var rad = hue * Math.PI / 180;
        double a = chroma * Math.Cos(rad), b = chroma * Math.Sin(rad);
        var l = Math.Pow(lightness + 0.3963377774 * a + 0.2158037573 * b, 3);
        var m = Math.Pow(lightness - 0.1055613458 * a - 0.0638541728 * b, 3);
        var s = Math.Pow(lightness - 0.0894841775 * a - 1.2914855480 * b, 3);
        var r = 4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s;
        var g = -1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s;
        var bl = -0.0041960863 * l - 0.7034186147 * m + 1.7076147010 * s;
        const double e = 0.0005;
        var inside = r >= -e && r <= 1 + e && g >= -e && g <= 1 + e && bl >= -e && bl <= 1 + e;
        static byte Gamma(double v)
        {
            v = Math.Clamp(v, 0, 1);
            var s2 = v <= 0.0031308 ? v * 12.92 : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055;
            return (byte)Math.Round(Math.Clamp(s2, 0, 1) * 255);
        }
        color = Color.FromRgb(Gamma(r), Gamma(g), Gamma(bl));
        return inside;
    }

    // ------------------------------------------------------------ colour helpers

    public static Color Parse(string hex) => Color.TryParse(CustomTheme.NormalizeHex(hex) ?? "#808080", out var c) ? c : Colors.Gray;

    public static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    public static Color Mix(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromArgb((byte)Math.Round(a.A + (b.A - a.A) * t), (byte)Math.Round(a.R + (b.R - a.R) * t),
            (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));
    }

    public static Color WithAlpha(Color c, int alpha) => Color.FromArgb((byte)Math.Clamp(alpha, 0, 255), c.R, c.G, c.B);

    /// <summary>Relative luminance (WCAG).</summary>
    public static double Luminance(Color c)
    {
        static double Channel(byte v)
        {
            var s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
    }

    /// <summary>Contrast ratio between two colours, 1 to 21 (WCAG: 4.5 reads well for body text).</summary>
    public static double Contrast(Color a, Color b)
    {
        var (la, lb) = (Luminance(a), Luminance(b));
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    /// <summary>Lighter (or darker, below zero) by this much OKLCH lightness, in the same colour.</summary>
    internal static Color Lift(Color color, double by)
    {
        var (l, c, h) = ToOklch(color);
        return FromOklch(l + by, c, h);
    }

    private static Color AtLeast(Color color, double lightness) => Lift(color, Math.Max(0, lightness - ToOklch(color).L));
    private static Color AtMost(Color color, double lightness) => Lift(color, Math.Min(0, lightness - ToOklch(color).L));

    /// <summary>
    /// An accent's hover and pressed shades, and the words on all three: white, or nearly black in its hue. A step is
    /// deeper, unless the words are dark and would get hard to read: then it's lighter.
    /// </summary>
    private static (Color Hover, Color Pressed, Color Words) Steps(Color accent)
    {
        var (_, c, h) = ToOklch(accent);
        var dark = FromOklch(0.17, Math.Min(c, 0.035), h);
        if (Contrast(Colors.White, accent) >= 4.5) return (Lift(accent, -0.05), Lift(accent, -0.09), Colors.White);
        var pressed = Lift(accent, -0.09);
        return Contrast(dark, pressed) >= 4.5 ? (Lift(accent, -0.05), pressed, dark) : (Lift(accent, 0.05), Lift(accent, 0.09), dark);
    }

    /// <summary>
    /// The colour, taken lighter on dark layers and deeper on light ones until it reads as text on each (4.5:1). On layers
    /// too far apart for that, as close as it gets.
    /// </summary>
    private static Color Readable(Color color, Color[] layers, bool light)
    {
        for (var i = 0; i < 30 && layers.Any(l => Contrast(color, l) < 4.5); i++) color = Lift(color, light ? -0.015 : 0.015);
        return color;
    }

    /// <summary>The red of a theme's warnings (ModalDangerBrush in Resources.axaml).</summary>
    public static Color Danger(bool light) => Parse(light ? "#AC041A" : "#FF847D");
}

/// <summary>Starting points for a new theme (and the built-in looks, as editable colours).</summary>
public static class ThemePresets
{
    /// <summary>Its colours are <see cref="CustomTheme"/>'s own defaults.</summary>
    public static CustomTheme ModalDark => new() { Name = "Modal Dark" };

    public static CustomTheme ModalLight => new()
    {
        Name = "Modal Light", IsLight = true, Accent = "#006FBF", Background = "#F3F6F9", Sidebar = "#E8EDF3", Surface = "#FFFFFF",
        Border = "#D3DAE1", Text = "#171C22", SecondaryText = "#4C5661",
    };

    /// <summary>
    /// The others are an accent and the hue of their neutrals, on Modal's own steps (<see cref="ThemePalette.Tinted"/>):
    /// usually the accent's hue, or one that goes with it.
    /// </summary>
    public static IReadOnlyList<CustomTheme> All { get; } = new[]
    {
        ModalDark,
        ModalLight,
        Make("Midnight", "#8B9CFF", 277),
        Make("Forest", "#5EDC8F", 158),
        Make("Ember", "#FF8A4C", 46),
        Make("Grape", "#C08BFF", 303),
        Make("Rose", "#FF6F9C", 355),
        Christmas(light: false),
        Make("Graphite", "#E2E2E2", 0, 0),
        Make("Paper", "#2F7DE1", 85, 0.6, light: true),
        Make("Mint", "#13A36E", 163, light: true),
    };

    /// <summary>Candle gold on evergreen: a preset, and what the built-in themes wear at Christmas (ThemeService).</summary>
    internal static CustomTheme Christmas(bool light) => Make("Christmas", light ? "#946D24" : "#EBC98A", 162, light: light);

    private static CustomTheme Make(string name, string accent, double hue, double tint = 1, bool light = false) =>
        ThemePalette.Tinted(name, ThemePalette.Parse(accent), light, hue, tint);
}
