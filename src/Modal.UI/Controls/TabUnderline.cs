using Avalonia;
using Avalonia.Controls;

namespace Modal.UI.Controls;

/// <summary>
/// The line under a picked tab: gives it the class <c>on</c> while its tab is picked, which the theme animates. The class
/// comes once the tab's page has been drawn: building it can take longer than the animation, which would be over before
/// anything of it was seen. It goes at once when another tab is picked.
/// </summary>
public static class TabUnderline
{
    public static readonly AttachedProperty<bool> FollowsProperty = AvaloniaProperty.RegisterAttached<Control, bool>("Follows", typeof(TabUnderline));

    static TabUnderline() => FollowsProperty.Changed.AddClassHandler<Control>((line, _) => Update(line));

    public static bool GetFollows(Control line) => line.GetValue(FollowsProperty);
    public static void SetFollows(Control line, bool value) => line.SetValue(FollowsProperty, value);

    private static void Update(Control line)
    {
        if (!GetFollows(line))
        {
            line.Classes.Set("on", false);
            return;
        }
        // Not on screen yet (the page is opening): there from the start
        if (TopLevel.GetTopLevel(line) is not { } top || !line.IsEffectivelyVisible)
        {
            line.Classes.Set("on", true);
            return;
        }
        // The first frame is the one the page is built in, the next comes after it was drawn
        top.RequestAnimationFrame(_ => top.RequestAnimationFrame(_ => line.Classes.Set("on", GetFollows(line))));
    }
}
