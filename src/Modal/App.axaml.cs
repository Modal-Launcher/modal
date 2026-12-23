using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Modal.Services;
using Modal.ViewModels;
using Modal.Views;

namespace Modal;

public enum AppStartMode
{
    Normal,
    Uninstall,
}

public partial class App : Application
{
    public static AppStartMode StartMode { get; set; } = AppStartMode.Normal;

    /// <summary>The modal:// link Modal was started with (shown once its window is open), if any.</summary>
    public static string? StartLink { get; set; }

    public override void Initialize()
    {
        StartupTrace.Mark("app");
        AvaloniaXamlLoader.Load(this);
        StartupTrace.Mark("styles");
        if (OperatingSystem.IsMacOS()) MacApp.SetAppMenu(this);
        Modal.UI.Controls.SmoothScroll.Install();
        Modal.UI.Controls.AutoScroll.Install();
        Modal.UI.Controls.ToolTipTiming.Install();
        Modal.UI.Controls.DropdownButtons.Install();
        Modal.UI.Controls.MenuMotion.Install();
        Modal.Controls.TextCursors.Register();
        Modal.UI.Controls.ToolTips.Install();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            if (StartMode == AppStartMode.Uninstall)
            {
                desktop.MainWindow = new UninstallWindow();
            }
            else
            {
                var services = AppServices.Initialize();
                StartupTrace.Mark("services");
                SeasonalEvent.Start();
                ThemeService.ApplySaved(services.Settings.Current, services.Themes);

                // An unexpected error in an event handler shouldn't take the whole launcher down:
                // log it, tell the player, keep running.
                Dispatcher.UIThread.UnhandledException += (_, e) =>
                {
                    e.Handled = true;
                    UsageLog.Note("error", $"{e.Exception.GetType().Name}: {e.Exception.Message}");
                    try
                    {
                        File.AppendAllText(Path.Combine(services.Paths.Logs, "modal.log"),
                            $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {e.Exception}{Environment.NewLine}");
                    }
                    catch
                    {
                        // logging must never throw
                    }
                    services.Toasts.Error("Something went wrong", e.Exception.Message);
                };

                var window = new MainWindow();
                StartupTrace.Mark("window");
                // Needs a window to see the screen; sizes the window before it opens.
                UiScale.Initialize(services.Settings, window.Screens.Primary);
                services.MainWindow = window;
                var mainViewModel = new MainWindowViewModel(services);
                window.DataContext = mainViewModel;
                StartupTrace.Mark("view model");
                UsageLog.Start(services.Paths.Logs, services.Settings.Current.UsageLog, () => mainViewModel.UsageWhere);
                UsageLog.Watch(window);
                Modal.UI.Controls.ContextMenus.Install(window);
                UsageLog.Note("app", "Modal started");
                if (StartupTrace.IsOn)
                    window.Opened += (_, _) =>
                    {
                        StartupTrace.Mark("shown");
                        window.RequestAnimationFrame(_ => window.RequestAnimationFrame(_ => StartupTrace.FirstFrame()));
                    };
                desktop.MainWindow = window;

                // modal:// links (a website's "Install with Modal"): the one Modal was started with, once the window is
                // up, and any handed over by later starts while it runs (LinkHandoff), each brought to the front.
                void ShowLink(string link)
                {
                    if (window.WindowState == Avalonia.Controls.WindowState.Minimized) window.WindowState = Avalonia.Controls.WindowState.Normal;
                    window.Activate();
                    mainViewModel.OpenLink(link);
                }
                if (OperatingSystem.IsMacOS()) MacApp.Attach(this, services, window, mainViewModel, ShowLink);
                LinkHandoff.Received += link => Dispatcher.UIThread.Post(() => ShowLink(link));
                LinkHandoff.Listen();
                if (StartLink is { } startLink) window.Opened += (_, _) => Dispatcher.UIThread.Post(() => ShowLink(startLink), DispatcherPriority.Background);
                // Discord's status, if it's turned on (when Modal closes, Discord clears it by itself).
                window.Opened += (_, _) => Dispatcher.UIThread.Post(services.Presence.Refresh, DispatcherPriority.Background);
                // Once, after the update that fixed minecraft2shell: what happened (a beat after the window has drawn).
                window.Opened += (_, _) => DispatcherTimer.RunOnce(() => _ = ViewModels.Dialogs.SecurityNoticeViewModel.ShowOnceAsync(services),
                    TimeSpan.FromSeconds(1.5));
                // The links open this copy of Modal (installed before links existed, or moved): an installed copy keeps
                // them pointed at itself. A development build leaves them alone.
                if (OperatingSystem.IsWindows() && Environment.ProcessPath is { } exe && Modal.Core.Install.InstallInfo.IsInstalledCopy(AppContext.BaseDirectory))
                    _ = Task.Run(() =>
                    {
                        try { Modal.Core.Install.InstallInfo.RegisterProtocol(exe); }
                        catch { /* links just won't open Modal */ }
                        Updater.KeepOwnUninstallEntry();
                    });

                // Updates (Velopack, from Modal's GitHub releases): looked for at start and every 2 hours, and offered
                // in the sidebar. Only a click on Update downloads one.
                Updater.Start(services);
                // A release marked critical locks Modal until it's in (looked for at every start, and every 2 hours).
                CriticalUpdate.Start(services);

                // Mojang's version and Java lists, fetched while the player is still looking around: the first Play
                // after opening Modal doesn't wait on them.
                if (!services.IsDemo)
                    window.Opened += (_, _) => DispatcherTimer.RunOnce(() => _ = Task.Run(async () =>
                    {
                        try
                        {
                            await Task.WhenAll(services.Manifest.GetAsync(), services.Java.WarmUpAsync());
                        }
                        catch
                        {
                            // the first start asks again
                        }
                    }), TimeSpan.FromSeconds(2));

                // A link handed over while we're closing must be shown now, not queued on a dispatcher that's about
                // to stop: stop accepting new ones and run what's already queued before the window goes away.
                desktop.ShutdownRequested += (_, _) =>
                {
                    LinkHandoff.Stop();
                    Dispatcher.UIThread.RunJobs();
                };

                desktop.Exit += (_, _) =>
                {
                    UsageLog.Note("app", "Modal closed");
                    UsageLog.Flush();
                    services.Taste.Flush();
                    services.Modules.Closing();
                    LinkHandoff.Stop();
                    // Server shutdown can take 20 seconds: wait on a foreground thread, not on the UI dispatcher,
                    // so links already posted to it can still be shown while we close.
                    var shutdown = new Thread(() =>
                    {
                        try { services.Servers.StopAllAsync().GetAwaiter().GetResult(); }
                        catch { /* closing anyway */ }
                    }) { IsBackground = false, Name = "Modal server shutdown" };
                    shutdown.Start();
                    // Last: Velopack's Update.exe waits for Modal to have exited, then swaps in the new version.
                    Updater.Current?.ApplyOnExit();
                };
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}
