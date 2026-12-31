using Avalonia.Controls;
using Avalonia.Threading;
using Modal.Core.Auth;
using Modal.Core.Crashes;
using Modal.Core.Launch;
using Modal.ViewModels;
using Modal.ViewModels.Dialogs;

namespace Modal.Services;

/// <summary>Runs the Play flow: sign-in check → prepare (download/install) → start → watch the process.</summary>
public sealed class GameSessionManager
{
    private readonly AppServices _services;
    private readonly Dictionary<string, GameSession> _sessions = new();

    /// <summary>Games stopped before Fabric's error window opened, with what Modal recognised (see FabricErrorWatch).</summary>
    private readonly Dictionary<GameSession, CrashDiagnosis> _caught = new();
    private bool _minimizedForGame;

    public GameSessionManager(AppServices services)
    {
        _services = services;
    }

    public int RunningCount => _sessions.Count;

    /// <summary>A game is running in the sandbox (MainWindowViewModel locks Modal's window then, on X11).</summary>
    public bool SandboxedGameRunning => _sessions.Values.Any(s => s.Sandboxed && !s.HasExited);

    /// <summary>Raised on the UI thread when a sandboxed game starts or ends.</summary>
    public event Action? SandboxedGamesChanged;

    /// <summary>Stops every game running in the sandbox (the lock screen's button).</summary>
    public void StopSandboxed()
    {
        foreach (var session in _sessions.Values.Where(s => s.Sandboxed).ToList()) session.Kill();
    }

    /// <param name="joinServer">Optional server address to join as soon as the game has started.</param>
    /// <param name="joinWorld">Optional world (folder name) to open as soon as the game has started.</param>
    public async Task LaunchAsync(InstanceViewModel vm, string? joinServer = null, string? joinWorld = null)
    {
        if (!vm.IsIdle || CriticalUpdate.IsBlocking || TermsGate.IsClosed(_services)) return;
        if (_services.IsDemo)
        {
            await PretendLaunchAsync(vm);
            return;
        }

        // Modules that check games first ("launch.check") can ask you to wait; you can always play anyway
        if (!await _services.Modules.CheckLaunchAsync(vm) || !vm.IsIdle) return;

        // No internet: Play's offline picker is the only way to play as an offline name (or a Microsoft account's
        // own name, offline), and only once a Microsoft account here is proven to own the game.
        MinecraftAccount? account = null;
        var playOffline = false;
        if (!await Core.Net.Connectivity.IsOnlineAsync(CancellationToken.None))
        {
            var choice = await OfflinePlayViewModel.ShowAsync(_services);
            if (choice is null || !vm.IsIdle) return;
            account = choice.Account;
            playOffline = account is not null;
        }
        if (account is null)
        {
            account = _services.Accounts.Active ?? await LoginViewModel.ShowAsync(_services);
            if (account is null) return;
        }
        // Another Play, an update or a delete of it may have begun while this looked for the internet or an account.
        if (!vm.IsIdle || !_services.InstanceStore.All.Contains(vm)) return;

        using var cts = new CancellationTokenSource();
        vm.PrepareCancellation = cts;
        vm.State = InstanceState.Preparing;
        vm.Report(new LaunchProgress("Signing in"));
        vm.Log.Clear();
        vm.AppendLog($"Modal {Core.Net.ModalHttp.ShownVersion} — launching {vm.Name} ({vm.Subtitle})");

        // Once the game is running, nothing that goes wrong after can make the instance look stopped (Play would start
        // it a second time).
        var started = false;
        try
        {
            // A modpack update cut short (Modal closed or the power went halfway) is put back first, so the game never
            // starts with half of one version and half of the other.
            if (!await Task.Run(() => Core.Mods.ModpackInstaller.RecoverInterruptedUpdate(vm.Model), cts.Token))
                throw new Core.Mods.ModPlatformException("This file is in use, most likely by Minecraft. Close the game and try again.");
            // An instance that keeps to a friend's list: what differs is shown first
            await _services.SharedMods.BeforeLaunchAsync(vm, cts.Token);
            // Modules that do something first (a backup, a setting), before anything of the instance is read
            await _services.Modules.BeforeLaunchAsync(vm, cts.Token);
            vm.Report(new LaunchProgress("Signing in"));
            // Signing in (a token refresh is a few round trips to Microsoft and Mojang) and checking the game's files
            // happen side by side: neither needs the other.
            var accountTask = playOffline
                ? _services.Accounts.GetOfflineLaunchAccountAsync(account, cts.Token)
                : _services.Accounts.GetLaunchAccountAsync(account, cts.Token);
            // Modgrade's malware list, downloaded again (alongside the rest) once the copy here is three days old
            var modgradeTask = _services.Modgrade.RefreshIfStaleAsync(cts.Token);
            var progress = new Progress<LaunchProgress>(vm.Report);
            var prepareTask = Task.Run(() => _services.Launcher.PrepareAsync(
                vm.Model, _services.LaunchDefaults, progress, line => vm.AppendLog(line), cts.Token), cts.Token);
            LaunchAccount launchAccount;
            try
            {
                launchAccount = await accountTask;
            }
            catch
            {
                cts.Cancel();
                try { await prepareTask; } catch { /* stopped because signing in failed */ }
                throw;
            }
            var prepared = await prepareTask;
            _services.Instances.Save(vm.Model);

            // Every start: the instance's files against that list, here on this PC (Modgrade never sees which).
            // Before anything else changes (the look, synced files), so a stopped start leaves nothing behind.
            vm.Report(new LaunchProgress("Checking for malware"));
            if (await modgradeTask is { } note) vm.AppendLog("[Modal] " + note);
            if (!_services.Modgrade.IsAvailable) vm.AppendLog("[Modal] No malware list from Modgrade yet, so files weren't checked", LogLevel.Warn);
            var malware = await Task.Run(() => _services.Modgrade.Check(vm.Model, cts.Token), cts.Token);
            if (malware.Count > 0)
            {
                foreach (var found in malware)
                    vm.AppendLog($"[Modal] Modgrade found malware in {Path.GetFileName(found.Path)} ({found.Title}): {found.Url}", LogLevel.Error);
                if (!await MalwareFoundViewModel.ShowAsync(_services, vm.Name, malware)) throw new OperationCanceledException();
                await Core.Security.ModgradeList.RemoveAsync(vm.Model, malware);
                vm.NotifyContentChanged(Array.Empty<(string, string)>()); // its Content tab may be open: they are gone from it
                vm.AppendLog($"[Modal] Removed {malware.Count} file(s) with malware");
                _services.Toasts.Success(malware.Count == 1 ? "Removed 1 file with malware" : $"Removed {malware.Count} files with malware");
            }

            // "Wear if" rules: the skin and cape for this game, put on just before it starts.
            if (_services.WearRules.Rules.Count > 0 && !playOffline) // skins are a Microsoft account's, online
            {
                vm.Report(new LaunchProgress("Changing your look"));
                try
                {
                    foreach (var line in await _services.Wear.ApplyAsync(account, vm, joinServer, joinWorld, cts.Token))
                        vm.AppendLog("[Modal] " + line);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    vm.AppendLog("[Modal] Couldn't change your skin or cape: " + ex.Message, LogLevel.Warn);
                    _services.Toasts.Warning("Couldn't change your look for this game", ex is HttpRequestException ? "Check your internet connection." : ex.Message);
                }
            }

            // Sandboxed and sharing folders: only with every sharer sandboxed and none of them running (before Sync links
            // anything, so a running game can't race it either).
            if (_services.LaunchDefaultsFor(vm.Model).Sandbox
                && _services.Sync.SandboxSharingProblem(vm.Model, other => _sessions.Values.Any(s => !s.HasExited && s.Instance.Id == other.Id)) is { } problem)
                throw new InvalidOperationException(problem);

            // Settings › Sync: worlds, settings and the rest, each from where it was picked to sync from
            vm.Report(new LaunchProgress("Syncing"));
            cts.Token.ThrowIfCancellationRequested();
            foreach (var line in await _services.Sync.PrepareAsync(vm)) vm.AppendLog("[Modal] " + line);

            vm.Report(new LaunchProgress("Starting Minecraft"));
            vm.AppendLog($"Java: {prepared.Java.ExecutablePath} ({prepared.Java.Source})");
            var defaults = _services.LaunchDefaultsFor(vm.Model);
            vm.AppendLog(!defaults.Sandbox ? "Sandbox: off"
                : defaults.SandboxLocalNetwork ? "Sandbox: on (local network allowed)" : "Sandbox: on");

            if (joinServer is not null) vm.AppendLog($"Joining {joinServer} once the game has loaded");
            if (joinWorld is not null)
            {
                if (GameLauncher.SupportsQuickPlayWorld(prepared.Version.Merged))
                {
                    vm.AppendLog($"Opening the world \"{joinWorld}\" once the game has loaded");
                }
                else
                {
                    _services.Toasts.Info("Pick the world in Singleplayer",
                        $"Minecraft {vm.GameVersion} can't open a world straight away (that came in 1.20), so it starts at the title screen.");
                }
            }
            // Cancel pressed while syncing or as the look changed: the game doesn't start.
            cts.Token.ThrowIfCancellationRequested();
            // One sandboxed game at a time on Windows: they share one sandbox, so two would reach each other's files.
            // (The helper also refuses, which covers games started by an earlier Modal or another copy of it.)
            if (defaults.Sandbox && OperatingSystem.IsWindows() && _sessions.Values.FirstOrDefault(s => s.Sandboxed && !s.HasExited) is { } other)
                throw new InvalidOperationException(
                    $"{other.Instance.Config.Name} is already running in the game sandbox, and only one sandboxed game runs at a time "
                    + "(they would share their files). Close it first, or turn the sandbox off in Settings › Game.");
            var session = _services.Launcher.Start(prepared, launchAccount, defaults, joinServer, joinWorld);
            _sessions[vm.Id] = session;
            started = true;
            if (session.Sandboxed) SandboxedGamesChanged?.Invoke();
            session.LogReceived += line => vm.AppendLog(line.Text, line.Level);
            session.Exited += s => Dispatcher.UIThread.Post(() => OnExited(vm, s));
            if (vm.Loader == Core.Loaders.LoaderType.Fabric && _services.Settings.Current.HideFabricErrorWindow)
                FabricErrorWatch.Attach(session, text => Diagnose(vm, session, 1, null, text).Diagnosis, diagnosis =>
                {
                    lock (_caught) _caught[session] = diagnosis;
                });

            vm.State = InstanceState.Running;
            _services.Presence.GameStarted(vm, session.StartedAt, joinServer, joinWorld);
            _services.Modules.GameStarted(vm);
            _services.SharedMods.GameStarted(vm);
            UsageLog.Note("game", $"started {vm.Name} ({vm.LoaderName} {vm.GameVersion})");

            // Preparing parses big manifests and streams thousands of files; give that memory back
            // now that the launcher will mostly sit idle while the game runs.
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            vm.Model.Config.LastPlayed = DateTimeOffset.Now;
            _services.Instances.Save(vm.Model);
            _services.InstanceStore.MoveToTop(vm);
            vm.Refresh();

            if (_services.Settings.Current.MinimizeOnLaunch && _services.MainWindow is { } window)
            {
                window.WindowState = WindowState.Minimized;
                _minimizedForGame = true;
            }
        }
        catch (Exception ex) when (started)
        {
            // The game is running: this was only the bookkeeping after it started (saving when it was last played).
            vm.AppendLog("[Modal] " + ex.Message, LogLevel.Warn);
        }
        catch (OperationCanceledException)
        {
            vm.State = InstanceState.Idle;
            _ = _services.Wear.RestoreAsync(vm); // a "Wear if" skin or cape put on for this game goes back
            _services.Toasts.Info(Spelling.Apply("Launch cancelled"));
        }
        catch (AuthException ex)
        {
            vm.State = InstanceState.Idle;
            _ = _services.Wear.RestoreAsync(vm);
            _services.Toasts.Error("Couldn't sign in", ex.Message, "Sign in again", () => _ = LoginViewModel.ShowAsync(_services));
        }
        catch (Exception ex)
        {
            vm.State = InstanceState.Idle;
            _ = _services.Wear.RestoreAsync(vm);
            vm.AppendLog(ex.ToString(), LogLevel.Error);
            var message = ex is HttpRequestException { StatusCode: null }
                ? "Couldn't connect. Check your internet connection and try again."
                : ex.Message;
            _services.Toasts.Error($"Couldn't start {vm.Name}", message, "View logs",
                () => _services.Navigator?.OpenInstance(vm, InstanceTab.Logs));
        }
        finally
        {
            vm.PrepareCancellation = null;
            vm.Refresh();
        }
    }

    /// <summary>When each of the welcome tour's "running" games was started (see <see cref="PretendLaunchAsync"/>).</summary>
    private readonly Dictionary<string, DateTime> _pretendRunning = new();

    /// <summary>
    /// The welcome tour's Play: the same stages, progress and log as getting a game ready, at a believable pace, and
    /// the folders a real start leaves (placeholders, no JSON), then it's "running" (played just now, at the top of the
    /// list, the sidebar's activity) until Stop. Nothing is downloaded and no game starts. Cancel works as for real.
    /// </summary>
    private async Task PretendLaunchAsync(InstanceViewModel vm)
    {
        using var cts = new CancellationTokenSource();
        vm.PrepareCancellation = cts;
        vm.State = InstanceState.Preparing;
        vm.Log.Clear();
        vm.AppendLog($"Modal {Core.Net.ModalHttp.ShownVersion} — launching {vm.Name} ({vm.Subtitle})");
        var java = JavaFor(vm.GameVersion);
        var started = false;
        try
        {
            async Task Stage(string stage, int ms) { vm.Report(new LaunchProgress(stage)); await Task.Delay(ms, cts.Token); }
            async Task Files(string stage, int files, int ms)
            {
                for (var done = 0; done <= files; done += Math.Max(1, files / 24))
                {
                    vm.Report(new LaunchProgress(stage, (double)done / files, $"{done} of {files} files"));
                    await Task.Delay(ms / 24, cts.Token);
                }
            }
            await Stage("Signing in", 400);
            await Stage("Checking Minecraft " + vm.GameVersion, 500);
            await Stage($"Checking Java {java}", 400);
            await Stage("Downloading game", 400);
            await Files("Downloading libraries", 64, 1200);
            await Files("Downloading assets", 3420, 1800);
            vm.Report(new LaunchProgress("Ready", 1));
            await Stage("Starting Minecraft", 700);

            var now = DateTime.Now;
            var loader = vm.Loader == Core.Loaders.LoaderType.Vanilla ? "" : $" with {vm.LoaderName} {vm.LoaderVersion}";
            var log = new[]
            {
                $"[{now:HH:mm:ss}] [main/INFO]: Loading Minecraft {vm.GameVersion}{loader}",
                $"[{now:HH:mm:ss}] [main/INFO]: Java {java} on Windows",
                $"[{now:HH:mm:ss}] [Render thread/INFO]: Setting user: Player",
                $"[{now:HH:mm:ss}] [Render thread/INFO]: Backend library: LWJGL version 3.3.3",
                $"[{now:HH:mm:ss}] [Render thread/INFO]: Reloading ResourceManager: vanilla{(vm.SupportsMods ? ", mods" : "")}",
                $"[{now:HH:mm:ss}] [Render thread/INFO]: Sound engine started",
            };
            foreach (var line in log) vm.AppendLog(line);
            vm.AppendLog("[Modal] This is the welcome tour's Modal: no game really starts here. Stop ends it.", LogLevel.Debug);
            var demo = _services;
            await Task.Run(() => DemoData.CreateLaunchFolders(demo.Paths, vm.Model, java, log));

            _pretendRunning[vm.Id] = now;
            started = true;
            vm.State = InstanceState.Running;
            vm.Model.Config.LastPlayed = DateTimeOffset.Now;
            _services.Instances.Save(vm.Model);
            _services.InstanceStore.MoveToTop(vm);
        }
        catch (OperationCanceledException)
        {
            _services.Toasts.Info(Spelling.Apply("Launch cancelled"));
        }
        catch (Exception ex)
        {
            vm.AppendLog(ex.ToString(), LogLevel.Error);
        }
        finally
        {
            vm.PrepareCancellation = null;
            if (!started) vm.State = InstanceState.Idle;
            vm.Refresh();
        }
    }

    /// <summary>The Java a Minecraft version asks for (close enough for showing it).</summary>
    private static int JavaFor(string gameVersion)
    {
        var parts = gameVersion.Split('.');
        if (parts.Length < 2 || parts[0] != "1" || !int.TryParse(parts[1], out var minor)) return 21;
        return minor < 17 ? 8 : minor < 20 || gameVersion.StartsWith("1.20.") && gameVersion is not ("1.20.5" or "1.20.6") ? 17 : 21;
    }

    public void Stop(InstanceViewModel vm)
    {
        if (_sessions.TryGetValue(vm.Id, out var session))
            session.Kill();
        else if (_pretendRunning.Remove(vm.Id, out var since))
        {
            // The tour's "game" ends as a real one does: idle again, its time counted.
            vm.State = InstanceState.Idle;
            vm.Model.Config.PlaytimeSeconds += Math.Max(0, (long)(DateTime.Now - since).TotalSeconds);
            _services.Instances.Save(vm.Model);
            vm.AppendLog($"[{DateTime.Now:HH:mm:ss}] [Render thread/INFO]: Stopping!");
            vm.Refresh();
            _services.InstanceStore.NotifyChanged();
        }
    }

    /// <summary>Settings › Sync: files the game changed go back to the instance each syncs from.</summary>
    private async Task CollectSyncAsync(InstanceViewModel vm)
    {
        try
        {
            foreach (var line in await _services.Sync.CollectAsync(vm)) vm.AppendLog("[Modal] " + line);
        }
        catch (Exception ex)
        {
            vm.AppendLog("[Modal] Couldn't sync after the game: " + ex.Message, LogLevel.Warn);
        }
    }

    private void OnExited(InstanceViewModel vm, GameSession session)
    {
        _sessions.Remove(vm.Id);
        if (session.Sandboxed) SandboxedGamesChanged?.Invoke();
        _services.Presence.GameEnded(vm);
        // Queue collection before the instance can look Idle: another Play must not read the old source file first.
        _ = CollectSyncAsync(vm);
        vm.State = InstanceState.Idle;
        _ = _services.Wear.RestoreAsync(vm); // a "Wear if" rule's skin or cape, if it asked to switch back

        var played = (long)(DateTime.Now - session.StartedAt).TotalSeconds;
        vm.Model.Config.PlaytimeSeconds += Math.Max(0, played);
        _services.Instances.Save(vm.Model);
        // Packs updated while it ran: their old files are free to go now.
        var model = vm.Model;
        _ = Task.Run(() => Modal.Core.Mods.ModInstaller.DeleteLeftovers(model));
        vm.Refresh();
        // The game may have made or played worlds and taken screenshots: pages showing them refresh.
        _services.InstanceStore.NotifyChanged();

        var code = session.ExitCode ?? 0;
        CrashDiagnosis? caught;
        lock (_caught) _caught.Remove(session, out caught);
        if (caught is not null)
            vm.AppendLog("[Modal] Fabric stopped the game with a problem Modal recognizes, so its error window was closed before it opened.", LogLevel.Warn);
        else
            vm.AppendLog($"Minecraft exited with code {code}.", code == 0 ? LogLevel.Info : LogLevel.Error);

        // A crash: a failing exit, or a crash report written during this run (some crashes still exit with 0).
        var report = session.WasKilled ? null : NewestFile(Path.Combine(vm.Model.GameDirectory, "crash-reports"), "*.txt", session.StartedAt);
        var crashed = caught is not null || (!session.WasKilled && (code != 0 || report is not null));
        if (crashed) _ = ExplainCrashAsync(vm, session, code, report, caught);
        _services.SharedMods.GameStopped(vm);
        _services.Modules.GameStopped(vm, (DateTime.Now - session.StartedAt).TotalMinutes, crashed);
        UsageLog.Note("game", $"{vm.Name} closed after {(DateTime.Now - session.StartedAt).TotalMinutes:0} min, exit code {code}"
                              + (caught is not null ? " (Fabric error, explained by Modal)" : session.WasKilled ? " (stopped from Modal)" : code != 0 || report is not null ? " (crashed)" : ""));

        RestoreWindowIfDone();
    }

    /// <summary>
    /// Works out why the game crashed (off the UI thread: it reads logs and mods) and, when Modal recognises it, says
    /// so in a popup with a fix. Otherwise it's the plain "closed unexpectedly" note.
    /// </summary>
    private async Task ExplainCrashAsync(InstanceViewModel vm, GameSession session, int code, string? reportPath, CrashDiagnosis? known = null)
    {
        var diagnosis = known;
        string? clues = null;
        if (diagnosis is null)
        {
            // The last log lines are still on their way to the list.
            await Task.Delay(300);
            var logText = string.Join('\n', vm.Log.Select(l => l.Text));
            clues = logText;
            try
            {
                (diagnosis, clues) = await Task.Run(() => Diagnose(vm, session, code, reportPath, logText));
            }
            catch
            {
                // Couldn't read the clues: the plain note below.
            }
        }

        // Not one Modal recognises: still the crash popup (it used to be a toast, easy to miss), saying so, with where
        // the game first said something went wrong and the way to the log.
        diagnosis ??= new CrashDiagnosis("unrecognised", CrashCategory.System, "Minecraft closed unexpectedly",
            $"The game stopped with exit code {code}. Modal doesn't recognize this crash, so it can't repair it by itself. " +
            "The line below is where the game first said something went wrong; the log has the rest.",
            CrashFix.None, FirstError(clues));

        vm.AppendLog($"[Modal] {diagnosis.Title}: {diagnosis.Explanation}", LogLevel.Warn);
        _services.Modules.GameCrashed(vm, diagnosis);
        // Brought back to the front for it, if the game had minimized Modal.
        if (_services.MainWindow is { } window)
        {
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
        }
        await CrashViewModel.ShowAsync(_services, vm, diagnosis);
    }

    /// <summary>
    /// What Modal makes of a crash, from <paramref name="logText"/> (the game's output), its latest.log, the crash report
    /// and a JVM crash log, when there are any. Also gives back all of that text, for the "first error" line.
    /// </summary>
    private (CrashDiagnosis? Diagnosis, string Clues) Diagnose(InstanceViewModel vm, GameSession session, int code, string? reportPath, string logText)
    {
        var settings = _services.Settings.Current;
        var config = vm.Model.Config;
        var game = vm.Model.GameDirectory;
        var report = ReadSafely(game, reportPath, 2_000_000);
        var jvm = ReadSafely(game, NewestFile(vm.Model.GameDirectory, "hs_err_pid*.log", session.StartedAt), 400_000);
        // The game's own log file has what scrolled out of the list (it keeps the newest lines only).
        var latest = Path.Combine(vm.Model.GameDirectory, "logs", "latest.log");
        var file = File.Exists(latest) && File.GetLastWriteTime(latest) >= session.StartedAt ? ReadSafely(game, latest, 6_000_000) : null;
        var text = string.Join("\n\n", new[] { logText, file, report, jvm }.Where(t => !string.IsNullOrEmpty(t)));
        var diagnosis = CrashAnalyzer.Analyze(new CrashInput
        {
            Instance = vm.Model,
            Text = text,
            CrashReport = report,
            JvmCrashLog = jvm,
            ExitCode = code,
            MemoryMb = config.MemoryMb ?? settings.MemoryMb,
            SystemMemoryMb = (int)(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024 * 1024)),
            JvmArguments = config.JvmArguments ?? settings.JvmArguments,
            CustomJavaPath = string.IsNullOrWhiteSpace(config.JavaPath ?? settings.JavaPath) ? null : config.JavaPath ?? settings.JavaPath,
            SandboxError = session.SandboxError,
        });
        return (diagnosis, text);
    }

    /// <summary>The first line that reads like the problem (an exception, an error), or the last lines when none does.</summary>
    private static string? FirstError(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var line = lines.FirstOrDefault(l => l.Contains("Exception", StringComparison.Ordinal) || l.Contains("/ERROR]", StringComparison.Ordinal)
                                             || l.Contains("[ERROR]", StringComparison.Ordinal) || l.StartsWith("Error:", StringComparison.Ordinal));
        if (line is not null) return line.Trim();
        return string.Join("\n", lines.Where(l => l.Trim().Length > 0).TakeLast(3)).Trim();
    }

    private static string? NewestFile(string folder, string pattern, DateTime since)
    {
        try
        {
            if (!Directory.Exists(folder)) return null;
            return new DirectoryInfo(folder).GetFiles(pattern).Where(f => f.LastWriteTime >= since.AddSeconds(-2))
                .OrderByDescending(f => f.LastWriteTime).FirstOrDefault()?.FullName;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// A text file the game wrote (its start and end, if it's long), or null. Only what's needed is read, however big
    /// the file, and never through a link: the game could point one at a file of Modal's.
    /// </summary>
    private static string? ReadSafely(string root, string? path, int maxChars)
    {
        if (path is null || !File.Exists(path)) return null;
        try
        {
            // A plain file in the game folder, not through a link (or a pipe, which would never end).
            using var stream = Core.Util.SafeFiles.OpenRead(root, path);
            if (stream is null) return null;
            if (stream.Length <= maxChars) return ReadText(stream, 0, maxChars);
            var head = ReadText(stream, 0, maxChars / 3);
            var tail = ReadText(stream, stream.Length - maxChars * 2 / 3, maxChars * 2 / 3);
            return head + "\n…\n" + tail;
        }
        catch
        {
            return null;
        }

        static string ReadText(Stream stream, long from, int count)
        {
            stream.Position = Math.Max(0, from);
            var bytes = new byte[count];
            var read = stream.ReadAtLeast(bytes, count, throwOnEndOfStream: false);
            return System.Text.Encoding.UTF8.GetString(bytes, 0, read);
        }
    }

    private void RestoreWindowIfDone()
    {
        if (_minimizedForGame && _sessions.Count == 0 && _services.MainWindow is { } window)
        {
            window.WindowState = WindowState.Normal;
            window.Activate();
            _minimizedForGame = false;
        }
    }
}
