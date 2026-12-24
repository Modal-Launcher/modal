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

    /// <summary>A new version is out: nothing happens until Update is clicked.</summary>
    Available,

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

    /// <summary>How long "Updating Modal" covers the window before Modal closes to put the update in.</summary>
    public static readonly TimeSpan InstallingLead = TimeSpan.FromMilliseconds(1100);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCard), nameof(Glyph), nameof(Title), nameof(Detail), nameof(IsAvailable), nameof(IsDownloading), nameof(IsReady),
        nameof(IsUpdated), nameof(IsInstalling), nameof(CanDismiss), nameof(PercentText), nameof(IsUpdateAvailable), nameof(UpdateTip))]
    private UpdatePhase _phase;

    /// <summary>
    /// A newer release on GitHub, for a copy its package manager updates (the .deb, .rpm, Flatpak, AUR): Modal can't
    /// put it in itself, so "Check for updates" opens its page.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUpdateAvailable), nameof(UpdateTip))]
    private string? _packageUpdate;

    /// <summary>A newer Modal is out, on its way or waiting: "Check for updates" in the sidebar is blue.</summary>
    public bool IsUpdateAvailable => Phase is UpdatePhase.Available or UpdatePhase.Downloading or UpdatePhase.Ready or UpdatePhase.Installing || PackageUpdate is not null;

    /// <summary>The sidebar button's tooltip.</summary>
    public string UpdateTip => Phase switch
    {
        UpdatePhase.Available => $"Modal {Shown} is out",
        UpdatePhase.Ready => $"Modal {Shown} is ready: restart to install it",
        UpdatePhase.Downloading or UpdatePhase.Installing => $"Updating to Modal {Shown}",
        _ => PackageUpdate is { } newer ? $"Modal {newer} is out" : "Check for updates",
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(Detail), nameof(UpdateTip))]
    private string _version = "";

    /// <summary>The version as it's written for people ("2.0").</summary>
    private string Shown => Core.Net.ModalHttp.Shown(Version);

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

    public bool IsAvailable => Phase == UpdatePhase.Available;
    public bool IsDownloading => Phase == UpdatePhase.Downloading;
    public bool IsReady => Phase == UpdatePhase.Ready;
    public bool IsInstalling => Phase == UpdatePhase.Installing;
    public bool IsUpdated => Phase == UpdatePhase.Updated;

    /// <summary>Downloading can't be put away (it's quick and it finishes on its own); the rest can.</summary>
    public bool CanDismiss => Phase is UpdatePhase.Available or UpdatePhase.Ready or UpdatePhase.Updated;

    public UpdateGlyphState Glyph => Phase switch
    {
        UpdatePhase.Available or UpdatePhase.Downloading => UpdateGlyphState.Downloading,
        UpdatePhase.Installing => UpdateGlyphState.Working,
        UpdatePhase.Updated when HoldTick => UpdateGlyphState.Downloading,
        _ => UpdateGlyphState.Done,
    };

    public double GlyphProgress => HoldTick ? 1 : Progress;

    public string Title => Phase switch
    {
        UpdatePhase.Available => "New version",
        UpdatePhase.Downloading => "Updating Modal",
        UpdatePhase.Ready => "Update ready",
        UpdatePhase.Installing => "Updating Modal",
        UpdatePhase.Updated => "Modal updated",
        _ => "",
    };

    // Short titles that fit the sidebar; the version goes underneath, where there's room for it to wrap.
    public string Detail => Phase switch
    {
        UpdatePhase.Available => $"Modal {Shown}",
        UpdatePhase.Downloading => $"Downloading {Shown}",
        UpdatePhase.Ready => $"Version {Shown} installs when you close Modal.",
        UpdatePhase.Installing => "Modal opens again in a moment",
        UpdatePhase.Updated => $"You're now on version {Shown}.",
        _ => "",
    };

    /// <summary>"42%" while downloading (empty until the first report).</summary>
    public string PercentText => IsDownloading && Progress >= 0 ? $"{Math.Round(Progress * 100):0}%" : "";

    /// <summary>Update chosen on the card: the updater downloads it.</summary>
    internal Action? Update { get; set; }

    /// <summary>Restart chosen on the card: what the updater does then.</summary>
    internal Action? Restart { get; set; }

    /// <summary>"See what's new" chosen on the card: opens that version's notes in Modal.</summary>
    internal Action<string>? ShowNotes { get; set; }

    /// <summary>"Modal updated" put away with its ×: the updater notes it, so it stays away.</summary>
    public Action? UpdatedDismissed { get; set; }

    /// <summary>A new version is out. One that was put away with its × stays away until the next start.</summary>
    public void Found(string version)
    {
        if (Phase is UpdatePhase.Downloading or UpdatePhase.Ready or UpdatePhase.Installing || (IsAvailable && Version == version)) return;
        Offer(version);
    }

    private void Offer(string version)
    {
        Version = version;
        Progress = 0; // an empty ring around the arrow
        HoldTick = false;
        Dismissed = false;
        Phase = UpdatePhase.Available;
    }

    /// <summary>The version on offer isn't any more.</summary>
    public void TakenBack()
    {
        if (IsAvailable) Phase = UpdatePhase.None;
    }

    /// <summary>"Check for updates" clicked: the card comes back if it was put away.</summary>
    public void ShowAgain()
    {
        if (IsAvailable) Dismissed = false;
    }

    public void Downloading(string version)
    {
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

    /// <summary>The download didn't make it: it's on offer again.</summary>
    public void Failed()
    {
        if (Phase == UpdatePhase.Downloading) Offer(Version);
    }

    public void InstallingNow() => Phase = UpdatePhase.Installing;

    /// <summary>The "Restart now" didn't go ahead (another Modal is open): back to ready.</summary>
    public void BackToReady() => Phase = UpdatePhase.Ready;

    /// <summary>
    /// First start of a new version: the card unfolds with the ring already closed, then fills and ticks (a beat later,
    /// so the tick plays where it can be seen). It stays until its × is clicked, and comes back, already ticked, for the
    /// next starts (<paramref name="again"/>; see <see cref="Updater.ShowsUpdated"/>).
    /// </summary>
    public void JustUpdated(string version, bool again = false)
    {
        // A newer one is already on its way: its card, not this one's
        if (HasCard) return;
        Version = version;
        HoldTick = !again;
        Dismissed = false;
        Phase = UpdatePhase.Updated;
        if (!again) DispatcherTimer.RunOnce(() => HoldTick = false, TimeSpan.FromMilliseconds(700));
    }

    [RelayCommand]
    private void UpdateNow()
    {
        if (IsAvailable) Update?.Invoke();
    }

    [RelayCommand]
    private void RestartNow() => Restart?.Invoke();

    [RelayCommand]
    private void Dismiss()
    {
        Dismissed = true;
        if (Phase == UpdatePhase.Updated) UpdatedDismissed?.Invoke();
    }

    /// <summary>The collapsed sidebar's icon, which has no room for the card's buttons: does what the card is there for.</summary>
    [RelayCommand]
    private void ClickIcon()
    {
        if (IsAvailable) UpdateNow();
        else if (IsReady) RestartNow();
        else if (IsUpdated) OpenNotes();
    }

    [RelayCommand]
    private void OpenNotes() => ShowNotes?.Invoke(Version);
}
