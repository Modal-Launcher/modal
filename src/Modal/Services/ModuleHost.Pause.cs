using System.Runtime.InteropServices;
using Avalonia.Threading;
using Modal.Core.Modules;

namespace Modal.Services;

/// <summary>
/// The way out when modules are in the way: all of them paused at once, by the player (Settings › Modules), for one start
/// (Shift held, <c>--no-modules</c>), or by Modal itself when it was cut off twice in a row while starting.
/// </summary>
public sealed partial class ModuleHost
{
    private enum Pause { None, Chosen, ThisStart, CutOff }

    private Pause _pause;
    private ModuleStartGuard? _guard;

    /// <summary>Set as Modal starts: this once, no module runs.</summary>
    public static bool StartsWithout { get; set; }

    public bool IsPaused => _pause != Pause.None;

    public event Action? PauseChanged;

    /// <summary>Under the switch: what pausing does, or why they're paused.</summary>
    public string PauseText => _pause switch
    {
        Pause.CutOff => "Modal closed twice in a row while it was starting, so your modules are off for now. Turn this off to start them again.",
        Pause.ThisStart => "Modal was opened without modules this time.",
        _ when OperatingSystem.IsWindows() => "Stops them all and removes their buttons, pages and labels until you turn this off. Holding Shift while Modal opens does the same, once.",
        _ => "Stops them all and removes their buttons, pages and labels until you turn this off. Opening Modal with --no-modules does the same, once.",
    };

    private void DecidePause()
    {
        _guard = _services.IsDemo ? null : new ModuleStartGuard(Path.Combine(_services.Paths.Root, "modules-starting.txt"));
        _pause = Settings.ModulesPaused ? Pause.Chosen
            : StartsWithout ? Pause.ThisStart
            : _guard?.MayStart == false ? Pause.CutOff
            : Pause.None;
        // Counted before any of them runs, including the folders being worked on
        if (_pause == Pause.None && (Settings.EnabledModules.Count > 0 || Settings.ModuleDeveloperMode && Settings.ModuleFolders.Count > 0)) _guard?.Begin();
    }

    /// <summary>The modules that are on, started; or, paused with some that would have, a note saying so.</summary>
    private void BeginModules()
    {
        if (!Items.Any(m => m.IsSupported && IsOn(m))) return;
        if (_pause is Pause.CutOff or Pause.ThisStart)
        {
            DispatcherTimer.RunOnce(() =>
            {
                if (_pause is Pause.CutOff or Pause.ThisStart)
                    Toasts.Show(ToastKind.Warning, "Your modules are paused", _pause == Pause.CutOff ? "Modal closed twice in a row while it was starting." : "Modal was opened without them this time.",
                        "Start them", () => SetPaused(false));
            }, TimeSpan.FromSeconds(2));
            return;
        }
        if (_pause != Pause.None) return;
        foreach (var vm in Items.Where(IsWanted).Where(m => !m.IsRunning).ToList()) Start(vm);
        // (On the UI thread's own clock: frozen, it never gets there)
        if (_guard is not null) DispatcherTimer.RunOnce(_guard.Settle, ModuleStartGuard.SettlesAfter);
    }

    /// <summary>Modal is closing by itself: this start was a good one.</summary>
    public void Closing()
    {
        if (_pause != Pause.CutOff) _guard?.Settle();
    }

    public void SetPaused(bool paused)
    {
        if (paused == IsPaused) return;
        _pause = paused ? Pause.Chosen : Pause.None;
        Settings.ModulesPaused = paused;
        _services.Settings.Save();
        _guard?.Settle();
        if (paused) foreach (var vm in Items) vm.Stop();
        else foreach (var vm in Items.Where(IsWanted).ToList()) Start(vm);
        foreach (var vm in Items) vm.PauseChanged();
        SurfacesChanged();
        PauseChanged?.Invoke();
    }

    /// <summary>Shift is down as Modal opens (Windows says so for keys pressed before there's a window).</summary>
    public static bool IsShiftHeld() => OperatingSystem.IsWindows() && (GetAsyncKeyState(0x10) & 0x8000) != 0;

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
}
