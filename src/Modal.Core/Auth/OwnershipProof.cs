using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Modal.Core.Util;

namespace Modal.Core.Auth;

/// <summary>
/// Proof that a Microsoft account signed in to Modal owns Minecraft: Java Edition, which offline accounts need (as in
/// Prism Launcher). It's a player certificate from Minecraft services (the one the game uses to sign chat): only an
/// account that owns the game gets one, and Mojang signs it (its <c>publicKeySignatureV2</c>) with a key of theirs, so
/// it can't be made up or edited, and is checked on every offline launch, with or without the internet.
/// </summary>
/// <remarks>
/// A certificate is valid for 48 hours; offline accounts keep working for <see cref="Grace"/> after the last one runs
/// out, so playing without the internet for a while still works, and a fresh one is fetched whenever Modal can.
/// Mojang's certificate keys are built in (from https://api.minecraftservices.com/publickeys); keys fetched live over
/// HTTPS are trusted for that session only, never stored, so a key written to disk can't vouch for a forged proof.
/// </remarks>
public sealed record OwnershipProof(string Uuid, DateTimeOffset ExpiresAt, string PublicKey, string Signature)
{
    /// <summary>How long after its certificate ran out a proof still lets offline accounts play.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromDays(14);

    /// <summary>Mojang's player certificate keys (X.509 SubjectPublicKeyInfo, base64), built in.</summary>
    private static readonly string[] PinnedKeys =
    {
        "MIICIjANBgkqhkiG9w0BAQEFAAOCAg8AMIICCgKCAgEAylB4B6m5lz7jwrcFz6Fd/fnfUhcvlxsTSn5kIK/2aGG1C3kMy4VjhwlxF6BFUSnfxhNswPjh3ZitkBxEAFY25uzkJFRwHwVA9mdwjashXILtR6OqdLXXFVyUPIURLOSWqGNBtb08EN5fMnG8iFLgEJIBMxs9BvF3s3/FhuHyPKiVTZmXY0WY4ZyYqvoKR+XjaTRPPvBsDa4WI2u1zxXMeHlodT3lnCzVvyOYBLXL6CJgByuOxccJ8hnXfF9yY4F0aeL080Jz/3+EBNG8RO4ByhtBf4Ny8NQ6stWsjfeUIvH7bU/4zCYcYOq4WrInXHqS8qruDmIl7P5XXGcabuzQstPf/h2CRAUpP/PlHXcMlvewjmGU6MfDK+lifScNYwjPxRo4nKTGFZf/0aqHCh/EAsQyLKrOIYRE0lDG3bzBh8ogIMLAugsAfBb6M3mqCqKaTMAf/VAjh5FFJnjS+7bE+bZEV0qwax1CEoPPJL1fIQjOS8zj086gjpGRCtSy9+bTPTfTR/SJ+VUB5G2IeCItkNHpJX2ygojFZ9n5Fnj7R9ZnOM+L8nyIjPu3aePvtcrXlyLhH/hvOfIOjPxOlqW+O5QwSFP4OEcyLAUgDdUgyW36Z5mB285uKW/ighzZsOTevVUG2QwDItObIV6i8RCxFbN2oDHyPaO5j1tTaBNyVt8CAwEAAQ==",
        "MIICIjANBgkqhkiG9w0BAQEFAAOCAg8AMIICCgKCAgEAt4t9NPuu7cktclnaH7eZj0omkLcJHeLz5MKsyJEntHZ0INtuBjSSul3Pp3pBeJN8k3ADdcdBLUN90bcAi7WsQqTx3Ft363q3W7TbM8j2iTEdp/0uVspoRt/DP1tkaWFs/w2WwUv9jbVoBUzfUc4pSTIxRwdjmqjZQfvjwKNDbOx3IhP2H0WXodbISejPi1wBZqNW4m1rnZAXp/EpUguxA8mobCa4vUCBkyFDyXdl69/wUSJHyCPmgcMJ364OlAhIqtwVPShBZObvrK/f0BYk6ShJD3N7TFDatSYsIIdcTKRknaIm91s+EsMrdB9U4Yw+ZJ/pyCB4S3vk8zfDCnb0DWIxYH3/EMzaxl77djmTmMzi/JDITup5z3jfWtRZmrAhU2/+W5IO5hEpo3/bCS9PXIY5xb41Lmp2ZO8dXKtyD66Chchy0W129n8vPl2GIruOdrxsjZAHnneyAb9jm0uaGaphwnEnuecX/qgHY6ZMtayvLLsPst8PO6R1vufMy8WqjK+j7LnC1krL7CPDg0NEhyQTmw5l+NCNjSlvB1juM9V4PARg0bYCOkGXm7ydRCjSSH8CJXZpwnd5cBB5WKAX3KPzutRgMi/LFwNSMZzFuUyXaYOZPpD259yqph1LmGqegEdDriACVU+dVEONFMm8eIuBofe7ljmsAFKW9BINwK0CAwEAAQ==",
    };

    private static readonly object LiveKeysLock = new();
    private static List<string> _liveKeys = new();

    /// <summary>Keys fetched from Minecraft services over HTTPS this session (see the remarks), in addition to the built-in ones.</summary>
    public static void TrustLiveKeys(IEnumerable<string> keys)
    {
        lock (LiveKeysLock) _liveKeys = keys.Where(k => !string.IsNullOrWhiteSpace(k)).Distinct().ToList();
    }

    private static IEnumerable<string> TrustedKeys()
    {
        lock (LiveKeysLock) return PinnedKeys.Concat(_liveKeys).Distinct().ToList();
    }

    /// <summary>A certificate response from <c>POST /player/certificates</c>, for the profile <paramref name="uuid"/>.</summary>
    public static OwnershipProof? FromCertificate(JsonNode? certificate, string uuid)
    {
        var pem = certificate?["keyPair"]?["publicKey"]?.GetValue<string>();
        var signature = certificate?["publicKeySignatureV2"]?.GetValue<string>();
        var expires = certificate?["expiresAt"]?.GetValue<string>();
        if (pem is null || signature is null || expires is null || !DateTimeOffset.TryParse(expires, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var expiresAt)) return null;
        var body = string.Concat(pem.Split('\n').Where(line => !line.StartsWith("-----", StringComparison.Ordinal)).Select(line => line.Trim()));
        return new OwnershipProof(uuid.Replace("-", ""), expiresAt, body, signature.Trim());
    }

    /// <summary>Signed by Mojang for this profile (the game's own check: SHA1withRSA over uuid, expiry and key).</summary>
    public bool IsSignedByMojang()
    {
        try
        {
            if (!Guid.TryParseExact(Uuid, "N", out _)) return false;
            var key = Convert.FromBase64String(PublicKey);
            var signature = Convert.FromBase64String(Signature);
            var payload = new byte[24 + key.Length];
            Convert.FromHexString(Uuid).CopyTo(payload, 0);
            System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(payload.AsSpan(16), ExpiresAt.ToUnixTimeMilliseconds());
            key.CopyTo(payload, 24);
            foreach (var trusted in TrustedKeys())
            {
                using var rsa = RSA.Create();
                rsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(trusted), out _);
                if (rsa.VerifyData(payload, signature, HashAlgorithmName.SHA1, RSASignaturePadding.Pkcs1)) return true;
            }
            return false;
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Still good for offline accounts at <paramref name="now"/>: signed by Mojang, and not past its grace.</summary>
    public bool IsValid(DateTimeOffset now) => now <= ExpiresAt + Grace && ExpiresAt - TimeSpan.FromDays(3) <= now && IsSignedByMojang();
}

/// <summary>The saved proofs, one per Microsoft account (ownership.json, beside accounts.json).</summary>
public sealed class OwnershipProofs
{
    public List<OwnershipProof> Proofs { get; set; } = new();

    /// <summary>
    /// The latest time Modal has seen (encrypted like the logins), so turning the computer's clock back doesn't stretch
    /// a proof's grace: a clock more than a day behind it counts as wrong.
    /// </summary>
    public string? LatestSeen { get; set; }

    /// <summary>Whether <paramref name="now"/> isn't well before a time Modal has already seen; records it when later.</summary>
    public bool ClockLooksRight(DateTimeOffset now)
    {
        var seen = Security.SecretProtector.Unprotect(LatestSeen) is { } text && long.TryParse(text, out var ticks)
            ? new DateTimeOffset(ticks, TimeSpan.Zero)
            : (DateTimeOffset?)null;
        if (seen is { } latest && now < latest - TimeSpan.FromDays(1)) return false;
        if (seen is null || now > seen) LatestSeen = Security.SecretProtector.Protect(now.UtcTicks.ToString());
        return true;
    }

    public static OwnershipProofs Load(string path)
    {
        try
        {
            return File.Exists(path) ? ModalJson.Deserialize<OwnershipProofs>(File.ReadAllText(path)) ?? new() : new();
        }
        catch
        {
            return new();
        }
    }

    public void Save(string path) => ModalJson.WritePrivateFile(path, this);
}
