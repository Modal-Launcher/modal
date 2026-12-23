using System.Text.Json;
using Avalonia.Threading;
using Modal.Core.Net;
using Modal.ViewModels.Dialogs;
using Velopack;

namespace Modal.Services;

/// <summary>A release on Modal's GitHub marked critical: one this copy must not be used without.</summary>
/// <param name="Notes">What it fixes, as written on GitHub (Markdown).</param>
public sealed record CriticalRelease(string Version, string Title, string Url, string Notes = "");

/// <summary>
/// Locks Modal while a newer release marked <see cref="Marker"/> (in its title or notes on GitHub) is out: a fix too
/// important to wait for someone to click Update. The lock is a dialog that can't be dismissed, with two ways out: get the
/// update now, or close Modal. Looked for at every start (the start-skipping in <see cref="Updater"/> doesn't apply) and
/// every 2 hours. The last critical release seen is kept on disk, so an offline start stays locked too.
/// </summary>
public static class CriticalUpdate
{
    public const string Marker = "[critical]";

    private const string ReleasesApi = "https://api.github.com/repos/Modal-Launcher/modal/releases?per_page=30";
    private const string CacheFile = "critical.json";

    private static AppServices? _services;

    /// <summary>The lock is up: nothing else in Modal can be used (or started) until it's resolved.</summary>
    public static bool IsBlocking { get; private set; }

    public static void Start(AppServices services)
    {
#if DEBUG
        return;
#else
        if (services.IsDemo || _services is not null) return;
        _services = services;
        if (Cached(services) is { } known && IsNewer(known.Version)) Dispatcher.UIThread.Post(() => Block(known));
        _ = RunAsync(services);
#endif
    }

    private static async Task RunAsync(AppServices services)
    {
        while (true)
        {
            try
            {
                if (await LookAsync().ConfigureAwait(false) is { } release)
                {
                    // A lock no one can get past is a way to push an update too: only once the release has waited out
                    // the same day as any update (see ReleaseTrust).
                    if (await ReleaseTrust.ProblemAsync(services.Paths.Root, release.Version, null, null).ConfigureAwait(false) is { } problem)
                    {
                        Log(services, $"Modal {release.Version} is marked critical, but doesn't lock Modal: {problem}");
                        await Task.Delay(Updater.Every).ConfigureAwait(false);
                        continue;
                    }

                    Save(services, release);
                    Dispatcher.UIThread.Post(() => Block(release));
                }
            }
            catch (Exception ex)
            {
                Log(services, "Couldn't look for critical updates: " + ex.Message);
            }
            await Task.Delay(Updater.Every).ConfigureAwait(false);
        }
    }

    /// <summary>The newest release marked critical that's newer than this copy, or null when there's none.</summary>
    public static async Task<CriticalRelease?> LookAsync(CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ReleasesApi);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await ModalHttp.Client.SendAsync(request, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
        return Find(json.RootElement, ModalHttp.LauncherVersion);
    }

    /// <summary>From GitHub's list of releases: the newest published one marked critical that's newer than <paramref name="current"/>.</summary>
    public static CriticalRelease? Find(JsonElement releases, string current)
    {
        if (releases.ValueKind != JsonValueKind.Array || !SemanticVersion.TryParse(current, out var mine)) return null;
        CriticalRelease? best = null;
        SemanticVersion? bestVersion = null;
        foreach (var r in releases.EnumerateArray())
        {
            if (Bool(r, "draft") || Bool(r, "prerelease")) continue;
            var tag = Text(r, "tag_name").TrimStart('v', 'V');
            if (!SemanticVersion.TryParse(tag, out var version) || version <= mine) continue;
            var title = Text(r, "name");
            if (!title.Contains(Marker, StringComparison.OrdinalIgnoreCase) && !Text(r, "body").Contains(Marker, StringComparison.OrdinalIgnoreCase)) continue;
            if (bestVersion is not null && version <= bestVersion) continue;
            var clean = title.Replace(Marker, "", StringComparison.OrdinalIgnoreCase).Trim(' ', '-', '–', ':');
            best = new CriticalRelease(version.ToString(), clean, Updater.ChangelogUrl(version.ToString()),
                Text(r, "body").Replace(Marker, "", StringComparison.OrdinalIgnoreCase).Trim());
            bestVersion = version;
        }
        return best;
    }

    private static void Block(CriticalRelease release)
    {
        if (IsBlocking || _services is not { } services) return;
        IsBlocking = true;
        Log(services, $"Modal {release.Version} is a critical update: Modal is locked until it's in.");
        Updater.Current?.Hurry();
        _ = services.Dialogs.ShowAsync(new CriticalUpdateViewModel(services, release));
    }

    private static bool IsNewer(string version)
        => SemanticVersion.TryParse(version, out var v) && SemanticVersion.TryParse(ModalHttp.LauncherVersion, out var mine) && v > mine;

    private static CriticalRelease? Cached(AppServices services)
    {
        try
        {
            var file = Path.Combine(services.Paths.Root, CacheFile);
            return File.Exists(file) ? JsonSerializer.Deserialize<CriticalRelease>(File.ReadAllText(file)) : null;
        }
        catch
        {
            return null; // looked up again online
        }
    }

    private static void Save(AppServices services, CriticalRelease release)
    {
        try
        {
            File.WriteAllText(Path.Combine(services.Paths.Root, CacheFile), JsonSerializer.Serialize(release));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // locked for this run only
        }
    }

    private static string Text(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static bool Bool(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static void Log(AppServices services, string text)
    {
        try
        {
            File.AppendAllText(Path.Combine(services.Paths.Logs, "modal.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] Updates: {text}{Environment.NewLine}");
        }
        catch
        {
            // logging must never throw
        }
    }
}
