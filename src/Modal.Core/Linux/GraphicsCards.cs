namespace Modal.Core.Linux;

/// <param name="Slot">Its PCI address: "0000:01:00.0".</param>
/// <param name="Driver">The kernel's driver for it: "amdgpu", "i915", "xe", "nouveau", "nvidia"…</param>
/// <param name="IsDefault">The computer started up on it, and the desktop uses it unless told otherwise.</param>
/// <param name="IsDedicated">A card of its own with its own memory, not the graphics inside the processor.</param>
public sealed record GraphicsCard(string Slot, string Vendor, string Device, string Driver, string Name, bool IsDefault, bool IsDedicated)
{
    /// <summary>NVIDIA's own driver, which is told apart by other means than Mesa's.</summary>
    public bool IsNvidiaDriver => Driver == "nvidia";
}

/// <summary>
/// The computer's graphics cards, read from the kernel's files, and the environment that has the game use one of them.
/// It's what switcheroo-control hands out over D-Bus, without needing it to be installed.
/// </summary>
public static class GraphicsCards
{
    private const string Nvidia = "10de", Amd = "1002", Intel = "8086";

    public static IReadOnlyList<GraphicsCard> List(LinuxHost host)
    {
        var cards = new List<GraphicsCard>();
        foreach (var name in host.Names("/sys/class/drm"))
        {
            // card0, card1… (card0-HDMI-A-1 is one of its sockets, renderD128 the same card again)
            if (!name.StartsWith("card", StringComparison.Ordinal) || name.Length == 4 || !name[4..].All(char.IsAsciiDigit)) continue;
            var folder = $"/sys/class/drm/{name}/device";
            var about = Lines(host.Read(folder + "/uevent"), '=');
            if (!about.TryGetValue("PCI_SLOT_NAME", out var slot)) continue; // not a PCI card (a virtual screen, an ARM board's)
            var vendor = Id(host.Read(folder + "/vendor"));
            var device = Id(host.Read(folder + "/device"));
            Add(slot, vendor, device, about.GetValueOrDefault("DRIVER") ?? "", host.Read(folder + "/boot_vga") == "1", vendor switch
            {
                Nvidia => true,
                // Intel's own graphics sit on the first bus, an Arc card behind a bridge.
                Intel => !slot.Contains(":00:", StringComparison.Ordinal),
                // Only a card has memory of its own to be busy, or a PCI Express link to measure: the kernel leaves
                // both files out for the graphics in a processor.
                Amd when about.GetValueOrDefault("DRIVER") == "amdgpu" =>
                    host.FileExists(folder + "/mem_busy_percent") || host.FileExists(folder + "/pcie_bw"),
                Amd => !slot.StartsWith("0000:00:", StringComparison.Ordinal),
                _ => false,
            });
        }

        // NVIDIA's driver without its display part: no /sys/class/drm entry, but it can draw all the same.
        foreach (var slot in host.Names("/proc/driver/nvidia/gpus"))
            if (cards.All(c => c.Slot != slot))
            {
                var folder = $"/sys/bus/pci/devices/{slot}";
                Add(slot, Nvidia, Id(host.Read(folder + "/device")), "nvidia", host.Read(folder + "/boot_vga") == "1", true);
            }

        void Add(string slot, string vendor, string device, string driver, bool isDefault, bool dedicated) =>
            cards.Add(new GraphicsCard(slot, vendor, device, driver, NameOf(host, slot, vendor, device), isDefault, dedicated));

        // None marked as the one the computer started on (a laptop with a multiplexer, some virtual machines): the first is.
        if (cards.Count > 0 && !cards.Any(c => c.IsDefault)) cards[0] = cards[0] with { IsDefault = true };
        return cards;
    }

    /// <summary>
    /// The card Modal picks by itself: on a computer that runs its desktop on the processor's graphics and also has a
    /// card, that card. Null anywhere else (one card, or a desktop on the fast one already), or when the player's own
    /// environment has picked one.
    /// </summary>
    public static GraphicsCard? Automatic(LinuxHost host, IReadOnlyList<GraphicsCard> cards)
    {
        if (new[] { "DRI_PRIME", "__NV_PRIME_RENDER_OFFLOAD", "__GLX_VENDOR_LIBRARY_NAME", "MESA_VK_DEVICE_SELECT" }.Any(v => host.Variable(v) is not null))
            return null;
        if (cards.FirstOrDefault(c => c.IsDefault) is not { IsDedicated: false }) return null;
        return cards.FirstOrDefault(c => c.IsDedicated && CanDraw(host, c));
    }

    /// <summary>A card the kernel only keeps for a virtual machine can't draw, nor NVIDIA's without its OpenGL installed.</summary>
    public static bool CanDraw(LinuxHost host, GraphicsCard card)
    {
        if (card.Driver is "" or "vfio-pci" or "pci-stub") return false;
        if (!card.IsNvidiaDriver) return true;
        if (host.FindLibrary("libGLX_nvidia.so.0") is not null) return true;
        // In a Flatpak it's an extension, in a folder named after the driver's version.
        return new[] { "/usr/lib/x86_64-linux-gnu/GL", "/usr/lib/aarch64-linux-gnu/GL" }
            .Any(f => host.Names(f).Any(n => n.StartsWith("nvidia-", StringComparison.Ordinal)));
    }

    /// <summary>The environment that has a game draw on this card, with OpenGL and with Vulkan.</summary>
    public static IEnumerable<(string Name, string Value)> EnvironmentFor(GraphicsCard card)
    {
        if (card.IsNvidiaDriver)
        {
            yield return ("__NV_PRIME_RENDER_OFFLOAD", "1");
            yield return ("__GLX_VENDOR_LIBRARY_NAME", "nvidia");
            yield return ("__VK_LAYER_NV_optimus", "NVIDIA_only");
            yield break;
        }
        // Mesa takes the card's address in this form, for both.
        yield return ("DRI_PRIME", "pci-" + card.Slot.Replace(':', '_').Replace('.', '_'));
        // (the other card may be NVIDIA's and the desktop's default)
        yield return ("__GLX_VENDOR_LIBRARY_NAME", "mesa");
    }

    private static string NameOf(LinuxHost host, string slot, string vendor, string device)
    {
        if (vendor == Nvidia && Lines(host.Read($"/proc/driver/nvidia/gpus/{slot}/information"), ':').TryGetValue("Model", out var model) && model.Length > 0)
            return model;
        var maker = vendor switch { Nvidia => "NVIDIA", Amd => "AMD", Intel => "Intel", _ => null };
        foreach (var file in new[] { "/usr/share/hwdata/pci.ids", "/usr/share/misc/pci.ids", "/run/host/usr/share/hwdata/pci.ids" })
            if (FromList(host.At(file), vendor, device) is { } found)
                return maker is null || found.StartsWith(maker, StringComparison.OrdinalIgnoreCase) ? found : $"{maker} {found}";
        return maker is null ? "Graphics card" : $"{maker} graphics";
    }

    /// <summary>
    /// The model in the PCI ID list: "Navi 33 [Radeon RX 7600/7600 XT]" is better known by what's in the brackets.
    /// </summary>
    private static string? FromList(string file, string vendor, string device)
    {
        try
        {
            if (vendor.Length == 0 || device.Length == 0 || !File.Exists(file)) return null;
            var inVendor = false;
            foreach (var line in File.ReadLines(file))
            {
                if (line.Length == 0 || line[0] == '#') continue;
                if (line[0] != '\t')
                {
                    if (inVendor) return null;
                    inVendor = line.StartsWith(vendor, StringComparison.OrdinalIgnoreCase);
                }
                else if (inVendor && line.Length > 6 && line[1] != '\t' && line.AsSpan(1, 4).Equals(device, StringComparison.OrdinalIgnoreCase))
                {
                    var name = line[5..].Trim();
                    var (open, close) = (name.IndexOf('['), name.LastIndexOf(']'));
                    return open >= 0 && close > open + 1 ? name[(open + 1)..close] : name;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    private static string Id(string? value) => value is null ? "" : value.StartsWith("0x", StringComparison.Ordinal) ? value[2..] : value;

    private static Dictionary<string, string> Lines(string? text, char separator)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in (text ?? "").Split('\n'))
            if (line.IndexOf(separator) is > 0 and var at) result[line[..at].Trim()] = line[(at + 1)..].Trim();
        return result;
    }
}
