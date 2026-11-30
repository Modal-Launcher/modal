using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.UI.Controls;

namespace Modal.Services;

/// <summary>Where Modal's own update is, for the card at the bottom of the sidebar.</summary>
public enum UpdatePhase
{
    /// <summary>Nothing to say: no card.</summary>
    None,

    /// <summary>A new version is coming down.</summary>
    Downloading,

    /// <summary>Downloaded: it goes in when Modal closes, or now with Restart.</summary>
    Ready,

    /// <summary>Restart chosen: Modal is about to close and put it in.</summary>
    Installing,

    /// <summary>This start is the first of a new version.</summary>
    Updated,
}

/// <summary>
/// What the sidebar says about Modal updating itself (<see cref="Updater"/> moves it along). Changed on the UI thread
/// only: the updater posts here.
/// </summary>
public sealed partial class UpdateStatus : ObservableObject
{
    public static UpdateStatus Current { get; } = new();

    /// <summary>How long "Updated to …" stays before tucking itself away.</summary>
    private static readonly TimeSpan UpdatedShownFor = TimeSpan.FromSeconds(20);

    /// <summary>How long "Updating Modal" covers the window before Modal closes to put the update in.</summary>
    public static readonly TimeSpan InstallingLead = TimeSpan.FromMilliseconds(1100);

    private IDisposable? _hide;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCard), nameof(Glyph), nameof(Title), nameof(Detail), nameof(IsDownloading), nameof(IsReady),
        nameof(IsUpdated), nameof(IsInstalling), nameof(CanDismiss), nameof(PercentText), nameof(IsUpdateAvailable), nameof(UpdateTip))]
    private UpdatePhase _phase;

    /// <summary>
    /// A newer release on GitHub, for a copy its package manager updates (the .deb, .rpm, Flatpak, AUR): Modal can't
    /// put it in itself, so "Check for updates" opens its page.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUpdateAvailable), nameof(UpdateTip))]
    private string? _packageUpdate;

    /// <summary>A newer Modal is on its way or waiting: "Check for updates" in the sidebar is blue.</summary>
    public bool IsUpdateAvailable => Phase is UpdatePhase.Downloading or UpdatePhase.Ready or UpdatePhase.Installing || PackageUpdate is not null;

    /// <summary>The sidebar button's tooltip.</summary>
    public string UpdateTip => Phase switch
    {
        UpdatePhase.Ready => $"Modal {Version} is ready: restart to install it",
        UpdatePhase.Downloading or UpdatePhase.Installing => $"Updating to Modal {Version}",
        _ => PackageUpdate is { } newer ? $"Modal {newer} is out" : "Check for updates",
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(Detail), nameof(NotesUrl), nameof(UpdateTip))]
    private string _version = "";

    /// <summary>0 to 1 while downloading; below 0 until the first report.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PercentText), nameof(GlyphProgress))]
    private double _progress = -1;

    /// <summary>The ring is shown closed but not yet ticked, for the moment before "Updated" plays its tick.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Glyph), nameof(GlyphProgress))]
    private bool _holdTick;

    /// <summary>Put away with its ×: back with the next change.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCard))]
    private bool _dismissed;

    /// <summary>The card is up (the sidebar unfolds it).</summary>
    public bool HasCard => Phase != UpdatePhase.None && !Dismissed;

    public bool IsDownloading => Phase == UpdatePhase.Downloading;
    public bool IsReady => Phase == UpdatePhase.Ready;
    public bool IsInstalling => Phase == UpdatePhase.Installing;
    public bool IsUpdated => Phase == UpdatePhase.Updated;

    /// <summary>Downloading can't be put away (it's quick and it finishes on its own); the rest can.</summary>
    public bool CanDismiss => Phase is UpdatePhase.Ready or UpdatePhase.Updated;

    public UpdateGlyphState Glyph => Phase switch
    {
        UpdatePhase.Downloading => UpdateGlyphState.Downloading,
        UpdatePhase.Installing => UpdateGlyphState.Working,
        UpdatePhase.Updated when HoldTick => UpdateGlyphState.Downloading,
        _ => UpdateGlyphState.Done,
    };

    public double GlyphProgress => HoldTick ? 1 : Progress;

    public string Title => Phase switch
    {
        UpdatePhase.Downloading => "Updating Modal",
        UpdatePhase.Ready => "Update ready",
        UpdatePhase.Installing => "Updating Modal",
        UpdatePhase.Updated => "Modal updated",
        _ => "",
    };

    // Short titles that fit the sidebar; the version goes underneath, where there's room for it to wrap.
    public string Detail => Phase switch
    {
        UpdatePhase.Downloading => $"Downloading {Version}",
        UpdatePhase.Ready => $"Version {Version} installs when you close Modal.",
        UpdatePhase.Installing => "Modal opens again in a moment",
        UpdatePhase.Updated => $"You're now on version {Version}.",
        _ => "",
    };

    /// <summary>"42%" while downloading (empty until the first report).</summary>
    public string PercentText => IsDownloading && Progress >= 0 ? $"{Math.Round(Progress * 100):0}%" : "";

    public string NotesUrl => Updater.ChangelogUrl(Version);

    /// <summary>Restart chosen on the card: what the updater does then.</summary>
    internal Action? Restart { get; set; }

    public void Downloading(string version)
    {
        StopHide();
        Version = version;
        Progress = -1;
        HoldTick = false;
        Dismissed = false;
        Phase = UpdatePhase.Downloading;
    }

    public void Report(int percent)
    {
        // Velopack can report the same number many times, and an older one late: the ring only goes forward.
        var value = Math.Clamp(percent / 100.0, 0, 1);
        if (Phase == UpdatePhase.Downloading && value > Progress) Progress = value;
    }

    public void ReadyToInstall(string version)
    {
        Version = version;
        Progress = 1;
        Dismissed = false;
        Phase = UpdatePhase.Ready;
    }

    /// <summary>The download didn't make it: the card goes (Modal tries again at the next check).</summary>
    public void Failed()
    {
        if (Phase == UpdatePhase.Downloading) Phase = UpdatePhase.None;
    }

    public void InstallingNow() => Phase = UpdatePhase.Installing;

    /// <summary>The "Restart now" didn't go ahead (another Modal is open): back to ready.</summary>
    public void BackToReady() => Phase = UpdatePhase.Ready;

    /// <summary>
    /// First start of a new version: the card unfolds with the ring already closed, then fills and ticks (a beat later,
    /// so the tick plays where it can be seen), and tucks itself away after a while.
    /// </summary>
    public void JustUpdated(string version)
    {
        Version = version;
        HoldTick = true;
        Dismissed = false;
        Phase = UpdatePhase.Updated;
        DispatcherTimer.RunOnce(() => HoldTick = false, TimeSpan.FromMilliseconds(700));
        _hide = DispatcherTimer.RunOnce(() =>
        {
            if (Phase == UpdatePhase.Updated) Dismissed = true;
        }, UpdatedShownFor + TimeSpan.FromMilliseconds(700));
    }

    private void StopHide()
    {
        _hide?.Dispose();
        _hide = null;
    }

    [RelayCommand]
    private void RestartNow() => Restart?.Invoke();

    [RelayCommand]
    private void Dismiss()
    {
        StopHide();
        Dismissed = true;
    }

    [RelayCommand]
    private void OpenNotes() => Platform.OpenUrl(NotesUrl);
}
