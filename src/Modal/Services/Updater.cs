using System.Globalization;
using System.Reflection;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Modal.Core.Install;
using Velopack;
using Velopack.Sources;

namespace Modal.Services;

/// <summary>
/// Keeps Modal up to date with Velopack, from the releases on Modal's GitHub. It looks for a new version when Modal starts
/// (unless Modal was started more than <see cref="StartsBeforeSkipping"/> times in the last 2 hours: someone restarting it
/// again and again doesn't ask GitHub each time) and every 2 hours while it's open. A new version is only offered (the
/// card in the sidebar): it's downloaded once Update is clicked there, then put in when Modal closes, or straight away
/// with "Restart now". The exception is a critical update (<see cref="CriticalUpdate"/>), which downloads by itself.
/// </summary>
/// <remarks>
/// Only a copy Velopack can update looks: installed with ModalSetup.exe, the portable ZIP and the AppImage. A development
/// build, and the .deb, .rpm, Flatpak and AUR packages (which their package manager updates), don't.
/// </remarks>
public sealed class Updater
{
    public const string RepositoryUrl = "https://github.com/Modal-Launcher/modal";

    /// <summary>A version's page on Modal's website: where a copy Velopack doesn't update gets a critical update.</summary>
    public static string ChangelogUrl(string version) => "https://modallauncher.com/changelogs/" + Modal.Core.Net.ModalHttp.Shown(version.TrimStart('v', 'V'));

    public static readonly TimeSpan Every = TimeSpan.FromHours(2);

    /// <summary>Starts within <see cref="Every"/> that still look at start; the one after that doesn't.</summary>
    public const int StartsBeforeSkipping = 5;

    private const string StartsFile = "starts.txt";

    private readonly AppServices _services;
    private readonly UpdateManager _manager;
    private readonly SemaphoreSlim _checking = new(1, 1);
    /// <summary>Found and offered, not downloaded.</summary>
    private UpdateInfo? _offered;
    /// <summary>Downloaded: it goes in when Modal closes.</summary>
    private VelopackAsset? _ready;
    private DateTime _lastCheck;
    private bool _restart;

    private Updater(AppServices services, UpdateManager manager)
    {
        _services = services;
        _manager = manager;
    }

    /// <summary>The updater of this copy of Modal, or null when it isn't one Velopack updates.</summary>
    public static Updater? Current { get; private set; }

    public static void Start(AppServices services)
    {
        if (Current is not null) return;
        UpdateManager manager;
        try
        {
            manager = new UpdateManager(new GithubSource(RepositoryUrl, null, false));
            if (!manager.IsInstalled)
            {
                // Its package manager updates it: Modal only says when there's a newer one (the sidebar's button).
                if (!services.IsDemo)
                {
                    // (Packages are Linux's. On Windows this is a development build, which leaves the installed copy's notes be.)
                    // Modal didn't note its version in one before 2.0: someone who has used it already has just updated.
                    if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
                        NoteVersion(services, Modal.Core.Net.ModalHttp.LauncherVersion, services.Settings.Current.OnboardingDone);
                    _ = LookForPackageUpdateAsync();
                }
                return;
            }
        }
        catch (Exception ex)
        {
            Log(services, "Updates are off: " + ex.Message);
            return;
        }

        var updater = Current = new Updater(services, manager);
        Status.Restart = () =>
        {
            if (updater.RestartNow() is { } problem) services.Toasts.Info(problem, "Then choose Restart now again, or close this one too.");
        };
        Status.Update = () => _ = updater.DownloadOfferedAsync();
        NoteVersion(services, manager.CurrentVersion?.ToString(), usedBefore: false);
        var lookNow = RecordStart(Path.Combine(services.Paths.Root, StartsFile), DateTime.UtcNow);
        updater._lastCheck = DateTime.UtcNow;
        _ = updater.RunAsync(lookNow);
    }

    private async Task RunAsync(bool lookNow)
    {
        if (lookNow)
        {
            // A moment after start, so it doesn't compete with Modal opening.
            await Task.Delay(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            await CheckAsync().ConfigureAwait(false);
        }

        // Measured on the clock rather than one long timer, so a PC that slept still looks soon after it wakes.
        while (true)
        {
            await Task.Delay(TimeSpan.FromMinutes(5)).ConfigureAwait(false);
            var since = DateTime.UtcNow - _lastCheck;
            if (since >= Every || since < TimeSpan.Zero) await CheckAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Looks for a newer version on GitHub and offers it (while a critical update locks Modal, it's downloaded too).
    /// Quiet when there's none or GitHub can't be reached; says which for "Check for updates" in the sidebar. A new
    /// version waits out <see cref="ReleaseTrust.Hold"/> first.
    /// </summary>
    public async Task<UpdateCheck> CheckAsync()
    {
        if (!await _checking.WaitAsync(0).ConfigureAwait(false)) return UpdateCheck.Busy;
        try
        {
            _lastCheck = DateTime.UtcNow;
            var update = await _manager.CheckForUpdatesAsync().ConfigureAwait(false);
            if (update is null)
            {
                if (_ready is not null) return UpdateCheck.Found;
                // One offered before was taken back
                _offered = null;
                Dispatcher.UIThread.Post(Status.TakenBack);
                return UpdateCheck.UpToDate;
            }
            var target = update.TargetFullRelease;
            // The one that was chosen goes in first; what's newer still is offered after it (unless it's critical)
            if (_ready is not null && (_ready.Version == target.Version || !CriticalUpdate.IsBlocking)) return UpdateCheck.Found;
            if (await ReleaseTrust.ProblemAsync(_services.Paths.Root, update).ConfigureAwait(false) is { } problem)
            {
                Log(_services, problem);
                Waiting = target.Version.ToString();
                return UpdateCheck.Waiting;
            }
            Waiting = null;
            if (CriticalUpdate.IsBlocking)
            {
                await DownloadAsync(update).ConfigureAwait(false);
                return UpdateCheck.Found;
            }

            var version = target.Version.ToString();
            if (_offered?.TargetFullRelease.Version != target.Version) Log(_services, $"Modal {version} is out: offered in the sidebar.");
            _offered = update;
            Dispatcher.UIThread.Post(() =>
            {
                // (A critical update that locked Modal in the meantime doesn't wait for a click)
                if (CriticalUpdate.IsBlocking) _ = CheckAsync();
                else Status.Found(version);
            });
            return UpdateCheck.Found;
        }
        catch (Exception ex)
        {
            Dispatcher.UIThread.Post(Status.Failed);
            Log(_services, "Couldn't look for updates: " + ex.Message);
            return UpdateCheck.Failed;
        }
        finally
        {
            _checking.Release();
        }
    }

    /// <summary>Update clicked: downloads the version on offer. It's looked up once more first, in case it was taken down since.</summary>
    private async Task DownloadOfferedAsync()
    {
        if (_offered is not { } offered) return;
        Status.Downloading(offered.TargetFullRelease.Version.ToString()); // straight away: the click did something
        await _checking.WaitAsync().ConfigureAwait(false);
        try
        {
            if (await ReleaseTrust.ProblemAsync(_services.Paths.Root, offered).ConfigureAwait(false) is { } problem)
                throw new InvalidOperationException(problem);
            await DownloadAsync(offered).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log(_services, "Couldn't download the update: " + ex.Message);
            Dispatcher.UIThread.Post(() =>
            {
                Status.Failed();
                _services.Toasts.Error("Couldn't download the update", "Check your internet connection and try again.");
            });
        }
        finally
        {
            _checking.Release();
        }
    }

    /// <summary>Downloads a version (its hold already checked), which then goes in when Modal closes.</summary>
    private async Task DownloadAsync(UpdateInfo update, Action<int>? progress = null)
    {
        var version = update.TargetFullRelease.Version.ToString();
        Dispatcher.UIThread.Post(() => Status.Downloading(version));
        await _manager.DownloadUpdatesAsync(update, percent =>
        {
            progress?.Invoke(percent);
            Dispatcher.UIThread.Post(() => Status.Report(percent));
        }).ConfigureAwait(false);
        _ready = update.TargetFullRelease;
        Log(_services, $"Modal {version} is downloaded and goes in when Modal closes.");
        // The card in the sidebar says so (its ring closes into a tick), with Restart now on it.
        Dispatcher.UIThread.Post(() => Status.ReadyToInstall(version));
    }

    /// <summary>
    /// For a critical update: downloads a version at least <paramref name="atLeast"/> (unless it's already here) and
    /// restarts into it. Throws when it can't be downloaded; gives back what's in the way when it can't restart yet.
    /// </summary>
    public async Task<string?> InstallNowAsync(string atLeast, Action<int> progress)
    {
        SemanticVersion.TryParse(atLeast, out var need);
        await _checking.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_ready is null || (need is not null && _ready.Version < need))
            {
                var update = await _manager.CheckForUpdatesAsync().ConfigureAwait(false)
                    ?? throw new InvalidOperationException("GitHub doesn't offer the update to this copy yet.");
                if (need is not null && update.TargetFullRelease.Version < need)
                    throw new InvalidOperationException($"GitHub offers {update.TargetFullRelease.Version}, not {need} yet.");
                if (await ReleaseTrust.ProblemAsync(_services.Paths.Root, update).ConfigureAwait(false) is { } problem)
                {
                    Log(_services, problem);
                    throw new InvalidOperationException(problem);
                }
                await DownloadAsync(update, progress).ConfigureAwait(false);
            }
        }
        finally
        {
            _checking.Release();
        }
        return await Dispatcher.UIThread.InvokeAsync(RestartNow);
    }

    /// <summary>
    /// Closes Modal the usual way (its servers save and stop), puts the update in and opens Modal again. Null when it's
    /// on its way, or what's in the way.
    /// </summary>
    private string? RestartNow()
    {
        // Velopack's Update.exe ends every Modal running from the install folder before it swaps the new version in: one
        // left open wouldn't get to stop its servers.
        if (Status.IsInstalling) return null; // already on its way
        if (OtherCopiesRunning() > 0) return "Close the other Modal windows first";
        // Edits only a button saves are asked about first, as when the window closes (a critical update covers them up)
        if (!CriticalUpdate.IsBlocking && Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime
                { MainWindow.DataContext: ViewModels.MainWindowViewModel { CurrentPage: { HasUnsavedChanges: true } page } })
        {
            _ = AskThenRestartAsync(page);
            return null;
        }
        _restart = true;
        // "Updating Modal" covers the window for a beat first, so closing reads as the update starting rather than
        // Modal vanishing (Velopack then swaps the files in and opens it again, which takes a few seconds).
        Status.InstallingNow();
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            DispatcherTimer.RunOnce(() => desktop.Shutdown(), UpdateStatus.InstallingLead);
        return null;
    }

    private async Task AskThenRestartAsync(ViewModels.PageViewModel page)
    {
        if (await page.DiscardChangesAsync() && RestartNow() is { } problem) _services.Toasts.Info(problem, "Then choose Restart now again, or close this one too.");
    }

    /// <summary>The newer version found last time that's still waiting out <see cref="ReleaseTrust.Hold"/>, if any.</summary>
    public string? Waiting { get; private set; }

    private static UpdateStatus Status => UpdateStatus.Current;

    /// <summary>
    /// For a copy Velopack doesn't update: the newest release on GitHub, when it's newer than this one (null when
    /// it isn't, or GitHub can't be reached). Noted on the status, so the sidebar's button turns blue.
    /// </summary>
    public static async Task<string?> LookForPackageUpdateAsync()
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repos/Modal-Launcher/modal/releases/latest");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await Modal.Core.Net.ModalHttp.Client.SendAsync(request).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            using var json = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
            var tag = json.RootElement.TryGetProperty("tag_name", out var t) ? t.GetString()?.TrimStart('v', 'V') : null;
            if (tag is null || !SemanticVersion.TryParse(tag, out var latest)
                || !SemanticVersion.TryParse(Modal.Core.Net.ModalHttp.LauncherVersion, out var mine) || latest <= mine)
                return null;
            Dispatcher.UIThread.Post(() => Status.PackageUpdate = tag);
            return tag;
        }
        catch
        {
            return null;
        }
    }

    private const string VersionFile = "version.txt";

    /// <summary>
    /// The version that ran last time, swapped for this one. An older one means this version has just been put in, by
    /// Velopack or a package manager: the sidebar's card says so. (Nothing on a first start.)
    /// </summary>
    private static void NoteVersion(AppServices services, string? current, bool usedBefore)
    {
        if (string.IsNullOrEmpty(current)) return;
        var file = Path.Combine(services.Paths.Root, VersionFile);
        string? last = null;
        try
        {
            if (File.Exists(file)) last = File.ReadAllText(file).Trim();
            if (last != current) File.WriteAllText(file, current);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return; // can't tell: say nothing rather than celebrate every start
        }
        var settings = services.Settings.Current;
        var shows = ShowsUpdated(settings, last, current, usedBefore);
        services.Settings.Save();
        if (!shows) return;
        var again = settings.UpdatedRestarts > 0;
        if (!again) Log(services, $"Updated from {last ?? "an older version"} to {current}.");
        Status.UpdatedDismissed = () =>
        {
            settings.UpdatedTo = null;
            services.Settings.Save();
        };
        // Once the window's had a moment to draw, so the card unfolds where it's seen.
        DispatcherTimer.RunOnce(() => Status.JustUpdated(current, again), TimeSpan.FromSeconds(1.2));
    }

    /// <summary>Restarts after an update that still show "Modal updated"; the one after that doesn't.</summary>
    public const int RestartsShowingUpdated = 2;

    /// <summary>
    /// Whether this start shows "Modal updated": the first one of a new version, and the next
    /// <see cref="RestartsShowingUpdated"/>, unless its × was clicked. Counts this start.
    /// </summary>
    /// <param name="last">The version that ran last time, if that's known.</param>
    /// <param name="usedBefore">With <paramref name="last"/> unknown: Modal has been used here, so it was an older one.</param>
    public static bool ShowsUpdated(Modal.Core.Settings.LauncherSettings settings, string? last, string current, bool usedBefore)
    {
        var updated = string.IsNullOrEmpty(last)
            ? usedBefore
            : SemanticVersion.TryParse(last, out var before) && SemanticVersion.TryParse(current, out var now) && now > before;
        if (updated)
        {
            settings.UpdatedTo = current;
            settings.UpdatedRestarts = 0;
            return true;
        }
        if (settings.UpdatedTo == current && ++settings.UpdatedRestarts <= RestartsShowingUpdated) return true;
        settings.UpdatedTo = null;
        settings.UpdatedRestarts = 0;
        return false;
    }

    /// <summary>A critical update has just locked Modal: one that was only on offer downloads now.</summary>
    internal void Hurry()
    {
        if (Status.IsAvailable) _ = CheckAsync();
    }

    /// <summary>
    /// Run as Modal closes: hands a downloaded update to Velopack's Update.exe, which waits for Modal to exit, swaps the
    /// new version in and (after "Restart now") opens it. Not while another Modal from the same folder is still open
    /// (Update.exe would end it; the last one to close puts the update in), nor in the middle of downloading one.
    /// </summary>
    public void ApplyOnExit()
    {
        var idle = false;
        try
        {
            idle = _checking.Wait(TimeSpan.FromSeconds(2));
            if (!idle) return;
            if (OtherCopiesRunning() > 0) return;
            // Only a package that waited out its hold in this run, not whatever is lying in the packages folder from before
            if (_ready is not { } pending) return;
            _manager.WaitExitThenApplyUpdates(pending, silent: true, restart: _restart, restartArgs: null);
        }
        catch (Exception ex)
        {
            Log(_services, "Couldn't put the update in: " + ex.Message);
        }
        finally
        {
            if (idle) _checking.Release();
        }
    }

    /// <summary>
    /// Other Modal processes running from this copy's folder (Windows: Velopack's Update.exe ends them all; the AppImage
    /// is replaced as a file and leaves running ones be).
    /// </summary>
    private static int OtherCopiesRunning()
    {
        if (!OperatingSystem.IsWindows() || Environment.ProcessPath is not { } exe) return 0;
        var appDir = Path.GetDirectoryName(exe)!;
        // The install (or portable) folder: the one holding "current", where Update.exe looks.
        var root = string.Equals(Path.GetFileName(appDir), InstallInfo.AppFolder, StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(appDir)! : appDir;
        root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var count = 0;
        foreach (var p in System.Diagnostics.Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
        {
            using (p)
            {
                try
                {
                    if (p.Id != Environment.ProcessId && p.MainModule?.FileName is { } file
                        && Path.GetFullPath(file).StartsWith(root, StringComparison.OrdinalIgnoreCase))
                        count++;
                }
                catch
                {
                    // another user's process, or one that just ended
                }
            }
        }
        return count;
    }

    /// <summary>
    /// Notes this start and says whether to look for updates now: not when Modal has been started more than
    /// <see cref="StartsBeforeSkipping"/> times in the last 2 hours, counting this one.
    /// </summary>
    public static bool RecordStart(string file, DateTime now)
    {
        var starts = new List<DateTime>();
        try
        {
            if (File.Exists(file))
                foreach (var line in File.ReadLines(file))
                    if (DateTime.TryParse(line, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at))
                        starts.Add(at.ToUniversalTime());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // counted as no starts before this one
        }

        // A start "in the future" is from a clock that was set back since: it doesn't count.
        starts.RemoveAll(at => now - at >= Every || at > now);
        starts.Add(now);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllLines(file, starts.TakeLast(StartsBeforeSkipping * 4).Select(at => at.ToString("O", CultureInfo.InvariantCulture)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // looked at next start as if this one hadn't happened
        }
        return starts.Count <= StartsBeforeSkipping;
    }

    /// <summary>
    /// Run by Velopack (as <c>Modal.exe --veloapp-updated</c>) once it has put a new version in, before that opens: the
    /// entry in Installed apps goes back to Modal's own (Velopack's update rewrites it) with the new version number.
    /// </summary>
    public static void AfterUpdate(string version) => KeepOwnUninstallEntry(version);

    /// <summary>For a copy ModalSetup.exe installed: Installed apps shows this version and uninstalls with Modal's uninstaller.</summary>
    public static void KeepOwnUninstallEntry(string? version = null)
    {
        if (!OperatingSystem.IsWindows() || Environment.ProcessPath is not { } exe) return;
        try
        {
            if (InstallInfo.InstallRootOf(AppContext.BaseDirectory) is not { } root) return;
            if (string.IsNullOrEmpty(version))
                version = Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0];
            if (string.IsNullOrEmpty(version)) return;
            InstallInfo.EnsureRegistered(root, exe, version);
        }
        catch
        {
            // Installed apps keeps what it shows
        }
    }

    private static void Log(AppServices services, string text)
    {
        try
        {
            File.AppendAllText(Path.Combine(services.Paths.Logs, "modal.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] Updates: {text}{Environment.NewLine}");
        }
        catch
        {
            // logging must never throw
        }
    }
}

/// <summary>What looking for an update found.</summary>
public enum UpdateCheck
{
    UpToDate,
    Found,
    Failed,
    /// <summary>Already looking (or downloading): the card says how that goes.</summary>
    Busy,
    /// <summary>A newer version is out, but hasn't been for <see cref="ReleaseTrust.Hold"/> yet (<see cref="Updater.Waiting"/>).</summary>
    Waiting,
}
