namespace Modal.Core.Linux;

/// <summary>MangoHud's overlay (frames per second, temperatures) in a game's window.</summary>
public static class MangoHud
{
    /// <summary>
    /// What has to be loaded into the game for it to show with OpenGL, as MangoHud's own "mangohud" command does; empty
    /// when it isn't installed. With Vulkan its layer is enough, which the MANGOHUD variable turns on.
    /// </summary>
    public static IReadOnlyList<string> Libraries(LinuxHost host)
    {
        var folders = host.LibraryFolders().Select(f => f + "/mangohud")
            // the Flatpak extension's
            .Concat(new[] { "x86_64-linux-gnu", "aarch64-linux-gnu" }.Select(a => $"/usr/lib/extensions/vulkan/MangoHud/lib/{a}"))
            .Concat(host.LibraryFolders());
        foreach (var folder in folders)
        {
            // Newer versions have one library that brings in what's needed; before it, two were preloaded. The second
            // is for programs that look OpenGL up by themselves, as Minecraft does.
            if (host.FitsProcessor(folder + "/libMangoHud_shim.so")) return new[] { folder + "/libMangoHud_shim.so" };
            if (host.FitsProcessor(folder + "/libMangoHud_opengl.so"))
                return new[] { "/libMangoHud_dlsym.so", "/libMangoHud_opengl.so" }.Select(n => folder + n).Where(host.FitsProcessor).ToList();
        }
        return Array.Empty<string>();
    }

    public static bool IsInstalled(LinuxHost host) => Libraries(host).Count > 0;

    /// <summary>The player's own MangoHud settings, which a sandboxed game has to be shown; null when they have none.</summary>
    public static string? ConfigFile(LinuxHost host)
    {
        if (host.Variable("MANGOHUD_CONFIGFILE") is { } own && host.FileExists(own)) return own;
        var folder = host.Variable("XDG_CONFIG_HOME") ?? (host.Variable("HOME") is { } home ? home + "/.config" : null);
        return folder is not null && host.FileExists(folder + "/MangoHud/MangoHud.conf") ? folder + "/MangoHud/MangoHud.conf" : null;
    }
}
