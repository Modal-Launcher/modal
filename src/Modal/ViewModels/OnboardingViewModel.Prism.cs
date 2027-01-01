using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Core.Import;
using Modal.Services;

namespace Modal.ViewModels;

// The step for someone who comes from Prism Launcher. It's only there when that has instances Modal can take and doesn't
// have yet; without it the tour is the same as ever. The copying is real from the moment it starts (into their own library,
// not the Modal beside the words, which is gone after the tour) and goes on through the other steps and after the tour.
public sealed partial class OnboardingViewModel
{
    /// <summary>The instances to pick from.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PrismText))]
    private PrismPickerViewModel? _prism;

    /// <summary>The ones that were picked, being copied or done; null while they're being picked.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPickingFromPrism), nameof(ShowNext), nameof(ShowSkipTour))]
    private PrismImport? _import;

    /// <summary>Some came along before those (see <see cref="PickAgain"/>).</summary>
    private bool _hasEarlier;

    /// <summary>On the step, still picking: Import takes Next's place, and leaving them out reads "Not now".</summary>
    public bool IsPickingFromPrism => IsPrismStep && Import is null;

    public bool ShowSkipTour => IsTourStep && !IsPickingFromPrism && !MustAgree;

    private async Task AddPrismStepAsync(Task<PrismLibrary?> finding)
    {
        PrismLibrary? library;
        try
        {
            library = await finding;
        }
        catch (Exception ex)
        {
            UsageLog.Note("tour", "couldn't look for Prism Launcher: " + ex.Message);
            return;
        }
        // Just before making an instance, unless they're past that already
        var at = _steps.IndexOf(Step.FirstInstance);
        if (library is null || _finished || Index >= at) return;
        var picker = new PrismPickerViewModel(_services, library);
        if (!picker.HasNew)
        {
            picker.Dispose();
            return;
        }
        Prism = picker;
        _steps.Insert(at, Step.Prism);
        Marks.Insert(at, new OnboardingMark(NameOf(Step.Prism)));

        // None of them turned out to be possible after all (a Minecraft version that Modal can't get, say): the tour goes
        // back to what it was, unless they're looking at them by now
        await picker.Looked;
        if (_finished || picker.HasNew || Prism != picker || Index >= _steps.IndexOf(Step.Prism)) return;
        Marks.RemoveAt(at);
        _steps.RemoveAt(at);
        Prism = null;
        picker.Dispose();
    }

    public string PrismText => Import switch
    {
        { IsRunning: true } => "The copying goes on while you take the rest of the tour, and after it.",
        { Imported.Count: > 0 } => "You'll find them on the Instances page after the tour. Prism Launcher still has its own.",
        not null => "Nothing was copied. You can try again now, or later from New on the Instances page.",
        null when Prism?.Rows.Count is 1 => "Modal found an instance in Prism Launcher, and can copy it with its worlds, mods and settings. Prism Launcher keeps its own.",
        null => $"Modal found {Prism?.Rows.Count} instances in Prism Launcher. It copies the ones you pick, with their worlds, mods and settings, and Prism Launcher keeps its own.",
    };

    // ------------------------------------------------------------ copying them

    [RelayCommand]
    private async Task ImportFromPrismAsync()
    {
        if (Prism is not { } picker || await picker.StartAsync(isQuiet: true) is not { } import) return;
        if (_finished)
        {
            import.IsQuiet = false;
            return;
        }
        import.PropertyChanged += OnImportChanged;
        Import = import;
        UpdateImport();
    }

    private void OnImportChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(PrismImport.IsRunning)) return;
        // Stopped before any was done: back to picking
        if (Import is { Imported.Count: 0, Failed.Count: 0 }) PickAgain();
        else UpdateImport();
    }

    public bool IsCopying => Import is { IsRunning: true };
    public bool IsCopied => Import is { IsRunning: false };

    public bool HasCopied => IsCopied && Import!.Imported.Count > 0;

    public string CopiedText => Import?.Imported switch
    {
        [var only] => $"{only.Name} is in your library",
        { Count: var many } => $"{many} instances are in your library",
        null => "",
    };

    public bool HasNotCopied => IsCopied && Import!.Failed.Count > 0;

    public string NotCopiedText => Import?.FailedText ?? "";

    /// <summary>There are more to pick, or ones to try again.</summary>
    public bool CanPickAgain => IsCopied && Prism is { } picker && picker.Rows.Any(r => r.CanPick && !_services.Prism.IsImported(r.From));

    public string PickAgainText => HasNotCopied ? "Try again" : "Import more";

    private void UpdateImport()
    {
        OnPropertyChanged(nameof(PrismText));
        OnPropertyChanged(nameof(IsCopying));
        OnPropertyChanged(nameof(IsCopied));
        OnPropertyChanged(nameof(HasCopied));
        OnPropertyChanged(nameof(CopiedText));
        OnPropertyChanged(nameof(HasNotCopied));
        OnPropertyChanged(nameof(NotCopiedText));
        OnPropertyChanged(nameof(CanPickAgain));
        OnPropertyChanged(nameof(PickAgainText));
        // and the steps after it
        OnPropertyChanged(nameof(HasImported));
        OnPropertyChanged(nameof(FirstInstance));
        OnPropertyChanged(nameof(SignInText));
        OnPropertyChanged(nameof(EndsWithImported));
        OnPropertyChanged(nameof(EndsWithNew));
    }

    [RelayCommand]
    private void StopCopying() => Import?.Cancel();

    /// <summary>Back to the list, as it was left; what's in Modal by now is marked.</summary>
    [RelayCommand]
    private void PickAgain()
    {
        if (Prism is not { } old) return;
        _hasEarlier |= HasCopied;
        old.Dispose();
        Prism = new PrismPickerViewModel(_services, old.Library, old);
        Import = null;
        UpdateImport();
    }

    // ------------------------------------------------------------ the end

    /// <summary>Instances of theirs are in the library, or on their way there.</summary>
    public bool HasImported => _hasEarlier || IsCopying || HasCopied;

    /// <summary>What the tour ends on: the instance they made, else the ones that came along, else making one.</summary>
    public bool EndsWithImported => First is null && HasImported;
    public bool EndsWithNew => First is null && !HasImported;

    [RelayCommand]
    private void StartWithInstances()
    {
        StartWith = OnboardingNext.Instances;
        Finish();
    }

    private void LeavePrism()
    {
        Prism?.Dispose();
        if (Import is not { } import) return;
        import.PropertyChanged -= OnImportChanged;
        import.IsQuiet = false; // from here on it says how it went, as the tour doesn't
    }
}
