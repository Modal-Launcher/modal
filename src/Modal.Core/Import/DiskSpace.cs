using Modal.Core.Util;

namespace Modal.Core.Import;

/// <summary>How much room there is on the disk a folder is on.</summary>
public static class DiskSpace
{
    /// <summary>What's free for new files in <paramref name="folder"/>, or null when the system can't say (a network folder).</summary>
    public static long? FreeFor(string folder)
    {
        try
        {
            // Where it really is: Modal's folder can be a link to another drive
            var real = SafeFiles.RealPath(folder) ?? Path.GetFullPath(folder);
            // Windows is asked about the drive, other systems about the folder itself (every disk is somewhere under "/")
            return new DriveInfo(OperatingSystem.IsWindows() ? Path.GetPathRoot(real)! : real).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Whether writing failed because the disk is full.</summary>
    public static bool IsFull(Exception ex) => ex is IOException && (OperatingSystem.IsWindows()
        ? (ex.HResult & 0xFFFF) is 0x70 or 0x27 // ERROR_DISK_FULL, ERROR_HANDLE_DISK_FULL
        : ex.HResult == 28); // ENOSPC
}
