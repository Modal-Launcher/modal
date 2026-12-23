using System.Runtime.InteropServices;
using System.Text.Json;
using Modal.Core.Minecraft;

namespace Modal.Core.Mac;

/// <summary>
/// What starting a game takes on a Mac. Minecraft 1.19 and newer come with libraries for Apple silicon. 1.18.2 and older
/// only have Intel ones, so on Apple silicon they run whole on an Intel Java through Rosetta, with exactly the files
/// Mojang gives them (as in Mojang's own launcher): a process can't mix the two.
/// </summary>
public static class MacLaunch
{
    private const string FirstThread = "-XstartOnFirstThread";

    /// <summary>Whether a version draws with an LWJGL that Mojang only has for Intel Macs.</summary>
    public static bool NeedsIntel(VersionInfo version)
    {
        var names = version.Libraries.Where(l => RuleEvaluator.IsAllowed(l.Rules)).Select(l => l.Name).ToList();
        if (names.Any(n => n.StartsWith("org.lwjgl.lwjgl:", StringComparison.Ordinal))) return true;
        return names.Any(n => n.StartsWith("org.lwjgl:lwjgl:", StringComparison.Ordinal))
               && !names.Any(n => n.StartsWith("org.lwjgl:lwjgl:", StringComparison.Ordinal) && n.EndsWith(":natives-macos-arm64", StringComparison.Ordinal));
    }

    /// <summary>Why the player's own Java can't run a version on this Mac, or null.</summary>
    public static string? ProblemOfJava(MacHost mac, string java, VersionInfo version)
    {
        var made = MacBinary.Read(java);
        if (made.Count == 0) return null; // a script, say: it's the player's choice
        if (mac.IsAppleSilicon && !made.Contains(Architecture.Arm64) && !mac.RunsIntel) return MacHost.RosettaMissing;
        if (!mac.IsAppleSilicon && !made.Contains(Architecture.X64))
            return "The Java picked for this game is made for Apple silicon, and this Mac has an Intel processor. Pick another one, or let Modal choose Java.";
        if (mac.IsAppleSilicon && made.Contains(Architecture.Arm64) && NeedsIntel(version))
            return "The Java picked for this game is made for Apple silicon, but Minecraft 1.18.2 and older need one for Intel Macs. Pick another one, or let Modal choose Java.";
        return null;
    }

    /// <summary>
    /// Completes a game's Java settings. LWJGL 3's window only opens on the first thread, which Java has to be asked for,
    /// once; LWJGL 2 hangs with it. The Dock gets the game's name and icon.
    /// </summary>
    public static void Complete(List<string> jvm, VersionInfo version, string name, string? icon)
    {
        jvm.RemoveAll(a => a == FirstThread);
        var at = jvm.FindIndex(a => a is "-cp" or "-classpath" or "--class-path");
        if (at < 0) at = jvm.Count;
        if (!jvm.Any(a => a.StartsWith("-Xdock:icon=", StringComparison.Ordinal)) && icon is not null) jvm.Insert(at, "-Xdock:icon=" + icon);
        if (!jvm.Any(a => a.StartsWith("-Xdock:name=", StringComparison.Ordinal))) jvm.Insert(at, "-Xdock:name=" + name);
        if (version.Libraries.Any(l => l.Name.StartsWith("org.lwjgl:lwjgl:", StringComparison.Ordinal) && RuleEvaluator.IsAllowed(l.Rules)))
            jvm.Insert(at, FirstThread);
    }

    /// <summary>Minecraft's icon among a version's downloaded assets, or null.</summary>
    public static string? IconOf(ModalPaths paths, VersionInfo version)
    {
        if (version.AssetIndex?.Id is not { } id) return null;
        try
        {
            using var index = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.AssetIndexes, id + ".json")));
            if (!index.RootElement.TryGetProperty("objects", out var objects)) return null;
            foreach (var name in new[] { "icons/minecraft.icns", "minecraft/icons/minecraft.icns" })
            {
                if (!objects.TryGetProperty(name, out var icon) || icon.GetProperty("hash").GetString() is not { Length: 40 } hash) continue;
                var file = Path.Combine(paths.AssetObjects, hash[..2], hash);
                if (File.Exists(file)) return file;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException)
        {
            // the Dock shows Java's own
        }
        return null;
    }
}
