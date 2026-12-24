using System.Globalization;
using System.Text.Json;
using Modal.Core.Net;
using Velopack;

namespace Modal.Services;

/// <summary>
/// Holds every update back for <see cref="Hold"/>, so that someone who takes over the GitHub account, or the PC releases
/// are made from, can't push a harmful update straight to everyone.
/// </summary>
/// <remarks>
/// GitHub emails the account when a release comes out, so one that shouldn't be there gets noticed and taken down within
/// the day, before any copy has put it in. Two clocks, both of which have to say a day:
/// <list type="bullet">
/// <item>GitHub's: since the release was published, or since its update files were last uploaded if that's later
/// (measured against the Date of GitHub's own answer).</item>
/// <item>This copy's own: since it first saw that exact package (version and SHA-256) offered. Nothing on GitHub can wind
/// this one forward: renaming an old release to a new version, or swapping a file, still waits a full day. The delta
/// packages an update is put together from count too: they can come from any older release, and Velopack doesn't check
/// that what they make is the package the release named.</item>
/// </list>
/// It covers updates found on their own, "Check for updates" and critical-update locks alike.
/// </remarks>
public static class ReleaseTrust
{
    public static readonly TimeSpan Hold = TimeSpan.FromHours(24);

    private const string ReleaseApi = "https://api.github.com/repos/Modal-Launcher/modal/releases/tags/v";
    private const string SeenFile = "update-hold.json";

    /// <summary>Null when <paramref name="update"/> may be downloaded and put in; otherwise why not yet, for the log.</summary>
    public static Task<string?> ProblemAsync(string root, UpdateInfo update, CancellationToken ct = default)
        => ProblemAsync(root, update.TargetFullRelease.Version.ToString(), update.TargetFullRelease.FileName, Packages(update), ct);

    /// <summary>Null when version <paramref name="version"/> may lock Modal until it's in; otherwise why not yet.</summary>
    public static Task<string?> ProblemAsync(string root, string version, CancellationToken ct = default)
        => ProblemAsync(root, version, null, new[] { version }, ct);

    /// <summary>
    /// Everything downloaded for <paramref name="update"/>, as <see cref="SeenFor"/> knows it: its package, and the deltas
    /// it may be put together from. By the checksum Velopack will hold each to (SHA-1 only when there's no SHA-256).
    /// </summary>
    public static IReadOnlyList<string> Packages(UpdateInfo update)
    {
        static string Sum(VelopackAsset a) => string.IsNullOrEmpty(a.SHA256) ? "sha1 " + a.SHA1 : a.SHA256;
        return update.DeltasToTarget.Select(d => $"{d.Version} delta {Sum(d)}")
            .Prepend($"{update.TargetFullRelease.Version} {Sum(update.TargetFullRelease)}").ToList();
    }

    private static async Task<string?> ProblemAsync(string root, string version, string? package, IReadOnlyList<string> packages, CancellationToken ct)
    {
        // This copy's clocks first: each starts now if that package is new to it (ToList: all of them are noted at once)
        var seenFor = packages.Select(p => SeenFor(Path.Combine(root, SeenFile), p, DateTimeOffset.UtcNow)).ToList().Min();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, ReleaseApi + version);
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await ModalHttp.Client.SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return $"Couldn't look up Modal {version}'s release (HTTP {(int)response.StatusCode}): it waits.";
            var now = response.Headers.Date ?? DateTimeOffset.UtcNow;
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            if (Age(json.RootElement, version, package, now) is not { } age)
                return $"Modal {version} isn't a published release of that version: it isn't put in.";
            var wait = age < seenFor ? age : seenFor;
            return wait < Hold
                ? $"Modal {version} has been out for {Math.Max(0, wait.TotalHours):0.#} h: updates wait {Hold.TotalHours:0} h."
                : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return $"Couldn't look up Modal {version}'s release ({ex.Message}): it waits.";
        }
    }

    /// <summary>
    /// How long a GitHub release (as the releases API gives it) has been out as it is, at <paramref name="now"/>: since
    /// the latest of its publishing and the uploads of its update files (.nupkg, releases.*.json and
    /// <paramref name="package"/>). Null when it isn't a published release of <paramref name="version"/>.
    /// </summary>
    public static TimeSpan? Age(JsonElement release, string version, string? package, DateTimeOffset now)
    {
        if (Bool(release, "draft") || Bool(release, "prerelease")) return null;
        if (!string.Equals(Text(release, "tag_name").TrimStart('v', 'V'), version, StringComparison.OrdinalIgnoreCase)) return null;
        if (Time(release, "published_at") is not { } latest) return null;
        if (release.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            foreach (var asset in assets.EnumerateArray())
            {
                var name = Text(asset, "name");
                var counts = name.StartsWith("releases.", StringComparison.OrdinalIgnoreCase)
                    || name.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase)
                    || (package is not null && string.Equals(name, package, StringComparison.OrdinalIgnoreCase));
                if (!counts) continue;
                foreach (var field in new[] { "created_at", "updated_at" })
                    if (Time(asset, field) is { } at && at > latest) latest = at;
            }
        return now - latest;
    }

    /// <summary>
    /// How long this copy has known <paramref name="key"/> (a version and its package's SHA-256), noting it as seen
    /// <paramref name="now"/> the first time. Zero when the note can't be read or written, or the clock went back.
    /// </summary>
    public static TimeSpan SeenFor(string file, string key, DateTimeOffset now)
    {
        lock (Gate)
        {
            var seen = new Dictionary<string, DateTimeOffset>();
            try
            {
                if (File.Exists(file))
                    seen = JsonSerializer.Deserialize<Dictionary<string, DateTimeOffset>>(File.ReadAllText(file)) ?? seen;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                // starts over: every update waits its day again
            }
            if (!seen.TryGetValue(key, out var first) || first > now)
            {
                seen[key] = now;
                // The last few are plenty: one per version offered, and up to ten deltas with it
                foreach (var old in seen.OrderByDescending(p => p.Value).Skip(200).Select(p => p.Key).ToList()) seen.Remove(old);
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    var temp = file + ".tmp";
                    File.WriteAllText(temp, JsonSerializer.Serialize(seen));
                    File.Move(temp, file, overwrite: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // not noted: it's seen as new again next time, which only waits longer
                }
                return TimeSpan.Zero;
            }
            return now - first;
        }
    }

    private static readonly object Gate = new();

    private static DateTimeOffset? Time(JsonElement e, string name)
        => DateTimeOffset.TryParse(Text(e, name), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;

    private static string Text(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static bool Bool(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}
