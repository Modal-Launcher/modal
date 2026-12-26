using System.Security.Cryptography;
using Modal.Core.Security;
using Modal.Core.Util;

namespace Modal.Core.Net;

public sealed record DownloadItem(string Url, string Path, string? Sha1 = null, long? Size = null);

public readonly record struct DownloadProgress(int CompletedFiles, int TotalFiles, long BytesDone, long BytesTotal)
{
    public double Fraction => BytesTotal > 0 ? Math.Clamp((double)BytesDone / BytesTotal, 0, 1)
        : TotalFiles > 0 ? (double)CompletedFiles / TotalFiles : 1;
}

/// <summary>
/// Downloads many files in parallel. Files that already exist with the expected size (or hash, when
/// no size is known) are skipped, every download is verified against its SHA-1 when one is given,
/// and files are written to a temporary name first so a cancelled download never looks complete.
/// </summary>
public static class Downloader
{
    private const long UnknownSizeEstimate = 64 * 1024;

    public static int DefaultParallelism { get; set; } = 16;

    /// <summary>
    /// The player's CurseForge API key, sent as x-api-key on downloads from CurseForge's file servers (*.forgecdn.net),
    /// which need one since 16 July 2026. No other host ever gets it.
    /// </summary>
    public static Func<string?>? CurseForgeApiKey { get; set; }

    private const int MaxRedirects = 5;

    public static bool IsValid(string path, string? sha1, long? size)
    {
        var info = new FileInfo(path);
        if (!info.Exists) return false;
        if (size is > 0) return info.Length == size;
        if (!string.IsNullOrEmpty(sha1)) return Hashing.Sha1Matches(path, sha1);
        return info.Length > 0;
    }

    public static async Task DownloadAsync(
        IEnumerable<DownloadItem> items,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken ct = default,
        int? parallelism = null)
    {
        var pending = items
            .GroupBy(i => System.IO.Path.GetFullPath(i.Path), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .Where(i => !IsValid(i.Path, i.Sha1, i.Size))
            .ToList();

        if (pending.Count == 0)
        {
            progress?.Report(new DownloadProgress(0, 0, 0, 0));
            return;
        }

        long bytesTotal = pending.Sum(i => i.Size is > 0 ? i.Size.Value : UnknownSizeEstimate);
        long bytesDone = 0;
        int filesDone = 0;
        long lastReport = 0;

        void Report(bool force = false)
        {
            var now = Environment.TickCount64;
            if (!force && now - Interlocked.Read(ref lastReport) < 100) return;
            Interlocked.Exchange(ref lastReport, now);
            progress?.Report(new DownloadProgress(Volatile.Read(ref filesDone), pending.Count,
                Math.Min(Interlocked.Read(ref bytesDone), bytesTotal), bytesTotal));
        }

        Report(force: true);

        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = parallelism ?? DefaultParallelism,
            CancellationToken = ct,
        };

        await Parallel.ForEachAsync(pending, options, async (item, token) =>
        {
            long counted = 0;
            await DownloadFileAsync(item, token, delta =>
            {
                counted += delta;
                Interlocked.Add(ref bytesDone, delta);
                Report();
            });

            // Reconcile estimated sizes so the bar always ends at 100%.
            var expected = item.Size is > 0 ? item.Size.Value : UnknownSizeEstimate;
            if (counted != expected) Interlocked.Add(ref bytesDone, expected - counted);
            Interlocked.Increment(ref filesDone);
            Report();
        });

        Report(force: true);
    }

    public static Task DownloadFileAsync(DownloadItem item, CancellationToken ct = default)
        => DownloadFileAsync(item, ct, null);

    /// <summary>
    /// Only over HTTPS: what's downloaded here is run (game, libraries, mods, Java), so it mustn't be swappable on the
    /// way. An old "http://" address (some version files still have them) is asked for over HTTPS instead.
    /// </summary>
    private static string SecureUrl(string url)
    {
        if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) url = "https://" + url["http://".Length..];
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
            ? url
            : throw new IOException($"Modal only downloads over HTTPS, so it didn't fetch {System.IO.Path.GetFileName(url)}.");
    }

    private static async Task DownloadFileAsync(DownloadItem item, CancellationToken ct, Action<long>? onBytes)
    {
        var url = SecureUrl(item.Url);
        MalwareGuard.RequireDownload(url, item.Sha1);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(item.Path)!);
        var temp = item.Path + "." + Guid.NewGuid().ToString("N")[..8] + ".part";
        Exception? lastError = null;

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            long received = 0;
            try
            {
                using var response = await GetAsync(url, ct);
                await ModalHttp.EnsureSuccessAsync(response, ct);

                using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
                await using (var source = await response.Content.ReadAsStreamAsync(ct))
                await using (var target = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                {
                    var buffer = new byte[81920];
                    int read;
                    while ((read = await source.ReadAsync(buffer, ct)) > 0)
                    {
                        await target.WriteAsync(buffer.AsMemory(0, read), ct);
                        sha1.AppendData(buffer, 0, read);
                        received += read;
                        onBytes?.Invoke(read);
                    }
                }

                var actual = Convert.ToHexString(sha1.GetHashAndReset()).ToLowerInvariant();
                if (!string.IsNullOrEmpty(item.Sha1) && !string.Equals(actual, item.Sha1, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Checksum mismatch for {System.IO.Path.GetFileName(item.Path)}");
                MalwareGuard.RequireDownload(url, actual); // (not every platform says a file's hash beforehand)

                File.Move(temp, item.Path, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is MalwareBlockedException || ex is OperationCanceledException && ct.IsCancellationRequested)
            {
                TryDelete(temp);
                throw;
            }
            catch (Exception ex)
            {
                lastError = ex;
                onBytes?.Invoke(-received);
                TryDelete(temp);
                if (attempt < 3) await Task.Delay(500 * attempt, ct);
            }
        }

        throw new IOException($"Failed to download {item.Url}: {lastError?.Message}", lastError);
    }

    /// <summary>
    /// Fetches a file, adding the CurseForge key on CurseForge's file servers. Those requests follow redirects by hand, so
    /// the key only goes to a forgecdn.net host and every hop stays on HTTPS.
    /// </summary>
    private static async Task<HttpResponseMessage> GetAsync(string url, CancellationToken ct)
    {
        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            var key = CurseForgeKeyFor(url);
            if (key is null)
                return await ModalHttp.Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Add("x-api-key", key);
            var response = await ModalHttp.NoRedirectClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
            {
                response.Dispose();
                url = SecureUrl(new Uri(new Uri(url), location).AbsoluteUri);
                continue;
            }
            return response;
        }
        throw new IOException($"Too many redirects for {System.IO.Path.GetFileName(url)}.");
    }

    /// <summary>The key to send to <paramref name="url"/>: only over HTTPS to forgecdn.net or one of its subdomains.</summary>
    public static string? CurseForgeKeyFor(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return null;
        var host = uri.IdnHost.TrimEnd('.');
        if (!host.Equals("forgecdn.net", StringComparison.OrdinalIgnoreCase)
            && !host.EndsWith(".forgecdn.net", StringComparison.OrdinalIgnoreCase)) return null;
        var key = CurseForgeApiKey?.Invoke()?.Trim();
        return string.IsNullOrEmpty(key) ? null : key;
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* best effort */ }
    }
}
