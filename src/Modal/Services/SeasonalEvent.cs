using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Modal.Core.Settings;

namespace Modal.Services;

/// <summary>
/// A time of the year Modal dresses up for (<see cref="Halloween"/>, <see cref="Christmas"/>), on or not right now. The
/// dates and the player's choices are in <see cref="Seasons"/>. Checked once a minute, so one starts at midnight and
/// ends at midnight without a restart. MODAL_HALLOWEEN or MODAL_CHRISTMAS set to 1 (or 0) forces it, to see it on any
/// other day.
/// </summary>
public abstract partial class SeasonalEvent : ObservableObject
{
    private static DispatcherTimer? _timer;

    [ObservableProperty] private bool _isOn;

    /// <summary>The one that's on, if any.</summary>
    public static Season? Now => Halloween.Current.IsOn ? Season.Halloween : Christmas.Current.IsOn ? Season.Christmas : null;

    /// <summary>Looks at the date now, and again every minute while Modal runs.</summary>
    public static void Start()
    {
        Refresh();
        _timer ??= new DispatcherTimer(TimeSpan.FromMinutes(1), DispatcherPriority.Background, (_, _) => Refresh());
        _timer.Start();
    }

    /// <summary>Looks again: the date, and the settings (after they change).</summary>
    public static void Refresh()
    {
        var season = Seasons.Showing(DateTime.Now, AppServices.Current?.Settings.Current ?? new LauncherSettings(),
            s => Environment.GetEnvironmentVariable(s == Season.Halloween ? "MODAL_HALLOWEEN" : "MODAL_CHRISTMAS"));
        Halloween.Current.IsOn = season == Season.Halloween;
        Christmas.Current.IsOn = season == Season.Christmas;
    }

    partial void OnIsOnChanged(bool value) => ThemeService.RefreshSeasonal();
}
