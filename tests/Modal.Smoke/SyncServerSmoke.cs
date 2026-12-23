using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Modal.Core.Sharing;

namespace Modal.Smoke;

/// <summary>
/// The sync server (sync/) as it really runs, against the launcher's side of it: start it with "npm run dev" in sync/,
/// then "sync-server http://127.0.0.1:8787". It takes a few minutes, as the limits are for a minute each. What needs
/// another clock, or a full database, is in sync/test.
/// </summary>
internal static class SyncServerSmoke
{
    public static async Task<int> RunAsync(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var where) || !where.IsLoopback)
        {
            Console.WriteLine("Only against a server on this PC: this writes to it.");
            return 1;
        }
        address = address.TrimEnd('/');
        var failures = 0;
        void Check(bool ok, string what) { Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {what}"); if (!ok) failures++; }
        async Task<string?> Fails(Func<Task> what) { try { await what(); return null; } catch (ShareException ex) { return ex.Message; } }
        using var http = ShareClient.CreateHttp();
        var client = new ShareClient(http, address);
        string Place(ShareKeys k) => $"{address}/v2/{Convert.ToHexString(k.Owner).ToLowerInvariant()}";
        long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        async Task<(int Status, byte[] Body)> Send(HttpMethod method, string url, byte[]? body = null, string type = "application/octet-stream")
        {
            using var request = new HttpRequestMessage(method, url);
            if (body is not null) request.Content = new ByteArrayContent(body) { Headers = { ContentType = MediaTypeHeaderValue.Parse(type) } };
            using var response = await http.SendAsync(request);
            return ((int)response.StatusCode, await response.Content.ReadAsByteArrayAsync());
        }
        // (10 changes a minute is all it takes from one address, and this makes more: it waits its turn)
        async Task<int> Put(ShareKeys at, byte[] box, string type = "application/octet-stream")
        {
            for (; ; await Task.Delay(5000))
                if ((await Send(HttpMethod.Put, Place(at), box, type)).Status is var status and not 429) return status;
        }
        async Task<string?> Turn(Func<Task> what)
        {
            for (; ; await Task.Delay(5000))
                if (await Fails(what) is var said && said?.Contains("short break") != true) return said;
        }

        var keys = ShareKeys.Create();
        Check(await client.ReadAsync(keys.Code, 0) is { Gone: true, Stopped: false }, "a code nobody used: nothing there");
        Check(await Turn(() => client.PublishAsync(keys, ShareSmoke.List("one"))) is null, "shared");
        var first = await client.ReadAsync(keys.Code, 0);
        Check(first.List is { Note: "one", Mods.Count: 2 } && first.Rev == keys.Rev, "it comes back with the code");
        Check(await client.ReadAsync(keys.Code, first.Rev) is { List: null, Gone: false }, "nothing newer: it says so");
        var old = (await Send(HttpMethod.Get, Place(keys) + "?after=0")).Body;
        Check(await Turn(() => client.PublishAsync(keys, ShareSmoke.List("two", 500))) is null, "a change, with 500 mods");
        var second = await client.ReadAsync(keys.Code, first.Rev);
        Check(second.List is { Note: "two", Mods.Count: 500 }, "arrives");

        var thief = ShareKeys.Create();
        var json = ShareJson.Write(ShareSmoke.List("evil"));
        Check(await Put(keys, ShareBox.Seal(thief, Now(), json)) == 403, "somebody else's box can't go there");
        var forged = ShareBox.Seal(thief, Now(), json);
        keys.Public.CopyTo(forged, 9);
        Check(await Put(keys, forged) == 403, "nor with the owner's key named and another's signature");
        var renumbered = old.ToArray();
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(renumbered.AsSpan(1), Now());
        Check(await Put(keys, renumbered) == 403, "nor can a friend with the code give an old one a new number");
        Check(await Put(keys, old) == 409, "an old one again isn't newer");
        Check(await Put(keys, ShareBox.Seal(keys, Now() - 2 * ShareBox.Leeway, json)) == 422, "one from days ago isn't taken");
        Check(await Put(keys, [1, 2, 3]) == 400 && await Put(keys, old, "text/plain") == 415, "no box, or not said to be bytes");
        try { Check(await Put(keys, new byte[200_000]) == 413, "too much"); }
        catch (HttpRequestException) { Check(true, "too much: it hangs up"); }
        Check((await Send(HttpMethod.Get, address + "/")).Status == 404 && (await Send(HttpMethod.Get, address + "/v1/" + new string('0', 32))).Status == 404
            && (await Send(HttpMethod.Get, Place(keys) + "?after=x")).Status == 400 && (await Send(HttpMethod.Delete, Place(keys))).Status == 405, "anything else isn't there");
        using (var response = await http.GetAsync(Place(keys)))
            Check(response.Headers.CacheControl?.NoStore == true && response.Headers.Contains("Strict-Transport-Security") && response.Headers.Contains("Content-Security-Policy") && !response.Headers.Contains("Set-Cookie")
                && !response.Headers.Contains("Access-Control-Allow-Origin"), "its headers");
        Check((await client.ReadAsync(keys.Code, 0)).List?.Note == "two", "after all that it's as it was");

        // Several at once: the highest number stays
        var now = Now();
        var many = Enumerable.Range(1, 6).OrderBy(_ => RandomNumberGenerator.GetInt32(100)).Select(n => ShareBox.Seal(keys, now + n, ShareJson.Write(ShareSmoke.List($"at once {n}"))));
        await Task.WhenAll(many.Select(b => Put(keys, b)));
        Check((await client.ReadAsync(keys.Code, 0)).List?.Note == "at once 6", "of several at once, the newest stays");

        // This PC's clock was ahead when it shared, and has been put right
        var ahead = ShareKeys.Create();
        Check(await Put(ahead, ShareBox.Seal(ahead, Now() + 3_600_000, json)) == 200, "a clock an hour ahead is fine");
        Check(await Turn(() => client.PublishAsync(ahead, ShareSmoke.List("right again"))) is null && (await client.ReadAsync(ahead.Code, 0)).List?.Note == "right again", "and catches up once it's right");

        Check(await Turn(() => client.StopAsync(keys)) is null && await client.ReadAsync(keys.Code, second.Rev) is { Gone: true, Stopped: true }, "stopped: gone, by its owner's word");
        Check((await Send(HttpMethod.Get, Place(keys))).Body.Length == 137, "nothing of the list is left there");
        Check(await Put(keys, old) == 410 && await Put(keys, ShareBox.Seal(keys, Now() + 60_000, json)) == 410, "and nothing brings it back");
        var again = ShareKeys.Create();
        Check(await Turn(() => client.PublishAsync(again, ShareSmoke.List("only for some"))) is null && again.Code != keys.Code && await client.ReadAsync(keys.Code, 0) is { Gone: true } && (await client.ReadAsync(again.Code, 0)).List is not null, "a new code: the old one still opens nothing");

        var clock = Stopwatch.StartNew();
        var busy = 0;
        for (var n = 0; n < 130; n++) if ((await Send(HttpMethod.Get, Place(again) + "?after=0")).Status == 429) busy++;
        Check(busy > 0, $"more than 120 looks in a minute: a break ({busy} of 130 refused, {clock.ElapsedMilliseconds / 130} ms each)");
        Check((await Fails(() => client.ReadAsync(again.Code, 0)))?.Contains("short break") == true, "which Modal says");
        Console.WriteLine(failures == 0 ? "sync-server: all checks passed" : $"sync-server: {failures} FAILED");
        return failures == 0 ? 0 : 1;
    }
}
