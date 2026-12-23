using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;

[assembly: InternalsVisibleTo("Modal.Smoke")]

namespace Modal.Core.Sharing;

/// <summary>
/// How a list is wrapped before it leaves the PC (sync/README.md has the whole of it, and why). Encrypted with a key only
/// the code has, so the server can't read it; signed together with its number and the owner's key, so nobody else can
/// change it. The code names the owner's key, so nobody can put another in its place. As bytes:
/// <code>1 | number, 8 | public key, 64 | nonce, 12 | encrypted, 4096 to 32768 | tag, 16 | signature, 64</code>
/// Without the three in the middle, it says that the list isn't shared any more.
/// </summary>
internal static class ShareBox
{
    private const byte Format = 1;
    private const int KeySize = 64;
    private const int SignatureSize = 64;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int Head = 1 + 8 + KeySize;

    /// <summary>The list is filled up with spaces to one of 4, 8, 16 or 32 KB, so its size doesn't give away the number of mods.</summary>
    internal const int Smallest = 4 * 1024;
    internal const int Largest = 32 * 1024;
    internal const int MaxBytes = Head + NonceSize + Largest + TagSize + SignatureSize;

    /// <summary>How far a PC's clock may be off, in milliseconds. The server takes nothing signed longer ago, or later, than this.</summary>
    internal const long Leeway = 24 * 60 * 60 * 1000;

    internal const long LastRev = 253402300799999; // the end of the year 9999

    private const string NotRight = "What the sync server has for that code can't be read, or was changed by somebody else. Nothing was taken from it.";

    /// <summary>Starts everything that's hashed or signed, so nothing made for one purpose, or by another program, passes for another.</summary>
    internal static byte[] Label(string purpose) => Encoding.ASCII.GetBytes($"modal-share-1 {purpose}\n");

    internal static byte[] OwnerOf(byte[] publicKey) => SHA256.HashData([.. Label("owner"), .. publicKey])[..ShareCode.OwnerSize];

    private static byte[] KeyOf(byte[] owner, byte[] secret) => HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 32, owner, Label("key"));

    /// <summary>The list (null: that it isn't shared any more) as version <paramref name="rev"/>.</summary>
    public static byte[] Seal(ShareKeys keys, long rev, byte[]? json)
    {
        var head = new byte[Head];
        head[0] = Format;
        BinaryPrimitives.WriteInt64BigEndian(head.AsSpan(1), rev);
        keys.Public.CopyTo(head, 9);
        byte[] said = json is null ? head : [.. head, .. Encrypt(keys, head, json)];
        return [.. said, .. keys.Sign([.. Label("signed"), .. said])];
    }

    private static byte[] Encrypt(ShareKeys keys, byte[] head, byte[] json)
    {
        if (!AesGcm.IsSupported) throw new ShareException("This system is too old to share mods with friends.");
        var size = Smallest;
        while (size < json.Length) size *= 2;
        if (size > Largest) throw new ShareException("This list is too long to share.");
        var plain = new byte[size];
        plain.AsSpan().Fill((byte)' ');
        json.CopyTo(plain, 0);

        var data = new byte[NonceSize + size + TagSize];
        RandomNumberGenerator.Fill(data.AsSpan(0, NonceSize));
        var key = KeyOf(keys.Owner, keys.Secret);
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Encrypt(data.AsSpan(0, NonceSize), plain, data.AsSpan(NonceSize, size), data.AsSpan(NonceSize + size), [.. Label("sealed"), .. head]);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
        return data;
    }

    /// <summary>
    /// Opens what the server gave for a code. Anything not exactly as its owner sent it is refused, always with the same
    /// words: they'd only help somebody trying things out.
    /// </summary>
    public static ShareAnswer Open(byte[] owner, byte[] secret, byte[] box)
    {
        if (!AesGcm.IsSupported) throw new ShareException("This system is too old to share mods with friends.");
        try
        {
            var size = box.Length - Head - NonceSize - TagSize - SignatureSize;
            var stopped = box.Length == Head + SignatureSize;
            if (!stopped && size is not (Smallest or 2 * Smallest or 4 * Smallest or Largest) || box[0] != Format) throw new CryptographicException();
            var rev = BinaryPrimitives.ReadInt64BigEndian(box.AsSpan(1));
            if (rev is < 1 or > LastRev) throw new CryptographicException();

            var publicKey = box[9..Head];
            if (!CryptographicOperations.FixedTimeEquals(OwnerOf(publicKey), owner)) throw new CryptographicException();
            byte[] signed = [.. Label("signed"), .. box.AsSpan(..^SignatureSize)];
            using (var key = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = publicKey[..32], Y = publicKey[32..] } }))
                if (!key.VerifyData(signed, box[^SignatureSize..], HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                    throw new CryptographicException();
            if (stopped) return new ShareAnswer(rev, null, true) { Stopped = true };

            var plain = new byte[size];
            var opener = KeyOf(owner, secret);
            try
            {
                using var aes = new AesGcm(opener, TagSize);
                aes.Decrypt(box.AsSpan(Head, NonceSize), box.AsSpan(Head + NonceSize, size), box.AsSpan(Head + NonceSize + size, TagSize), plain, [.. Label("sealed"), .. box.AsSpan(0, Head)]);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(opener);
            }
            // (a little in the future when the clocks differ: "in 5 minutes" makes no sense to anybody)
            var time = DateTimeOffset.FromUnixTimeMilliseconds(Math.Min(rev, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
            return new ShareAnswer(rev, ShareJson.Read(plain, time), false);
        }
        catch (Exception ex) when (ex is not (ShareException or OutOfMemoryException))
        {
            throw new ShareException(NotRight);
        }
    }
}
