using Modal.UI;
using Avalonia;
using Avalonia.Skia;
using Modal.Core;
using Modal.Core.Settings;

namespace Modal;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        Services.StartupTrace.Mark("main");
        // Velopack (Modal's updater) starts Modal with --veloapp-* to let it react to an install or update; those runs end
        // here. A downloaded update isn't put in at start: Modal does it when it closes (Services/Updater.cs).
        Velopack.VelopackApp.Build()
            .SetArgs(args)
            .SetAutoApplyOnStartup(false)
            .OnAfterUpdateFastCallback(version => Services.Updater.AfterUpdate(version.ToString()))
            .Run();
        Services.StartupTrace.Mark("velopack");

        // `Modal.exe --uninstall` is registered as the uninstall command by the installer.
        if (args.Contains("--uninstall", StringComparer.OrdinalIgnoreCase))
            App.StartMode = AppStartMode.Uninstall;

        // `Modal.exe --no-modules`, or Shift held while it opens: every module stays off this once
        Services.ModuleHost.StartsWithout = args.Contains("--no-modules", StringComparer.OrdinalIgnoreCase) || Services.ModuleHost.IsShiftHeld();

        // Opened by a modal:// link (a website's "Install with Modal"): the Modal that's already open shows it, and
        // this one isn't needed. With none open, this one starts and shows it once it's up.
        // (Or by a module's file, double-clicked: the same way.)
        if ((args.FirstOrDefault(Services.ModalLink.IsLink) ?? args.Select(Services.ModalLink.ModuleFile).FirstOrDefault(f => f is not null)) is { } link)
        {
            if (Services.LinkHandoff.TrySend(link)) return 0;
            App.StartLink = link;
        }

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Also used by the XAML previewer.
    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithModalFont()
            // Skia keeps a GPU texture cache; enough for a page of icons plus a gallery, less than the default.
            .With(new SkiaOptions { MaxGpuResourceSizeBytes = 48 * 1024 * 1024 })
            .LogToTrace();

        // GPU rendering (ANGLE/Direct3D, falling back to the CPU by itself when unavailable) keeps scrolling
        // smooth; turning "GPU acceleration" off in Settings saves ~80 MB. MODAL_RENDERING=gpu|software overrides.
        if (OperatingSystem.IsWindows() && !UseGpu())
            builder = builder.With(new Win32PlatformOptions { RenderingMode = new[] { Win32RenderingMode.Software } });
        if (OperatingSystem.IsLinux())
        {
            var x11 = new X11PlatformOptions();
            if (!UseGpu()) x11.RenderingMode = new[] { X11RenderingMode.Software };
            // Steam Deck's Game Mode shows one window at a time: menus and tooltips are drawn inside Modal's own.
            if (Modal.Core.Linux.LinuxHost.Current.IsGamescope) x11.OverlayPopups = true;
            builder = builder.With(x11);
        }

        return builder;
    }

    private static bool UseGpu()
    {
        var forced = Environment.GetEnvironmentVariable("MODAL_RENDERING")?.ToLowerInvariant();
        if (forced is "gpu" or "software") return forced == "gpu";
        try
        {
            return !new SettingsStore(ModalPaths.CreateDefault()).Current.SoftwareRendering;
        }
        catch
        {
            return true;
        }
    }
}
