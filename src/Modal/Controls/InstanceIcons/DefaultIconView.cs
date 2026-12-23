using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Modal.Core.Loaders;

namespace Modal.Controls.InstanceIcons;

/// <summary>Draws one default icon, filling its box. Pictures that fill the tile (landscapes, patterns) rely on the tile's own clip.</summary>
public sealed class DefaultIconView : Control
{
    public static readonly StyledProperty<InstanceIconStyle?> IconStyleProperty = AvaloniaProperty.Register<DefaultIconView, InstanceIconStyle?>(nameof(IconStyle));
    public static readonly StyledProperty<string> SeedProperty = AvaloniaProperty.Register<DefaultIconView, string>(nameof(Seed), "");
    public static readonly StyledProperty<LoaderType> LoaderProperty = AvaloniaProperty.Register<DefaultIconView, LoaderType>(nameof(Loader));
    public static readonly StyledProperty<string> TitleProperty = AvaloniaProperty.Register<DefaultIconView, string>(nameof(Title), "");

    static DefaultIconView() => AffectsRender<DefaultIconView>(IconStyleProperty, SeedProperty, LoaderProperty, TitleProperty);

    // The letter's outline, kept until the letter, size or font changes.
    private (string Letter, double Size, FontFamily Font, Geometry Shape)? _letter;

    /// <summary>Null: the one chosen in Settings.</summary>
    public InstanceIconStyle? IconStyle
    {
        get => GetValue(IconStyleProperty);
        set => SetValue(IconStyleProperty, value);
    }

    public string Seed
    {
        get => GetValue(SeedProperty);
        set => SetValue(SeedProperty, value);
    }

    public LoaderType Loader
    {
        get => GetValue(LoaderProperty);
        set => SetValue(LoaderProperty, value);
    }

    /// <summary>The instance's name, for a letter icon (empty: the seed's first letter).</summary>
    public string Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        InstanceIconArt.CurrentChanged += InvalidateVisual;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        InstanceIconArt.CurrentChanged -= InvalidateVisual;
    }

    public override void Render(DrawingContext context)
    {
        var art = InstanceIconArt.For(IconStyle ?? InstanceIconArt.Current, Seed, Loader);
        var size = Math.Min(Bounds.Width, Bounds.Height);
        if (size <= 0) return;

        if (art.Pixels is { } pixels)
        {
            // Whole screen pixels per art pixel, so the art stays crisp; never fills the tile edge to edge
            var scaling = (VisualRoot as TopLevel)?.RenderScaling ?? 1;
            var perPixel = Math.Max(1, Math.Floor(size * scaling * 0.8 / 16)) / scaling;
            var drawn = perPixel * 16;
            var at = new Rect((Bounds.Width - drawn) / 2, (Bounds.Height - drawn) / 2, drawn, drawn);
            using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None }))
                context.DrawImage(pixels, new Rect(0, 0, 16, 16), at);
            return;
        }

        var x = (Bounds.Width - size) / 2;
        var y = (Bounds.Height - size) / 2;
        var scale = size / InstanceIconArt.Canvas;
        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(x, y)))
            foreach (var (brush, shape) in art.Shapes)
                context.DrawGeometry(brush, null, shape);

        if (art.LetterBrush is { } letterBrush && LetterShape(size) is { } letter)
        {
            // Centred on the letter's own outline (not its line box), so capitals sit in the middle of the tile.
            var box = letter.Bounds;
            using (context.PushTransform(Matrix.CreateTranslation(Bounds.Width / 2 - box.Center.X, Bounds.Height / 2 - box.Center.Y)))
                context.DrawGeometry(letterBrush, null, letter);
        }
    }

    private Geometry? LetterShape(double size)
    {
        var name = string.IsNullOrWhiteSpace(Title) ? Seed : Title;
        var first = name.Trim().EnumerateRunes().FirstOrDefault(r => System.Text.Rune.IsLetterOrDigit(r));
        if (first.Value == 0) return null;
        var letter = first.ToString().ToUpperInvariant();
        var font = GetValue(Avalonia.Controls.Documents.TextElement.FontFamilyProperty);
        if (_letter is { } kept && kept.Letter == letter && kept.Size == size && Equals(kept.Font, font)) return kept.Shape;
        var text = new FormattedText(letter, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(font, FontStyle.Normal, FontWeight.SemiBold), size * 0.5, Brushes.White);
        var shape = text.BuildGeometry(new Point(0, 0));
        if (shape is null) return null;
        _letter = (letter, size, font, shape);
        return shape;
    }
}

/// <summary>
/// An instance's icon wherever it's shown: its own picture, the icon chosen for it, or the default icon from Settings.
/// </summary>
public sealed class InstanceIconView : Panel
{
    public static readonly StyledProperty<ViewModels.InstanceViewModel?> InstanceProperty = AvaloniaProperty.Register<InstanceIconView, ViewModels.InstanceViewModel?>(nameof(Instance));
    public static readonly StyledProperty<double> GlyphSizeProperty = AvaloniaProperty.Register<InstanceIconView, double>(nameof(GlyphSize), 18);
    public static readonly StyledProperty<double> GlyphThicknessProperty = AvaloniaProperty.Register<InstanceIconView, double>(nameof(GlyphThickness), 2);

    private readonly UI.Controls.LucideIcon _glyph = new() { HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
    private readonly DefaultIconView _art = new();
    private readonly Image _picture = new() { Stretch = Stretch.UniformToFill };
    private ViewModels.InstanceViewModel? _watching;

    public InstanceIconView()
    {
        Children.Add(_art);
        Children.Add(_glyph);
        Children.Add(_picture);
        Update();
    }

    public ViewModels.InstanceViewModel? Instance
    {
        get => GetValue(InstanceProperty);
        set => SetValue(InstanceProperty, value);
    }

    /// <summary>The size of a chosen icon (a default icon or a picture fills the tile instead).</summary>
    public double GlyphSize
    {
        get => GetValue(GlyphSizeProperty);
        set => SetValue(GlyphSizeProperty, value);
    }

    public double GlyphThickness
    {
        get => GetValue(GlyphThicknessProperty);
        set => SetValue(GlyphThicknessProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == InstanceProperty)
        {
            Watch(VisualRoot is null ? null : Instance);
            Update();
        }
        else if (change.Property == GlyphSizeProperty) _glyph.Size = GlyphSize;
        else if (change.Property == GlyphThicknessProperty) _glyph.StrokeThickness = GlyphThickness;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Watch(Instance);
        Update();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Watch(null);
    }

    private void Watch(ViewModels.InstanceViewModel? instance)
    {
        if (ReferenceEquals(_watching, instance)) return;
        if (_watching is not null) _watching.PropertyChanged -= OnInstanceChanged;
        _watching = instance;
        if (_watching is not null) _watching.PropertyChanged += OnInstanceChanged;
    }

    private void OnInstanceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or "" or nameof(ViewModels.InstanceViewModel.Icon) or nameof(ViewModels.InstanceViewModel.IconImage) or nameof(ViewModels.InstanceViewModel.UsesDefaultIcon) or nameof(ViewModels.InstanceViewModel.Loader) or nameof(ViewModels.InstanceViewModel.Name))
            Update();
    }

    private void Update()
    {
        var instance = Instance;
        var picture = instance?.IconImage;
        _picture.Source = picture;
        _picture.IsVisible = picture is not null;
        var isDefault = instance is not null && picture is null && instance.UsesDefaultIcon;
        _art.IsVisible = isDefault;
        _glyph.IsVisible = picture is null && !isDefault;
        if (instance is null)
        {
            _glyph.Kind = UI.Icons.LucideIconKind.Box;
            return;
        }
        _art.Seed = instance.Id;
        _art.Title = instance.Name;
        _art.Loader = instance.Loader;
        _glyph.Kind = instance.Icon;
        _glyph.Foreground = Converters.LoaderBrushConverter.Instance.Convert(instance.Loader, typeof(IBrush), null, System.Globalization.CultureInfo.InvariantCulture) as IBrush;
    }
}

/// <summary>A server's icon wherever it's shown: the picture chosen for it, or its letter.</summary>
public sealed class ServerIconView : Panel
{
    public static readonly StyledProperty<ViewModels.ServerViewModel?> ServerProperty = AvaloniaProperty.Register<ServerIconView, ViewModels.ServerViewModel?>(nameof(Server));

    private readonly DefaultIconView _letter = new() { IconStyle = InstanceIconStyle.Letter };
    private readonly Image _picture = new() { Stretch = Stretch.UniformToFill };
    private ViewModels.ServerViewModel? _watching;

    public ServerIconView()
    {
        Children.Add(_letter);
        Children.Add(_picture);
        Update();
    }

    public ViewModels.ServerViewModel? Server
    {
        get => GetValue(ServerProperty);
        set => SetValue(ServerProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != ServerProperty) return;
        Watch(VisualRoot is null ? null : Server);
        Update();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Watch(Server);
        Update();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Watch(null);
    }

    private void Watch(ViewModels.ServerViewModel? server)
    {
        if (ReferenceEquals(_watching, server)) return;
        if (_watching is not null) _watching.PropertyChanged -= OnServerChanged;
        _watching = server;
        if (_watching is not null) _watching.PropertyChanged += OnServerChanged;
    }

    private void OnServerChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or "" or nameof(ViewModels.ServerViewModel.IconImage) or nameof(ViewModels.ServerViewModel.Name)) Update();
    }

    private void Update()
    {
        var picture = Server?.IconImage;
        _picture.Source = picture;
        _picture.IsVisible = picture is not null;
        _letter.IsVisible = Server is not null && picture is null;
        if (Server is not { } server) return;
        _letter.Seed = server.Model.Id;
        _letter.Title = server.Name;
    }
}
