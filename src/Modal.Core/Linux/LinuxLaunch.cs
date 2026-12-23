using System.Text.RegularExpressions;
using Modal.Core.Launch;

namespace Modal.Core.Linux;

/// <summary>What a game needs to know about itself for <see cref="LinuxLaunch.Plan"/>.</summary>
/// <param name="Libraries">The names of its libraries ("org.lwjgl:lwjgl-glfw:3.3.3").</param>
/// <param name="JvmArguments">The player's own Java arguments, which win over anything Modal would set.</param>
/// <param name="DataFolder">Modal's folder, for temporary files where /tmp can't be used.</param>
public sealed record LinuxGame(IReadOnlyCollection<string> Libraries, bool Sandboxed, string? JvmArguments, string DataFolder)
{
    /// <summary>The version of one of LWJGL's libraries ("3.4.1"), or null when the game doesn't have it.</summary>
    public Version? LwjglVersion(string artifact)
    {
        var start = "org.lwjgl:" + artifact + ":";
        var text = Libraries.FirstOrDefault(l => l.StartsWith(start, StringComparison.Ordinal))?[start.Length..].Split(':', '-')[0];
        return Version.TryParse(text, out var version) ? version : null;
    }

    /// <summary>1.12.2 and older: LWJGL 2, which knows neither Wayland nor any of the settings below.</summary>
    public bool IsLwjgl2 => Libraries.Any(l => l.StartsWith("org.lwjgl.lwjgl:", StringComparison.Ordinal));
}

/// <summary>How a game is started on Linux: worked out from the player's choices, the computer and the game.</summary>
public sealed class LinuxLaunch
{
    /// <summary>Variables to set for the game; null takes one away.</summary>
    public Dictionary<string, string?> Environment { get; } = new(StringComparer.Ordinal);

    /// <summary>Added to the game's Java arguments.</summary>
    public List<string> JvmArguments { get; } = new();

    /// <summary>What the game is started through, first the program; empty for nothing.</summary>
    public List<string> Wrapper { get; } = new();

    /// <summary>Files outside the usual places a sandboxed game has to be able to read.</summary>
    public List<string> ReadOnly { get; } = new();

    /// <summary>What was done, and what couldn't be, for the instance's log.</summary>
    public List<string> Notes { get; } = new();

    /// <summary>GameMode is to be told once the game runs.</summary>
    public bool GameMode { get; private set; }

    public static LinuxLaunch Plan(LinuxHost host, LinuxOptions options, LinuxGame game)
    {
        var plan = new LinuxLaunch();
        plan.PickGraphicsCard(host, options);
        plan.PickLibraries(host, options, game);
        plan.PickDisplay(host, options, game);
        plan.AddOverlays(host, options, game);
        plan.WorkAround(host, game);
        plan.AddOwn(host, options);
        return plan;
    }

    private void PickGraphicsCard(LinuxHost host, LinuxOptions options)
    {
        var cards = GraphicsCards.List(host);
        GraphicsCard? card = null;
        if (options.GraphicsCard is null)
        {
            card = GraphicsCards.Automatic(host, cards);
        }
        else if (options.GraphicsCard != LinuxOptions.System)
        {
            card = cards.FirstOrDefault(c => c.Slot == options.GraphicsCard);
            if (card is null) Notes.Add("Graphics card: the one picked in Settings isn't in this computer anymore, so the system chose");
        }
        if (card is not null)
        {
            foreach (var (name, value) in GraphicsCards.EnvironmentFor(card)) Environment[name] = value;
            Notes.Add($"Graphics card: {card.Name}");
        }

        if (!options.Zink) return;
        // Mesa's OpenGL whichever card it is: NVIDIA's own would never get to Zink.
        Environment["__GLX_VENDOR_LIBRARY_NAME"] = "mesa";
        Environment["MESA_LOADER_DRIVER_OVERRIDE"] = "zink";
        Environment["GALLIUM_DRIVER"] = "zink";
        // Zink shows its picture through Vulkan's window support, which NVIDIA's driver lacks the direct way for.
        Environment["LIBGL_KOPPER_DRI2"] = "1";
        if (card is { IsNvidiaDriver: false }) Environment["MESA_VK_DEVICE_SELECT"] = $"{card.Vendor}:{card.Device}";
        Notes.Add("Zink: OpenGL goes through Vulkan");
    }

    private void PickLibraries(LinuxHost host, LinuxOptions options, LinuxGame game)
    {
        foreach (var library in SystemLibrary.All)
        {
            if (library.Choice(options) is not { Length: > 0 } choice) continue;
            if (!game.Libraries.Any(l => l.StartsWith("org.lwjgl:" + library.Artifact + ":", StringComparison.Ordinal))) continue; // not one it uses
            var path = choice == LinuxOptions.System ? library.Find(host) : choice;
            if (path is null || !host.FitsProcessor(path))
            {
                Notes.Add(choice == LinuxOptions.System
                    ? $"{library.Name}: this computer has none installed, so Minecraft uses its own"
                    : $"{library.Name}: {choice} isn't a library for this computer, so Minecraft uses its own");
                continue;
            }
            if (library.IsTooOld(host, path))
            {
                Notes.Add($"{library.Name}: {path} is older than Minecraft needs, so Minecraft uses its own");
                continue;
            }
            if (!Set(game, library.Property, path)) continue;
            if (!path.StartsWith("/usr/", StringComparison.Ordinal)) ReadOnly.Add(path);
            Notes.Add($"{library.Name}: {path}");
        }
    }

    /// <summary>
    /// 26.3 and newer open their window with SDL, which takes the choice from a variable. 26.2 uses a GLFW that knows
    /// both and asks it for X11, unless a debug switch of its own is on. 1.19 to 26.1 leave it to GLFW, which goes for
    /// the desktop it finds. GLFW up to 1.18.2 knows only X11, and LWJGL 2 before 1.13 too.
    /// </summary>
    private void PickDisplay(LinuxHost host, LinuxOptions options, LinuxGame game)
    {
        if (options.Display == LinuxDisplay.Automatic) return;
        if (options.Display == LinuxDisplay.X11)
        {
            if (!host.HasX11)
            {
                Notes.Add("Display: there's no X11 here (XWayland isn't running), so the game uses Wayland");
                return;
            }
            Environment["SDL_VIDEO_DRIVER"] = "x11";
            Environment["XDG_SESSION_TYPE"] = "x11";
            // Not only taken away: GLFW would then try the usual name, and find the desktop there.
            Environment["WAYLAND_DISPLAY"] = host.HasWayland ? "modal-x11" : null;
            Notes.Add("Display: X11");
            return;
        }

        if (!host.HasWayland)
        {
            Notes.Add(host.IsFlatpak
                ? "Display: Modal's Flatpak has no access to Wayland, so the game uses X11 (Settings › Linux says how to allow it)"
                : "Display: this isn't a Wayland desktop, so the game uses X11");
            return;
        }
        var glfw = game.LwjglVersion("lwjgl-glfw");
        var ownGlfw = JvmArguments.Any(a => a.StartsWith("-D" + SystemLibrary.Glfw.Property + "=", StringComparison.Ordinal));
        if (game.IsLwjgl2 || (glfw is not null && glfw < new Version(3, 3, 1) && !ownGlfw))
        {
            Notes.Add("Display: this version of Minecraft can only use X11");
            return;
        }
        Environment["DISPLAY"] = null;
        Environment["XDG_SESSION_TYPE"] = "wayland";
        Environment["SDL_VIDEO_DRIVER"] = "wayland";
        if (glfw >= new Version(3, 4))
        {
            Set(game, "MC_DEBUG_ENABLED", "true");
            Set(game, "MC_DEBUG_PREFER_WAYLAND", "true");
        }
        Notes.Add("Display: Wayland");
    }

    private void AddOverlays(LinuxHost host, LinuxOptions options, LinuxGame game)
    {
        if (options.MangoHud)
        {
            var libraries = MangoHud.Libraries(host);
            if (libraries.Count == 0)
            {
                Notes.Add("MangoHud: isn't installed on this computer");
            }
            else
            {
                var preload = (host.Variable("LD_PRELOAD") ?? "").Split(new[] { ':', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                // (what the player has loaded, Steam's overlay for one, is out of a sandboxed game's reach)
                Environment["LD_PRELOAD"] = string.Join(':', (game.Sandboxed ? Array.Empty<string>() : preload).Concat(libraries).Distinct());
                Environment["MANGOHUD"] = "1";
                if (game.Sandboxed)
                {
                    ReadOnly.AddRange(libraries.Where(l => !l.StartsWith("/usr/", StringComparison.Ordinal)));
                    if (MangoHud.ConfigFile(host) is { } config)
                    {
                        ReadOnly.Add(config);
                        Environment["MANGOHUD_CONFIGFILE"] = config;
                    }
                }
                Notes.Add("MangoHud: on");
            }
        }
        if (!options.GameMode) return;
        GameMode = Linux.GameMode.IsInstalled(host);
        if (!GameMode) Notes.Add("GameMode: isn't installed on this computer");
    }

    private void WorkAround(LinuxHost host, LinuxGame game)
    {
        // LWJGL 2 asks "xrandr" for the screen's sizes and falls over without it; told not to, it asks X itself.
        if (game.IsLwjgl2 && host.FindCommand("xrandr") is null)
        {
            Set(game, "LWJGL_DISABLE_XRANDR", "true");
            Notes.Add("xrandr isn't installed, so the game finds your screen's sizes another way");
        }

        // Mods unpack libraries of theirs into Java's temporary folder and load them from there, which a /tmp that runs
        // nothing refuses. (A sandboxed game has a /tmp of its own.)
        if (!game.Sandboxed && host.IsNoExec("/tmp") && !host.IsNoExec(game.DataFolder)
            && Set(game, "java.io.tmpdir", game.DataFolder + "/cache/tmp"))
            Notes.Add("/tmp can't run programs on this computer, so the game's temporary files go to Modal's folder");
    }

    /// <summary>The player's own variables and command, last: they win over all of the above.</summary>
    private void AddOwn(LinuxHost host, LinuxOptions options)
    {
        var (variables, wrong) = ReadEnvironment(options.Environment);
        foreach (var (name, value) in variables) Environment[name] = value;
        if (variables.Count > 0) Notes.Add("Variables: " + string.Join(", ", variables.Select(v => v.Name).Distinct()));
        foreach (var line in wrong) Notes.Add($"Variables: \"{line}\" isn't NAME=value, so it was left out");

        Wrapper.AddRange(GameLauncher.SplitArguments(options.Wrapper));
        if (Wrapper.Count == 0) return;
        if (host.FindCommand(Wrapper[0]) is not { } program)
            throw new InvalidOperationException(
                $"The game is set to start through \"{Wrapper[0]}\", which isn't installed on this computer. Install it, or change the command in the Linux settings.");
        Wrapper[0] = program;
        Notes.Add("Started through " + options.Wrapper!.Trim());
    }

    /// <summary>A Java system property, unless the player's own arguments have it already.</summary>
    private bool Set(LinuxGame game, string property, string value)
    {
        var start = "-D" + property + "=";
        if (GameLauncher.SplitArguments(game.JvmArguments).Any(a => a.StartsWith(start, StringComparison.Ordinal))) return false;
        JvmArguments.Add(start + value);
        return true;
    }

    /// <summary>
    /// Lines of NAME=value; empty lines and ones starting with # are skipped. Quotes around a value go, and "export "
    /// before the name, so a line from a guide works as it is.
    /// </summary>
    public static (IReadOnlyList<(string Name, string Value)> Variables, IReadOnlyList<string> Wrong) ReadEnvironment(string? text)
    {
        var variables = new List<(string, string)>();
        var wrong = new List<string>();
        foreach (var raw in (text ?? "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            var match = Regex.Match(line, @"^(?:export\s+)?([A-Za-z_][A-Za-z0-9_]*)=(.*)$");
            if (!match.Success) { wrong.Add(line.Length > 60 ? line[..60] + "…" : line); continue; }
            var value = match.Groups[2].Value.Trim();
            if (value.Length > 1 && value[0] is '"' or '\'' && value[^1] == value[0]) value = value[1..^1];
            variables.Add((match.Groups[1].Value, value));
        }
        return (variables, wrong);
    }
}
