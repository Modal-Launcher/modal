using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Modal.ViewModels;
using Modal.Views;

namespace Modal.Services;

/// <summary>
/// Modal as a Mac app: the menu bar, the Dock, and the links and files macOS opens with it (which arrive as events, not
/// as arguments: macOS never starts a second Modal for them).
/// </summary>
public static class MacApp
{
    private static Action? _about, _settings, _updates;

    /// <summary>
    /// The app's own menu; Avalonia adds Services, Hide and Quit under it. It's read once, before Modal's services and
    /// window are there (App.Initialize), so what its rows do comes later (<see cref="Attach"/>).
    /// </summary>
    public static void SetAppMenu(Application app)
    {
        NativeMenu.SetMenu(app, new NativeMenu
        {
            Item("About Modal", () => _about?.Invoke()),
            Item("Check for Updates…", () => _updates?.Invoke()),
            new NativeMenuItemSeparator(),
            Item("Settings…", () => _settings?.Invoke(), new KeyGesture(Key.OemComma, KeyModifiers.Meta)),
        });
    }

    public static void Attach(Application app, AppServices services, MainWindow window, MainWindowViewModel vm, Action<string> open)
    {
        // Not over a question, the tour, or a critical update: the window comes up and shows that.
        void Go(Action what)
        {
            window.ShowFromDock();
            if (services.Dialogs.Current is null && !vm.HasOnboarding) what();
        }
        _about = () => Go(() => vm.OpenSettings("About"));
        _settings = () => Go(vm.OpenSettings);
        _updates = () => Go(() => vm.CheckForUpdatesCommand.Execute(null));
        NativeMenu.SetMenu(window, WindowMenu(window));
        // Sign-in and other windows with a web page in them get copy and paste from an Edit menu, like any Mac window.
        Window.WindowOpenedEvent.AddClassHandler<Window>((other, _) =>
        {
            if (NativeMenu.GetMenu(other) is null) NativeMenu.SetMenu(other, new NativeMenu { EditMenu(other), WindowsMenu(other) });
        });

        if (app.TryGetFeature<IActivatableLifetime>() is { } lifetime)
            lifetime.Activated += (_, e) => Dispatcher.UIThread.Post(() =>
            {
                switch (e)
                {
                    case ProtocolActivatedEventArgs link when ModalLink.IsLink(link.Uri.OriginalString):
                        window.ShowFromDock();
                        open(link.Uri.OriginalString);
                        break;
                    case FileActivatedEventArgs files:
                        window.ShowFromDock();
                        if (files.Files.Select(f => ModalLink.ModuleFile(f.TryGetLocalPath())).FirstOrDefault(f => f is not null) is { } file) open(file);
                        break;
                    case { Kind: ActivationKind.Reopen }:
                        window.ShowFromDock();
                        break;
                }
            }, DispatcherPriority.Background);

        if (RunsFromDownload(AppContext.BaseDirectory))
            window.Opened += (_, _) => Dispatcher.UIThread.Post(() => services.Toasts.Info("Move Modal to Applications",
                "It's running from where it was downloaded, and can't update itself there. Quit Modal, then drag it into your Applications folder."), DispatcherPriority.Background);
    }

    /// <summary>On its disk image, or in the read-only copy macOS runs a download from until it's been moved.</summary>
    public static bool RunsFromDownload(string folder) =>
        folder.StartsWith("/Volumes/Modal", StringComparison.Ordinal) || folder.Contains("/AppTranslocation/", StringComparison.Ordinal);

    // ------------------------------------------------------------ menus

    private static NativeMenuItem Item(string text, Action action, KeyGesture? keys = null)
    {
        var item = new NativeMenuItem(text) { Gesture = keys };
        item.Click += (_, _) => action();
        return item;
    }

    private static NativeMenuItem Menu(string text, params NativeMenuItemBase[] items)
    {
        var menu = new NativeMenu();
        foreach (var item in items) menu.Items.Add(item);
        return new NativeMenuItem(text) { Menu = menu };
    }

    internal static NativeMenu WindowMenu(MainWindow window) => new()
    {
        Menu("File", Item("Close Window", window.Close, new KeyGesture(Key.W, KeyModifiers.Meta))),
        EditMenu(window),
        Menu("View",
            Item("Bigger", () => UiScale.StepBy(1)),
            Item("Smaller", () => UiScale.StepBy(-1)),
            Item("Automatic Size", () => UiScale.Set(null)),
            new NativeMenuItemSeparator(),
            Item("Full Screen", window.ToggleFullScreen, new KeyGesture(Key.F, KeyModifiers.Meta | KeyModifiers.Control))),
        WindowsMenu(window),
        Menu("Help",
            Item("Modal's Website", () => Platform.OpenUrl("https://modallauncher.com")),
            Item("Report a Problem", () => Platform.OpenUrl(Updater.RepositoryUrl + "/issues"))),
    };

    private static NativeMenuItem WindowsMenu(Window window) => Menu("Window",
        Item("Minimize", () => window.WindowState = WindowState.Minimized, new KeyGesture(Key.M, KeyModifiers.Meta)),
        Item("Zoom", () => window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized));

    private static NativeMenuItem EditMenu(Window window)
    {
        NativeMenuItem Edit(string text, string action, Key key, KeyModifiers more = KeyModifiers.None) =>
            Item(text, () => Do(window, action, key, KeyModifiers.Meta | more), new KeyGesture(key, KeyModifiers.Meta | more));
        return Menu("Edit",
            Edit("Undo", "undo:", Key.Z), Edit("Redo", "redo:", Key.Z, KeyModifiers.Shift), new NativeMenuItemSeparator(),
            Edit("Cut", "cut:", Key.X), Edit("Copy", "copy:", Key.C), Edit("Paste", "paste:", Key.V), Edit("Select All", "selectAll:", Key.A));
    }

    /// <summary>
    /// The menu bar takes a shortcut before the window sees it. A web page gets it as macOS's own action; anything of
    /// Modal's gets the key press, as if the menu weren't there.
    /// </summary>
    private static void Do(Window window, string action, Key key, KeyModifiers modifiers)
    {
        if (SendAction(action)) return;
        var target = window.FocusManager?.GetFocusedElement() as Interactive ?? window;
        target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers, Source = target });
    }

    private static bool SendAction(string action)
    {
        if (!OperatingSystem.IsMacOS()) return false;
        var app = Send(objc_getClass("NSApplication"), sel_registerName("sharedApplication"));
        return SendActionTo(app, sel_registerName("sendAction:to:from:"), sel_registerName(action), 0, 0) != 0;
    }

    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    [DllImport(ObjC)] private static extern nint objc_getClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(ObjC)] private static extern nint sel_registerName([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint Send(nint target, nint selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern byte SendActionTo(nint target, nint selector, nint action, nint to, nint from);
}
