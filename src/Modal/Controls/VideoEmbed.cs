using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Platform;
using Avalonia.Styling;
using Modal.Services;
using Modal.UI.Controls;
using Modal.UI.Icons;

namespace Modal.Controls;

/// <summary>
/// A video from a project description (YouTube, Vimeo, …) embedded in the page at 16:9. It shows the video's
/// thumbnail with a play button first and turns into the real player in place when clicked: every player is a
/// browser engine, so they only start on demand. The player is drawn by Avalonia (WebView2's offscreen mode),
/// so it scrolls and clips with the page and dialogs cover it. Without the WebView2 runtime the video opens in
/// the browser instead.
/// </summary>
public sealed class VideoEmbed : Decorator
{
    private const double Radius = 16;

    private readonly string _embedUrl;
    private readonly string _watchUrl;
    private readonly bool _isYouTube;
    private readonly SquircleBorder _frame;
    private bool _playing;

    // The poster's parts that change once it's clicked
    private TextBlock? _posterTitle;
    private Border? _playBadge;
    private Panel? _posterPanel;
    private bool _cantPlay;
    private YouTubePlayer? _player;

    // Its page closed while it was full screen (the mouse's back button): the player goes with the page.
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _player?.ExitFullScreen();
    }

    public VideoEmbed(string embedUrl, string watchUrl, string[] thumbnails, string? title, bool isYouTube = false)
    {
        _embedUrl = embedUrl;
        _watchUrl = watchUrl;
        _isYouTube = isYouTube;
        MaxWidth = 760;

        _frame = new SquircleBorder
        {
            CornerRadius = new CornerRadius(Radius),
            ClipToBounds = true,
            Background = Brushes.Black,
            Child = Poster(thumbnails, title, isYouTube ? watchUrl : null),
        };
        Child = _frame;
    }

    /// <summary>
    /// What shows before the player starts: the video's own 16:9 thumbnail in full, its title and channel over a soft
    /// shade at the bottom, and a round play button in the middle (YouTube red while hovered).
    /// </summary>
    private Control Poster(string[] thumbnails, string? title, string? youTubeWatch)
    {
        var panel = new Panel();
        var skeleton = new Skeleton { CornerRadius = new CornerRadius(Radius), IsVisible = thumbnails.Length > 0 };
        panel.Children.Add(skeleton);
        if (thumbnails.Length > 0)
        {
            // The sharpest thumbnail the video has: YouTube only makes the HD one for some videos, so on a miss the
            // next size down is tried.
            var image = new Image { Stretch = Stretch.UniformToFill };
            var next = 0;
            image.PropertyChanged += (_, e) =>
            {
                if (e.Property == Image.SourceProperty) skeleton.IsVisible = image.Source is null;
                if (e.Property == RemoteImage.IsLoadedProperty && RemoteImage.GetIsLoaded(image) && image.Source is null && ++next < thumbnails.Length)
                    RemoteImage.SetUrl(image, thumbnails[next]);
            };
            RemoteImage.SetDecodeWidth(image, 1280);
            RemoteImage.SetUrl(image, thumbnails[0]);
            panel.Children.Add(image);
        }

        // A shade rising from the bottom, for the title to sit on.
        panel.Children.Add(new Panel
        {
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.45),
                    new GradientStop(Color.FromArgb(90, 0, 0, 0), 0.7),
                    new GradientStop(Color.FromArgb(200, 0, 0, 0), 1),
                },
            },
        });

        var titleText = _posterTitle = new TextBlock
        {
            Text = title,
            Foreground = Brushes.White,
            FontWeight = FontWeight.SemiBold,
            FontSize = 16,
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsVisible = !string.IsNullOrWhiteSpace(title),
        };
        var channelText = new TextBlock
        {
            Foreground = new SolidColorBrush(Color.FromArgb(215, 255, 255, 255)),
            FontSize = 12.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Text = youTubeWatch is not null ? "YouTube" : null,
            IsVisible = youTubeWatch is not null,
        };
        panel.Children.Add(new StackPanel
        {
            Spacing = 4,
            Margin = new Thickness(16, 0, 96, 16),
            VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false,
            Children = { titleText, channelText },
        });

        // The real title and channel, when the page only said "YouTube video player".
        if (youTubeWatch is not null) _ = LoadDetailsAsync(youTubeWatch, titleText, channelText, keepTitle: !string.IsNullOrWhiteSpace(title));

        // A frosted round play button with a solid triangle, set a touch right so it looks centred.
        var playBack = new SolidColorBrush(Color.FromArgb(150, 12, 14, 18));
        var play = _playBadge = new Border
        {
            Width = 68,
            Height = 68,
            CornerRadius = new CornerRadius(34),
            Background = playBack,
            BorderBrush = new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)),
            BorderThickness = new Thickness(1.5),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            RenderTransformOrigin = RelativePoint.Center,
            Transitions = new Transitions
            {
                new BrushTransition { Property = Border.BackgroundProperty, Duration = TimeSpan.FromMilliseconds(140) },
                new TransformOperationsTransition { Property = Visual.RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(160) },
            },
            Child = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse("M 0,0 L 17,10 L 0,20 Z"),
                Fill = Brushes.White,
                Stroke = Brushes.White,
                StrokeThickness = 3,
                StrokeJoin = PenLineJoin.Round,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 0, 0),
            },
        };
        panel.Children.Add(play);
        _posterPanel = panel;

        var button = new Button
        {
            Content = panel,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        if (Application.Current?.TryFindResource("ModalCardButton", out var theme) == true && theme is ControlTheme controlTheme)
            button.Theme = controlTheme;
        var red = new SolidColorBrush(Color.Parse("#FF0033"));
        button.PointerEntered += (_, _) =>
        {
            if (_playing || _cantPlay) return;
            play.Background = red;
            play.RenderTransform = TransformOperations.Parse("scale(1.07)");
        };
        button.PointerExited += (_, _) =>
        {
            if (_playing || _cantPlay) return;
            play.Background = playBack;
            play.RenderTransform = TransformOperations.Parse("scale(1)");
        };
        ToolTip.SetTip(button, "Play here");
        button.Click += (_, _) =>
        {
            if (_cantPlay) Platform.OpenUrl(_watchUrl);
            else Play();
        };
        return button;
    }

    private static readonly Dictionary<string, (string Title, string Channel)> Details = new();

    /// <summary>A YouTube video's title and channel, from YouTube's public oEmbed (no key, remembered for the session).</summary>
    private static async Task LoadDetailsAsync(string watchUrl, TextBlock title, TextBlock channel, bool keepTitle)
    {
        try
        {
            if (!Details.TryGetValue(watchUrl, out var details))
            {
                var json = await Core.Net.ModalHttp.Client.GetStringAsync(
                    "https://www.youtube.com/oembed?format=json&url=" + Uri.EscapeDataString(watchUrl));
                var node = System.Text.Json.Nodes.JsonNode.Parse(json);
                details = (node?["title"]?.GetValue<string>() ?? "", node?["author_name"]?.GetValue<string>() ?? "");
                Details[watchUrl] = details;
            }
            if (!keepTitle && details.Title.Length > 0)
            {
                title.Text = details.Title;
                title.IsVisible = true;
            }
            if (details.Channel.Length > 0) channel.Text = details.Channel + "  ·  YouTube";
        }
        catch
        {
            // Offline or a private video: the thumbnail and play button are enough.
        }
    }
    private void Play()
    {
        if (_playing) return;
        if (!CurseForgeKeyWindow.IsAvailable())
        {
            Platform.OpenUrl(_watchUrl);
            return;
        }
        _playing = true;
        if (_isYouTube)
        {
            PlayYouTube();
            return;
        }

        var web = new NativeWebView();
        web.EnvironmentRequested += (_, e) =>
        {
            if (e is not WindowsWebView2EnvironmentRequestedEventArgs webView2) return;
            // Drawn through Avalonia, so it clips to the page while scrolling and sits under dialogs.
            webView2.ExperimentalOffscreen = true;
            webView2.IsInPrivateModeEnabled = true;
            webView2.AdditionalBrowserArguments = "--autoplay-policy=no-user-gesture-required";
            if (AppServices.Current is { } services)
                webView2.UserDataFolder = Path.Combine(services.Paths.Cache, "webview");
        };
        // YouTube refuses to play embeds that don't say which page they're on (error 153).
        web.WebResourceRequested += (_, e) =>
        {
            if (e.Request.Uri.Host.Contains("youtube", StringComparison.OrdinalIgnoreCase))
                e.Request.Headers.TrySet("Referer", "https://modrinth.com/");
        };
        // "Watch on YouTube", channel links, etc. open in the browser instead of inside the little player.
        web.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            if (e.Request is { } uri) Platform.OpenUrl(uri.ToString());
        };
        _frame.Child = web;
        web.Navigate(new Uri(_embedUrl + (_embedUrl.Contains('?') ? "&" : "?") + "autoplay=1"));
    }

    /// <summary>
    /// Modal's own player (<see cref="YouTubePlayer"/>) starts under the poster, which shows it's loading and fades
    /// away once the first frame plays. If YouTube won't play it here, the poster says so and opens it on YouTube.
    /// </summary>
    private void PlayYouTube()
    {
        if (_frame.Child is not Control poster) return;
        Details.TryGetValue(_watchUrl, out var details);
        var title = _posterTitle is { IsVisible: true, Text: { Length: > 0 } shown } ? shown : null;
        var player = _player = new YouTubePlayer(_embedUrl, _watchUrl, title, string.IsNullOrEmpty(details.Channel) ? null : details.Channel);

        _frame.Child = null;
        var stage = new Panel { Children = { player, poster } };
        _frame.Child = stage;
        ToolTip.SetTip(poster, null);
        if (_playBadge is { } badge)
        {
            var spinner = new LucideIcon { Kind = LucideIconKind.LoaderCircle, Size = 30, Foreground = Brushes.White };
            spinner.Classes.Add("spin");
            badge.Child = spinner;
            badge.RenderTransform = TransformOperations.Parse("scale(1)");
        }

        player.Started += () =>
        {
            poster.IsHitTestVisible = false;
            poster.Transitions = new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(260) } };
            poster.Opacity = 0;
            Avalonia.Threading.DispatcherTimer.RunOnce(() => stage.Children.Remove(poster), TimeSpan.FromMilliseconds(320));
            player.Focus();
        };
        player.Failed += reason =>
        {
            stage.Children.Remove(player);
            ShowCantPlay(reason);
        };
    }

    /// <summary>The poster again, darker, saying why the video can't play here, and opening it on YouTube when clicked.</summary>
    private void ShowCantPlay(string? reason)
    {
        _cantPlay = true;
        _playing = false;
        if (_playBadge is { } badge) badge.IsVisible = false;
        if (_posterPanel is not { } panel) return;
        if (_frame.Child is Panel stage && stage.Children.FirstOrDefault() is Control poster) ToolTip.SetTip(poster, "Watch on YouTube");

        panel.Children.Add(new Border { Background = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)), IsHitTestVisible = false });
        var pill = new Border
        {
            Background = Brushes.White,
            CornerRadius = new CornerRadius(17),
            Padding = new Thickness(16, 8),
            Margin = new Thickness(0, 8, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = "Watch on YouTube", FontWeight = FontWeight.SemiBold, Foreground = Brushes.Black, VerticalAlignment = VerticalAlignment.Center },
                    new LucideIcon { Kind = LucideIconKind.ExternalLink, Size = 15, Foreground = Brushes.Black, VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };
        panel.Children.Add(new StackPanel
        {
            Spacing = 8,
            MaxWidth = 440,
            Margin = new Thickness(24),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Children =
            {
                new TextBlock { Text = "This video can't play in Modal", Foreground = Brushes.White, FontSize = 16, FontWeight = FontWeight.SemiBold, TextAlignment = TextAlignment.Center },
                new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(reason) ? "It didn't load. YouTube may be unreachable." : reason,
                    Foreground = new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)), FontSize = 12.5,
                    TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxLines = 3,
                },
                pill,
            },
        });
    }

    // Always 16:9, as wide as allowed.
    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 640 : availableSize.Width;
        var size = new Size(width, width * 9 / 16);
        Child?.Measure(size);
        return size;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var size = new Size(finalSize.Width, finalSize.Width * 9 / 16);
        Child?.Arrange(new Rect(size));
        return size;
    }

    /// <summary>
    /// Builds an embed for an iframe address (YouTube gets its thumbnail and a watch link), or null when the
    /// address isn't a web link.
    /// </summary>
    public static VideoEmbed? FromIframe(string src, string? title)
    {
        var url = src.StartsWith("//", StringComparison.Ordinal) ? "https:" + src : src;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http")) return null;

        var youtube = System.Text.RegularExpressions.Regex.Match(url, @"youtube(?:-nocookie)?\.com/embed/([\w-]{6,})");
        if (youtube.Success)
        {
            var id = youtube.Groups[1].Value;
            // An iframe's title is often just "YouTube video player": then the video's real one is looked up.
            var meaningful = string.IsNullOrWhiteSpace(title) || title.Contains("YouTube video", StringComparison.OrdinalIgnoreCase) ? null : title;
            return new VideoEmbed($"https://www.youtube-nocookie.com/embed/{id}?rel=0&modestbranding=1",
                $"https://www.youtube.com/watch?v={id}",
                new[] { $"https://i.ytimg.com/vi/{id}/maxresdefault.jpg", $"https://i.ytimg.com/vi/{id}/sddefault.jpg", $"https://i.ytimg.com/vi/{id}/hqdefault.jpg" },
                meaningful, isYouTube: true);
        }
        return new VideoEmbed(url, url, Array.Empty<string>(), string.IsNullOrWhiteSpace(title) ? uri.Host : title);
    }
}
