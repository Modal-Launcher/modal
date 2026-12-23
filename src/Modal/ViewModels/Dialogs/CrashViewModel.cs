using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Controls.Scenes;
using Modal.Core.Crashes;
using Modal.Services;
using Modal.UI.Icons;

namespace Modal.ViewModels.Dialogs;

/// <summary>
/// After a crash Modal recognized: what happened in plain English, what it went by, and a button that fixes it.
/// Once fixed, the game can be started again from here.
/// </summary>
public sealed partial class CrashViewModel : DialogViewModel
{
    private readonly AppServices _services;
    private readonly InstanceViewModel _instance;
    private CancellationTokenSource? _work;

    public CrashViewModel(AppServices services, InstanceViewModel instance, CrashDiagnosis diagnosis)
    {
        _services = services;
        _instance = instance;
        Diagnosis = diagnosis;
        _title = diagnosis.Title;
        _explanation = diagnosis.Explanation;
        _fixButtonText = diagnosis.Fix.ButtonText;
        _fixSummary = diagnosis.Fix.Summary;
        if (diagnosis.Fix.Kind == CrashFixKind.InstallMods) _resolving = ResolveNamesAsync();
    }

    public static Task ShowAsync(AppServices services, InstanceViewModel instance, CrashDiagnosis diagnosis)
        => services.Dialogs.ShowAsync(new CrashViewModel(services, instance, diagnosis));

    public CrashDiagnosis Diagnosis { get; }

    public string Overline => $"{_instance.Name} crashed";

    /// <summary>The instance in the picture: it broke, and is put back together.</summary>
    public BlockArt Block => _block ??= BlockArt.For(_instance);
    private BlockArt? _block;

    public string FixedTitle => $"{_instance.Name} is fixed";
    [ObservableProperty] private string _title;
    [ObservableProperty] private string _explanation;
    public string? Evidence => Diagnosis.Evidence;
    public bool HasEvidence => !string.IsNullOrWhiteSpace(Diagnosis.Evidence);

    public bool HasFix => Diagnosis.Fix.Kind != CrashFixKind.None;
    [ObservableProperty] private string _fixButtonText;
    [ObservableProperty] private string _fixSummary;

    // ------------------------------------------------------------ real names for missing mods

    private readonly Task? _resolving;
    private IReadOnlyDictionary<string, ResolvedMod>? _resolved;
    private readonly CancellationTokenSource _closing = new();

    /// <summary>
    /// A log names a missing mod by its id ("cloth-config2"); Modrinth or CurseForge know it by its real name
    /// ("Cloth Config API"). The popup switches to that name as soon as it's found, and the fix installs that project.
    /// </summary>
    private async Task ResolveNamesAsync()
    {
        try
        {
            var found = await CrashFixer.ResolveModsAsync(_services, Diagnosis.Fix.Targets, _closing.Token);
            _resolved = found;
            foreach (var (id, mod) in found)
            {
                Title = RealName(Title, id, mod.Title);
                Explanation = RealName(Explanation, id, mod.Title);
                FixButtonText = RealName(FixButtonText, id, mod.Title);
                FixSummary = RealName(FixSummary, id, mod.Title);
            }
        }
        catch (Exception)
        {
            // Offline: the ids stay, and the fix looks them up again
        }
    }

    /// <summary>The id written as a word of its own ("cloth-config", not inside "cloth-config-api") becomes the name.</summary>
    private static string RealName(string text, string id, string name) =>
        System.Text.RegularExpressions.Regex.Replace(text, $@"(?<![\w\-.]){System.Text.RegularExpressions.Regex.Escape(id)}(?![\w\-])",
            name.Replace("$", "$$"), System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    // ------------------------------------------------------------ after a fix to the mods

    /// <summary>Mods were changed: the Content tab shows them, marked.</summary>
    public bool ShowContentButton => IsFixed && CrashFixer.ChangesMods(Diagnosis.Fix);

    [RelayCommand]
    private void ShowContent()
    {
        Close();
        _services.Navigator?.OpenInstance(_instance, InstanceTab.Content);
    }

    /// <summary>A fix that changes something (rather than opening a page): it gets the "how to fix" box.</summary>
    public bool FixRepairs => Diagnosis.Fix.Repairs;
    public bool FixOpens => HasFix && !FixRepairs;

    public LucideIconKind FixIcon => Diagnosis.Fix.Kind switch
    {
        CrashFixKind.OpenUri => LucideIconKind.ExternalLink,
        CrashFixKind.OpenFolder => LucideIconKind.FolderOpen,
        CrashFixKind.InstallMods or CrashFixKind.UpdateMods => LucideIconKind.Download,
        CrashFixKind.EnableMods => LucideIconKind.ToggleRight,
        _ => LucideIconKind.Wrench,
    };

    public LucideIconKind Icon => Diagnosis.Category switch
    {
        CrashCategory.Memory => LucideIconKind.MemoryStick,
        CrashCategory.Java => LucideIconKind.Coffee,
        CrashCategory.GameFiles => LucideIconKind.Package,
        CrashCategory.Mods => LucideIconKind.Puzzle,
        CrashCategory.Graphics => LucideIconKind.Monitor,
        CrashCategory.Settings => LucideIconKind.SlidersHorizontal,
        CrashCategory.World => LucideIconKind.Earth,
        _ => LucideIconKind.HardDrive,
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowFixButton), nameof(CanDismiss))]
    private bool _isFixing;

    [ObservableProperty] private string? _status;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowFixButton), nameof(ShowSummary), nameof(ShowContentButton))]
    private bool _isFixed;

    [ObservableProperty] private string? _result;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    public bool HasError => Error is not null;
    public bool ShowFixButton => HasFix && !IsFixed;
    public bool ShowSummary => FixRepairs && !IsFixed;
    public bool HasResult => !string.IsNullOrEmpty(Result);

    partial void OnResultChanged(string? value) => OnPropertyChanged(nameof(HasResult));

    public override bool CanDismiss => !IsFixing;

    [RelayCommand]
    private async Task FixAsync()
    {
        if (IsFixing || !HasFix) return;
        if (FixRepairs && _instance.IsBusy)
        {
            Error = "Close the game first, then try again.";
            return;
        }
        _work?.Cancel();
        var cts = _work = new CancellationTokenSource();
        IsFixing = true;
        Error = null;
        Status = "Fixing…";
        try
        {
            var progress = new Progress<string>(s => Status = s);
            // The names being looked up are what gets installed (a moment's wait at most).
            if (_resolving is { IsCompleted: false })
            {
                Status = "Finding the mods";
                await _resolving.WaitAsync(cts.Token);
            }
            var done = await CrashFixer.ApplyAsync(_services, _instance, Diagnosis.Fix, progress, cts.Token, _resolved);
            if (!FixRepairs) return; // a page or folder opened: nothing changed here
            Result = done;
            IsFixed = true;
            _instance.Refresh();
        }
        catch (OperationCanceledException)
        {
            // closed while working
        }
        catch (Exception ex)
        {
            Error = "Couldn't fix it: " + ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_work, cts)) IsFixing = false;
            Status = null;
        }
    }

    [RelayCommand]
    private void PlayAgain()
    {
        Close(true);
        _ = _services.Sessions.LaunchAsync(_instance);
    }

    [RelayCommand]
    private void ViewLogs()
    {
        Close();
        _services.Navigator?.OpenInstance(_instance, InstanceTab.Logs);
    }

    [RelayCommand]
    private void Cancel() => Close();

    public override void OnClosed()
    {
        _work?.Cancel();
        _closing.Cancel();
    }
}
