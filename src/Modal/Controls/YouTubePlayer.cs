using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Modal.Services;
using Modal.UI.Controls;
using Modal.UI.Icons;
using Path = Avalonia.Controls.Shapes.Path;

namespace Modal.Controls;

/// <summary>
/// A YouTube video with Modal's own controls. YouTube's page plays the video, but none of its buttons show and no
/// input reaches it (in the offscreen browser its controls stopped answering once the video started); everything is
/// drawn here over it and drives the page's player through script: play and pause, a bar to go anywhere, volume,
/// captions, speed, full screen and a way out to YouTube itself. The controls fade away while it plays and the pointer
/// is still, and come back when it moves.
/// <para>Keys, while it has focus: Space or K plays and pauses, ← → go 5 seconds, J L 10, ↑ ↓ change the volume,
/// M mutes, C turns captions on and off, F is full screen and Esc leaves it.</para>
/// </summary>
public sealed class YouTubePlayer : Panel
{
    private const double PollSeconds = 0.25;
    private const double IdleSeconds = 2.5;
    private const double GiveUpSeconds = 25;
    private static readonly double[] Speeds = { 0.5, 0.75, 1, 1.25, 1.5, 2 };

    /// <summary>The volume and mute picked last, for the next video (this session).</summary>
    private static double? _sessionVolume;
    private static bool _sessionMuted;

    /// <summary>The one playing: starting another pauses it.</summary>
    private static YouTubePlayer? _playing;

    /// <summary>Its first frame is playing (the thumbnail over it can go).</summary>
    public event Action? Started;

    /// <summary>It can't play here: YouTube's reason, or null when it never loaded.</summary>
    public event Action<string?>? Failed;

    private readonly string _watchUrl;
    private readonly NativeWebView _web;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly DispatcherTimer _tick = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };

    // What the page said last
    private int _state = -1;
    private double _time, _duration, _loaded, _volume = 100, _rate = 1, _polledAt;
    private bool _muted, _captions, _hasCaptions, _polling, _started, _failed;
    private double? _seekTarget;
    private double _seekAt;

    // Pointer and keys
    private double _activeAt = -10, _keyAt = -10;
    private bool _pointerInside, _menuOpen, _chromeShown, _focusingFromPress;

    private readonly Border _surface;
    private readonly Panel _chrome;
    private readonly Control _topShade, _bottomShade;
    private readonly TextBlock _title, _channel;
    private readonly MediaBar _seek, _volumeBar;
    private readonly Border _bubble;
    private readonly TextBlock _bubbleText, _timeText;
    private readonly Button _playButton, _volumeButton, _captionsButton, _speedButton, _fullButton;
    private readonly Path _playGlyph, _speaker, _waveNear, _waveFar, _muteCross;
    private readonly Border _captionsBadge;
    private readonly TextBlock _speedText;
    private readonly LucideIcon _fullIcon;
    private readonly Border _volumeTrack;
    private readonly Border _bezel;
    private readonly Path _bezelGlyph;
    private readonly LucideIcon _spinner;
    private readonly Panel _ended;

    public YouTubePlayer(string embedUrl, string watchUrl, string? title, string? channel)
    {
        _watchUrl = watchUrl;
        Background = Brushes.Black;
        Focusable = true;
        ClipToBounds = true;

        _web = new NativeWebView { IsHitTestVisible = false, Focusable = false };
        _web.EnvironmentRequested += (_, e) =>
        {
            if (e is not WindowsWebView2EnvironmentRequestedEventArgs webView2) return;
            // Drawn through Avalonia, so it clips to the page while scrolling and sits under dialogs and these controls.
            webView2.ExperimentalOffscreen = true;
            webView2.IsInPrivateModeEnabled = true;
            webView2.AdditionalBrowserArguments = "--autoplay-policy=no-user-gesture-required";
            if (AppServices.Current is { } services)
                webView2.UserDataFolder = System.IO.Path.Combine(services.Paths.Cache, "webview");
        };
        // YouTube refuses to play embeds that don't say which page they're on (error 153).
        _web.WebResourceRequested += (_, e) =>
        {
            if (e.Request.Uri.Host.Contains("youtube", StringComparison.OrdinalIgnoreCase))
                e.Request.Headers.TrySet("Referer", "https://modrinth.com/");
        };
        _web.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            if (e.Request is { } uri) Platform.OpenUrl(uri.ToString());
        };
        Children.Add(_web);

        // Over the video: catches the pointer (a click plays or pauses, a double click is full screen).
        _surface = new Border { Background = Brushes.Transparent };
        _surface.Tapped += (_, _) => TogglePlay(flash: true);
        _surface.DoubleTapped += (_, _) => ToggleFullScreen();
        Children.Add(_surface);

        _spinner = new LucideIcon
        {
            Kind = LucideIconKind.LoaderCircle, Size = 44, Foreground = Brushes.White, IsVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false,
        };
        _spinner.Classes.Add("spin");
        Children.Add(_spinner);

        _bezelGlyph = Glyph(PlayData, 30);
        _bezel = new Border
        {
            Width = 72, Height = 72, CornerRadius = new CornerRadius(36), Background = new SolidColorBrush(Color.FromArgb(140, 0, 0, 0)),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false, Opacity = 0, RenderTransformOrigin = RelativePoint.Center, Child = _bezelGlyph,
        };
        Children.Add(_bezel);

        // Played to the end: a dimmed last frame and a way to watch again.
        var replay = new Button
        {
            Theme = ChromeButtonTheme, Width = 72, Height = 72, CornerRadius = new CornerRadius(36),
            Background = new SolidColorBrush(Color.FromArgb(150, 12, 14, 18)),
            Content = new LucideIcon { Kind = LucideIconKind.RotateCcw, Size = 30, Foreground = Brushes.White },
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(replay, "Watch again");
        replay.Click += (_, _) =>
        {
            Send("p.seekTo(0,true);p.playVideo();");
            _state = 1;
            _time = 0;
            _polledAt = Now;
        };
        _ended = new Panel { IsVisible = false, Background = new SolidColorBrush(Color.FromArgb(110, 0, 0, 0)), Children = { replay } };
        Children.Add(_ended);

        // ---- The controls
        _topShade = new Border { Height = 110, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Background = Shade(top: true) };
        _bottomShade = new Border { Height = 130, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false, Background = Shade(top: false) };

        _title = new TextBlock
        {
            Text = title, Foreground = Brushes.White, FontSize = 15.5, FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis, IsVisible = !string.IsNullOrWhiteSpace(title),
        };
        _channel = new TextBlock
        {
            Text = channel, Foreground = new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)), FontSize = 12.5,
            TextTrimming = TextTrimming.CharacterEllipsis, IsVisible = !string.IsNullOrWhiteSpace(channel),
        };
        var heading = new StackPanel
        {
            Spacing = 4, Margin = new Thickness(16, 16, 16, 0), VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false, Children = { _title, _channel },
        };

        var accent = Application.Current is { } app && app.TryGetResource("ModalAccentBrush", app.ActualThemeVariant, out var found) && found is IBrush brush
            ? brush : new SolidColorBrush(Color.Parse("#5CC8FF"));
        _seek = new MediaBar { Fill = accent };
        _seek.Hovered += _ => PlaceBubble();
        _seek.Scrubbed += at => { PlaceBubble(); Wake(); };
        _seek.Committed += at => SeekTo(at * _duration);

        _bubbleText = new TextBlock { Foreground = Brushes.White, FontSize = 12, FontWeight = FontWeight.SemiBold };
        _bubble = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(215, 16, 18, 22)), CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 4), IsVisible = false, IsHitTestVisible = false, Child = _bubbleText,
        };
        var bubbleLayer = new Canvas { IsHitTestVisible = false, Children = { _bubble } };
        var seekRow = new Panel { Margin = new Thickness(16, 0), Children = { _seek, bubbleLayer } };

        _playGlyph = Glyph(PlayData, 20);
        _playButton = ChromeButton(_playGlyph, "Play", () => TogglePlay(flash: false));

        _speaker = new Path { Data = Geometry.Parse(SpeakerData), Fill = Brushes.White };
        _waveNear = Stroke("M15.6 9.4a3.8 3.8 0 0 1 0 5.2");
        _waveFar = Stroke("M18.3 6.8a7.6 7.6 0 0 1 0 10.4");
        _muteCross = Stroke("M16 9.6l4.8 4.8M20.8 9.6L16 14.4");
        var speakerIcon = new Viewbox { Width = 22, Height = 22, Child = new Canvas { Width = 24, Height = 24, Children = { _speaker, _waveNear, _waveFar, _muteCross } } };
        _volumeButton = ChromeButton(speakerIcon, "Mute", ToggleMute);
        _volumeBar = new MediaBar { Fill = Brushes.White, Width = 64, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 8, 0) };
        _volumeBar.Scrubbed += at => SetVolume(at * 100, save: false);
        _volumeBar.Committed += at => SetVolume(at * 100, save: true);
        // The slider opens beside the button while the pointer is over either
        _volumeTrack = new Border
        {
            Width = 0, ClipToBounds = true, Child = _volumeBar,
            Transitions = new Transitions { new DoubleTransition { Property = WidthProperty, Duration = TimeSpan.FromMilliseconds(180), Easing = new CubicEaseOut() } },
        };
        var volume = new StackPanel { Orientation = Orientation.Horizontal, Background = Brushes.Transparent, Children = { _volumeButton, _volumeTrack } };
        volume.PointerEntered += (_, _) => _volumeTrack.Width = 78;
        volume.PointerExited += (_, _) => { if (!_volumeBar.IsDragging) _volumeTrack.Width = 0; };
        _volumeBar.PointerCaptureLost += (_, _) => { if (!volume.IsPointerOver) _volumeTrack.Width = 0; };

        _timeText = new TextBlock
        {
            Foreground = Brushes.White, FontSize = 13, FontWeight = FontWeight.Medium, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0), Text = "0:00 / 0:00",
            FontFeatures = new FontFeatureCollection { new FontFeature { Tag = "tnum", Value = 1 } },
        };

        _captionsBadge = new Border
        {
            BorderBrush = Brushes.White, BorderThickness = new Thickness(1.6), CornerRadius = new CornerRadius(4),
            Padding = new Thickness(4, 0), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = "CC", FontSize = 10.5, FontWeight = FontWeight.Bold, Foreground = Brushes.White },
        };
        _captionsButton = ChromeButton(_captionsBadge, "Captions", ToggleCaptions);
        _captionsButton.IsVisible = false;

        _speedText = new TextBlock { FontSize = 12.5, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
        _speedButton = ChromeButton(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 4,
            Children = { new LucideIcon { Kind = LucideIconKind.Gauge, Size = 19, Foreground = Brushes.White }, _speedText },
        }, "Playback speed", () => { });
        _speedButton.MinWidth = 38;
        _speedButton.Width = double.NaN;
        _speedButton.Padding = new Thickness(8, 0);
        _speedButton.Flyout = SpeedMenu();

        var youtube = ChromeButton(new LucideIcon { Kind = LucideIconKind.ExternalLink, Size = 18, Foreground = Brushes.White }, "Watch on YouTube", () =>
        {
            Send("p.pauseVideo();");
            Platform.OpenUrl(WatchAt());
        });

        _fullIcon = new LucideIcon { Kind = LucideIconKind.Maximize, Size = 18, Foreground = Brushes.White };
        _fullButton = ChromeButton(_fullIcon, "Full screen", ToggleFullScreen);

        var row = new Grid
        {
            Height = 42, Margin = new Thickness(8, 0, 8, 8),
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,*,Auto,Auto,Auto,Auto"),
        };
        void Put(Control control, int column)
        {
            Grid.SetColumn(control, column);
            row.Children.Add(control);
        }
        Put(_playButton, 0);
        Put(volume, 1);
        Put(_timeText, 2);
        Put(_captionsButton, 4);
        Put(_speedButton, 5);
        Put(youtube, 6);
        Put(_fullButton, 7);

        var bottom = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Children = { seekRow, row } };
        _chrome = new Panel
        {
            Opacity = 0, IsHitTestVisible = false,
            Transitions = new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(200), Easing = new CubicEaseOut() } },
            Children = { _topShade, _bottomShade, heading, bottom },
        };
        Children.Add(_chrome);

        // Any movement over it shows the controls again
        AddHandler(PointerMovedEvent, (_, _) => Wake(), RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerPressedEvent, (_, _) =>
        {
            Wake();
            _focusingFromPress = true;
            Focus(NavigationMethod.Pointer);
            _focusingFromPress = false;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        // Focus from a press doesn't scroll the page to show all of the player: that moved the bar being dragged.
        AddHandler(RequestBringIntoViewEvent, (_, e) =>
        {
            if (_focusingFromPress && e.TargetObject == this) e.Handled = true;
        });
        PointerEntered += (_, _) => { _pointerInside = true; Wake(); };
        PointerExited += (_, _) => _pointerInside = false;

        _tick.Tick += (_, _) => Tick();
        UpdateVolumeLook();
        _web.Navigate(new Uri(embedUrl + (embedUrl.Contains('?') ? "&" : "?") + "autoplay=1&controls=0&playsinline=1&iv_load_policy=3&disablekb=1&fs=0"));
    }

    private double Now => _clock.Elapsed.TotalSeconds;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _tick.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _tick.Stop();
        if (_playing == this) _playing = null;
    }

    // ------------------------------------------------------------------------------------------------ The page

    /// <summary>
    /// Run before every command: hides YouTube's own controls, title, "More videos" and the rest (the new embed draws
    /// them in #player-controls, outside the player) and captions until they're asked for, and reads the state.
    /// </summary>
    private const string Boot = """
        if(!window.__modal){window.__modal={
          css:function(){
            if(!document.head||document.getElementById('__modal_css'))return;
            var s=document.createElement('style');s.id='__modal_css';
            s.textContent='#player-controls,#movie_player>:not(.html5-video-container):not(#ytp-caption-window-container){display:none!important}html,body{background:#000!important}';
            document.head.appendChild(s);
            var c=document.createElement('style');c.id='__modal_cc';
            c.textContent='#ytp-caption-window-container{display:none!important}';
            document.head.appendChild(c);
          },
          state:function(p){
            var o={s:-2};
            try{
              o.s=p.getPlayerState();o.t=p.getCurrentTime();o.d=p.getDuration();o.l=p.getVideoLoadedFraction();
              o.v=p.getVolume();o.m=p.isMuted();o.r=p.getPlaybackRate();
              var d=p.getVideoData&&p.getVideoData();if(d){o.ti=d.title;o.au=d.author;}
              var r=p.getPlayerResponse&&p.getPlayerResponse();var st=r&&r.playabilityStatus;
              if(st&&st.status&&st.status!=='OK')o.e=st.reason||st.status;
              if(p.classList.contains('ytp-embed-error')){
                var w=document.querySelector('.ytp-error-content-wrap-reason')||document.querySelector('.ytp-error');
                o.e=(w&&w.textContent.trim())||o.e||'This video is unavailable';
              }
              if(o.s===1&&!window.__modal.cm){window.__modal.cm=1;try{p.loadModule('captions')}catch(x){}}
              try{var tl=p.getOption('captions','tracklist');o.c=tl?tl.length:0}catch(x){o.c=0}
            }catch(x){}
            var cc=document.getElementById('__modal_cc');o.cc=!!cc&&cc.disabled;
            return o;
          }
        };}
        window.__modal.css();
        """;

    private static string Script(string command) =>
        "(function(){" + Boot + "var p=document.getElementById('movie_player');if(!p||!p.getPlayerState)return JSON.stringify({s:-2});"
        + "try{" + command + "}catch(x){}return JSON.stringify(window.__modal.state(p));})()";

    private async void Send(string command)
    {
        try
        {
            Apply(await _web.InvokeScript(Script(command)));
        }
        catch
        {
            // The page is between loads: the next poll catches up
        }
    }

    private async void Poll()
    {
        if (_polling) return;
        _polling = true;
        try
        {
            Apply(await _web.InvokeScript(Script("")));
        }
        catch
        {
        }
        finally
        {
            _polling = false;
        }
    }

    private void Apply(string? raw)
    {
        if (string.IsNullOrEmpty(raw) || _failed) return;
        var json = raw.StartsWith('"') ? JsonSerializer.Deserialize<string>(raw) : raw;
        if (string.IsNullOrEmpty(json)) return;
        using var document = JsonDocument.Parse(json);
        var o = document.RootElement;
        double Number(string name, double fallback) =>
            o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : fallback;
        bool Flag(string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
        string? Text(string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        var state = (int)Number("s", -2);
        if (Text("e") is { } error && !_started)
        {
            Fail(error);
            return;
        }
        if (state == -2) return;

        _state = state;
        _time = Number("t", _time);
        _duration = Number("d", _duration);
        _loaded = Number("l", _loaded);
        _volume = Number("v", _volume);
        _muted = Flag("m");
        _rate = Number("r", _rate);
        _captions = Flag("cc");
        _hasCaptions |= Number("c", 0) > 0;
        _polledAt = Now;
        if (_seekTarget is { } target && (Math.Abs(_time - target) < 1.5 || Now - _seekAt > 2)) _seekTarget = null;

        if (Text("ti") is { Length: > 0 } title && string.IsNullOrWhiteSpace(_title.Text))
        {
            _title.Text = title;
            _title.IsVisible = true;
        }
        if (Text("au") is { Length: > 0 } author && string.IsNullOrWhiteSpace(_channel.Text))
        {
            _channel.Text = author;
            _channel.IsVisible = true;
        }

        if (state == 1)
        {
            if (_playing != this)
            {
                _playing?.Pause();
                _playing = this;
            }
            if (!_started && _time > 0)
            {
                _started = true;
                if (_sessionVolume is { } saved && (Math.Abs(saved - _volume) > 0.5 || _sessionMuted != _muted))
                    Send($"p.setVolume({saved.ToString(CultureInfo.InvariantCulture)});" + (_sessionMuted ? "p.mute();" : "p.unMute();"));
                Started?.Invoke();
            }
        }
        UpdateLook();
    }

    private void Fail(string? reason)
    {
        if (_failed) return;
        _failed = true;
        _tick.Stop();
        Failed?.Invoke(reason);
    }

    // ------------------------------------------------------------------------------------------------ Commands

    public void Pause()
    {
        if (_state != 1 && _state != 3) return;
        Send("p.pauseVideo();");
        _state = 2;
        UpdateLook();
    }

    private void TogglePlay(bool flash)
    {
        if (!_started) return;
        var play = _state is not (1 or 3);
        if (_state == 0) Send("p.seekTo(0,true);p.playVideo();");
        else Send(play ? "p.playVideo();" : "p.pauseVideo();");
        _time = Position;
        _polledAt = Now;
        _state = play ? 1 : 2;
        if (flash) Flash(play);
        UpdateLook();
    }

    private double Position
    {
        get
        {
            if (_seekTarget is { } target) return target;
            var time = _state == 1 ? _time + (Now - _polledAt) * _rate : _time;
            return _duration > 0 ? Math.Clamp(time, 0, _duration) : Math.Max(0, time);
        }
    }

    private void SeekTo(double seconds)
    {
        if (_duration <= 0) return;
        seconds = Math.Clamp(seconds, 0, Math.Max(0, _duration - 0.25));
        _seekTarget = seconds;
        _seekAt = Now;
        if (_state == 0) _state = 2;
        Send($"p.seekTo({seconds.ToString(CultureInfo.InvariantCulture)},true);");
        UpdateLook();
    }

    private void SetVolume(double volume, bool save)
    {
        volume = Math.Clamp(Math.Round(volume), 0, 100);
        _volume = volume;
        _muted = volume == 0;
        Send($"p.setVolume({volume.ToString(CultureInfo.InvariantCulture)});" + (volume > 0 ? "p.unMute();" : "p.mute();"));
        if (save) Remember();
        UpdateVolumeLook();
    }

    private void ToggleMute()
    {
        if (_muted || _volume == 0)
        {
            if (_volume == 0) _volume = 50;
            _muted = false;
            Send($"p.setVolume({_volume.ToString(CultureInfo.InvariantCulture)});p.unMute();");
        }
        else
        {
            _muted = true;
            Send("p.mute();");
        }
        Remember();
        UpdateVolumeLook();
    }

    private void Remember()
    {
        _sessionVolume = _volume;
        _sessionMuted = _muted;
    }

    private void ToggleCaptions()
    {
        _captions = !_captions;
        Send(_captions
            ? "document.getElementById('__modal_cc').disabled=true;if(!p.isSubtitlesOn())p.toggleSubtitles();"
            : "document.getElementById('__modal_cc').disabled=false;");
        UpdateLook();
    }

    private void SetSpeed(double speed)
    {
        _time = Position;
        _polledAt = Now;
        _rate = speed;
        Send($"p.setPlaybackRate({speed.ToString(CultureInfo.InvariantCulture)});");
        UpdateLook();
    }

    /// <summary>The watch page at the moment it's at, so YouTube carries on from there.</summary>
    private string WatchAt() => Position >= 1 ? $"{_watchUrl}&t={(int)Position}s" : _watchUrl;

    // ------------------------------------------------------------------------------------------------ Keys

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Shift)) return;
        var handled = true;
        switch (e.Key)
        {
            case Key.Space or Key.K: TogglePlay(flash: true); break;
            case Key.Left: SeekTo(Position - 5); break;
            case Key.Right: SeekTo(Position + 5); break;
            case Key.J: SeekTo(Position - 10); break;
            case Key.L: SeekTo(Position + 10); break;
            case Key.Home: SeekTo(0); break;
            case Key.Up: SetVolume((_muted ? 0 : _volume) + 5, save: true); break;
            case Key.Down: SetVolume((_muted ? 0 : _volume) - 5, save: true); break;
            case Key.M: ToggleMute(); break;
            case Key.C when _hasCaptions: ToggleCaptions(); break;
            case Key.F: ToggleFullScreen(); break;
            case Key.Escape when _fullScreen is not null: ExitFullScreen(); break;
            default: handled = false; break;
        }
        if (!handled) return;
        e.Handled = true;
        _keyAt = Now;
    }

    // ------------------------------------------------------------------------------------------------ Look

    private void Wake() => _activeAt = Now;

    private void Tick()
    {
        var now = Now;
        if (!_started && now > GiveUpSeconds)
        {
            Fail(null);
            return;
        }
        if (now - _polledAt >= PollSeconds) Poll();

        var show = _started && (_state is not 1 and not 3 || _menuOpen || _seek.IsDragging || _volumeBar.IsDragging
            || now - _keyAt < IdleSeconds || _pointerInside && (now - _activeAt < IdleSeconds || IsOverControls()));
        if (show != _chromeShown)
        {
            _chromeShown = show;
            _chrome.Opacity = show ? 1 : 0;
            _chrome.IsHitTestVisible = show;
            // Out of the way while watching: no pointer over the picture either
            _surface.Cursor = show || !_pointerInside ? Cursor.Default : new Cursor(StandardCursorType.None);
            if (!show) _bubble.IsVisible = false;
        }
        if (show) UpdateProgress();
    }

    private bool IsOverControls()
    {
        foreach (var child in _chrome.Children)
            if (child.IsHitTestVisible && child.IsPointerOver) return true;
        return false;
    }

    private void UpdateLook()
    {
        var playing = _state is 1 or 3;
        _playGlyph.Data = Geometry.Parse(playing ? PauseData : PlayData);
        ToolTip.SetTip(_playButton, playing ? "Pause" : "Play");
        _spinner.IsVisible = _started && (_state == 3 || _seekTarget is not null && _state != 2);
        _ended.IsVisible = _started && _state == 0;

        _captionsButton.IsVisible = _hasCaptions;
        _captionsBadge.Background = _captions ? Brushes.White : Brushes.Transparent;
        ((TextBlock)_captionsBadge.Child!).Foreground = _captions ? Brushes.Black : Brushes.White;

        _speedText.IsVisible = Math.Abs(_rate - 1) > 0.01;
        _speedText.Text = SpeedName(_rate);
        UpdateVolumeLook();
        UpdateProgress();
    }

    private void UpdateVolumeLook()
    {
        var level = _muted ? 0 : _volume;
        _muteCross.IsVisible = level == 0;
        _waveNear.IsVisible = level > 0;
        _waveFar.IsVisible = level >= 50;
        ToolTip.SetTip(_volumeButton, level == 0 ? "Unmute" : "Mute");
        if (!_volumeBar.IsDragging) _volumeBar.Value = level / 100;
    }

    private void UpdateProgress()
    {
        var position = Position;
        if (!_seek.IsDragging) _seek.Value = _duration > 0 ? position / _duration : 0;
        _seek.Buffered = _loaded;
        var shown = _seek.IsDragging ? _seek.Value * _duration : position;
        _timeText.Text = $"{Clock(shown)} / {Clock(_duration)}";
    }

    /// <summary>The time under the pointer, above the bar.</summary>
    private void PlaceBubble()
    {
        var at = _seek.IsDragging ? _seek.Value : _seek.Hover;
        if (at is not { } fraction || _duration <= 0)
        {
            _bubble.IsVisible = false;
            return;
        }
        _bubbleText.Text = Clock(fraction * _duration);
        _bubble.IsVisible = true;
        _bubble.Measure(Size.Infinity);
        var width = _bubble.DesiredSize.Width;
        var x = Math.Clamp(fraction * _seek.Bounds.Width - width / 2, -6, _seek.Bounds.Width - width + 6);
        Canvas.SetLeft(_bubble, x);
        Canvas.SetTop(_bubble, -_bubble.DesiredSize.Height - 4);
        UpdateProgress();
    }

    /// <summary>The play or pause sign swelling in the middle and fading, after a click on the picture.</summary>
    private void Flash(bool playing)
    {
        _bezelGlyph.Data = Geometry.Parse(playing ? PlayData : PauseData);
        _bezelGlyph.Margin = new Thickness(playing ? 4 : 0, 0, 0, 0);
        var motion = Motion.IsEnabled;
        // Straight to the start, then a transition to the end from the next frame
        _bezel.Transitions = null;
        _bezel.Opacity = 0.95;
        _bezel.RenderTransform = TransformOperations.Parse(motion ? "scale(0.85)" : "scale(1)");
        var flash = ++_flashes;
        void Go()
        {
            if (flash != _flashes) return;
            var easing = new CubicEaseOut();
            var duration = TimeSpan.FromMilliseconds(motion ? 500 : 300);
            _bezel.Transitions = new Transitions
            {
                new DoubleTransition { Property = OpacityProperty, Duration = duration, Easing = easing },
                new TransformOperationsTransition { Property = RenderTransformProperty, Duration = duration, Easing = easing },
            };
            _bezel.Opacity = 0;
            _bezel.RenderTransform = TransformOperations.Parse(motion ? "scale(1.25)" : "scale(1)");
        }
        if (TopLevel.GetTopLevel(this) is { } top) top.RequestAnimationFrame(_ => Go());
        else Go();
    }

    private int _flashes;

    private static string Clock(double seconds)
    {
        if (double.IsNaN(seconds) || seconds < 0) seconds = 0;
        var time = TimeSpan.FromSeconds(Math.Floor(seconds));
        return time.TotalHours >= 1 ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}" : $"{time.Minutes}:{time.Seconds:00}";
    }

    private static string SpeedName(double speed) => speed.ToString("0.##", CultureInfo.CurrentCulture) + "×";

    // ------------------------------------------------------------------------------------------------ Speed menu

    private Flyout SpeedMenu()
    {
        var rows = new StackPanel { Width = 170, Spacing = 4 };
        MenuRows.SetClosesOnClick(rows, true);
        var flyout = new Flyout { Placement = PlacementMode.TopEdgeAlignedRight, VerticalOffset = -6, Content = rows };
        flyout.FlyoutPresenterClasses.Add("menu");
        flyout.Opening += (_, _) =>
        {
            rows.Children.Clear();
            rows.Children.Add(Themed(new TextBlock { Text = "Playback speed", FontSize = 12, Margin = new Thickness(8, 4, 8, 4) },
                TextBlock.ForegroundProperty, "ModalTextMutedBrush"));
            foreach (var speed in Speeds)
            {
                var current = Math.Abs(speed - _rate) < 0.01;
                var row = new Button
                {
                    Content = new Grid
                    {
                        ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                        Children =
                        {
                            Themed(new TextBlock { Text = speed == 1 ? "Normal" : SpeedName(speed), VerticalAlignment = VerticalAlignment.Center },
                                TextBlock.ForegroundProperty, "ModalTextBrush"),
                            Themed(new LucideIcon { Kind = LucideIconKind.Check, Size = 16, IsVisible = current, [Grid.ColumnProperty] = 1 },
                                LucideIcon.ForegroundProperty, "ModalAccentTextBrush"),
                        },
                    },
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                };
                row.Classes.Add("menu-row");
                row.Click += (_, _) => SetSpeed(speed);
                rows.Children.Add(row);
            }
        };
        flyout.Opened += (_, _) => _menuOpen = true;
        flyout.Closed += (_, _) =>
        {
            _menuOpen = false;
            Wake();
            Focus();
        };
        return flyout;
    }

    /// <summary>The theme's colour for <paramref name="property"/>, following it when the theme changes.</summary>
    private static T Themed<T>(T control, AvaloniaProperty property, string key) where T : Control
    {
        control.Bind(property, control.GetResourceObservable(key));
        return control;
    }

    // ------------------------------------------------------------------------------------------------ Full screen

    /// <summary>What full screen changed in the window, put back on leaving it.</summary>
    private sealed record FullScreenState(Window Window, WindowState Before, List<(Visual Visual, bool Clips, bool ClipSet, Geometry? Clip, int ZIndex, bool ZSet)> Ancestors);

    private FullScreenState? _fullScreen;
    private Rect _fullRect;
    private readonly Border _backdrop = new() { Background = Brushes.Black, IsVisible = false };

    private void ToggleFullScreen()
    {
        if (_fullScreen is null) EnterFullScreen();
        else ExitFullScreen();
    }

    /// <summary>
    /// Fills the screen: the window goes full screen and the player is laid out over all of it from where it is in
    /// the page, drawn above everything else and unclipped. It isn't moved anywhere (the browser in it would start
    /// the video again), so the video carries on without a pause.
    /// </summary>
    private void EnterFullScreen()
    {
        if (TopLevel.GetTopLevel(this) is not Window window || _fullScreen is not null) return;

        var ancestors = new List<(Visual, bool, bool, Geometry?, int, bool)>();
        for (Visual? visual = this; visual is not null && visual != window; visual = visual.GetVisualParent())
        {
            ancestors.Add((visual, visual.ClipToBounds, visual.IsSet(ClipToBoundsProperty), visual.Clip, visual.ZIndex, visual.IsSet(ZIndexProperty)));
            visual.ClipToBounds = false;
            if (visual.Clip is not null) visual.Clip = null;
            visual.ZIndex = 100_000; // above everything beside it, at every level: the sidebar, title bar, dialogs
        }
        _fullScreen = new FullScreenState(window, window.WindowState, ancestors);
        if (!Children.Contains(_backdrop)) Children.Insert(0, _backdrop);
        _backdrop.IsVisible = true;
        window.WindowState = WindowState.FullScreen;
        window.AddHandler(KeyDownEvent, OnWindowKey, RoutingStrategies.Tunnel);
        window.LayoutUpdated += OnWindowLayout;
        _fullIcon.Kind = LucideIconKind.Minimize2;
        ToolTip.SetTip(_fullButton, "Exit full screen");
        InvalidateMeasure();
        Focus();
    }

    public void ExitFullScreen()
    {
        if (_fullScreen is not { } full) return;
        _fullScreen = null;
        full.Window.RemoveHandler(KeyDownEvent, OnWindowKey);
        full.Window.LayoutUpdated -= OnWindowLayout;
        full.Window.WindowState = full.Before == WindowState.FullScreen ? WindowState.Normal : full.Before;
        for (var i = full.Ancestors.Count - 1; i >= 0; i--)
        {
            var (visual, clips, clipSet, clip, zIndex, zSet) = full.Ancestors[i];
            if (zSet) visual.ZIndex = zIndex;
            else visual.ClearValue(ZIndexProperty);
            // A rounded border's clip comes from ClipToBounds and is made again from it
            if (clip is not null && visual is not SquircleBorder && visual.GetVisualParent() is not SquircleBorder) visual.Clip = clip;
            if (clipSet) visual.ClipToBounds = clips;
            else visual.ClearValue(ClipToBoundsProperty);
        }
        _backdrop.IsVisible = false;
        _fullIcon.Kind = LucideIconKind.Maximize;
        ToolTip.SetTip(_fullButton, "Full screen");
        InvalidateMeasure();
        Focus();
    }

    /// <summary>The window's area, in this player's own coordinates (through the page's scrolling and zoom).</summary>
    private Rect? WindowRect()
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return null;
        var from = top.TranslatePoint(default, this);
        var to = top.TranslatePoint(new Point(top.ClientSize.Width, top.ClientSize.Height), this);
        return from is { } a && to is { } b ? new Rect(a, b) : null;
    }

    // The page scrolled or the window changed size: follow it
    private void OnWindowLayout(object? sender, EventArgs e)
    {
        if (_fullScreen is not null && WindowRect() is { } rect && rect != _fullRect) InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (_fullScreen is null || WindowRect() is not { } rect) return base.MeasureOverride(availableSize);
        foreach (var child in Children) child.Measure(rect.Size);
        return default;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (_fullScreen is null || WindowRect() is not { } rect) return base.ArrangeOverride(finalSize);
        _fullRect = rect;
        foreach (var child in Children) child.Arrange(rect);
        return finalSize;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (_fullScreen is not null) e.Handled = true; // the page under it stays where it is
    }

    private void OnWindowKey(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        ExitFullScreen();
    }

    // ------------------------------------------------------------------------------------------------ Parts

    private const string PlayData = "M8 5.6v12.8c0 .9 1 1.5 1.8 1l10-6.4a1.2 1.2 0 0 0 0-2L9.8 4.6C9 4.1 8 4.7 8 5.6z";
    private const string PauseData = "M7.2 4.8h2.6c.7 0 1.2.5 1.2 1.2v12c0 .7-.5 1.2-1.2 1.2H7.2c-.7 0-1.2-.5-1.2-1.2V6c0-.7.5-1.2 1.2-1.2zm7 0h2.6c.7 0 1.2.5 1.2 1.2v12c0 .7-.5 1.2-1.2 1.2h-2.6c-.7 0-1.2-.5-1.2-1.2V6c0-.7.5-1.2 1.2-1.2z";
    private const string SpeakerData = "M3.5 9.6c0-.6.4-1 1-1h2.9l3.9-3.3c.7-.6 1.7-.1 1.7.8v11.8c0 .9-1 1.4-1.7.8l-3.9-3.3H4.5c-.6 0-1-.4-1-1z";

    /// <summary>A filled sign on a 24 grid.</summary>
    private static Path Glyph(string data, double size) => new()
    {
        Data = Geometry.Parse(data), Fill = Brushes.White, Stretch = Stretch.Uniform, Width = size, Height = size,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>A stroked line on the speaker's 24 grid (its sound waves and the mute cross).</summary>
    private static Path Stroke(string data) => new()
    {
        Data = Geometry.Parse(data), Stroke = Brushes.White, StrokeThickness = 2, StrokeLineCap = PenLineCap.Round,
    };

    private static IBrush Shade(bool top) => new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, top ? 0 : 1, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0, top ? 1 : 0, RelativeUnit.Relative),
        GradientStops =
        {
            new GradientStop(Color.FromArgb((byte)(top ? 150 : 190), 0, 0, 0), 0),
            new GradientStop(Color.FromArgb((byte)(top ? 60 : 80), 0, 0, 0), 0.5),
            new GradientStop(Color.FromArgb(0, 0, 0, 0), 1),
        },
    };

    private Button ChromeButton(Control content, string tip, Action click)
    {
        var button = new Button
        {
            Theme = ChromeButtonTheme, Width = 38, Height = 38, CornerRadius = new CornerRadius(19),
            Content = content, VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(button, tip);
        button.Click += (_, _) =>
        {
            click();
            Wake();
        };
        return button;
    }

    /// <summary>A round see-through button: lighter under the pointer, a little smaller pressed.</summary>
    private static readonly ControlTheme ChromeButtonTheme = MakeChromeButtonTheme();

    private static ControlTheme MakeChromeButtonTheme()
    {
        var theme = new ControlTheme(typeof(Button));
        theme.Setters.Add(new Setter(BackgroundProperty, Brushes.Transparent));
        theme.Setters.Add(new Setter(TemplatedControl.ForegroundProperty, Brushes.White));
        theme.Setters.Add(new Setter(CursorProperty, new Cursor(StandardCursorType.Hand)));
        theme.Setters.Add(new Setter(RenderTransformOriginProperty, RelativePoint.Center));
        theme.Setters.Add(new Setter(TransitionsProperty, new Transitions
        {
            new BrushTransition { Property = BackgroundProperty, Duration = TimeSpan.FromMilliseconds(120) },
            new TransformOperationsTransition { Property = RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(110) },
        }));
        theme.Setters.Add(new Setter(TemplatedControl.TemplateProperty, new FuncControlTemplate<Button>((button, _) => new Border
        {
            [!Border.BackgroundProperty] = button[!BackgroundProperty],
            [!Border.CornerRadiusProperty] = button[!TemplatedControl.CornerRadiusProperty],
            [!Border.PaddingProperty] = button[!TemplatedControl.PaddingProperty],
            Child = new ContentPresenter
            {
                Name = "PART_ContentPresenter",
                [!ContentPresenter.ContentProperty] = button[!ContentControl.ContentProperty],
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        })));
        var over = new Style(x => x.Nesting().Class(":pointerover"));
        over.Setters.Add(new Setter(BackgroundProperty, new SolidColorBrush(Color.FromArgb(46, 255, 255, 255))));
        theme.Add(over);
        var focus = new Style(x => x.Nesting().Class(":focus-visible"));
        focus.Setters.Add(new Setter(BackgroundProperty, new SolidColorBrush(Color.FromArgb(60, 255, 255, 255))));
        theme.Add(focus);
        var pressed = new Style(x => x.Nesting().Class(":pressed"));
        pressed.Setters.Add(new Setter(RenderTransformProperty, TransformOperations.Parse("scale(0.9)")));
        theme.Add(pressed);
        return theme;
    }
}
