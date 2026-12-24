using System.Collections.Concurrent;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Modal.Core.Util;

public static class ModalJson
{
    /// <summary>camelCase, case-insensitive, enums as strings. Matches Mojang's and most APIs' JSON.</summary>
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static async Task<T?> ReadFileAsync<T>(string path, CancellationToken ct = default)
    {
        await using var stream = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<T>(stream, Options, ct);
    }

    /// <summary>Writes atomically (temp file + move) so a crash never leaves a half-written file.</summary>
    public static Task WriteFileAsync<T>(string path, T value, CancellationToken ct = default)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, Options);
        return Task.Run(() => WriteBytes(path, bytes), ct);
    }

    public static void WriteFile<T>(string path, T value) => WriteBytes(path, Encoding.UTF8.GetBytes(Serialize(value)));

    /// <summary><see cref="WriteFile{T}"/> for a file holding secrets (tokens, keys): see <see cref="WritePrivateText"/>.</summary>
    public static void WritePrivateFile<T>(string path, T value) => WritePrivateText(path, Serialize(value));

    /// <summary>
    /// Writes atomically, readable by this user only on Linux and macOS (0600; files are readable by everyone there
    /// otherwise). On Windows the user's own profile folder already keeps other users out. UTF-8 without a BOM.
    /// </summary>
    public static void WritePrivateText(string path, string text) => Write(path, new UTF8Encoding(false).GetBytes(text), privateFile: true);

    /// <summary>
    /// Writes a file whole or not at all: into a temporary file of its own beside it, flushed to the disk, which then
    /// takes its place. A crash or a pulled plug leaves the old file, never a cut-off or empty one, and two writers at
    /// once (two Modal windows, a timer and the UI) each put a whole file there instead of tripping over one temp file.
    /// </summary>
    public static void WriteBytes(string path, byte[] bytes) => Write(path, bytes, privateFile: false);

    private static readonly ConcurrentDictionary<string, object> Gates = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Files that were there but couldn't be read (held by another program for longer than <see cref="ReadText"/> waits):
    /// whoever asked carries on without what's in them, so the first save over one keeps a copy of it first.
    /// </summary>
    private static readonly ConcurrentDictionary<string, bool> Unread = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Whether the last try to read this file failed because another program held it. A store that began without what's
    /// in it reads it again before it saves, and adds what changed since.
    /// </summary>
    public static bool IsUnread(string path) => Unread.ContainsKey(Path.GetFullPath(path));

    private static void Write(string path, byte[] bytes, bool privateFile)
    {
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var temp = full + "." + Guid.NewGuid().ToString("N")[..8] + ".modal-saving";
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (privateFile && !OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        try
        {
            using (var stream = new FileStream(temp, options))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            // Writers in this Modal take turns; another Modal (or a reader that has the file open for a moment) can
            // still be in the way, so the move is tried again for a little while before giving up.
            lock (Gates.GetOrAdd(full, _ => new object()))
            {
                if (Unread.ContainsKey(full))
                {
                    KeepUnread(full);
                    Unread.TryRemove(full, out _);
                }
                for (var attempt = 1; ; attempt++)
                {
                    try
                    {
                        File.Move(temp, full, overwrite: true);
                        break;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 20)
                    {
                        Thread.Sleep(15 * attempt);
                    }
                }
            }
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { /* a stray temporary file is harmless */ }
        }
    }

    // ------------------------------------------------------------ reading what Modal keeps

    /// <summary>
    /// Reads a file Modal keeps (settings, accounts, lists). One that can't be read whole is copied aside first
    /// (<see cref="KeepDamaged"/>), as the next save would put defaults over it; what can still be read of it is
    /// returned (each property on its own, see <see cref="DeserializeLenient{T}"/>), or null if nothing can.
    /// Null too when there's no file.
    /// </summary>
    public static T? ReadKept<T>(string path) where T : class
    {
        var text = ReadText(path);
        if (text is null) return null;
        try
        {
            return Deserialize<T>(text);
        }
        catch (Exception ex) when (IsReadError(ex))
        {
            KeepDamaged(path);
            return ParseNode(text) is { } node ? DeserializeLenient<T>(node) : null;
        }
    }

    /// <summary>
    /// <see cref="ReadKept{T}"/> for a file holding a list: an entry that can't be read is read property by property
    /// (or left out), never taking the rest of the list with it. Null when there's no file or nothing can be read.
    /// </summary>
    public static List<T>? ReadKeptList<T>(string path) where T : class
    {
        var text = ReadText(path);
        if (text is null) return null;
        try
        {
            return Deserialize<List<T>>(text)?.Where(e => e is not null).ToList();
        }
        catch (Exception ex) when (IsReadError(ex))
        {
            KeepDamaged(path);
            return ParseNode(text) is JsonArray array ? DeserializeLenientList<T>(array) : null;
        }
    }

    /// <summary>
    /// An object read property by property: one whose value doesn't fit (written by a newer Modal, or a hand edit)
    /// stays at its default, instead of the whole object being lost.
    /// </summary>
    public static T? DeserializeLenient<T>(JsonNode? node) where T : class
    {
        try
        {
            return node.Deserialize<T>(Options);
        }
        catch (Exception ex) when (IsReadError(ex))
        {
        }
        if (node is not JsonObject obj) return null;
        var readable = new JsonObject();
        foreach (var (key, value) in obj.ToList())
        {
            try
            {
                new JsonObject { [key] = value?.DeepClone() }.Deserialize<T>(Options);
                readable[key] = value?.DeepClone();
            }
            catch (Exception ex) when (IsReadError(ex))
            {
                // this one stays at its default
            }
        }
        try
        {
            return readable.Deserialize<T>(Options);
        }
        catch (Exception ex) when (IsReadError(ex))
        {
            return null;
        }
    }

    /// <summary>Each entry of a list read on its own (<see cref="DeserializeLenient{T}"/>); one that can't be read at all is left out.</summary>
    public static List<T> DeserializeLenientList<T>(JsonArray array) where T : class =>
        array.Select(DeserializeLenient<T>).Where(e => e is not null).Select(e => e!).ToList();

    /// <summary>
    /// Copies a file Modal couldn't read to "name.damaged-&lt;time&gt;" beside it, so whatever is saved next never
    /// takes the only copy of what was in it. Best effort.
    /// </summary>
    public static void KeepDamaged(string path)
    {
        try
        {
            // Read again at every start until it's saved over: one copy of the same damage is enough
            var bytes = File.ReadAllBytes(path);
            var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
            if (Directory.EnumerateFiles(folder, Path.GetFileName(path) + ".damaged-*")
                .Any(f => new FileInfo(f).Length == bytes.Length && File.ReadAllBytes(f).AsSpan().SequenceEqual(bytes)))
                return;
            File.Copy(path, DamagedName(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // nothing more can be done for it
        }
    }

    /// <summary>
    /// Puts aside a file that couldn't be read, before it's saved over: a copy, or the file itself when it still can't
    /// be read. Throws when neither works: then the save fails, and the file stays.
    /// </summary>
    private static void KeepUnread(string path)
    {
        if (!File.Exists(path)) return;
        try
        {
            File.Copy(path, DamagedName(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            File.Move(path, DamagedName(path));
        }
    }

    private static string DamagedName(string path)
    {
        var name = $"{path}.damaged-{DateTime.Now:yyyyMMdd-HHmmss}";
        var free = name;
        for (var i = 2; File.Exists(free); i++) free = $"{name}-{i}";
        return free;
    }

    /// <summary>The file's text, null when there's none. A file held open for a moment (another Modal saving it) is tried again.</summary>
    private static string? ReadText(string path)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var text = File.Exists(path) ? File.ReadAllText(path) : null;
                Unread.TryRemove(Path.GetFullPath(path), out _);
                return text;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == 10)
                {
                    Unread[Path.GetFullPath(path)] = true;
                    throw;
                }
                Thread.Sleep(20 * attempt);
            }
        }
    }

    private static JsonNode? ParseNode(string text)
    {
        try
        {
            return JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IsReadError(Exception ex) => ex is JsonException or NotSupportedException or InvalidOperationException or FormatException or ArgumentException;
}
