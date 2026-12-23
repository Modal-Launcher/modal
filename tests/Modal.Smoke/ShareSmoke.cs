using System.Net;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Modal.Core.Loaders;
using Modal.Core.Mods;
using Modal.Core.Sharing;

namespace Modal.Smoke;

/// <summary>Sharing a list of mods, against somebody who tries: the box, the code, the list, the client and the kept keys. No network needed.</summary>
internal static class ShareSmoke
{
    private static int _failures;

    private static void Check(bool ok, string what)
    {
        Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {what}");
        if (!ok) _failures++;
    }

    /// <summary>What the player would be told; null when it worked. Any other exception is a failure of its own.</summary>
    private static string? Fails(Action what)
    {
        try { what(); return null; }
        catch (ShareException ex) { return ex.Message; }
    }

    private static async Task<string?> FailsAsync(Func<Task> what)
    {
        try { await what(); return null; }
        catch (ShareException ex) { return ex.Message; }
    }

    internal static SharedList List(string note = "", int mods = 2) => new("Test pack", "Alex", "1.21.1", LoaderType.Fabric, "0.16.9", default, note,
        [new(ModSource.CurseForge, "238222", "5846880"), .. Enumerable.Range(0, mods - 1).Select(n => new SharedMod(ModSource.Modrinth, $"AANo{n:0000}", "mc12101x"))],
        [new("My mod", "1.0", "mymod")]);

    private static ShareAnswer Open(ShareKeys keys, byte[] box) => ShareBox.Open(keys.Owner, keys.Secret, box);

    private static string VectorFile([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "sync", "test", "vectors.json");

    public static async Task<int> RunAsync()
    {
        _failures = 0;
        Vectors();
        Boxes();
        Codes();
        Lists();
        await ClientAsync();
        KeptKeys();
        Fuzz();
        return _failures;
    }

    /// <summary>Makes the launcher's fixed example anew ("share vectors"); only for when the format changes.</summary>
    public static void WriteVectors()
    {
        var keys = ShareKeys.Create();
        const long rev = 1700000000000;
        var json = ShareJson.Write(List("Zażółć 🎮"));
        var all = File.Exists(VectorFile()) ? JsonNode.Parse(File.ReadAllText(VectorFile()))!.AsObject() : [];
        all["launcher"] = new JsonObject
        {
            ["code"] = keys.Code, ["id"] = Convert.ToHexString(keys.Owner).ToLowerInvariant(), ["rev"] = rev, ["json"] = Encoding.UTF8.GetString(json),
            ["box"] = Convert.ToBase64String(ShareBox.Seal(keys, rev, json)), ["stop"] = Convert.ToBase64String(ShareBox.Seal(keys, rev + 1, null)),
        };
        File.WriteAllText(VectorFile(), all.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
    }

    private static void Vectors()
    {
        Console.WriteLine("Fixed examples (sync/test/vectors.json)");
        var all = JsonNode.Parse(File.ReadAllText(VectorFile()))!.AsObject();
        Check(all.Count == 2, "one made by each side");
        foreach (var (name, v) in all)
        {
            var (code, rev) = ((string)v!["code"]!, (long)v["rev"]!);
            var (owner, secret) = ShareCode.Read(code) ?? throw new InvalidOperationException("The example's code can't be read.");
            Check(Convert.ToHexString(owner).ToLowerInvariant() == (string)v["id"]! && ShareCode.Write(owner, secret) == code, $"{name}: its code");
            var answer = ShareBox.Open(owner, secret, Convert.FromBase64String((string)v["box"]!));
            var said = JsonNode.Parse((string)v["json"]!)!;
            Check(answer.Rev == rev && answer.List!.Time.ToUnixTimeMilliseconds() == rev && answer.List.Mods.Count == said["mods"]!.AsArray().Count
                && answer.List.Name == (string)said["name"]! && answer.List.Note == (string)said["note"]! && answer.List.Loader.ToString() == (string)said["loader"]!, $"{name}: its list");
            Check(ShareBox.Open(owner, secret, Convert.FromBase64String((string)v["stop"]!)) is { List: null, Gone: true, Stopped: true } stop && stop.Rev == rev + 1, $"{name}: its end");
        }
    }

    private static void Boxes()
    {
        Console.WriteLine("Boxes");
        var (keys, other) = (ShareKeys.Create(), ShareKeys.Create());
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var json = ShareJson.Write(List());
        var box = ShareBox.Seal(keys, now, json);
        Check(Open(keys, box) is { Gone: false, Stopped: false, List.Mods.Count: 2 } a && a.Rev == now, "opens with the code");
        Check(!Encoding.Latin1.GetString(box).Contains("AANo") && !ShareBox.Seal(keys, now, json).AsSpan().SequenceEqual(box), "sealed, and never the same twice");

        var survived = 0;
        for (var at = 0; at < box.Length; at++)
        {
            var bad = box.ToArray();
            bad[at] ^= (byte)(1 << at % 8);
            if (Fails(() => Open(keys, bad)) is null) survived++;
        }
        Check(survived == 0, $"not with any of its {box.Length} bytes changed");
        Check(Enumerable.Range(0, box.Length).Where(n => n < 200 || n % 50 == 0).All(n => Fails(() => Open(keys, box[..n])) is not null) && Fails(() => Open(keys, [.. box, 0])) is not null, "nor cut, nor with something behind it");
        Check(Fails(() => Open(other, box)) is not null, "nor with another code");
        Check(Fails(() => ShareBox.Open(keys.Owner, other.Secret, box)) is not null, "nor with another secret");
        Check(Fails(() => Open(keys, ShareBox.Seal(other, now, json))) is not null, "another's box in its place is refused");

        // A friend who has the code, and the server's help: everything right but the key it's signed with
        byte[] head = [box[0], .. box[1..9], .. other.Public];
        var data = new byte[12 + 4096 + 16];
        var plain = Enumerable.Repeat((byte)' ', 4096).ToArray();
        json.CopyTo(plain, 0);
        using (var aes = new AesGcm(HKDF.DeriveKey(HashAlgorithmName.SHA256, keys.Secret, 32, keys.Owner, ShareBox.Label("key")), 16))
            aes.Encrypt(data.AsSpan(0, 12), plain, data.AsSpan(12, 4096), data.AsSpan(12 + 4096), [.. ShareBox.Label("sealed"), .. head]);
        byte[] whole = [.. head, .. data];
        Check(Fails(() => Open(keys, [.. whole, .. other.Sign([.. ShareBox.Label("signed"), .. whole])])) is not null, "a friend with the code can't make a list for it");
        Check(Fails(() => Open(keys, ShareBox.Seal(other, now + 9, null))) is not null, "nor say that it's over");

        // Put together from good parts
        var later = ShareBox.Seal(keys, now + 1, ShareJson.Write(List("later")));
        Check(Fails(() => Open(keys, [.. later[..73], .. box[73..^64], .. later[^64..]])) is not null, "data of one version in another");
        Check(Fails(() => Open(keys, [.. later[..73], .. box[73..]])) is not null, "the number of one version on another");
        Check(Fails(() => Open(keys, [.. box[..73], .. box[^64..]])) is not null, "a list cut down to an end nobody signed");
        byte[] resigned = box[..^64];
        Check(Fails(() => Open(keys, [.. resigned, .. other.Sign([.. ShareBox.Label("signed"), .. resigned])])) is not null, "signed by somebody else");
        Check(Fails(() => Open(keys, [.. resigned, .. keys.Sign(resigned)])) is not null, "signed by its owner, for something else");
        // Signed by its owner, but sealed for another number: the data has to belong to it by itself too
        byte[] moved = [.. later[..73], .. box[73..^64]];
        Check(Fails(() => Open(keys, [.. moved, .. keys.Sign([.. ShareBox.Label("signed"), .. moved])])) is not null, "sealed for another number");
        foreach (var rev in new[] { 0, -1, long.MinValue, long.MaxValue })
            Check(Fails(() => Open(keys, ShareBox.Seal(keys, rev, json))) is not null, $"number {rev}");

        // Keys that aren't on the curve, or not in range, in a code made for them
        var p = Convert.FromHexString("FFFFFFFF00000001000000000000000000000000FFFFFFFFFFFFFFFFFFFFFFFF");
        foreach (var (key, what) in new[] { (new byte[64], "0, 0"), (Enumerable.Repeat((byte)255, 64).ToArray(), "too big"), ([.. p, .. p], "p, p"), ([.. keys.Public[32..], .. keys.Public[..32]], "x and y swapped") })
        {
            byte[] bad = [.. box[..9], .. key, .. box[73..]];
            Check(Fails(() => ShareBox.Open(ShareBox.OwnerOf(key), keys.Secret, bad)) is not null, $"a public key that isn't one ({what})");
        }

        var n = BigInteger.Parse("0FFFFFFFF00000000FFFFFFFFFFFFFFFFBCE6FAADA7179E84F3B9CAC2FC632551", System.Globalization.NumberStyles.HexNumber);
        byte[] Bytes(BigInteger v) { var b = v.ToByteArray(isUnsigned: true, isBigEndian: true); return [.. new byte[32 - b.Length], .. b]; }
        var s = new BigInteger(box.AsSpan(^32..), isUnsigned: true, isBigEndian: true);
        Check(Fails(() => Open(keys, [.. box[..^64], .. new byte[64]])) is not null && Fails(() => Open(keys, [.. box[..^64], .. Bytes(n), .. Bytes(n)])) is not null
            && Fails(() => Open(keys, [.. box[..^32], .. new byte[32]])) is not null, "signatures of nothing, and out of range");
        var der = Der(box[^64..]);
        Check(Fails(() => Open(keys, [.. box[..^64], .. der])) is not null, "a signature written the other way (DER)");
        Check(Open(keys, [.. box[..^32], .. Bytes(n - s)]).Rev == now, "the signature's twin (n - s) is the same list and number, so it gives nobody anything");

        Check(new[] { 1, 40, 100 }.Select(m => ShareBox.Seal(keys, now, ShareJson.Write(List(mods: m))).Length).Distinct().Count() == 1, "1, 40 and 100 mods look the same from outside");
        var most = ShareBox.Seal(keys, now, ShareJson.Write(List(mods: SharedList.MostMods)));
        Check(most.Length <= 16384 + 165 && Open(keys, most).List!.Mods.Count == SharedList.MostMods, $"{SharedList.MostMods} mods fit ({most.Length / 1024} KB)");
        Check(Fails(() => ShareBox.Seal(keys, now, new byte[ShareBox.Largest + 1]))?.Contains("too long") == true, "more than 32 KB is refused before it's sent");

        static byte[] Der(byte[] sig)
        {
            var writer = new System.Formats.Asn1.AsnWriter(System.Formats.Asn1.AsnEncodingRules.DER);
            using (writer.PushSequence())
            {
                writer.WriteInteger(new BigInteger(sig.AsSpan(0, 32), isUnsigned: true, isBigEndian: true));
                writer.WriteInteger(new BigInteger(sig.AsSpan(32), isUnsigned: true, isBigEndian: true));
            }
            return writer.Encode();
        }
    }

    private static void Codes()
    {
        Console.WriteLine("Codes");
        var keys = Enumerable.Range(0, 20).Select(_ => ShareKeys.Create()).ToList();
        var code = keys[0].Code;
        Check(keys.All(k => k.Code.Length == 60 && k.Code.All(char.IsAsciiLetterOrDigit) && ShareCode.Read(k.Code) is var (o, s) && o.AsSpan().SequenceEqual(k.Owner) && s.AsSpan().SequenceEqual(k.Secret)), "60 letters and digits, there and back");
        Check(ShareCode.Read(ShareCode.Write(new byte[20], new byte[16])) is var (o0, s0) && o0.All(b => b == 0) && s0.All(b => b == 0), "one that starts with zeros too");
        foreach (var text in new[] { code, $"  {code}\r\n", $"Play with my mods!\nCopy this: {code}.", $"modal://mods/{code}", $"https://modallauncher.com/join#{code}", $"<modal://mods/{code}?x=1>", $"**{code}**", $"`{code}`", $"MODAL1abc and then {code}" })
            Check(ShareCode.Find(text) == code && !ShareCode.LooksCut(text), $"found in \"{text.Replace(code, "<code>").Replace("\n", " ").Trim()}\"");
        foreach (var text in new[] { null, "", "hello", "MODAL", "MODAL1", "MODAL1 is great", code[6..], "x" + code, new string('a', 1_000_000) })
            Check(ShareCode.Find(text) is null && !ShareCode.LooksCut(text), $"nothing in \"{(text?.Length > 40 ? text[..12] + "…" : text)}\"");
        foreach (var text in new[] { code[..^1], code[..20], code + "a", $"Copy: {code[..30]}\n{code[30..]}", code[..30] + (code[30] == 'a' ? 'b' : 'a') + code[31..], "MODAL1" + new string('z', 54) })
            Check(ShareCode.Find(text) is null && ShareCode.LooksCut(text), "cut or mistyped, and it says so");
        var typos = Enumerable.Range(6, 54).Count(i => ShareCode.Find(code[..i] + (code[i] == '0' ? '1' : '0') + code[(i + 1)..]) is not null);
        Check(typos == 0, "a wrong letter is noticed, wherever it is");
        Check(ShareCode.Find(code.Replace("MODAL1", "MODAL2")) is not null, "a newer Modal's code is found, to say what to do");
    }

    private static void Lists()
    {
        Console.WriteLine("Lists");
        SharedList Back(SharedList list) => ShareJson.Read(ShareJson.Write(list), DateTimeOffset.UtcNow);
        SharedList Read(string json) => ShareJson.Read(Encoding.UTF8.GetBytes(json), DateTimeOffset.UtcNow);
        var list = Back(List("Take \u202Eoff\u200B\nthe \u0007 shaders\u2066"));
        Check(list.Note == "Take off the shaders" && list.Mods.SequenceEqual(List().Mods) && list.Others.SequenceEqual(List().Others) && list is { Name: "Test pack", By: "Alex", Game: "1.21.1", Loader: LoaderType.Fabric, LoaderVersion: "0.16.9" }, "there and back, with the text made plain");
        Check(ShareJson.Line(new string('a', 100), 60) is { Length: 60 } cut && cut.EndsWith('…') && ShareJson.Line(string.Concat(Enumerable.Repeat("🎮", 50)), 60) is { Length: <= 60 } emoji && emoji.EnumerateRunes().All(r => r.Value != 0xFFFD), "long text is cut, never through a character");
        Check(ShareJson.Line("a" + new string('\u0301', 50), 60).Length == 4 && ShareJson.Line("👩\u200D🚀", 60) == "👩\u200D🚀" && ShareJson.Line("\u200D\u200C", 60) == "" && ShareJson.Line("a\uD800b", 60) == "a\uFFFDb", "piles of accents, joined emoji, only joiners, half a character");
        Check(Back(List() with { Name = "\u200B" }).Name == "An instance", "one without a name gets one");
        Check(Back(List() with { Mods = [.. List().Mods, new(ModSource.CurseForge, "238222", "1")] }).Mods.SequenceEqual(List().Mods), "the same project twice: the first");

        foreach (var (bad, what) in new (SharedList, string)[]
        {
            (List() with { Loader = LoaderType.Vanilla }, "no loader"), (List() with { Loader = (LoaderType)99 }, "an unknown loader"), (List() with { Game = "../1.21" }, "a path as version"),
            (List() with { Game = "1.21\n" }, "a line break behind the version"), (List() with { LoaderVersion = "1..2" }, "dots"), (List() with { Mods = [], Others = [] }, "nothing in it"),
            (List() with { Mods = [new(ModSource.Modrinth, "a/b", "c")] }, "a path as id"), (List() with { Mods = [new(ModSource.CurseForge, "abc", "1")] }, "letters in CurseForge's id"),
            (List() with { Mods = [new((ModSource)7, "abc", "1")] }, "an unknown platform"), (List(mods: 501), "501 mods"),
        })
            Check(Fails(() => ShareJson.Write(bad)) is not null, $"not sent: {what}");

        var good = JsonNode.Parse(ShareJson.Write(List()))!.AsObject();
        string With(string name, JsonNode? value) { var copy = good.DeepClone().AsObject(); copy[name] = value; return copy.ToJsonString(); }
        string Without(string name) { var copy = good.DeepClone().AsObject(); copy.Remove(name); return copy.ToJsonString(); }
        bool Refused(string json) { try { Read(json); return false; } catch (ShareException) { return false; } catch (Exception) { return true; } } // (ShareBox.Open makes one ShareException of these)
        foreach (var name in good.Select(p => p.Key).ToList()) Check(Refused(Without(name)) && Refused(With(name, null)) && Refused(With(name, new JsonObject())) && Refused(With(name, true)), $"{name}: missing, or another kind of value");
        foreach (var (name, value) in new (string, JsonNode)[]
        {
            ("loader", "1"), ("loader", "fabric"), ("loader", "Vanilla"), ("loader", "Fabric, Forge"), ("game", ""), ("game", "1.21\n"), ("game", "1/2"), ("game", "1.21."), ("loaderVersion", "a b/"), ("loaderVersion", new string('1', 41)), ("v", 0), ("v", 1.5),
            ("mods", new JsonArray(new JsonArray("m", "a"))), ("mods", new JsonArray(new JsonArray("x", "a", "b"))), ("mods", new JsonArray(new JsonArray("m", "a", "b", "c"))), ("mods", new JsonArray(new JsonArray("m", "a b", "c"))),
            ("mods", new JsonArray(new JsonArray("m", "a", "b\n"))), ("mods", new JsonArray(new JsonArray("c", "0", "1"))), ("mods", new JsonArray(new JsonArray("m", 1, 2))), ("mods", new JsonArray(Enumerable.Range(0, 501).Select(n => (JsonNode)new JsonArray("m", $"a{n}", "b")).ToArray())),
            ("others", new JsonArray(Enumerable.Range(0, 51).Select(n => (JsonNode)new JsonArray($"a{n}", "b", "c")).ToArray())),
        })
            Check(Refused(With(name, value)), $"{name}: {(value.ToJsonString() is { Length: > 40 } l ? l[..30] + "…" : value.ToJsonString())}");
        Check(Fails(() => Read(With("v", 2)))?.Contains("newer Modal") == true, "a newer Modal's list says so");
        foreach (var junk in new[] { "", "null", "[]", "1", "{", "{}", new string('[', 4000), "{\"v\":1," + new string(' ', 4000), good.ToJsonString() + "{}", "\0", "\uFEFF{}" }) Check(Refused(junk), $"not a list: {(junk.Length > 12 ? junk[..12] + "…" : junk)}");
        var inside = ShareKeys.Create();
        Check(Fails(() => Open(inside, ShareBox.Seal(inside, 5, Encoding.UTF8.GetBytes("[[[[[[[["))))?.Contains("can't be read") == true
            && Fails(() => Open(inside, ShareBox.Seal(inside, 5, [0xFF, 0xFE, 0xC0]))) is not null, "junk its owner did sign: the usual words");
    }

    /// <summary>A server that says whatever the test wants.</summary>
    private sealed class Pretend(Func<HttpRequestMessage, byte[], HttpResponseMessage> answer) : HttpMessageHandler
    {
        public readonly List<(HttpMethod Method, string Url, byte[] Body)> Asked = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(ct);
            lock (Asked) Asked.Add((request.Method, request.RequestUri!.ToString(), body));
            var got = answer(request, body);
            got.RequestMessage ??= request;
            return got;
        }
    }

    private static HttpResponseMessage Say(int status, byte[]? body = null) => new((HttpStatusCode)status) { Content = new ByteArrayContent(body ?? []) };

    private static async Task ClientAsync()
    {
        Console.WriteLine("Client");
        foreach (var address in new[] { "http://sync.modallauncher.com", "ftp://a", "sync", "http://127.0.0.1.example.com" })
        {
            var refused = false;
            try { _ = new ShareClient(new HttpClient(), address); } catch (ArgumentException) { refused = true; }
            Check(refused, $"only https: {address}");
        }

        // An honest one, that never forgets what it was sent
        byte[]? has = null;
        var sent = new List<byte[]>();
        long RevOf(byte[] box) => System.Buffers.Binary.BinaryPrimitives.ReadInt64BigEndian(box.AsSpan(1));
        var honest = new Pretend((request, body) =>
        {
            if (request.Method == HttpMethod.Get)
            {
                var after = long.Parse(request.RequestUri!.Query["?after=".Length..]);
                return has is null ? Say(404) : RevOf(has) > after ? Say(200, has) : Say(204);
            }
            if (has?.Length == 137) return Say(410);
            if (has is not null && RevOf(body) <= RevOf(has)) return Say(409, Encoding.ASCII.GetBytes(RevOf(has).ToString()));
            sent.Add(has = body);
            return Say(200);
        });
        var client = new ShareClient(new HttpClient(honest));
        var keys = ShareKeys.Create();
        await client.StopAsync(ShareKeys.Create());
        Check(honest.Asked.Count == 0, "stopping what was never sent asks nobody");
        Check(await client.ReadAsync(keys.Code, 0) is { Gone: true, Stopped: false }, "nothing there: gone, but not by its owner's word");
        await client.PublishAsync(keys, List("one"));
        var first = await client.ReadAsync($" {keys.Code}\n", 0);
        Check(first is { List.Note: "one" } && first.Rev == keys.Rev && (DateTimeOffset.UtcNow - first.List.Time).Duration() < TimeSpan.FromMinutes(1), "shared and read, with the time");
        Check(honest.Asked.All(a => !a.Url.Contains(keys.Code[10..]) && !Encoding.Latin1.GetString(a.Body).Contains("AANo") && a.Url.StartsWith(ShareClient.Address + "/v2/")), "neither the code nor the list is in what's sent");
        Check(await client.ReadAsync(keys.Code, first.Rev) is { List: null, Gone: false } same && same.Rev == first.Rev, "nothing newer");
        await Task.WhenAll(Enumerable.Range(0, 8).Select(n => client.PublishAsync(keys, List($"at once {n}"))));
        Check(sent.Select(RevOf).Distinct().Count() == 9 && sent.Select(RevOf).SequenceEqual(sent.Select(RevOf).Order()), "eight changes at once: eight numbers, in order");

        // This PC forgot the number, or its clock was put right
        has = ShareBox.Seal(keys, DateTimeOffset.UtcNow.AddHours(5).ToUnixTimeMilliseconds(), ShareJson.Write(List("from the future")));
        var forgot = ShareKeys.ReadKept("a", keys.Keep("a"))!;
        await client.PublishAsync(forgot, List("caught up"));
        var caught = await client.ReadAsync(keys.Code, first.Rev);
        Check(caught.List?.Note == "caught up" && caught.List.Time <= DateTimeOffset.UtcNow, "one whose clock was ahead catches up; its time isn't shown as later than now");
        var ahead = ShareKeys.Create();
        ahead.CatchUp(DateTimeOffset.UtcNow.AddYears(5).ToUnixTimeMilliseconds());
        Check(ahead.NextRev(1_800_000_000_000) == 1_800_000_000_000 && ahead.NextRev(1_800_000_000_000) == 1_800_000_000_001 && ahead.NextRev(1_799_999_999_000) == 1_800_000_000_002, "numbers go up, and don't stay years ahead because the clock once was");

        // A server that isn't honest: old ones, others' ones, changed ones, junk, too much, somewhere else
        ShareClient Saying(Func<HttpResponseMessage> what) => new(new HttpClient(new Pretend((_, _) => what())));
        Check(await Saying(() => Say(200, sent[0])).ReadAsync(keys.Code, sent.Select(RevOf).Max()) is { List: null, Gone: false } old && old.Rev == sent.Select(RevOf).Max(), "an old one given again is nothing new");
        var thief = ShareKeys.Create();
        var theirs = ShareBox.Seal(thief, first.Rev + 9, ShareJson.Write(List("evil")));
        foreach (var (box, what) in new[] { (theirs, "another's list"), (sent[0][..^1], "a cut one"), ([], "nothing"), (Encoding.UTF8.GetBytes("<html>"), "a web page"), (new byte[5_000_000], "far too much") })
            Check((await FailsAsync(() => Saying(() => Say(200, box)).ReadAsync(keys.Code, 0))) is not null, $"{what} is refused");
        Check(await FailsAsync(() => Saying(() => { var r = Say(200, sent[0]); r.RequestMessage = new(HttpMethod.Get, "https://example.com/"); return r; }).ReadAsync(keys.Code, 0)) is not null, "an answer from somewhere else is refused");
        foreach (var status in new[] { 301, 302, 307, 308, 400, 403, 418, 429, 500, 503, 507 })
            Check(await FailsAsync(() => Saying(() => Say(status, Encoding.UTF8.GetBytes("inner detail 0xBEEF"))).ReadAsync(keys.Code, 0)) is { } said && !said.Contains("detail"), $"{status}: said in plain words");
        Check((await FailsAsync(() => Saying(() => Say(422)).PublishAsync(thief, List())))?.Contains("clock") == true, "422: the clock");
        Check((await FailsAsync(() => Saying(() => Say(429, "day"u8.ToArray())).PublishAsync(thief, List())))?.Contains("tomorrow") == true, "429 for the day: tomorrow");
        var before = thief.Rev;
        foreach (var number in new[] { long.MaxValue.ToString(), "-5", "x", "", DateTimeOffset.UtcNow.AddDays(3).ToUnixTimeMilliseconds().ToString() })
            Check(await FailsAsync(() => Saying(() => Say(409, Encoding.ASCII.GetBytes(number))).PublishAsync(thief, List())) is not null && thief.Rev < before + 60_000, $"a made-up number (\"{number}\") isn't followed");
        Check((await FailsAsync(() => new ShareClient(new HttpClient(new Pretend((_, _) => throw new HttpRequestException("x")))).ReadAsync(keys.Code, 0)))?.Contains("can't be reached") == true, "no connection");
        using (var cancel = new CancellationTokenSource())
        {
            cancel.Cancel();
            var cancelled = false;
            try { await client.ReadAsync(keys.Code, 0, cancel.Token); } catch (OperationCanceledException) { cancelled = true; }
            Check(cancelled, "cancelled is cancelled, not an error to show");
        }
        Check(await client.ReadAsync(keys.Code, long.MaxValue) is { List: null, Gone: false } && (await client.ReadAsync(keys.Code, long.MinValue)).List is not null, "any number to start from");
        foreach (var bad in new[] { "", "x", keys.Code[..^1], keys.Code + "/../x", "MODAL2" + keys.Code[6..] }) Check(await FailsAsync(() => client.ReadAsync(bad, 0)) is not null, $"not a code: {(bad.Length > 10 ? bad[..6] + "…" : bad)}");

        // Stopped
        var closed = ShareKeys.ReadKept("a", ShareKeys.Create().Keep("a"))!;
        var asked = 0;
        await Saying(() => { asked++; return Say(200); }).StopAsync(closed);
        Check(closed is { Stopped: true } && asked == 1, "kept but without a number: it may have been sent just before Modal was closed, so the server is told");
        Check(await FailsAsync(() => Saying(() => Say(500)).StopAsync(forgot)) is not null && !forgot.Stopped, "a stop that didn't get there isn't taken for one");
        await client.StopAsync(forgot);
        Check(forgot.Stopped && has.Length == 137 && await client.ReadAsync(keys.Code, first.Rev) is { Gone: true, Stopped: true, List: null } ended && ended.Rev == forgot.Rev, "stopped: gone, by its owner's word, and nothing of it left");
        Check(await FailsAsync(() => client.PublishAsync(forgot, List())) is not null && await FailsAsync(() => client.PublishAsync(keys, List())) is not null && keys.Stopped && has.Length == 137, "nothing revives it, not even its owner's PC with the change it still had");
        asked = 0;
        Check(await FailsAsync(() => Saying(() => { asked++; return Say(200); }).PublishAsync(ShareKeys.ReadKept("a", forgot.Keep("a"))!, List())) is not null && asked == 0, "keys kept as stopped send nothing more, whatever the server would say");
        await client.StopAsync(ShareKeys.ReadKept("a", thief.Keep("a"))!);
        Check(true, "stopping what's already stopped is fine");
    }

    private static void KeptKeys()
    {
        Console.WriteLine("Kept keys");
        var folder = Path.Combine(Path.GetTempPath(), "modal-share-" + Guid.NewGuid().ToString("N")[..8]);
        var file = Path.Combine(folder, "sub", "shares.json");
        try
        {
            var store = new ShareKeyStore(file);
            Check(store.Get("a") is null && store.Names.Count == 0, "nothing there yet");
            var keys = ShareKeys.Create();
            keys.NextRev(1_800_000_000_000);
            store.Set("a", keys);
            store.Set("b", ShareKeys.Create());
            var back = new ShareKeyStore(file).Get("a")!;
            Check(back.Code == keys.Code && back.Rev == keys.Rev && !back.Stopped && Open(back, ShareBox.Seal(back, 7, ShareJson.Write(List()))).Rev == 7 && Open(keys, ShareBox.Seal(back, 7, null)).Stopped, "kept and read again: the same keys");
            var text = File.ReadAllText(file);
            Check(!text.Contains(keys.Code) && !text.Contains(Convert.ToBase64String(keys.Secret)) && (!OperatingSystem.IsWindows() || text.Contains("dpapi:")), "not in plain text");
            if (!OperatingSystem.IsWindows()) Check(File.GetUnixFileMode(file) == (UnixFileMode.UserRead | UnixFileMode.UserWrite), "for this user only");

            // Two of them, as two Modals would have
            var second = new ShareKeyStore(file);
            Parallel.For(0, 16, n => (n % 2 == 0 ? store : second).Set($"p{n}", keys));
            Check(store.Names.Count == 18, "two at once don't undo each other's changes");
            for (var n = 0; n < 16; n++) store.Set($"p{n}", null);
            store.Set("not there", null);
            Check(store.Names.Order().SequenceEqual(["a", "b"]) && Directory.GetFiles(Path.GetDirectoryName(file)!).Length <= 2, "forgotten ones are gone, and nothing is left lying about");

            // Under another name, or damaged: none, copied aside, and the others still there
            var node = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
            node["c"] = (string)node["a"]!;
            node["d"] = "dpapi:AAAA";
            node["e"] = "%";
            node["f"] = null;
            node["g"] = Modal.Core.Security.SecretProtector.Protect("{\"Name\":\"g\",\"Private\":\"AAAA\",\"Secret\":\"AAAA\",\"Rev\":1}");
            node["h"] = Modal.Core.Security.SecretProtector.Protect("null");
            File.WriteAllText(file, node.ToJsonString());
            Check("cdefgh".All(c => store.Get(c.ToString()) is null) && store.Get("a")?.Code == keys.Code, "another name's, another PC's or damaged keys are none");
            Check(Directory.GetFiles(Path.GetDirectoryName(file)!, "*.damaged-*").Length == 1, "and copied aside, once");
            foreach (var junk in new[] { "", "{", "[]", "null", "\0\0\0\0", "{\"a\":5}", "{\"a\":{\"x\":[1]}}", new string('[', 100_000) })
            {
                File.WriteAllText(file, junk);
                Check(store.Get("a") is null && new ShareKeyStore(file).Names.Count == 0, $"a damaged file has no keys: {(junk.Length > 20 ? junk[..5] + "…" : junk.Replace("\0", "\\0"))}");
            }
            store.Set("a", keys);
            Check(store.Get("a")?.Code == keys.Code, "and can be written again");

            if (OperatingSystem.IsWindows())
            {
                using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
                    Check(store.Get("a") is null && Fails(() => store.Set("b", keys)) is not null, "held by something else: no crash, and not written over");
                Check(store.Get("a")?.Code == keys.Code && store.Get("b") is null, "it's as it was");
            }
        }
        finally
        {
            try { Directory.Delete(folder, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Whatever comes in, only a ShareException comes out. (The seed is said, to run a bad one again.)</summary>
    private static void Fuzz()
    {
        var seed = Environment.TickCount;
        Console.WriteLine($"Random input (seed {seed})");
        var random = new Random(seed);
        var keys = ShareKeys.Create();
        var json = ShareJson.Write(List("fuzz"));
        var box = ShareBox.Seal(keys, 1_800_000_000_000, json);
        var (opened, wrong, first) = (0, 0, "");
        void Try(Action what)
        {
            try { what(); opened++; }
            catch (ShareException) { }
            catch (Exception ex) { if (wrong++ == 0) first = ex.ToString(); }
        }
        byte[] Changed(byte[] from, int most)
        {
            var bad = from.ToList();
            for (var k = random.Next(1, most); k >= 0 && bad.Count > 0; k--)
            {
                var at = random.Next(bad.Count);
                switch (random.Next(4))
                {
                    case 0: bad[at] = (byte)random.Next(256); break;
                    case 1: bad.RemoveAt(at); break;
                    case 2: bad.Insert(at, (byte)random.Next(256)); break;
                    default: var n = Math.Min(random.Next(20), bad.Count - at); bad.AddRange(bad.GetRange(at, n)); break;
                }
            }
            return [.. bad];
        }
        for (var n = 0; n < 4000; n++)
        {
            var junk = new byte[n % 3 == 0 ? box.Length : random.Next(6000)];
            random.NextBytes(junk);
            if (n % 2 == 0 && junk.Length > 73) box.AsSpan(0, 73).CopyTo(junk);
            Try(() => Open(keys, junk));
            var bad = Changed(box, 4);
            if (!bad.AsSpan().SequenceEqual(box)) Try(() => Open(keys, bad));
        }
        Check(opened == 0 && wrong == 0, $"8000 boxes: none opened, nothing but ShareException {first}");

        // The list inside, changed and then rightly signed: whatever opens is a list within its limits
        (wrong, first) = (0, "");
        for (var n = 0; n < 3000; n++)
        {
            var bad = Changed(json, 6);
            Try(() =>
            {
                if (Open(keys, ShareBox.Seal(keys, 1_800_000_000_000, bad)).List is not { } l || l.Name.Length is 0 or > SharedList.MaxName || l.By.Length > SharedList.MaxBy || l.Note.Length > SharedList.MaxNote
                    || l.Mods.Count > SharedList.MostMods || l.Loader is LoaderType.Vanilla || (l.Name + l.By + l.Note).Any(char.IsControl) || l.Mods.Any(m => !m.ProjectId.All(char.IsAsciiLetterOrDigit) || !m.VersionId.All(char.IsAsciiLetterOrDigit)))
                    throw new InvalidOperationException("Let through: " + Encoding.UTF8.GetString(bad));
            });
        }
        Check(wrong == 0, $"3000 signed lists with something changed ({opened} of them still lists): nothing but ShareException {first}");

        var letters = "MODAL1" + keys.Code + " /\n-\u200B\uD800é";
        (wrong, first, opened) = (0, "", 0);
        for (var n = 0; n < 20_000; n++)
        {
            var text = new string(Enumerable.Range(0, random.Next(90)).Select(_ => letters[random.Next(letters.Length)]).ToArray());
            if (n % 2 == 0) text = "MODAL1" + text;
            Try(() => { if (ShareCode.Find(text) is null) ShareCode.LooksCut(text); });
            Try(() => { if (ShareCode.Find(text) is { } found && ShareCode.Read(found) is null && !ShareCode.IsNewer(found)) throw new InvalidOperationException(text); });
        }
        Check(wrong == 0, $"20000 pasted texts {first}");
    }
}
