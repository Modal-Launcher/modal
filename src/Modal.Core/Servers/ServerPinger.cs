using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Modal.Core.Servers;

/// <summary>What a server reports in the multiplayer list.</summary>
public sealed record ServerStatus(
    string VersionName,
    int Protocol,
    int PlayersOnline,
    int PlayersMax,
    string Motd,
    byte[]? Favicon,
    int LatencyMs);

/// <summary>
/// Queries a Java Edition server the same way the multiplayer screen does (Server List Ping, 1.7+).
/// </summary>
public static partial class ServerPinger
{
    public const int DefaultPort = 25565;

    public static (string Host, int Port) ParseAddress(string address)
    {
        address = address.Trim();
        // IPv6: "[2001:db8::1]:25565" or "[2001:db8::1]"; a bare one ("2001:db8::1") has no port (its colons are its own)
        if (address.StartsWith('[') && address.IndexOf(']') is var close and > 0)
        {
            var host = address[1..close];
            var rest = address[(close + 1)..];
            return rest.StartsWith(':') && int.TryParse(rest[1..], out var v6Port) ? (host, v6Port) : (host, DefaultPort);
        }
        if (address.Count(c => c == ':') > 1) return (address, DefaultPort);
        var colon = address.LastIndexOf(':');
        if (colon > 0 && int.TryParse(address[(colon + 1)..], out var port))
            return (address[..colon], port);
        return (address, DefaultPort);
    }

    /// <summary>Whether the address as typed names its port (then no SRV record is looked up).</summary>
    private static bool HasExplicitPort(string address)
    {
        address = address.Trim();
        if (address.StartsWith('[')) return address.IndexOf(']') is var close and > 0 && address.Length > close + 1 && address[close + 1] == ':';
        return address.Count(c => c == ':') == 1 && address.LastIndexOf(':') > 0;
    }

    /// <summary>
    /// Where to connect for an address as typed: its own host and port, or (with no port given) wherever its SRV
    /// record points, as the game does.
    /// </summary>
    public static (string Host, int Port) Locate(string address)
    {
        var (host, port) = ParseAddress(address);
        var explicitPort = HasExplicitPort(address);
        if (!explicitPort && SrvLookup.Resolve(host) is { } srv) return srv;
        return (host, port);
    }

    public static Task<ServerStatus> PingAsync(string address, CancellationToken ct = default)
    {
        var (host, port) = Locate(address);
        return PingAsync(host, port, null, ct);
    }

    /// <summary>
    /// Pings a server already located (<see cref="Locate"/>) at <paramref name="addresses"/> and nowhere else: whoever
    /// checked them knows the name isn't looked up again, which could answer with another address by now.
    /// </summary>
    public static async Task<ServerStatus> PingAsync(string host, int port, IPAddress[]? addresses, CancellationToken ct = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(6));
        var token = timeout.Token;

        using var client = new TcpClient { NoDelay = true };
        if (addresses is null) await client.ConnectAsync(host, port, token);
        else await client.ConnectAsync(addresses, port, token);
        var stream = client.GetStream();

        // Handshake (next state 1 = status), then the status request.
        var handshake = new MemoryStream();
        WriteVarInt(handshake, 0x00);
        WriteVarInt(handshake, -1); // protocol: "whatever you speak"
        WriteString(handshake, host);
        handshake.WriteByte((byte)(port >> 8));
        handshake.WriteByte((byte)port);
        WriteVarInt(handshake, 1);
        await SendPacketAsync(stream, handshake.ToArray(), token);
        await SendPacketAsync(stream, new byte[] { 0x00 }, token);

        var response = await ReadPacketAsync(stream, token);
        using var body = new MemoryStream(response);
        if (ReadVarInt(body) != 0x00) throw new InvalidDataException("Unexpected status response.");
        var json = JsonNode.Parse(ReadString(body)) ?? throw new InvalidDataException("Empty status response.");

        // Ping/pong for latency.
        var ping = new byte[9];
        ping[0] = 0x01;
        BinaryPrimitives.WriteInt64BigEndian(ping.AsSpan(1), Environment.TickCount64);
        var watch = Stopwatch.StartNew();
        var latency = -1;
        try
        {
            await SendPacketAsync(stream, ping, token);
            await ReadPacketAsync(stream, token);
            latency = (int)watch.ElapsedMilliseconds;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Some proxies close the connection instead of answering the ping; the status still counts.
        }

        byte[]? favicon = null;
        if (json["favicon"]?.GetValue<string>() is { } data && data.IndexOf("base64,", StringComparison.Ordinal) is var i and >= 0)
        {
            try { favicon = Convert.FromBase64String(data[(i + 7)..].Replace("\n", "")); } catch (FormatException) { }
        }

        return new ServerStatus(
            StripFormatting(json["version"]?["name"]?.GetValue<string>() ?? ""),
            json["version"]?["protocol"]?.GetValue<int>() ?? 0,
            json["players"]?["online"]?.GetValue<int>() ?? 0,
            json["players"]?["max"]?.GetValue<int>() ?? 0,
            DescriptionText(json["description"]),
            favicon,
            latency);
    }

    /// <summary>Flattens a chat component (or legacy string) into plain text without § colour codes.</summary>
    public static string DescriptionText(JsonNode? node)
    {
        var sb = new StringBuilder();
        void Append(JsonNode? n)
        {
            switch (n)
            {
                case null: return;
                case JsonValue v when v.TryGetValue<string>(out var s): sb.Append(s); return;
                case JsonArray a: foreach (var item in a) Append(item); return;
                case JsonObject o:
                    Append(o["text"]);
                    Append(o["extra"]);
                    return;
            }
        }
        Append(node);
        var lines = StripFormatting(sb.ToString()).Split('\n').Select(l => Spaces().Replace(l, " ").Trim()).Where(l => l.Length > 0);
        return string.Join("\n", lines);
    }

    public static string StripFormatting(string text) => Formatting().Replace(text, "");

    [GeneratedRegex("§.", RegexOptions.Singleline)]
    private static partial Regex Formatting();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex Spaces();

    // ------------------------------------------------------------------ framing

    private static async Task SendPacketAsync(NetworkStream stream, byte[] payload, CancellationToken ct)
    {
        var framed = new MemoryStream();
        WriteVarInt(framed, payload.Length);
        framed.Write(payload);
        await stream.WriteAsync(framed.ToArray(), ct);
    }

    private static async Task<byte[]> ReadPacketAsync(NetworkStream stream, CancellationToken ct)
    {
        var length = 0;
        for (var shift = 0; ; shift += 7)
        {
            var b = new byte[1];
            await stream.ReadExactlyAsync(b, ct);
            length |= (b[0] & 0x7F) << shift;
            if ((b[0] & 0x80) == 0) break;
            if (shift > 28) throw new InvalidDataException("Packet length is too long.");
        }
        if (length is <= 0 or > 4 * 1024 * 1024) throw new InvalidDataException("Unexpected packet size.");
        var buffer = new byte[length];
        await stream.ReadExactlyAsync(buffer, ct);
        return buffer;
    }

    private static void WriteVarInt(Stream s, int value)
    {
        var v = (uint)value;
        while (v >= 0x80)
        {
            s.WriteByte((byte)(v | 0x80));
            v >>= 7;
        }
        s.WriteByte((byte)v);
    }

    private static int ReadVarInt(Stream s)
    {
        var result = 0;
        for (var shift = 0; shift < 35; shift += 7)
        {
            var b = s.ReadByte();
            if (b < 0) throw new EndOfStreamException();
            result |= (b & 0x7F) << shift;
            if ((b & 0x80) == 0) return result;
        }
        throw new InvalidDataException("VarInt is too long.");
    }

    private static void WriteString(Stream s, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        WriteVarInt(s, bytes.Length);
        s.Write(bytes);
    }

    private static string ReadString(Stream s)
    {
        // The server says how long; it can't be more than what's left of its packet (or less than nothing).
        var length = ReadVarInt(s);
        if (length < 0 || length > s.Length - s.Position) throw new InvalidDataException("Unexpected string length.");
        var bytes = new byte[length];
        s.ReadExactly(bytes);
        return Encoding.UTF8.GetString(bytes);
    }
}
