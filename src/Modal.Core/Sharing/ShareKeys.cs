using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Modal.Core.Sharing;

/// <summary>
/// The keys of one shared list. The private key never leaves this PC, and only it can change the list. Friends get
/// <see cref="Code"/>, which finds the list, reads it, and says whose signature it must have.
/// For a new code (which cuts off everybody with the old one): <see cref="ShareClient.StopAsync"/> with these, then
/// <see cref="Create"/> others.
/// </summary>
public sealed class ShareKeys
{
    private readonly byte[] _private; // PKCS #8
    private long _rev;
    private bool _kept;

    private ShareKeys(byte[] privateKey, byte[] secret, long rev, bool stopped)
    {
        using var key = ECDsa.Create();
        key.ImportPkcs8PrivateKey(privateKey, out _);
        var q = key.ExportParameters(false).Q;
        if (key.KeySize != 256 || secret.Length != ShareCode.SecretSize) throw new CryptographicException();
        (_private, Secret, _rev, Stopped) = (privateKey, secret, rev, stopped);
        // Always worked out from the private one, so the two can't be mixed up
        Public = [.. q.X!, .. q.Y!];
        Owner = ShareBox.OwnerOf(Public);
        Code = ShareCode.Write(Owner, secret);
    }

    public static ShareKeys Create()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return new ShareKeys(key.ExportPkcs8PrivateKey(), RandomNumberGenerator.GetBytes(ShareCode.SecretSize), 0, false);
    }

    /// <summary>What friends paste.</summary>
    public string Code { get; }

    /// <summary>
    /// The number of the last version sent, or tried; 0: none yet. It's the time it was sent (in milliseconds since 1970),
    /// so it goes on rising even if this PC forgets the last one.
    /// </summary>
    public long Rev => Interlocked.Read(ref _rev);

    /// <summary>Its owner took it back. Its code never works again.</summary>
    public bool Stopped { get; internal set; }

    /// <summary>
    /// Whether the server may have something of theirs. Kept ones say so even at 0: Modal may have been closed between
    /// sending the first version and keeping its number.
    /// </summary>
    internal bool MaybeSent => _kept || Rev > 0;

    internal byte[] Public { get; }
    internal byte[] Owner { get; }
    internal byte[] Secret { get; }

    /// <summary>One change at a time.</summary>
    internal SemaphoreSlim Gate { get; } = new(1, 1);

    /// <summary>
    /// A number of its own for what's sent next, taken before it's sent: two versions never get the same one. One far
    /// ahead is from when this PC's clock was wrong, and no server took it.
    /// </summary>
    internal long NextRev(long now)
    {
        var last = Rev;
        var next = last > now + ShareBox.Leeway ? now : Math.Max(last + 1, now);
        Interlocked.Exchange(ref _rev, next);
        return next;
    }

    internal void CatchUp(long rev) => Interlocked.Exchange(ref _rev, rev);

    internal byte[] Sign(byte[] said)
    {
        using var key = ECDsa.Create();
        key.ImportPkcs8PrivateKey(_private, out _);
        return key.SignData(said, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }

    private sealed record Kept(string Name, byte[] Private, byte[] Secret, long Rev, bool Stopped);

    internal string Keep(string name) => JsonSerializer.Serialize(new Kept(name, _private, Secret, Rev, Stopped));

    /// <summary>Keys as they were kept under this name, or null when that isn't what it is.</summary>
    internal static ShareKeys? ReadKept(string name, string json)
    {
        try
        {
            return JsonSerializer.Deserialize<Kept>(json) is { Private: not null, Secret: not null, Rev: >= 0 } k && k.Name == name
                ? new ShareKeys(k.Private, k.Secret, k.Rev, k.Stopped) { _kept = true } : null;
        }
        catch (Exception ex) when (ex is JsonException or CryptographicException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}

/// <summary>
/// The code friends paste: "MODAL1", then 54 letters and digits (chat apps format anything else). In them: the first 20
/// bytes of a hash of the owner's public key, which is also the list's place on the server; the 16 byte secret that
/// opens it, which the server never gets; and 4 bytes that tell a mistyped code.
/// </summary>
public static partial class ShareCode
{
    internal const int OwnerSize = 20;
    internal const int SecretSize = 16;
    private const int CheckSize = 4;
    private const int Size = OwnerSize + SecretSize + CheckSize;
    private const int Letters = 54;
    private const int MostPasted = 20_000;
    private const string Prefix = "MODAL1";
    private const string Digits = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";

    [GeneratedRegex("(?<![0-9A-Za-z])MODAL([1-9])([0-9A-Za-z]+)", RegexOptions.CultureInvariant)]
    private static partial Regex Token();

    /// <summary>The code in whatever was pasted (a whole chat message, a link, or only the code), or null.</summary>
    public static string? Find(string? pasted)
    {
        foreach (Match m in Token().Matches(Start(pasted)))
        {
            if (Read(m.Value) is not null) return m.Value;
            // A newer Modal's: ShareClient.ReadAsync says so
            if (m.Groups[1].Value != "1" && m.Groups[2].Length is >= 40 and <= 100) return m.Value;
        }
        return null;
    }

    /// <summary>There's a code, but not all of it (or a letter of it is wrong).</summary>
    public static bool LooksCut(string? pasted) => Find(pasted) is null && Token().IsMatch(Start(pasted));

    private static string Start(string? pasted) => pasted is null ? "" : pasted.Length > MostPasted ? pasted[..MostPasted] : pasted;

    internal static string Write(byte[] owner, byte[] secret)
    {
        byte[] body = [.. owner, .. secret];
        var n = new BigInteger((byte[])[.. body, .. Check(body)], isUnsigned: true, isBigEndian: true);
        var text = new char[Letters];
        for (var i = Letters - 1; i >= 0; i--)
        {
            n = BigInteger.DivRem(n, 62, out var digit);
            text[i] = Digits[(int)digit];
        }
        return Prefix + new string(text);
    }

    internal static (byte[] Owner, byte[] Secret)? Read(string? code)
    {
        if (code?.Length != Prefix.Length + Letters || !code.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        var n = BigInteger.Zero;
        foreach (var c in code.AsSpan(Prefix.Length))
        {
            var digit = Digits.IndexOf(c);
            if (digit < 0) return null;
            n = n * 62 + digit;
        }
        if (n.GetByteCount(isUnsigned: true) > Size) return null;
        var bytes = new byte[Size];
        var written = n.ToByteArray(isUnsigned: true, isBigEndian: true);
        written.CopyTo(bytes, Size - written.Length);
        var body = bytes[..^CheckSize];
        return Check(body).AsSpan().SequenceEqual(bytes.AsSpan(body.Length)) ? (body[..OwnerSize], body[OwnerSize..]) : null;
    }

    internal static bool IsNewer(string code) => Token().Match(code) is { Success: true, Index: 0 } m && m.Groups[1].Value != "1";

    private static byte[] Check(byte[] body) => SHA256.HashData([.. ShareBox.Label("code"), .. body])[..CheckSize];
}
