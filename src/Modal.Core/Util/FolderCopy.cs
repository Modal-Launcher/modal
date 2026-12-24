namespace Modal.Core.Util;

/// <summary>
/// Copies a folder tree in place. Links (symlinks and junctions, to files or folders) are skipped: following one can
/// leave Modal's folders holding copies of unrelated files (a game can point one at Modal's logins; see
/// <see cref="SafeFiles"/>), or recurse forever through a link back to an ancestor.
/// </summary>
public static class FolderCopy
{
    public static void Copy(string from, string to) => Copy(from, from, to, to);

    /// <summary>Files are read only as plain ones under <paramref name="fromRoot"/> (not a pipe, which never ends).</summary>
    private static void Copy(string fromRoot, string from, string toRoot, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in SafeFiles.FilesIn(from, recursive: false))
        {
            var target = Path.Combine(to, Path.GetFileName(file));
            if (SafeFiles.CopyBetween(fromRoot, file, toRoot, target) || !OperatingSystem.IsWindows() || SafeFiles.IsLink(file)) continue;
            // Not a link but a file another program holds: a copy without it would pass for a whole one
            File.OpenRead(file).Dispose();
            if (!SafeFiles.CopyBetween(fromRoot, file, toRoot, target)) throw new IOException($"Another program is using {file}.");
        }
        foreach (var dir in Directory.EnumerateDirectories(from))
            if (!SafeFiles.IsLink(dir))
                Copy(fromRoot, dir, toRoot, Path.Combine(to, Path.GetFileName(dir)));
    }
}
