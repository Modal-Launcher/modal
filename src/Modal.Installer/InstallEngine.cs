using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Modal.Core.Install;

namespace Modal.Installer;

public sealed record InstallOptions(string Directory, bool DesktopShortcut, bool StartMenuShortcut)
{
    public string DesktopShortcutPath { get; init; } = InstallInfo.DesktopShortcut;
    public string StartMenuShortcutPath { get; init; } = InstallInfo.StartMenuShortcut;

    /// <summary>Adds the entry in Windows "Installed apps". Only turned off by tests.</summary>
    public bool RegisterWithWindows { get; init; } = true;
}

public readonly record struct InstallProgress(double Fraction, string Status);

/// <summary>Extracts the embedded launcher, creates shortcuts and registers the app with Windows.</summary>
public static class InstallEngine
{
    public static string Version { get; } =
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? "1.0.0";

    public static bool HasPayload => Assembly.GetExecutingAssembly().GetManifestResourceInfo("payload.zip") is not null;

    /// <summary>
    /// What an install takes up on disk: the app, Velopack's Update.exe and the small Modal.exe that starts it, and
    /// this version's package, which stays as the base later updates are worked out from.
    /// </summary>
    public static long InstalledSize
    {
        get
        {
            using var stream = OpenPayload();
            if (stream is null) return 0;
            var package = stream.Length;
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
            return package + zip.Entries.Where(e => AppPath(e) is not null || IsEntry(e, UpdaterEntry) || IsEntry(e, StubEntry)).Sum(e => e.Length);
        }
    }

    // The payload is Velopack's full package of this version (build/build.ps1): a zip with the app in lib/app, Velopack's
    // Update.exe in it as Squirrel.exe and a small Modal.exe that starts the real one as <name>_ExecutionStub.exe.
    private static Stream? OpenPayload() => Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip");

    private const string LibApp = "lib/app/";
    private const string UpdaterEntry = LibApp + "Squirrel.exe";
    private const string StubEntry = LibApp + "Modal_ExecutionStub.exe";

    private static bool IsEntry(ZipArchiveEntry entry, string name) =>
        entry.FullName.Replace('\\', '/').Equals(name, StringComparison.OrdinalIgnoreCase);

    /// <summary>Where an entry goes inside <c>current</c>, or null for one that isn't part of the app itself.</summary>
    private static string? AppPath(ZipArchiveEntry entry)
    {
        var name = entry.FullName.Replace('\\', '/');
        if (!name.StartsWith(LibApp, StringComparison.OrdinalIgnoreCase) || name.Length == LibApp.Length) return null;
        if (name.Equals(UpdaterEntry, StringComparison.OrdinalIgnoreCase) || name.Equals(StubEntry, StringComparison.OrdinalIgnoreCase)) return null;
        return name[LibApp.Length..];
    }

    /// <summary>
    /// Running copies of Modal launched from <paramref name="directory"/> (they lock their files): from its
    /// <c>current</c> folder, or from the folder itself (installed before 1.1, or the small Modal.exe that starts it).
    /// </summary>
    public static IReadOnlyList<Process> RunningCopies(string directory)
    {
        var exes = new[] { Path.Combine(directory, InstallInfo.ExecutableName), InstallInfo.Executable(directory) }
            .Select(Path.GetFullPath).ToArray();
        var result = new List<Process>();
        foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(InstallInfo.ExecutableName)))
        {
            try
            {
                if (p.MainModule?.FileName is { } file && exes.Contains(file, StringComparer.OrdinalIgnoreCase)) result.Add(p);
            }
            catch
            {
                // access denied for other users' processes
            }
        }
        // Velopack's Update.exe, waiting for Modal to close so it can put an update in: setup waits for it to finish
        // rather than replacing the same files at the same time.
        var updater = Path.GetFullPath(Path.Combine(directory, InstallInfo.UpdaterName));
        foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(InstallInfo.UpdaterName)))
        {
            try
            {
                if (string.Equals(p.MainModule?.FileName, updater, StringComparison.OrdinalIgnoreCase)) result.Add(p);
            }
            catch
            {
                // access denied for other users' processes
            }
        }
        return result;
    }

    /// <summary>
    /// Whether a copy still shows its window. One without is closing: Modal's window goes first, then it stops any
    /// servers it runs (up to ~25 s while they save their worlds) before the process ends.
    /// </summary>
    public static bool HasWindow(Process process)
    {
        try
        {
            process.Refresh();
            return !process.HasExited && process.MainWindowHandle != IntPtr.Zero;
        }
        catch
        {
            return false;
        }
    }

    public static bool HasExited(Process process)
    {
        try
        {
            return process.HasExited;
        }
        catch
        {
            return true;
        }
    }

    [SupportedOSPlatform("windows")]
    public static async Task InstallAsync(InstallOptions options, IProgress<InstallProgress> progress, CancellationToken ct)
    {
        var directory = Path.GetFullPath(options.Directory);
        await Task.Run(() =>
        {
            progress.Report(new InstallProgress(0, "Preparing"));
            Directory.CreateDirectory(directory);

            using var payload = OpenPayload() ?? throw new InvalidOperationException("This setup file doesn't contain Modal. Rebuild it with build/build.ps1.");
            using var zip = new ZipArchive(payload, ZipArchiveMode.Read);
            if (zip.GetEntry(UpdaterEntry) is not { } updater || zip.GetEntry(LibApp + InstallInfo.ExecutableName) is null)
                throw new InvalidOperationException("This setup file doesn't contain a Velopack package of Modal. Rebuild it with build/build.ps1.");

            // Velopack's layout (InstallInfo.AppFolder): the app goes into a fresh folder beside "current" and replaces
            // it whole once it's all there, as an update does, so nothing of an older version is left inside.
            var current = InstallInfo.AppDirectory(directory);
            var staging = Path.Combine(directory, "current-setup");
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            Directory.CreateDirectory(staging);

            var appEntries = zip.Entries.Select(e => (Entry: e, Path: AppPath(e))).Where(e => e.Path is not null).ToList();
            var total = Math.Max(1, appEntries.Sum(e => e.Entry.Length) + updater.Length);
            long done = 0;
            void Extract(ZipArchiveEntry entry, string target)
            {
                ct.ThrowIfCancellationRequested();
                progress.Report(new InstallProgress(0.05 + 0.85 * done / total, "Copying " + entry.Name));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                ExtractWithProgress(entry, target, read =>
                {
                    done += read;
                    progress.Report(new InstallProgress(0.05 + 0.85 * done / total, "Copying " + entry.Name));
                }, ct);
            }

            foreach (var (entry, path) in appEntries)
            {
                var target = Path.GetFullPath(Path.Combine(staging, path!));
                if (!Modal.Core.Security.SafePaths.IsInside(target, staging)) continue; // zip-slip guard
                if (entry.FullName.EndsWith('/'))
                {
                    Directory.CreateDirectory(target);
                    continue;
                }
                Extract(entry, target);
            }

            // Installed before 1.1: the app was right in this folder.
            var wasFlat = File.Exists(Path.Combine(directory, InstallInfo.ExecutableName)) && !File.Exists(Path.Combine(directory, InstallInfo.UpdaterName));

            // The new "current" goes in by renames, as Velopack's own update does: the old one is moved aside (a rename
            // works even while something holds a file in it), the new one takes its place, and only then is the old one
            // deleted. If that fails, the old one is put back, so there's always a Modal that starts.
            var previous = Path.Combine(directory, "current-old");
            if (Directory.Exists(previous)) TryDeleteDirectory(previous);
            var hadCurrent = Directory.Exists(current);
            if (hadCurrent) Retry(() => Directory.Move(current, previous));
            try
            {
                Retry(() => Directory.Move(staging, current));
            }
            catch
            {
                if (hadCurrent && !Directory.Exists(current)) Directory.Move(previous, current);
                throw;
            }
            if (hadCurrent) TryDeleteDirectory(previous);

            // Velopack's Update.exe, which puts later versions in. One that can't be replaced just now (busy) stays: it
            // does the same job.
            ReplaceIfPossible(() => Extract(updater, Path.Combine(directory, InstallInfo.UpdaterName)), Path.Combine(directory, InstallInfo.UpdaterName));
            // The small Modal.exe that starts current\Modal.exe: it replaces the one from before 1.1, so shortcuts and
            // links that point at the old Modal.exe keep working.
            if (zip.GetEntry(StubEntry) is { } stub)
                ReplaceIfPossible(() => ExtractWithProgress(stub, Path.Combine(directory, InstallInfo.ExecutableName), _ => { }, ct), Path.Combine(directory, InstallInfo.ExecutableName));

            // The rest of a pre-1.1 install goes now that the new one is in place: each file the new version has in
            // "current" (an unrelated file in a folder the user chose stays).
            if (wasFlat && InstallInfo.IsInstalledCopy(directory))
            {
                foreach (var top in appEntries.Select(e => e.Path!.Split('/')[0]).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (string.Equals(top, InstallInfo.ExecutableName, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(top, InstallInfo.AppFolder, StringComparison.OrdinalIgnoreCase)) continue;
                    var old = Path.Combine(directory, top);
                    try
                    {
                        if (File.Exists(old)) File.Delete(old);
                        else if (Directory.Exists(old)) Directory.Delete(old, recursive: true);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // a leftover, unused by the new layout
                    }
                }
            }

            // Velopack's packages: an update downloaded before this install would otherwise be put in when Modal next
            // closes. This version's own package stays there instead, the base later updates are worked out from (so
            // they're small deltas, not the whole app again).
            var packages = Path.Combine(directory, "packages");
            try
            {
                if (Directory.Exists(packages))
                    foreach (var old in Directory.EnumerateFiles(packages, "*.nupkg")) File.Delete(old);
                Directory.CreateDirectory(packages);
                payload.Position = 0;
                var own = Path.Combine(packages, $"Modal-{Version}-full.nupkg");
                using (var file = File.Create(own + ".new")) payload.CopyTo(file);
                File.Move(own + ".new", own, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // the first update downloads the whole app
            }

            File.WriteAllText(Path.Combine(directory, InstallInfo.MarkerFile), Version);

            progress.Report(new InstallProgress(0.93, "Creating shortcuts"));
            var exe = InstallInfo.Executable(directory);
            UpdateShortcut(options.StartMenuShortcutPath, options.StartMenuShortcut, exe, current);
            UpdateShortcut(options.DesktopShortcutPath, options.DesktopShortcut, exe, current);
            if (options.RegisterWithWindows && File.Exists(PinnedTaskbarShortcut))
            {
                try { UpdateShortcut(PinnedTaskbarShortcut, true, exe, current); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException) { /* it stays as it was */ }
            }

            if (options.RegisterWithWindows)
            {
                progress.Report(new InstallProgress(0.97, "Registering with Windows"));
                // The size "Installed apps" shows is the one setup showed (InstalledSize): the kept package and the small Modal.exe too
                InstallInfo.Register(directory, exe, Version, (total + (zip.GetEntry(StubEntry)?.Length ?? 0) + payload.Length) / 1024);
                // Websites' "Install with Modal" links (modal://install/…) open this copy.
                InstallInfo.RegisterProtocol(exe);
            }

            progress.Report(new InstallProgress(1, "Done"));
        }, ct);
    }

    private static void ExtractWithProgress(ZipArchiveEntry entry, string target, Action<long> onRead, CancellationToken ct)
    {
        var temp = target + ".new";
        try
        {
            using (var source = entry.Open())
            using (var output = File.Create(temp))
            {
                var buffer = new byte[1 << 16];
                int read;
                while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    output.Write(buffer, 0, read);
                    onRead(read);
                }
            }
            File.Move(temp, target, overwrite: true);
        }
        catch
        {
            try { File.Delete(temp); } catch { /* left for the next install to overwrite */ }
            throw;
        }
    }

    /// <summary>
    /// Replaces a file that may be running just now (Velopack's Update.exe waiting to put an update in, the small
    /// Modal.exe): replacing a running exe is refused, and the one already there stays when there is one.
    /// </summary>
    private static void ReplaceIfPossible(Action replace, string target)
    {
        try
        {
            replace();
        }
        catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && File.Exists(target))
        {
        }
    }

    /// <summary>A folder rename, tried again for a few seconds: antivirus checking a new file briefly holds it.</summary>
    private static void Retry(Action action)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < 10)
            {
                Thread.Sleep(500);
            }
        }
    }

    private static void TryDeleteDirectory(string directory)
    {
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // left over; removed by the next install
        }
    }

    [SupportedOSPlatform("windows")]
    private static void UpdateShortcut(string path, bool wanted, string target, string workingDirectory)
    {
        if (!wanted)
        {
            if (File.Exists(path)) File.Delete(path);
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var link = (IShellLinkW)new ShellLink();
        try
        {
            link.SetPath(target);
            link.SetWorkingDirectory(workingDirectory);
            link.SetDescription("Modal — Minecraft launcher");
            link.SetIconLocation(target, 0);
            // Velopack gives the running Modal this taskbar id (InstallInfo.AppUserModelId): a shortcut with the same one
            // is the same taskbar button as Modal's window, pinned or not. Without it the shortcut still works.
            var key = new PropertyKey { FormatId = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), PropertyId = 5 }; // PKEY_AppUserModel_ID
            var value = new PropVariant { Type = 31 /* VT_LPWSTR */, Pointer = Marshal.StringToCoTaskMemUni(InstallInfo.AppUserModelId) };
            try
            {
                var store = (IPropertyStore)link;
                store.SetValue(ref key, ref value);
                store.Commit();
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException)
            {
            }
            finally
            {
                Marshal.FreeCoTaskMem(value.Pointer);
            }
            ((IPersistFile)link).Save(path, true);
        }
        finally
        {
            Marshal.FinalReleaseComObject(link);
        }
    }

    /// <summary>
    /// The shortcut Windows keeps for Modal pinned to the taskbar, if it's there. Set up again with the rest (it may point
    /// at Modal.exe in the install folder from before 1.1, and has no taskbar id), never added.
    /// </summary>
    public static string PinnedTaskbarShortcut =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Microsoft", "Internet Explorer", "Quick Launch", "User Pinned", "TaskBar", InstallInfo.ShortcutName);

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    private interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PropertyKey key);
        void GetValue(ref PropertyKey key, out PropVariant value);
        void SetValue(ref PropertyKey key, ref PropVariant value);
        void Commit();
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PropertyKey
    {
        public Guid FormatId;
        public uint PropertyId;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public IntPtr Pointer;
        [FieldOffset(16)] private readonly IntPtr _padding; // PROPVARIANT is 24 bytes on x64
    }

    public static void Launch(string directory)
    {
        var exe = InstallInfo.Executable(directory);
        directory = InstallInfo.AppDirectory(directory);
        // Started directly (not through the shell): quicker, and safe from a background thread.
        Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = directory })?.Dispose();
    }

    // ---- Shell link COM interop -------------------------------------------------------------

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink
    {
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, int fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
        void Resolve(IntPtr hwnd, int fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    // Declared here like the ones above, not taken from System.Runtime.InteropServices.ComTypes: publishing trims .NET's
    // own libraries, and a COM interface that loses the methods nobody calls by name calls the wrong ones (Save did
    // nothing, so setup made no shortcuts). build/TrimmerRoots.xml keeps .NET's copies whole too.
    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("0000010B-0000-0000-C000-000000000046")]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, int dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string? pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }
}
