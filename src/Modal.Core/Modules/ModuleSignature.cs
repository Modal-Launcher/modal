using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Modal.Core.Util;

namespace Modal.Core.Modules;

/// <summary>
/// Modal's word that a module was checked: a signature over exactly that module (every one of its files, as they are), made offline with a private key that never leaves the PC it was made on, and carried inside the module as
/// module.sig. Modal only holds the public keys, so it can check any signed module without having or hosting a copy,
/// and a newly checked module needs no new Modal. Change one character of any file and the signature no longer fits.
/// </summary>
public static class ModuleSignature
{
    /// <summary>The file in a .modalmodule (and in Modal's copy of it) that carries the signature.</summary>
    public const string FileName = "module.sig";

    public const int MaxBytes = 4096;

    private const string Prefix = "modal-module/1\n";

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    /// <summary>
    /// What's signed: a list of the module's files, each with its SHA-256: module.json, the code, then the others in the
    /// order module.json names them. The files themselves, not Modal's reading of them: a later Modal that reads more out
    /// of module.json (a new field, a new default) would write it differently, and every signature made before would stop
    /// fitting. The files never change, so whatever any Modal makes of them, it makes of exactly what was checked.
    /// </summary>
    private static byte[] Content(ModuleSource source, string manifestJson)
    {
        var text = new StringBuilder(Prefix);
        text.Append("module.json ").Append(Hash(Encoding.UTF8.GetBytes(manifestJson))).Append('\n');
        text.Append(source.Manifest.Main).Append(' ').Append(Hash(Encoding.UTF8.GetBytes(source.Code))).Append('\n');
        foreach (var (name, bytes) in source.Files) text.Append(name).Append(' ').Append(Hash(bytes)).Append('\n');
        return Encoding.UTF8.GetBytes(text.ToString());
    }

    /// <summary>The module's fingerprint: what a revocation names, and what the signing tool shows.</summary>
    public static string Fingerprint(ModuleSource source) => Hash(Content(source, source.ManifestJson ?? ModalJson.Serialize(source.Manifest)));

    /// <summary>A signature, as module.sig holds it.</summary>
    public sealed class Envelope
    {
        /// <summary>Which of Modal's keys made it ("2026-1").</summary>
        public string Key { get; set; } = "";

        /// <summary>ECDSA P-256 over <see cref="Content"/> with SHA-256, the two numbers side by side (64 bytes), base64.</summary>
        public string Signature { get; set; } = "";

        /// <summary>When it was signed (shown, never trusted for anything).</summary>
        public DateTimeOffset? Signed { get; set; }
    }

    /// <summary>
    /// Whether its module.sig was made by one of <paramref name="keys"/> (key id → public key, SubjectPublicKeyInfo in
    /// base64) for exactly this module. Anything malformed is simply not signed.
    /// </summary>
    public static bool Verify(ModuleSource source, IReadOnlyDictionary<string, string> keys)
    {
        if (source.ManifestJson is not { } manifestJson) return false;
        var signature = source.Signature;
        if (string.IsNullOrWhiteSpace(signature) || signature.Length > MaxBytes) return false;
        try
        {
            var envelope = ModalJson.Deserialize<Envelope>(signature);
            if (envelope is null || !keys.TryGetValue(envelope.Key ?? "", out var publicKey)) return false;
            var sig = Convert.FromBase64String(envelope.Signature ?? "");
            if (sig.Length != 64) return false;
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
            if (ecdsa.KeySize != 256) return false;
            return ecdsa.VerifyData(Content(source, manifestJson), sig, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or CryptographicException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Signs a module (the signing tool, with the private key): the text to put in its module.sig.</summary>
    public static string Sign(ModuleSource source, ECDsa privateKey, string keyId)
    {
        var json = source.ManifestJson ?? throw new ModuleException("Only a module read from its files can be signed.");
        var sig = privateKey.SignData(Content(source, json), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return ModalJson.Serialize(new Envelope { Key = keyId, Signature = Convert.ToBase64String(sig), Signed = DateTimeOffset.UtcNow });
    }

    // ------------------------------------------------------------------ withdrawn signatures

    private const string RevocationPrefix = "modal-module-revocations/1\n";

    /// <summary>
    /// The modules whose signatures Modal no longer stands by, by fingerprint: published as a small file, signed with
    /// the same keys, so whoever serves it can't add to it or take anything off it.
    /// </summary>
    public sealed class Revocations
    {
        public DateTimeOffset Issued { get; set; }
        public List<string> Fingerprints { get; set; } = new();
        public string Key { get; set; } = "";
        public string Signature { get; set; } = "";

        private byte[] Content() => Encoding.UTF8.GetBytes(RevocationPrefix + Issued.ToUniversalTime().ToString("O") + "\n"
            + string.Join("\n", Fingerprints.Select(f => f.Trim().ToLowerInvariant()).Order(StringComparer.Ordinal)));

        /// <summary>Signed by one of <paramref name="keys"/>, with nothing changed since.</summary>
        public bool IsGenuine(IReadOnlyDictionary<string, string> keys)
        {
            try
            {
                if (!keys.TryGetValue(Key ?? "", out var publicKey)) return false;
                var sig = Convert.FromBase64String(Signature ?? "");
                using var ecdsa = ECDsa.Create();
                ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
                return sig.Length == 64 && ecdsa.VerifyData(Content(), sig, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            }
            catch (Exception ex) when (ex is FormatException or CryptographicException or ArgumentException)
            {
                return false;
            }
        }

        public void SignWith(ECDsa privateKey, string keyId)
        {
            Key = keyId;
            Fingerprints = Fingerprints.Select(f => f.Trim().ToLowerInvariant()).Distinct().Order(StringComparer.Ordinal).ToList();
            Signature = Convert.ToBase64String(privateKey.SignData(Content(), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        }
    }
}
