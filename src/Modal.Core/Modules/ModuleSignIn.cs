using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Modal.Core.Modules;

/// <summary>Which of two versions of a module is newer.</summary>
public static class ModuleVersions
{
    /// <summary>1.10.0 is newer than 1.9.2; 1.0.0 is newer than 1.0.0-beta. Anything that isn't numbers isn't newer.</summary>
    public static bool IsNewer(string candidate, string current)
    {
        static (int[] Numbers, bool Early)? Read(string text)
        {
            var parts = text.Trim().TrimStart('v', 'V').Split('+')[0].Split('-', 2);
            var numbers = parts[0].Split('.').Select(p => int.TryParse(p, System.Globalization.NumberStyles.None, null, out var n) ? n : -1).ToArray();
            return numbers.Length is 0 or > 6 || numbers.Contains(-1) ? null : (numbers.Concat(Enumerable.Repeat(0, 6 - numbers.Length)).ToArray(), parts.Length > 1);
        }
        if (Read(candidate) is not { } a || Read(current) is not { } b) return false;
        for (var i = 0; i < 6; i++)
            if (a.Numbers[i] != b.Numbers[i]) return a.Numbers[i] > b.Numbers[i];
        return b.Early && !a.Early;
    }
}

/// <summary>The last step of signing in on a module's site: the browser brings the answer back to this PC.</summary>
public static class ModuleSignIn
{
    /// <summary>
    /// The browser coming back with ?code=…&amp;state=…: anything else that knocks (another program, a page guessing at
    /// ports) is told no, and the wait goes on.
    /// </summary>
    public static async Task<string> WaitForCodeAsync(TcpListener listener, string state, CancellationToken ct)
    {
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync(ct);
            string? code = null, refused = null;
            try
            {
                using var patience = CancellationTokenSource.CreateLinkedTokenSource(ct);
                patience.CancelAfter(TimeSpan.FromSeconds(5));
                await using var stream = client.GetStream();
                var buffer = new byte[8192];
                var read = 0;
                while (read < buffer.Length && !Encoding.ASCII.GetString(buffer, 0, read).Contains("\r\n"))
                {
                    var got = await stream.ReadAsync(buffer.AsMemory(read), patience.Token);
                    if (got == 0) break;
                    read += got;
                }
                var line = Encoding.ASCII.GetString(buffer, 0, read).Split("\r\n")[0].Split(' ');
                if (line.Length == 3 && line[0] == "GET" && line[1].StartsWith("/callback?", StringComparison.Ordinal))
                {
                    var values = line[1]["/callback?".Length..].Split('&').Select(v => v.Split('=', 2)).Where(v => v.Length == 2)
                        .GroupBy(v => v[0]).ToDictionary(g => g.Key, g => Uri.UnescapeDataString(g.First()[1].Replace('+', ' ')));
                    if (values.TryGetValue("state", out var theirs) && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(theirs), Encoding.UTF8.GetBytes(state)))
                    {
                        code = values.GetValueOrDefault("code");
                        if (code is null) refused = values.GetValueOrDefault("error") ?? "no code";
                    }
                }
                var ours = code is not null || refused is not null;
                var body = $"<!doctype html><meta charset=utf-8><title>Modal</title><body style=\"font:16px system-ui;background:#0b0e13;color:#e7edf3;display:grid;place-items:center;height:90vh\"><p>{(code is not null ? "Signed in. You can go back to Modal." : ours ? "That didn't work. You can go back to Modal." : "Nothing here.")}</p>";
                var bytes = Encoding.UTF8.GetBytes(body);
                var head = $"HTTP/1.1 {(ours ? "200 OK" : "404 Not Found")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {bytes.Length}\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(head), patience.Token);
                await stream.WriteAsync(bytes, patience.Token);
            }
            catch (Exception ex) when (ex is IOException or SocketException || ex is OperationCanceledException && !ct.IsCancellationRequested)
            {
                // Went away, or said nothing: the next one
            }
            if (code is not null) return code;
            if (refused is not null) throw new ModuleException("The site didn't sign you in: " + (refused.Length > 80 ? refused[..80] : refused));
        }
    }
}
