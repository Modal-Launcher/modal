using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Modal.Services;

namespace Modal.Styles;

/// <summary>
/// Spacing that differs between the Cards and Lines layouts (Settings → Appearance → Layout), as window resources
/// that switch with it. A view uses them like any resource (Margin="{DynamicResource Layout.FilterRule}"), so a
/// separator's inset is written where the separator is, for both layouts at once.
/// <para>
/// Cards: things sit in boxes with their own padding. Lines: regions run edge to edge, and content and separators are
/// inset by the page's inset (32) instead, so everything starts on the same line as the page's heading.
/// </para>
/// </summary>
public static class LayoutTokens
{
    private static readonly (string Key, Thickness Cards, Thickness Lines)[] Thicknesses =
    {
        // The top of a page opened from the sidebar. In Lines its first line is 88 under the page's top on every one of
        // them: a title row of 40, then nothing (PageHead), a row of 32 (PageHeadRow: Screenshots) or
        // Discover's tabs, 40 high above their line (PageTabsHead). Modules' parts come under that line (PageParts).
        ("Layout.PageHead", new Thickness(0, 0, 0, 24), new Thickness(0, 0, 0, 48)),
        ("Layout.PageHeadRow", new Thickness(0, 8, 0, 16), new Thickness(0, 8)),
        ("Layout.PageTabsHead", new Thickness(0, 0, 0, 16), new Thickness(0, 0, 0, 8)),
        ("Layout.PageParts", new Thickness(0, 0, 0, 16), new Thickness(0, 16)),
        // Discover's filters: the scrolling body, a section in it (the Minecraft version, Open source), and the
        // separators between those sections.
        ("Layout.FilterBody", new Thickness(16, 16, 24, 16), new Thickness(0, 8, 0, 24)),
        ("Layout.FilterSection", new Thickness(0), new Thickness(32, 16)),
        ("Layout.FilterRule", new Thickness(0, 8), new Thickness(32, 0)),
        ("Layout.FilterHead", new Thickness(16, 16, 8, 16), new Thickness(32, 16, 24, 16)),
        // Discover's results: what narrows them, an error, a note about the search (above the list), and the
        // offline advice beside the game.
        ("Layout.ResultsNote", new Thickness(16, 16, 16, 0), new Thickness(32, 16, 32, 4)),
        ("Layout.ResultsNoteText", new Thickness(16, 16, 16, 0), new Thickness(32, 16, 32, 4)),
        ("Layout.OfflineInfo", new Thickness(24), new Thickness(32, 32)),
        // Screenshots: the scrolling page, the categories' board in it (in Lines the days' rows put the page's inset
        // back themselves, so the board does too), and the room around a category.
        ("Layout.ShotsBody", new Thickness(0, 4, 16, 32), new Thickness(0, 0, 0, 24)),
        ("Layout.ShotsBoard", new Thickness(0), new Thickness(32, 0)),
        ("Layout.ShotsBlock", new Thickness(0, 0, 0, 24), new Thickness(0, 24)),
    };

    private static readonly (string Key, double Cards, double Lines)[] Numbers =
    {
        // Skins: the preview's column, and the gap after it (Lines: none, a frame line divides the columns instead).
        ("Layout.SkinsPreviewWidth", 360, 384),
        ("Layout.SkinsColumnGap", 24, 0),
        // A server's overview: between its stats (Cards: 16 between the boxes, half on each side of the hidden line's
        // column; Lines: none, frame lines divide them) and between the console and the side column.
        ("Layout.ServerStatGap", 8, 0),
        ("Layout.ServerColumnGap", 16, 48),
        // A server's players: who's online, and the lists (Cards: 16 between the boxes; Lines: 32 each side of the line).
        ("Layout.PlayersGap", 8, 32),
        // A project's page: between its content and the side column.
        ("Layout.ProjectColumnGap", 24, 56),
    };

    public static void Apply(IResourceDictionary resources, bool lines)
    {
        foreach (var (key, cards, linesValue) in Thicknesses)
            resources[key] = lines ? linesValue : cards;
        foreach (var (key, cards, linesValue) in Numbers)
            resources[key] = lines ? linesValue : cards;
    }

    /// <summary>
    /// Keeps <paramref name="window"/>'s tokens in step with its "lines" class, and its line thickness with the interface
    /// size and the screen's scaling.
    /// </summary>
    public static void Follow(Window window)
    {
        void Update()
        {
            var lines = window.Classes.Contains("lines");
            Apply(window.Resources, lines);
            // Cards hides what only Lines draws. As a style on the window while in Cards only: a global
            // "Window:not(.lines) Panel.lines-only" would keep an instance on every panel and border in every layout.
            var hiding = window.Styles.Contains(HideLinesOnly);
            if (!lines && !hiding) window.Styles.Add(HideLinesOnly);
            else if (lines && hiding) window.Styles.Remove(HideLinesOnly);
        }
        Update();
        window.Classes.CollectionChanged += (_, _) => Update();

        ApplyLineThickness(window);
        UiScale.Changed += () => ApplyLineThickness(window);
        window.ScalingChanged += (_, _) => ApplyLineThickness(window);
        if (!_aliasingLines)
        {
            _aliasingLines = true;
            Control.LoadedEvent.AddClassHandler<Border>((border, _) =>
            {
                if (IsLine(border)) RenderOptions.SetEdgeMode(border, EdgeMode.Aliased);
            });
        }
    }

    private static bool _aliasingLines;

    private static readonly Style HideLinesOnly = new(x => Selectors.Or(
        x.OfType<Border>().Class("lines-only"), x.OfType<Panel>().Class("lines-only"), x.OfType<StackPanel>().Class("lines-only")))
    {
        Setters = { new Setter(Visual.IsVisibleProperty, false) },
    };

    /// <summary>A frame line, a separator, or a tab's underline (drawn unsmoothed, so it stays on whole pixels).</summary>
    private static bool IsLine(Border border) =>
        border.Classes.Contains("hline") || border.Classes.Contains("vline") || border.Classes.Contains("divider")
        || border.Name is "PART_Divider" or "PART_SegmentLine" or "PART_Underline";

    /// <summary>
    /// A line is 1 DIP, rounded to whole device pixels: at 125% (the interface size, the screen's, or both) a 1 DIP line
    /// would be 1.25 pixels and smear over two; this makes it exactly 1 (at 150%: 2). The tab underline is twice that.
    /// </summary>
    private static void ApplyLineThickness(Window window)
    {
        var pixelsPerDip = UiScale.Current * window.RenderScaling;
        if (pixelsPerDip <= 0) return;
        var line = Math.Max(1, Math.Round(pixelsPerDip)) / pixelsPerDip;
        window.Resources["Lines.LineThickness"] = line;
        window.Resources["Lines.PageTabsHeight"] = 40 + line; // a page's own tabs, and the line drawn along their bottom
        window.Resources["Lines.IndicatorThickness"] = Math.Max(2, Math.Round(2 * pixelsPerDip)) / pixelsPerDip;
    }
}
