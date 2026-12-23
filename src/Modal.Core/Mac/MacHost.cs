using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace Modal.Core.Mac;

/// <summary>
/// The Mac Modal runs on: its processor, and whether it can run Intel programs. A made-up one can be given instead
/// (tests/Modal.Smoke, `mac x`).
/// </summary>
public sealed class MacHost
{
    /// <summary>What an Intel Java's folder ends in on Apple silicon, beside the native one of the same name.</summary>
    public const string IntelSuffix = "-intel";

    public const string InstallRosetta = "softwareupdate --install-rosetta";

    public const string RosettaMissing =
        "This game runs on a Java made for Intel Macs, which needs Rosetta on this Mac. To install it, open Terminal, enter "
        + "“" + InstallRosetta + "” and agree to Apple's license. Then press Play again.";

    private readonly Func<bool> _hasRosetta;

    public MacHost(bool isAppleSilicon, Func<bool> hasRosetta)
    {
        IsAppleSilicon = isAppleSilicon;
        _hasRosetta = hasRosetta;
    }

    /// <summary>This Mac, or null on another system.</summary>
    public static MacHost? Current { get; } = OperatingSystem.IsMacOS() ? new MacHost(ReadAppleSilicon(), FindRosetta) : null;

    /// <summary>An M-series processor (also when Modal itself is the Intel build, running through Rosetta).</summary>
    public bool IsAppleSilicon { get; }

    /// <summary>Whether Intel programs run here. Asked each time: the player may have just installed Rosetta.</summary>
    public bool RunsIntel => !IsAppleSilicon || _hasRosetta();

    /// <summary>Which of Mojang's Javas to take, and the folder it goes in under runtimes.</summary>
    /// <param name="index">Mojang's list of them.</param>
    /// <param name="intel">The game's own libraries are only made for Intel (<see cref="MacLaunch.NeedsIntel"/>).</param>
    public (string Platform, string Folder) JavaFor(JsonNode? index, string component, bool intel)
    {
        if (!IsAppleSilicon) return ("mac-os", component);
        // Mojang has no Java 8, 16 or early 17 for Apple silicon: those lists are there, but empty.
        var native = !intel && index?["mac-os-arm64"]?[component] is JsonArray { Count: > 0 };
        return native ? ("mac-os-arm64", component) : ("mac-os", component + IntelSuffix);
    }

    [DllImport("libc", EntryPoint = "sysctlbyname")]
    private static extern int SysctlByName([MarshalAs(UnmanagedType.LPUTF8Str)] string name, out int value, ref nint size, nint newValue, nint newSize);

    private static bool ReadAppleSilicon()
    {
        if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64) return true;
        try
        {
            // 1 on Apple silicon whichever build asks; Intel Macs don't have it.
            nint size = sizeof(int);
            return SysctlByName("hw.optional.arm64", out var value, ref size, 0, 0) == 0 && value == 1;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    private static bool FindRosetta()
    {
        if (File.Exists("/Library/Apple/usr/libexec/oah/libRosettaRuntime")) return true;
        try
        {
            // Runs one of macOS's own programs as Intel: without Rosetta it fails ("Bad CPU type"), with no window.
            var psi = new ProcessStartInfo("/usr/bin/arch") { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (var argument in new[] { "-x86_64", "/usr/bin/true" }) psi.ArgumentList.Add(argument);
            using var process = Process.Start(psi);
            return process is not null && process.WaitForExit(5000) && process.ExitCode == 0;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            return false;
        }
    }
}
