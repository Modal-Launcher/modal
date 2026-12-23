using System.Diagnostics;
using Avalonia.Input.Platform;

namespace Modal.Services;

/// <summary>Opening links and folders and using the clipboard.</summary>
public static class Platform
{
    /// <summary>
    /// Opens a web page in the browser. Links come from projects, descriptions and APIs, and the system opens whatever it
    /// is given (a program, a "file:" or network path, a "search-ms:" query), so only http(s) and mailto links are opened.
    /// </summary>
    public static void OpenUrl(string url)
    {
        if (!IsWebLink(url))
        {
            AppServices.Current?.Toasts.Error("Modal didn't open that link", "It isn't a web address.");
            return;
        }
        Start(url, "Couldn't open your browser");
    }

    /// <summary>A web or e-mail address: what <see cref="OpenUrl"/> opens.</summary>
    public static bool IsWebLink(string? url)
        => Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri)
           && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeMailto)
           && (uri.Scheme == Uri.UriSchemeMailto || uri.Host.Length > 0);

    /// <summary>A page of Windows Settings ("ms-settings:network-status"): Modal's own links, never one from outside.</summary>
    public static void OpenSystemSettings(string page)
    {
        if (!page.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase)) return;
        Start(page, "Couldn't open Settings");
    }

    /// <summary>Opens a folder on this PC in the file manager; never a file, a network path or anything else.</summary>
    public static void OpenFolder(string path)
    {
        if (!IsLocalPath(path)) return;
        try
        {
            Directory.CreateDirectory(path);
            if (!Directory.Exists(path)) return;
            Process.Start(Opener(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) + Path.DirectorySeparatorChar))?.Dispose();
        }
        catch (Exception ex)
        {
            AppServices.Current?.Toasts.Error("Couldn't open the folder", ex.Message);
        }
    }

    private static bool IsLocalPath(string path)
        => Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\", StringComparison.Ordinal) && !path.StartsWith("//", StringComparison.Ordinal);

    /// <summary>
    /// Opens a file with the app the system uses for it (a text editor for configs, and so on). Never a program or
    /// script: those run rather than open, and a modpack or world can put one anywhere in an instance. Those are
    /// shown in their folder instead.
    /// </summary>
    public static void OpenFile(string path)
    {
        if (!IsLocalPath(path)) return; // only files on this PC
        if (RunsAsProgram(path))
        {
            RevealFile(path);
            return;
        }
        Start(path, "Couldn't open the file");
    }

    // What the system runs (or follows to something that runs) rather than opens.
    private static readonly HashSet<string> Runnable = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".com", ".bat", ".cmd", ".scr", ".pif", ".msi", ".msp", ".mst", ".msc", ".cpl", ".hta", ".lnk", ".url", ".appref-ms",
        ".js", ".jse", ".vbs", ".vbe", ".vb", ".wsf", ".wsh", ".wsc", ".ws", ".sct", ".ps1", ".psm1", ".psd1", ".ps1xml", ".psc1",
        ".msh", ".msh1", ".msh2", ".mshxml", ".msh1xml", ".msh2xml", ".reg", ".inf", ".ins", ".isp", ".jar", ".jnlp", ".application",
        ".xbap", ".settingcontent-ms", ".library-ms", ".search-ms", ".searchconnector-ms", ".scf", ".shb", ".shs", ".chm", ".hlp",
        ".gadget", ".website", ".xll", ".theme", ".themepack", ".diagcab", ".diagcfg", ".diagpkg", ".appx", ".appxbundle", ".msix",
        ".msixbundle", ".appinstaller", ".py", ".pyw", ".pyz", ".pyzw", ".pl", ".rb", ".sh", ".command", ".tool", ".app", ".desktop",
        ".terminal", ".workflow", ".action", ".pkg", ".mpkg", ".dmg", ".appimage", ".run", ".bin", ".deb", ".rpm",
    };

    private static bool RunsAsProgram(string path)
    {
        if (Runnable.Contains(Path.GetExtension(path.TrimEnd('.', ' ')))) return true;
        if (OperatingSystem.IsWindows()) return false;
        // Linux and macOS run a file marked as a program, whatever it's called.
        try
        {
            const UnixFileMode anyExecute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
            return (File.GetUnixFileMode(path) & anyExecute) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>
    /// What opens <paramref name="target"/> without running it. On Windows the shell opens it with its app; elsewhere
    /// .NET would run an executable file itself, so the desktop's opener gets it as an argument instead.
    /// </summary>
    private static ProcessStartInfo Opener(string target)
    {
        if (OperatingSystem.IsWindows()) return new ProcessStartInfo(target) { UseShellExecute = true };
        var psi = new ProcessStartInfo(OperatingSystem.IsMacOS() ? "open" : "xdg-open") { UseShellExecute = false };
        psi.ArgumentList.Add(target);
        return psi;
    }

    private static void Start(string target, string problem)
    {
        try
        {
            Process.Start(Opener(target))?.Dispose();
        }
        catch (Exception ex)
        {
            AppServices.Current?.Toasts.Error(problem, ex.Message);
        }
    }

    /// <summary>Shows the file selected in its folder.</summary>
    public static void RevealFile(string path)
    {
        if (!IsLocalPath(path)) return;
        if (!OperatingSystem.IsWindows())
        {
            if (OperatingSystem.IsLinux() && (File.Exists(path) || Directory.Exists(path)))
            {
                _ = RevealOnLinuxAsync(path);
                return;
            }
            if (!OperatingSystem.IsMacOS() || !File.Exists(path) && !Directory.Exists(path))
            {
                OpenFolder(Path.GetDirectoryName(path)!);
                return;
            }
            try
            {
                var finder = new ProcessStartInfo("open") { UseShellExecute = false };
                finder.ArgumentList.Add("-R"); // selected in a Finder window
                finder.ArgumentList.Add(path);
                Process.Start(finder)?.Dispose();
            }
            catch (Exception ex)
            {
                AppServices.Current?.Toasts.Error("Couldn't open Finder", ex.Message);
            }
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\""));
        }
        catch (Exception ex)
        {
            AppServices.Current?.Toasts.Error("Couldn't open the folder", ex.Message);
        }
    }

    /// <summary>
    /// The file selected in the desktop's file manager (Files, Dolphin, Nemo and others answer to this), or its folder
    /// when none does.
    /// </summary>
    private static async Task RevealOnLinuxAsync(string path)
    {
        try
        {
            var ask = new ProcessStartInfo("dbus-send") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in new[]
                     {
                         "--session", "--print-reply", "--reply-timeout=3000", "--dest=org.freedesktop.FileManager1",
                         "/org/freedesktop/FileManager1", "org.freedesktop.FileManager1.ShowItems",
                         // (a comma would start the next file of the list)
                         "array:string:" + new Uri(path).AbsoluteUri.Replace(",", "%2C"), "string:",
                     })
                ask.ArgumentList.Add(argument);
            using var process = Process.Start(ask);
            if (process is not null)
            {
                await process.WaitForExitAsync();
                if (process.ExitCode == 0) return;
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or UriFormatException) { }
        OpenFolder(Path.GetDirectoryName(path)!);
    }

    public static async Task<bool> CopyAsync(string text)
    {
        var clipboard = AppServices.Current?.MainWindow?.Clipboard;
        if (clipboard is null) return false;
        await clipboard.SetTextAsync(text);
        return true;
    }
}
