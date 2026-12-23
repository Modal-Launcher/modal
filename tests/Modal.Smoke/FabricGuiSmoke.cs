using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using Modal.Core.Crashes;
using Modal.Core.Instances;
using Modal.Core.Launch;

namespace Modal.Smoke;

/// <summary>
/// `fabricgui <mc> fabric [loader] [on|off]`: starts a prepared Fabric instance with a mod that needs Fabric API (which
/// isn't there), so Fabric Loader stops the game and opens its error window. With "on" (the default), FabricErrorWatch
/// runs as Modal runs it: the window must never appear, and Modal's diagnosis must be the missing mod. With "off", the
/// window must appear (it's closed right after), which shows the check can see it.
/// </summary>
public static partial class FabricGuiSmoke
{
    public static void AddModNeedingFabricApi(Instance instance)
    {
        var mods = Path.Combine(instance.GameDirectory, "mods");
        Directory.CreateDirectory(mods);
        using var zip = ZipFile.Open(Path.Combine(mods, "needs-api-1.0.0.jar"), ZipArchiveMode.Create);
        var entry = zip.CreateEntry("fabric.mod.json");
        using var w = new StreamWriter(entry.Open());
        w.Write("""{"schemaVersion":1,"id":"needsapi","version":"1.0.0","name":"Needs API","depends":{"fabric-api":"*"}}""");
    }

    public static async Task<int> RunAsync(GameLauncher launcher, PreparedGame prepared, Instance instance, LaunchDefaults defaults, bool on)
    {
        var account = new LaunchAccount("ModalSmoke", Guid.NewGuid().ToString("N"), "0", "0", "legacy");
        var sw = Stopwatch.StartNew();
        var session = launcher.Start(prepared, account, defaults);
        var log = new StringBuilder();
        TimeSpan? errorAt = null;
        session.LogReceived += line => { lock (log) log.AppendLine(line.Text); if (errorAt is null && FabricErrorWatch.IsTrigger(line.Text)) errorAt = sw.Elapsed; };
        CrashDiagnosis? caught = null;
        TimeSpan? caughtAt = null;
        if (on)
            FabricErrorWatch.Attach(session,
                text => CrashAnalyzer.Analyze(new CrashInput { Instance = instance, Text = text, ExitCode = 1 }),
                d => { caught = d; caughtAt = sw.Elapsed; });

        TimeSpan? windowAt = null;
        var exited = new TaskCompletionSource();
        session.Exited += _ => exited.TrySetResult();
        while (!exited.Task.IsCompleted && sw.Elapsed < TimeSpan.FromMinutes(4))
        {
            if (windowAt is null && FabricWindowShown()) windowAt = sw.Elapsed;
            if (!on && windowAt is not null) { await Task.Delay(1500); session.Kill(); }
            await Task.Delay(25);
        }
        // A window opening after the game has gone would be a leftover process: look a little longer
        for (var i = 0; i < 40 && windowAt is null; i++) { if (FabricWindowShown()) windowAt = sw.Elapsed; await Task.Delay(25); }
        if (!exited.Task.IsCompleted) session.Kill();

        var triggered = log.ToString().Split('\n').Any(FabricErrorWatch.IsTrigger);
        Console.WriteLine($"  Fabric logged its critical error: {triggered}{(errorAt is { } e ? $" at {e.TotalSeconds:0.00} s" : "")}");
        Console.WriteLine($"  Fabric's window seen: {(windowAt is { } at ? $"yes, at {at.TotalSeconds:0.00} s" : "no")}");
        if (on) Console.WriteLine($"  Modal caught it: {(caught is null ? "no" : $"{caught.Id} \"{caught.Title}\" at {caughtAt!.Value.TotalSeconds:0.00} s")}");
        Console.WriteLine($"  game exited: {session.HasExited} (killed: {session.WasKilled})");
        var leftovers = Process.GetProcessesByName("java").Concat(Process.GetProcessesByName("javaw"))
            .Count(p => { try { return p.StartTime > DateTime.Now - sw.Elapsed; } catch { return false; } });
        Console.WriteLine($"  Java processes left from this run: {leftovers}");

        var ok = on
            ? triggered && windowAt is null && caught is not null && session.HasExited && leftovers == 0
            : triggered && windowAt is not null;
        Console.WriteLine(ok ? "fabricgui: passed" : "fabricgui: FAILED");
        return ok ? 0 : 1;
    }

    /// <summary>A visible top-level window titled "Fabric Loader …" (Fabric's error window).</summary>
    private static bool FabricWindowShown()
    {
        var found = false;
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            var sb = new StringBuilder(256);
            GetWindowText(hwnd, sb, sb.Capacity);
            if (sb.ToString().StartsWith("Fabric Loader", StringComparison.Ordinal)) { found = true; return false; }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
}
