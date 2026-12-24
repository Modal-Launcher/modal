using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Modal.Services;
using Modal.UI.Controls;
using Modal.UI.Icons;
using Modal.ViewModels.Dialogs;

namespace Modal.Controls;

/// <summary>
/// A video (YouTube, Vimeo, …) embedded in a page at 16:9. It shows the video's thumbnail with a play button first and
/// turns into the site's own player in place when clicked: every player is a browser engine, so they only start on
/// demand. The player is drawn by Avalonia (WebView2's offscreen mode), so it scrolls and clips with the page. Without
/// the WebView2 runtime the video opens in the browser instead.
/// <para>YouTube's rules for its player (developers.google.com/youtube/terms/required-minimum-functionality) decide a
/// lot here. Its player is shown exactly as YouTube makes it: nothing is drawn over it, no script or style goes into
/// its page, its corners aren't rounded off and it's never under 200 pixels high. Modal says who it is in the Referer,
/// one video plays at a time, and one that can't be seen stops. The title and the channel are under
/// the video, with a button for the links (YouTube's terms are one an app has to have).</para>
/// </summary>
public sealed class VideoEmbed : Decorator
{
    private const double Radius = 16;
    private const double MinHeightOfPlayer = 200;

    /// <summary>Modal's app ID (the same as its Flatpak and Mac app), as YouTube asks apps to send it.</summary>
    private const string Referer = "https://io.github.modallauncher.modal";


    /// <summary>The one playing: starting another puts this one's thumbnail back.</summary>
    private static VideoEmbed? _active;

    private readonly string _embedUrl;
    private readonly string _watchUrl;
    private readonly SquircleBorder _frame;
    private readonly Control _poster;
    private readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private Panel _posterPanel = null!;
    private Border _playBadge = null!;
    private NativeWebView? _web;
    private bool _cantPlay;

    public VideoEmbed(string embedUrl, string watchUrl, string[] thumbnails, string? title, bool isYouTube = false)
    {
        _embedUrl = embedUrl;
        _watchUrl = watchUrl;
        MaxWidth = 760;

        _frame = new SquircleBorder
        {
            CornerRadius = new CornerRadius(Radius),
            ClipToBounds = true,
            Background = Brushes.Black,
            Child = _poster = Poster(thumbnails),
        };
        Child = new StackPanel { Spacing = 8, Children = { new SixteenByNine { Child = _frame }, Caption(title, isYouTube) } };

        // A player nobody can see (its page or tab is hidden, or Modal is) mustn't keep playing.
        _watch.Tick += (_, _) =>
        {
            if (!IsEffectivelyVisible) Stop();
        };
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Stop();
    }

    /// <summary>What shows before the player starts: the video's own thumbnail as it is, with a play button in the middle.</summary>
    private Control Poster(string[] thumbnails)
    {
        var panel = _posterPanel = new Panel();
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
                if (e.Property != RemoteImage.IsLoadedProperty || !RemoteImage.GetIsLoaded(image) || image.Source is not null) return;
                if (++next < thumbnails.Length) RemoteImage.SetUrl(image, thumbnails[next]);
                else skeleton.IsVisible = false;
            };
            RemoteImage.SetDecodeWidth(image, 1280);
            RemoteImage.SetUrl(image, thumbnails[0]);
            panel.Children.Add(image);
        }

        // A round play button with a solid triangle, set a touch right so it looks centred.
        var play = _playBadge = new Border
        {
            Width = 72,
            Height = 72,
            CornerRadius = new CornerRadius(36),
            Background = new SolidColorBrush(Color.FromArgb(176, 12, 14, 18)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)),
            BorderThickness = new Thickness(1.5),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            RenderTransformOrigin = RelativePoint.Center,
            Transitions = new Transitions
            {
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

        var button = new Button
        {
            Content = panel,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        if (Application.Current?.TryFindResource("ModalCardButton", out var theme) == true && theme is ControlTheme controlTheme)
            button.Theme = controlTheme;
        button.PointerEntered += (_, _) => play.RenderTransform = TransformOperations.Parse("scale(1.07)");
        button.PointerExited += (_, _) => play.RenderTransform = TransformOperations.Parse("scale(1)");
        ToolTip.SetTip(button, "Play here");
        button.Click += (_, _) =>
        {
            if (_cantPlay) Platform.OpenUrl(_watchUrl);
            else Play();
        };
        return button;
    }

    /// <summary>Under the video: its title, and for YouTube its channel and a button for its links.</summary>
    private Control Caption(string? title, bool isYouTube)
    {
        var name = new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, IsVisible = !string.IsNullOrWhiteSpace(title) };
        var stack = new StackPanel { Spacing = 4, Children = { name } };
        if (!isYouTube) return stack;

        var channel = new TextBlock { Text = "YouTube", FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
        channel.Classes.Add("secondary");
        stack.Children.Add(channel);
        var links = new Button { Content = "YouTube links", VerticalAlignment = VerticalAlignment.Center };
        links.Classes.Add("quiet");
        links.Classes.Add("small");
        links.Click += (_, _) => ShowLinks(name.Text);
        Grid.SetColumn(links, 1);
        stack.VerticalAlignment = VerticalAlignment.Center;
        // The real title and channel, when the page only said "YouTube video player".
        _ = LoadDetailsAsync(_watchUrl, name, channel, keepTitle: !string.IsNullOrWhiteSpace(title));
        return new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 16, Children = { stack, links } };
    }

    /// <summary>The pop-up with the video's links. It lies over the page, and nothing may lie over YouTube's player, so that stops.</summary>
    private void ShowLinks(string? title)
    {
        if (AppServices.Current is not { } services) return;
        Stop();
        Details.TryGetValue(_watchUrl, out var details);
        _ = YouTubeLinksViewModel.ShowAsync(services.Dialogs, _watchUrl, title, details.Channel, details.ChannelUrl);
    }

    private static readonly Dictionary<string, (string Title, string Channel, string ChannelUrl)> Details = new();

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
                details = (node?["title"]?.GetValue<string>() ?? "", node?["author_name"]?.GetValue<string>() ?? "", node?["author_url"]?.GetValue<string>() ?? "");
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
        if (_web is not null) return;
        if (!CurseForgeKeyWindow.IsAvailable())
        {
            Platform.OpenUrl(_watchUrl);
            return;
        }
        _active?.Stop();
        _active = this;

        var web = _web = new NativeWebView();
        web.EnvironmentRequested += (_, e) =>
        {
            if (e is not WindowsWebView2EnvironmentRequestedEventArgs webView2) return;
            // Drawn through Avalonia, so it clips to the page while scrolling.
            webView2.ExperimentalOffscreen = true;
            webView2.IsInPrivateModeEnabled = true;
            webView2.AdditionalBrowserArguments = "--autoplay-policy=no-user-gesture-required";
            if (AppServices.Current is { } services)
                webView2.UserDataFolder = Path.Combine(services.Paths.Cache, "webview");
        };
        // A page in an app has no Referer of its own, and YouTube wants to know which app it's in (error 153 without).
        var page = new Uri(_embedUrl + (_embedUrl.Contains('?') ? "&" : "?") + "autoplay=1");
        web.WebResourceRequested += (_, e) =>
        {
            if (e.Request.Uri.Host == page.Host && e.Request.Uri.AbsolutePath == page.AbsolutePath)
                e.Request.Headers.TrySet("Referer", Referer);
        };
        // "Watch on YouTube", channel links, etc. open in the browser instead of inside the little player.
        web.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            if (e.Request is { } uri) Platform.OpenUrl(uri.ToString());
        };
        web.NavigationCompleted += (_, e) =>
        {
            if (e.IsSuccess || _web != web) return;
            Stop();
            ShowCantPlay();
        };
        _frame.CornerRadius = default;
        _frame.Child = web;
        web.Navigate(page);
        _watch.Start();
    }

    /// <summary>Ends the player and puts the thumbnail back.</summary>
    private void Stop()
    {
        _watch.Stop();
        if (_active == this) _active = null;
        if (_web is null) return;
        _web = null;
        _frame.CornerRadius = new CornerRadius(Radius);
        _frame.Child = _poster;
    }

    /// <summary>The thumbnail again, darker, saying the player didn't load, and opening the video's page when clicked.</summary>
    private void ShowCantPlay()
    {
        if (_cantPlay) return;
        _cantPlay = true;
        _playBadge.IsVisible = false;
        ToolTip.SetTip(_poster, null);
        _posterPanel.Children.Add(new Border { Background = new SolidColorBrush(Color.FromArgb(176, 0, 0, 0)), IsHitTestVisible = false });
        _posterPanel.Children.Add(new StackPanel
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
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Spacing = 8,
                    Children =
                    {
                        new TextBlock { Text = "Open in browser", Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center },
                        new LucideIcon { Kind = LucideIconKind.ExternalLink, Size = 16, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center },
                    },
                },
            },
        });
    }

    /// <summary>16:9, as wide as allowed, and never lower than YouTube allows its player to be.</summary>
    private sealed class SixteenByNine : Decorator
    {
        private static double HeightFor(double width) => Math.Max(MinHeightOfPlayer, width * 9 / 16);

        protected override Size MeasureOverride(Size availableSize)
        {
            var width = double.IsInfinity(availableSize.Width) ? 640 : availableSize.Width;
            var size = new Size(width, HeightFor(width));
            Child?.Measure(size);
            return size;
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            var size = new Size(finalSize.Width, HeightFor(finalSize.Width));
            Child?.Arrange(new Rect(size));
            return size;
        }
    }

    /// <summary>A YouTube video by its ID.</summary>
    public static VideoEmbed YouTube(string id, string? title) => new(
        $"https://www.youtube-nocookie.com/embed/{id}?rel=0&playsinline=1&fs=0",
        $"https://www.youtube.com/watch?v={id}",
        new[] { $"https://i.ytimg.com/vi/{id}/maxresdefault.jpg", $"https://i.ytimg.com/vi/{id}/sddefault.jpg", $"https://i.ytimg.com/vi/{id}/hqdefault.jpg" },
        title, isYouTube: true);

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
            // An iframe's title is often just "YouTube video player": then the video's real one is looked up.
            var meaningful = string.IsNullOrWhiteSpace(title) || title.Contains("YouTube video", StringComparison.OrdinalIgnoreCase) ? null : title;
            return YouTube(youtube.Groups[1].Value, meaningful);
        }
        return new VideoEmbed(url, url, Array.Empty<string>(), string.IsNullOrWhiteSpace(title) ? uri.Host : title);
    }
}
