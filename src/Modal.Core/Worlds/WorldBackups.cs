using System.IO.Compression;

namespace Modal.Core.Worlds;

/// <summary>Zipped copies of worlds, in Modal's world-backups folder: one folder for each world of each instance.</summary>
public static class WorldBackups
{
    public static string Folder(ModalPaths paths, string instanceId) => Path.Combine(paths.Root, "world-backups", instanceId);
    public static string Folder(ModalPaths paths, string instanceId, string world) => Path.Combine(Folder(paths, instanceId), world);

    private static EnumerationOptions Everything => new() { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };

    /// <summary>What a folder's files add up to (links left out, and counting stops at 200,000 files).</summary>
    public static long SizeOf(string folder)
    {
        long total = 0;
        var files = 0;
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", Everything))
        {
            total += file.Length;
            if (++files > 200_000) break;
        }
        return total;
    }

    /// <summary>
    /// Zips a world into <paramref name="folder"/>, named by the time and a word for why. Written under another name
    /// first, so a backup that's there is whole.
    /// </summary>
    /// <exception cref="NoRoomForBackupException">The disk hasn't room for it and some to spare.</exception>
    public static FileInfo Make(string world, string folder, string? note, CancellationToken ct = default)
    {
        var size = SizeOf(world);
        if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace < size * 2 + 512L * 1024 * 1024) throw new NoRoomForBackupException(size);
        Directory.CreateDirectory(folder);
        var name = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + (note is null ? "" : "-" + note) + ".zip";
        var target = Path.Combine(folder, name);
        var temp = target + ".part";
        try
        {
            if (File.Exists(temp)) File.Delete(temp);
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
                foreach (var file in new DirectoryInfo(world).EnumerateFiles("*", Everything))
                {
                    ct.ThrowIfCancellationRequested();
                    if (file.Name == "session.lock") continue;
                    var entry = Path.GetRelativePath(world, file.FullName).Replace('\\', '/');
                    using var from = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var to = zip.CreateEntry(entry, CompressionLevel.Fastest).Open();
                    from.CopyTo(to);
                }
            File.Move(temp, target, overwrite: true);
        }
        catch
        {
            try { File.Delete(temp); } catch (IOException) { }
            throw;
        }
        return new FileInfo(target);
    }
}

public sealed class NoRoomForBackupException(long size) : IOException("There isn't room for a backup on this PC.")
{
    /// <summary>How big the world is.</summary>
    public long Size { get; } = size;
}
