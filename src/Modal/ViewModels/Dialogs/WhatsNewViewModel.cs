using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Services;

namespace Modal.ViewModels.Dialogs;

/// <summary>
/// What a version of Modal brought: its description, or everything that changed. Opens only from "See what's new"
/// on the sidebar's card after an update, never by itself.
/// </summary>
public sealed partial class WhatsNewViewModel : DialogViewModel
{
    private const string DescriptionView = "Description", ChangelogView = "Changelog";

    public WhatsNewViewModel(ReleaseNotes notes) => Notes = notes;

    public ReleaseNotes Notes { get; }

    /// <summary>"2.0", or "2.0.1" for a fix; a development build shows the version it's for.</summary>
    public string Number
    {
        get
        {
            var version = Notes.Version.Split('-')[0];
            return version.EndsWith(".0", StringComparison.Ordinal) && version.Count(c => c == '.') > 1 ? version[..^2] : version;
        }
    }

    public string Released => "Released " + Formatting.Date(Notes.Released, d => d.Long, "d MMMM yyyy");

    public IReadOnlyList<string> Views { get; } = new[] { DescriptionView, ChangelogView };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowDescription), nameof(ShowChangelog))]
    private string _selectedView = DescriptionView;

    public bool ShowDescription => !ShowChangelog;
    public bool ShowChangelog => SelectedView == ChangelogView;

    [RelayCommand]
    private void Done() => Close(true);
}
