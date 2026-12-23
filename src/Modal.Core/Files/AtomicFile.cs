namespace Modal.Core.Files;

/// <summary>
/// Writes a file whole or not at all: into a temporary file next to it, flushed to disk, which then takes its place.
/// A crash, a full disk or a pulled plug halfway leaves the old file as it was, never a cut-off or empty one.
/// </summary>
public static class AtomicFile
{
    public static void WriteAllBytes(string path, byte[] bytes) => Write(path, stream => stream.Write(bytes));

    /// <summary>Writes through <paramref name="write"/>; if it throws, the file is left untouched.</summary>
    public static void Write(string path, Action<Stream> write)
    {
        path = Target(path);
        var temp = TempPath(path);
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                write(stream);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    public static async Task WriteAllBytesAsync(string path, byte[] bytes, CancellationToken ct = default)
    {
        path = Target(path);
        var temp = TempPath(path);
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                await stream.WriteAsync(bytes, ct);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    /// <summary>
    /// The file a symbolic link points to: renaming over the link itself would swap it for a plain file, and the file
    /// it stands for would stop getting the changes.
    /// </summary>
    private static string Target(string path)
    {
        try
        {
            return new FileInfo(path).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return path; // not there yet, or a link to nowhere: written as a plain file in its place
        }
    }

    // In the same folder, so the move is a rename on the same drive (and never a copy that could stop halfway).
    private static string TempPath(string path) => path + "." + Guid.NewGuid().ToString("N")[..8] + ".modal-saving";

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* a stray temporary file is harmless */ }
    }
}
