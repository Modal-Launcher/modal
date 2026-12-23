using System.Text;
using Modal.Core.Launch;

namespace Modal.Core.Crashes;

/// <summary>
/// Stops Fabric's own error window from opening when Modal already knows the problem, so it isn't reported twice.
/// </summary>
/// <remarks>
/// When Fabric Loader can't start the game (a missing or clashing mod, most often), it logs "Incompatible mods found!"
/// or "A critical error occurred" with the reason, then opens its error window in a second Java process and waits for it to be closed. That second
/// process takes a second or so to show its window. In that time this reads what Fabric said and asks
/// <c>analyze</c>: when Modal recognises it, the game is stopped together with the window's process (before the
/// window appears) and <c>caught</c> gets the diagnosis to show instead. When Modal doesn't, Fabric's window opens as
/// usual. (Fabric 0.19's <c>fabric.noGui</c> switch would hide every error, the unrecognised ones too.)
/// </remarks>
public sealed class FabricErrorWatch
{
    /// <summary>How long Fabric's output has to pause before what it said is read (its stack trace comes in bursts).</summary>
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(40);

    /// <summary>The longest wait for that pause: the window is on its way.</summary>
    private static readonly TimeSpan Longest = TimeSpan.FromMilliseconds(300);

    private readonly GameSession _session;
    private readonly Func<string, CrashDiagnosis?> _analyze;
    private readonly Action<CrashDiagnosis> _caught;
    private readonly StringBuilder _text = new();
    private readonly object _gate = new();
    private DateTime _last;
    private bool _triggered;

    private FabricErrorWatch(GameSession session, Func<string, CrashDiagnosis?> analyze, Action<CrashDiagnosis> caught)
    {
        _session = session;
        _analyze = analyze;
        _caught = caught;
    }

    /// <summary>
    /// Watches <paramref name="session"/>'s log. <paramref name="analyze"/> gets the game's output so far once Fabric
    /// has stopped it; <paramref name="caught"/> is called (before the game is stopped) when that recognised it.
    /// </summary>
    public static FabricErrorWatch Attach(GameSession session, Func<string, CrashDiagnosis?> analyze, Action<CrashDiagnosis> caught)
    {
        var watch = new FabricErrorWatch(session, analyze, caught);
        session.LogReceived += watch.OnLine;
        return watch;
    }

    /// <summary>A line Fabric logs just before it opens its error window.</summary>
    public static bool IsTrigger(string text)
        => text.Contains("Incompatible mods found!", StringComparison.Ordinal) // mods that can't load together, or one missing
           || text.Contains("A critical error occurred", StringComparison.Ordinal) // anything else that stops Fabric
           || text.Contains("net.fabricmc.loader.impl.FormattedException", StringComparison.Ordinal)
           || text.Contains("Incompatible mod set", StringComparison.Ordinal); // Fabric Loader before 0.12

    private void OnLine(GameLogLine line)
    {
        bool start;
        lock (_gate)
        {
            _text.AppendLine(line.Text);
            _last = DateTime.UtcNow;
            start = !_triggered && IsTrigger(line.Text);
            if (start) _triggered = true;
        }
        if (start) _ = Task.Run(ReadAndDecideAsync);
    }

    private async Task ReadAndDecideAsync()
    {
        var since = DateTime.UtcNow;
        while (true)
        {
            await Task.Delay(20).ConfigureAwait(false);
            DateTime last;
            lock (_gate) last = _last;
            var now = DateTime.UtcNow;
            if (now - last >= Quiet || now - since >= Longest) break;
        }
        if (_session.HasExited) return;

        string text;
        lock (_gate) text = _text.ToString();
        CrashDiagnosis? diagnosis;
        try
        {
            diagnosis = _analyze(text);
        }
        catch
        {
            return; // Fabric's window says what it is
        }
        if (diagnosis is null || _session.HasExited) return;
        _caught(diagnosis);
        _session.Kill();
    }
}
