using System.Text;

namespace Modal.Core.Files;

public sealed record FileEntry(string Name, string Path, bool IsFolder, long Size, DateTime Modified);

/// <summary>A folder's contents for the in-app file browser (folders first, then files, each by name).</summary>
public static class FolderListing
{
    public static IReadOnlyList<FileEntry> List(string folder, Func<string, bool>? hide = null)
    {
        try
        {
            if (!Directory.Exists(folder)) return Array.Empty<FileEntry>();
            var info = new DirectoryInfo(folder);
            var dirs = info.GetDirectories()
                .Where(d => !d.Name.StartsWith('.') && hide?.Invoke(d.Name) != true)
                .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                .Select(d => new FileEntry(d.Name, d.FullName, true, 0, d.LastWriteTime));
            var files = info.GetFiles()
                .Where(f => hide?.Invoke(f.Name) != true)
                .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                .Select(f => new FileEntry(f.Name, f.FullName, false, f.Length, f.LastWriteTime));
            return dirs.Concat(files).ToList();
        }
        catch (Exception)
        {
            return Array.Empty<FileEntry>(); // gone, or not ours to read
        }
    }
}

/// <summary>A text file opened in the app: its text, and how to write it back the same way (encoding mark, line ends).</summary>
public sealed class TextFile
{
    /// <summary>Larger than this isn't opened in the app (a 20 MB log would only freeze the editor).</summary>
    public const long MaxSize = 4 * 1024 * 1024;

    private static readonly string[] BinaryExtensions =
    {
        ".jar", ".zip", ".gz", ".tar", ".7z", ".rar", ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".ico", ".ogg", ".mp3",
        ".wav", ".dat", ".dat_old", ".mca", ".mcr", ".nbt", ".schem", ".schematic", ".litematic", ".exe", ".dll", ".so", ".class",
        ".db", ".sqlite", ".mv.db", ".lock", ".pdf",
    };

    public required string Path { get; init; }

    /// <summary>The folder it was opened from (the file browser's); it's written back only inside it, not through a link.</summary>
    public required string Root { get; init; }

    public required string Text { get; init; }
    public bool HasBom { get; init; }
    public string Newline { get; init; } = "\n";

    /// <summary>Why it can't be opened as text (too big, or not text), or null when it can.</summary>
    public static string? WhyNotText(string root, string path)
    {
        var name = System.IO.Path.GetFileName(path).ToLowerInvariant();
        if (BinaryExtensions.Any(name.EndsWith)) return "This isn't a text file.";
        try
        {
            var length = new FileInfo(path).Length;
            if (length > MaxSize) return $"It's too big to open here ({length / 1048576.0:0.#} MB).";
            // Not through a link, and not a pipe (which would keep the app waiting).
            using var stream = Util.SafeFiles.OpenRead(root, path);
            if (stream is null) return "It's reached through a link or isn't a plain file, so it isn't opened here.";
            var head = new byte[Math.Min(8192, length)];
            var read = stream.Read(head, 0, head.Length);
            // Text has no zero bytes (UTF-16 has, but configs aren't written in it).
            return head.Take(read).Contains((byte)0) ? "This isn't a text file." : null;
        }
        catch (Exception ex)
        {
            return "It can't be read: " + ex.Message;
        }
    }

    /// <summary>
    /// The file isn't UTF-8 (Notepad's "ANSI", a Latin-1 server.properties), so it's read and written back as Latin-1.
    /// Read as UTF-8, every accented letter would turn into "�", and saving would write that over all of them.
    /// </summary>
    public bool IsLatin1 { get; init; }

    public static TextFile Read(string root, string path)
    {
        // A plain file under the root, at most MaxSize as read (not as claimed), never through a link or from a pipe.
        var bytes = Util.SafeFiles.ReadAllBytes(root, path, MaxSize)
            ?? throw new IOException("It's reached through a link or isn't a plain file.");
        var bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        string text;
        var latin1 = false;
        try
        {
            text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
        }
        catch (DecoderFallbackException)
        {
            text = Encoding.Latin1.GetString(bytes);
            latin1 = true;
        }
        return new TextFile { Path = path, Root = root, Text = text, HasBom = bom, IsLatin1 = latin1, Newline = text.Contains("\r\n") ? "\r\n" : "\n" };
    }

    /// <summary>
    /// Writes <paramref name="text"/> with this file's line ends and encoding mark. Through a temporary file that then
    /// replaces it, so a crash halfway never leaves a cut-off config.
    /// </summary>
    public void Write(string text)
    {
        var normalized = text.Replace("\r\n", "\n");
        if (Newline == "\r\n") normalized = normalized.Replace("\n", "\r\n");
        // Latin-1 has no room for letters typed beyond it: then the file becomes UTF-8 rather than lose them.
        Encoding encoding = IsLatin1 && normalized.All(c => c <= 'ÿ') ? Encoding.Latin1 : new UTF8Encoding(HasBom);
        // A new file of its own, then renamed over this one: never written through a link the game left here.
        Util.SafeFiles.WriteAllText(Root, Path, normalized, encoding);
    }
}
