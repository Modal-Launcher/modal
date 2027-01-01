using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Services;
using Modal.ViewModels.Dialogs;

namespace Modal.ViewModels;

// The first step: the Terms of Use. Their main points in the tour's words, and the whole text where the working Modal is on
// the other steps (that comes once they've agreed). Not there when they already agreed in this version: the tour shown
// again from Settings, or one that was left halfway.
public sealed partial class OnboardingViewModel
{
    public OnboardingStep TermsStep { get; } = new("Before you start",
        "These are the main points of Modal's Terms of Use. The full text is what counts, so please read it before you agree.",
        TermsViewModel.MainPoints.Select(p => new OnboardingFact(p.Label, p.Text)).ToList());

    public string TermsVersionText => TermsViewModel.VersionText;

    public bool IsTermsStep => Current == Step.Terms;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MustAgree), nameof(ShowNext), nameof(ShowSkipTour))]
    private bool _hasAgreed;

    /// <summary>On the step and not agreed yet: the ways on are agreeing or closing Modal. Next, Skip tour and their keys do nothing.</summary>
    public bool MustAgree => IsTermsStep && !HasAgreed;

    [RelayCommand]
    private void AgreeToTerms()
    {
        if (!MustAgree) return;
        TermsGate.Agree(_services);
        HasAgreed = true;
        Next();
    }

    /// <summary>In a window too narrow for the text beside the words, it opens over them.</summary>
    [RelayCommand]
    private void ReadTerms() => _ = _services.Dialogs.ShowAsync(new TermsViewModel(_services, asks: false));

    [RelayCommand]
    private static void CloseModal()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) desktop.Shutdown();
    }
}
