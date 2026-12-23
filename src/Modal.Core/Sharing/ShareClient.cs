using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace Modal.Core.Sharing;

/// <summary>
/// What came back for a code: a newer list, nothing newer (<see cref="List"/> null), or that there's none anymore
/// (<see cref="Gone"/>). <see cref="Rev"/> is the newest number seen: keep it, and ask with it next time.
/// </summary>
public sealed record ShareAnswer(long Rev, SharedList? List, bool Gone)
{
    /// <summary>
    /// With <see cref="Gone"/>: its owner said so, with their signature, so it won't come back. Without it, the server
    /// only has nothing for the code: nobody looked at it for half a year, or the server lost it, or isn't honest.
    /// </summary>
    public bool Stopped { get; init; }
}

/// <summary>
/// Modal's sync server (its code is in the repository's sync folder). It keeps sealed lists by name and knows nobody. It
/// isn't trusted either: at worst it can say nothing, or nothing new.
/// </summary>
public sealed class ShareClient
{
    public const string Address = "https://sync.modallauncher.com";
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private readonly HttpClient _http;
    private readonly string _address;

    /// <param name="http">One that doesn't follow redirects: <see cref="CreateHttp"/>'s, for one.</param>
    /// <param name="address">https, except for a server on this PC (a test).</param>
    public ShareClient(HttpClient http, string address = Address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))
            throw new ArgumentException("The sync server's address has to be https.", nameof(address));
        (_http, _address) = (http, uri.GetLeftPart(UriPartial.Authority));
    }

    /// <summary>For this server only: no redirects, no cookies (they'd tell one player's looks from another's), nothing unpacked.</summary>
    public static HttpClient CreateHttp()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            MaxResponseHeadersLength = 32,
        }) { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ModalLauncher");
        return client;
    }

    /// <summary>
    /// Shares the list, or its newer version; the code stays the same. Keep the keys before the first time (so a lost
    /// answer doesn't mean another code) and after each.
    /// </summary>
    public async Task PublishAsync(ShareKeys keys, SharedList list, CancellationToken ct = default)
    {
        var json = ShareJson.Write(list);
        await keys.Gate.WaitAsync(ct);
        try
        {
            if (keys.Stopped) throw Ended();
            if (await PutAsync(keys, json, ct) is HttpStatusCode.Gone)
            {
                keys.Stopped = true;
                throw Ended();
            }
        }
        finally
        {
            keys.Gate.Release();
        }
    }

    /// <summary>
    /// Takes the list back, for good: the server only keeps that it's over, and the code never works again. If this
    /// throws, the list is still there: keep the keys and try again later.
    /// </summary>
    public async Task StopAsync(ShareKeys keys, CancellationToken ct = default)
    {
        await keys.Gate.WaitAsync(ct);
        try
        {
            if (!keys.Stopped && keys.MaybeSent) await PutAsync(keys, null, ct); // (gone already is fine too)
            keys.Stopped = true;
        }
        finally
        {
            keys.Gate.Release();
        }
    }

    /// <summary>What's behind a code, when it's newer than <paramref name="after"/>, the highest number seen for it.</summary>
    public async Task<ShareAnswer> ReadAsync(string code, long after, CancellationToken ct = default)
    {
        code = code.Trim();
        if (ShareCode.Read(code) is not var (owner, secret))
            throw new ShareException(ShareCode.IsNewer(code) ? "That code was made by a newer Modal. Update Modal, then try again." : "That code isn't whole. Copy your friend's message again, all of it.");
        after = Math.Clamp(after, 0, ShareBox.LastRev);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{Place(owner)}?after={after.ToString(CultureInfo.InvariantCulture)}");
        var (status, body) = await SendAsync(request, ct);
        if (status is HttpStatusCode.NoContent) return new ShareAnswer(after, null, false);
        if (status is HttpStatusCode.NotFound) return new ShareAnswer(after, null, true);
        if (status is not HttpStatusCode.OK) throw Failed(status, body);
        var answer = ShareBox.Open(owner, secret, body);
        return answer.Rev > after ? answer : new ShareAnswer(after, null, false); // (an old one, given again)
    }

    private string Place(byte[] owner) => $"{_address}/v2/{Convert.ToHexString(owner).ToLowerInvariant()}";

    /// <summary>OK, or Gone when it was stopped before. Anything else is thrown.</summary>
    private async Task<HttpStatusCode> PutAsync(ShareKeys keys, byte[]? json, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var rev = keys.NextRev(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            var box = ShareBox.Seal(keys, rev, json);
            ShareBox.Open(keys.Owner, keys.Secret, box); // what friends couldn't open is never sent
            using var request = new HttpRequestMessage(HttpMethod.Put, Place(keys.Owner)) { Content = new ByteArrayContent(box) };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            var (status, body) = await SendAsync(request, ct);
            if (status is HttpStatusCode.OK or HttpStatusCode.Gone) return status;
            // The server has a later one: this PC's clock was ahead and has been put right. (NextRev goes no further than
            // that, or a server could use up the numbers.)
            if (status is HttpStatusCode.Conflict && attempt == 0 && long.TryParse(Encoding.ASCII.GetString(body), NumberStyles.None, CultureInfo.InvariantCulture, out var theirs)
                && theirs >= rev)
            {
                keys.CatchUp(theirs);
                continue;
            }
            throw Failed(status, body);
        }
    }

    private async Task<(HttpStatusCode, byte[])> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Wait);
        var asked = request.RequestUri;
        try
        {
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if (response.RequestMessage?.RequestUri != asked) throw Failed(HttpStatusCode.BadGateway, []); // sent on to somewhere else
            var bytes = new byte[ShareBox.MaxBytes + 1];
            await using var stream = await response.Content.ReadAsStreamAsync(limit.Token);
            var length = await stream.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, limit.Token);
            return length == bytes.Length ? throw Failed(HttpStatusCode.BadGateway, []) : (response.StatusCode, bytes[..length]);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new ShareException("The sync server can't be reached. Check your internet connection, or try again later.");
        }
    }

    private static ShareException Ended() => new("This list isn't shared anymore. Share the instance again to get a new code.");

    private static ShareException Failed(HttpStatusCode status, byte[] body) => new(status switch
    {
        HttpStatusCode.TooManyRequests when body.AsSpan().SequenceEqual("day"u8) => "Too many new lists were shared from your internet connection today. Try again tomorrow.",
        HttpStatusCode.TooManyRequests => "The sync server asked for a short break. Try again in a minute.",
        HttpStatusCode.UnprocessableEntity => "Your PC's clock is wrong. Set the right date and time, then try again.",
        HttpStatusCode.InsufficientStorage => "The sync server is full right now. Try again later.",
        _ => "The sync server has a problem right now. Try again later.",
    });
}
