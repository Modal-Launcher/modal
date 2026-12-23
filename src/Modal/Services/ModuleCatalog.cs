using System.Reflection;
using Modal.Core;
using Modal.Core.Modules;
using Modal.Core.Net;
using Modal.Core.Util;

namespace Modal.Services;

/// <summary>
/// Discover › Modules: the modules that come with Modal (src/Modal/ModuleCatalog, one folder each, listed in
/// catalog.json), and the library in Modal's repository (<see cref="ModuleLibrary"/>), which adds new ones and newer
/// versions without a new Modal. Adding one goes through the same review of what it may do as any module.
/// </summary>
public static class ModuleCatalog
{
    /// <summary>
    /// The library. On GitHub, which Modal already asks about updates. Read when
    /// Discover › Modules is opened; the copy kept on disk is shown while it can't be reached.
    /// </summary>
    public const string LibraryUrl = "https://raw.githubusercontent.com/Modal-Launcher/modal/main/modules/library.json";

    private const string CacheFile = "module-library.json";
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(10);

    /// <summary>A module to add: here already (<paramref name="BuiltIn"/>), or in the library, to download.</summary>
    public sealed record Entry(ModuleManifest Manifest, IReadOnlyList<string> Tags, ModuleSource? BuiltIn = null, ModuleLibrary.Entry? Listed = null);

    private sealed record Listing(string Folder, List<string>? Tags);

    private static IReadOnlyList<Entry>? _builtIn;
    private static ModuleLibrary? _library;
    private static string? _cache;
    private static DateTime _looked;

    /// <summary>What comes with this Modal.</summary>
    private static IReadOnlyList<Entry> BuiltIn => _builtIn ??= Load();

    /// <summary>The library changed: Discover shows the new list. (On any thread.)</summary>
    public static event Action? Changed;

    /// <summary>
    /// What Discover shows: the modules that come with Modal, each in its newest version, then the library's others.
    /// </summary>
    public static IReadOnlyList<Entry> All
    {
        get
        {
            if (_library is not { } library) return BuiltIn;
            var listed = library.Modules.Where(m => !ModuleTrust.IsRevoked(m.Fingerprint)).ToDictionary(m => m.Manifest.Id);
            var all = new List<Entry>();
            foreach (var entry in BuiltIn)
                all.Add(listed.Remove(entry.Manifest.Id, out var newer) && ModuleVersions.IsNewer(newer.Manifest.Version, entry.Manifest.Version)
                    ? new Entry(newer.Manifest, newer.Tags.Count > 0 ? newer.Tags : entry.Tags, Listed: newer) : entry);
            all.AddRange(library.Modules.Where(m => listed.ContainsKey(m.Manifest.Id)).Select(m => new Entry(m.Manifest, m.Tags, Listed: m)));
            return all.Where(e => !library.Removed.Contains(e.Manifest.Id)).ToList();
        }
    }

    /// <summary>
    /// Whether this is a module made by Modal: exactly one that comes with it (the same id, version and code), or one
    /// under app.modal. that Modal signed. Never earned by what a module says about itself (anyone can write
    /// "author": "Modal").
    /// </summary>
    public static bool IsBuiltIn(ModuleSource source) => BuiltIn.Any(e => e.BuiltIn!.IsSameAs(source))
        || IsOurs(source.Manifest.Id) && ModuleTrust.IsSigned(source);

    private static bool IsOurs(string id) => id.StartsWith("app.modal.", StringComparison.Ordinal);

    /// <summary>
    /// The check mark: built in, or signed by Modal (<see cref="ModuleTrust"/>). Earned by the exact code alone.
    /// </summary>
    public static bool IsVerified(ModuleSource source) => ModuleTrust.Of(source) != ModuleTrust.Kind.None;

    /// <summary>Ids under app.modal. are Modal's: a file using one that isn't the real thing is turned down.</summary>
    public static ModuleSource RefuseImpostor(ModuleSource source) =>
        IsOurs(source.Manifest.Id) && !IsBuiltIn(source)
            ? throw new ModuleException("That id belongs to a module made by Modal, and this isn't it.")
            : source;

    // ------------------------------------------------------------ the library

    /// <summary>Reads the kept copy (at start-up).</summary>
    public static void Load(ModalPaths paths)
    {
        _cache = Path.Combine(paths.Cache, CacheFile);
        try
        {
            if (File.Exists(_cache)) Take(File.ReadAllText(_cache));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // It's fetched again
        }
    }

    /// <summary>Fetches the library (Discover › Modules was opened), at most every ten minutes. Quiet when it can't be reached.</summary>
    public static async Task RefreshAsync()
    {
        if (_cache is null || DateTime.UtcNow - _looked < Every) return;
        _looked = DateTime.UtcNow;
        try
        {
            var json = System.Text.Encoding.UTF8.GetString(await _fetch(new Uri(LibraryUrl), ModuleLibrary.MaxBytes).ConfigureAwait(false));
            if (Take(json)) await File.WriteAllTextAsync(_cache, json).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ModuleException or HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
        {
            UsageLog.Note("modules", "library not fetched: " + ex.Message);
        }
    }

    /// <summary>Uses a library, if Modal signed it and it's newer than the one in use (an old one can't bring back what was taken out).</summary>
    private static bool Take(string json)
    {
        if (ModuleLibrary.Read(json, ModuleTrust.Keys) is not { } library || _library is { } now && library.Issued <= now.Issued) return false;
        _library = library;
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// The module behind a card, downloaded if it isn't here. It has to be exactly the one the library names, and signed.
    /// Throws <see cref="ModuleException"/> saying what's wrong.
    /// </summary>
    public static async Task<ModuleSource> GetAsync(Entry entry)
    {
        if (entry.BuiltIn is { } here) return here;
        var listed = entry.Listed!;
        var path = Path.Combine(Path.GetTempPath(), "modal-module-" + Guid.NewGuid().ToString("N") + ModuleStore.Extension);
        try
        {
            await File.WriteAllBytesAsync(path, await _fetch(listed.Address(new Uri(LibraryUrl)), 10 * 1024 * 1024).ConfigureAwait(false)).ConfigureAwait(false);
            return Check(listed, ModuleStore.ReadPackage(path));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new ModuleException(ex is TaskCanceledException ? "The download took too long." : "Check your internet connection and try again.");
        }
        finally
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    /// <summary>What was downloaded is what the library names, to the last byte, and Modal's signature on it still stands.</summary>
    private static ModuleSource Check(ModuleLibrary.Entry listed, ModuleSource source) =>
        source.Fingerprint == listed.Fingerprint && source.Manifest.Id == listed.Manifest.Id && ModuleTrust.IsSigned(source)
            ? source
            : throw new ModuleException("What was downloaded isn't the module Modal checked, so it wasn't added.");

    private static Func<Uri, int, Task<byte[]>> _fetch = FetchAsync;

    private static async Task<byte[]> FetchAsync(Uri url, int max)
    {
        using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var response = await ModalHttp.Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, patience.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw new ModuleException($"{url.IdnHost} answered with an error ({(int)response.StatusCode}).");
        await using var stream = await response.Content.ReadAsStreamAsync(patience.Token).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, patience.Token).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > max) throw new ModuleException("It's far bigger than it should be.");
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    // ------------------------------------------------------------ what comes with Modal

    private static IReadOnlyList<Entry> Load()
    {
        var list = new List<Entry>();
        var listings = ModalJson.Deserialize<List<Listing>>(Read("catalog.json") ?? "[]") ?? new();
        foreach (var listing in listings)
        {
            try
            {
                var json = Read($"{listing.Folder}/module.json") ?? throw new ModuleException("missing module.json");
                var manifest = ModuleManifest.Parse(json);
                var code = Read($"{listing.Folder}/{manifest.Main}") ?? throw new ModuleException($"missing {manifest.Main}");
                var files = ModuleStore.ReadFiles(manifest, name => Open($"{listing.Folder}/{name}"));
                list.Add(new Entry(manifest, listing.Tags ?? new(), new ModuleSource(manifest, code) { ManifestJson = json, Files = files }));
            }
            catch (ModuleException ex)
            {
                UsageLog.Note("modules", $"catalog entry {listing.Folder} left out: {ex.Message}");
            }
        }
        return list;
    }

    private static string? Read(string path)
    {
        using var stream = Open(path);
        if (stream is null) return null;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().TrimStart('\uFEFF');
    }

    private static Stream? Open(string path)
    {
        // Resource names keep the folder's separator as it was on the PC that built Modal
        var assembly = Assembly.GetExecutingAssembly();
        var name = assembly.GetManifestResourceNames()
            .FirstOrDefault(n => n.Replace('\\', '/').Equals("Modal.ModuleCatalog/" + path, StringComparison.OrdinalIgnoreCase));
        return name is null ? null : assembly.GetManifestResourceStream(name);
    }
}
