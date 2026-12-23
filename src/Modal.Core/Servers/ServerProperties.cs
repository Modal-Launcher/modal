using System.Globalization;
using System.Text;
using Modal.Core.Files;

namespace Modal.Core.Servers;

/// <summary>
/// A server.properties file, read and written in place: comments, order and unknown keys are kept, so editing
/// one setting never disturbs the rest.
/// </summary>
public sealed class ServerProperties
{
    private readonly List<string> _lines;

    /// <summary>
    /// The file isn't UTF-8 (older servers and Notepad's "ANSI" write Latin-1), so it's written back as Latin-1. Read as
    /// UTF-8, every "é" in it would become "�", and saving would put that over all of them for good.
    /// </summary>
    private bool _latin1;

    private bool _bom;
    private string _newline = Environment.NewLine;
    private bool _endsWithNewline = true;

    private ServerProperties(List<string> lines)
    {
        _lines = lines;
    }

    /// <summary>Reads the file for display; a missing or unreadable file reads as empty.</summary>
    public static ServerProperties Load(string path)
    {
        try
        {
            return Read(path);
        }
        catch
        {
            return new ServerProperties(new List<string>());
        }
    }

    /// <summary>
    /// Reads the file to change it. A running server can have it open for a moment, so this waits a little for it;
    /// if it still can't be read, it throws rather than handing back an empty file (saving that would wipe it).
    /// </summary>
    public static ServerProperties Read(string path)
    {
        if (!File.Exists(path)) return new ServerProperties(new List<string>());
        return Retry(() =>
        {
            byte[] bytes;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var buffer = new MemoryStream())
            {
                stream.CopyTo(buffer);
                bytes = buffer.ToArray();
            }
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
            var newline = text.Contains("\r\n") ? "\r\n" : text.Contains('\n') ? "\n" : Environment.NewLine;
            var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
            var endsWithNewline = text.Length == 0 || text.EndsWith('\n');
            if (endsWithNewline) lines.RemoveAt(lines.Count - 1);
            return new ServerProperties(lines) { _latin1 = latin1, _bom = bom, _newline = newline, _endsWithNewline = endsWithNewline };
        });
    }

    /// <summary>Every key and value, in file order.</summary>
    public IReadOnlyList<(string Key, string Value)> Entries => _lines
        .Select(Parse)
        .Where(e => e is not null)
        .Select(e => e!.Value)
        .ToList();

    /// <summary>Java Properties gives the last of a repeated key precedence, so read the last match.</summary>
    public string? Get(string key) => Entries.LastOrDefault(e => e.Key == key) is { Key: not null } entry ? entry.Value : null;

    public void Set(string key, string value)
    {
        var line = $"{key}={Escape(value)}";
        var found = false;
        // Rewrite every copy: leaving an earlier duplicate behind would keep a value Java ignores in the file
        // and make the next Get disagree with what the server actually loads.
        for (var i = 0; i < _lines.Count; i++)
        {
            if (Parse(_lines[i]) is { } entry && entry.Key == key)
            {
                _lines[i] = line;
                found = true;
            }
        }
        if (!found) _lines.Add(line);
    }

    /// <summary>
    /// Writes the file whole or not at all (a crash halfway never leaves it cut off or empty), in the encoding, line
    /// ends and byte-order mark it had.
    /// </summary>
    public void Save(string path) => Retry(() =>
    {
        var text = string.Join(_newline, _lines) + (_endsWithNewline && _lines.Count > 0 ? _newline : "");
        // Values Modal writes are plain ASCII (see Escape), so a Latin-1 file stays Latin-1 without losing anything.
        Encoding encoding = _latin1 && text.All(c => c <= 'ÿ') ? Encoding.Latin1 : new UTF8Encoding(_bom);
        AtomicFile.WriteAllBytes(path, encoding.GetPreamble().Concat(encoding.GetBytes(text)).ToArray());
        return true;
    });

    // A running server (Java) opens the file without letting it be replaced; it only holds it for a moment.
    private static T Retry<T>(Func<T> action)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return action();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 20)
            {
                Thread.Sleep(50);
            }
        }
    }

    private static (string Key, string Value)? Parse(string line)
    {
        var trimmed = line.TrimStart();
        if (trimmed.Length == 0 || trimmed[0] is '#' or '!') return null;
        var index = trimmed.IndexOf('=');
        if (index < 0) return null;
        return (trimmed[..index].Trim(), Unescape(trimmed[(index + 1)..].TrimStart(' ', '\t', '\f')));
    }

    /// <summary>
    /// Java's Properties escapes: "\:" is ":", "\t" a tab, "§" is "§". Shown undone, a value saved again would
    /// otherwise come out with its backslashes doubled ("\\u00a7"), and the server would show them as text.
    /// </summary>
    private static string Unescape(string value)
    {
        if (!value.Contains('\\')) return value;
        var text = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c != '\\' || i + 1 >= value.Length)
            {
                text.Append(c);
                continue;
            }
            var next = value[++i];
            switch (next)
            {
                case 't': text.Append('\t'); break;
                case 'n': text.Append('\n'); break;
                case 'r': text.Append('\r'); break;
                case 'f': text.Append('\f'); break;
                case 'u' when i + 4 < value.Length
                              && ushort.TryParse(value.AsSpan(i + 1, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code):
                    text.Append((char)code);
                    i += 4;
                    break;
                default: text.Append(next); break;
            }
        }
        return text.ToString();
    }

    /// <summary>
    /// As Java writes values: backslash, separators and line breaks escaped, and anything beyond ASCII as "\uXXXX", which
    /// every server version reads the same way, whether it reads the file as Latin-1 (older ones) or as UTF-8.
    /// </summary>
    private static string Escape(string value)
    {
        var text = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            switch (c)
            {
                case '\\': text.Append("\\\\"); break;
                case ':': text.Append("\\:"); break;
                case '=': text.Append("\\="); break;
                case '\t': text.Append("\\t"); break;
                case '\n': text.Append("\\n"); break;
                case '\r': text.Append("\\r"); break;
                case '\f': text.Append("\\f"); break;
                case ' ' when i == 0: text.Append("\\ "); break; // a leading space would be dropped on reading
                default:
                    if (c is < ' ' or > '~') text.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                    else text.Append(c);
                    break;
            }
        }
        return text.ToString();
    }
}
