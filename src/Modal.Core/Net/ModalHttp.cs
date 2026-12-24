using System.Net;
using System.Net.Http.Json;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using Modal.Core.Util;

namespace Modal.Core.Net;

/// <summary>The single HttpClient used by the launcher (connection pooling, decompression, user agent).</summary>
public static class ModalHttp
{
    public static string LauncherVersion { get; } =
        typeof(ModalHttp).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? "1.0.0";

    /// <summary>The version as people see it: "2.0" for 2.0.0, and "2.0.1" for a fix. (Updates and their tags need all three numbers.)</summary>
    public static string ShownVersion { get; } = Shown(LauncherVersion);

    /// <summary>"2.0.0" as "2.0"; anything else stays as it is.</summary>
    public static string Shown(string version)
        => version.EndsWith(".0", StringComparison.Ordinal) && version.Count(c => c == '.') == 2 ? version[..^2] : version;

    /// <summary>Modrinth asks API clients to send a user agent that uniquely identifies them.</summary>
    public static string UserAgent { get; } = $"ModalLauncher/{LauncherVersion}";

    public static HttpClient Client { get; } = Create();

    /// <summary>
    /// Like <see cref="Client"/>, but returns redirects instead of following them: for requests carrying a key that only
    /// one host may see (a redirect would otherwise take the key's header along to wherever it points).
    /// </summary>
    public static HttpClient NoRedirectClient { get; } = Create(allowRedirects: false);

    private static HttpClient Create(bool allowRedirects = true)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = allowRedirects,
            AutomaticDecompression = DecompressionMethods.All,
            MaxConnectionsPerServer = 24,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = TimeSpan.FromSeconds(20),
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        return client;
    }

    public static async Task<T> GetJsonAsync<T>(string url, CancellationToken ct = default)
    {
        using var response = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        await EnsureSuccessAsync(response, ct);
        var result = await response.Content.ReadFromJsonAsync<T>(ModalJson.Options, ct);
        return result ?? throw new InvalidDataException($"Empty response from {url}");
    }

    /// <summary>GET with a couple of retries for transient failures (5xx, 429, timeouts, dropped connections).</summary>
    public static Task<string> GetStringAsync(string url, CancellationToken ct = default)
        => GetWithRetriesAsync(url, (content, token) => content.ReadAsStringAsync(token), ct);

    /// <summary><see cref="GetStringAsync"/> as the exact bytes sent (for checking against a published hash).</summary>
    public static Task<byte[]> GetBytesAsync(string url, CancellationToken ct = default)
        => GetWithRetriesAsync(url, (content, token) => content.ReadAsByteArrayAsync(token), ct);

    private static async Task<T> GetWithRetriesAsync<T>(string url, Func<HttpContent, CancellationToken, Task<T>> read, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var response = await Client.GetAsync(url, ct);
                await EnsureSuccessAsync(response, ct);
                return await read(response.Content, ct);
            }
            catch (Exception ex) when (attempt < 3 && !ct.IsCancellationRequested && IsTransient(ex))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(600 * attempt), ct);
            }
        }
    }

    private static bool IsTransient(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: null } => true, // network-level failure
        HttpRequestException { StatusCode: var code } => (int)code! >= 500 || code == HttpStatusCode.TooManyRequests
                                                         || code == HttpStatusCode.RequestTimeout,
        TaskCanceledException => true, // HttpClient timeout
        IOException => true,
        _ => false,
    };

    /// <summary>
    /// Whether this PC has a way out to the internet: a connected adapter with a router (gateway). Instant, unlike a
    /// request timing out. Windows' own "network available" isn't enough: virtual adapters stay up with the cable out
    /// (a VPN's tunnel, with a 0.0.0.0 "gateway"; Hyper-V switches, with none), and requests then hang rather than fail.
    /// A hint only: something can still reach the internet without a listed gateway, so a real request has the last word.
    /// </summary>
    public static bool HasNetwork
    {
        get
        {
            try
            {
                return NetworkInterface.GetIsNetworkAvailable() && NetworkInterface.GetAllNetworkInterfaces().Any(n =>
                    n.OperationalStatus == OperationalStatus.Up
                    && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                    && n.GetIPProperties().GatewayAddresses.Any(g => !g.Address.Equals(IPAddress.Any) && !g.Address.Equals(IPAddress.IPv6Any)));
            }
            catch
            {
                return true; // can't tell: let the request decide
            }
        }
    }

    /// <summary>
    /// The name of a VPN that's connected (a tunnel adapter, or one that says it's a VPN), for telling someone who's
    /// offline to check it; null when there's none.
    /// </summary>
    public static string? ActiveVpnName()
    {
        string[] hints = { "vpn", "wireguard", "openvpn", "tap-windows", "wintun", "nordlynx", "proton", "mullvad", "tailscale", "zerotier" };
        try
        {
            var vpn = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n =>
                n.OperationalStatus == OperationalStatus.Up
                && (n.NetworkInterfaceType is NetworkInterfaceType.Ppp
                    || hints.Any(h => n.Description.Contains(h, StringComparison.OrdinalIgnoreCase)
                                      || n.Name.Contains(h, StringComparison.OrdinalIgnoreCase))));
            if (vpn is null) return null;
            // Its own name when that says what it is ("NordLynx", "ProtonVPN"); "Ethernet 3" wouldn't help anyone.
            return vpn.Name.Length <= 32 && hints.Any(h => vpn.Name.Contains(h, StringComparison.OrdinalIgnoreCase)) ? vpn.Name : "Your VPN";
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Whether a failed request means there's no internet connection, rather than an answer from the site (an error
    /// page, a rate limit). Looks through wrapping exceptions (ModPlatformException carries the original).
    /// </summary>
    public static bool IsNoConnection(Exception ex)
    {
        if (!HasNetwork) return true;
        for (var e = ex; e is not null; e = e.InnerException)
            if (e is HttpRequestException { StatusCode: null } or SocketException or TimeoutException) return true;
        return false;
    }

    /// <summary>A quick check that <paramref name="url"/>'s site answers at all (any answer counts, even an error).</summary>
    public static async Task<bool> CanReachAsync(string url, TimeSpan timeout, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            using var response = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken ct = default)
    {
        if (response.IsSuccessStatusCode) return;
        string body = "";
        try { body = await response.Content.ReadAsStringAsync(ct); } catch { /* ignore */ }
        if (body.TrimStart().StartsWith('<')) body = ""; // an HTML error page says nothing useful
        if (body.Length > 300) body = body[..300] + "…";
        throw new HttpRequestException(
            $"{(int)response.StatusCode} {response.ReasonPhrase} from {response.RequestMessage?.RequestUri?.Host}. {body}".Trim(),
            null, response.StatusCode);
    }
}
