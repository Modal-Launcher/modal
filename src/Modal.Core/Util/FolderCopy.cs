namespace Modal.Core.Util;

/// <summary>
/// Copies a folder tree in place. Directory links (symlinks and junctions) are skipped: following one can leave
/// Modal's folders holding copies of unrelated files, or recurse forever through a link back to an ancestor.
/// </summary>
public static class FolderCopy
{
    public static void Copy(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(from))
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)), overwrite: true);
        foreach (var dir in Directory.EnumerateDirectories(from))
            if (new DirectoryInfo(dir).LinkTarget is null)
                Copy(dir, Path.Combine(to, Path.GetFileName(dir)));
    }
}
