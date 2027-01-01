using CommunityToolkit.Mvvm.Input;
using Modal.Services;

namespace Modal.ViewModels.Dialogs;

/// <summary>
/// Shown once, on the first start after the update that fixed the "minecraft2shell" font exploit: what happened, and
/// what Modal did about it. Players who installed Modal after the fix never see it (there was nothing to tell them).
/// </summary>
public sealed partial class SecurityNoticeViewModel : DialogViewModel
{
    /// <summary>The notice's name in <see cref="Modal.Core.Settings.LauncherSettings.SeenNotices"/>.</summary>
    public const string Key = "minecraft2shell";

    public const string NotesUrl = Updater.RepositoryUrl + "/releases/tag/v1.2.3";

    /// <summary>
    /// After the window opens: the notice, unless it's been shown already. A first start (the welcome tour) only notes
    /// it as seen.
    /// </summary>
    public static async Task ShowOnceAsync(AppServices services)
    {
        var settings = services.Settings.Current;
        if (settings.SeenNotices.Contains(Key)) return;
        if (settings.OnboardingDone) await TermsGate.WaitAsync(services); // asked for first, right after the update
        settings.SeenNotices.Add(Key);
        services.Settings.Save();
        if (!settings.OnboardingDone || services.IsDemo) return;
        await services.Dialogs.ShowAsync(new SecurityNoticeViewModel());
    }

    [RelayCommand]
    private void Done() => Close(true);

    [RelayCommand]
    private void LearnMore() => Platform.OpenUrl(NotesUrl);
}
