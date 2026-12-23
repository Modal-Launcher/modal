using Modal.Core.Servers;
using SkiaSharp;

namespace Modal.Services;

/// <summary>Makes a server's picture into the one Minecraft shows beside its message of the day: 64 × 64, PNG.</summary>
public static class ServerIconPicture
{
    /// <summary>
    /// The middle square of the picture, as Modal's own tile shows it (an animated one's first frame). Null when it
    /// can't be read.
    /// </summary>
    public static byte[]? ForServerList(byte[] picture)
    {
        using var source = SKBitmap.Decode(picture);
        if (source is null || source.Width <= 0 || source.Height <= 0) return null;
        const int size = ServerIcon.ListSize;
        var side = Math.Min(source.Width, source.Height);
        var crop = SKRect.Create((source.Width - side) / 2f, (source.Height - side) / 2f, side, side);

        using var target = new SKBitmap(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(target))
        using (var image = SKImage.FromBitmap(source))
        {
            canvas.Clear(SKColors.Transparent);
            // Pixel art made at 64 or less keeps its hard edges; anything bigger is averaged down
            var sampling = side <= size
                ? new SKSamplingOptions(SKFilterMode.Nearest)
                : new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);
            canvas.DrawImage(image, crop, new SKRect(0, 0, size, size), sampling);
        }
        using var data = target.Encode(SKEncodedImageFormat.Png, 100);
        return data?.ToArray();
    }
}
