using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Modal.Core.Instances;

namespace Modal.Core.Launch;

public enum LogLevel
{
    Info,
    Warn,
    Error,
    Debug,
}

public sealed record GameLogLine(DateTime Time, LogLevel Level, string Text);

/// <summary>
/// A running game. Parses log4j's XML console events (what Mojang's logging config emits) into
/// readable lines, passes plain output through untouched, and hides the access token if it appears.
/// </summary>
public sealed partial class GameSession
{
    private readonly Process _process;
    private readonly string _secret;
    private readonly StringBuilder _event = new();
    private readonly object _gate = new();
    private bool _inEvent;

    private readonly string? _input;
    private readonly string? _errorTag;

    /// <summary>Longest line kept from the game's output or log file; the rest of a longer one is dropped.</summary>
    private const int MaxLine = 16 * 1024;

    /// <summary>Longest log4j event kept (a mod could otherwise open one and never close it).</summary>
    private const int MaxEvent = 1024 * 1024;

    /// <param name="input">A line written to the process as it starts (the sandbox helper's launch); its input is then closed.</param>
    /// <param name="errorTag">The sandbox helper's tag for its own error lines (<see cref="GameSandbox.HelperError"/>).</param>
    internal GameSession(Instance instance, Process process, string secret, string? input = null, string? errorTag = null)
    {
        Instance = instance;
        _process = process;
        _secret = secret;
        _input = input;
        _errorTag = errorTag;
    }

    /// <summary>Ran in the game sandbox.</summary>
    public bool Sandboxed => _errorTag is not null;

    /// <summary>
    /// Why the sandbox couldn't start the game, in the helper's own words (from a line with this launch's tag, which
    /// the game never sees); null when it didn't say so.
    /// </summary>
    public string? SandboxError { get; private set; }

    public Instance Instance { get; }

    public DateTime StartedAt { get; private set; }

    /// <summary>The process that was started: the game, or what it runs in.</summary>
    internal int ProcessId => _process.Id;

    /// <summary>A line of Modal's own in the game's log.</summary>
    internal void Note(string text)
    {
        lock (_gate) EmitLocked(new GameLogLine(DateTime.Now, LogLevel.Info, "[Modal] " + text));
    }

    public bool HasExited => _process.HasExited;

    public int? ExitCode => _process.HasExited ? _process.ExitCode : null;

    /// <summary>True when the launcher stopped the game (so a non-zero exit isn't a crash).</summary>
    public bool WasKilled { get; private set; }

    private Action<GameLogLine>? _logReceived;
    private List<GameLogLine>? _backlog = new();

    /// <summary>The game's log. Lines that arrive before anyone listens are kept and handed to the first listener.</summary>
    public event Action<GameLogLine>? LogReceived
    {
        add
        {
            List<GameLogLine>? backlog;
            lock (_gate)
            {
                _logReceived += value;
                backlog = _backlog;
                _backlog = null;
                // Replay under the same gate EmitLocked uses: live lines can't overtake the backlog.
                if (backlog is not null) foreach (var line in backlog) value?.Invoke(line);
            }
        }
        remove { lock (_gate) _logReceived -= value; }
    }

    public event Action<GameSession>? Exited;

    private Task[]? _readers;

    internal void Start()
    {
        _process.Exited += (_, _) =>
        {
            // Let the readers drain before announcing the exit (not forever: a process the game started may still
            // hold its output open).
            try
            {
                SpinWait.SpinUntil(() => Volatile.Read(ref _readers) is not null, TimeSpan.FromSeconds(2));
                if (Volatile.Read(ref _readers) is { } readers) Task.WaitAll(readers, TimeSpan.FromSeconds(5));
            }
            catch { /* ignore */ }
            // ...and the log file's last lines, so they come before the exit.
            StopFollowingFile();
            try { _following?.Wait(TimeSpan.FromSeconds(2)); } catch { /* ignore */ }
            Exited?.Invoke(this);
        };

        var logFile = Path.Combine(Instance.GameDirectory, "logs", "latest.log");
        var startedUtc = DateTime.UtcNow;
        _process.Start();
        StartedAt = DateTime.Now;
        if (_input is not null)
        {
            try
            {
                _process.StandardInput.WriteLine(_input);
                _process.StandardInput.Close();
            }
            catch (IOException)
            {
                // The helper has already gone; its exit says why.
            }
        }
        Volatile.Write(ref _readers, new[]
        {
            Task.Run(() => ReadLinesAsync(_process.StandardOutput, isError: false)),
            Task.Run(() => ReadLinesAsync(_process.StandardError, isError: true)),
        });
        _following = Task.Run(() => FollowLogFileAsync(logFile, startedUtc, _follow.Token));
    }

    private Task? _following;

    /// <summary>The game's output, line by line, with each line kept to <see cref="MaxLine"/> characters.</summary>
    private async Task ReadLinesAsync(StreamReader reader, bool isError)
    {
        var buffer = new char[8192];
        var line = new StringBuilder();
        var cut = false;
        try
        {
            int read;
            while ((read = await reader.ReadAsync(buffer, 0, buffer.Length)) > 0)
            {
                for (var i = 0; i < read; i++)
                {
                    var c = buffer[i];
                    if (c == '\n') { Flush(); continue; }
                    if (line.Length < MaxLine) line.Append(c);
                    else cut = true;
                }
            }
            if (line.Length > 0) Flush();
        }
        catch
        {
            // The output closed (the game is gone); its exit says the rest.
        }

        void Flush()
        {
            var text = line.ToString().TrimEnd('\r');
            if (cut) text += " …";
            line.Clear();
            cut = false;
            // Whatever a listener does, reading goes on: a reader that stopped would leave the game blocked on a full pipe.
            try { OnLine(text, isError); } catch { /* the line is lost, not the game */ }
        }
    }

    // ------------------------------------------------------------ latest.log fallback

    /// <summary>
    /// How long the game may write its log file without a word on the console before the file is shown instead.
    /// Some mods (or modpacks' log configs) send the log only to the file, which would leave the Logs tab empty.
    /// </summary>
    private static readonly TimeSpan ConsoleGrace = TimeSpan.FromSeconds(3);

    private readonly CancellationTokenSource _follow = new();
    private int _consoleLogLines;
    private bool _fromFile;
    private GameLogLine? _lastFileLine;

    private void StopFollowingFile()
    {
        // The next pass is the last: it reads what was written just before the exit.
        try { _follow.Cancel(); } catch (ObjectDisposedException) { }
    }

    private async Task FollowLogFileAsync(string path, DateTime startedUtc, CancellationToken ct)
    {
        var pending = new List<GameLogLine>();
        DateTime? firstFileLine = null;
        var remainder = "";
        long position = 0;
        var decoder = Encoding.UTF8.GetDecoder();
        var bytes = new byte[16 * 1024];
        var chars = new char[Encoding.UTF8.GetMaxCharCount(bytes.Length)];
        FileStream? stream = null;
        try
        {
            while (true)
            {
                var stopping = ct.IsCancellationRequested;

                // Only this run's file: log4j rolls the previous one away when the game starts. It's opened for each
                // read and closed straight after, so it never stands in the way of the game writing or rolling it.
                var info = new FileInfo(path);
                // Never through a link: the game could point one at a file of Modal's.
                if (info.Exists && info.LinkTarget is null && info.LastWriteTimeUtc >= startedUtc.AddSeconds(-1))
                {
                    // Checked again once open (the game may swap the file for a link in between), and never a pipe.
                    stream = Util.SafeFiles.OpenRead(Instance.GameDirectory, path);
                }

                if (stream is not null)
                {
                    if (stream.Length < position) { position = 0; remainder = ""; decoder.Reset(); }
                    // A file growing faster than anyone could read (or a huge sparse one): skip to its last MB.
                    if (stream.Length - position > 4L * 1024 * 1024)
                    {
                        position = stream.Length - 1024 * 1024;
                        remainder = "";
                        decoder.Reset();
                    }
                    stream.Position = position;
                    int read;
                    var text = new StringBuilder(remainder);
                    while ((read = await stream.ReadAsync(bytes, CancellationToken.None)) > 0)
                    {
                        position += read;
                        var count = decoder.GetChars(bytes, 0, read, chars, 0);
                        text.Append(chars, 0, count);
                    }
                    stream.Dispose();
                    stream = null;
                    var all = text.ToString();
                    var end = all.LastIndexOf('\n');
                    remainder = end < 0 ? all : all[(end + 1)..];
                    if (remainder.Length > MaxLine) remainder = remainder[..MaxLine];
                    if (stopping && remainder.Length > 0) { all += "\n"; end = all.Length - 1; remainder = ""; }
                    if (end >= 0)
                    {
                        foreach (var raw in all[..end].Split('\n'))
                        {
                            var line = raw.TrimEnd('\r');
                            if (line.Length == 0) continue;
                            if (line.Length > MaxLine) line = line[..MaxLine] + " …";
                            firstFileLine ??= DateTime.UtcNow;
                            var parsed = ParseFileLine(line);
                            lock (_gate)
                            {
                                if (_fromFile) EmitLocked(parsed);
                                else pending.Add(parsed);
                            }
                        }
                    }
                }

                lock (_gate)
                {
                    if (!_fromFile && _consoleLogLines > 0)
                        return; // The console has it: the file would only repeat it.
                    if (!_fromFile && firstFileLine is { } first && (stopping || DateTime.UtcNow - first >= ConsoleGrace))
                    {
                        _fromFile = true;
                        foreach (var line in pending) EmitLocked(line);
                        pending.Clear();
                    }
                }

                if (stopping) return;
                try { await Task.Delay(250, ct); } catch (OperationCanceledException) { }
            }
        }
        catch
        {
            // The log file is a fallback; failing to read it never affects the game.
        }
        finally
        {
            stream?.Dispose();
        }
    }

    /// <summary>A line of latest.log: "[13:51:27] [main/INFO]: …"; lines without a header (stack traces) keep the previous level.</summary>
    private GameLogLine ParseFileLine(string text)
    {
        var header = FileLineHeader().Match(text);
        if (!header.Success)
            return new GameLogLine(DateTime.Now, _lastFileLine?.Level ?? LogLevel.Info, text);
        var level = header.Groups[1].Value switch
        {
            "WARN" => LogLevel.Warn,
            "ERROR" or "FATAL" => LogLevel.Error,
            "DEBUG" or "TRACE" => LogLevel.Debug,
            _ => LogLevel.Info,
        };
        var line = new GameLogLine(DateTime.Now, level, text);
        _lastFileLine = line;
        return line;
    }

    [GeneratedRegex(@"^\[[0-9:.]+\] \[[^\]]*/([A-Z]+)\]")]
    private static partial Regex FileLineHeader();

    public void Kill()
    {
        try
        {
            WasKilled = true;
            if (!_process.HasExited) _process.Kill(entireProcessTree: true);
        }
        catch
        {
            // already exited
        }
    }

    public Task WaitForExitAsync(CancellationToken ct = default) => _process.WaitForExitAsync(ct);

    private void OnLine(string line, bool isError)
    {
        lock (_gate)
        {
            // The sandbox helper's own error (only it knows the tag): kept for the crash popup, shown without the tag.
            if (_errorTag is not null && GameSandbox.HelperError(line, _errorTag) is { } why)
            {
                SandboxError = why;
                EmitLocked(new GameLogLine(DateTime.Now, LogLevel.Error, "[Modal sandbox] " + why));
                return;
            }

            if (!_inEvent && line.TrimStart().StartsWith("<log4j:Event", StringComparison.Ordinal))
            {
                _inEvent = true;
                _event.Clear();
            }

            if (_inEvent)
            {
                if (_event.Length > MaxEvent)
                {
                    // Never closed: show what there is and go back to plain lines.
                    _inEvent = false;
                    EmitLocked(new GameLogLine(DateTime.Now, LogLevel.Info, _event.ToString(0, MaxLine) + " …"));
                    _event.Clear();
                    return;
                }
                _event.AppendLine(line);
                if (line.Contains("</log4j:Event>", StringComparison.Ordinal))
                {
                    _inEvent = false;
                    _consoleLogLines++;
                    // Showing latest.log already (the console was silent): this would be a repeat.
                    if (!_fromFile) EmitLocked(ParseEvent(_event.ToString()));
                }
                return;
            }

            var isLogLine = FileLineHeader().IsMatch(line);
            if (isLogLine)
            {
                _consoleLogLines++;
                if (_fromFile) return;
            }

            var level = isError || line.Contains("ERROR", StringComparison.Ordinal) || line.Contains("Exception", StringComparison.Ordinal)
                ? LogLevel.Error
                : line.Contains("WARN", StringComparison.Ordinal) ? LogLevel.Warn : LogLevel.Info;
            EmitLocked(new GameLogLine(DateTime.Now, level, line));
        }
    }

    /// <summary>Hands a line on (or keeps it until there's a listener). Callers hold <see cref="_gate"/>, which keeps the order.</summary>
    private void EmitLocked(GameLogLine line)
    {
        if (_secret.Length > 8 && line.Text.Contains(_secret, StringComparison.Ordinal))
            line = line with { Text = line.Text.Replace(_secret, "••••••••") };
        if (_backlog is not null) _backlog.Add(line);
        else _logReceived?.Invoke(line);
    }

    private static GameLogLine ParseEvent(string xml)
    {
        var level = AttributeLevel().Match(xml).Groups[1].Value;
        var thread = WebUtility.HtmlDecode(AttributeThread().Match(xml).Groups[1].Value);
        var time = DateTime.Now;
        var ts = AttributeTimestamp().Match(xml);
        if (ts.Success && long.TryParse(ts.Groups[1].Value, out var ms))
            time = DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;

        var message = ExtractCData(xml, "log4j:Message");
        var throwable = ExtractCData(xml, "log4j:Throwable");

        var text = $"[{time:HH:mm:ss}] [{thread}/{level}]: {message}";
        if (!string.IsNullOrEmpty(throwable)) text += Environment.NewLine + throwable.TrimEnd();

        var parsedLevel = level switch
        {
            "WARN" => LogLevel.Warn,
            "ERROR" or "FATAL" => LogLevel.Error,
            "DEBUG" or "TRACE" => LogLevel.Debug,
            _ => LogLevel.Info,
        };
        return new GameLogLine(time, parsedLevel, text);
    }

    private static string ExtractCData(string xml, string tag)
    {
        var open = xml.IndexOf("<" + tag + ">", StringComparison.Ordinal);
        if (open < 0) return "";
        var start = open + tag.Length + 2;
        var close = xml.IndexOf("</" + tag + ">", start, StringComparison.Ordinal);
        if (close < 0) return "";
        var content = xml[start..close];
        if (content.StartsWith("<![CDATA[", StringComparison.Ordinal))
            content = content["<![CDATA[".Length..];
        if (content.EndsWith("]]>", StringComparison.Ordinal))
            content = content[..^3];
        return content.Trim('\r', '\n');
    }

    [GeneratedRegex("level=\"([A-Z]+)\"")]
    private static partial Regex AttributeLevel();

    [GeneratedRegex("thread=\"([^\"]*)\"")]
    private static partial Regex AttributeThread();

    [GeneratedRegex("timestamp=\"(\\d+)\"")]
    private static partial Regex AttributeTimestamp();
}
