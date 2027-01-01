using Modal.Core.Legal;
using Modal.Core.Net;

namespace Modal.Services;

/// <summary>
/// Modal can't be used until someone has agreed to the Terms of Use: in the welcome tour on the first start, and in a
/// pop-up that can't be closed on the first start of every version after that. Until then no game starts, and links and
/// notices wait. (The tour's own working Modal never asks.)
/// </summary>
public static class TermsGate
{
    public static bool IsClosed(AppServices services)
        => !services.IsDemo && Terms.IsNeeded(services.Settings.Current, ModalHttp.LauncherVersion);

    public static void Agree(AppServices services)
    {
        Terms.Current.Agree(services.Settings.Current, ModalHttp.LauncherVersion, DateTimeOffset.Now);
        services.Settings.Save();
        UsageLog.Note("terms", "agreed to version " + Terms.Current.Version);
    }

    /// <summary>Waits for what comes after agreeing (a link Modal was opened with, a notice).</summary>
    public static async Task WaitAsync(AppServices services)
    {
        while (IsClosed(services)) await Task.Delay(300);
    }
}
