using Avalonia.Media.Imaging;
using Modal.Core.Net;
using Modal.Core.Util;

namespace Modal.Services;

/// <summary>
/// Loads remote images (mod icons, skins) with an in-memory LRU and a disk cache, decoding them
/// at display size so long result lists stay light.
/// <para>
/// The memory side is bounded by the pixels it holds, not by a count: a hundred icons are a few megabytes, while one
/// full-size gallery picture can be fifteen. Pictures pushed out are only forgotten here; any still on screen stay
/// alive with their control and go once it does.
/// </para>
/// </summary>
public sealed class ImageCache
{
    /// <summary>Decoded pixels kept for quick reuse (scrolling back, revisiting a page).</summary>
    private const long MemoryBudget = 16L * 1024 * 1024;

    /// <summary>And never more than this many, however small.</summary>
    private const int MemoryLimit = 160;

    private readonly string _directory;
    private readonly Dictionary<string, Bitmap?> _memory = new();
    private readonly LinkedList<string> _order = new();
    private long _bytes;
    private readonly Dictionary<string, Task<Bitmap?>> _inflight = new();
    private readonly SemaphoreSlim _downloads = new(8, 8);
    private readonly object _gate = new();

    public ImageCache(string directory)
    {
        _directory = directory;
        Directory.CreateDirectory(directory);
    }

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Bitmap, object> _trimmed = new();

    /// <summary>True when the bitmap is an icon whose transparent border was cut away (it has see-through parts).</summary>
    public bool HasTransparency(Bitmap bitmap) => _trimmed.TryGetValue(bitmap, out _);

    /// <param name="decodeWidth">Decode to this width (0 = original size, needed for pixel-exact skins).</param>
    /// <param name="trim">
    /// For icons: cut away fully transparent borders so the artwork fills its tile. Many project icons are
    /// drawn small in the middle of a large transparent canvas.
    /// </param>
    public Task<Bitmap?> GetAsync(string url, int decodeWidth = 96, bool trim = false)
    {
        // Local pictures (screenshots, world icons, banners) are keyed with their timestamp, so a changed file reloads.
        var local = IsLocal(url);
        var stamp = local && File.Exists(url) ? File.GetLastWriteTimeUtc(url).Ticks.ToString("x") : "";
        var key = decodeWidth + (trim ? "t|" : "|") + url + "|" + stamp;
        lock (_gate)
        {
            if (_memory.TryGetValue(key, out var cached))
            {
                _order.Remove(key);
                _order.AddFirst(key);
                return Task.FromResult(cached);
            }
            if (_inflight.TryGetValue(key, out var pending)) return pending;

            var task = local ? LoadLocalAsync(url, decodeWidth, stamp, key) : LoadAsync(url, decodeWidth, trim, key);
            _inflight[key] = task;
            return task;
        }
    }

    private async Task<Bitmap?> LoadAsync(string url, int decodeWidth, bool trim, string key)
    {
        Bitmap? bitmap = null;
        try
        {
            var file = FileFor(url);
            if (!File.Exists(file))
            {
                await _downloads.WaitAsync();
                try
                {
                    if (!File.Exists(file)) await DownloadAsync(url, file, CancellationToken.None);
                }
                finally
                {
                    _downloads.Release();
                }
            }

            // An animated icon plays whole (AnimatedImage), so its still frame isn't trimmed either: they'd differ in size.
            if (trim && AnimatedFile(url) is not null) trim = false;
            bitmap = await Task.Run(() =>
            {
                using var stream = File.OpenRead(file);
                // Big pictures (gallery shots, banners) decode straight to the wanted width to save memory.
                if (decodeWidth > 0 && !trim && stream.Length > 400_000)
                    return Bitmap.DecodeToWidth(stream, decodeWidth, BitmapInterpolationMode.HighQuality);
                var full = new Bitmap(stream);
                // Only ever scale down: small pixel-art icons stay crisp and are scaled up when drawn.
                if (decodeWidth > 0 && full.PixelSize.Width > decodeWidth)
                {
                    var height = Math.Max(1, (int)Math.Round(full.PixelSize.Height * (double)decodeWidth / full.PixelSize.Width));
                    var scaled = full.CreateScaledBitmap(new Avalonia.PixelSize(decodeWidth, height), BitmapInterpolationMode.HighQuality);
                    full.Dispose();
                    full = scaled;
                }
                if (!trim) return full;
                var trimmed = TrimTransparentBorder(full);
                if (trimmed is null) return full;
                full.Dispose();
                lock (_gate) _trimmed.AddOrUpdate(trimmed, true);
                return trimmed;
            });
        }
        catch
        {
            bitmap = null; // unsupported format (e.g. SVG) or offline: callers show a placeholder
        }

        Remember(key, bitmap);
        return bitmap;
    }

    /// <summary>Keeps a decoded picture, pushing out the least recently used ones past the budget.</summary>
    private void Remember(string key, Bitmap? bitmap)
    {
        lock (_gate)
        {
            _inflight.Remove(key);
            if (_memory.TryGetValue(key, out var previous))
            {
                _bytes -= SizeOf(previous);
                _order.Remove(key);
            }
            _memory[key] = bitmap;
            _bytes += SizeOf(bitmap);
            _order.AddFirst(key);
            while (_order.Count > 1 && (_bytes > MemoryBudget || _order.Count > MemoryLimit))
            {
                var last = _order.Last!.Value;
                _order.RemoveLast();
                if (_memory.Remove(last, out var gone)) _bytes -= SizeOf(gone);
            }
        }
    }

    private static long SizeOf(Bitmap? bitmap) => bitmap is null ? 0 : (long)bitmap.PixelSize.Width * bitmap.PixelSize.Height * 4;

    /// <summary>Decoded pixels held right now, and how many pictures (for the profiler).</summary>
    public (long Bytes, int Count) Held
    {
        get { lock (_gate) return (_bytes, _memory.Count); }
    }

    /// <summary>Forgets every decoded picture (those on screen stay with their controls). Used while Modal is out of sight.</summary>
    public void Release()
    {
        lock (_gate)
        {
            _memory.Clear();
            _order.Clear();
            _bytes = 0;
        }
    }

    // GIF addresses get their own names: the first version of the compressor kept only one frame of animated ones,
    // so those copies are left behind and the GIF itself is fetched again.
    private string FileFor(string url) =>
        Path.Combine(_directory, Hashing.Sha1(LooksLikeGif(url) ? "animated|" + url : url));

    private static bool LooksLikeGif(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.AbsolutePath.EndsWith(".gif", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The cached file of a picture that animates (a GIF with several frames), once it's downloaded; null for anything
    /// else. Only the first few bytes are read, and whether it animates is remembered.
    /// </summary>
    public string? AnimatedFile(string url)
    {
        if (IsLocal(url)) return null;
        var file = FileFor(url);
        lock (_gate)
            if (_animated.TryGetValue(file, out var known)) return known ? file : null;
        if (!File.Exists(file)) return null; // not downloaded yet: nothing to remember
        bool animated;
        try
        {
            animated = IsGifFile(file) && ImageCompressor.IsAnimated(File.ReadAllBytes(file));
        }
        catch (IOException)
        {
            return null;
        }
        lock (_gate) _animated[file] = animated;
        return animated ? file : null;
    }

    private readonly Dictionary<string, bool> _animated = new();

    private static bool IsGifFile(string file)
    {
        Span<byte> head = stackalloc byte[6];
        using var stream = File.OpenRead(file);
        return stream.Read(head) == 6 && ImageCompressor.Sniff(head) == ImageCompressor.Kind.Gif;
    }

    /// <summary>
    /// A path on this PC rather than a web address. A network path ("\\server\share\icon.png") only counts inside
    /// Modal's own folder: picture addresses come from projects and APIs, and Windows signs in to whatever server such
    /// a path names, giving it a hash of the player's Windows password.
    /// </summary>
    public static bool IsLocal(string url)
    {
        if (!Path.IsPathFullyQualified(url) || url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return false;
        return !Core.Security.SafePaths.IsNetworkPath(url) || AppServices.Current?.Paths.Root is { } root && Core.Security.SafePaths.IsInside(url, root);
    }

    // Big local pictures decode a few at a time, so a grid of screenshots doesn't swamp the CPU.
    private readonly SemaphoreSlim _localDecodes = new(3, 3);

    /// <summary>
    /// Loads a picture from this PC. Small versions of big pictures (screenshot thumbnails) are kept in the disk
    /// cache, so a 2 MB screenshot is only decoded in full once.
    /// </summary>
    private async Task<Bitmap?> LoadLocalAsync(string path, int decodeWidth, string stamp, string key)
    {
        Bitmap? bitmap = null;
        try
        {
            await _localDecodes.WaitAsync();
            try
            {
                bitmap = await Task.Run(() =>
                {
                    if (!File.Exists(path)) return null;
                    if (decodeWidth <= 0) return new Bitmap(path);
                    if (new FileInfo(path).Length <= 200_000)
                    {
                        // Small pictures (world icons): only ever scaled down, so pixel art stays crisp.
                        var full = new Bitmap(path);
                        if (full.PixelSize.Width <= decodeWidth) return full;
                        var height = Math.Max(1, (int)Math.Round(full.PixelSize.Height * (double)decodeWidth / full.PixelSize.Width));
                        var scaled = full.CreateScaledBitmap(new Avalonia.PixelSize(decodeWidth, height), BitmapInterpolationMode.HighQuality);
                        full.Dispose();
                        return scaled;
                    }
                    var thumb = Path.Combine(_directory, "thumbs", Hashing.Sha1(path + "|" + stamp + "|" + decodeWidth) + ".webp");
                    if (File.Exists(thumb))
                    {
                        try
                        {
                            return new Bitmap(thumb);
                        }
                        catch
                        {
                            File.Delete(thumb); // damaged: make it again below
                        }
                    }
                    Bitmap decoded;
                    using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                        decoded = Bitmap.DecodeToWidth(stream, decodeWidth, BitmapInterpolationMode.HighQuality);
                    {
                        try
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(thumb)!);
                            var temp = $"{thumb}.{Guid.NewGuid():N}.tmp";
                            // Encoded as PNG, then stored as high-quality WebP (a screenshot is photo-like).
                            using (var png = new MemoryStream())
                            {
#pragma warning disable CS0618 // PNG defaults are what we want here
                                decoded.Save(png);
#pragma warning restore CS0618
                                File.WriteAllBytes(temp, ImageCompressor.Shrink(png.ToArray()));
                            }
                            File.Move(temp, thumb, overwrite: true);
                        }
                        catch
                        {
                            // the thumbnail is only a speed-up
                        }
                    }
                    return decoded;
                });
            }
            finally
            {
                _localDecodes.Release();
            }
        }
        catch
        {
            bitmap = null;
        }

        Remember(key, bitmap);
        return bitmap;
    }

    /// <summary>Bigger than any icon, gallery shot or animated banner: a picture past it isn't loaded (it'd fill memory).</summary>
    private const int MaxDownload = 32 * 1024 * 1024;

    private static async Task DownloadAsync(string url, string file, CancellationToken ct)
    {
        using var response = await ModalHttp.Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > MaxDownload) throw new InvalidDataException("The picture is too big.");
        using var memory = new MemoryStream();
        await using (var stream = await response.Content.ReadAsStreamAsync(ct))
        {
            var buffer = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(buffer, ct)) > 0)
            {
                if (memory.Length + read > MaxDownload) throw new InvalidDataException("The picture is too big.");
                memory.Write(buffer, 0, read);
            }
        }
        var bytes = memory.ToArray();
        // PNG and GIF go to disk as WebP (lossless for artwork); see ImageCompressor.
        bytes = await Task.Run(() => ImageCompressor.Shrink(bytes), ct);
        // A unique temp name: the same picture can be fetched by a page and by a prefetch at once.
        var temp = $"{file}.{Guid.NewGuid():N}.tmp";
        await File.WriteAllBytesAsync(temp, bytes, ct);
        File.Move(temp, file, overwrite: true);
    }

    /// <summary>
    /// Once per cache: re-encodes pictures downloaded before compression existed, in the background, one at a time and
    /// a little while after start-up so it never competes with the window opening.
    /// </summary>
    public void CompressExistingInBackground()
    {
        var marker = Path.Combine(_directory, "compressed-v1");
        if (File.Exists(marker)) return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(20));
            if (!Directory.Exists(_directory)) return;
            // Screenshot thumbnails used to be PNG; they're WebP now and the old ones are never read again.
            var thumbs = Path.Combine(_directory, "thumbs");
            if (Directory.Exists(thumbs))
                foreach (var old in Directory.EnumerateFiles(thumbs, "*.png"))
                    try { File.Delete(old); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            foreach (var file in Directory.EnumerateFiles(_directory))
            {
                if (Path.GetExtension(file).Length > 0) continue; // temp files and the marker; cached pictures have no extension
                try
                {
                    var original = await File.ReadAllBytesAsync(file);
                    var smaller = ImageCompressor.Shrink(original);
                    if (ReferenceEquals(smaller, original)) continue;
                    var temp = $"{file}.{Guid.NewGuid():N}.tmp";
                    await File.WriteAllBytesAsync(temp, smaller);
                    File.Move(temp, file, overwrite: true);
                }
                catch (IOException)
                {
                    // being read right now: it stays as it is, which is fine
                }
                catch (UnauthorizedAccessException)
                {
                }
                await Task.Delay(5); // gentle on the disk and the CPU
            }
            try { await File.WriteAllTextAsync(marker, DateTime.UtcNow.ToString("O")); } catch (IOException) { }
        });
    }

    /// <summary>Whether the picture is already downloaded (showing it then needs no network at all).</summary>
    public bool IsOnDisk(string url) => File.Exists(FileFor(url));

    /// <summary>
    /// Downloads a picture to the disk cache without decoding it, outside the on-screen download slots so it never
    /// holds up pictures being looked at. True when it's there (or already was).
    /// </summary>
    public async Task<bool> PrefetchAsync(string url, CancellationToken ct)
    {
        var file = FileFor(url);
        if (File.Exists(file)) return true;
        try
        {
            await DownloadAsync(url, file, ct);
            return true;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return false;
        }
    }

    /// <summary>
    /// Returns a copy without the fully transparent rows and columns around the artwork, or null when there's
    /// nothing worth trimming (opaque images, or less than ~6% border).
    /// </summary>
    private static unsafe Bitmap? TrimTransparentBorder(Bitmap source)
    {
        var size = source.PixelSize;
        if (size.Width < 4 || size.Height < 4) return null;
        var stride = size.Width * 4;
        var pixels = new byte[stride * size.Height];
        fixed (byte* p = pixels)
        {
            try
            {
                source.CopyPixels(new Avalonia.PixelRect(size), (IntPtr)p, pixels.Length, stride);
            }
            catch
            {
                return null; // not a 32-bit format we can read
            }
        }

        // Alpha is the 4th byte in both BGRA and RGBA.
        int minX = size.Width, minY = size.Height, maxX = -1, maxY = -1;
        for (var y = 0; y < size.Height; y++)
        {
            var row = y * stride;
            for (var x = 0; x < size.Width; x++)
            {
                if (pixels[row + x * 4 + 3] <= 12) continue;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
        }
        if (maxX < 0) return null;

        // Keep the artwork's own aspect, but make the crop square around it so tiles stay balanced.
        var w = maxX - minX + 1;
        var h = maxY - minY + 1;
        var side = Math.Max(w, h);
        if (side > size.Width * 0.94 && side > size.Height * 0.94) return null;
        var left = Math.Clamp(minX - (side - w) / 2, 0, Math.Max(0, size.Width - side));
        var top = Math.Clamp(minY - (side - h) / 2, 0, Math.Max(0, size.Height - side));
        var cropW = Math.Min(side, size.Width - left);
        var cropH = Math.Min(side, size.Height - top);

        var format = source.Format ?? Avalonia.Platform.PixelFormat.Bgra8888;
        var result = new WriteableBitmap(new Avalonia.PixelSize(cropW, cropH), source.Dpi, format,
            source.AlphaFormat ?? Avalonia.Platform.AlphaFormat.Premul);
        using var fb = result.Lock();
        for (var y = 0; y < cropH; y++)
        {
            var srcOffset = (top + y) * stride + left * 4;
            System.Runtime.InteropServices.Marshal.Copy(pixels, srcOffset, fb.Address + y * fb.RowBytes, cropW * 4);
        }
        return result;
    }
}
