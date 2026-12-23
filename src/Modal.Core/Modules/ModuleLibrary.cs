using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Modal.Core.Modules;

/// <summary>
/// The module library: modules/library.json in Modal's repository, which Discover › Modules reads, so a new module (or a
/// new version of one that comes with Modal) is there without a new Modal. It's signed like the modules themselves, with
/// a key that isn't on GitHub: whoever could change the file there still couldn't put anything in Discover.
/// </summary>
/// <remarks>
/// It holds what a card needs (each module's module.json, tags, where its file is and its fingerprint). The module itself
/// is downloaded when it's added, and has to be exactly the one the library names, signed as well.
/// </remarks>
public sealed class ModuleLibrary
{
    public const int MaxBytes = 2 * 1024 * 1024;
    private const int MaxModules = 1000;
    private const string Prefix = "modal-module-library/1\n";

    private static readonly Regex FileName = new(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,150}\.modalmodule$", RegexOptions.CultureInvariant);
    private static readonly Regex Hash = new("^[0-9a-f]{64}$", RegexOptions.CultureInvariant);

    /// <param name="File">A file beside library.json, or an https:// address (the author's own release).</param>
    /// <param name="Fingerprint">What the downloaded module's has to be (<see cref="ModuleSource.Fingerprint"/>).</param>
    public sealed record Entry(ModuleManifest Manifest, string File, string Fingerprint, IReadOnlyList<string> Tags)
    {
        /// <summary>Where to download it, with library.json at <paramref name="library"/>.</summary>
        public Uri Address(Uri library) => new(library, File);
    }

    /// <summary>When it was signed: an older one never replaces a newer one.</summary>
    public DateTimeOffset Issued { get; private init; }

    /// <summary>What this Modal can run, at most one of each (the newest version of it this Modal can run).</summary>
    public IReadOnlyList<Entry> Modules { get; private init; } = Array.Empty<Entry>();

    /// <summary>Ids that aren't offered any more, also when they come with Modal.</summary>
    public IReadOnlyCollection<string> Removed { get; private init; } = Array.Empty<string>();

    /// <summary>
    /// Reads library.json. Null unless one of <paramref name="keys"/> signed exactly this. A module this Modal can't run
    /// or read (made for a newer one) is left out, and the rest still counts.
    /// </summary>
    public static ModuleLibrary? Read(string json, IReadOnlyDictionary<string, string> keys)
    {
        if (json.Length > MaxBytes) return null;
        try
        {
            using var doc = JsonDocument.Parse(json.TrimStart('\uFEFF'));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !IsGenuine(root, keys)) return null;
            if (!root.TryGetProperty("issued", out var at) || !at.TryGetDateTimeOffset(out var issued)) return null;
            var modules = new List<Entry>();
            if (root.TryGetProperty("modules", out var list) && list.ValueKind == JsonValueKind.Array)
                foreach (var item in list.EnumerateArray().Take(MaxModules))
                {
                    if (ReadEntry(item) is not { } entry) continue;
                    var same = modules.FindIndex(m => m.Manifest.Id == entry.Manifest.Id);
                    if (same < 0) modules.Add(entry);
                    else if (ModuleVersions.IsNewer(entry.Manifest.Version, modules[same].Manifest.Version)) modules[same] = entry;
                }
            return new ModuleLibrary { Issued = issued, Modules = modules, Removed = Strings(root, "removed").ToHashSet(StringComparer.Ordinal) };
        }
        catch (Exception ex) when (ex is JsonException or FormatException or CryptographicException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private static Entry? ReadEntry(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("module", out var module)) return null;
        var file = Text(item, "file");
        var fingerprint = Text(item, "fingerprint");
        if (!IsFile(file) || !Hash.IsMatch(fingerprint)) return null;
        try
        {
            var manifest = ModuleManifest.Parse(module.GetRawText());
            return manifest.IsSupported ? new Entry(manifest, file, fingerprint, Strings(item, "tags").Take(4).ToList()) : null;
        }
        catch (ModuleException)
        {
            return null; // made for a newer Modal
        }
    }

    /// <summary>A file's name beside library.json, or an https:// address on the internet.</summary>
    public static bool IsFile(string file) => FileName.IsMatch(file) || ModuleManifest.IsSiteAddress(file);

    private static string Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    private static IEnumerable<string> Strings(JsonElement e, string name) => e.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
        ? list.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!) : Enumerable.Empty<string>();

    // ------------------------------------------------------------------ the signature

    private static bool IsGenuine(JsonElement root, IReadOnlyDictionary<string, string> keys)
    {
        if (!keys.TryGetValue(Text(root, "key"), out var publicKey)) return false;
        var signature = Convert.FromBase64String(Text(root, "signature"));
        if (signature.Length != 64) return false;
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
        return ecdsa.KeySize == 256 && ecdsa.VerifyData(Content(root), signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }

    /// <summary>Signs a library (the signing tool, with the private key), putting key and signature in it.</summary>
    public static string Sign(JsonObject library, ECDsa privateKey, string keyId)
    {
        library.Remove("signature");
        library["key"] = keyId;
        library["issued"] = DateTimeOffset.UtcNow;
        using var doc = JsonDocument.Parse(library.ToJsonString());
        library["signature"] = Convert.ToBase64String(privateKey.SignData(Content(doc.RootElement), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        return library.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n";
    }

    /// <summary>
    /// What's signed: everything in the file but the signature (also what this Modal doesn't know about), written one
    /// fixed way, so line endings and spacing don't matter and nothing in it can be read as something else.
    /// </summary>
    private static byte[] Content(JsonElement root)
    {
        var text = new StringBuilder(Prefix);
        Write(root, text, top: true);
        return Encoding.UTF8.GetBytes(text.ToString());
    }

    private static void Write(JsonElement e, StringBuilder to, bool top = false)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                to.Append('{');
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var p in e.EnumerateObject())
                {
                    // The same name twice could be read one way here and another way elsewhere
                    if (!seen.Add(p.Name)) throw new FormatException("A name is there twice.");
                    if (top && p.Name == "signature") continue;
                    Write(p.Name, to);
                    Write(p.Value, to);
                }
                to.Append('}');
                break;
            case JsonValueKind.Array:
                to.Append('[');
                foreach (var item in e.EnumerateArray()) Write(item, to);
                to.Append(']');
                break;
            case JsonValueKind.String: Write(e.GetString()!, to); break;
            default: to.Append(e.GetRawText()).Append(';'); break; // a number, true, false or null
        }
    }

    /// <summary>Its length first, so where one ends and the next begins is never in question.</summary>
    private static void Write(string text, StringBuilder to) => to.Append('"').Append(text.Length).Append(':').Append(text);
}
