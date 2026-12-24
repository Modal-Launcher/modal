using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Services;

namespace Modal.ViewModels.Dialogs;

/// <summary>
/// The critical update lock (<see cref="CriticalUpdate"/>): can't be dismissed, and nothing else opens over it. The way
/// on is the update; the only other way is closing Modal. A copy Velopack doesn't update (the .deb, .rpm, Flatpak, AUR)
/// is sent to the release page instead, to update with its package manager.
/// </summary>
public sealed partial class CriticalUpdateViewModel : DialogViewModel
{
    private readonly AppServices _services;

    public CriticalUpdateViewModel(AppServices services, CriticalRelease release)
    {
        _services = services;
        Release = release;
    }

    public CriticalRelease Release { get; }

    public override bool CanDismiss => false;

    public override bool Locks => true;

    /// <summary>This copy can download and put the update in by itself.</summary>
    public bool CanUpdateItself => Updater.Current is not null;

    public string VersionText => "Modal " + Core.Net.ModalHttp.Shown(Release.Version);

    /// <summary>The release's own title on GitHub, when it says more than the version number.</summary>
    public string? Headline => string.IsNullOrWhiteSpace(Release.Title) || Release.Title.TrimStart('v', 'V') == Release.Version
        || Release.Title == VersionText ? null : Release.Title;

    public bool HasHeadline => Headline is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    private bool _isWorking;

    [ObservableProperty] private int _percent;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    public bool IsIdle => !IsWorking;

    public bool HasError => !string.IsNullOrEmpty(Error);

    [ObservableProperty] private bool _openedPage;

    [RelayCommand]
    private async Task Fix()
    {
        if (IsWorking) return;
        if (Updater.Current is not { } updater)
        {
            Platform.OpenUrl(Release.Url);
            OpenedPage = true;
            return;
        }

        Error = null;
        Percent = 0;
        IsWorking = true;
        try
        {
            var problem = await Task.Run(() => updater.InstallNowAsync(Release.Version, p => Dispatcher.UIThread.Post(() => Percent = p)));
            if (problem is not null)
            {
                Error = problem + ", then try again.";
                IsWorking = false;
            }
            // Otherwise Modal is closing into the new version.
        }
        catch (Exception ex)
        {
            Error = "Couldn't download the update: " + ex.Message;
            IsWorking = false;
        }
    }

    [RelayCommand]
    private void CloseModal()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) desktop.Shutdown();
    }

    /// <summary>There's something to say about the fix, so "What's fixed" is there.</summary>
    public bool HasNotes => Release.Notes.Length > 0;

    /// <summary>"What's fixed" is open.</summary>
    [ObservableProperty] private bool _showsNotes;

    [RelayCommand]
    private void ToggleNotes() => ShowsNotes = !ShowsNotes;
}
