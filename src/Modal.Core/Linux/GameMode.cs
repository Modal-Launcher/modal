using System.Runtime.InteropServices;

namespace Modal.Core.Linux;

/// <summary>
/// Feral's GameMode: while a game it was told about runs, it has the processor and the graphics card run at full speed
/// and keeps the screen awake, as the computer's own GameMode settings say. It lets go by itself when the game ends.
/// </summary>
public static class GameMode
{
    private const string Library = "libgamemode.so.0";

    [DllImport(Library, EntryPoint = "real_gamemode_request_start_for")]
    private static extern int RequestStartFor(int pid);

    [DllImport(Library, EntryPoint = "real_gamemode_error_string")]
    private static extern IntPtr ErrorString();

    /// <summary>It's installed here. (In a Flatpak its library is always there; the computer's GameMode may still not be.)</summary>
    public static bool IsInstalled(LinuxHost host) =>
        host.FindLibrary(Library) is not null
        && (host.IsFlatpak || host.FileExists("/usr/share/dbus-1/services/com.feralinteractive.GameMode.service") || host.FindCommand("gamemoded") is not null);

    /// <summary>
    /// Tells GameMode about a game that was just started. <paramref name="process"/> may be what it was started through
    /// (the sandbox, a wrapper): the Java below it is looked for, for a few seconds. Returns what to put in the log.
    /// </summary>
    public static async Task<string> StartForAsync(int process, CancellationToken ct = default)
    {
        try
        {
            var game = process;
            for (var tries = 0; tries < 40; tries++)
            {
                if (JavaIn(process) is { } java) { game = java; break; }
                if (!Directory.Exists($"/proc/{process}")) return "GameMode: the game closed before it could start";
                await Task.Delay(250, ct).ConfigureAwait(false);
            }
            // (a D-Bus call, answered by a service that may only be starting now)
            return await Task.Run(() => RequestStartFor(game) == 0
                ? "GameMode: on"
                : "GameMode: couldn't be turned on (" + (Marshal.PtrToStringUTF8(ErrorString()) is { Length: > 0 } why ? why : "it didn't say why") + ")", ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return "GameMode: isn't installed on this computer";
        }
    }

    /// <summary>The Java running as this process or somewhere below it.</summary>
    internal static int? JavaIn(int process)
    {
        var parents = new Dictionary<int, int>();
        var javas = new List<int>();
        foreach (var folder in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(folder), out var pid)) continue;
            try
            {
                // "123 (name) S 45 …": the name may hold spaces and brackets of its own
                var stat = File.ReadAllText(folder + "/stat");
                var end = stat.LastIndexOf(')');
                parents[pid] = int.Parse(stat[(end + 2)..].Split(' ')[1]);
                if (stat[(stat.IndexOf('(') + 1)..end] is "java") javas.Add(pid);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or ArgumentOutOfRangeException)
            {
                // gone in the meantime
            }
        }
        foreach (var java in javas)
            for (var at = java; at > 1; at = parents.GetValueOrDefault(at))
                if (at == process) return java;
        return null;
    }
}
