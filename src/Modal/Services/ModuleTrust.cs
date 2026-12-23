using Modal.Core;
using Modal.Core.Modules;
using Modal.Core.Net;
using Modal.Core.Util;

namespace Modal.Services;

/// <summary>
/// Which modules Modal vouches for, and how: built in (made by Modal), or signed (checked by Modal and signed
/// offline with one of <see cref="Keys"/>, the signature travelling inside the module). Modal
/// keeps and publishes no copy of anyone else's module: only these public keys, and a short signed list of fingerprints whose
/// signatures were withdrawn.
/// </summary>
public static class ModuleTrust
{
    /// <summary>
    /// The public halves of the signing keys (key id → SubjectPublicKeyInfo, base64). A new key is added here, never
    /// swapped for an old one, so what was signed before stays verified.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> Keys = new Dictionary<string, string>
    {
        ["2026-1"] = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEQwH/KPJxGd2IwOb5IJ5g06wBa/t3T6dIvNcc0/B9RQNusOg/BKb9psdhYhhexHNA9dahJf0+7E6Ocj3L3Lr1Sw==",
    };

    /// <summary>
    /// Where the withdrawn signatures are published. On GitHub, which Modal already
    /// asks about updates, so no one new learns that Modal is running. Looked at only while a signed module is added,
    /// at most once a day; the copy kept on disk counts while it can't be reached.
    /// </summary>
    public const string RevocationsUrl = "https://raw.githubusercontent.com/Modal-Launcher/modal/main/modules/revoked.json";

    private const string CacheFile = "module-revocations.json";
    private static readonly TimeSpan Every = TimeSpan.FromDays(1);

    private static string? _cache;
    private static HashSet<string> _revoked = new(StringComparer.Ordinal);
    private static DateTimeOffset _issued = DateTimeOffset.MinValue;

    /// <summary>The withdrawn list changed: anything showing a badge should look again.</summary>
    public static event Action? Changed;

    public enum Kind { None, Signed, BuiltIn }

    /// <summary>How Modal stands by this module: built in, signed (and not withdrawn), or not at all.</summary>
    public static Kind Of(ModuleSource source)
    {
        if (ModuleCatalog.IsBuiltIn(source)) return Kind.BuiltIn;
        return IsSigned(source) ? Kind.Signed : Kind.None;
    }

    /// <summary>Signed by Modal, for exactly this code, and not withdrawn.</summary>
    public static bool IsSigned(ModuleSource source) =>
        source.Signature is not null && !source.IsDev && ModuleSignature.Verify(source, Keys) && !IsRevoked(source.Fingerprint);

    public static bool IsRevoked(string fingerprint)
    {
        lock (_revoked) return _revoked.Contains(fingerprint);
    }

    /// <summary>Signed with one of Modal's keys, but the signature has since been withdrawn.</summary>
    public static bool IsWithdrawn(ModuleSource source)
    {
        return source.Signature is not null && ModuleSignature.Verify(source, Keys) && IsRevoked(source.Fingerprint);
    }

    /// <summary>Reads the kept list (at start-up, before any badge is drawn).</summary>
    public static void Load(ModalPaths paths)
    {
        _cache = Path.Combine(paths.Cache, CacheFile);
        try
        {
            if (File.Exists(_cache) && ModalJson.Deserialize<ModuleSignature.Revocations>(File.ReadAllText(_cache)) is { } kept && kept.IsGenuine(Keys))
                Take(kept, save: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            // A damaged copy is fetched again
        }
    }

    /// <summary>Fetches the list when it's due and a signed module is added; a newer genuine one replaces the old.</summary>
    public static async Task RefreshAsync(IEnumerable<ModuleSource> added, CancellationToken ct = default)
    {
        if (_cache is null || !added.Any(m => m.Signature is not null)) return;
        try
        {
            if (File.Exists(_cache) && DateTime.UtcNow - File.GetLastWriteTimeUtc(_cache) < Every) return;
            var list = ModalJson.Deserialize<ModuleSignature.Revocations>(await ModalHttp.GetStringAsync(RevocationsUrl, ct).ConfigureAwait(false));
            // Only one signed by Modal, and never one older than what's kept (an old list can't bring a withdrawn module back)
            if (list is null || !list.IsGenuine(Keys) || list.Issued < _issued) return;
            Take(list, save: true);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            UsageLog.Note("modules", "withdrawn signatures not fetched: " + ex.GetType().Name);
        }
    }

    private static void Take(ModuleSignature.Revocations list, bool save)
    {
        lock (_revoked)
        {
            _revoked = new HashSet<string>(list.Fingerprints, StringComparer.Ordinal);
            _issued = list.Issued;
        }
        if (save && _cache is not null) ModalJson.WriteFile(_cache, list);
        Changed?.Invoke();
    }
}
