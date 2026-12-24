using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Win32;
using Modal.Core.Net;

namespace Modal.Core.Install;

/// <summary>Facts shared by the installer and the launcher's uninstaller.</summary>
public static class InstallInfo
{
    public const string ProductName = "Modal";
    public const string Publisher = "Modal";
    public const string ExecutableName = "Modal.exe";
    public const string ShortcutName = "Modal.lnk";

    /// <summary>
    /// Written into the install folder by the installer. The uninstaller refuses to delete a folder
    /// without it, so running a development build with --uninstall can never wipe a random folder.
    /// </summary>
    public const string MarkerFile = ".modal-install";

    public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Modal";

    public static string DefaultInstallDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Modal");

    public static string DesktopShortcut =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), ShortcutName);

    public static string StartMenuShortcut =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), ShortcutName);

    [SupportedOSPlatform("windows")]
    public static string? InstalledDirectory()
    {
        using var key = Registry.CurrentUser.OpenSubKey(UninstallKey);
        return key?.GetValue("InstallLocation") as string;
    }

    /// <summary>
    /// Since 1.1 Modal is laid out the way Velopack (its updater) expects: the app in <c>current</c> under the install
    /// folder, with Velopack's <c>Update.exe</c> and the marker beside it. An update swaps <c>current</c> as a whole.
    /// Copies installed before 1.1 have the app right in the install folder.
    /// </summary>
    public const string AppFolder = "current";

    public const string UpdaterName = "Update.exe";

    /// <summary>
    /// The taskbar id Velopack gives an installed Modal as it starts ("velopack." and the package id, build/build.ps1).
    /// Setup gives Modal's shortcuts the same one, or a pinned Modal and its window would be two taskbar buttons.
    /// </summary>
    public const string AppUserModelId = "velopack.Modal";

    public static string AppDirectory(string installDirectory) => Path.Combine(installDirectory, AppFolder);

    public static string Executable(string installDirectory) => Path.Combine(installDirectory, AppFolder, ExecutableName);

    /// <summary>
    /// The install folder of the copy of Modal in <paramref name="appDirectory"/>: that folder itself (installed before
    /// 1.1), or the one holding its <c>current</c> folder. Null for a copy that setup didn't install.
    /// </summary>
    public static string? InstallRootOf(string appDirectory)
    {
        var dir = Path.GetFullPath(appDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (File.Exists(Path.Combine(dir, MarkerFile))) return dir;
        if (string.Equals(Path.GetFileName(dir), AppFolder, StringComparison.OrdinalIgnoreCase)
            && Path.GetDirectoryName(dir) is { } parent && File.Exists(Path.Combine(parent, MarkerFile)))
            return parent;
        return null;
    }

    private static string SamePath(string path) => Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    [SupportedOSPlatform("windows")]
    public static void Register(string installDirectory, string exe, string version, long sizeKb)
    {
        using var key = Registry.CurrentUser.CreateSubKey(UninstallKey);
        key.SetValue("DisplayName", ProductName);
        key.SetValue("DisplayVersion", ModalHttp.Shown(version));
        key.SetValue("Publisher", Publisher);
        key.SetValue("DisplayIcon", exe + ",0");
        key.SetValue("InstallLocation", installDirectory);
        key.SetValue("UninstallString", $"\"{exe}\" --uninstall");
        key.SetValue("QuietUninstallString", $"\"{exe}\" --uninstall");
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        key.SetValue("EstimatedSize", (int)Math.Min(sizeKb, int.MaxValue), RegistryValueKind.DWord);
        key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
    }

    /// <summary>
    /// Puts Modal's own entry in Installed apps back after Velopack wrote its own over it (an update rewrites the key
    /// named after the app, pointing at its Update.exe), so uninstalling goes through Modal's uninstaller, which also
    /// offers to remove Modal's data. Only for the copy the entry is about, and only when something differs.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static void EnsureRegistered(string installDirectory, string exe, string version)
    {
        using (var key = Registry.CurrentUser.OpenSubKey(UninstallKey))
        {
            if (key?.GetValue("InstallLocation") is not string location || location.Length == 0
                || !string.Equals(SamePath(location), SamePath(installDirectory), StringComparison.OrdinalIgnoreCase))
                return;
            if (string.Equals(key.GetValue("UninstallString") as string, $"\"{exe}\" --uninstall", StringComparison.OrdinalIgnoreCase) && key.GetValue("DisplayVersion") as string == ModalHttp.Shown(version))
                return;
        }
        long size = 0;
        try
        {
            size = new DirectoryInfo(Path.GetDirectoryName(exe)!).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // the size is left out
        }
        Register(installDirectory, exe, version, size / 1024);
    }

    [SupportedOSPlatform("windows")]
    public static void Unregister()
    {
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);
        UnregisterProtocol();
    }

    /// <summary>The links websites open Modal with (<c>modal://install/…</c>); see Modal's LinkHandoff and ModalLink.</summary>
    public const string Protocol = "modal";

    private const string ProtocolKey = @"Software\Classes\" + Protocol;

    /// <summary>
    /// Makes <c>modal://</c> links open this Modal (for this Windows user only, no admin needed). Safe to call again:
    /// it points the links at <paramref name="executable"/>, wherever Modal is now.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static void RegisterProtocol(string executable)
    {
        using var key = Registry.CurrentUser.CreateSubKey(ProtocolKey);
        key.SetValue("", "URL:Modal");
        key.SetValue("URL Protocol", "");
        using (var icon = key.CreateSubKey("DefaultIcon")) icon.SetValue("", $"\"{executable}\",0");
        using var command = key.CreateSubKey(@"shell\open\command");
        command.SetValue("", $"\"{executable}\" \"%1\"");
        RegisterModuleFiles(executable);
    }

    [SupportedOSPlatform("windows")]
    public static void UnregisterProtocol()
    {
        Registry.CurrentUser.DeleteSubKeyTree(ProtocolKey, throwOnMissingSubKey: false);
        Registry.CurrentUser.DeleteSubKeyTree(ModuleFileKey, throwOnMissingSubKey: false);
        using (var kind = Registry.CurrentUser.OpenSubKey(ModuleExtensionKey))
            if (kind?.GetValue("") as string != ModuleFileType) return;
        Registry.CurrentUser.DeleteSubKeyTree(ModuleExtensionKey, throwOnMissingSubKey: false);
    }

    private const string ModuleFileType = "Modal.Module";
    private const string ModuleFileKey = @"Software\Classes\" + ModuleFileType;
    private const string ModuleExtensionKey = @"Software\Classes\" + Modules.ModuleStore.Extension;

    /// <summary>
    /// Double-clicking a module's file opens it in this Modal, which shows what it is and what it asks for before
    /// anything of it is kept (for this Windows user only, as the links).
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static void RegisterModuleFiles(string executable)
    {
        using (var kind = Registry.CurrentUser.CreateSubKey(ModuleExtensionKey)) kind.SetValue("", ModuleFileType);
        using var key = Registry.CurrentUser.CreateSubKey(ModuleFileKey);
        key.SetValue("", "Modal module");
        using (var icon = key.CreateSubKey("DefaultIcon")) icon.SetValue("", $"\"{executable}\",0");
        using var command = key.CreateSubKey(@"shell\open\command");
        command.SetValue("", $"\"{executable}\" \"%1\"");
    }

    /// <summary>The program <c>modal://</c> links open now, or null when they open nothing.</summary>
    [SupportedOSPlatform("windows")]
    public static string? ProtocolCommand()
    {
        using var command = Registry.CurrentUser.OpenSubKey(ProtocolKey + @"\shell\open\command");
        return command?.GetValue("") as string;
    }

    public static bool IsInstalledCopy(string appDirectory) => InstallRootOf(appDirectory) is not null;

    /// <summary>
    /// Deletes <paramref name="directory"/> once this process has exited (a running exe can't delete its own folder on
    /// Windows, and the uninstall window stays open until it's closed).
    /// </summary>
    public static void ScheduleDirectoryDeletion(string directory)
    {
        var psi = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetTempPath(),
        };
        // The folder and the process id go in through variables, not into the command, so nothing in the folder's name
        // can act as part of it.
        psi.Environment["MODAL_REMOVE_DIR"] = directory;
        psi.Environment["MODAL_REMOVE_AFTER"] = Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        foreach (var arg in new[]
                 {
                     "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command",
                     "Wait-Process -Id ([int]$env:MODAL_REMOVE_AFTER) -ErrorAction SilentlyContinue; Start-Sleep -Seconds 1; " +
                     "Remove-Item -LiteralPath $env:MODAL_REMOVE_DIR -Recurse -Force -ErrorAction SilentlyContinue",
                 })
            psi.ArgumentList.Add(arg);
        Process.Start(psi)?.Dispose();
    }
}
