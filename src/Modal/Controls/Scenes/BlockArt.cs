using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Modal.Controls.InstanceIcons;
using Modal.Core.Loaders;
using Modal.Services;
using Modal.UI.Controls;
using Modal.UI.Icons;
using Modal.ViewModels;

namespace Modal.Controls.Scenes;

/// <summary>
/// What a block in a scene is made of: a color for each way its sides can face, and maybe a picture on them (an
/// instance's icon, a mod's, a player's face). A picture that has to be fetched is put on once it's there
/// (<see cref="Changed"/>).
/// </summary>
public sealed class BlockArt
{
    /// <summary>The pictures are painted on a square this big, whatever size the block is drawn at.</summary>
    public const double Canvas = 64;

    private const int Pixels = 144;

    /// <summary>The block in Modal's logo.</summary>
    public static readonly BlockArt Logo = new(Color.Parse("#A5E4FF"), Color.Parse("#5CC8FF"), Color.Parse("#2389C9"));

    private BlockArt(Color top, Color left, Color right) => (Top, Left, Right) = (top, left, right);

    /// <summary>A block of one color, lit from above and shaded on the right.</summary>
    public static BlockArt Of(Color color) => new(Color.FromRgb(color.R, color.G, color.B).Lit(0.2), Color.FromRgb(color.R, color.G, color.B), Color.FromRgb(color.R, color.G, color.B).Shaded(0.3));

    public Color Top { get; private set; }
    public Color Left { get; private set; }
    public Color Right { get; private set; }

    /// <summary>What's on its sides, or null. Unshaded: the scene shades it like the color under it.</summary>
    internal Bitmap? Side { get; private set; }

    /// <summary>A side of its own for the front, the back and the ones between (a head); null: <see cref="Side"/>.</summary>
    internal Bitmap? RightSide { get; private set; }
    internal Bitmap? BackSide { get; private set; }
    internal Bitmap? LeftSide { get; private set; }
    internal Bitmap? TopSide { get; private set; }

    /// <summary>What's worn over it, a little bigger (a skin's hat layer): the same sides again.</summary>
    internal BlockArt? Over { get; private set; }

    /// <summary>It looks like somebody: it can turn its head.</summary>
    public bool IsHead { get; private set; }

    /// <summary>Its picture came.</summary>
    public event Action? Changed;

    /// <summary>The picture on side <paramref name="i"/>: front (towards the viewer's left), right, back, left, top.</summary>
    internal Bitmap? On(int i) => i switch { 1 => RightSide ?? Side, 2 => BackSide ?? Side, 3 => LeftSide ?? Side, 4 => TopSide ?? Side, _ => Side };

    // ---- What it can be

    /// <summary>An instance: its picture, the icon chosen for it, or its letter.</summary>
    public static BlockArt For(InstanceViewModel instance)
    {
        if (instance.IconImage is { } picture) return For(picture);
        var loader = LoaderColor(instance.Loader);
        if (!instance.UsesDefaultIcon) return For(instance.Icon, loader);
        // The block drawn as an icon already is one: its loader's color stands for it.
        var style = InstanceIconArt.Current;
        if (style == InstanceIconStyle.Block) return Of(loader);
        return Letter(style, instance.Id, instance.Name, instance.Loader);
    }

    /// <summary>A server: the picture chosen for it, or its letter.</summary>
    public static BlockArt For(ServerViewModel server) =>
        server.IconImage is { } picture ? For(picture) : Letter(InstanceIconStyle.Letter, server.Model.Id, server.Name, LoaderType.Vanilla);

    /// <summary>A name's first letter, on a color that goes with <paramref name="seed"/>.</summary>
    public static BlockArt For(string name, string? seed = null) => Letter(InstanceIconStyle.Letter, seed ?? name, name, LoaderType.Vanilla);

    /// <summary>A mod in an instance: its picture, or its name's first letter.</summary>
    public static BlockArt For(ViewModels.Pages.InstalledModViewModel mod) =>
        mod.IconBitmap is { } picture ? For(picture) : FromUrl(mod.IconUrl, For(mod.Name));

    /// <summary>Anything else in an instance: a world, a resource pack, a shader.</summary>
    public static BlockArt For(ViewModels.Pages.ContentItemViewModel item)
    {
        var until = item.IconBitmap is { } picture ? For(picture) : item.Type == Core.Mods.ContentType.World ? World() : For(item.Name);
        return FromUrl(item.IconUrl, until);
    }

    private static BlockArt Letter(InstanceIconStyle style, string seed, string name, LoaderType loader)
    {
        var art = InstanceIconArt.For(style, seed, loader);
        var back = art.Pixels is not null ? Color.Parse("#4A5563") : art.Shapes.Count > 0 ? art.Shapes[0].Brush is ISolidColorBrush b ? b.Color : Colors.Gray : Colors.Gray;
        var block = Of(back);
        block.Side = Paint(back, c =>
        {
            if (art.Pixels is { } pixels)
                using (c.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None }))
                    c.DrawImage(pixels, new Rect(0, 0, 16, 16), new Rect(8, 8, 48, 48));
            foreach (var (brush, shape) in art.Shapes) c.DrawGeometry(brush, null, shape);
            if (art.LetterBrush is { } letter) Text(c, First(name.Length > 0 ? name : seed), 42, letter, new Point(Canvas / 2, Canvas / 2));
        });
        return block;
    }

    /// <summary>One of Modal's own icons, light on its color.</summary>
    public static BlockArt For(LucideIconKind icon, Color color)
    {
        var block = Of(color);
        var ink = color.IsPale() ? Color.Parse("#D90E1620") : Colors.White;
        block.Side = Paint(color, c =>
        {
            using (c.PushTransform(Matrix.CreateTranslation(12, 12))) LucideIcon.Draw(c, icon, 40, new SolidColorBrush(ink));
        });
        return block;
    }

    /// <summary>A few words (a version's number), as big as they fit.</summary>
    public static BlockArt Words(string words, Color color)
    {
        var block = Of(color);
        var ink = new SolidColorBrush(color.IsPale() ? Color.Parse("#E60E1620") : Colors.White);
        block.Side = Paint(color, c => Text(c, words, 40, ink, new Point(Canvas / 2, Canvas / 2), Canvas - 12));
        block.TopSide = Paint(color, _ => { });
        return block;
    }

    /// <summary>One letter, on every side.</summary>
    public static BlockArt Glyph(string letter, Color color)
    {
        var block = Of(color);
        block.Side = Paint(color, c => Text(c, letter, 58, new SolidColorBrush(color.IsPale() ? Color.Parse("#E60E1620") : Colors.White), new Point(Canvas / 2, Canvas / 2)));
        return block;
    }

    /// <summary>Eight by eight squares on each side, like a texture: <paramref name="top"/>'s, and <paramref name="side"/>'s around it.</summary>
    public static BlockArt Squares(Color topColor, Color sideColor, Func<int, int, Color> top, Func<int, int, Color> side)
    {
        const double one = Canvas / 8;
        var block = Of(sideColor);
        block.Top = topColor;
        block.TopSide = Each(top);
        block.Side = Each(side);
        return block;

        static Bitmap Each(Func<int, int, Color> color) => Paint(Colors.Black, c =>
        {
            for (var y = 0; y < 8; y++)
            for (var x = 0; x < 8; x++)
                c.FillRectangle(new SolidColorBrush(color(x, y)), new Rect(x * one, y * one, one + 0.2, one + 0.2));
        });
    }

    /// <summary>A world: a block of its ground. <paramref name="dimension"/> is a server world's ("Nether", "The End"), or null.</summary>
    public static BlockArt World(string? dimension = null)
    {
        // (The same speckles every time, and not the same on the top as on the sides.)
        static double Speck(int x, int y, int seed) => ((x * 73 + y * 151 + x * y * 31 + seed * 97) % 17) / 16.0;
        static Color Of(string color, double speck, double by = 0.16) => Color.Parse(color) is var c && speck < 0.5 ? c.Shaded(by * (0.5 - speck) * 2) : c.Lit(by * (speck - 0.5));
        return dimension switch
        {
            "Nether" => Squares(Color.Parse("#A33C3C"), Color.Parse("#7E2C2E"), (x, y) => Of("#A33C3C", Speck(x, y, 1), 0.3), (x, y) => Of("#8E3335", Speck(x, y, 2), 0.3)),
            "The End" => Squares(Color.Parse("#E4E3AC"), Color.Parse("#CFCB92"), (x, y) => Of("#E4E3AC", Speck(x, y, 1), 0.14), (x, y) => Of("#D6D29A", Speck(x, y, 2), 0.18)),
            _ => Squares(Color.Parse("#7DBB56"), Color.Parse("#8A6244"), (x, y) => Of("#7DBB56", Speck(x, y, 1)),
                (x, y) => y < (Speck(x, 3, 5) > 0.55 ? 3 : 2) ? Of("#6FAA4A", Speck(x, y, 3)) : Of("#8A6244", Speck(x, y, 2), 0.28)),
        };
    }

    /// <summary>A picture that fills its sides (cut to a square).</summary>
    public static BlockArt For(Bitmap picture)
    {
        var block = Of(Color.Parse("#4A5563"));
        block.Put(picture, false);
        return block;
    }

    /// <summary>
    /// A project's picture, or one from a file, once it's here. Until then (and without one) it's
    /// <paramref name="until"/>. A wide picture is cut to a square, and wants more <paramref name="width"/>.
    /// </summary>
    public static BlockArt FromUrl(string? url, BlockArt until, int width = 144)
    {
        var block = new BlockArt(until.Top, until.Left, until.Right) { Side = until.Side, TopSide = until.TopSide };
        if (url is { Length: > 0 }) _ = LoadAsync();
        return block;

        async Task LoadAsync()
        {
            if (AppServices.Current?.Images is not { } images) return;
            try
            {
                if (await images.GetAsync(url!, width, trim: true) is not { } picture) return;
                block.TopSide = null;
                block.Put(picture, images.HasTransparency(picture));
                block.Changed?.Invoke();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // it stays as it is
            }
        }
    }

    private void Put(Bitmap picture, bool transparent)
    {
        var size = picture.PixelSize;
        var behind = Color.Parse("#39424E");
        Side = Paint(behind, c =>
        {
            var cut = Math.Min(size.Width, size.Height);
            var from = new Rect((size.Width - cut) / 2.0, (size.Height - cut) / 2.0, cut, cut);
            if (transparent) from = new Rect((size.Width - Math.Max(size.Width, size.Height)) / 2.0, (size.Height - Math.Max(size.Width, size.Height)) / 2.0, Math.Max(size.Width, size.Height), Math.Max(size.Width, size.Height));
            var room = transparent ? 6 : 0;
            using (c.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = cut <= 48 ? BitmapInterpolationMode.None : BitmapInterpolationMode.HighQuality }))
                c.DrawImage(picture, from, new Rect(room, room, Canvas - 2 * room, Canvas - 2 * room));
        });
        var color = Average(picture) ?? behind;
        if (transparent) color = behind;
        (Top, Left, Right) = (color.Lit(0.2), color, color.Shaded(0.3));
    }

    /// <summary>A player's head, cut from their skin. Without one it's plain until <see cref="Wear"/>.</summary>
    public static BlockArt Head(Bitmap? skin)
    {
        var block = Of(Color.Parse("#7A8696"));
        block.IsHead = true;
        if (skin is not null) block.Wear(skin);
        return block;
    }

    /// <summary>The head on a skin that isn't a file yet.</summary>
    public static BlockArt Head(byte[] skin)
    {
        using var png = new MemoryStream(skin);
        return Head(new Bitmap(png));
    }

    private static BlockArt? _defaultHead;

    /// <summary>Somebody without a skin of their own: the head on the skin a new one starts from.</summary>
    public static BlockArt DefaultHead => _defaultHead ??= Head(Modal.Skins.SkinDocument.CreateStarter(Core.Skins.SkinModel.Classic).ToPng());

    /// <summary>What's on a cape's back, from its picture at <paramref name="url"/>. Null: no cape.</summary>
    public static BlockArt Cape(string? url)
    {
        var block = Of(Color.Parse("#4A5563"));
        if (url is { Length: > 0 }) _ = LoadAsync();
        return block;

        async Task LoadAsync()
        {
            if (AppServices.Current?.Images is not { } images) return;
            try
            {
                if (await images.GetAsync(url!, decodeWidth: 0) is not { } cape) return;
                var scale = cape.PixelSize.Width / 64.0;
                block.Side = Paint(block.Left, c =>
                {
                    using (c.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None }))
                        c.DrawImage(cape, new Rect(scale, 3 * scale, 10 * scale, 10 * scale), new Rect(0, 0, Canvas, Canvas));
                });
                if (Average(cape, new PixelRect((int)scale, (int)(3 * scale), (int)(10 * scale), (int)(10 * scale))) is { } color)
                    (block.Top, block.Left, block.Right) = (color.Lit(0.2), color, color.Shaded(0.3));
                block.Changed?.Invoke();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // it stays plain
            }
        }
    }

    /// <summary>The head of whoever wears the skin at <paramref name="url"/>, once it's here; <paramref name="name"/>'s letter until then.</summary>
    public static BlockArt Head(string? url, string name)
    {
        var letter = For(name);
        var block = new BlockArt(letter.Top, letter.Left, letter.Right) { Side = letter.Side, IsHead = true };
        if (url is { Length: > 0 }) _ = LoadAsync();
        return block;

        async Task LoadAsync()
        {
            if (AppServices.Current?.Images is not { } images) return;
            try
            {
                if (await images.GetAsync(url!, decodeWidth: 0) is not { } skin) return;
                block.Wear(skin);
                block.Changed?.Invoke();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // the letter stays
            }
        }
    }

    private void Wear(Bitmap skin)
    {
        if (skin.PixelSize.Width < 64) return;
        // The head's sides on a skin: the front, its left (on the viewer's right), the back, its right, the top.
        var sides = new[] { (8, 8), (16, 8), (24, 8), (0, 8), (8, 0) };
        var face = sides.Select(at => Cut(at.Item1, at.Item2, Colors.Gray)).ToArray();
        var hat = sides.Select(at => Cut(at.Item1 + 32, at.Item2, null)).ToArray();
        (Side, RightSide, BackSide, LeftSide, TopSide) = (face[0], face[1], face[2], face[3], face[4]);
        var hair = Average(skin, new PixelRect((int)(8 * skin.PixelSize.Width / 64.0), 0, skin.PixelSize.Width / 8, skin.PixelSize.Width / 8)) ?? Colors.Gray;
        (Top, Left, Right) = (hair, hair, hair.Shaded(0.3));
        Over = new BlockArt(Colors.Transparent, Colors.Transparent, Colors.Transparent)
            { Side = hat[0], RightSide = hat[1], BackSide = hat[2], LeftSide = hat[3], TopSide = hat[4] };

        Bitmap Cut(int x, int y, Color? behind)
        {
            var scale = skin.PixelSize.Width / 64.0; // HD skins are multiples of 64
            return Paint(behind, c =>
            {
                using (c.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None }))
                    c.DrawImage(skin, new Rect(x * scale, y * scale, 8 * scale, 8 * scale), new Rect(0, 0, Canvas, Canvas));
            });
        }
    }

    private static readonly Color Paper = Color.Parse("#E9EDF2"), Ink = Color.Parse("#9AA6B4");
    private static BlockArt? _file, _newFile;

    /// <summary>A file, and one that comes in its place.</summary>
    public static BlockArt File => _file ??= Page(Paper.Shaded(0.14), Ink.Shaded(0.14));
    public static BlockArt NewFile => _newFile ??= Page(Paper, Color.Parse("#5CC8FF"));

    /// <summary>A backup: the day it was made.</summary>
    public static BlockArt For(Core.Servers.ServerBackup backup) =>
        Words(backup.Created.ToString("MMM d", Culture), Color.Parse("#B98A4E"));

    /// <summary>Its Minecraft version, plain, or in Modal's blue for the one that comes.</summary>
    public static BlockArt Version(string version, bool isNew) => Words(version, isNew ? Logo.Left : Color.Parse("#566474"));

    private static CultureInfo Culture => CultureInfo.CurrentCulture;

    /// <summary>A page of text.</summary>
    private static BlockArt Page(Color paper, Color ink)
    {
        var block = Of(paper);
        var brush = new SolidColorBrush(ink);
        block.Side = Paint(paper, c =>
        {
            foreach (var (y, w) in new[] { (13.0, 24.0), (25, 40), (35, 34), (45, 40) })
                c.DrawRectangle(brush, null, new RoundedRect(new Rect(12, y, w, 4), 2));
        });
        block.TopSide = Paint(paper, _ => { });
        block.RightSide = block.TopSide;
        return block;
    }

    /// <summary>A page to sign in on, in a browser's window or on a phone: a bar, two lines and a button.</summary>
    internal static BlockArt Page(Color paper, Color ink, Color accent, bool phone)
    {
        var block = Of(paper);
        var (line, press) = (new SolidColorBrush(ink), new SolidColorBrush(accent));
        // (Its side is stretched over a shape that isn't square: widths and heights here are of that shape.)
        block.Side = Paint(paper, c =>
        {
            void Box(IBrush brush, double x, double y, double w, double h, double r = 1.5) => c.DrawRectangle(brush, null, new RoundedRect(new Rect(x, y, w, h), r));
            if (phone)
            {
                Box(line, 22, 4, 20, 2);
                Box(line, 14, 19, 36, 3);
                Box(line, 14, 26, 24, 3);
                Box(press, 14, 37, 36, 7);
                return;
            }
            c.FillRectangle(new SolidColorBrush(ink.Towards(paper, 0.45)), new Rect(0, 0, Canvas, 11));
            for (var i = 0; i < 3; i++) c.DrawEllipse(new SolidColorBrush(paper), null, new Point(6 + 5 * i, 5.5), 1.5, 2);
            Box(line, 17, 22, 30, 4);
            Box(line, 17, 31, 20, 4);
            Box(press, 17, 42, 30, 9);
        });
        block.TopSide = Paint(paper, _ => { });
        block.RightSide = block.TopSide;
        return block;
    }

    // ---- Painting

    /// <summary>The loaders' own colors (Themes/Resources.axaml).</summary>
    public static Color LoaderColor(LoaderType loader) =>
        Converters.LoaderBrushConverter.Instance.Convert(loader, typeof(IBrush), null, CultureInfo.InvariantCulture) is ISolidColorBrush b ? b.Color : Colors.Gray;

    private static Bitmap Paint(Color? back, Action<DrawingContext> paint)
    {
        var picture = new RenderTargetBitmap(new PixelSize(Pixels, Pixels), new Vector(96 * Pixels / Canvas, 96 * Pixels / Canvas));
        using var c = picture.CreateDrawingContext();
        if (back is { } color) c.FillRectangle(new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B)), new Rect(0, 0, Canvas, Canvas));
        paint(c);
        return picture;
    }

    private static string First(string name)
    {
        var first = name.Trim().EnumerateRunes().FirstOrDefault(System.Text.Rune.IsLetterOrDigit);
        return first.Value == 0 ? "" : first.ToString().ToUpperInvariant();
    }

    /// <summary>Centered on the letters' own outline, not their line box.</summary>
    private static void Text(DrawingContext c, string text, double size, IBrush brush, Point center, double widest = double.PositiveInfinity)
    {
        if (text.Length == 0) return;
        var shape = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.Bold), size, brush).BuildGeometry(new Point(0, 0));
        if (shape is null) return;
        var box = shape.Bounds;
        var scale = Math.Min(1, widest / box.Width);
        using (c.PushTransform(Matrix.CreateTranslation(-box.Center.X, -box.Center.Y) * Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(center.X, center.Y)))
            c.DrawGeometry(brush, null, shape);
    }

    /// <summary>The color of a picture (or a part of it), all in all: what's inside a block that comes apart. Null when it can't be read.</summary>
    internal static Color? Average(Bitmap picture, PixelRect? part = null)
    {
        try
        {
            var from = part ?? new PixelRect(picture.PixelSize);
            var stride = from.Width * 4;
            var pixels = new byte[stride * from.Height];
            unsafe
            {
                fixed (byte* at = pixels) picture.CopyPixels(from, (nint)at, pixels.Length, stride);
            }
            var swap = picture.Format is { } f && f == Avalonia.Platform.PixelFormat.Rgba8888;
            // Every few pixels will do for a big one.
            var step = Math.Max(1, (int)Math.Sqrt(from.Width * (double)from.Height / 1024));
            long r = 0, g = 0, b = 0, a = 0;
            for (var y = 0; y < from.Height; y += step)
            for (var x = 0; x < from.Width; x += step)
            {
                var i = y * stride + x * 4;
                (b, g, r, a) = (b + pixels[i + (swap ? 2 : 0)], g + pixels[i + 1], r + pixels[i + (swap ? 0 : 2)], a + pixels[i + 3]);
            }
            return a < 255 ? null : Color.FromRgb((byte)Math.Min(255, 255 * r / a), (byte)Math.Min(255, 255 * g / a), (byte)Math.Min(255, 255 * b / a));
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }
}

internal static class SceneColors
{
    public static Color Lit(this Color c, double by) => Color.FromArgb(c.A, (byte)(c.R + (255 - c.R) * by), (byte)(c.G + (255 - c.G) * by), (byte)(c.B + (255 - c.B) * by));
    public static Color Shaded(this Color c, double by) => Color.FromArgb(c.A, (byte)(c.R * (1 - by)), (byte)(c.G * (1 - by)), (byte)(c.B * (1 - by)));
    public static Color Faded(this Color c, double alpha) => Color.FromArgb((byte)Math.Clamp(alpha * c.A, 0, 255), c.R, c.G, c.B);
    public static Color Towards(this Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromArgb((byte)(a.A + (b.A - a.A) * t), (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
    }

    /// <summary>Too light for something white on it.</summary>
    public static bool IsPale(this Color c) => 0.299 * c.R + 0.587 * c.G + 0.114 * c.B > 176;
}
