using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Modal.Services;

namespace Modal.Controls;

/// <summary>
/// <c>&lt;Image controls:RemoteImage.Url="{Binding IconUrl}"/&gt;</c> loads the image through the
/// shared <see cref="ImageCache"/>.
/// <para>
/// With <c>RemoteImage.IsIcon="True"</c> the image is treated as a project icon: transparent borders are trimmed
/// so the artwork fills about 90% of its tile, opaque icons fill the tile edge to edge, and small pixel-art
/// icons are scaled up without blurring.
/// </para>
/// </summary>
public static class RemoteImage
{
    public static readonly AttachedProperty<string?> UrlProperty =
        AvaloniaProperty.RegisterAttached<Image, string?>("Url", typeof(RemoteImage));

    public static readonly AttachedProperty<int> DecodeWidthProperty =
        AvaloniaProperty.RegisterAttached<Image, int>("DecodeWidth", typeof(RemoteImage), 96);

    public static readonly AttachedProperty<bool> IsIconProperty =
        AvaloniaProperty.RegisterAttached<Image, bool>("IsIcon", typeof(RemoteImage));

    /// <summary>
    /// False while the image downloads, true once it's done (also when it failed), so a skeleton can stand in:
    /// <c>IsVisible="{Binding !#Picture.(controls:RemoteImage.IsLoaded)}"</c>.
    /// </summary>
    public static readonly AttachedProperty<bool> IsLoadedProperty =
        AvaloniaProperty.RegisterAttached<Image, bool>("IsLoaded", typeof(RemoteImage));

    /// <summary>
    /// True when there's no picture to show: none was given, or it couldn't be loaded. What stands in for it (an icon)
    /// shows then: <c>IsVisible="{Binding #Face.(controls:RemoteImage.IsMissing)}"</c>. (Not while it downloads.)
    /// </summary>
    public static readonly AttachedProperty<bool> IsMissingProperty =
        AvaloniaProperty.RegisterAttached<Image, bool>("IsMissing", typeof(RemoteImage), true);

    static RemoteImage()
    {
        UrlProperty.Changed.AddClassHandler<Image>((image, e) => _ = LoadAsync(image, e.NewValue as string));
    }

    public static string? GetUrl(Image image) => image.GetValue(UrlProperty);
    public static void SetUrl(Image image, string? value) => image.SetValue(UrlProperty, value);
    public static int GetDecodeWidth(Image image) => image.GetValue(DecodeWidthProperty);
    public static void SetDecodeWidth(Image image, int value) => image.SetValue(DecodeWidthProperty, value);
    public static bool GetIsIcon(Image image) => image.GetValue(IsIconProperty);
    public static void SetIsIcon(Image image, bool value) => image.SetValue(IsIconProperty, value);
    public static bool GetIsLoaded(Image image) => image.GetValue(IsLoadedProperty);
    public static bool GetIsMissing(Image image) => image.GetValue(IsMissingProperty);

    private static async Task LoadAsync(Image image, string? url)
    {
        AnimatedImage.Stop(image);
        image.Source = null;
        image.SetValue(IsLoadedProperty, string.IsNullOrWhiteSpace(url));
        image.SetValue(IsMissingProperty, string.IsNullOrWhiteSpace(url));
        if (string.IsNullOrWhiteSpace(url) || AppServices.Current is not { } services) return;

        var icon = GetIsIcon(image);
        // Pictures that download hold their skeleton for a moment so they don't just pop in. One already in memory
        // shows at once: list rows are reused while scrolling, and their pictures shouldn't blink.
        var load = services.Images.GetAsync(url, GetDecodeWidth(image), trim: icon);
        var cached = load.IsCompleted;
        var bitmap = icon || cached ? await load : await Pace.AtLeast(load, TimeSpan.FromMilliseconds(250));
        if (GetUrl(image) != url) return;

        if (icon && bitmap is not null) FitIcon(image, bitmap, services.Images.HasTransparency(bitmap));
        image.Source = bitmap;
        image.SetValue(IsLoadedProperty, true);
        image.SetValue(IsMissingProperty, bitmap is null);
        // A picture that had to download fades in over where its skeleton was, instead of popping in.
        if (!cached && bitmap is not null) Reveal.FadeIn(image);
        // GIFs play from there (the first frame is what's shown above).
        if (bitmap is null || await Task.Run(() => services.Images.AnimatedFile(url)) is not { } animated || GetUrl(image) != url) return;
        AnimatedImage.Start(image, animated, GetDecodeWidth(image));
    }

    private static void FitIcon(Image image, Bitmap bitmap, bool transparent)
    {
        // Artwork with see-through parts keeps a little breathing room; square photos fill the rounded tile.
        image.Stretch = transparent ? Stretch.Uniform : Stretch.UniformToFill;
        image.Margin = transparent ? new Thickness(Math.Max(2, image.Bounds.Width * 0.06)) : default;
        if (image.Margin == default && transparent) image.Margin = new Thickness(4);

        // Pixel art (16–48 px icons) scales up crisply instead of turning into a blur.
        RenderOptions.SetBitmapInterpolationMode(image,
            bitmap.PixelSize.Width <= 48 ? BitmapInterpolationMode.None : BitmapInterpolationMode.HighQuality);
    }
}
