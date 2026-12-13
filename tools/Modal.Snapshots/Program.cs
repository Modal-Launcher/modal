// Renders Modal's pages and dialogs headlessly (real Skia rendering) into PNGs for visual review.
// Uses a throwaway MODAL_HOME seeded with sample instances, so it never touches real data.
//
//   dotnet run --project tools/Modal.Snapshots -- <output folder>

using Modal.UI;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Modal;
using Modal.Core;
using Modal.Core.Instances;
using Modal.Core.Loaders;
using Modal.Core.Mods;
using Modal.Core.Settings;
using Modal.Core.Skins;
using Modal.Core.Util;
using Modal.Services;
using Modal.Skins;
using Modal.ViewModels;
using Modal.ViewModels.Dialogs;
using Modal.ViewModels.Pages;
using Modal.Views;

// `--send-link <link>`: does only what a Modal.exe started by a modal:// link does first (hands the link to the open
// Modal and quits), from a separate process: `--link` starts one to check the hand-off between processes.
if (Array.IndexOf(args, "--send-link") is var sendAt and >= 0)
{
    var delivered = LinkHandoff.TrySend(args[sendAt + 1]);
    Console.WriteLine($"sender process {Environment.ProcessId}: handed over {delivered}");
    return delivered ? 0 : 1;
}

var output = Path.GetFullPath(args.Length > 0 ? args[0] : "snapshots");
Directory.CreateDirectory(output);

var sandbox = Path.Combine(Path.GetTempPath(), "modal-snapshots-" + Guid.NewGuid().ToString("N")[..8]);
Environment.SetEnvironmentVariable("MODAL_HOME", sandbox);
var siteHero = args.Contains("--site-hero");
var siteStory = args.Contains("--site-story");
// `--demo record|stills|compose --free <website>/tools/free-content.json`: the demo video (see Demo/DemoVideo.cs).
var demoVideo = args.Contains("--demo");
FakeModrinth? site = null;
if (siteHero || siteStory || demoVideo)
{
    var free = args[Array.IndexOf(args, "--free") + 1];
    SeedSiteHero(sandbox, free, story: siteStory || demoVideo);
    if (demoVideo) Modal.Snapshots.Demo.DemoVideo.Seed(sandbox, free);
    // Before anything is requested: from here on, Modrinth knows only the website's public-domain projects.
    site = FakeModrinth.Install(free, Path.Combine(Path.GetTempPath(), "modal-site-downloads"));
}
else Seed(sandbox, withInstances: args.Contains("--empty") is false);
if (args.Contains("--accounts") || args.Contains("--with-account")) SeedAccounts(sandbox);

AppBuilder.Configure<App>()
    .UseSkia()
    .UseHarfBuzz()
    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
    .WithModalFont()
    .SetupWithoutStarting();
SynchronizationContext.SetSynchronizationContext(new AvaloniaSynchronizationContext());

if (args.Contains("--offline") || args.Contains("--seasonal-offline"))
{
    FakeNetwork.Offline = true;
    if (args.Contains("--hang")) FakeNetwork.Target = new Uri("http://10.255.255.1:9");
    System.Net.Http.HttpClient.DefaultProxy = new FakeNetwork(); // before the first request: the client keeps it
}

var services = AppServices.Initialize();
Halloween.Current.Start(); // as the app does (MODAL_HALLOWEEN=1 shows it on any day)
ThemeService.Apply(services.Settings.Current.Theme);
// The welcome tour only where it's being looked at (it would cover every other picture).
services.Settings.Current.OnboardingDone = !args.Contains("--onboarding") && !args.Contains("--first-instance");
// `--first-open [scale]`: Modal opening as it does for a player: the interface size and layout already saved, the window
// sized by them (no fixed snapshot size).
var firstOpen = args.Contains("--first-open");
if (firstOpen)
{
    var at = Array.IndexOf(args, "--first-open");
    services.Settings.Current.UiScale = at + 1 < args.Length && double.TryParse(args[at + 1], System.Globalization.CultureInfo.InvariantCulture, out var s) ? s : 1.3;
    services.Settings.Current.LinesLayout = true;
    UiScale.Initialize(services.Settings, null);
}
var window = firstOpen ? new MainWindow() : new MainWindow { Width = 1200, Height = 780 };
services.MainWindow = window;
var vm = new MainWindowViewModel(services);
window.DataContext = vm;
window.Show();

void Pump(int milliseconds)
{
    // The real dispatcher loop, so timers keep firing (polling RunJobs between sleeps let them stall after a few
    // seconds), with the headless render timer ticked alongside it.
    using var stop = new CancellationTokenSource(milliseconds);
    // (Like a real window, a minimized one isn't drawn.)
    using var frames = new Timer(_ => Dispatcher.UIThread.Post(() =>
    {
        if (window.WindowState != WindowState.Minimized) AvaloniaHeadlessPlatform.ForceRenderTimerTick();
    }, DispatcherPriority.Render), null, 0, 15);
    Dispatcher.UIThread.MainLoop(stop.Token);
    Dispatcher.UIThread.RunJobs();
}

void Shot(string name, int settleMs = 1100)
{
    Pump(settleMs);
    var frame = window.CaptureRenderedFrame();
    var path = Path.Combine(output, name + ".png");
#pragma warning disable CS0618 // PNG defaults are what we want; the new options overload isn't documented yet
    frame?.Save(path);
#pragma warning restore CS0618
    Console.WriteLine("saved " + path);
}

// `--webp [quality]`: a shot also as a WebP, for the website (lossless unless a quality from 1 to 100 is given).
void WebP(string name)
{
    var at = Array.IndexOf(args, "--webp");
    if (at < 0) return;
    var png = Path.Combine(output, name + ".png");
    using var bitmap = SkiaSharp.SKBitmap.Decode(png);
    using var pixels = bitmap.PeekPixels();
    var quality = at + 1 < args.Length && int.TryParse(args[at + 1], out var q) ? q : 0;
    using var data = pixels.Encode(quality is > 0 and <= 100
        ? new SkiaSharp.SKWebpEncoderOptions(SkiaSharp.SKWebpEncoderCompression.Lossy, quality)
        : new SkiaSharp.SKWebpEncoderOptions(SkiaSharp.SKWebpEncoderCompression.Lossless, 75));
    File.WriteAllBytes(Path.ChangeExtension(png, ".webp"), data.ToArray());
    Console.WriteLine($"  webp {new FileInfo(Path.ChangeExtension(png, ".webp")).Length / 1024} KB (png {new FileInfo(png).Length / 1024} KB)");
}

Dispatcher.UIThread.UnhandledException += (_, e) => { Console.WriteLine("UNHANDLED " + e.Exception); e.Handled = true; };

if (firstOpen)
{
    Shot("first-open-early", 150);
    Shot("first-open", 2500);
    if (Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<ListBox>().FirstOrDefault(l => l.Name == "NavList") is { } nav)
    {
        var scroller = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(nav).OfType<ScrollViewer>().FirstOrDefault();
        var panel = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(nav).OfType<VirtualizingStackPanel>().FirstOrDefault();
        Console.WriteLine($"nav {nav.Bounds}; item0 {nav.ContainerFromIndex(0)?.Bounds}; panel {panel?.Bounds}");
        Console.WriteLine($"scroller offset {scroller?.Offset} extent {scroller?.Extent} viewport {scroller?.Viewport}");
    }
    return 0;
}

void Theme(ThemePreference theme)
{
    services.Settings.Current.Theme = theme;
    ThemeService.Apply(theme);
}

if (demoVideo) return Modal.Snapshots.Demo.DemoVideo.Run(args, output, window, vm, services, site!);

// `--site-hero --free <website>/tools/free-content.json`: Home for the website's hero image, in the Lines layout, with
// nothing in it that belongs to anyone else. The instances are public-domain modpacks listed in free-content.json
// (with their own icons) and two with built-in icons, "Recommended for you" can only pick projects from that list (no
// banners), and the account wears the skin editor's starter skin (see FakeModrinth for what may be fetched). 1920×1300 with
// the interface at 115% (laid out like a 1670×1130 window), tall enough to show the recommendation cards whole.
if (siteHero)
{
    window.Width = 1920;
    window.Height = 1300;
    UiScale.Initialize(services.Settings, null);
    UiScale.Set(1.15);
    services.Settings.Current.LinesLayout = true;
    vm.IsLinesLayout = true;
    vm.OpenHome();
    Pump(5000);
    Shot("site-hero", 3000);
    WebP("site-hero");
    window.Close();
    return 0;
}

// `--site-story --free <website>/tools/free-content.json`: the website's "Discover to Play" story, in the Lines layout.
// Discover's mods and modpacks (only the public-domain ones), the story pack installed from there, then Play. The
// install is the real one: the pack's real .mrpack and the mods it lists come from Modrinth's CDN, held back a file at
// a time so each frame shows a known point. The launch isn't run (it would download Minecraft and start it): the
// instance is told each stage instead, in the order and words GameSessionManager and GameLauncher use, with the file
// counts Mojang's own lists give for Minecraft 1.20.6 with Fabric on Windows (402 Java files, 78 libraries, 3,862
// assets). 1920×1200 with the interface at 150% (laid out like a 1280×800 window). Also writes story.json: each
// frame and where to look in it (small screens zoom in there).
if (siteStory)
{
    window.Width = 1920;
    window.Height = 1200;
    UiScale.Initialize(services.Settings, null);
    UiScale.Set(1.5);
    services.Settings.Current.LinesLayout = true;
    vm.IsLinesLayout = true;
    var frames = new List<object>();
    // In the frame's own pixels: both corners through the interface's scale.
    Rect Where(Control? c) => c is null ? new Rect(0, 0, window.Width, window.Height)
        : new Rect(c.TranslatePoint(default, window) ?? default, c.TranslatePoint(new Point(c.Bounds.Width, c.Bounds.Height), window) ?? default);
    void Frame(string name, Func<Control?> focus, int settle = 900)
    {
        Shot("story-" + name, settle);
        WebP("story-" + name);
        var r = Where(focus());
        frames.Add(new { name, size = new[] { window.Width, window.Height }, focus = new[] { Math.Round(r.X), Math.Round(r.Y), Math.Round(r.Width), Math.Round(r.Height) } });
        Console.WriteLine($"frame {name}: focus {r}");
    }
    T? Find<T>(Func<T, bool> which) where T : Control =>
        window.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.IsEffectivelyVisible && which(c));
    Control? Sidebar() => Find<Modal.UI.Controls.SquircleBorder>(b => b.Classes.Contains("sidebar"));
    Control? Activity() => Sidebar()?.GetVisualDescendants().OfType<Modal.UI.Controls.SquircleBorder>()
        .FirstOrDefault(b => b.Classes.Contains("card") && b.IsEffectivelyVisible);
    Control? HeroCard() => Find<Grid>(g => g.Classes.Contains("hero-body"));
    Control? Toast(string title) => Find<TextBlock>(t => t.Text == title)?.GetVisualAncestors().OfType<Modal.UI.Controls.SquircleBorder>().FirstOrDefault();

    var d = vm.Discover;
    vm.OpenDiscover();
    for (var i = 0; i < 60 && !d.Results.OfType<ModResultViewModel>().Any(); i++) Pump(100);
    Frame("1a-mods", () => Find<ListBox>(l => l.Name == "ResultsList"), 3000);

    d.SelectedCategory = d.Categories.First(c => c.Type == ContentType.Modpack);
    ModResultViewModel? card = null;
    for (var i = 0; i < 60 && card is null; i++)
    {
        Pump(100);
        card = d.Results.OfType<ModResultViewModel>().FirstOrDefault(r => r.Hit.ProjectId == site!.StoryPack);
    }
    Control? Row() => Find<ListBoxItem>(item => ReferenceEquals(item.DataContext, card));
    Frame("1b-modpacks", Row, 2500);
    var install = Row()?.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.IsEffectivelyVisible && ReferenceEquals(b.Command, card!.InstallCommand));
    if (install is not null)
    {
        window.MouseMove(install.TranslatePoint(new Point(install.Bounds.Width / 2, install.Bounds.Height / 2), window) ?? default);
        Frame("1c-install", Row, 500);
    }

    // Install: the instance appears straight away, with its progress in the sidebar.
    site!.HoldFiles = true;
    var installing = card!.InstallCommand.ExecuteAsync(null);
    InstanceViewModel? storyInstance = null;
    for (var i = 0; i < 600 && (storyInstance is null || site.FilesRequested == 0); i++)
    {
        Pump(100);
        storyInstance = services.InstanceStore.All.FirstOrDefault(x => x.Model.Config.ModpackProjectId == site.StoryPack);
    }
    Console.WriteLine($"installing {storyInstance?.Name} ({storyInstance?.Subtitle}): {storyInstance?.Stage} {storyInstance?.StageDetail}, files asked for {site.FilesRequested}");
    void ReleaseUntil(double percent)
    {
        // A chunk at a time, and only once a download is waiting for one, so the progress stops where it's wanted.
        for (var i = 0; i < 4000 && storyInstance!.Progress < percent && !installing.IsCompleted; i++)
        {
            if (site.FilesWaiting > 0 && !site.ReleasePending) site.ReleaseFiles(1);
            Pump(12);
        }
        Pump(200);
        Console.WriteLine($"  {storyInstance!.Stage} {storyInstance.Progress:F0}% ({storyInstance.StageDetail})");
    }
    ReleaseUntil(3);
    var packDetail = storyInstance!.StageDetail;
    window.MouseMove(new Point(2, 2));
    Frame("2a-started", Row, 600);
    ReleaseUntil(30);
    Frame("2b-sidebar", Activity, 600);
    vm.OpenHome();
    Pump(1500);
    ReleaseUntil(55);
    Frame("2c-home", HeroCard, 600);
    ReleaseUntil(84);
    Frame("2d-home", HeroCard, 600);
    site.HoldFiles = false;
    site.ReleaseFiles(10_000);
    for (var i = 0; i < 600 && !installing.IsCompleted; i++) Pump(100);
    var installedTitle = $"Installed {storyInstance!.Name}";
    Frame("2e-installed", () => Toast(installedTitle), 1200);
    Console.WriteLine("toasts: " + string.Join(" | ", services.Toasts.Items.Select(t => $"{t.Title}: {t.Message} [{t.ActionText}]")));

    // Play, as from the toast: it closes, and the instance gets ready.
    foreach (var toast in services.Toasts.Items.ToList()) toast.DismissCommand.Execute(null);
    storyInstance.State = InstanceState.Preparing;
    void Stage(string name, string stage, double? fraction = null, string? detail = null, int settle = 700)
    {
        storyInstance.Report(new Modal.Core.Launch.LaunchProgress(stage, fraction, detail));
        Frame(name, HeroCard, settle);
    }
    Stage("3a-signing-in", "Signing in", settle: 1000);
    Stage("3b-checking", "Checking Minecraft " + storyInstance.GameVersion);
    Stage("3c-game", "Downloading game");
    Stage("3d-loader", $"Installing {storyInstance.LoaderName} {storyInstance.LoaderVersion}");
    Stage("3e-java", "Downloading Java 21", 0.46, "186 of 402 files");
    Stage("3f-libraries", "Downloading libraries", 0.64, "51 of 78 files");
    Stage("3g-assets", "Downloading assets", 0.31, "1240 of 3862 files");
    Stage("3h-assets", "Downloading assets", 0.86, "3311 of 3862 files");
    Stage("3i-starting", "Starting Minecraft");
    storyInstance.State = InstanceState.Running;
    storyInstance.Model.Config.LastPlayed = DateTimeOffset.Now;
    storyInstance.Refresh();
    Frame("3j-running", HeroCard, 900);

    // Later: the game closed, and Instances lists everything, the new pack first.
    storyInstance.State = InstanceState.Idle;
    storyInstance.Model.Config.PlaytimeSeconds = 47 * 60;
    storyInstance.Refresh();
    // In a narrow window (1000×620), so the page reads at the size of the website's column. (At 900, the narrowest
    // Modal allows, the page title gives way to the search box and shows as "Inst…".)
    window.Width = 1500;
    window.Height = 930;
    vm.OpenLibrary();
    Frame("4-instances", () => Find<UserControl>(u => u.GetType().Name == "LibraryView"), 2000);
    // Each row, so the website can bring them in one at a time.
    double[] Box(Rect r) => new[] { Math.Round(r.X), Math.Round(r.Y), Math.Round(r.Width), Math.Round(r.Height) };
    var rowControls = window.GetVisualDescendants().OfType<Control>()
        .Where(c => c.GetType().Name == "InstanceRow" && c.IsEffectivelyVisible).ToList();
    var rows = rowControls.Select(c => Box(Where(c))).ToList();
    var rowNames = rowControls.Select(c => (c.DataContext as InstanceViewModel)?.Name).ToList();
    Console.WriteLine($"instance rows: {string.Join(" | ", rows.Select(r => string.Join(",", r)))} ({string.Join(", ", rowNames)})");

    // Home's "Recommended for you", picked on this PC after the story (OptiPack installed and played): the header
    // and each card, so the website can bring the cards in one at a time.
    window.Width = 1920;
    window.Height = 1200;
    vm.OpenHome();
    Pump(2500);
    var storyHomeScroller = window.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "HomeScroller");
    var storyRecList = window.GetVisualDescendants().OfType<ItemsControl>().First(i => i.Name == "RecommendationList");
    var recHeader = Find<TextBlock>(t => t.Text == "Recommended for you");
    var headerY = recHeader?.TranslatePoint(default, storyHomeScroller.Content as Visual ?? storyHomeScroller)?.Y ?? 1000;
    storyHomeScroller.Offset = new Vector(0, Math.Max(0, headerY - 40));
    Frame("5-recommended", () => storyRecList, 2500);
    var recCards = Enumerable.Range(0, storyRecList.ItemCount).Select(i => storyRecList.ContainerFromIndex(i)).OfType<Control>()
        .Where(c => c.IsEffectivelyVisible && c.Bounds.Width > 0).ToList();
    var cards = recCards.Select(c => Box(Where(c))).Where(b => b[1] + b[3] <= window.Height).ToList();
    var recTitle = Box(Where(recHeader));
    Console.WriteLine($"recommended: header {string.Join(",", recTitle)}; cards {string.Join(" | ", cards.Select(r => string.Join(",", r)))}; " +
                      string.Join(", ", vm.Home.Recommendations.Items.Take(cards.Count).Select(r => $"{r.Title} ({r.Reason})")));

    File.WriteAllText(Path.Combine(output, "story.json"), System.Text.Json.JsonSerializer.Serialize(new
    {
        width = (int)window.Width,
        height = (int)window.Height,
        instance = new { name = storyInstance.Name, subtitle = storyInstance.Subtitle, detail = packDetail },
        frames,
        instanceRows = rows,
        instanceNames = rowNames,
        recommended = new
        {
            header = recTitle,
            cards,
            titles = vm.Home.Recommendations.Items.Take(cards.Count).Select(r => r.Title).ToList(),
            reasons = vm.Home.Recommendations.Items.Take(cards.Count).Select(r => r.Reason).ToList(),
        },
    }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    window.Close();
    return 0;
}

if (args.Contains("--demo-probe"))
{
    Pump(1500);
    Modal.Snapshots.Demo.VideoClock.Find(window, print: true);
    window.Close();
    return 0;
}

// `--linktest`: where a wrapped paragraph's links are, versus where a click lands.
if (args.Contains("--linktest"))
{
    var opened = new List<string>();
    Modal.Controls.RichTextBlock.OpenLink = url => opened.Add(url);
    var html = new Modal.Controls.HtmlView
    {
        Markdown = "Some words here to make this paragraph wrap across several lines in a narrow window, and then " +
                   "[the first link](https://one.example) appears, followed by more words that keep going for a while so the " +
                   "text wraps again and again, until [the second link](https://two.example) shows up near the end of it.",
        Margin = new Thickness(24),
        Width = 360,
    };
    var test = new Window { Width = 420, Height = 400, Content = html };
    test.Show();
    for (var i = 0; i < 20; i++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Thread.Sleep(15); }
    var block = test.GetVisualDescendants().OfType<Modal.Controls.RichTextBlock>().First();
    Console.WriteLine($"lineHeight {block.LineHeight}, bounds {block.Bounds.Size}, lines: " +
                      string.Join(", ", block.TextLayout.TextLines.Select(l => $"{l.Height:F1}")));
    var text = block.Inlines!.Text!;
    foreach (var label in new[] { "the first link", "the second link" })
    {
        var start = text.IndexOf(label, StringComparison.Ordinal);
        var rect = block.TextLayout.HitTestTextRange(start, label.Length).First();
        var center = rect.Center;
        var inWindow = block.TranslatePoint(center, test) ?? default;
        test.MouseMove(inWindow);
        test.MouseDown(inWindow, Avalonia.Input.MouseButton.Left);
        test.MouseUp(inWindow, Avalonia.Input.MouseButton.Left);
        for (var i = 0; i < 5; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        var hit = block.TextLayout.HitTestPoint(center);
        Console.WriteLine($"{label}: rect {rect}, hit back -> {hit.TextPosition} (start {start}), inside {hit.IsInside}; opened: {string.Join(",", opened)}");
        opened.Clear();
    }
    test.CaptureRenderedFrame()?.Save(Path.Combine(output, "linktest.png"));
    window.Close();
    return 0;
}

// `--theme-fonts`: every font a theme can pick, fitted: labels level with their icons, and Discover's tabs still fit.
if (args.Contains("--theme-fonts"))
{
    vm.OpenDiscover();
    Pump(2500);
    var nav = window.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "NavList");
    var tabs = window.GetVisualDescendants().OfType<ListBox>().First(l => l.Classes.Contains("page-tabs"));
    void Measure(string label)
    {
        Pump(700);
        using var frame = window.CaptureRenderedFrame()!;
        using var copy = new Avalonia.Media.Imaging.WriteableBitmap(frame.PixelSize, frame.Dpi, Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul);
        using (var fb = copy.Lock()) frame.CopyPixels(new PixelRect(frame.PixelSize), fb.Address, fb.RowBytes * frame.PixelSize.Height, fb.RowBytes);
        using var l = copy.Lock();
        var offsets = new List<double>();
        unsafe
        {
            var px = (byte*)l.Address;
            bool Ink(int x, int y) => x >= 0 && y >= 0 && x < frame.PixelSize.Width && y < frame.PixelSize.Height && px[y * l.RowBytes + x * 4 + 1] > 120;
            double Mid(Rect r)
            {
                int top = -1, bottom = -1;
                for (var y = (int)r.Top; y <= (int)r.Bottom; y++) for (var x = (int)r.Left; x <= (int)r.Right; x++) if (Ink(x, y)) { if (top < 0) top = y; bottom = y; break; }
                return (top + bottom) / 2.0;
            }
            foreach (var row in nav.GetVisualDescendants().OfType<StackPanel>().Where(s => s.Classes.Contains("navitem")))
            {
                var icon = row.Children.OfType<Modal.UI.Controls.LucideIcon>().First();
                var text = row.Children.OfType<TextBlock>().First();
                var rowBox = row.TranslatePoint(default, window) is { } p ? new Rect(p, row.Bounds.Size) : default;
                var iconBox = icon.TranslatePoint(default, window) is { } ip ? new Rect(ip.X, rowBox.Top - 4, icon.Bounds.Width, rowBox.Height + 8) : default;
                // The first letter only (a capital), so descenders don't count.
                var textBox = text.TranslatePoint(default, window) is { } tp ? new Rect(tp.X, rowBox.Top - 4, 7, rowBox.Height + 8) : default;
                offsets.Add(Mid(textBox) - Mid(iconBox));
            }
        }
        var available = tabs.Parent is Control parent ? parent.Bounds.Width : 0;
        Console.WriteLine($"{label,-28} labels vs icons: {string.Join(" ", offsets.Select(o => o.ToString("+0.0;-0.0;0.0")))}  (avg {offsets.Average():+0.00;-0.00;0.00})  tabs {tabs.DesiredSize.Width:0}/{available:0} {(tabs.DesiredSize.Width <= available ? "fit" : "OVERFLOW")}");
    }
    Measure("Onest (Modal's own)");
    foreach (var choice in FontService.Choices.Where(c => c.Key is not null))
    {
        ThemeService.ApplyCustom(new CustomTheme { Name = "Font test", Font = choice.Key });
        Measure(choice.Name);
        if (choice.Key == "rubik") Shot("theme-font-rubik", 200);
    }
    // A font file from this PC, fitted the same way, then moved by the offset.
    var segoe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "segoeui.ttf");
    if (File.Exists(segoe) && FontService.Import(segoe) is { } stored)
    {
        foreach (var offset in new[] { 0, 3 })
        {
            ThemeService.ApplyCustom(new CustomTheme { Name = "Font test", Font = FontService.FileKey, FontFile = stored, FontOffset = offset });
            Measure($"Segoe UI file, offset {offset}");
        }
    }
    ThemeService.Apply(ThemePreference.Dark);
    Pump(300);

    // Settings: the bar glides between sections over its own canvas.
    vm.OpenSettings();
    Pump(600);
    var settings = (SettingsViewModel)services.Dialogs.Current!;
    var sectionGlide = window.GetVisualDescendants().OfType<Canvas>().First(c => c.Name == "SectionGlide");
    var sectionList = window.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "SectionList");
    sectionList.SelectionChanged += (_, e) => Console.WriteLine(
        $"  selection changed: removed {e.RemovedItems.Count}, added {e.AddedItems.Count}, motion {Modal.UI.Controls.Motion.IsEnabled}, " +
        $"from container {(e.RemovedItems.Count > 0 && sectionList.ContainerFromItem(e.RemovedItems[0]!) is not null)}, to container {(sectionList.SelectedItem is { } s && sectionList.ContainerFromItem(s) is not null)}, " +
        $"layer {Modal.UI.Controls.NavIndicator.GetLayer(sectionList)?.Name ?? "none"}");
    // The theme editor's font: the list opened (each name in its own font), with Rubik picked.
    settings.SelectedSection = settings.Sections.First(s => s.Title == "Themes");
    Pump(400);
    settings.ThemesPage.CreateCommand.Execute(null);
    Pump(800);
    if (settings.ThemesPage.Editor is { } fontEditor)
    {
        fontEditor.SelectedFont = fontEditor.FontOptions.First(o => o.Key == "rubik");
        Pump(400);
        var fontBox = window.GetVisualDescendants().OfType<ComboBox>().First(c => c.ItemsSource == fontEditor.FontOptions);
        fontBox.BringIntoView();
        Shot("theme-editor-font", 500);
        fontBox.IsDropDownOpen = true;
        Shot("theme-editor-font-list", 700);
        foreach (var item in fontBox.GetRealizedContainers().Take(13))
            foreach (var tb in item.GetVisualDescendants().OfType<TextBlock>())
            { var own = new TextBlock { Text = tb.Text, FontSize = tb.FontSize, FontFamily = tb.FontFamily }; own.Measure(Size.Infinity); var plain = new TextBlock { Text = tb.Text, FontSize = tb.FontSize, FontFamily = Avalonia.Media.FontFamily.Default }; plain.Measure(Size.Infinity); Console.WriteLine($"  list: {tb.Text,-28} {own.DesiredSize.Width,6:F1} px in its own font, {plain.DesiredSize.Width,6:F1} px in Onest"); }
        fontBox.IsDropDownOpen = false;
        fontEditor.CancelCommand.Execute(null);
        Pump(400);
    }
    settings.SelectedSection = settings.Sections.First();
    Pump(400);
    Modal.UI.Controls.Motion.IsEnabled = true; // the tool turns motion off for steady shots; this checks the motion itself
    settings.SelectedSection = settings.Sections.Last();
    Pump(80);
    Console.WriteLine($"settings glide: {sectionGlide.Children.Count} bar(s) moving on the canvas mid-switch");
    Shot("settings-glide-mid", 0);
    Pump(500);
    Console.WriteLine($"settings glide: {sectionGlide.Children.Count} after it lands");
    window.Close();
    return 0;
}

// `--settings-game`: Settings › Game, scrolled to "Sandbox the game" (shown when modal-sandbox is next to this tool).
if (args.Contains("--settings-game"))
{
    vm.OpenSettings();
    Pump(600);
    var gameSettings = (SettingsViewModel)services.Dialogs.Current!;
    gameSettings.SelectedSection = gameSettings.Sections.First(s => s.Title == "Game");
    Pump(600);
    var sandboxRow = window.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Text == "Sandbox the game");
    Console.WriteLine($"sandbox toggle: {(sandboxRow is { IsEffectivelyVisible: true } ? "shown" : "not shown")}, on: {gameSettings.SandboxGames}");
    sandboxRow?.BringIntoView();
    Shot("settings-game-sandbox", 600);
    gameSettings.SandboxGames = true;
    Pump(600);
    // Turning it on asks first (it's experimental): nothing changes until the player agrees.
    var warning = services.Dialogs.Current as Modal.ViewModels.Dialogs.SandboxIntroViewModel;
    Console.WriteLine($"asked first: {warning is not null}, switch while asking: {gameSettings.SandboxGames}, saved: {services.Settings.Current.SandboxGames}");
    Shot("settings-game-sandbox-warning", 300);
    warning?.TurnOnCommand.Execute(null);
    Pump(600);
    Console.WriteLine($"after agreeing: switch {gameSettings.SandboxGames}, saved {services.Settings.Current.SandboxGames}, launches through {services.LaunchDefaults.SandboxHelper ?? "Java directly"}");
    Shot("settings-game-sandbox-on", 600);
    services.Dialogs.Current?.Dismiss();
    Pump(600);

    // An instance's own choice, in its Settings tab.
    var own = services.InstanceStore.All.First();
    vm.OpenInstance(own, InstanceTab.Settings);
    Pump(1500);
    var ownRow = window.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Text == "Sandbox this instance");
    Console.WriteLine($"instance sandbox row: {(ownRow is { IsEffectivelyVisible: true } ? "shown" : "not shown")}");
    ownRow?.BringIntoView();
    Shot("instance-sandbox", 600);
    if (window.GetVisualDescendants().OfType<Control>().Select(c => c.DataContext).OfType<InstanceDetailViewModel>().FirstOrDefault() is { } detail)
    {
        detail.SandboxInstance = false;
        Pump(1200);
        Console.WriteLine($"instance's own choice saved: {own.Model.Config.Sandbox?.ToString() ?? "none"}; launches sandboxed: {services.LaunchDefaultsFor(own.Model).Sandbox}");
        if (ownRow?.GetVisualAncestors().OfType<ScrollViewer>().FirstOrDefault() is { } scroller)
            scroller.Offset = new Vector(0, scroller.Extent.Height);
        Shot("instance-sandbox-own", 600);
    }
    window.Close();
    return 0;
}

// `--skeletons`: Home's "loading more" row at several widths: as many placeholders as cards fit across.
if (args.Contains("--skeletons"))
{
    vm.OpenHome();
    Pump(9000);
    foreach (var width in new[] { 1200, 1500, 1900 })
    {
        window.Width = width;
        Pump(800);
        vm.Home.Recommendations.IsLoadingMore = true;
        Pump(600);
        var cards = window.GetVisualDescendants().OfType<Modal.UI.Controls.AdaptiveGrid>()
            .FirstOrDefault(g => g.Children.Count > 0 && g.Children[0].DataContext is RecommendationCardViewModel);
        int Across(Modal.UI.Controls.AdaptiveGrid g) => g.Children.Where(c => c.IsVisible && c.Bounds.Width > 0).Select(c => c.Bounds.Y).DefaultIfEmpty().Count(y => y == g.Children.First(c => c.IsVisible && c.Bounds.Width > 0).Bounds.Y);
        var skeleton = window.GetVisualDescendants().OfType<Modal.UI.Controls.AdaptiveGrid>().First(g => g.Rows == 1 && g.IsEffectivelyVisible);
        var shown = skeleton.Children.Count(c => c.Bounds.Width > 0 && c.Bounds.Height > 0);
        Console.WriteLine($"width {width}: cards {(cards is null ? "?" : Across(cards).ToString())} across, loading row shows {shown} placeholders (of {skeleton.Children.Count})");
        if (width == 1500) Shot("skeletons-1500", 200);
        vm.Home.Recommendations.IsLoadingMore = false;
    }
    window.Close();
    return 0;
}

// `--lightbox-close`: closing the screenshot viewer fades it out as it was: nothing in it moves while it goes.
if (args.Contains("--lightbox-close"))
{
    var shots = Path.Combine(services.InstanceStore.All.First().Model.GameDirectory, "screenshots");
    Directory.CreateDirectory(shots);
    File.Copy(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "modal-logo.png"), Path.Combine(shots, "2026-11-28_12.00.00.png"), overwrite: true);
    vm.OpenPage(vm.Screenshots);
    Pump(3000);
    var shot = vm.Screenshots.Groups.First().Items.First();
    shot.OpenCommand.Execute(null);
    Pump(1500);
    var layer = window.GetVisualDescendants().OfType<Panel>().First(p => p.Name == "LightboxLayer");
    List<(string Name, Rect Where)> Controls() => layer.GetVisualDescendants().OfType<Control>()
        .Where(c => c is Button or TextBlock && c.IsEffectivelyVisible)
        .Select(c => (c.GetType().Name + ":" + (c as TextBlock)?.Text, c.TranslatePoint(default, window) is { } p ? new Rect(p, c.Bounds.Size) : default))
        .ToList();
    var before = Controls();
    Shot("lightbox-open", 100);
    services.Lightbox.CloseCommand.Execute(null);
    Pump(100); // halfway through the 0.2 s fade
    var during = Controls();
    Shot("lightbox-closing", 0);
    var moved = before.Zip(during).Count(p => p.First.Where != p.Second.Where);
    Console.WriteLine($"lightbox: {before.Count} controls before, {during.Count} during the fade, {moved} moved; open {services.Lightbox.IsOpen}, opacity {layer.Opacity:F2}");
    Pump(500);
    Console.WriteLine($"after the fade: picture let go {services.Lightbox.Current is null}");
    window.Close();
    return 0;
}

// `--html <file> [width]`: a saved project description (e.g. CurseForge's HTML) in a column as wide as the side panel,
// top and further down, to check how its pictures are laid out.
if (Array.IndexOf(args, "--html") is var htmlAt and >= 0)
{
    var columnWidth = htmlAt + 2 < args.Length && double.TryParse(args[htmlAt + 2], out var cw) ? cw : 420;
    var view = new Modal.Controls.HtmlView { Html = File.ReadAllText(args[htmlAt + 1]) };
    var scroller = new ScrollViewer
    {
        Content = new Border { Width = columnWidth, Padding = new Thickness(20), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, Child = view },
    };
    window.Content = scroller;
    Shot("html-top", 4000);
    scroller.Offset = new Vector(0, 900);
    Shot("html-further", 600);
    Console.WriteLine($"html: extent {scroller.Extent.Height:0}, column {columnWidth}");
    window.Close();
    return 0;
}

// `--panel`: a project in Discover's side panel, through its tabs, a version, sizes, and the full-page setting.
// `--library-hover`: an instance row hovered on the Instances page and on Home (Lines), with what draws it.
if (args.Contains("--library-hover"))
{
    foreach (var (open, name) in new (Action, string)[] { (vm.OpenLibrary, "library"), (vm.OpenHome, "home") })
    {
        open();
        Pump(2500);
        var row = window.GetVisualDescendants().OfType<Modal.Views.Components.InstanceRow>().First(r => r.IsEffectivelyVisible);
        var host = row.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("row-host"));
        window.MouseMove(host.TranslatePoint(new Point(host.Bounds.Width / 3, host.Bounds.Height / 2), window) ?? default);
        Shot(name + "-row-hover", 700);
        var at = host.TranslatePoint(default, window) ?? default;
        var item = row.FindAncestorOfType<ListBoxItem>();
        Console.WriteLine($"  {name}: host at {at.X:0},{at.Y:0} {host.Bounds.Width:0}x{host.Bounds.Height:0} margin {host.Margin} padding {host.Padding} radius {host.CornerRadius} bg {host.Background} hover {host.IsPointerOver}; item padding {item?.Padding}; list classes {string.Join(".", row.FindAncestorOfType<ListBox>()?.Classes ?? new Classes())}");
        window.MouseMove(new Point(2, 2));
        Pump(300);
    }
    window.Close();
    return 0;
}

// `--result-hover`: a Discover result hovered (no project open), in Lines and in Cards, to see the hover's one shape.
if (args.Contains("--result-hover"))
{
    var d = vm.Discover;
    vm.OpenDiscover();
    Pump(3000);
    d.Query = "entity culling";
    Pump(3500);
    foreach (var lines in new[] { true, false })
    {
        vm.IsLinesLayout = lines;
        Pump(600);
        var host = window.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "ResultsList")
            .GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("row-host") && b.IsEffectivelyVisible);
        window.MouseMove(new Point(2, 2));
        Shot(lines ? "result-rest-lines" : "result-rest-cards", 500);
        window.MouseMove(host.TranslatePoint(new Point(host.Bounds.Width / 2, host.Bounds.Height / 2), window) ?? default);
        var at = host.TranslatePoint(default, window) ?? default;
        Shot(lines ? "result-hover-lines" : "result-hover-cards", 700);
        var pressAt = host.TranslatePoint(new Point(host.Bounds.Width / 2, host.Bounds.Height / 2), window) ?? default;
        window.MouseDown(pressAt, Avalonia.Input.MouseButton.Left);
        Shot(lines ? "result-pressed-lines" : "result-pressed-cards", 300);
        foreach (var b in host.GetVisualDescendants().OfType<Modal.UI.Controls.SquircleBorder>().Where(b => b.IsEffectivelyVisible).Take(1))
        {
            var p = b.TranslatePoint(default, window) ?? default;
            Console.WriteLine($"  pressed: card at {p.X:0},{p.Y:0} {b.Bounds.Width:0}x{b.Bounds.Height:0} bg {b.Background} border {b.BorderBrush}/{b.BorderThickness} ring {b.RingBrush} radius {b.CornerRadius} transform {b.RenderTransform}; host transform {host.RenderTransform}");
        }
        // Let go away from it (no click: nothing opens)
        window.MouseMove(new Point(2, 2));
        window.MouseUp(new Point(2, 2), Avalonia.Input.MouseButton.Left);
        Pump(300);
        Console.WriteLine($"  row host at {at.X:0},{at.Y:0} {host.Bounds.Width:0}x{host.Bounds.Height:0}, margin {host.Margin}, padding {host.Padding}, bg {host.Background}");
        foreach (var b in host.GetVisualDescendants().OfType<Modal.UI.Controls.SquircleBorder>().Where(b => b.IsEffectivelyVisible).Take(4))
        {
            var p = b.TranslatePoint(default, window) ?? default;
            Console.WriteLine($"    border {string.Join(".", b.Classes)} at {p.X:0},{p.Y:0} {b.Bounds.Width:0}x{b.Bounds.Height:0} bg {b.Background} border {b.BorderBrush}/{b.BorderThickness} ring {b.RingBrush} radius {b.CornerRadius}");
        }
    }
    window.Close();
    return 0;
}

if (args.Contains("--panel"))
{
    services.Settings.Current.ReduceMotion = false;
    Modal.Controls.Collapsible.Animate = true;
    var d = vm.Discover;
    vm.OpenDiscover();
    Pump(3000);
    // `--panel-query <text>` opens another project than Sodium (e.g. one whose description is mostly pictures).
    var queryAt = Array.IndexOf(args, "--panel-query");
    d.Query = queryAt >= 0 && queryAt + 1 < args.Length ? args[queryAt + 1] : "sodium";
    Pump(3500);
    var firstCard = d.Results.OfType<ModResultViewModel>().First();
    firstCard.OpenCommand.Execute(null);
    Shot("panel-0-sliding", 120);
    Pump(400);
    Console.WriteLine($"opened: panel {d.IsPanelOpen} ({d.PanelProject?.Title}), page {vm.CurrentPage.GetType().Name}, floating {d.IsPanelFloating}, card marked {firstCard.IsOpenInPanel}");
    Shot("panel-1-skeleton", 50);
    Pump(3500);
    Shot("panel-2-description", 300);
    // A result hovered and the one open: the same shape (in Lines, one pill), only the fill differs.
    {
        var hosts = window.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "ResultsList")
            .GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("row-host") && b.IsEffectivelyVisible).ToList();
        foreach (var (host, name) in new[] { (hosts[1], "panel-2b-result-hover"), (hosts[0], "panel-2c-open-hover") })
        {
            window.MouseMove(host.TranslatePoint(new Point(host.Bounds.Width / 3, host.Bounds.Height / 2), window) ?? default);
            Shot(name, 500);
        }
        window.MouseMove(new Point(2, 2));
        Pump(300);
    }
    var scroller = window.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "PanelScroller");
    scroller.Offset = new Vector(0, Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height));
    Shot("panel-3-about", 400);

    // Hover a link row and a creator row.
    var row = window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Classes.Contains("row") && b.IsEffectivelyVisible
        && b.TranslatePoint(default, window)?.Y is > 300 and < 700);
    if (row is not null)
    {
        window.MouseMove(row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), window) ?? default);
        Shot("panel-4-row-hover", 400);
        window.MouseMove(new Point(2, 2));
    }

    // Selecting description text keeps the text cursor while dragging.
    scroller.Offset = default;
    Pump(300);
    var html = window.GetVisualDescendants().OfType<Modal.Controls.HtmlView>().First(h => h.IsEffectivelyVisible);
    var text = html.GetVisualDescendants().OfType<Modal.Controls.RichTextBlock>().First(b => b.IsEffectivelyVisible && b.Bounds.Width > 100);
    var a = text.TranslatePoint(new Point(4, 6), window) ?? default;
    window.MouseMove(a);
    window.MouseDown(a, Avalonia.Input.MouseButton.Left);
    window.MouseMove(a + new Vector(80, 0));
    window.MouseMove(a + new Vector(160, 24));
    Pump(100);
    var captured = window.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.IsPointerOver && c.Cursor is not null);
    var scopeRoot = html.GetVisualDescendants().OfType<Control>().Prepend(html).FirstOrDefault(c => c.Focusable && c.Cursor is not null);
    Console.WriteLine($"while dragging, the description's cursor: {scopeRoot?.Cursor?.ToString() ?? "none"}");
    window.MouseUp(a + new Vector(160, 24), Avalonia.Input.MouseButton.Left);
    Pump(100);
    Console.WriteLine($"after the drag: {scopeRoot?.Cursor?.ToString() ?? "none (back to normal)"}");

    var project = d.PanelProject!;
    if (project.Tabs.Contains("Gallery"))
    {
        project.SelectedTab = "Gallery";
        Shot("panel-5-gallery", 2500);
    }
    project.SelectedTab = "Versions";
    Shot("panel-6-versions", 3500);
    if (project.Versions.FirstOrDefault() is { } version)
    {
        version.OpenCommand.Execute(null);
        Shot("panel-7-version", 3500);
        scroller.Offset = new Vector(0, 9999);
        Shot("panel-8-version-end", 400);
    }

    // Another result replaces it; a narrow window floats it; Escape closes it.
    var second = d.Results.OfType<ModResultViewModel>().Skip(1).First();
    second.OpenCommand.Execute(null);
    Pump(3500);
    Console.WriteLine($"second: {d.PanelProject?.Title}, firstCard still marked {firstCard.IsOpenInPanel}, second marked {second.IsOpenInPanel}");
    Shot("panel-9-second", 200);
    d.FilterPaneWidth = 272;
    window.Width = 1000;
    Pump(800);
    Console.WriteLine($"1000 wide: floating {d.IsPanelFloating}");
    Shot("panel-10-floating", 300);
    window.Width = 1500; window.Height = 900;
    Pump(800);
    Console.WriteLine($"1500 wide with filters: floating {d.IsPanelFloating}");
    Shot("panel-11-wide", 300);
    d.ToggleFiltersCommand.Execute(null);
    Pump(800);
    Console.WriteLine($"1500 wide, filters closed: floating {d.IsPanelFloating}");
    Shot("panel-11b-docked", 300);
    d.ToggleFiltersCommand.Execute(null);
    Pump(600);
    var panelCard = window.GetVisualDescendants().OfType<Modal.UI.Controls.SquircleBorder>().First(b => b.Name == "ProjectPanel");
    window.Focus();
    var key = new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Escape, Source = panelCard };
    panelCard.RaiseEvent(key);
    Shot("panel-12-closing", 100);
    Pump(500);
    Console.WriteLine($"after Escape: panel {d.IsPanelOpen}, second marked {second.IsOpenInPanel}");

    // Turned off in Settings: a full page, as before.
    services.Settings.Current.DiscoverProjectPanel = false;
    services.Settings.Save();
    firstCard.OpenCommand.Execute(null);
    Pump(2500);
    Console.WriteLine($"setting off: page {vm.CurrentPage.GetType().Name}, panel {d.IsPanelOpen}");
    services.Settings.Current.DiscoverProjectPanel = true;
    services.Settings.Save();
    vm.OpenDiscover();
    Pump(1500);
    Theme(ThemePreference.Light);
    firstCard.OpenCommand.Execute(null);
    Shot("panel-13-light", 3500);
    window.Close();
    return 0;
}

// `--d3`: Modpacks' header and platform switch, the Servers tab in the results box, the skin editor's view pad.
if (args.Contains("--d3"))
{
    var d = vm.Discover;
    vm.OpenDiscover();
    Pump(2500);
    double ToolbarY() => window.GetVisualDescendants().OfType<TextBox>().First(t => t.IsEffectivelyVisible && t.PlaceholderText?.StartsWith("Search") == true)
        .TranslatePoint(default, window)?.Y ?? -1;
    Console.WriteLine($"mods: search at y={ToolbarY():F0}, platform switch {d.ShowPlatformSwitch}");
    d.SelectedCategory = d.Categories.First(c => c.Type == ContentType.Modpack);
    Pump(2500);
    Console.WriteLine($"modpacks: search at y={ToolbarY():F0}, platform switch {d.ShowPlatformSwitch}, sources {string.Join("/", d.Sources)}");
    Shot("d3-modpacks", 200);
    d.SelectedSource = "CurseForge";
    Pump(1500);
    Shot("d3-modpacks-curseforge", 200);
    d.SelectedSource = "Modrinth";
    d.SelectedCategory = d.Categories.First(c => c.IsServers);
    Pump(6000);
    Console.WriteLine($"servers: search at y={ToolbarY():F0}, list {d.ShowServerList}, shown {d.VisibleServers.Count}, summary '{d.ResultSummary}'");
    Shot("d3-servers", 300);
    d.Query = "sky";
    Pump(400);
    Console.WriteLine($"servers 'sky': {string.Join(", ", d.VisibleServers.Select(s => s.Name))}");
    Shot("d3-servers-search", 300);
    d.Query = "zzzz";
    Pump(400);
    Console.WriteLine($"servers 'zzzz': none match {d.NoServersMatch}");
    Shot("d3-servers-none", 300);
    d.Query = "";
    d.SelectedCategory = d.Categories[0];
    Pump(2500);
    Console.WriteLine($"back to mods: list {d.ShowList}, servers {d.ShowServerList}, results {d.Results.Count}");

    // The skin editor: the view pad, then the back and a side.
    vm.OpenPage(SkinEditorViewModel.ForNew(services, SkinModel.Classic));
    Pump(1500);
    Shot("d3-skin-front", 200);
    var skinView = window.GetVisualDescendants().OfType<Modal.Controls.SkinPainter3D>().First();
    skinView.FaceSide(180);
    Shot("d3-skin-back", 900);
    skinView.FaceSide(90);
    Shot("d3-skin-right", 900);
    var skinVm = (SkinEditorViewModel)vm.CurrentPage;
    skinVm.Tool = Modal.Controls.SkinTool.Turn;
    var c = skinView.TranslatePoint(new Point(skinView.Bounds.Width / 2, skinView.Bounds.Height / 2), window) ?? default;
    window.MouseMove(c);
    window.MouseDown(c, Avalonia.Input.MouseButton.Left);
    window.MouseMove(c + new Vector(60, 0));
    window.MouseMove(c + new Vector(120, 0));
    window.MouseUp(c + new Vector(120, 0), Avalonia.Input.MouseButton.Left);
    Console.WriteLine($"turn tool drag on the figure: dirty {skinVm.IsDirty} (should stay false)");
    Shot("d3-skin-turned", 300);
    window.Close();
    return 0;
}

// `--motion`: turning Reduce motion on and off in Settings, then using Instances.
if (args.Contains("--motion"))
{
    services.Settings.Current.ReduceMotion = false;
    services.Settings.Save();
    Pump(300);

    // Which page is on screen, and is it really visible? Every presenter of the page host, with its state.
    string Presenters() => string.Join(" | ", window.GetVisualDescendants().OfType<TransitioningContentControl>().First()
        .GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>()
        .Where(p => p.Name?.StartsWith("PART_ContentPresenter") == true)
        .Select(p => $"{p.Name}: {(p.Content as object)?.GetType().Name ?? "-"} vis={p.IsVisible} op={p.Opacity:F2} y={(p.RenderTransform?.Value.M32 ?? 0):F1}"));
    var tour = new Action[] { vm.OpenLibrary, vm.OpenHome, () => vm.OpenPage(vm.Skins), vm.OpenLibrary, () => vm.OpenPage(vm.Screenshots), vm.OpenServers, vm.OpenLibrary };
    foreach (var go in tour) { go(); Pump(700); }
    Console.WriteLine("motion on:  " + Presenters());
    services.Settings.Current.ReduceMotion = true;
    services.Settings.Save();
    Pump(300);
    var step = 0;
    foreach (var go in tour.Concat(tour))
    {
        go();
        Pump(500);
        var shown = window.GetVisualDescendants().OfType<TransitioningContentControl>().First()
            .GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>()
            .Where(p => p.Name?.StartsWith("PART_ContentPresenter") == true && ReferenceEquals(p.Content, vm.CurrentPage)).ToList();
        var ok = shown.Count == 1 && shown[0].IsEffectivelyVisible && shown[0].Opacity > 0.99;
        Console.WriteLine($"reduced #{step++} {vm.CurrentPage.GetType().Name}: {(ok ? "ok" : "BROKEN")}  {Presenters()}");
        if (!ok) Shot($"motion-broken-{step}", 100);
    }
    services.Settings.Current.ReduceMotion = false;
    services.Settings.Save();
    Pump(300);
    vm.OpenLibrary();
    Shot("motion-1-instances", 1500);
    foreach (var on in new[] { true, false, true })
    {
        vm.OpenSettings();
        Pump(500);
        var s = (SettingsViewModel)services.Dialogs.Current!;
        s.ReduceMotion = on;
        Pump(400);
        Shot($"motion-2-settings-{on}", 200);
        s.DismissCommand.Execute(null);
        Pump(600);
        Shot($"motion-3-instances-after-{on}", 600);
        vm.OpenHome();
        Pump(800);
        vm.OpenLibrary();
        Shot($"motion-4-instances-again-{on}", 1500);
        var card = window.GetVisualDescendants().OfType<Modal.UI.Controls.SquircleBorder>().FirstOrDefault(b => b.Classes.Contains("lift") && b.IsEffectivelyVisible);
        Console.WriteLine($"reduce {on}: page {vm.CurrentPage.GetType().Name}, warming {vm.Library.IsWarmingUp}, items {vm.Library.Items.Count}, cards {window.GetVisualDescendants().OfType<Modal.UI.Controls.SquircleBorder>().Count(b => b.Classes.Contains("lift") && b.IsEffectivelyVisible)}, " +
                          $"presenter opacity {window.GetVisualDescendants().OfType<TransitioningContentControl>().First().GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>().Select(p => p.Opacity.ToString("F2")).FirstOrDefault()}");
        if (card is not null)
        {
            window.MouseMove(card.TranslatePoint(new Point(40, 40), window) ?? default);
            Shot($"motion-5-hover-{on}", 500);
            window.MouseMove(new Point(2, 2));
        }
    }
    window.Close();
    return 0;
}

// `--lifts`: hovering the first card of each list; its lifted top edge must stay inside whatever clips it.
if (args.Contains("--lifts"))
{
    services.Settings.Current.ReduceMotion = false;
    Modal.Controls.Collapsible.Animate = true;
    void Check(string name, Func<Modal.UI.Controls.SquircleBorder, bool>? which = null)
    {
        Pump(2500);
        var cards = window.GetVisualDescendants().OfType<Modal.UI.Controls.SquircleBorder>()
            .Where(b => b.Classes.Contains("lift") && b.IsEffectivelyVisible && (which?.Invoke(b) ?? true)).ToList();
        if (cards.Count == 0) { Console.WriteLine($"{name}: no cards"); return; }
        // Every card: would its lifted top (3 px up) be cut by anything that clips it?
        foreach (var c in cards)
        {
            var cTop = c.TranslatePoint(default, window)!.Value.Y - 3;
            var cut = c.GetVisualAncestors().OfType<Visual>().Where(v => v.ClipToBounds)
                .Select(v => (v, y: v.TranslatePoint(default, window)?.Y ?? 0)).Where(x => x.y > cTop + 0.01).ToList();
            if (cut.Count > 0)
                Console.WriteLine($"  {name}: card at {cTop + 3:F0} ({c.FindAncestorOfType<ItemsControl>()?.Name ?? c.FindAncestorOfType<UserControl>()?.GetType().Name}) cut by " +
                                  string.Join(", ", cut.Select(x => $"{x.v.GetType().Name}{(x.v is Control { Name: { } n } ? "#" + n : "")}@{x.y:F0}")));
        }
        var card = cards.OrderBy(c => c.TranslatePoint(default, window)?.Y ?? 0).First();
        window.MouseMove(card.TranslatePoint(new Point(card.Bounds.Width / 2, card.Bounds.Height / 2), window) ?? default);
        Pump(500);
        var top = card.TranslatePoint(default, window)!.Value.Y + (card.RenderTransform?.Value.M32 ?? 0);
        var clips = card.GetVisualAncestors().OfType<Visual>().Where(v => v.ClipToBounds)
            .Select(v => (v, y: v.TranslatePoint(default, window)?.Y ?? 0)).ToList();
        var worst = clips.OrderByDescending(c => c.y).FirstOrDefault();
        Console.WriteLine($"{name}: lifted top {top:F1}, tightest clip {worst.v?.GetType().Name}{(worst.v is Control { Name: { } n } ? "#" + n : "")} at {worst.y:F1} -> {(top >= worst.y ? "ok" : "CLIPPED")}");
        Shot("lift-" + name, 200);
        window.MouseMove(new Point(2, 2));
        Pump(300);
    }
    // A few worlds, so Home shows its Worlds section.
    var seeded = services.InstanceStore.All.ToList();
    for (var i = 0; i < 3; i++)
    {
        var dir = Path.Combine(seeded[i % seeded.Count].Model.SavesDirectory, "World " + i);
        Directory.CreateDirectory(dir);
        var data = new NbtCompound { new("LevelName", "World " + i), new("LastPlayed", DateTimeOffset.Now.AddDays(-i).ToUnixTimeMilliseconds()), new("GameType", 0) };
        using var file = File.Create(Path.Combine(dir, "level.dat"));
        using var gzip = new System.IO.Compression.GZipStream(file, System.IO.Compression.CompressionLevel.Fastest);
        Nbt.Write(gzip, new NbtCompound { new("Data", data) });
    }
    vm.OpenLibrary();
    Pump(300);
    vm.OpenHome();
    Pump(6000); // recommendations come from the internet
    Check("home");
    vm.OpenLibrary();
    Check("instances");
    vm.OpenServers();
    Check("servers");
    vm.OpenPage(vm.Skins);
    Check("skins");
    vm.OpenPage(vm.Screenshots);
    Check("screenshots");

    // Typing a search in Discover: skeletons while it runs.
    vm.OpenDiscover();
    Pump(3000);
    vm.Discover.Query = "sodium";
    Pump(450);
    Console.WriteLine($"searching: skeleton {vm.Discover.ShowSkeleton}, results {vm.Discover.Results.Count}");
    Shot("lift-discover-searching", 50);
    Pump(3000);
    Console.WriteLine($"searched: skeleton {vm.Discover.ShowSkeleton}, first {vm.Discover.Results.OfType<ModResultViewModel>().FirstOrDefault()?.Title}");
    vm.Discover.Query = "";

    // Settings opens as a pop-up with its sections on the left.
    vm.OpenSettings();
    Pump(600);
    var settings = (SettingsViewModel)services.Dialogs.Current!;
    Console.WriteLine($"settings open: active {vm.IsSettingsActive}, sections {string.Join(", ", settings.Sections.Select(s => s.Title))}");
    foreach (var part in settings.Sections)
    {
        settings.SelectedSection = part;
        Shot("settings-" + part.Title.Replace(' ', '-').ToLowerInvariant(), 300);
    }
    var row = window.GetVisualDescendants().OfType<ListBoxItem>().First(i => i.FindAncestorOfType<ListBox>()?.Name == "SectionList" && i.DataContext == settings.Sections[3]);
    window.MouseMove(row.TranslatePoint(new Point(20, row.Bounds.Height / 2), window) ?? default);
    window.MouseDown(row.TranslatePoint(new Point(20, row.Bounds.Height / 2), window) ?? default, Avalonia.Input.MouseButton.Left);
    window.MouseUp(row.TranslatePoint(new Point(20, row.Bounds.Height / 2), window) ?? default, Avalonia.Input.MouseButton.Left);
    Pump(300);
    Console.WriteLine($"clicked Game: {settings.SelectedSection.Title}");
    window.Width = 940; window.Height = 600;
    Shot("settings-small-window", 600);
    settings.DismissCommand.Execute(null);
    Pump(600);
    Console.WriteLine($"settings closed: dialog {services.Dialogs.Current?.GetType().Name ?? "none"}, active {vm.IsSettingsActive}");
    Theme(ThemePreference.Light);
    window.Width = 1200; window.Height = 780;
    vm.OpenSettings();
    Shot("settings-light", 700);
    window.Close();
    return 0;
}

// `--packicons`: packs and shaders added by hand get their own picture, or the project's icon from Modrinth.
if (args.Contains("--packicons"))
{
    var inst = services.InstanceStore.All.First(i => i.SupportsMods);
    var game = inst.Model.GameDirectory;
    async Task<string?> Real(string project, string folder)
    {
        // A real file from Modrinth, copied in as if by hand (no record).
        var versions = System.Text.Json.Nodes.JsonNode.Parse(await Modal.Core.Net.ModalHttp.GetStringAsync($"https://api.modrinth.com/v2/project/{project}/version"));
        var file = versions?[0]?["files"]?[0];
        var url = file?["url"]?.GetValue<string>();
        var name = file?["filename"]?.GetValue<string>();
        if (url is null || name is null) return null;
        var target = Path.Combine(game, folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        await File.WriteAllBytesAsync(target, await Modal.Core.Net.ModalHttp.Client.GetByteArrayAsync(url));
        return name;
    }
    var fetch = Task.Run(async () => (await Real("fresh-animations", "resourcepacks"), await Real("complementary-reimagined", "shaderpacks")));
    while (!fetch.IsCompleted) Pump(200);
    Console.WriteLine($"downloaded: {fetch.Result}");

    // Made by hand: a data pack zip and a resource pack folder, each with its own pack.png.
    byte[] Png(string color)
    {
        using var bmp = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(16, 16));
        using (var ctx = bmp.CreateDrawingContext())
        {
            ctx.FillRectangle(new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(color)), new Rect(0, 0, 16, 16));
            ctx.FillRectangle(Avalonia.Media.Brushes.White, new Rect(4, 4, 8, 8));
            ctx.FillRectangle(new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(color)), new Rect(6, 6, 4, 4));
        }
        using var ms = new MemoryStream();
        bmp.Save(ms);
        return ms.ToArray();
    }
    var world = Directory.GetDirectories(inst.Model.SavesDirectory).First();
    Directory.CreateDirectory(Path.Combine(world, "datapacks"));
    using (var zip = System.IO.Compression.ZipFile.Open(Path.Combine(world, "datapacks", "My Recipes.zip"), System.IO.Compression.ZipArchiveMode.Create))
    {
        using (var w = new StreamWriter(zip.CreateEntry("pack.mcmeta").Open())) w.Write("{\"pack\":{\"pack_format\":48,\"description\":\"test\"}}");
        using (var s = zip.CreateEntry("pack.png").Open()) s.Write(Png("#E5484D"));
    }
    var folderPack = Path.Combine(game, "resourcepacks", "My Textures");
    Directory.CreateDirectory(folderPack);
    File.WriteAllBytes(Path.Combine(folderPack, "pack.png"), Png("#3FA9E6"));
    File.WriteAllText(Path.Combine(folderPack, "pack.mcmeta"), "{\"pack\":{\"pack_format\":34,\"description\":\"test\"}}");

    vm.OpenInstance(inst);
    var detail = (InstanceDetailViewModel)vm.CurrentPage;
    Pump(6000);
    foreach (var row in detail.Items.OfType<ContentItemViewModel>())
        Console.WriteLine($"  {row.Type,-12} {row.Name,-40} project icon: {(row.IconUrl is null ? "-" : "yes")}  own picture: {(row.IconBitmap is null ? "-" : "yes")}");
    Shot("packicons-all", 800);
    foreach (var title in new[] { "Resource packs", "Shaders", "Data packs" })
    {
        detail.SelectedKind = detail.ContentKinds.First(k => k.Title == title);
        Shot("packicons-" + title.Replace(' ', '-').ToLowerInvariant(), 2500);
    }
    // Recognised files were remembered: a fresh read has their records without asking Modrinth.
    var remembered = Modal.Core.Mods.ModInstaller.LoadContentIndex(inst.Model);
    Console.WriteLine("remembered: " + string.Join(", ", remembered.Values.Select(r => r.Title)));
    window.Close();
    return 0;
}

// `--worlds`: Home's Worlds, world banners cut from screenshots, and the Screenshots page.
// `--compress-test <folder>`: runs the image cache's compression over a folder of cached pictures, in memory only (the
// folder isn't changed), and reports the space saved, that lossless ones decode pixel for pixel, and the lossy ones'
// PSNR (above ~40 dB the difference can't be seen).
if (args.Contains("--compress-test"))
{
    var folder = args[Array.IndexOf(args, "--compress-test") + 1];
    long before = 0, after = 0, losslessCount = 0, lossyCount = 0, mismatches = 0, kept = 0;
    var psnrs = new List<(double Psnr, string File, long From, long To)>();
    var timer = System.Diagnostics.Stopwatch.StartNew();
    foreach (var file in Directory.EnumerateFiles(folder).Where(f => Path.GetExtension(f).Length == 0))
    {
        var original = File.ReadAllBytes(file);
        var kind = ImageCompressor.Sniff(original);
        if (kind is not (ImageCompressor.Kind.Png or ImageCompressor.Kind.Gif)) continue;
        var smaller = ImageCompressor.Shrink(original, out var lossless);
        before += original.Length;
        after += smaller.Length;
        if (ReferenceEquals(smaller, original)) { kept++; continue; }

        // Compared as drawn (premultiplied), so what fully transparent pixels hold doesn't count.
        var psnr = ImageCompressor.Psnr(original, smaller);
        if (lossless)
        {
            losslessCount++;
            if (psnr < 99)
            {
                mismatches++;
                Console.WriteLine($"  not exact: {psnr:N1} dB  {Path.GetFileName(file)}");
            }
        }
        else
        {
            lossyCount++;
            psnrs.Add((psnr, Path.GetFileName(file), original.Length, smaller.Length));
        }
    }
    Console.WriteLine($"PNG + GIF: {before / 1048576.0:N1} MB -> {after / 1048576.0:N1} MB ({100 - 100.0 * after / Math.Max(1, before):N0}% smaller) in {timer.Elapsed.TotalSeconds:N0} s");
    Console.WriteLine($"lossless: {losslessCount} files, not pixel-exact: {mismatches}; kept as they were: {kept}");
    if (psnrs.Count > 0)
    {
        var sorted = psnrs.OrderBy(p => p.Psnr).ToList();
        Console.WriteLine($"lossy: {psnrs.Count} files, PSNR worst {sorted[0].Psnr:N1} dB, median {sorted[sorted.Count / 2].Psnr:N1} dB");
        foreach (var w in sorted.Take(5)) Console.WriteLine($"  {w.Psnr:N1} dB  {w.File}  {w.From / 1024} KB -> {w.To / 1024} KB");
    }
    return 0;
}

if (args.Contains("--worlds"))
{
    var instances = services.InstanceStore.All.ToList();
    var rng = new Random(7);

    // A picture standing in for a screenshot: sky, sun, blocky hills and ground, different for each.
    void Scene(string path, int seed, int width = 1920, int height = 1080)
    {
        var r = new Random(seed);
        using var target = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(width, height));
        using (var ctx = target.CreateDrawingContext())
        using (ctx.PushTransform(Matrix.CreateScale(width / 1920.0, height / 1080.0)))
        {
            var (outWidth, outHeight) = (width, height);
            width = 1920;
            height = 1080;
            var dusk = r.NextDouble() < 0.4;
            var sky = new Avalonia.Media.LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new Avalonia.Media.GradientStop(Avalonia.Media.Color.Parse(dusk ? "#2B1B4A" : "#6FB3F2"), 0),
                    new Avalonia.Media.GradientStop(Avalonia.Media.Color.Parse(dusk ? "#F28B50" : "#CDE8FF"), 1),
                },
            };
            ctx.FillRectangle(sky, new Rect(0, 0, width, height));
            ctx.DrawEllipse(new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(dusk ? "#FFD08A" : "#FFF6C8")), null,
                new Point(width * (0.2 + r.NextDouble() * 0.6), height * (0.18 + r.NextDouble() * 0.2)), 70, 70);
            var greens = new[] { "#5E9E3E", "#4C8A33", "#3F7A2B", "#2F6222" };
            for (var layer = 0; layer < 4; layer++)
            {
                var brush = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(greens[layer]));
                var baseY = height * (0.45 + layer * 0.12);
                for (var x = 0; x < width; x += 40)
                {
                    var h = (int)(Math.Sin(x / (180.0 + layer * 60) + seed + layer) * 60 + r.Next(0, 30)) / 20 * 20;
                    ctx.FillRectangle(brush, new Rect(x, baseY - h, 40, height - baseY + h));
                }
            }
            // a few trees
            for (var t = 0; t < 6; t++)
            {
                var x = r.Next(0, width - 80);
                var y = (int)(height * (0.62 + r.NextDouble() * 0.2));
                ctx.FillRectangle(new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#6B4A2B")), new Rect(x + 30, y - 80, 20, 80));
                ctx.FillRectangle(new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#2E6B25")), new Rect(x, y - 160, 80, 90));
            }
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        target.Save(path);
    }

    void World(Modal.Core.Instances.Instance instance, string folder, string name, int mode, bool hardcore, bool cheats, long day, int daysAgo, bool icon)
    {
        var dir = Path.Combine(instance.SavesDirectory, folder);
        Directory.CreateDirectory(dir);
        var data = new NbtCompound
        {
            new("LevelName", name),
            new("LastPlayed", DateTimeOffset.Now.AddDays(-daysAgo).AddHours(-rng.Next(0, 20)).ToUnixTimeMilliseconds()),
            new("GameType", mode),
            new("hardcore", (byte)(hardcore ? 1 : 0)),
            new("allowCommands", (byte)(cheats ? 1 : 0)),
            new("DayTime", (day - 1) * 24000L + 6000),
            new("Version", new NbtCompound { new("Name", instance.Config.GameVersion) }),
        };
        using (var file = File.Create(Path.Combine(dir, "level.dat")))
        using (var gzip = new System.IO.Compression.GZipStream(file, System.IO.Compression.CompressionLevel.Fastest))
            Nbt.Write(gzip, new NbtCompound { new("Data", data) });
        if (icon) Scene(Path.Combine(dir, "icon.png"), folder.GetHashCode(), 64, 64);
    }

    World(instances[0].Model, "New World", "Survival Island", 0, false, false, 142, 1, icon: true);
    World(instances[0].Model, "Creative build", "Castle Build", 1, false, true, 12, 6, icon: true);
    World(instances[1 % instances.Count].Model, "Hardcore", "One Life", 0, true, false, 58, 3, icon: false);
    World(instances[2 % instances.Count].Model, "Map", "Skyblock Map", 2, false, false, 4, 20, icon: true);
    for (var i = 0; i < 8; i++)
        Scene(Path.Combine(Modal.Core.Worlds.ScreenshotLibrary.Folder(instances[i % 2].Model), $"2026-10-{12 - i / 3:00}_1{i}.2{i}.3{i}.png"), i * 13 + 1);

    vm.OpenLibrary(); // Home reads worlds when it's opened
    Pump(300);
    vm.OpenHome();
    Pump(3500);
    Console.WriteLine($"home: worlds shown {vm.Home.ShowWorlds}, quick actions {vm.Home.ShowQuickActions}, cards {vm.Home.Worlds.Count}: " +
                      string.Join(", ", vm.Home.Worlds.Select(w => $"{w.Name} ({w.ModeText}, {w.DayText}, {w.PlayedText})")));
    Shot("worlds-home-hero", 900); // the featured instance: no banner chosen, so screenshots don't show behind it
    var home = window.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "HomeScroller");
    home.Offset = new Vector(0, 560);
    Shot("worlds-home", 900);

    // The banner bannerEditor from a card, with the frame dragged and resized like a player would.
    var card = vm.Home.Worlds.First();
    _ = card.ChangeBannerCommand.ExecuteAsync(null);
    Pump(3000);
    var bannerEditor = (BannerEditorViewModel)services.Dialogs.Current!;
    Console.WriteLine($"editor: world {bannerEditor.WorldName}, pictures {bannerEditor.Pictures.Count}, source {bannerEditor.HasSource}, crop {bannerEditor.Crop}");
    Shot("worlds-editor", 600);
    var crop = window.GetVisualDescendants().OfType<Modal.Controls.CropBox>().First();
    Point At(Rect c, double fx, double fy)
    {
        // A point on the picture, from fractions of it (the control centres the picture inside a 12 px inset).
        var area = new Rect(crop.Bounds.Size).Deflate(12);
        var src = bannerEditor.Source!.Size;
        var scale = Math.Min(area.Width / src.Width, area.Height / src.Height);
        var pic = new Rect(area.X + (area.Width - src.Width * scale) / 2, area.Y + (area.Height - src.Height * scale) / 2, src.Width * scale, src.Height * scale);
        return crop.TranslatePoint(new Point(pic.X + fx * pic.Width, pic.Y + fy * pic.Height), window) ?? default;
    }
    var before = bannerEditor.Crop;
    // Shrink from the bottom-right corner, then move the frame down and right.
    var corner = At(before, before.Right, before.Bottom);
    window.MouseMove(corner);
    window.MouseDown(corner, Avalonia.Input.MouseButton.Left);
    window.MouseMove(At(before, before.Right - 0.35, before.Bottom - 0.2));
    window.MouseUp(At(before, before.Right - 0.35, before.Bottom - 0.2), Avalonia.Input.MouseButton.Left);
    Pump(200);
    var resized = bannerEditor.Crop;
    var src0 = bannerEditor.Source!.PixelSize;
    Console.WriteLine($"resized: {resized}, aspect {resized.Width * src0.Width / (resized.Height * src0.Height):F2}");
    var frameMiddle = At(resized, resized.Center.X, resized.Center.Y);
    window.MouseMove(frameMiddle);
    window.MouseDown(frameMiddle, Avalonia.Input.MouseButton.Left);
    window.MouseMove(At(resized, resized.Center.X + 0.2, resized.Center.Y + 0.25));
    window.MouseUp(At(resized, resized.Center.X + 0.2, resized.Center.Y + 0.25), Avalonia.Input.MouseButton.Left);
    Pump(300);
    Console.WriteLine($"moved: {bannerEditor.Crop}");
    Shot("worlds-editor-framed", 600);
    bannerEditor.SaveCommand.Execute(null);
    Pump(1500);
    Console.WriteLine($"saved: banner {card.BannerPath} exists {File.Exists(card.BannerPath ?? "")}");
    Shot("worlds-home-banner", 1200);

    // Screenshots page, a hovered tile, and a screenshot set as a banner (the bannerEditor asks which world).
    vm.OpenPage(vm.Screenshots);
    Pump(3000);
    Console.WriteLine($"screenshots: {vm.Screenshots.Summary}; groups {string.Join(", ", vm.Screenshots.Groups.Select(g => $"{g.Title}:{g.Items.Count}"))}; filters {vm.Screenshots.Filters.Count}");
    var tile = window.GetVisualDescendants().OfType<Modal.UI.Controls.SquircleBorder>().First(b => b.Classes.Contains("shot"));
    window.MouseMove(tile.TranslatePoint(new Point(tile.Bounds.Width / 2, tile.Bounds.Height / 2), window) ?? default);
    Shot("worlds-screenshots", 800);
    var shot = vm.Screenshots.Groups.First().Items.First();
    shot.OpenCommand.Execute(null);
    Shot("worlds-screenshot-viewer", 1500);
    services.Lightbox.CloseCommand.Execute(null);
    Pump(300);
    _ = shot.SetAsBannerCommand.ExecuteAsync(null);
    Pump(3000);
    var fromShot = (BannerEditorViewModel)services.Dialogs.Current!;
    Console.WriteLine($"from screenshot: pick world {fromShot.CanPickWorld}, world {fromShot.SelectedWorld.Label}, image {Path.GetFileName(fromShot.ImagePath)}");
    Shot("worlds-editor-from-screenshot", 600);
    fromShot.CancelCommand.Execute(null);
    Pump(400);

    // Quick Play: which versions can open a world straight away.
    foreach (var v in new[] { "1.21.1", "1.16.5" })
    {
        var info = services.Versions.EnsureVanillaAsync(v);
        while (!info.IsCompleted) Pump(100);
        Console.WriteLine($"quick play into a world on {v}: {Modal.Core.Launch.GameLauncher.SupportsQuickPlayWorld(info.Result)}");
    }

    Theme(ThemePreference.Light);
    vm.OpenHome();
    Pump(2000);
    window.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "HomeScroller").Offset = new Vector(0, 560);
    Shot("worlds-home-light", 900);
    vm.OpenPage(vm.Screenshots);
    Shot("worlds-screenshots-light", 2000);
    window.Close();
    return 0;
}

// `--instance-banner`: no banner from screenshots alone, one chosen from them (at the top of the page, on Home), and removed.
if (args.Contains("--instance-banner"))
{
    var inst = services.InstanceStore.All[0];
    var shots = Modal.Core.Worlds.ScreenshotLibrary.Folder(inst.Model);
    Directory.CreateDirectory(shots);
    using (var target = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(1920, 1080)))
    {
        using (var ctx = target.CreateDrawingContext())
        {
            ctx.FillRectangle(new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#6FB3F2")), new Rect(0, 0, 1920, 620));
            ctx.DrawEllipse(new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#FFF6C8")), null, new Point(1300, 400), 90, 90);
            ctx.FillRectangle(new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#4C8A33")), new Rect(0, 620, 1920, 460));
        }
        target.Save(Path.Combine(shots, "2026-10-12_10.20.30.png"));
    }

    void Report(string step) => Console.WriteLine($"{step}: banner {inst.Banner ?? "none"}, home image {vm.Home.FeaturedImage ?? "none"}, featured {vm.Home.Featured?.Name}");

    vm.OpenHome();
    Pump(1500);
    Report("screenshot only");
    Shot("instance-banner-home-none", 300);
    vm.OpenInstance(inst);
    Pump(1500);
    Shot("instance-banner-page-none", 300);

    _ = inst.ChooseBannerCommand.ExecuteAsync(null);
    Pump(2500);
    var chooser = (InstanceBannerViewModel)services.Dialogs.Current!;
    Console.WriteLine($"chooser: {chooser.Pictures.Count} pictures, image {Path.GetFileName(chooser.ImagePath)}, existing {chooser.HasExisting}");
    Shot("instance-banner-chooser", 300);
    _ = chooser.SaveCommand.ExecuteAsync(null);
    Pump(1500);
    Report("chosen");
    Console.WriteLine($"saved file exists {File.Exists(inst.Banner ?? "")}, config {inst.Model.Config.BannerFile}");
    Shot("instance-banner-page", 300);
    vm.OpenHome();
    Pump(1500);
    Report("on home");
    Shot("instance-banner-home", 300);

    vm.OpenInstance(inst);
    Pump(1000);
    _ = inst.ChooseBannerCommand.ExecuteAsync(null);
    Pump(2500);
    var again = (InstanceBannerViewModel)services.Dialogs.Current!;
    _ = again.RemoveCommand.ExecuteAsync(null);
    Pump(1500);
    Report("removed");
    Shot("instance-banner-page-removed", 300);

    // From a modpack: its banner shows without choosing anything, a chosen one replaces it, and removing that brings it back.
    var packed = services.InstanceStore.All[1];
    var packBanner = Path.Combine(shots, "2026-10-12_10.20.30.png");
    packed.Model.Config.ModpackProjectId = "pack";
    packed.Model.Config.ModpackBannerUrl = packBanner;
    vm.OpenInstance(packed);
    Pump(1500);
    Console.WriteLine($"modpack: banner is the pack's {packed.Banner == packBanner}");
    Shot("instance-banner-pack", 300);
    _ = packed.ChooseBannerCommand.ExecuteAsync(null);
    Pump(2500);
    var packChooser = (InstanceBannerViewModel)services.Dialogs.Current!;
    Console.WriteLine($"modpack chooser: {packChooser.Pictures.Count} of its own, every instance {packChooser.AllInstances}");
    _ = packChooser.SaveCommand.ExecuteAsync(null);
    Pump(1500);
    Console.WriteLine($"modpack chosen: replaces the pack's {packed.Banner is not null && packed.Banner != packBanner}");
    _ = packed.ChooseBannerCommand.ExecuteAsync(null);
    Pump(2500);
    _ = ((InstanceBannerViewModel)services.Dialogs.Current!).RemoveCommand.ExecuteAsync(null);
    Pump(1500);
    Console.WriteLine($"modpack removed: back to the pack's {packed.Banner == packBanner}");
    packed.Model.Config.ModpackBannerUrl = "";
    _ = packed.LoadBannerAsync();
    Pump(500);
    Console.WriteLine($"modpack without pictures: banner {packed.Banner ?? "none"}");
    packed.Model.Config.ModpackBannerUrl = packBanner;

    // The Lines layout, and the way to the chooser in the instance's settings.
    services.Settings.Current.LinesLayout = true;
    vm.IsLinesLayout = true;
    _ = packed.LoadBannerAsync();
    vm.OpenInstance(packed);
    Pump(1500);
    Console.WriteLine($"lines: banner is the pack's {packed.Banner == packBanner}");
    Shot("instance-banner-lines", 300);
    vm.OpenInstance(packed, InstanceTab.Settings);
    Pump(1500);
    Shot("instance-banner-settings", 300);
    window.Close();
    return 0;
}

// `--discover2`: the Filters button's place and slide, unlocking the version, scroll resets, the platform notice.
if (args.Contains("--discover2"))
{
    var d = vm.Discover;
    vm.OpenDiscover();
    Pump(2500);
    d.SelectedTarget = d.Targets[0];
    Pump(2000);
    var toolbarFilters = window.GetVisualDescendants().OfType<Button>().First(b => b.Name == "FiltersButton" || (b.Command == d.ToggleFiltersCommand && b.IsEffectivelyVisible));
    var sourcesBox = window.GetVisualDescendants().OfType<ListBox>().First(l => ReferenceEquals(l.ItemsSource, d.Sources));
    Console.WriteLine($"filters button x={toolbarFilters.TranslatePoint(default, window)?.X:F0}, platform switch x={sourcesBox.TranslatePoint(default, window)?.X:F0}");
    Shot("d2-toolbar", 300);

    // Closing and opening the panel, a few frames each way.
    var slide = window.GetVisualDescendants().OfType<Modal.Controls.SlideIn>().First();
    services.Settings.Current.ReduceMotion = false; // the test profile has Reduce motion on
    Modal.Controls.Collapsible.Animate = true;
    Console.WriteLine($"slide: animate {Modal.Controls.Collapsible.Animate}, top {TopLevel.GetTopLevel(slide) is not null}, visible {slide.IsEffectivelyVisible}, width {slide.Bounds.Width:F0}, child {slide.Child?.GetType().Name}");
    d.ToggleFiltersCommand.Execute(null);
    for (var i = 0; i < 6; i++) { Pump(40); Console.WriteLine($"slide width {slide.Bounds.Width:F0} open {slide.IsOpen}"); }
    d.ToggleFiltersCommand.Execute(null);
    Pump(600);
    d.ToggleFiltersCommand.Execute(null);
    Shot("d2-slide-close-1", 70);
    Shot("d2-slide-close-2", 80);
    Shot("d2-slide-closed", 400);
    d.ToggleFiltersCommand.Execute(null);
    Shot("d2-slide-open-1", 70);
    Shot("d2-slide-open-2", 90);
    Shot("d2-slide-open", 500);

    // Hovering a group header.
    var header = window.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("filter-header") && b.IsEffectivelyVisible);
    window.MouseMove(header.TranslatePoint(new Point(header.Bounds.Width / 2, header.Bounds.Height / 2), window) ?? default);
    Shot("d2-header-hover", 500);
    window.MouseMove(new Point(5, 5));

    // Scrolled down on Mods, then another tab starts at the top.
    var list = window.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "ResultsList");
    var scroller = list.GetVisualDescendants().OfType<ScrollViewer>().First();
    scroller.Offset = new Vector(0, 1400);
    Pump(800);
    Console.WriteLine($"mods scrolled to {scroller.Offset.Y:F0}");
    d.SelectedCategory = d.Categories.First(c => c.Type == ContentType.ResourcePack);
    Pump(2500);
    Console.WriteLine($"resource packs start at {list.GetVisualDescendants().OfType<ScrollViewer>().First().Offset.Y:F0}");
    list.GetVisualDescendants().OfType<ScrollViewer>().First().Offset = new Vector(0, 1200);
    Pump(500);
    d.SelectedSource = d.Sources.Last();
    Pump(2500);
    Console.WriteLine($"after the platform switch: {list.GetVisualDescendants().OfType<ScrollViewer>().First().Offset.Y:F0} (source {d.SelectedSource})");
    d.SelectedSource = "Modrinth";
    Pump(2000);

    // An instance locks the version; resource packs can unlock it, mods can't.
    if (d.Targets.Count > 1)
    {
        d.SelectedTarget = d.Targets[1];
        Pump(2500);
        Console.WriteLine($"resource packs for {d.SelectedTarget.Name}: locked {d.Filters.VersionLocked}, can unlock {d.Filters.CanUnlockVersion}; {d.ResultSummary}");
        Shot("d2-locked", 300);
        d.Filters.UnlockVersionCommand.Execute(null);
        Pump(2500);
        Console.WriteLine($"unlocked: locked {d.Filters.VersionLocked}, choice {d.Filters.VersionChoice}, relock {d.Filters.CanRelockVersion}; {d.ResultSummary}");
        d.Filters.VersionChoice = "1.20.1";
        Pump(2500);
        Console.WriteLine($"picked 1.20.1: {d.ResultSummary}");
        Shot("d2-unlocked", 300);
        d.Filters.RelockVersionCommand.Execute(null);
        Pump(2500);
        Console.WriteLine($"relocked: locked {d.Filters.VersionLocked}; {d.ResultSummary}");
        d.SelectedCategory = d.Categories[0];
        Pump(2500);
        Console.WriteLine($"mods: locked {d.Filters.VersionLocked}, can unlock {d.Filters.CanUnlockVersion}");
        Shot("d2-mods-locked", 300);
        d.SelectedTarget = d.Targets[0];
        Pump(1500);
    }

    // Projects on one platform only.
    d.SelectedCategory = d.Categories[0];
    Console.WriteLine($"CurseForge available: {services.CurseForge.IsAvailable}");
    foreach (var text in new[] { "Sodium", "Thaumcraft", "Krypton", "Just Enough Items", "jei", "Create" })
    {
        d.Query = text;
        Pump(5000);
        Console.WriteLine($"'{text}' on {d.SelectedSource}: notice={d.PlatformNotice ?? "none"} switch={d.PlatformNoticeOffersSwitch} first={d.Results.OfType<ModResultViewModel>().FirstOrDefault()?.Title}");
        if (d.HasPlatformNotice) Shot("d2-notice-" + text.Replace(' ', '-').ToLowerInvariant(), 300);
    }
    // The matcher on its own (CurseForge needs a key, which the test profile may not have).
    var best = typeof(DiscoverViewModel).Assembly.GetType("Modal.ViewModels.Pages.PlatformMatch")!.GetMethod("Best")!;
    ModSearchHit Hit(string title, string slug) => new(ModSource.Modrinth, slug, slug, title, "", "", null, 0, null, Array.Empty<string>(), "");
    var sample = new[] { Hit("Thaumcraft 4 Tweaks", "tc4tweaks"), Hit("Just Enough Items (JEI)", "jei"), Hit("Sodium (Fabric)", "sodium-fabric"), Hit("Create: Steam 'n' Rails", "railways") };
    foreach (var text in new[] { "thaumcraft", "JEI", "just enough items", "sodium", "sodim", "create", "steam n rails", "rails" })
        Console.WriteLine($"match '{text}': {((ModSearchHit?)best.Invoke(null, new object[] { text, sample }))?.Title ?? "-"}");

    d.Query = "Thaumcraft";
    Pump(4000);
    d.PlatformNotice = "‘Thaumcraft’ might only be available on CurseForge.";
    d.PlatformNoticeOffersSwitch = true;
    Shot("d2-notice", 400);
    d.Query = "";
    window.Close();
    return 0;
}

// `--gif-test <url>...`: downloads GIFs and decodes them (and their compressed versions) the ways ImageCache can.
if (args.Contains("--gif-test"))
{
    using var http = new HttpClient();
    http.DefaultRequestHeaders.UserAgent.ParseAdd("Modal-Snapshots/1.0");
    foreach (var url in args.SkipWhile(a => a != "--gif-test").Skip(1))
    {
        byte[] original;
        try { original = Task.Run(() => http.GetByteArrayAsync(url)).GetAwaiter().GetResult(); }
        catch (Exception e) { Console.WriteLine($"{url}: download failed {e.Message}"); continue; }
        var shrunk = ImageCompressor.Shrink(original);
        string Try(string what, byte[] data, bool toWidth)
        {
            try
            {
                using var s = new MemoryStream(data);
                using var b = toWidth ? Avalonia.Media.Imaging.Bitmap.DecodeToWidth(s, 900) : new Avalonia.Media.Imaging.Bitmap(s);
                return $"{what} {b.PixelSize}";
            }
            catch (Exception e) { return $"{what} FAILED {e.GetType().Name}"; }
        }
        Console.WriteLine($"{url}\n  {ImageCompressor.Sniff(original)} {original.Length / 1024} KB -> {ImageCompressor.Sniff(shrunk)} {shrunk.Length / 1024} KB; " +
                          $"{Try("orig", original, false)}; {Try("orig@900", original, true)}; {Try("shrunk", shrunk, false)}; {Try("shrunk@900", shrunk, true)}");
    }
    return 0;
}

// `--decode-test <folder>`: decodes every cached picture the way ImageCache does, listing the ones that fail.
if (args.Contains("--decode-test"))
{
    var folder = args[Array.IndexOf(args, "--decode-test") + 1];
    var counts = new Dictionary<string, (int Ok, int Failed)>();
    foreach (var file in Directory.EnumerateFiles(folder).Where(f => Path.GetExtension(f).Length == 0))
    {
        var bytes = File.ReadAllBytes(file);
        var kind = ImageCompressor.Sniff(bytes).ToString();
        string? error = null;
        try
        {
            using var bitmap = new Avalonia.Media.Imaging.Bitmap(new MemoryStream(bytes));
            if (bitmap.PixelSize.Width <= 0) error = "empty";
        }
        catch (Exception e)
        {
            error = e.GetType().Name + ": " + e.Message;
        }
        var (ok, failed) = counts.GetValueOrDefault(kind);
        counts[kind] = error is null ? (ok + 1, failed) : (ok, failed + 1);
        if (error is not null && failed < 5) Console.WriteLine($"  {kind} {Path.GetFileName(file)} {bytes.Length / 1024} KB: {error}");
    }
    foreach (var (kind, (ok, failed)) in counts) Console.WriteLine($"{kind}: {ok} ok, {failed} failed");
    return 0;
}

// `--gifs`: project descriptions with animated GIFs, shot twice a moment apart (the frames should differ).
if (args.Contains("--gifs"))
{
    services.Settings.Current.ReduceMotion = false; // the snapshot profile has it on; GIFs only play with it off
    foreach (var slug in new[] { "not-enough-animations", "jade" })
    {
        var project = Task.Run(() => services.Modrinth.GetProjectsAsync(new[] { slug })).GetAwaiter().GetResult().FirstOrDefault();
        if (project is null) continue;
        vm.Discover.OpenProject(project);
        Pump(6000);
        var gif = window.GetVisualDescendants().OfType<Image>()
            .FirstOrDefault(i => Modal.Controls.RemoteImage.GetUrl(i)?.EndsWith(".gif", StringComparison.OrdinalIgnoreCase) == true);
        Console.WriteLine($"{slug}: gif image {(gif is null ? "not found" : $"{Modal.Controls.RemoteImage.GetUrl(gif)} source {gif.Source?.GetType().Name} {gif.Source?.Size}")}");
        gif?.BringIntoView();
        Shot($"gif-{slug}-a", 1500);
        Console.WriteLine($"  source now {gif?.Source?.GetType().Name}");
        Shot($"gif-{slug}-b", 700);
        // The same GIF in the image viewer: the frame it draws should keep changing
        if (gif is not null && Modal.Controls.RemoteImage.GetUrl(gif) is { } gifUrl)
        {
            services.Lightbox.Show(new[] { new LightboxImage(gifUrl, gifUrl, "GIF", null, 0) }, 0, slug);
            Pump(4000);
            var zoom = window.GetVisualDescendants().OfType<Modal.Controls.ZoomImage>().First();
            var field = typeof(Modal.Controls.ZoomImage).GetField("_bitmap", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            var frames = new HashSet<object>(ReferenceEqualityComparer.Instance);
            var kinds = new HashSet<string>();
            for (var i = 0; i < 10; i++)
            {
                if (field.GetValue(zoom) is { } frame) { frames.Add(frame); kinds.Add(frame.GetType().Name); }
                Pump(60);
            }
            Console.WriteLine($"  viewer: {frames.Count} distinct bitmaps ({string.Join(", ", kinds)}) — {(frames.Count > 1 ? "playing" : "still")}");
            Shot($"gif-{slug}-viewer", 300);
            services.Lightbox.CloseCommand.Execute(null);
            Pump(300);
        }
        if (vm.CurrentPage is ProjectDetailViewModel page) page.BackCommand.Execute(null);
        Pump(300);
    }
    window.Close();
    return 0;
}

// `--skin-parts`: the skin editor without the view bar; right-clicking a part (hide it), right-dragging (turns, no
// menu), and right-clicking beside the figure (bring parts back).
if (args.Contains("--skin-parts"))
{
    vm.OpenPage(SkinEditorViewModel.ForNew(services, SkinModel.Classic));
    services.Settings.Current.SkinEditorHintSeen = true;
    Pump(1500);
    var partPainter = window.GetVisualDescendants().OfType<Modal.Controls.SkinPainter3D>().First();
    var partEditor = (SkinEditorViewModel)vm.CurrentPage;
    var requests = 0;
    partPainter.PartMenuRequested += _ => requests++;
    Point At(double x, double y) => partPainter.TranslatePoint(new Point(partPainter.Bounds.Width * x, partPainter.Bounds.Height * y), window) ?? default;
    void RightClick(Point p, Vector drag = default)
    {
        window.MouseMove(p);
        window.MouseDown(p, Avalonia.Input.MouseButton.Right);
        if (drag != default) { window.MouseMove(p + drag / 2); window.MouseMove(p + drag); }
        window.MouseUp(p + drag, Avalonia.Input.MouseButton.Right);
    }
    Shot("skinparts-1-no-bar", 300);
    Console.WriteLine($"view bar gone: {!window.GetVisualDescendants().OfType<Control>().Any(c => c.Name == "ViewPad")}");

    RightClick(At(0.5, 0.45)); // the chest
    Shot("skinparts-2-part-menu", 500);
    Console.WriteLine($"on the body: {partEditor.PartMenuTitle} [{string.Join(" | ", partEditor.PartMenu.Select(i => i.Text))}]");
    partEditor.PartMenu[0].Command.Execute(null);
    ((Flyout)typeof(Modal.Views.Pages.SkinEditorView).GetField("_partMenu", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(window.GetVisualDescendants().OfType<Modal.Views.Pages.SkinEditorView>().First())!).Hide(); // as a click on it does
    Pump(400);
    Console.WriteLine($"hidden now: {partEditor.HiddenParts}");

    var before = requests;
    RightClick(At(0.5, 0.45), new Vector(80, 0));
    Pump(300);
    Console.WriteLine($"right-drag: menu requests {requests - before} (should be 0)");
    partPainter.ResetView();
    Pump(500);

    var beforeVoid = requests;
    RightClick(At(0.08, 0.1)); // empty space
    Console.WriteLine($"void click: menu requests {requests - beforeVoid}");
    Shot("skinparts-3-void-menu", 500);
    Console.WriteLine($"beside it: {partEditor.PartMenuTitle} [{string.Join(" | ", partEditor.PartMenu.Select(i => i.Text))}]");
    partEditor.PartMenu[0].Command.Execute(null);
    ((Flyout)typeof(Modal.Views.Pages.SkinEditorView).GetField("_partMenu", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(window.GetVisualDescendants().OfType<Modal.Views.Pages.SkinEditorView>().First())!).Hide(); // as a click on it does
    Pump(300);
    Console.WriteLine($"hidden now: {(partEditor.HiddenParts == Modal.Controls.BodyParts.None ? "none" : partEditor.HiddenParts.ToString())}");
    window.Close();
    return 0;
}

// `--glow`: Home's worlds and recommendations without banners (a glow in each icon's colour), and Discover's
// download counts against the live ones.
if (args.Contains("--glow"))
{
    services.Settings.Current.RecommendationBanners = false;
    var target = services.InstanceStore.All.First().Model;
    var made = new List<string>();
    // Worlds with icons of different colours (a blocky picture, like a real world icon), and one without.
    void GlowWorld(string folder, string name, string colour, int mode, bool icon)
    {
        var dir = Path.Combine(target.SavesDirectory, folder);
        Directory.CreateDirectory(dir);
        made.Add(dir);
        var data = new NbtCompound
        {
            new("LevelName", name), new("LastPlayed", DateTimeOffset.Now.AddHours(-made.Count).ToUnixTimeMilliseconds()), new("GameType", mode),
            new("hardcore", (byte)0), new("allowCommands", (byte)0), new("DayTime", 40L * 24000), new("Version", new NbtCompound { new("Name", "1.21.1") }),
        };
        using (var file = File.Create(Path.Combine(dir, "level.dat")))
        using (var gzip = new System.IO.Compression.GZipStream(file, System.IO.Compression.CompressionLevel.Fastest))
            Nbt.Write(gzip, new NbtCompound { new("Data", data) });
        if (!icon) return;
        using var bmp = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(64, 64));
        using (var ctx = bmp.CreateDrawingContext())
        {
            var main = Avalonia.Media.Color.Parse(colour);
            var r = new Random(folder.Length);
            for (var y = 0; y < 64; y += 8)
                for (var x = 0; x < 64; x += 8)
                {
                    var k = 0.75 + r.NextDouble() * 0.4;
                    ctx.FillRectangle(new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromRgb((byte)Math.Min(255, main.R * k), (byte)Math.Min(255, main.G * k), (byte)Math.Min(255, main.B * k))), new Rect(x, y, 8, 8));
                }
            ctx.FillRectangle(new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#7A7A7A")), new Rect(0, 48, 64, 16)); // grey stone along the bottom
        }
        bmp.Save(Path.Combine(dir, "icon.png"));
    }
    GlowWorld("glow-ocean", "Ocean Base", "#2B7BD8", 0, true);
    GlowWorld("glow-nether", "Nether Run", "#C2412D", 0, true);
    GlowWorld("glow-meadow", "Meadow", "#59B043", 1, true);
    GlowWorld("glow-none", "No Icon World", "#000000", 2, false);

    vm.OpenLibrary();
    Pump(300);
    vm.OpenHome();
    Pump(6000);
    var gmodulesHomeScroller = window.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "HomeScroller");
    Console.WriteLine("worlds: " + string.Join(", ", vm.Home.Worlds.Take(4).Select(w => $"{w.Name} {w.GlowColor}")));
    gmodulesHomeScroller.Offset = new Vector(0, 560);
    Shot("glow-1-worlds", 1500);
    var grecList = window.GetVisualDescendants().OfType<ItemsControl>().First(i => i.Name == "RecommendationList");
    gmodulesHomeScroller.Offset = new Vector(0, grecList.TranslatePoint(default, gmodulesHomeScroller.Content as Visual ?? gmodulesHomeScroller)?.Y - 40 ?? 1200);
    Shot("glow-2-recommendations", 2500);
    Console.WriteLine("recommendations: " + string.Join(", ", vm.Home.Recommendations.Items.Take(6).Select(c => $"{c.Title} {c.GlowColor} (Modrinth's {c.TintColor})")));

    // Discover: the listing's counts, then the live ones.
    vm.OpenDiscover();
    vm.Discover.SelectedTarget = vm.Discover.Targets[0];
    Pump(500);
    var gfirst = vm.Discover.Results.OfType<ModResultViewModel>().FirstOrDefault();
    for (var i = 0; i < 60 && gfirst is null; i++) { Pump(100); gfirst = vm.Discover.Results.OfType<ModResultViewModel>().FirstOrDefault(); }
    Pump(3000);
    foreach (var card in vm.Discover.Results.OfType<ModResultViewModel>().Take(3))
        Console.WriteLine($"discover {card.Title}: listing {card.Hit.Downloads:N0}, shown {card.DownloadsText}, live {services.LiveCounts.Downloads(card.Hit):N0}");

    foreach (var dir in made) try { Directory.Delete(dir, true); } catch { }
    window.Close();
    return 0;
}

// `--mrpack`: importing a modpack file on the Instances page (dropped like from Explorer), the instance it makes, and
// the pack's Modrinth banner behind it on Home; then a pack Modrinth doesn't know.
if (args.Contains("--mrpack"))
{
    var scratch = Path.Combine(Path.GetTempPath(), "modal-mrpack-" + Guid.NewGuid().ToString("N")[..6]);
    Directory.CreateDirectory(scratch);
    var packPath = Path.Combine(scratch, "Fabulously Optimized.mrpack");
    var fo = Task.Run(async () =>
    {
        var versions = await services.Modrinth.GetVersionsAsync("1KVo5zza");
        var version = versions.First(v => v.Channel == "release");
        var file = (await services.Modrinth.GetFileAsync("1KVo5zza", version.Id))!;
        await File.WriteAllBytesAsync(packPath, await Modal.Core.Net.ModalHttp.Client.GetByteArrayAsync(file.DownloadUrl));
        return version.VersionNumber;
    }).GetAwaiter().GetResult();
    Console.WriteLine($"downloaded Fabulously Optimized {fo}: {new FileInfo(packPath).Length / 1024} KB");

    vm.OpenLibrary();
    Pump(1200);
    Shot("mrpack-1-library", 300);
    var before = services.InstanceStore.All.Count;

    // Drop it on the page, as Explorer would.
    var storageFile = Task.Run(() => window.StorageProvider.TryGetFileFromPathAsync(new Uri(packPath))).GetAwaiter().GetResult();
    Console.WriteLine($"storage file: {storageFile?.Name ?? "unavailable"}");
    var data = new Avalonia.Input.DataTransfer();
    var item = new Avalonia.Input.DataTransferItem();
    item.Set(Avalonia.Input.DataFormat.File, storageFile!);
    data.Add(item);
    var dropAt = new Point(700, 400);
    window.DragDrop(dropAt, Avalonia.Input.Raw.RawDragEventType.DragEnter, data, Avalonia.Input.DragDropEffects.Copy, Avalonia.Input.RawInputModifiers.None);
    window.DragDrop(dropAt, Avalonia.Input.Raw.RawDragEventType.DragOver, data, Avalonia.Input.DragDropEffects.Copy, Avalonia.Input.RawInputModifiers.None);
    Console.WriteLine($"drop target shown: {vm.Library.IsDropTarget}");
    Shot("mrpack-2-dragging", 300);
    window.DragDrop(dropAt, Avalonia.Input.Raw.RawDragEventType.Drop, data, Avalonia.Input.DragDropEffects.Copy, Avalonia.Input.RawInputModifiers.None);
    for (var i = 0; i < 50 && services.InstanceStore.All.Count == before; i++) Pump(200);
    var imported = services.InstanceStore.All.FirstOrDefault();
    Shot("mrpack-3-installing", 600);
    for (var i = 0; i < 900 && imported is { IsPreparing: true }; i++) Pump(200);
    var config = imported?.Model.Config;
    Console.WriteLine($"imported: {imported?.Name} ({imported?.Subtitle}), state {imported?.State}, modpack project {config?.ModpackProjectId ?? "none"}, " +
                      $"version {config?.ModpackVersionId}, icon {config?.IconFile ?? "none"}, banner {config?.ModpackBannerUrl ?? "not looked up"}, " +
                      $"mods {(imported is null ? 0 : Directory.GetFiles(imported.Model.ModsDirectory).Length)}");
    vm.OpenHome();
    Pump(5000);
    Console.WriteLine($"home hero: {vm.Home.Featured?.Name}, image {vm.Home.FeaturedImage}");
    Shot("mrpack-4-home-banner", 2500);

    // A pack Modrinth doesn't know (one byte changed in a file of its own): a pack of its own, no project.
    var ownPath = Path.Combine(scratch, "My own pack.mrpack");
    File.Copy(packPath, ownPath);
    using (var zip = System.IO.Compression.ZipFile.Open(ownPath, System.IO.Compression.ZipArchiveMode.Update))
    using (var w = new StreamWriter(zip.CreateEntry("overrides/config/made-here.txt").Open())) w.Write("hello");
    _ = vm.Library.ImportFilesAsync(new[] { ownPath, Path.Combine(scratch, "notes.txt") });
    var countBefore = services.InstanceStore.All.Count;
    for (var i = 0; i < 50 && services.InstanceStore.All.Count == countBefore; i++) Pump(200);
    var ownVm = services.InstanceStore.All.First();
    for (var i = 0; i < 900 && ownVm.IsPreparing; i++) Pump(200);
    Console.WriteLine($"own pack: {ownVm.Name}, state {ownVm.State}, modpack project {ownVm.Model.Config.ModpackProjectId ?? "none"}");

    vm.OpenLibrary();
    Pump(800);
    Shot("mrpack-5-library-after", 400);
    foreach (var made in services.InstanceStore.All.Take(services.InstanceStore.All.Count - before).ToList())
    {
        services.InstanceStore.Remove(made);
        try { services.Instances.Delete(made.Model); } catch { }
    }
    try { Directory.Delete(scratch, true); } catch { }
    window.Close();
    return 0;
}

// `--sidebar`: dragging the sidebar's edge wider and narrower (clamped), remembered; double-click resets it.
// `--settings-discover`: Settings › Discover, with the recommendations that moved into it.
if (args.Contains("--settings-discover"))
{
    vm.OpenSettings();
    Pump(800);
    var discoverSettings = (SettingsViewModel)services.Dialogs.Current!;
    discoverSettings.SelectedSection = discoverSettings.Sections.First(s => s.Title == "Discover");
    Shot("settings-discover", 800);
    Console.WriteLine("sections: " + string.Join(", ", discoverSettings.Sections.Select(s => s.Title)));
    window.Close();
    return 0;
}

// `--hidden`: Settings › Game › Hidden features: a wrong code, then 614173 unlocking the minecraft2shell pack check, packs
// checked (a normal font, a broken one, none), and the one-time notice after the update. `--hidden <folder>` checks the
// .zip/.mrpack files in that folder.
if (args.Contains("--hidden"))
{
    services.Settings.Current.ReduceMotion = false;
    Modal.Controls.Collapsible.Animate = true;
    vm.OpenSettings();
    Pump(800);
    var settings = (SettingsViewModel)services.Dialogs.Current!;
    settings.SelectedSection = settings.Sections.First(s => s.Title == "Game");
    Pump(600);
    var scroller = window.GetVisualDescendants().OfType<Modal.Views.Pages.SettingsView>().First().GetVisualDescendants().OfType<ScrollViewer>().Where(s => s.IsEffectivelyVisible).OrderByDescending(s => s.Extent.Height - s.Viewport.Height).First();
    void Bottom() { scroller.Offset = new Vector(0, scroller.Extent.Height); Pump(300); }
    Bottom();
    Shot("hidden-1-locked", 300);
    settings.HiddenCode = "123456";
    settings.EnterHiddenCodeCommand.Execute(null);
    Shot("hidden-2-wrong-code", 300);
    settings.HiddenCode = "614173";
    settings.EnterHiddenCodeCommand.Execute(null);
    Pump(500);
    Bottom();
    Shot("hidden-3-unlocked", 300);
    var folder = args.SkipWhile(a => a != "--hidden").Skip(1).FirstOrDefault(a => !a.StartsWith("--"));
    if (folder is not null)
    {
        var packs = Directory.GetFiles(folder).Where(f => f.EndsWith(".zip") || f.EndsWith(".mrpack")).OrderBy(f => f).ToList();
        settings.CheckPacksAsync(packs).GetAwaiter();
        Pump(2500);
        Bottom();
        Shot("hidden-4-results", 600);
        Console.WriteLine("results: " + string.Join(" | ", settings.PackResults.Select(r => $"{r.Name}: {r.Verdict} — {r.Title}")));
    }
    vm.DismissDialogFromOutside();
    Pump(600);
    services.Settings.Current.SeenNotices.Clear();
    services.Settings.Current.OnboardingDone = true;
    _ = Modal.ViewModels.Dialogs.SecurityNoticeViewModel.ShowOnceAsync(services);
    Shot("hidden-5-notice", 900);
    window.Close();
    return 0;
}

// `--critical`: the critical update lock: which GitHub releases count, the lock itself, and that Escape, the backdrop and
// another dialog can't get past it.
if (args.Contains("--critical"))
{
    var releases = System.Text.Json.JsonDocument.Parse("""
        [
          { "tag_name": "v9.9.9", "name": "[Critical] Not out yet", "body": "", "draft": true, "prerelease": false },
          { "tag_name": "v9.0.0", "name": "9.0.0 beta", "body": "[critical]", "draft": false, "prerelease": true },
          { "tag_name": "v1.3.1", "name": "Nicer buttons (1.3.1)", "body": "", "draft": false, "prerelease": false },
          { "tag_name": "v1.3.0", "name": "[Critical] Fix the server list exploit", "body": "", "draft": false, "prerelease": false },
          { "tag_name": "v1.2.9", "name": "v1.2.9", "body": "Notes\n\n[CRITICAL]", "draft": false, "prerelease": false },
          { "tag_name": "v1.0.0", "name": "[Critical] Old", "body": "", "draft": false, "prerelease": false }
        ]
        """).RootElement;
    Console.WriteLine("1.2.3 -> " + Modal.Services.CriticalUpdate.Find(releases, "1.2.3"));
    Console.WriteLine("1.2.9 -> " + Modal.Services.CriticalUpdate.Find(releases, "1.2.9"));
    Console.WriteLine("1.3.0 -> " + (Modal.Services.CriticalUpdate.Find(releases, "1.3.0")?.ToString() ?? "none"));
    var release = Modal.Services.CriticalUpdate.Find(releases, "1.2.3")!;
    var lockVm = new Modal.ViewModels.Dialogs.CriticalUpdateViewModel(services, release);
    _ = services.Dialogs.ShowAsync(lockVm);
    Shot("critical-1-lock", 900);
    vm.DismissDialogFromOutside();
    lockVm.Dismiss();
    _ = services.Dialogs.ShowAsync(new Modal.ViewModels.Dialogs.SecurityNoticeViewModel());
    Pump(400);
    Console.WriteLine("still locked: " + ReferenceEquals(services.Dialogs.Current, lockVm));
    lockVm.Percent = 42;
    lockVm.IsWorking = true;
    Shot("critical-2-downloading", 400);
    lockVm.IsWorking = false;
    lockVm.Error = "Couldn't download the update: No such host is known.";
    Shot("critical-3-error", 400);
    lockVm.Error = null;
    lockVm.OpenedPage = true;
    Shot("critical-4-package", 400);
    window.Close();
    return 0;
}

// `--update-card`: Modal updating itself, stage by stage (sampled mid-animation): the card unfolding as a download
// starts, its ring filling, closing into a tick when ready, "Updated to" after a restart, and "Updating Modal" over all.
if (args.Contains("--update-card"))
{
    var status = Modal.Services.UpdateStatus.Current;
    services.Settings.Current.ReduceMotion = false;
    Modal.Controls.Collapsible.Animate = true;
    Modal.UI.Controls.Motion.IsEnabled = true;
    vm.OpenHome();
    Pump(2500);
    status.Downloading("1.2.2");
    Shot("update-01-unfolding", 90);
    Shot("update-02-unfolded", 400);
    status.Report(18);
    Shot("update-03-progress-18", 600);
    status.Report(64);
    Shot("update-04-gliding", 150);
    Shot("update-05-progress-64", 500);
    status.Report(100);
    Pump(500);
    status.ReadyToInstall("1.2.2");
    Shot("update-06-ready-120ms", 120);
    Shot("update-07-ready-320ms", 200);
    Shot("update-08-ready-520ms", 200);
    Shot("update-09-ready", 700);
    status.DismissCommand.Execute(null);
    Pump(600);
    status.JustUpdated("1.2.2");
    Shot("update-10-updated-unfolding", 150);
    Shot("update-11-updated-held", 400);
    Shot("update-12-updated-ticking", 400);
    Shot("update-13-updated", 900);
    var fullWidth = vm.SidebarWidth;
    vm.SidebarWidth = MainWindowViewModel.CompactSidebarWidth;
    Shot("update-14-compact", 600);
    vm.SidebarWidth = fullWidth;
    Pump(400);
    status.InstallingNow();
    Shot("update-15-installing-100ms", 100);
    Shot("update-16-installing", 500);
    window.Close();
    return 0;
}

if (args.Contains("--sidebar"))
{
    vm.OpenHome();
    Pump(2500);
    var edge = window.GetVisualDescendants().OfType<Border>().First(b => b.Name == "SidebarResizer");
    Point Edge() => edge.TranslatePoint(new Point(edge.Bounds.Width / 2, 400), window) ?? default;
    void Drag(double dx, string shot)
    {
        var from = Edge();
        window.MouseMove(from);
        window.MouseDown(from, Avalonia.Input.MouseButton.Left);
        window.MouseMove(from + new Vector(dx / 2, 0));
        window.MouseMove(from + new Vector(dx, 0));
        Shot(shot, 300); // mid-drag: the line shows
        window.MouseUp(from + new Vector(dx, 0), Avalonia.Input.MouseButton.Left);
        Pump(300);
        Console.WriteLine($"dragged {dx:+0;-0}: width {vm.SidebarWidth}, saved {services.Settings.Current.SidebarWidth}");
    }
    Console.WriteLine($"start: width {vm.SidebarWidth}");
    Drag(90, "sidebar-1-wider");
    Shot("sidebar-2-wider-done", 300);
    Drag(400, "sidebar-3-max");
    Drag(-600, "sidebar-4-min");
    Shot("sidebar-5-narrow", 300);
    // Further still: icons only.
    Drag(-90, "sidebar-6-to-compact");
    Console.WriteLine($"compact: {vm.IsSidebarCompact}");
    {
        double CenterX(Control c) => (c.TranslatePoint(new Point(c.Bounds.Width / 2, 0), window) ?? default).X;
        var logo = window.GetVisualDescendants().OfType<Modal.UI.Controls.ModalLogo>().First(l => l.IsEffectivelyVisible);
        var navList = window.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "NavList");
        var icons = navList.GetVisualDescendants().OfType<ListBoxItem>().Select(i => i.GetVisualDescendants().OfType<Modal.UI.Controls.LucideIcon>().First()).ToList();
        var pill = navList.GetVisualDescendants().OfType<ListBoxItem>().First(i => i.IsSelected).GetVisualDescendants().OfType<Modal.UI.Controls.SquircleBorder>().First(b => b.Name is null or "");
        var head = window.GetVisualDescendants().OfType<Button>().First(b => b.Name == "AccountButton").GetVisualDescendants().OfType<Panel>().First(p => p.Width == 32);
        var settingsIcon = window.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("nav") && b.Classes.Contains("navtip") && b.IsEffectivelyVisible);
        Console.WriteLine($"centres: logo {CenterX(logo):0.#}, nav icons {string.Join("/", icons.Select(i => CenterX(i).ToString("0.#")))}, settings {CenterX(settingsIcon.GetVisualDescendants().OfType<Modal.UI.Controls.LucideIcon>().First()):0.#}, pill {CenterX(pill):0.#}, account head {CenterX(head):0.#}, sidebar middle {vm.SidebarWidth / 2:0.#}");
    }
    Shot("sidebar-7-compact", 400);
    var navIcon = window.GetVisualDescendants().OfType<ListBoxItem>().ElementAt(2);
    window.MouseMove(navIcon.TranslatePoint(new Point(navIcon.Bounds.Width / 2, navIcon.Bounds.Height / 2), window) ?? default);
    Shot("sidebar-8-compact-tooltip", 1600);
    var navStack = navIcon.GetVisualDescendants().OfType<Panel>().First(c => c.Classes.Contains("navtip"));
    Console.WriteLine($"tooltip: tip {ToolTip.GetTip(navStack)}, service {ToolTip.GetServiceEnabled(navStack)}, open {ToolTip.GetIsOpen(navStack)}, pointer over {navStack.IsPointerOver}");
    window.MouseMove(new Point(700, 400));
    // And back out: a full sidebar again.
    Drag(150, "sidebar-9-from-compact");
    var at = Edge();
    window.MouseDown(at, Avalonia.Input.MouseButton.Left, Avalonia.Input.RawInputModifiers.None);
    window.MouseUp(at, Avalonia.Input.MouseButton.Left);
    window.MouseDown(at, Avalonia.Input.MouseButton.Left, Avalonia.Input.RawInputModifiers.None);
    window.MouseUp(at, Avalonia.Input.MouseButton.Left);
    Pump(400);
    Console.WriteLine($"double-click: width {vm.SidebarWidth}, saved {services.Settings.Current.SidebarWidth}");
    window.Close();
    return 0;
}

// `--nav-glide`: clicking from one page to another in the sidebar; the accent bar glides between them (sampled on the way).
if (args.Contains("--nav-glide"))
{
    services.Settings.Current.ReduceMotion = false;
    services.Settings.Save();
    vm.OpenHome();
    Pump(2500);
    Console.WriteLine($"motion {Modal.UI.Controls.Motion.IsEnabled}, reduce {vm.ReduceMotion}");
    var rows =window.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "NavList").GetVisualDescendants().OfType<ListBoxItem>().ToList();
    Control Bar(ListBoxItem row) => row.GetVisualDescendants().OfType<Control>().First(c => c.Name == "PART_Indicator");
    string State(ListBoxItem row)
    {
        var bar = Bar(row);
        var y = (bar.TranslatePoint(default, window) ?? default).Y;
        return $"y {y:0.#} m32 {(bar.RenderTransform?.Value.M32 ?? 0):0.#} op {bar.Opacity:0.##} sy {(bar.RenderTransform?.Value.M22 ?? 1):0.##} tr {bar.Transitions?.Count ?? -1}";
    }
    void Click(ListBoxItem row, string name)
    {
        var at = row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), window) ?? default;
        var before = rows.First(r => r.IsSelected);
        window.MouseMove(at);
        window.MouseDown(at, Avalonia.Input.MouseButton.Left);
        Pump(60);
        Console.WriteLine($"{name} held: scale {(row.GetVisualDescendants().OfType<Panel>().First(p => p.Name == "PART_Lift").RenderTransform?.Value.M11 ?? 1):0.###}");
        // Slid off sideways (no drag): the release opens nothing. Headless input pumps the loop itself, so the glide is
        // sampled after selecting directly.
        window.MouseMove(new Point(700, at.Y));
        window.MouseUp(new Point(700, at.Y), Avalonia.Input.MouseButton.Left);
        Pump(100);
        var list = row.GetVisualAncestors().OfType<ListBox>().First();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        list.SelectedIndex = list.IndexFromContainer(row);
        Console.WriteLine($"{name} select took {clock.ElapsedMilliseconds} ms");
        var samples = new List<string>();
        for (var t = 0; t <= 300; t += 30)
        {
            samples.Add($"{clock.ElapsedMilliseconds}ms: new {State(row)}, old {State(before)}");
            if (t == 90) Shot($"nav-glide-{name}-mid", 0);
            Pump(30);
        }
        Console.WriteLine($"{name}:\n  " + string.Join("\n  ", samples));
    }
    Click(rows[^1], "down");
    Click(rows[1], "up");
    Shot("nav-glide-end", 300);
    window.Close();
    return 0;
}

// `--installer-done`: the finished page, its tick drawing itself on (frames along the way, then a crop of each).
if (args.Contains("--installer-done"))
{
    Modal.UI.Controls.Motion.IsEnabled = true;
    var setup = new Modal.Installer.InstallerWindow();
    var setupVm = new Modal.Installer.InstallerViewModel(setup);
    setup.DataContext = setupVm;
    setup.Show();
    Pump(3500); // past the splash
    var check = setup.GetVisualDescendants().OfType<Modal.UI.Controls.DrawnCheck>().First();
    setupVm.Step = Modal.Installer.SetupStep.Done;
    var watch = System.Diagnostics.Stopwatch.StartNew();
    Pump(30); // the step is shown: the animation starts on the tick's first frame
    // The tick alone, drawn every 50 ms into its own picture (whole-window captures are too slow to catch the motion).
    var frames = new List<(long Ms, Avalonia.Media.Imaging.Bitmap Bitmap)>();
    const int Cell = 112;
    while (watch.ElapsedMilliseconds < 1500)
    {
        var bmp = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(Cell, Cell));
        using (var ctx = bmp.CreateDrawingContext())
        {
            ctx.FillRectangle(Avalonia.Media.Brushes.Black, new Rect(0, 0, Cell, Cell));
            using (ctx.PushTransform(Matrix.CreateTranslation((Cell - check.Bounds.Width) / 2, (Cell - check.Bounds.Height) / 2)))
                check.Render(ctx);
        }
        frames.Add((watch.ElapsedMilliseconds, bmp));
        var next = frames.Count * 50;
        while (watch.ElapsedMilliseconds < next) Pump(5);
    }
    Pump(300);
    Console.WriteLine($"settled: {check.IsSettled}, frames: {frames.Count}");
    // One strip, two rows.
    var picked = frames.Take(28).ToList();
    var perRow = 14;
    var crop = new PixelRect(0, 0, Cell, Cell);
    var strip = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(Cell * perRow, (Cell + 22) * 2));
    using (var dc = strip.CreateDrawingContext())
    {
        dc.FillRectangle(Avalonia.Media.Brushes.Black, new Rect(0, 0, strip.PixelSize.Width, strip.PixelSize.Height));
        for (var i = 0; i < picked.Count; i++)
        {
            var (x, y) = (i % perRow * Cell, i / perRow * (Cell + 22));
            dc.DrawImage(picked[i].Bitmap, new Rect(0, 0, Cell, Cell), new Rect(x, y, Cell, Cell));
            dc.DrawText(new Avalonia.Media.FormattedText($"{picked[i].Ms} ms", System.Globalization.CultureInfo.InvariantCulture, Avalonia.Media.FlowDirection.LeftToRight,
                Avalonia.Media.Typeface.Default, 12, Avalonia.Media.Brushes.White), new Point(x + 6, y + Cell + 3));
        }
    }
    strip.Save(Path.Combine(output, "installer-done-strip.png"));
    setup.CaptureRenderedFrame()?.Save(Path.Combine(output, "installer-done-final.png"));
    Console.WriteLine("saved installer-done-strip.png and installer-done-final.png");
    setup.Close();
    window.Close();
    return 0;
}

// `--installer`: setup's opening splash (Modal's name and logo), as it fades into the first step.
if (args.Contains("--installer"))
{
    var setup = new Modal.Installer.InstallerWindow();
    setup.DataContext = new Modal.Installer.InstallerViewModel(setup);
    setup.Show();
    void SetupShot(string name, int wait)
    {
        Pump(wait);
        var frame = setup.CaptureRenderedFrame();
        frame?.Save(Path.Combine(output, name + ".png"));
        var splash = setup.FindControl<Panel>("Splash");
        Console.WriteLine($"saved {name}: splash opacity {splash?.Opacity:0.00}, visible {splash?.IsVisible}");
    }
    var watch = System.Diagnostics.Stopwatch.StartNew();
    var splashPanel = setup.FindControl<Panel>("Splash")!;
    // When it starts fading and when it's gone, from the moment the window showed.
    splashPanel.PropertyChanged += (_, e) =>
    {
        if (e.Property == Visual.IsVisibleProperty || (e.Property == Visual.OpacityProperty && e.NewValue is 0.0 or 1.0))
            Console.WriteLine($"  {watch.ElapsedMilliseconds} ms: {e.Property.Name} = {e.NewValue}");
    };
    SetupShot("installer-1-splash", 500);
    SetupShot("installer-2-still", 1400);   // 1.9 s
    SetupShot("installer-3-fading", 450);   // 2.35 s
    SetupShot("installer-4-steps", 900);    // 3.25 s
    // The options page (a build without Modal inside jumps to its error, so it's put back here).
    var setupVm = (Modal.Installer.InstallerViewModel)setup.DataContext!;
    setupVm.Step = Modal.Installer.SetupStep.Welcome;
    SetupShot("installer-5-options", 600);
    // Clicking the box and then the label toggles it twice (it may start either way: it follows an existing install).
    var desktop = setup.GetVisualDescendants().OfType<CheckBox>().First(c => c.Content as string == "Create a desktop shortcut");
    var startedOn = desktop.IsChecked;
    foreach (var x in new[] { 10.0, 80.0 })
    {
        var at = desktop.TranslatePoint(new Point(x, desktop.Bounds.Height / 2), setup) ?? default;
        setup.MouseMove(at);
        Pump(150);
        setup.MouseDown(at, Avalonia.Input.MouseButton.Left);
        setup.MouseUp(at, Avalonia.Input.MouseButton.Left);
        Pump(500);
        Console.WriteLine($"clicked the {(x < 20 ? "box" : "label")}: {startedOn} -> {desktop.IsChecked} (view model {setupVm.DesktopShortcut})");
        if (x < 20) SetupShot("installer-6-toggled", 100);
    }
    setup.Close();
    window.Close();
    return 0;
}

// `--installer-running`: setup with Modal still running from the install folder. A stand-in Modal.exe (a copy of
// Windows PowerShell): first one without a window (closing), which setup should just wait out, then one with a window,
// which should get "Modal is open" and "Close Modal", and carry on by itself once it's closed.
if (args.Contains("--installer-running"))
{
    var dir = Path.Combine(Path.GetTempPath(), "modal-installer-running");
    Directory.CreateDirectory(dir);
    var fake = Path.Combine(dir, "Modal.exe");
    File.Copy(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"), fake, true);
    System.Diagnostics.Process Run(string script) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(fake)
    {
        ArgumentList = { "-NoProfile", "-WindowStyle", "Hidden", "-Command", script },
        UseShellExecute = false,
        CreateNoWindow = true,
    })!;
    void PumpUntil(Func<bool> done, int timeout)
    {
        for (var waited = 0; waited < timeout && !done(); waited += 100) Pump(100);
    }

    var setup = new Modal.Installer.InstallerWindow();
    var setupVm = new Modal.Installer.InstallerViewModel(setup) { InstallDirectory = dir };
    setup.DataContext = setupVm;
    setup.Show();
    Pump(3500);
    var watch = System.Diagnostics.Stopwatch.StartNew();
    setupVm.PropertyChanged += (_, e) =>
    {
        if (e.PropertyName is "Step" or "Status" or "IsModalOpen")
            Console.WriteLine($"  {watch.ElapsedMilliseconds,5} ms: step {setupVm.Step}, modal open {setupVm.IsModalOpen}, status '{setupVm.Status}'");
    };

    Console.WriteLine("closing copy (no window, gone after 3 s):");
    var closing = Run("Start-Sleep 3");
    Pump(300);
    setupVm.Step = Modal.Installer.SetupStep.Welcome;
    setupVm.InstallCommand.Execute(null);
    Pump(1000);
    setup.CaptureRenderedFrame()?.Save(Path.Combine(output, "installer-running-1-closing.png"));
    PumpUntil(() => closing.HasExited && setupVm.Step != Modal.Installer.SetupStep.Installing, 10000);
    Console.WriteLine($"  after: step {setupVm.Step}, error '{setupVm.ErrorText}' (no payload in a snapshot build is expected)");

    Console.WriteLine("open copy (a window):");
    var open = Run("Add-Type -AssemblyName System.Windows.Forms; $f = New-Object Windows.Forms.Form; " +
                   "$f.StartPosition = 'Manual'; $f.Location = New-Object Drawing.Point(-3000, -3000); $f.Text = 'Modal'; [void]$f.ShowDialog()");
    PumpUntil(() => { open.Refresh(); return open.MainWindowHandle != IntPtr.Zero; }, 15000);
    watch.Restart();
    setupVm.Step = Modal.Installer.SetupStep.Welcome;
    setupVm.InstallCommand.Execute(null);
    Pump(800);
    setup.CaptureRenderedFrame()?.Save(Path.Combine(output, "installer-running-2-open.png"));
    Console.WriteLine($"  title '{setupVm.ErrorTitle}', text '{setupVm.ErrorText}'");
    setupVm.CloseModalCommand.Execute(null);
    PumpUntil(() => open.HasExited && setupVm.Step != Modal.Installer.SetupStep.Installing, 10000);
    Console.WriteLine($"  after Close Modal: fake exited {open.HasExited}, step {setupVm.Step}, error '{setupVm.ErrorText}'");
    foreach (var p in new[] { closing, open })
        try { p.Kill(); } catch { /* already gone */ }

    setup.Close();
    window.Close();
    return 0;
}

// `--menus`: right-click menus on Home's featured instance, an instance card, a recommendation, and Instances' cards;
// and a quiet button hovered.
if (args.Contains("--menus"))
{
    services.Settings.Current.SkinEditorHintSeen = true;
    vm.OpenHome();
    Pump(5000);
    void RightClick(Control target, string shot, bool keepOpen = false)
    {
        target.BringIntoView();
        Pump(400);
        var at = target.TranslatePoint(new Point(target.Bounds.Width * 0.3, target.Bounds.Height * 0.4), window) ?? default;
        window.MouseMove(at);
        window.MouseDown(at, Avalonia.Input.MouseButton.Right);
        window.MouseUp(at, Avalonia.Input.MouseButton.Right);
        Shot(shot, 500);
        if (!keepOpen)
        {
            // A click outside closes it, like in the app.
            window.MouseDown(new Point(1180, 300), Avalonia.Input.MouseButton.Left);
            window.MouseUp(new Point(1180, 300), Avalonia.Input.MouseButton.Left);
        }
        Pump(300);
    }
    var mhero = window.GetVisualDescendants().OfType<Modal.UI.Controls.SquircleBorder>().First(b => b.Classes.Contains("hero") && b.IsEffectivelyVisible);
    RightClick(mhero, "menus-1-featured");
    var mcard = window.GetVisualDescendants().OfType<Modal.Views.Components.InstanceCard>().First(c => c.IsEffectivelyVisible);
    RightClick(mcard, "menus-2-recent-card");
    var mrecList = window.GetVisualDescendants().OfType<ItemsControl>().First(i => i.Name == "RecommendationList");
    for (var i = 0; i < 40 && mrecList.ItemCount == 0; i++) Pump(250);
    var mrecCard = mrecList.GetVisualDescendants().OfType<Button>().First(b => b.DataContext is RecommendationCardViewModel && b.IsEffectivelyVisible);
    RightClick(mrecCard, "menus-3-recommendation");

    // A mquiet (grey) button hovered: a deeper grey, not blue.
    var mquiet = mrecList.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("quiet") && b.IsEffectivelyVisible);
    mquiet.BringIntoView();
    Pump(300);
    window.MouseMove(mquiet.TranslatePoint(new Point(mquiet.Bounds.Width / 2, mquiet.Bounds.Height / 2), window) ?? default);
    Pump(400);
    Console.WriteLine($"quiet button hovered: background {(mquiet.Background as Avalonia.Media.ISolidColorBrush)?.Color}");
    Shot("menus-4-quiet-hover", 300);

    vm.OpenLibrary();
    Pump(1500);
    var mlibraryCard = window.GetVisualDescendants().OfType<Modal.Views.Components.InstanceCard>().First(c => c.IsEffectivelyVisible);
    RightClick(mlibraryCard, "menus-5-library-card", keepOpen: true);

    // Choosing a row with the mouse: Settings opens the instance on its Settings tab, and the menu closes.
    // The menu is its own popup: find it through the card's flyout, and click inside the popup.
    var menuFlyout = (Flyout)mlibraryCard.GetVisualDescendants().OfType<Modal.UI.Controls.SquircleBorder>().First(b => b.ContextFlyout is not null).ContextFlyout!;
    var msettingsRow = (menuFlyout.Content as Control)?.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Classes.Contains("menu-row")
        && b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Settings"));
    Console.WriteLine($"menu open: {menuFlyout.IsOpen}; settings row found: {msettingsRow is not null}");
    if (msettingsRow is not null && TopLevel.GetTopLevel(msettingsRow) is { } popupRoot)
    {
        var rowAt = msettingsRow.TranslatePoint(new Point(msettingsRow.Bounds.Width / 2, msettingsRow.Bounds.Height / 2), popupRoot) ?? default;
        popupRoot.MouseMove(rowAt);
        popupRoot.MouseDown(rowAt, Avalonia.Input.MouseButton.Left);
        popupRoot.MouseUp(rowAt, Avalonia.Input.MouseButton.Left);
    }
    Pump(900);
    var stillOpen = menuFlyout.IsOpen;
    Console.WriteLine($"after Settings: page {vm.CurrentPage?.GetType().Name}, tab {(vm.CurrentPage as InstanceDetailViewModel)?.SelectedTab}, menu still open: {stillOpen}");
    Shot("menus-6-settings-opened", 400);
    window.Close();
    return 0;
}
// `--disclosures`: Modrinth's disclosure filters, excluding and then requiring them, with the results' counts.
if (args.Contains("--disclosures"))
{
    var d = vm.Discover;
    vm.OpenDiscover();
    d.SelectedTarget = d.Targets[0];
    d.SelectedSource = "Modrinth";
    d.SelectedCategory = d.Categories[0];
    Pump(2500);
    var group = d.Filters.Groups.First(g => g.Kind == FilterGroupKind.Disclosures);
    string Count() => $"{d.ResultSummary} (first: {d.Results.OfType<ModResultViewModel>().FirstOrDefault()?.Title})";
    void ShowGroup()
    {
        Pump(300);
        window.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "Disclosures" && t.IsEffectivelyVisible)
            .FindAncestorOfType<ScrollViewer>()!.ScrollToEnd();
    }
    Console.WriteLine($"groups: {string.Join(", ", d.Filters.Groups.Select(g => g.Title))}; none: {Count()}");
    group.Options.First(o => o.Id == "ai_content").IsSelected = true;
    group.Options.First(o => o.Id == "epilepsy_triggers").IsSelected = true;
    Pump(2200);
    Console.WriteLine($"exclude AI + photosensitivity: {Count()}; chips: {string.Join(" | ", d.Filters.ActiveChips.Select(c => c.Label))}");
    ShowGroup();
    Shot("disclosures-exclude", 500);
    group.InclusionMode = "Only";
    Pump(2200);
    Console.WriteLine($"only AI or photosensitivity: {Count()}; chips: {string.Join(" | ", d.Filters.ActiveChips.Select(c => c.Label))}");
    ShowGroup();
    Shot("disclosures-only", 500);
    d.Filters.ClearAllCommand.Execute(null);
    Pump(2000);
    Console.WriteLine($"cleared: {Count()}; mode {group.InclusionMode}");
    window.Close();
    return 0;
}

// `--filters`: Discover's filter panel on every tab, picking filters like a player and checking results follow.
if (args.Contains("--filters"))
{
    var d = vm.Discover;
    vm.OpenDiscover();
    Shot("filters-transition", 90); // mid page transition
    vm.OpenHome();
    Pump(800);
    vm.OpenDiscover();
    Shot("filters-transition", 120);
    d.SelectedTarget = d.Targets[0]; // no instance: everything can be filtered
    void Settle(int ms = 1800) => Pump(ms);
    FilterOptionViewModel Option(string group, string id) =>
        d.Filters.Groups.First(g => g.Title == group).Options.First(o => o.Id == id);
    string Count() => $"{d.ResultSummary} (first: {d.Results.OfType<ModResultViewModel>().FirstOrDefault()?.Title})";

    foreach (var category in d.Categories)
    {
        d.SelectedCategory = category;
        Settle(2200);
        Console.WriteLine($"{category.Title}: groups [{string.Join(", ", d.Filters.Groups.Select(g => $"{g.Title}({g.Options.Count})"))}]" +
                          $" version={d.Filters.ShowVersion} openSource={d.Filters.ShowOpenSource} error={d.Filters.Error ?? "none"}");
        Shot("filters-" + category.Title.Replace(' ', '-').ToLowerInvariant(), 400);
    }

    d.SelectedCategory = d.Categories[0];
    d.SelectedSource = "Modrinth";
    Settle();
    Console.WriteLine("mods, none: " + Count());

    // Hovering the first result lifts it; its top must stay inside the list.
    var firstCard = window.GetVisualDescendants().OfType<Modal.UI.Controls.SquircleBorder>()
        .First(b => b.Classes.Contains("lift") && b.IsEffectivelyVisible && b.FindAncestorOfType<ListBox>()?.Name == "ResultsList");
    window.MouseMove(firstCard.TranslatePoint(new Point(firstCard.Bounds.Width / 2, firstCard.Bounds.Height / 2), window) ?? default);
    Shot("filters-hover", 700);

    // Hovering things in the filter panel.
    foreach (var (label, index) in new[] { ("chip", 0), ("header", 1), ("combo", 2) })
    {
        Control target = label switch
        {
            "chip" => window.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("filter-chip") && b.IsEffectivelyVisible),
            "header" => window.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("filter-header") && b.IsEffectivelyVisible),
            _ => window.GetVisualDescendants().OfType<ComboBox>().First(b => b.IsEffectivelyVisible),
        };
        window.MouseMove(target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), window) ?? default);
        Shot("filters-hover-" + label, 500);
    }

    // Dragging the handle widens the filters; the width is remembered.
    var handle = window.GetVisualDescendants().OfType<Border>().First(b => b.Name == "FilterResizer");
    var from = handle.TranslatePoint(new Point(6, handle.Bounds.Height / 2), window) ?? default;
    window.MouseMove(from);
    window.MouseDown(from, Avalonia.Input.MouseButton.Left);
    window.MouseMove(from + new Vector(60, 0));
    window.MouseMove(from + new Vector(90, 0));
    window.MouseUp(from + new Vector(90, 0), Avalonia.Input.MouseButton.Left);
    Settle(600);
    Console.WriteLine($"resized filters: {d.FilterPaneWidth} (saved {services.Settings.Current.DiscoverFiltersWidth})");
    Shot("filters-resized", 400);
    d.FilterPaneWidth = 272;
    Option("Categories", "magic").IsSelected = true;
    Option("Categories", "technology").IsSelected = true;
    Settle();
    Console.WriteLine("magic or technology: " + Count());
    d.Filters.Groups.First(g => g.Title == "Categories").MatchAll = true;
    Settle();
    Console.WriteLine("magic and technology: " + Count());
    Option("Loader", "Fabric").IsSelected = true;
    Option("Environment", "server").IsSelected = true;
    d.Filters.OpenSource = true;
    d.Filters.VersionChoice = "1.21.1";
    Settle(2400);
    Console.WriteLine("+ fabric, server, open source, 1.21.1: " + Count() + $"; chips: {string.Join(" | ", d.Filters.ActiveChips.Select(c => c.Label))}");
    Shot("filters-mods-picked", 600);
    d.Filters.Groups.First(g => g.Title == "Categories").ToggleMoreCommand.Execute(null);
    Shot("filters-mods-show-all", 600);
    d.Filters.ActiveChips.First(c => c.Label == "Open source").RemoveCommand.Execute(null);
    Settle();
    Console.WriteLine("removed open source chip: " + Count() + $"; active {d.Filters.ActiveCount}");

    // An instance decides version and loader.
    if (d.Targets.Count > 1)
    {
        d.SelectedTarget = d.Targets[1];
        Settle(2200);
        var loader = d.Filters.Groups.First(g => g.Title == "Loader");
        Console.WriteLine($"with {d.SelectedTarget.Name}: version locked={d.Filters.VersionLocked} ({d.Filters.LockText}), loader locked={loader.IsLocked} ({loader.LockText}); {Count()}");
        Shot("filters-mods-instance", 600);
        d.SelectedTarget = d.Targets[0];
        Settle();
    }
    d.Filters.ClearAllCommand.Execute(null);
    Settle();
    Console.WriteLine("cleared: " + Count() + $"; active {d.Filters.ActiveCount}");

    d.SelectedCategory = d.Categories.First(c => c.Type == ContentType.Shader);
    Settle();
    Option("Shader loader", "iris").IsSelected = true;
    Option("Performance impact", "potato").IsSelected = true;
    Settle();
    Console.WriteLine("shaders iris + potato: " + Count());
    Shot("filters-shaders-picked", 600);

    d.SelectedCategory = d.Categories.First(c => c.Type == ContentType.ResourcePack);
    Settle();
    Option("Resolution", "16x").IsSelected = true;
    Option("Features", "gui").IsSelected = true;
    Settle();
    Console.WriteLine("resource packs 16x + gui: " + Count());

    d.SelectedCategory = d.Categories.First(c => c.IsServers);
    Settle(6000);
    Console.WriteLine("servers: " + string.Join(", ", d.VisibleServers.Select(s => $"{s.Name}:{s.PlayersOnline}")));
    Option("Game mode", "minigames").IsSelected = true;
    Option("Sort by", "ping").IsSelected = true;
    Settle(600);
    Console.WriteLine("servers minigames by ping: " + string.Join(", ", d.VisibleServers.Select(s => $"{s.Name}:{s.LatencyMs}ms")));
    Shot("filters-servers-picked", 600);

    // A narrow window: the panel floats over the results, closed until the Filters button opens it.
    d.SelectedCategory = d.Categories[0];
    d.SelectedSource = "Modrinth";
    window.Width = 900;
    Settle(1200);
    Console.WriteLine($"narrow: {d.IsNarrow}, pane shown: {d.ShowFilterPane}");
    Shot("filters-narrow", 400);
    d.ToggleFiltersCommand.Execute(null);
    Shot("filters-narrow-open", 800);
    d.ToggleFiltersCommand.Execute(null);
    window.Width = 1200;
    Settle(800);
    Console.WriteLine($"wide again: narrow {d.IsNarrow}, pane shown: {d.ShowFilterPane}");
    Theme(ThemePreference.Light);
    d.SelectedCategory = d.Categories[0];
    d.SelectedSource = "Modrinth";
    Settle();
    Option("Categories", "optimization").IsSelected = true;
    Settle();
    Shot("filters-mods-light", 600);
    window.Close();
    return 0;
}

// `--serverui`: the server pages with sample servers (nothing is downloaded or run).
if (args.Contains("--serverui"))
{
    foreach (var (name, software, version, build) in new[]
             {
                 ("Friends SMP", Modal.Core.Servers.ServerSoftware.Paper, "26.3", "178"),
                 ("Create Above & Beyond", Modal.Core.Servers.ServerSoftware.NeoForge, "1.21.1", "21.1.172"),
                 ("Vanilla survival", Modal.Core.Servers.ServerSoftware.Vanilla, "26.3", (string?)null),
             })
    {
        var m = services.ServerManager.Create(name, software, version, 4096);
        m.Config.Build = build;
        m.Config.Launch = "server.jar";
        m.AcceptEula();
        services.ServerManager.Save(m);
        services.Servers.Add(m);
    }
    vm.OpenServers();
    Shot("serverui-list", 1500);
    Console.WriteLine("list warming: " + vm.Servers.IsWarmingUp + ", items " + vm.Servers.Items.Count);
    vm.OpenServer(services.Servers.All.Last());
    var page = (ServerDetailViewModel)vm.CurrentPage;
    page.ShowTabCommand.Execute("Properties");
    Shot("serverui-properties", 1500);
    Console.WriteLine("properties warming: " + page.IsWarmingUp + ", groups " + page.PropertyGroups.Count);
    window.Close();
    return 0;
}

// `--layouts [--cards]`: the main pages in the Lines layout (or Cards), to compare.
if (args.Contains("--layouts"))
{
    var lines = !args.Contains("--cards");
    services.Settings.Current.LinesLayout = lines;
    vm.IsLinesLayout = lines;
    var tag = lines ? "lines" : "cards";
    // `--wide`: the size of a typical maximised window, where the columns have room
    if (args.Contains("--wide")) { window.Width = 1680; window.Height = 1016; }
    // Something on every tab: three servers, and screenshots (flat sky-and-hills pictures) over two days
    foreach (var (name, software, version) in new[]
             {
                 ("Friends SMP", Modal.Core.Servers.ServerSoftware.Paper, "26.3"),
                 ("Create Above & Beyond", Modal.Core.Servers.ServerSoftware.NeoForge, "1.21.1"),
                 ("Vanilla survival", Modal.Core.Servers.ServerSoftware.Vanilla, "26.3"),
             })
    {
        var m = services.ServerManager.Create(name, software, version, 4096);
        m.Config.Launch = "server.jar";
        services.ServerManager.Save(m);
        // Its lists: worlds, backups, operators and (on Paper) plugins
        foreach (var world in new[] { "world", "world_nether", "world_the_end" })
        {
            Directory.CreateDirectory(Path.Combine(m.Directory, world));
            File.WriteAllBytes(Path.Combine(m.Directory, world, "level.dat"), new byte[2048]);
        }
        Directory.CreateDirectory(m.BackupsDirectory);
        foreach (var backup in new[] { "2026-10-20 18-04", "2026-10-22 09-31" })
            File.WriteAllBytes(Path.Combine(m.BackupsDirectory, backup + ".zip"), new byte[48_000]);
        File.WriteAllText(Path.Combine(m.Directory, "ops.json"),
            "[{\"uuid\":\"069a79f4-44e9-4726-a5be-fca90e38aaf5\",\"name\":\"Notch\",\"level\":4},{\"uuid\":\"853c80ef-3c37-49fd-aa49-938b674adae6\",\"name\":\"jeb_\",\"level\":4}]");
        if (Modal.Core.Servers.ServerSoftwares.AddonsFolder(software) is { } addons)
        {
            Directory.CreateDirectory(Path.Combine(m.Directory, addons));
            foreach (var jar in new[] { "EssentialsX-2.21.0.jar", "LuckPerms-Bukkit-5.4.141.jar", "WorldEdit-7.3.8.jar" })
                File.WriteAllBytes(Path.Combine(m.Directory, addons, jar), new byte[200_000]);
        }
        services.Servers.Add(m);
    }
    using (var classic = SkinDocument.CreateStarter(SkinModel.Classic))
        services.Skins.Add(classic.ToPng(), "Modal Blue", SkinModel.Classic);
    using (var slim = SkinDocument.CreateStarter(SkinModel.Slim))
        services.Skins.Add(slim.ToPng(), "Slim starter", SkinModel.Slim);
    var shotInstances = services.InstanceStore.All.ToList();
    for (var i = 0; i < 7; i++)
    {
        using var picture = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(480, 270));
        using (var ctx = picture.CreateDrawingContext())
        {
            ctx.FillRectangle(new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromRgb(90, (byte)(150 + i * 10), 230)), new Rect(0, 0, 480, 270));
            ctx.FillRectangle(new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromRgb(70, (byte)(130 + i * 8), 50)), new Rect(0, 150 + i * 6, 480, 120));
        }
        var shotPath = Path.Combine(Modal.Core.Worlds.ScreenshotLibrary.Folder(shotInstances[i % 2].Model), $"2026-10-{20 - i / 4:00}_1{i}.2{i}.3{i}.png");
        Directory.CreateDirectory(Path.GetDirectoryName(shotPath)!);
        picture.Save(shotPath);
    }
    // `--light`: the light theme
    if (args.Contains("--light"))
    {
        services.Settings.Current.Theme = ThemePreference.Light;
        ThemeService.Apply(services.Settings.Current.Theme);
        tag += "-light";
    }
    // `--scale <n>`: the interface size (1.25, 1.5), to check every line still draws 1 pixel crisp
    if (args.Contains("--scale"))
    {
        var scale = double.Parse(args[Array.IndexOf(args, "--scale") + 1], System.Globalization.CultureInfo.InvariantCulture);
        UiScale.Initialize(services.Settings, null);
        UiScale.Set(scale);
        tag += $"-{scale * 100:0}";
    }
    // `--only <prefix>`: just the shots whose name starts with it (a quicker look at one page)
    var only = args.Contains("--only") ? args[Array.IndexOf(args, "--only") + 1] : null;
    bool Want(string name) => only is null || name.StartsWith(only, StringComparison.Ordinal);
    void LayoutShot(string name, int wait)
    {
        if (Want(name)) Shot($"{tag}-{name}", wait);
    }

    if (Want("1")) { vm.OpenHome(); LayoutShot("1-home", 2500); }
    if (Want("2")) { vm.OpenLibrary(); LayoutShot("2-instances", 1500); }
    if (Want("3"))
    {
        vm.OpenInstance(services.InstanceStore.All.First());
        LayoutShot("3-instance", 2000);
        var instancePage = (InstanceDetailViewModel)vm.CurrentPage;
        instancePage.SelectedTab = "Logs"; LayoutShot("3b-instance-logs", 900);
        instancePage.SelectedTab = "Files"; LayoutShot("3c-instance-files", 900);
        var configDir = Path.Combine(services.InstanceStore.All.First().Model.GameDirectory, "config");
        Directory.CreateDirectory(configDir);
        File.WriteAllText(Path.Combine(configDir, "sodium-options.json"),
            "{\n  \"quality\": {\n    \"weather_quality\": \"DEFAULT\",\n    \"enable_vignette\": true\n  },\n  \"advanced\": {\n    \"cpu_render_ahead_limit\": 3,\n    \"use_advanced_staging_buffers\": true\n  },\n  \"brightness\": 0.5\n}\n");
        instancePage.Files.Refresh();
        if (instancePage.Files.Items.FirstOrDefault(i => i.Name == "config") is { } cfg)
        {
            instancePage.Files.Open(cfg);
            if (instancePage.Files.Items.FirstOrDefault(i => i.Name == "sodium-options.json") is { } json) instancePage.Files.Open(json);
            LayoutShot("3d-instance-file-settings", 900);
            // Which frame lines don't run edge to edge, and what clips them
            foreach (var line in window.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("hline") && b.IsEffectivelyVisible))
            {
                var at = line.TranslatePoint(new Point(0, 0), window) ?? default;
                var clippers = line.GetVisualAncestors().OfType<Control>().Where(a => a.ClipToBounds).Select(a => a.GetType().Name + (a.Name is { Length: > 0 } n ? "#" + n : "")).Take(4);
                Console.WriteLine($"hline at x {at.X:F0}, y {at.Y:F0}, width {line.Bounds.Width:F0}, margin {line.Margin}; clipped by {string.Join(" < ", clippers)}");
            }
            _ = instancePage.Files.CloseEditorAsync();
        }
        instancePage.SelectedTab = "Settings"; LayoutShot("3e-instance-settings", 900);
        instancePage.SelectedTab = "Content";
    }
    if (Want("4")) { vm.OpenDiscover(); LayoutShot("4-discover", 5000); }
    if (Want("4") || Want("5"))
    {
        var hit = Task.Run(() => services.Modrinth.GetProjectsAsync(new[] { "sodium" })).GetAwaiter().GetResult().First();
        if (Want("4"))
        {
            vm.OpenDiscover();
            Pump(3000);
            // Scrolled to the end of the first page: the list's own end
            if (window.GetVisualDescendants().OfType<ListBox>().FirstOrDefault(l => l.Name == "ResultsList") is { } results)
            {
                if (results.Scroll is ScrollViewer sv) sv.Offset = new Vector(0, 900);
                LayoutShot("4a-discover-scrolled", 900);
                if (results.Scroll is ScrollViewer sv0) sv0.Offset = new Vector(0, 0);
            }
            services.Settings.Current.DiscoverProjectPanel = true;
            vm.Discover.OpenProject(hit); LayoutShot("4b-discover-panel", 4000);
            if (vm.Discover.PanelProject is { } panelProject)
            {
                panelProject.SelectedTab = panelProject.Tabs.Last();
                LayoutShot("4b2-discover-panel-versions", 3500);
                panelProject.SelectedTab = panelProject.Tabs.First();
            }
            vm.Discover.ClosePanelCommand.Execute(null);
            Pump(600);
            vm.Discover.SelectedCategory = vm.Discover.Categories.First(c => c.Title == "Servers");
            LayoutShot("4c-discover-servers", 4000);
            vm.Discover.SelectedCategory = vm.Discover.Categories[0];
            Pump(1500);
        }
        if (Want("5"))
        {
            services.Settings.Current.DiscoverProjectPanel = false;
            vm.Discover.OpenProject(hit); LayoutShot("5-project", 5000);
            if (vm.CurrentPage is ProjectDetailViewModel projectPage)
            {
                projectPage.SelectedTab = projectPage.Tabs.Last();
                LayoutShot("5b-project-versions", 3500);
            }
        }
    }
    if (Want("6")) { vm.OpenSkins(); LayoutShot("6-skins", 2000); }
    if (Want("6")) { vm.OpenPage(vm.Screenshots); LayoutShot("6b-screenshots", 2000); }
    if (Want("7"))
    {
        vm.OpenServers(); LayoutShot("7-servers", 1500);
        vm.OpenServer(services.Servers.All.First(s => s.Name == "Friends SMP")); // Paper: every tab, plugins too
        Pump(1500);
        var serverPage = (ServerDetailViewModel)vm.CurrentPage;
        foreach (var tab in serverPage.Tabs)
        {
            serverPage.SelectedTab = tab;
            LayoutShot("7-server-" + tab.Title.ToLowerInvariant(), 900);
        }
    }
    if (Want("1"))
    {
        vm.OpenHome(); Pump(1500);
        window.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "HomeScroller").Offset = new Vector(0, 700);
        LayoutShot("1b-home-lower", 800);
    }
    if (Want("8"))
    {
        vm.GoSettingsCommand.Execute(null); LayoutShot("8-settings", 1200);
        var layoutSettings = (SettingsViewModel)services.Dialogs.Current!;
        for (var i = 1; i < layoutSettings.Sections.Count; i++)
        {
            layoutSettings.SelectedSection = layoutSettings.Sections[i];
            LayoutShot($"8{(char)('a' + i)}-settings", 700);
        }
        vm.DismissDialogCommand.Execute(null);
        Pump(400);
    }
    // `--narrow`: Discover in a narrow window (the filters float over the results)
    if (Want("9"))
    {
        window.Width = 980; window.Height = 720;
        vm.OpenDiscover();
        Pump(2500);
        vm.Discover.ToggleFiltersCommand.Execute(null);
        LayoutShot("9-discover-narrow", 1500);
    }
    window.Close();
    return 0;
}

// `--style-cost [--cards]`: how many style instances each style puts on the controls in the window (Avalonia keeps
// one, with its class watchers, on every control of a style's type, whether the style applies or not).
if (args.Contains("--style-cost"))
{
    var linesOn = !args.Contains("--cards");
    services.Settings.Current.LinesLayout = linesOn;
    vm.IsLinesLayout = linesOn;
    window.Width = 1680; window.Height = 1016;
    vm.OpenHome();
    Pump(6000);
    var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance;
    var getStore = typeof(AvaloniaObject).GetMethod("GetValueStore", flags)!;
    System.Reflection.FieldInfo? framesField = null;
    System.Reflection.PropertyInfo? sourceProp = null;
    var bySelector = new Dictionary<string, int>();
    var byTarget = new Dictionary<string, int>();
    int controls = 0, instances = 0;
    foreach (var element in window.GetVisualDescendants().OfType<AvaloniaObject>().Prepend(window))
    {
        controls++;
        var store = getStore.Invoke(element, null)!;
        framesField ??= store.GetType().GetField("_frames", flags);
        if (framesField?.GetValue(store) is not System.Collections.IEnumerable frames) continue;
        foreach (var frame in frames)
        {
            if (frame.GetType().Name != "StyleInstance") continue;
            instances++;
            sourceProp ??= frame.GetType().GetProperty("Source", flags);
            var style = sourceProp?.GetValue(frame);
            var selector = (style as Avalonia.Styling.Style)?.Selector?.ToString() ?? style?.GetType().Name ?? "?";
            bySelector[selector] = bySelector.GetValueOrDefault(selector) + 1;
            var target = element.GetType().Name;
            byTarget[target] = byTarget.GetValueOrDefault(target) + 1;
        }
    }
    Console.WriteLine($"{(linesOn ? "lines" : "cards")}: {controls} controls in the window, {instances} style instances ({instances / (double)controls:F1} each), {bySelector.Count} styles");
    foreach (var (selector, n) in bySelector.OrderByDescending(p => p.Value).Take(45)) Console.WriteLine($"  {n,6}  {selector}");
    Console.WriteLine($"  Lines-only rules (Window.lines): {bySelector.Where(p => p.Key.Contains("Window.lines")).Sum(p => p.Value)}; Cards-only rules (Window:not(.lines)): {bySelector.Where(p => p.Key.Contains("Window:not(.lines)")).Sum(p => p.Value)}; theme (ControlTheme children): {bySelector.Where(p => p.Key.StartsWith("^")).Sum(p => p.Value)}");
    Console.WriteLine("  by control type:");
    foreach (var (type, n) in byTarget.OrderByDescending(p => p.Value).Take(12)) Console.WriteLine($"  {n,6}  {type}");
    window.Close();
    return 0;
}

// `--interactions`: the sidebar (a page opens on release; dragging moves it), the log keeping to its newest lines,
// right-clicking a row (no lasting highlight; how its menu fades in), the switch leaning after a dragged pointer, and
// Discover's toolbar and instance picker. In Lines, with motion on.
if (args.Contains("--interactions"))
{
    services.Settings.Current.LinesLayout = true;
    vm.IsLinesLayout = true;
    services.Settings.Current.ReduceMotion = false;
    Modal.UI.Controls.Motion.IsEnabled = true;
    window.Width = 1680; window.Height = 1016;
    Modal.UI.Controls.ContextMenus.Install(window);
    var fades = new List<string>();
    Avalonia.Visual.OpacityProperty.Changed.AddClassHandler<FlyoutPresenter>((_, e) => fades.Add($"{e.NewValue:0.##}"));
    Control.LoadedEvent.AddClassHandler<FlyoutPresenter>((_, _) => fades.Add("loaded"), Avalonia.Interactivity.RoutingStrategies.Direct);
    Point Center(Control c) => c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), window) ?? default;
    string PageName() => vm.CurrentPage.GetType().Name.Replace("ViewModel", "");
    var left = Avalonia.Input.MouseButton.Left;

    // ---- The sidebar
    vm.OpenHome();
    Pump(1500);
    var nav = window.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "NavList");
    var discoverAt = Center(nav.ContainerFromIndex(2)!);
    window.MouseMove(discoverAt);
    window.MouseDown(discoverAt, left);
    Pump(200);
    Console.WriteLine($"nav: pressed Discover, page {PageName()}");
    window.MouseUp(discoverAt, left);
    Pump(600);
    Console.WriteLine($"nav: let go, page {PageName()}");
    var skinsAt = Center(nav.ContainerFromIndex(3)!);
    window.MouseMove(skinsAt);
    window.MouseDown(skinsAt, left);
    window.MouseMove(new Point(skinsAt.X + 500, skinsAt.Y));
    window.MouseUp(new Point(skinsAt.X + 500, skinsAt.Y), left);
    Pump(400);
    Console.WriteLine($"nav: pressed Skins, let go off it, page {PageName()}");
    var shotsAt = Center(nav.ContainerFromIndex(4)!);
    var slot = nav.ContainerFromIndex(1)!.Bounds.Y - nav.ContainerFromIndex(0)!.Bounds.Y;
    window.MouseMove(shotsAt);
    window.MouseDown(shotsAt, left);
    for (var y = shotsAt.Y; y >= shotsAt.Y - slot * 3.6; y -= 8)
    {
        window.MouseMove(new Point(shotsAt.X, y));
        Pump(16);
    }
    Pump(250);
    Shot("interact-1-nav-dragging", 30);
    window.MouseUp(new Point(shotsAt.X, shotsAt.Y - slot * 3.6), left);
    Pump(500);
    Console.WriteLine($"nav: dragged Screenshots up, order {string.Join(", ", vm.NavItems.Select(n => n.Title))}; saved [{string.Join(",", services.Settings.Current.NavOrder)}]; page {PageName()}");
    Shot("interact-2-nav-moved", 200);

    // ---- The log
    var logged = services.InstanceStore.All.First();
    for (var i = 0; i < 300; i++) logged.AppendLog($"[12:{i / 60:00}:{i % 60:00}] [Render thread/INFO]: Loading line {i} of the game's output");
    Pump(300);
    vm.OpenInstance(logged);
    Pump(1200);
    var instancePage = (InstanceDetailViewModel)vm.CurrentPage;
    instancePage.SelectedTab = "Logs";
    Pump(1200);
    var logList = window.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "LogList" && l.IsEffectivelyVisible);
    var logView = (ScrollViewer)logList.Scroll!;
    string Where() => $"{logView.Offset.Y:F0} of {Math.Max(0, logView.Extent.Height - logView.Viewport.Height):F0}";
    Console.WriteLine($"log: opened at {Where()}");
    void More(int n) { for (var i = 0; i < n; i++) logged.AppendLog($"[13:00:{i:00}] [Server thread/WARN]: A newer line {i}"); Pump(400); }
    More(40);
    Console.WriteLine($"log: 40 more lines while at the bottom: {Where()}");
    logView.Offset = new Vector(0, logView.Offset.Y - 400);
    Pump(200);
    More(40);
    Console.WriteLine($"log: scrolled up 400, 40 more lines: {Where()}");
    logView.Offset = new Vector(0, logView.Extent.Height - logView.Viewport.Height);
    Pump(200);
    More(40);
    Console.WriteLine($"log: back at the bottom, 40 more lines: {Where()}");
    Shot("interact-3-log", 200);

    // ---- The switch leaning after the pointer (content tab: the mods' switches are on)
    instancePage.SelectedTab = "Content";
    Pump(1500);
    if (window.GetVisualDescendants().OfType<ToggleSwitch>().FirstOrDefault(t => t.IsEffectivelyVisible) is { } toggle)
    {
        var t = Center(toggle);
        window.MouseMove(t);
        window.MouseDown(t, left);
        window.MouseMove(new Point(t.X - 60, t.Y));
        Pump(120);
        Shot("interact-4a-switch-60", 30);
        window.MouseMove(new Point(t.X - 400, t.Y));
        Pump(120);
        Shot("interact-4b-switch-400", 30);
        window.MouseUp(new Point(t.X - 400, t.Y), left); // let go away from it: it stays as it was
        Pump(600);
        Console.WriteLine($"switch: let go 400 to the left of it, still on {toggle.IsChecked}; switch at {t.X:F0},{t.Y:F0}");
    }

    // ---- Right-clicking a row, twice
    vm.OpenDiscover();
    Pump(5000);
    var results = window.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "ResultsList");
    var row = results.ContainerFromIndex(1)!;
    var rowAt = Center(row);
    for (var round = 1; round <= 2; round++)
    {
        fades.Clear();
        window.MouseMove(rowAt);
        window.MouseDown(rowAt, Avalonia.Input.MouseButton.Right);
        window.MouseUp(rowAt, Avalonia.Input.MouseButton.Right);
        Pump(500);
        Console.WriteLine($"right-click {round}: menu fades [{string.Join(" ", fades)}]");
        if (round == 1) Shot("interact-5a-menu", 0);
        window.KeyPress(Avalonia.Input.Key.Escape, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Escape, null);
        Pump(400);
    }
    window.MouseDown(new Point(1000, 70), left); // a click on nothing closes the menu
    window.MouseUp(new Point(1000, 70), left);
    window.MouseMove(new Point(900, 990));
    Pump(500);
    Console.WriteLine($"after the menu: row selected {((ListBoxItem)row).IsSelected}");
    Shot("interact-5b-after-right-click", 100);

    // ---- The toolbar and the instance picker
    Shot("interact-6-toolbar", 100);
    if (window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "TargetButton") is { } picker)
    {
        var p = Center(picker);
        window.MouseMove(p);
        window.MouseDown(p, left);
        window.MouseUp(p, left);
        Pump(600);
        Shot("interact-7-picker", 0);
    }
    window.Close();
    return 0;
}

// `--context-reopen`: with one right-click menu open, a right-click somewhere else opens that place's menu.
if (args.Contains("--context-reopen"))
{
    Modal.UI.Controls.ContextMenus.Install(window); // as App does for the real window
    vm.OpenLibrary();
    Pump(2000);
    var cards = window.GetVisualDescendants().OfType<Modal.Views.Components.InstanceCard>().Where(c => c.IsEffectivelyVisible).Take(2).ToList();
    Control MenuOwner(Control card) => card.GetVisualDescendants().Prepend(card).OfType<Control>().First(c => c.ContextFlyout is not null);
    void RightClick(Control card)
    {
        var at = card.TranslatePoint(new Point(card.Bounds.Width * 0.4, card.Bounds.Height * 0.3), window) ?? default;
        window.MouseMove(at);
        window.MouseDown(at, Avalonia.Input.MouseButton.Right);
        window.MouseUp(at, Avalonia.Input.MouseButton.Right);
        Pump(300);
    }
    RightClick(cards[0]);
    Console.WriteLine($"first card's menu open: {MenuOwner(cards[0]).ContextFlyout?.IsOpen}");
    RightClick(cards[1]);
    Console.WriteLine($"after right-clicking the second card: first open {MenuOwner(cards[0]).ContextFlyout?.IsOpen}, second open {MenuOwner(cards[1]).ContextFlyout?.IsOpen}");
    Shot("context-reopen", 200);
    // A left click elsewhere only closes it (it doesn't also click what's under it).
    var empty = new Point(700, 700);
    window.MouseDown(empty, Avalonia.Input.MouseButton.Left);
    window.MouseUp(empty, Avalonia.Input.MouseButton.Left);
    Pump(300);
    Console.WriteLine($"after a left click elsewhere: second open {MenuOwner(cards[1]).ContextFlyout?.IsOpen}");
    window.Close();
    return 0;
}

// `--skins-page --accounts`: the Skins page filled in: a few library skins and some capes (made up: the sample
// account's sign-in isn't real, so its capes are added by hand).
// `--review-ui`: the screens changed together, in Lines + Dark and Cards + Light: letter icons, Home's hero without
// tags, the Content tab (its split Add button and menu, and the skeleton after a drop), Discover's header on Modpacks,
// the colour picker's tabs, and Settings' footer in German and Portuguese.
if (args.Contains("--review-ui"))
{
    services.Settings.Current.ReduceMotion = false;
    foreach (var each in services.InstanceStore.All)
    {
        each.Model.Config.Icon = null; // the default (letter) icons
        each.ReloadIcon();
    }
    Modal.Controls.InstanceIcons.InstanceIconArt.Current = Modal.Controls.InstanceIcons.InstanceIconStyle.Letter;
    foreach (var (layout, theme) in new[] { ("Lines", "Dark"), ("Cards", "Light") })
    {
        vm.OpenSettings(); Pump(600);
        var look = (SettingsViewModel)services.Dialogs.Current!;
        look.SelectedLayout = layout;
        look.SelectedTheme = theme;
        look.DismissCommand.Execute(null); Pump(500);
        var tag = $"{layout}-{theme}".ToLowerInvariant();

        vm.OpenHome(); Shot($"review-home-{tag}", 1500);
        vm.OpenLibrary(); Shot($"review-library-{tag}", 1500);
        var instance = services.InstanceStore.All.First(i => i.SupportsMods && Directory.Exists(i.Model.ModsDirectory)
                                                             && Directory.GetFiles(i.Model.ModsDirectory, "*.jar").Length > 0);
        vm.OpenInstance(instance); Shot($"review-content-{tag}", 1800);
        var addFrom = window.GetVisualDescendants().OfType<Button>().First(b => b.Name == "AddFromButton");
        addFrom.Flyout!.ShowAt(addFrom); Shot($"review-addfrom-{tag}", 700);
        addFrom.Flyout.Hide(); Pump(300);
        // A file dropped in: the skeleton while it's added and the list read, then the list with it first.
        var contentPage = (InstanceDetailViewModel)vm.CurrentPage!;
        var dropped = Path.Combine(Path.GetTempPath(), $"review-{tag}-" + Path.GetFileName(Directory.GetFiles(instance.Model.ModsDirectory, "*.jar")[0]));
        File.Copy(Directory.GetFiles(instance.Model.ModsDirectory, "*.jar")[0], dropped, true);
        _ = contentPage.AddContentFilesAsync(new[] { dropped });
        Shot($"review-drop-skeleton-{tag}", 200);
        Shot($"review-drop-done-{tag}", 1600);

        vm.OpenDiscover(null, ContentType.Modpack); Shot($"review-discover-modpacks-{tag}", 2200);

        vm.OpenSkins(); Pump(1500);
        ((SkinsViewModel)vm.CurrentPage!).CreateNewCommand.Execute(null); Pump(1800);
        var colour = window.GetVisualDescendants().OfType<Button>().First(b => ToolTip.GetTip(b) is "Colour" or "Color");
        colour.Flyout!.ShowAt(colour); Shot($"review-colour-{tag}", 900);
        if (args.Contains("--probe"))
        {
            var view = ((Control)((Flyout)colour.Flyout).Content!).GetVisualDescendants().OfType<ColorView>().First();

            foreach (var v in view.GetVisualDescendants().OfType<Control>().Where(c => c is Border or TabItem or TabControl or Panel))
            {
                var depth = v.GetVisualAncestors().TakeWhile(a => a != view).Count();
                var bg = v switch { Border b => b.Background?.ToString(), Panel p => p.Background?.ToString(), Avalonia.Controls.Primitives.TemplatedControl t => t.Background?.ToString(), _ => null };
                Console.WriteLine($"{new string(' ', depth)}{v.GetType().Name} #{v.Name} tp={v.TemplatedParent?.GetType().Name} bg={bg} vis={v.IsVisible} {v.Bounds}");
            }
        }
        colour.Flyout.Hide(); Pump(300);
    }
    vm.OpenSettings(); Pump(600);
    var languages = (SettingsViewModel)services.Dialogs.Current!;
    foreach (var code in new[] { "de-DE", "pt-PT" })
    {
        languages.PickLanguageCommand.Execute(languages.Languages.First(l => l.Code == code));
        Shot($"review-settings-{code}", 1200);
    }
    languages.PickLanguageCommand.Execute(languages.Languages.First(l => l.Code == "en-US"));
    Pump(400);
    return 0;
}

// `--look`: an instance's icon and banner in its Settings, in Lines + Dark and Cards + Light: as it starts (the default
// icon, no banner), with a picture and a banner, hovered, with a picture dragged over, in a narrow window, and the
// banner editor.
if (args.Contains("--look"))
{
    services.Settings.Current.ReduceMotion = false;
    Modal.UI.Controls.Motion.IsEnabled = true;
    string Picture(string name, int width, int height, bool square)
    {
        // A made-up landscape (sky, two rows of hills, a sun), so the scrim and the words over it are seen on a picture
        using var surface = SkiaSharp.SKSurface.Create(new SkiaSharp.SKImageInfo(width, height));
        var c = surface.Canvas;
        using (var sky = new SkiaSharp.SKPaint { Shader = SkiaSharp.SKShader.CreateLinearGradient(new(0, 0), new(0, height),
                   new[] { SkiaSharp.SKColor.Parse("#5E9BD6"), SkiaSharp.SKColor.Parse("#F2C98A") }, SkiaSharp.SKShaderTileMode.Clamp) })
            c.DrawRect(0, 0, width, height, sky);
        using (var sun = new SkiaSharp.SKPaint { Color = SkiaSharp.SKColor.Parse("#FFF1C4"), IsAntialias = true })
            c.DrawCircle(width * (square ? 0.68f : 0.78f), height * 0.42f, height * 0.16f, sun);
        foreach (var (colour, top, wave) in new[] { ("#5F7F57", 0.55f, 0.09f), ("#36573A", 0.72f, 0.07f) })
        {
            using var path = new SkiaSharp.SKPath();
            path.MoveTo(0, height);
            for (var x = 0; x <= width; x += 8)
                path.LineTo(x, height * (top + wave * MathF.Sin(x / (float)width * (square ? 5f : 13f) + top * 9)));
            path.LineTo(width, height);
            path.Close();
            using var paint = new SkiaSharp.SKPaint { Color = SkiaSharp.SKColor.Parse(colour), IsAntialias = true };
            c.DrawPath(path, paint);
        }
        var file = Path.Combine(sandbox, name + ".png");
        using (var image = surface.Snapshot())
        using (var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100))
            File.WriteAllBytes(file, data.ToArray());
        return file;
    }
    var iconFile = Picture("look-icon", 256, 256, square: true);
    var bannerFile = Picture("look-banner", 1800, 300, square: false);

    var instance = services.InstanceStore.All[0];
    instance.Model.Config.Icon = null;
    instance.Model.ClearIconImage();
    instance.Model.ClearBanner();
    services.Instances.Save(instance.Model);
    instance.ReloadIcon();
    _ = instance.LoadBannerAsync();
    void Hover(string target)
    {
        var control = window.GetVisualDescendants().OfType<Button>().First(b => b.Name == target && b.IsEffectivelyVisible);
        window.MouseMove(control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window) ?? default);
    }
    void Wait(Task task) { while (!task.IsCompleted) Pump(50); }
    void Away() => window.MouseMove(new Point(4, window.Bounds.Height - 4));

    foreach (var (layout, theme) in new[] { ("Lines", "Dark"), ("Cards", "Light") })
    {
        vm.OpenSettings(); Pump(600);
        var look = (SettingsViewModel)services.Dialogs.Current!;
        look.SelectedLayout = layout;
        look.SelectedTheme = theme;
        look.DismissCommand.Execute(null); Pump(500);
        var tag = $"{layout}-{theme}".ToLowerInvariant();

        instance.Model.ClearIconImage();
        instance.Model.ClearBanner();
        services.Instances.Save(instance.Model);
        instance.ReloadIcon();
        Wait(instance.LoadBannerAsync());
        vm.OpenInstance(instance);
        var page = (InstanceDetailViewModel)vm.CurrentPage!;
        page.SelectedTab = "Settings";
        Away();
        Shot($"look-1-default-{tag}", 1500);
        Hover("BannerTarget"); Shot($"look-2-empty-hover-{tag}", 500);

        Wait(page.DropIconAsync(iconFile));
        instance.Model.SetBanner(CopyAsBanner(instance, bannerFile));
        services.Instances.Save(instance.Model);
        Wait(instance.LoadBannerAsync());
        Away(); Shot($"look-3-own-{tag}", 1200);
        Console.WriteLine($"{tag}: custom icon {instance.HasCustomIcon}, own banner {instance.HasOwnBanner}, tip '{instance.BannerTip}'");
        Hover("IconTarget"); Shot($"look-4-icon-hover-{tag}", 500);
        Hover("BannerTarget"); Shot($"look-5-banner-hover-{tag}", 500);
        Away();
        page.IsBannerDropTarget = true; Shot($"look-6-drop-{tag}", 500);
        page.IsBannerDropTarget = false;

        window.Width = 860; Shot($"look-7-narrow-{tag}", 900);
        window.Width = 1200; Pump(500);

        instance.Model.Config.Icon = "Pickaxe"; // as a module sets one
        page.UseDefaultIconCommand.Execute(null);
        Console.WriteLine($"{tag}: after Use default icon: picture {instance.HasIconImage}, icon {instance.Model.Config.Icon ?? "none"}");
        Wait(page.RemoveBannerCommand.ExecuteAsync(null));
        Console.WriteLine($"{tag}: after Remove banner: banner {instance.Banner ?? "none"}");
        Shot($"look-8-reset-{tag}", 900);

        _ = InstanceBannerViewModel.ShowAsync(services, instance, bannerFile);
        Shot($"look-9-dialog-{tag}", 1500);
        ((InstanceBannerViewModel)services.Dialogs.Current!).CancelCommand.Execute(null);
        Pump(500);
    }
    // In German (the longest words), as it starts and with a picture and a banner
    vm.OpenSettings(); Pump(600);
    var languages = (SettingsViewModel)services.Dialogs.Current!;
    languages.PickLanguageCommand.Execute(languages.Languages.First(l => l.Code == "de-DE"));
    languages.DismissCommand.Execute(null); Pump(500);
    vm.OpenInstance(instance);
    ((InstanceDetailViewModel)vm.CurrentPage!).SelectedTab = "Settings";
    Away(); Shot("look-10-german-empty", 1500);
    Wait(((InstanceDetailViewModel)vm.CurrentPage!).DropIconAsync(iconFile));
    instance.Model.SetBanner(CopyAsBanner(instance, bannerFile));
    services.Instances.Save(instance.Model);
    Wait(instance.LoadBannerAsync());
    Shot("look-11-german-own", 1200);
    return 0;

    static string CopyAsBanner(Modal.ViewModels.InstanceViewModel instance, string file)
    {
        var path = instance.Model.NewBannerPath();
        File.Copy(file, path, true);
        return path;
    }
}

if (args.Contains("--skins-page"))
{
    services.Settings.Current.ReduceMotion = false; // the test profile has it on; this is about the motion
    Modal.UI.Controls.Motion.IsEnabled = true;
    foreach (var (name, model) in new[] { ("Explorer", SkinModel.Classic), ("Builder", SkinModel.Slim), ("Miner", SkinModel.Classic),
                 ("Farmer", SkinModel.Slim), ("Archer", SkinModel.Classic) })
    {
        using var doc = SkinDocument.CreateStarter(model);
        services.Skins.Add(doc.ToPng(), name, model);
    }
    vm.OpenSkins();
    Pump(2500);
    var page = (SkinsViewModel)vm.CurrentPage;
    var syncing = typeof(SkinsViewModel).GetField("_syncing", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
    Avalonia.Media.Imaging.Bitmap Cape(string colour, string trim)
    {
        // Like a real cape texture: the outside at (1,1) 10×16 with a pattern and some shading, the rest darker.
        var main = Avalonia.Media.Color.Parse(colour);
        var accent = Avalonia.Media.Color.Parse(trim);
        var pixels = new uint[64 * 32];
        var noise = new Random(colour.GetHashCode());
        for (var y = 0; y < 32; y++)
            for (var x = 0; x < 64; x++)
            {
                var c = main;
                var outside = x is >= 1 and < 11 && y is >= 1 and < 17;
                if (outside && (y - 1 < 3 || (x - 1 is >= 3 and < 7 && y - 1 is >= 6 and < 10))) c = accent;
                var k = (outside ? 0.85 : 0.6) + noise.NextDouble() * 0.25;
                pixels[y * 64 + x] = 0xFF000000u | ((uint)Math.Min(255, c.R * k) << 16) | ((uint)Math.Min(255, c.G * k) << 8) | (uint)Math.Min(255, c.B * k);
            }
        using var doc = SkinDocument.FromPixels(new uint[64 * 64], SkinModel.Classic); // only for its PNG writer's sake
        var bmp = new Avalonia.Media.Imaging.WriteableBitmap(new PixelSize(64, 32), new Vector(96, 96), Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul);
        using (var fb = bmp.Lock())
            System.Runtime.InteropServices.Marshal.Copy(pixels.Select(p => (int)p).ToArray(), 0, fb.Address, pixels.Length);
        return bmp;
    }
    syncing.SetValue(page, true);
    page.Capes.Clear();
    page.Capes.Add(new CapeItemViewModel(null));
    foreach (var (name, colour, trim) in new[] { ("Migrator", "#7A4E2D", "#D9B26F"), ("Pan", "#3D8B47", "#E8E8E8"), ("Common", "#2B6CB0", "#F6E05E"), ("Purple Heart", "#6B46C1", "#F687B3") })
        page.Capes.Add(new CapeItemViewModel(new ProfileCape(name, name, "", name == "Pan")) { Texture = Cape(colour, trim) });
    page.SelectedCape = page.Capes[2];
    page.HasCapes = true;
    syncing.SetValue(page, false);
    page.Selected = page.Items.Skip(1).FirstOrDefault();
    page.ActiveCapeTexture = page.Capes[2].Texture;
    if (args.Contains("--cape-busy"))
    {
        // While a cape is being put on, the capes wait (no clicks): they should look just as they do otherwise.
        Pump(1500);
        var capeList = window.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "CapeList");
        var at = capeList.TranslatePoint(default, window) ?? default;
        void CapeShot(string name)
        {
            Shot(name, 600);
            Console.WriteLine($"  capes at {at.X:0},{at.Y:0} {capeList.Bounds.Width:0}x{capeList.Bounds.Height:0}");
        }
        CapeShot("cape-idle");
        page.IsBusy = true;
        CapeShot("cape-busy");
        Console.WriteLine($"busy: list enabled {capeList.IsEnabled}, hit-testable {capeList.IsHitTestVisible}, opacity {capeList.ContainerFromIndex(1)?.Opacity}");
        page.IsBusy = false;
        window.Close();
        return 0;
    }
    if (args.Contains("--wear-if"))
    {
        Pump(1500);
        void RightClickOn(Control target, string shot)
        {
            var at = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height * 0.4), window) ?? default;
            window.MouseMove(at);
            window.MouseDown(at, Avalonia.Input.MouseButton.Right);
            window.MouseUp(at, Avalonia.Input.MouseButton.Right);
            Shot(shot, 500);
            window.MouseDown(new Point(300, 40), Avalonia.Input.MouseButton.Left);
            window.MouseUp(new Point(300, 40), Avalonia.Input.MouseButton.Left);
            Pump(300);
        }
        var skinCard = window.GetVisualDescendants().OfType<Modal.Controls.SkinViewer3D>().Where(v => !v.IsInteractive && v.IsEffectivelyVisible).ElementAt(1);
        RightClickOn(skinCard, "wearif-1-skin-menu");
        var capeTile = window.GetVisualDescendants().OfType<Modal.Controls.CapeViewer3D>().First(v => v.IsEffectivelyVisible);
        RightClickOn(capeTile, "wearif-2-cape-menu");

        var entry = services.Skins.Entries[0];
        _ = Modal.ViewModels.Dialogs.WearIfViewModel.ShowForSkinAsync(services, entry);
        Shot("wearif-3-empty", 800);
        var dialog = (Modal.ViewModels.Dialogs.WearIfViewModel)services.Dialogs.Current!;
        dialog.NewRuleCommand.Execute(null);
        dialog.UsePresetCommand.Execute("christmas");
        dialog.AddConditionCommand.Execute(null);
        var second = dialog.Conditions[^1];
        second.Kind = Modal.ViewModels.Dialogs.WearConditionViewModel.Kinds.First(k => k.Value == WearConditionKind.Instance);
        second.Instance = dialog.Instances.First();
        dialog.MatchMode = dialog.MatchModes[1]; // any
        Shot("wearif-4-editing", 800);
        dialog.SaveCommand.Execute(null);
        Shot("wearif-5-saved", 600);
        Console.WriteLine($"rules for {entry.Name}: {services.WearRules.For(WearTarget.Skin, entry.Id).Count()}; problem '{dialog.Problem}'");
        dialog.DoneCommand.Execute(null);
        Pump(400);
        Console.WriteLine($"badge on its card: {page.Items.First(i => i.Entry?.Id == entry.Id).HasRules}");
        Shot("wearif-6-badge", 600);

        // The rule decides at Play: Christmas time, any instance; or the chosen instance, any day.
        var someInstance = services.InstanceStore.All.Last();
        var savedIds = services.WearRules.Rules[0].Conditions.Select(c => $"{c.Kind}:{c.InstanceId ?? "-"}");
        Console.WriteLine("saved conditions: " + string.Join(", ", savedIds));
        var chosen = services.InstanceStore.All.FirstOrDefault(i => services.WearRules.Rules[0].Conditions.Any(c => c.Kind == WearConditionKind.Instance && c.InstanceId == i.Id)) ?? someInstance;
        WearRule? Pick(InstanceViewModel inst, DateTime when) =>
            services.WearRules.Pick(WearTarget.Skin, new WearContext("", inst.Id, inst.GameVersion, inst.Loader, null, false, when), r => services.Skins.Entries.Any(e => e.Id == r.ItemId));
        Console.WriteLine($"Dec 10 on {someInstance.Name}: {(Pick(someInstance, new DateTime(2026, 12, 10)) is { } r1 ? "wears " + r1.ItemName : "nothing")}");
        Console.WriteLine($"Oct 23 on {someInstance.Name}: {(Pick(someInstance, new DateTime(2026, 10, 23)) is { } r2 ? "wears " + r2.ItemName : "nothing")}");
        Console.WriteLine($"Oct 23 on {chosen.Name}: {(Pick(chosen, new DateTime(2026, 10, 23)) is { } r3 ? "wears " + r3.ItemName : "nothing")}");
        Console.WriteLine("summary: " + services.Wear.Describe(services.WearRules.Rules[0]));
        window.Close();
        return 0;
    }
    if (args.Contains("--turntable"))
    {
        // The figure with its cape from every side, level and from above, to find where the cape shows through.
        Pump(1500);
        var turnViewer = window.GetVisualDescendants().OfType<Modal.Controls.SkinViewer3D>().First(v => v.IsInteractive && v.IsEffectivelyVisible);
        var bf = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var yawField = typeof(Modal.Controls.SkinViewer3D).GetField("_yaw", bf)!;
        var pitchField = typeof(Modal.Controls.SkinViewer3D).GetField("_pitch", bf)!;
        var area = new Rect(turnViewer.TranslatePoint(default, window) ?? default, turnViewer.Bounds.Size);
        var yaws = args.Contains("--sides") ? new[] { 62.0, 92, 122, 152, 212, 242, 272 } : Enumerable.Range(0, 12).Select(i => -28.0 + i * 30).ToArray();
        var cols = yaws.Length;
        var big = args.Contains("--sides") ? 1.0 : 0.5;
        using var sheet = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize((int)(area.Width * cols * big), (int)(area.Height * 2 * big)));
        using (var sctx = sheet.CreateDrawingContext())
        {
            var row = 0;
            foreach (var pitch in new[] { 12.0, 38.0 })
            {
                for (var i = 0; i < cols; i++)
                {
                    yawField.SetValue(turnViewer, yaws[i]);
                    pitchField.SetValue(turnViewer, pitch);
                    turnViewer.InvalidateVisual();
                    Pump(60);
#pragma warning disable CS0618
                    using var f = window.CaptureRenderedFrame()!;
#pragma warning restore CS0618
                    var cell = new Rect(i * area.Width * big, row * area.Height * big, area.Width * big, area.Height * big);
                    sctx.DrawImage(f, area, cell);
                }
                row++;
            }
        }
        sheet.Save(Path.Combine(output, "turntable.png"));
        Console.WriteLine("saved turntable");
        window.Close();
        return 0;
    }
    Shot("skins-page", 1500);
    Shot("skins-page-later", 700); // the capes and the figure have moved on

    // The preview with its cape, from above (as in the report of the cape showing through), front and back.
    var viewer = window.GetVisualDescendants().OfType<Modal.Controls.SkinViewer3D>().First(v => v.IsInteractive && v.IsEffectivelyVisible);
    Rect PreviewArea() => new Rect(viewer.TranslatePoint(default, window) ?? default, viewer.Bounds.Size);
    void ShotOf(string name, Rect area)
    {
        Pump(400);
#pragma warning disable CS0618
        using var frame = window.CaptureRenderedFrame()!;
        using var crop = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize((int)area.Width, (int)area.Height));
        using (var ctx = crop.CreateDrawingContext()) ctx.DrawImage(frame, area, new Rect(area.Size));
        crop.Save(Path.Combine(output, name + ".png"));
#pragma warning restore CS0618
        Console.WriteLine("saved " + name);
    }
    viewer.TiltBy(28);
    ShotOf("cape-from-above-front", PreviewArea());
    viewer.TurnBy(150);
    Pump(700);
    ShotOf("cape-from-above-back", PreviewArea());
    viewer.TurnBy(-150);
    viewer.TiltBy(-28);
    Pump(700);
    // Zoom with the wheel (three notches in), at the middle.
    var mid = viewer.TranslatePoint(new Point(viewer.Bounds.Width / 2, viewer.Bounds.Height / 3), window) ?? default;
    window.MouseMove(mid);
    for (var i = 0; i < 3; i++) window.MouseWheel(mid, new Vector(0, 1));
    ShotOf("preview-zoomed", PreviewArea());

    // A dropdown, caught opening (the Add menu) and open.
    vm.OpenSkins();
    var add = window.GetVisualDescendants().OfType<Button>().First(b => b.IsEffectivelyVisible && b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Add"));
    var addAt = add.TranslatePoint(new Point(add.Bounds.Width / 2, add.Bounds.Height / 2), window) ?? default;
    window.MouseMove(addAt);
    Pump(200);
    window.MouseDown(addAt, Avalonia.Input.MouseButton.Left);
    Pump(60); // partway through its fade
#pragma warning disable CS0618
    window.CaptureRenderedFrame()?.Save(Path.Combine(output, "menu-opening.png"));
#pragma warning restore CS0618
    window.MouseUp(addAt, Avalonia.Input.MouseButton.Left);
    Shot("menu-open", 400);
    window.Close();
    return 0;
}

// `--headers`: the page headers (no subtitle except on Home) and the Skins page's Add menu.
if (args.Contains("--headers"))
{
    vm.OpenLibrary(); Shot("headers-1-instances", 1800);
    vm.SelectedNav = vm.NavItems.First(n => n.Title == "Screenshots"); Shot("headers-2-screenshots", 1800);
    vm.OpenServers(); Shot("headers-3-servers", 1800);
    vm.OpenSkins(); Pump(1800);
    var add = window.GetVisualDescendants().OfType<Button>().First(b => b.IsEffectivelyVisible && b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Add"));
    var at = add.TranslatePoint(new Point(add.Bounds.Width / 2, add.Bounds.Height / 2), window) ?? default;
    window.MouseMove(at);
    window.MouseDown(at, Avalonia.Input.MouseButton.Left);
    Pump(100);
    Console.WriteLine($"menu open while the button is still held down: {add.Flyout?.IsOpen}");
    window.MouseUp(at, Avalonia.Input.MouseButton.Left);
    Pump(100);
    Console.WriteLine($"still open after letting go: {add.Flyout?.IsOpen}");
    window.MouseDown(at, Avalonia.Input.MouseButton.Left);
    window.MouseUp(at, Avalonia.Input.MouseButton.Left);
    Pump(300);
    Console.WriteLine($"pressing the button again closes it: {add.Flyout?.IsOpen == false}");
    window.MouseDown(at, Avalonia.Input.MouseButton.Left);
    window.MouseUp(at, Avalonia.Input.MouseButton.Left);
    Shot("headers-4-skins-add", 600);
    window.Close();
    return 0;
}

// `--skin-model --accounts`: the Classic/Slim switch on the skin being worn (with a sample account, whose sign-in
// isn't real, so the upload fails and the switch should go back).
if (args.Contains("--skin-model"))
{
    vm.OpenSkins();
    Pump(2500);
    var skins = (SkinsViewModel)vm.CurrentPage;
    skins.Selected = skins.Items.FirstOrDefault(i => i.IsCurrent);
    Pump(400);
    Console.WriteLine($"current skin selected: {skins.Selected?.Name}, model {skins.Selected?.ModelText}, switch enabled {skins.CanChangeModel}");
    Shot("skin-model-1", 300);
    var other = skins.SelectedModel == "Slim" ? "Classic" : "Slim";
    skins.SelectedModel = other;
    Pump(50);
    Console.WriteLine($"picked {other}: preview now {skins.Selected?.ModelText}, busy {skins.IsBusy} ('{skins.BusyText}'), switch enabled while busy {skins.CanChangeModel}");
    for (var i = 0; i < 60 && skins.IsBusy; i++) Pump(250);
    Pump(300);
    Console.WriteLine($"skin not loaded: model {skins.Selected?.ModelText}, switch shows {skins.SelectedModel}; toasts: {string.Join(" | ", services.Toasts.Items.Select(t => t.Title))}");
    // As if the skin had loaded: now it's the upload that fails (the sample account's sign-in isn't real).
    typeof(SkinsViewModel).GetField("_currentSkinUrl", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
        .SetValue(skins, "https://textures.minecraft.net/texture/1a4af718455d4aab528e7a61f86fa25e6a369d1768dcb13f7df319a713eb810b");
    skins.SelectedModel = other;
    Pump(50);
    Console.WriteLine($"picked {other} again: preview now {skins.Selected?.ModelText}, busy {skins.IsBusy} ('{skins.BusyText}'), switch enabled while busy {skins.CanChangeModel}");
    Shot("skin-model-2-busy", 100);
    for (var i = 0; i < 80 && skins.IsBusy; i++) Pump(250);
    Pump(300);
    Console.WriteLine($"after the upload failed: model {skins.Selected?.ModelText}, switch shows {skins.SelectedModel}, enabled {skins.CanChangeModel}; toasts: {string.Join(" | ", services.Toasts.Items.Select(t => t.Title))}");
    Shot("skin-model-3-after", 300);
    window.Close();
    return 0;
}

// `--usage-log`: a short session with the usage log on, then the log it wrote.
if (args.Contains("--usage-log"))
{
    UsageLog.Start(services.Paths.Logs, true, () => vm.UsageWhere);
    UsageLog.Watch(window);
    void ClickAt(Point p)
    {
        window.MouseMove(p);
        Pump(80);
        window.MouseDown(p, Avalonia.Input.MouseButton.Left);
        window.MouseUp(p, Avalonia.Input.MouseButton.Left);
        Pump(250);
    }
    Point Middle(Control c) => c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), window) ?? default;

    vm.OpenHome();
    Pump(1500);
    // The sidebar's Discover, a tab there, and a search.
    ClickAt(Middle(window.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "Discover" && t.IsEffectivelyVisible)));
    Pump(1500);
    ClickAt(Middle(window.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "Shaders" && t.IsEffectivelyVisible)));
    Pump(1500);
    var search = window.GetVisualDescendants().OfType<TextBox>().First(t => t.IsEffectivelyVisible);
    ClickAt(Middle(search));
    search.Text = "complementary";
    Pump(1500);
    // A click on a heading (does nothing), then three quick clicks on it.
    var heading = window.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "Discover" && t.FontSize > 20 && t.IsEffectivelyVisible);
    ClickAt(Middle(heading));
    for (var i = 0; i < 3; i++)
    {
        window.MouseDown(Middle(heading), Avalonia.Input.MouseButton.Left);
        window.MouseUp(Middle(heading), Avalonia.Input.MouseButton.Left);
        Pump(60);
    }
    // A dialog: a stray click right away, then Escape.
    _ = ConfirmViewModel.ShowAsync(services, "Delete it?", "A test dialog.", "Delete", danger: true);
    Pump(150);
    ClickAt(new Point(60, 700));
    window.KeyPress(Avalonia.Input.Key.Escape, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Escape, null);
    window.KeyRelease(Avalonia.Input.Key.Escape, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Escape, null);
    Pump(400);
    services.Toasts.Warning("Close the game first", "Survival Plus is running.");
    vm.GoSettingsCommand.Execute(null);
    Pump(800);
    UsageLog.Flush();
    var file = Directory.GetFiles(Path.Combine(services.Paths.Logs, "usage")).Single();
    Console.WriteLine("---- " + Path.GetFileName(file));
    foreach (var line in File.ReadAllLines(file)) Console.WriteLine(line);
    window.Close();
    return 0;
}

// `--controls`: check boxes and switches in every state (both themes), and filmstrips of a click, magnified, to judge
// the animations frame by frame. Also: a double tap in Signal Tower, and a stray click around a dialog that just opened.
if (args.Contains("--controls"))
{
    var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
    services.Settings.Current.ReduceMotion = false;
    Modal.UI.Controls.Motion.IsEnabled = true;

    Window Gallery(out CheckBox[] boxes, out ToggleSwitch[] switches)
    {
        var w = new Window { Width = 560, Height = 300 };
        w[!Window.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("ModalSurfaceBrush");
        boxes = new[]
        {
            new CheckBox { Content = "Unchecked", IsChecked = false },
            new CheckBox { Content = "Checked", IsChecked = true },
            new CheckBox { Content = "Indeterminate", IsChecked = null, IsThreeState = true },
            new CheckBox { Content = "Disabled", IsChecked = true, IsEnabled = false },
        };
        switches = new[]
        {
            new ToggleSwitch { IsChecked = false },
            new ToggleSwitch { IsChecked = true },
            new ToggleSwitch { IsChecked = true, IsEnabled = false },
        };
        var left = new StackPanel { Spacing = 6, Margin = new Thickness(32, 28) };
        foreach (var b in boxes) left.Children.Add(b);
        var right = new StackPanel { Spacing = 18, Margin = new Thickness(32, 34) };
        foreach (var s in switches) right.Children.Add(s);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
        grid.Children.Add(left);
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        w.Content = grid;
        w.Show();
        return w;
    }

    void SaveFrame(Window w, string name)
    {
        Pump(80);
#pragma warning disable CS0618
        w.CaptureRenderedFrame()?.Save(Path.Combine(output, name + ".png"));
#pragma warning restore CS0618
        Console.WriteLine("saved " + name);
    }

    // Clicks a control and records the frames that follow, magnified, side by side.
    void Film(Window w, Control target, Rect area, string name, int frames = 16, int stepMs = 35, bool press = true)
    {
        var at = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), w) ?? default;
        w.MouseMove(at);
        Pump(250); // hovered first, like a real pointer
        const int zoom = 4;
        var cell = new PixelSize((int)area.Width * zoom, (int)area.Height * zoom);
        using var strip = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(cell.Width * frames, cell.Height));
        var shots = new List<Avalonia.Media.Imaging.Bitmap>();
#pragma warning disable CS0618
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var times = new List<string>();
        var glyphControl = target.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c is Modal.UI.Controls.CheckGlyph or Modal.UI.Controls.SwitchGlyph);
        var pressedProp = glyphControl?.GetType().GetProperty("IsPressed");
        if (press) w.MouseDown(at, Avalonia.Input.MouseButton.Left);
        for (var i = 0; i < frames; i++)
        {
            if (press && i == 3) w.MouseUp(at, Avalonia.Input.MouseButton.Left); // held for a moment, then let go
            shots.Add(w.CaptureRenderedFrame()!);
            times.Add($"{clock.ElapsedMilliseconds}{(pressedProp?.GetValue(glyphControl) is true ? "p" : "")}");
            Pump(stepMs);
        }
        Console.WriteLine($"  {name} frame times (ms, p = pressed): {string.Join(" ", times)}");
#pragma warning restore CS0618
        using (var ctx = strip.CreateDrawingContext())
        {
            for (var i = 0; i < shots.Count; i++)
                using (ctx.PushRenderOptions(new Avalonia.Media.RenderOptions { BitmapInterpolationMode = Avalonia.Media.Imaging.BitmapInterpolationMode.None }))
                    ctx.DrawImage(shots[i], area, new Rect(i * cell.Width, 0, cell.Width, cell.Height));
        }
        strip.Save(Path.Combine(output, name + ".png"));
        Console.WriteLine($"saved {name} ({frames} frames, {stepMs} ms apart)");
    }

    Rect AreaOf(Window w, Control c, double pad) =>
        new Rect(c.TranslatePoint(default, w) ?? default, c.Bounds.Size).Inflate(pad);

    foreach (var theme in new[] { "dark", "light" })
    {
        services.Settings.Current.Theme = theme == "dark" ? ThemePreference.Dark : ThemePreference.Light;
        ThemeService.Apply(services.Settings.Current.Theme);
        var g = Gallery(out var boxes, out var toggles);
        Pump(500);
        SaveFrame(g, $"controls-{theme}");
        var glyph = boxes[0].GetVisualDescendants().OfType<Modal.UI.Controls.CheckGlyph>().First();
        Film(g, boxes[0], AreaOf(g, glyph, 8), $"controls-{theme}-check");
        Pump(600);
        Film(g, boxes[0], AreaOf(g, glyph, 8), $"controls-{theme}-uncheck", frames: 10);
        Console.WriteLine($"check box toggled twice: {boxes[0].IsChecked}");
        var knob = toggles[0].GetVisualDescendants().OfType<Modal.UI.Controls.SwitchGlyph>().First();
        Film(g, toggles[0], AreaOf(g, knob, 8), $"controls-{theme}-switch-on");
        Pump(600);
        Film(g, toggles[0], AreaOf(g, knob, 8), $"controls-{theme}-switch-off", frames: 12);
        Console.WriteLine($"switch toggled twice: {toggles[0].IsChecked}");
        // Keyboard: Space on a focused check box (focus ring, and the pop without a press).
        boxes[0].Focus(Avalonia.Input.NavigationMethod.Tab);
        g.KeyPress(Avalonia.Input.Key.Space, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Space, " ");
        g.KeyRelease(Avalonia.Input.Key.Space, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Space, " ");
        Pump(700);
        Console.WriteLine($"Space on a focused check box: {boxes[0].IsChecked}");
        SaveFrame(g, $"controls-{theme}-focus");
        g.Close();
    }
    services.Settings.Current.Theme = ThemePreference.Dark;
    ThemeService.Apply(services.Settings.Current.Theme);

    // Signal Tower: two taps 50 ms apart drop one block.
    var tower = new Modal.Controls.SignalTower { Width = 700, Height = 500 };
    var towerWindow = new Window { Width = 700, Height = 500, Content = tower };
    towerWindow.Show();
    Pump(300);
    var act = typeof(Modal.Controls.SignalTower).GetMethod("Act", flags)!;
    act.Invoke(tower, null); // start
    Pump(400);
    var before = tower.Score;
    var moverField = typeof(Modal.Controls.SignalTower).GetField("_moverCenter", flags)!;
    var widthField = typeof(Modal.Controls.SignalTower).GetField("_moverWidth", flags)!;
    // Wait for the block to be over the tower, then double tap.
    for (var i = 0; i < 400 && Math.Abs((double)moverField.GetValue(tower)! - 0) > 6; i++) Pump(4);
    act.Invoke(tower, null);
    Pump(50);
    act.Invoke(tower, null);
    Pump(100);
    Console.WriteLine($"double tap: score {before} -> {tower.Score} (one block), still playing {tower.IsPlaying}");
    Pump(200);
    for (var i = 0; i < 400 && Math.Abs((double)moverField.GetValue(tower)! - 0) > 6; i++) Pump(4);
    act.Invoke(tower, null);
    Pump(100);
    Console.WriteLine($"a tap after 150 ms counts: score {tower.Score}");
    towerWindow.Close();

    // The switches where they live: Settings.
    vm.GoSettingsCommand.Execute(null);
    Shot("controls-settings", 1500);
    vm.DismissDialogCommand.Execute(null);
    Pump(500);

    // A dialog that just appeared: one stray click outside is ignored, a second one closes it; later, one is enough.
    vm.OpenHome();
    Pump(800);
    var scrimAt = new Point(60, 700);
    _ = ConfirmViewModel.ShowAsync(services, "Test", "A dialog that just appeared.", "OK");
    Pump(120);
    window.MouseDown(scrimAt, Avalonia.Input.MouseButton.Left);
    window.MouseUp(scrimAt, Avalonia.Input.MouseButton.Left);
    Pump(100);
    Console.WriteLine($"stray click at 220 ms: still open {vm.IsDialogOpen}");
    window.MouseDown(scrimAt, Avalonia.Input.MouseButton.Left);
    window.MouseUp(scrimAt, Avalonia.Input.MouseButton.Left);
    Pump(300);
    Console.WriteLine($"second click: closed {!vm.IsDialogOpen}");
    _ = ConfirmViewModel.ShowAsync(services, "Test", "Open for a while.", "OK");
    Pump(800);
    window.MouseDown(scrimAt, Avalonia.Input.MouseButton.Left);
    window.MouseUp(scrimAt, Avalonia.Input.MouseButton.Left);
    Pump(300);
    Console.WriteLine($"one click after 800 ms: closed {!vm.IsDialogOpen}");
    window.Close();
    return 0;
}

// `--offline`: Discover without internet (faked: every request goes to a proxy that isn't there) shows Signal Tower;
// a few rounds of it; and the connection coming back, both between rounds (loads by itself) and during one (offered).
// `--files`: an instance's Files tab: the game folder, a YAML config shown as settings and changed (only the changed
// values may differ in the saved file), its text view, and a JSON file as text. Also YAML edge cases checked headlessly.
if (args.Contains("--files"))
{
    // Edge cases: what reads as what, and that unchanged files come back byte for byte.
    const string sample = """
        # Server settings
        # (a header comment)

        settings:
          # Whether players may fly.
          allow-flight: false
          motd: 'A Minecraft Server'   # shown in the list
          spawn-radius: 16
          tick-rate: 0.5
          empty:
          shutdown-message: "Server closed: bye"
          worlds:
            - world
            - world_nether
          blocked: [tnt, "lava bucket"]
          rules:
            - name: one
              enabled: true
          banner: |
            line one
            line two
        aliases:
          icanhasbukkit:
          - version $1-
        """;
    var plain = sample.Replace("\r\n", "\n");
    var doc = Modal.Core.Files.YamlConfig.Parse(plain.Replace("\n", "\r\n") + "\r\n");
    Console.WriteLine("round trip unchanged: " + (doc.ToText() == plain.Replace("\n", "\r\n") + "\r\n"));
    foreach (var e in doc.Entries)
        Console.WriteLine($"  {e.Path,-34} {e.Type,-8} {(e.Type == Modal.Core.Files.ConfigEntryType.Value ? e.Kind + " '" + e.Value + "'" : e.Type == Modal.Core.Files.ConfigEntryType.List ? "[" + string.Join(", ", e.Items) + "]" : e.RawValue)}{(e.Comment is null ? "" : "   # " + e.Comment)}");
    var byPath = doc.Entries.ToDictionary(e => e.Path);
    doc.SetValue(byPath["settings.allow-flight"], "true");
    doc.SetValue(byPath["settings.motd"], "It's a server");
    doc.SetValue(byPath["settings.spawn-radius"], "32");
    doc.SetValue(byPath["settings.empty"], "now set: yes");
    doc.SetValue(byPath["settings.shutdown-message"], "Bye \"all\"");
    doc = (Modal.Core.Files.YamlConfig)((Modal.Core.Files.IConfigDocument)doc).SetList(byPath["settings.worlds"], new[] { "world", "world_the_end", "true" });
    doc = (Modal.Core.Files.YamlConfig)((Modal.Core.Files.IConfigDocument)doc).SetList(doc.Entries.First(e => e.Path == "settings.blocked"), new[] { "tnt" });
    var beforeLines = plain.Split('\n');
    var afterLines = doc.ToText().Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
    Console.WriteLine("after edits, lines that differ:");
    foreach (var line in afterLines.Except(beforeLines)) Console.WriteLine("  + " + line);
    foreach (var line in beforeLines.Except(afterLines)) Console.WriteLine("  - " + line);

    const string json5 = """
        {
          // Render distance in chunks.
          renderDistance: 12, // capped at 32
          'name': 'It\'s mine',
          /* Colours, as hex. */
          "colors": ["#fff", "#000",],
          "numbers": [
            1,
            2
          ],
          "groups": [{ "a": 1 }],
          "nothing": null,
          "nested": { "deep": { "on": false } },
        }
        """;
    var jdoc = Modal.Core.Files.JsonConfig.Parse(json5);
    Console.WriteLine("json round trip unchanged: " + (jdoc.ToText() == json5));
    foreach (var e in jdoc.Entries)
        Console.WriteLine($"  {e.Path,-26} {e.Type,-8} {(e.Type == Modal.Core.Files.ConfigEntryType.Value ? e.Kind + " '" + e.Value + "'" : e.Type == Modal.Core.Files.ConfigEntryType.List ? "[" + string.Join(", ", e.Items) + "]" : e.RawValue)}{(e.Comment is null ? "" : "   // " + e.Comment)}");
    Modal.Core.Files.IConfigDocument jnext = jdoc;
    Modal.Core.Files.ConfigEntry J(string path) => jnext.Entries.First(e => e.Path == path);
    jnext = jnext.SetValue(J("renderDistance"), "16");
    jnext = jnext.SetValue(J("name"), "Say \"hi\"");
    jnext = jnext.SetList(J("colors"), new[] { "#fff", "#0af", "#000" });
    jnext = jnext.SetList(J("numbers"), new[] { "1", "2", "3" });
    jnext = jnext.SetValue(J("nothing"), "set");
    jnext = jnext.SetValue(J("nested.deep.on"), "true");
    Console.WriteLine("json after edits:");
    foreach (var line in jnext.ToText().Split('\n')) Console.WriteLine("  | " + line);

    // The tab, on an instance with a config folder.
    var instance = services.InstanceStore.All.First();
    var config = Path.Combine(instance.Model.GameDirectory, "config");
    Directory.CreateDirectory(config);
    var yamlPath = Path.Combine(config, "chat-tweaks.yml");
    File.WriteAllText(yamlPath, """
        # Chat Tweaks configuration
        # Changes take effect after a restart.

        general:
          # Turn the whole mod on or off.
          enabled: true
          # How many messages to keep in the chat history.
          history-size: 100
          # Prefix put before every message you send.
          prefix: '[me] '
          timestamps: false
        filters:
          # Words that get hidden.
          blocked-words:
            - spoiler
            - creeper
          # Messages per second before you're slowed down.
          rate-limit: 2.5
        """.Replace("\n", "\r\n") + "\r\n");
    File.WriteAllText(Path.Combine(config, "sodium-options.json"), """
        {
          "quality": {
            "weather_quality": "DEFAULT",
            "leaves_quality": "DEFAULT",
            "enable_vignette": true
          },
          "advanced": {
            "enable_memory_tracing": false,
            "use_advanced_staging_buffers": true,
            "cpu_render_ahead_limit": 3
          },
          "performance": {
            "chunk_builder_threads": 0,
            "always_defer_chunk_updates_v2": true,
            "animate_only_visible_textures": true,
            "use_entity_culling": true,
            "use_fog_occlusion": true,
            "use_block_face_culling": true,
            "use_no_error_g_l_context": true
          },
          "brightness": 0.5,
          "disabled_mods": ["mod_a", "mod_b"],
          "notifications": {
            "has_cleared_donation_button": false
          }
        }
        """ + "\n");
    vm.OpenInstance(instance);
    Pump(1200);
    var page = (InstanceDetailViewModel)vm.CurrentPage;
    page.SelectedTab = "Files";
    Pump(1200);
    Shot("files-1-folder", 300);
    page.Files.Open(page.Files.Items.First(i => i.Name == "config"));
    Pump(600);
    Shot("files-2-config", 300);
    page.Files.Open(page.Files.Items.First(i => i.Name == "chat-tweaks.yml"));
    Pump(1200);
    var fileEditor = page.Files.Editor!;
    Console.WriteLine($"fileEditor: settings view {fileEditor.IsSettingsView}, rows {fileEditor.Rows.Count}: {string.Join(", ", fileEditor.Rows.Select(r => r.GetType().Name.Replace("Setting", "").Replace("RowViewModel", "") + " " + r.Title))}");
    Shot("files-3-yaml-settings", 300);
    ((Modal.ViewModels.Files.SettingToggleRowViewModel)fileEditor.Rows.First(r => r.Key == "timestamps")).IsOn = true;
    ((Modal.ViewModels.Files.SettingNumberRowViewModel)fileEditor.Rows.First(r => r.Key == "history-size")).Text = "250";
    ((Modal.ViewModels.Files.SettingListRowViewModel)fileEditor.Rows.First(r => r.Key == "blocked-words")).Text = "spoiler\ncreeper\nherobrine";
    Pump(400);
    Shot("files-4-yaml-edited", 300);
    fileEditor.SaveCommand.Execute(null);
    Pump(300);
    Console.WriteLine($"saved: dirty {fileEditor.IsDirty}; file now:");
    foreach (var line in File.ReadAllLines(yamlPath)) Console.WriteLine("  | " + line);
    Console.WriteLine("still CRLF: " + File.ReadAllText(yamlPath).Contains("\r\n"));
    fileEditor.SelectedView = "Text";
    Pump(500);
    Shot("files-5-yaml-text", 300);
    fileEditor.Search = "";
    _ = page.Files.CloseEditorAsync();
    Pump(400);
    var jsonPath = Path.Combine(config, "sodium-options.json");
    page.Files.Open(page.Files.Items.First(i => i.Name == "sodium-options.json"));
    Pump(1200);
    fileEditor = page.Files.Editor!;
    Console.WriteLine($"json editor: settings view {fileEditor.IsSettingsView}, rows {fileEditor.Rows.Count}: {string.Join(", ", fileEditor.Rows.Select(r => r.GetType().Name.Replace("Setting", "").Replace("RowViewModel", "") + " " + r.Title))}");
    Shot("files-6-json-settings", 300);
    ((Modal.ViewModels.Files.SettingToggleRowViewModel)fileEditor.Rows.First(r => r.Key == "use_block_face_culling")).IsOn = false;
    ((Modal.ViewModels.Files.SettingNumberRowViewModel)fileEditor.Rows.First(r => r.Key == "brightness")).Text = "0,75";
    ((Modal.ViewModels.Files.SettingTextRowViewModel)fileEditor.Rows.First(r => r.Key == "weather_quality")).Text = "FANCY";
    Pump(400);
    fileEditor.SaveCommand.Execute(null);
    Pump(300);
    Console.WriteLine("json saved; file now:");
    foreach (var line in File.ReadAllLines(jsonPath)) Console.WriteLine("  | " + line);
    var parsedBack = System.Text.Json.JsonDocument.Parse(File.ReadAllText(jsonPath));
    Console.WriteLine("still valid JSON: " + (parsedBack.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object));
    window.Close();
    return 0;
}

// `--sounds`: Signal Tower's sounds written out as WAV files to listen to, and the mixer opened and closed with silence
// (nothing is heard).
if (args.Contains("--sounds"))
{
    var rate = Modal.Services.SoundMixer.SampleRate;
    void Record(string name, Action play)
    {
        var mix = new List<float>();
        Modal.Services.SoundMixer.Capture = (samples, gain, delay) =>
        {
            var start = (int)(delay * rate);
            while (mix.Count < start + samples.Length) mix.Add(0);
            for (var i = 0; i < samples.Length; i++) mix[start + i] += samples[i] * gain;
        };
        play();
        Modal.Services.SoundMixer.Capture = null;
        var pcm = mix.Select(v => (short)(Math.Tanh(v * 0.42) * 32000)).ToArray();
        using var file = new BinaryWriter(File.Create(Path.Combine(output, $"sound-{name}.wav")));
        file.Write("RIFF"u8); file.Write(36 + pcm.Length * 2); file.Write("WAVEfmt "u8); file.Write(16); file.Write((short)1); file.Write((short)1);
        file.Write(rate); file.Write(rate * 2); file.Write((short)2); file.Write((short)16); file.Write("data"u8); file.Write(pcm.Length * 2);
        foreach (var s in pcm) file.Write(s);
        Console.WriteLine($"sound-{name}.wav: {pcm.Length / (double)rate:F2} s, peak {pcm.Max(s => Math.Abs((int)s)) / 32768.0:F2}");
    }
    Record("1-start", Modal.Controls.SignalTowerSounds.Start);
    Record("2-place", () => Modal.Controls.SignalTowerSounds.Place(3));
    Record("3-place-chop", () => { Modal.Controls.SignalTowerSounds.Place(10); Modal.Controls.SignalTowerSounds.Chop(60); });
    Record("4-close", Modal.Controls.SignalTowerSounds.Close);
    for (var streak = 1; streak <= 6; streak++)
    {
        var s = streak;
        Record($"5-perfect-{s}", () => Modal.Controls.SignalTowerSounds.Perfect(s));
    }
    Record("6-grow", Modal.Controls.SignalTowerSounds.Grow);
    Record("7-boost", Modal.Controls.SignalTowerSounds.Boost);
    Record("8-signal-bar-2", () => Modal.Controls.SignalTowerSounds.SignalBar(2));
    Record("9-new-best", Modal.Controls.SignalTowerSounds.NewBest);
    Record("10-miss", Modal.Controls.SignalTowerSounds.Miss);

    // The real device, with silence: it opens, plays, and lets go after a quiet spell.
    Modal.Services.SoundMixer.Play(new float[4410], 0);
    Thread.Sleep(400);
    Console.WriteLine($"mixer after a silent sound: open {Modal.Services.SoundMixer.IsOpen}, broken {Modal.Services.SoundMixer.IsBroken}");
    for (var i = 0; i < 50 && Modal.Services.SoundMixer.IsOpen; i++) Thread.Sleep(100);
    Console.WriteLine($"mixer after ~3 quiet seconds: open {Modal.Services.SoundMixer.IsOpen}, broken {Modal.Services.SoundMixer.IsBroken}");
    window.Close();
    return 0;
}

if (args.Contains("--offline"))
{
    // Heard nowhere: the game's sounds are counted instead.
    var heard = new List<int>();
    Modal.Services.SoundMixer.Capture = (samples, _, _) => heard.Add(samples.Length);
    services.Settings.Current.ReduceMotion = false; // the snapshot profile has it on: show the sparks
    Modal.UI.Controls.Motion.IsEnabled = true;
    if (args.Contains("--light"))
    {
        services.Settings.Current.Theme = ThemePreference.Light;
        ThemeService.Apply(services.Settings.Current.Theme);
    }
    var sigDiscover = vm.Discover;
    var opened = System.Diagnostics.Stopwatch.StartNew();
    vm.OpenDiscover();
    for (var i = 0; i < 240 && !sigDiscover.IsOffline; i++) Pump(250);
    Console.WriteLine($"offline page after {opened.Elapsed.TotalSeconds:F1} s ({(args.Contains("--hang") ? "requests hang" : "requests refused")}): {sigDiscover.IsOffline}, game shown {sigDiscover.ShowOfflineGame}, results shown {sigDiscover.ShowResults}, error strip '{sigDiscover.ErrorText}'");
    Console.WriteLine($"advice: '{sigDiscover.OfflineTitle}' / '{sigDiscover.OfflineDetail}' / {string.Join(" | ", sigDiscover.OfflineSteps)}");
    Shot("offline-1-ready", 800);
    var sigGame = window.GetVisualDescendants().OfType<Modal.Controls.SignalTower>().First();
    Console.WriteLine($"game has focus: {sigGame.IsFocused}");
    var sigAt = sigGame.TranslatePoint(new Point(sigGame.Bounds.Width / 2, sigGame.Bounds.Height / 2), window) ?? default;
    void SigTap(int waitMs)
    {
        window.MouseDown(sigAt, Avalonia.Input.MouseButton.Left);
        window.MouseUp(sigAt, Avalonia.Input.MouseButton.Left);
        Pump(waitMs);
    }
    SigTap(100); // start
    Console.WriteLine($"playing: {sigGame.IsPlaying}, the page knows: {sigDiscover.OfflineGamePlaying}");
    // Keyboard too: Space drops a block.
    window.KeyPress(Avalonia.Input.Key.Space, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Space, " ");
    window.KeyRelease(Avalonia.Input.Key.Space, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Space, " ");
    Pump(900);
    Console.WriteLine($"after Space: score {sigGame.Score}");
    // A neat player: drops when the block lines up (read from the game itself), to see a tall tower.
    var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
    var moverField = typeof(Modal.Controls.SignalTower).GetField("_moverCenter", flags)!;
    var widthField = typeof(Modal.Controls.SignalTower).GetField("_moverWidth", flags)!;
    var towerField = typeof(Modal.Controls.SignalTower).GetField("_tower", flags)!;
    double TopX()
    {
        var list = (System.Collections.IList)towerField.GetValue(sigGame)!;
        var top = list[list.Count - 1]!;
        return (double)top.GetType().GetProperty("X")!.GetValue(top)!;
    }
    var target = args.Contains("--tall") ? 26 : 12;
    while (sigGame.IsPlaying && sigGame.Score < target)
    {
        var wait = System.Diagnostics.Stopwatch.StartNew();
        double Diff() => (double)moverField.GetValue(sigGame)! - (double)widthField.GetValue(sigGame)! / 2 - TopX();
        while (wait.ElapsedMilliseconds < 8000 && Math.Abs(Diff()) > 4) Pump(4);
        var before = Diff();
        var list = (System.Collections.IList)towerField.GetValue(sigGame)!;
        var topBlock = list[list.Count - 1]!;
        var topW = (double)topBlock.GetType().GetProperty("Width")!.GetValue(topBlock)!;
        var state = $"mover {(double)moverField.GetValue(sigGame)!:F1}±{(double)widthField.GetValue(sigGame)! / 2:F1}, top x {TopX():F1} w {topW:F1}, blocks {list.Count}";
        // Straight to the game (headless input first runs queued frames, which move the block on from where it was read).
        typeof(Modal.Controls.SignalTower).GetMethod("Act", flags)!.Invoke(sigGame, null);
        Pump(60);
        if (args.Contains("--verbose")) Console.WriteLine($"  drop at {before:F1} after {wait.ElapsedMilliseconds} ms ({state}) -> score {sigGame.Score}");
    }
    Pump(700);
    Console.WriteLine($"after neat drops: score {sigGame.Score}, playing {sigGame.IsPlaying}, sounds played {heard.Count}");
    Shot("offline-2-playing", 100);
    for (var i = 0; i < 60 && sigGame.IsPlaying; i++) SigTap(130); // too fast to be neat: it ends soon
    Pump(1500);
    Console.WriteLine($"over: {sigGame.IsOver}, score {sigGame.Score}, best {sigGame.Best} (saved {services.Settings.Current.OfflineGameBest}), new best {sigGame.IsNewBest}");
    Shot("offline-3-over", 300);

    // Back online between rounds: Discover loads by itself.
    FakeNetwork.Offline = false;
    for (var i = 0; i < 60 && sigDiscover.IsOffline; i++) Pump(250);
    for (var i = 0; i < 40 && sigDiscover.Results.Count == 0; i++) Pump(250);
    Console.WriteLine($"back online (idle): offline {sigDiscover.IsOffline}, results {sigDiscover.Results.Count}");
    Shot("offline-4-online", 600);

    // Offline again, then back during a round: offered, not switched to.
    FakeNetwork.Offline = true;
    sigDiscover.SelectedCategory = sigDiscover.Categories[1];
    for (var i = 0; i < 60 && !sigDiscover.IsOffline; i++) Pump(250);
    Pump(600);
    SigTap(100);
    if (sigGame.IsOver) SigTap(100); // the last round's card is still up: one tap clears it, the next starts
    Console.WriteLine($"offline again on {sigDiscover.SelectedCategory.Title}: {sigDiscover.IsOffline}, playing {sigGame.IsPlaying}");
    FakeNetwork.Offline = false;
    for (var i = 0; i < 40 && !sigDiscover.IsBackOnline && sigGame.IsPlaying; i++) Pump(250);
    Console.WriteLine($"back online mid-round: offered {sigDiscover.IsBackOnline} ('{sigDiscover.BackOnlineAction}'), still offline page {sigDiscover.IsOffline}, playing {sigGame.IsPlaying}");
    Shot("offline-5-back-mid-round", 200);
    sigDiscover.ShowOnlineCommand.Execute(null);
    for (var i = 0; i < 40 && sigDiscover.Results.Count == 0; i++) Pump(250);
    Console.WriteLine($"shown: offline {sigDiscover.IsOffline}, results {sigDiscover.Results.Count}");
    window.Close();
    return 0;
}

// `--props-edit`: the Properties tab writes what was changed, and only that (no server is run).
if (args.Contains("--props-edit"))
{
    var model = services.ServerManager.Create("Props Test", Modal.Core.Servers.ServerSoftware.Paper, "26.3", 2048);
    File.WriteAllLines(model.PropertiesPath, new[]
    {
        "#Minecraft server properties", "difficulty=easy", "gamemode=survival", "level-type=minecraft\\:normal", "max-players=20",
        "motd=Hello", "pvp=true", "server-port=25565", "view-distance=10", "white-list=false",
    });
    var server = services.Servers.Add(model);
    vm.OpenServer(server);
    Pump(800);
    var detail = (ServerDetailViewModel)vm.CurrentPage;
    detail.ShowTabCommand.Execute("Properties");
    Shot("props-1-tab", 1500); // drawn, so every row's controls are bound
    string Read(string key) => Modal.Core.Servers.ServerProperties.Load(model.PropertiesPath).Get(key) ?? "(missing)";
    var original = File.ReadAllText(model.PropertiesPath);
    Console.WriteLine($"just showing the tab left the file alone: {File.ReadAllText(model.PropertiesPath) == original}");
    var rows = detail.PropertyGroups.SelectMany(g => g.Rows).ToDictionary(r => r.Key);
    rows["max-players"].Value = "37";
    rows["difficulty"].Choice = "hard";
    rows["pvp"].IsOn = false;
    Pump(1000);
    Console.WriteLine($"after editing: max-players {Read("max-players")}, difficulty {Read("difficulty")}, pvp {Read("pvp")}, view-distance {Read("view-distance")}, level-type {Read("level-type")}, motd {Read("motd")}");
    // Edited outside Modal (Notepad), then another change in Modal: the outside edit stays.
    File.WriteAllText(model.PropertiesPath, File.ReadAllText(model.PropertiesPath).Replace("motd=Hello", "motd=Edited in Notepad"));
    rows["view-distance"].Value = "12";
    Pump(1000);
    Console.WriteLine($"after an outside edit and another change: motd {Read("motd")}, view-distance {Read("view-distance")}, max-players {Read("max-players")}");
    Shot("props-2-edited", 300);
    window.Close();
    return 0;
}

// `--leveldat <file>`: a world's difficulty settings.
if (args.Contains("--leveldat"))
{
    var path = args[Array.IndexOf(args, "--leveldat") + 1];
    using var stream = new System.IO.Compression.GZipStream(File.OpenRead(path), System.IO.Compression.CompressionMode.Decompress);
    var root = Nbt.Read(stream);
    // Every tag whose name mentions difficulty, anywhere in the file.
    void Walk(object value, string at)
    {
        if (value is NbtCompound c)
            foreach (var (k, v) in c)
            {
                if (k.Contains("ifficult", StringComparison.OrdinalIgnoreCase) || k is "Version" or "Name") Console.WriteLine($"{at}/{k} = {(v is NbtCompound or NbtList ? "{...}" : v)}");
                Walk(v, at + "/" + k);
            }
        else if (value is NbtList l)
            for (var i = 0; i < l.Count; i++) Walk(l[i], $"{at}[{i}]");
    }
    Walk(root, "");
    window.Close();
    return 0;
}

// `--props <file>`: what Modal reads from a server.properties file.
if (args.Contains("--props"))
{
    var path = args[Array.IndexOf(args, "--props") + 1];
    try { Console.WriteLine($"raw: {File.ReadAllLines(path).Length} lines"); } catch (Exception ex) { Console.WriteLine("raw read failed: " + ex.Message); }
    var file = Modal.Core.Servers.ServerProperties.Load(path);
    Console.WriteLine($"entries {file.Entries.Count}; max-players '{file.Get("max-players")}'; motd '{file.Get("motd")}'; level-type '{file.Get("level-type")}'");
    window.Close();
    return 0;
}

// `--server-restart`: a real Paper server; a setting changed in Properties, then Restart: the server should come back
// with the new value.
if (args.Contains("--server-restart"))
{
    void WaitFor(Func<bool> done, int timeoutSeconds, string what)
    {
        var end = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (!done() && DateTime.UtcNow < end) Pump(250);
        Console.WriteLine((done() ? "OK   " : "FAIL ") + what);
    }
    var versionsTask = services.ServerInstaller.GetGameVersionsAsync(Modal.Core.Servers.ServerSoftware.Paper);
    for (var i = 0; i < 240 && !versionsTask.IsCompleted; i++) Pump(250); // pumped: it may need the UI thread
    var paper = versionsTask.GetAwaiter().GetResult().First();
    Console.WriteLine("paper " + paper);
    var model = services.ServerManager.Create("Restart Test", Modal.Core.Servers.ServerSoftware.Paper, paper, 2048);
    var socketDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Modal", "tmp");
    Directory.CreateDirectory(socketDir);
    model.Config.JvmArguments = "-Djdk.net.unixdomain.tmpdir=" + socketDir; // see --servers
    // Its own port, so it never clashes with a server already running on this PC.
    var props = Modal.Core.Servers.ServerProperties.Load(model.PropertiesPath);
    props.Set("server-port", "25599");
    props.Save(model.PropertiesPath);
    var server = services.Servers.Add(model);
    vm.OpenServer(server);
    Pump(500);
    server.AcceptEulaAndStartCommand.Execute(null);
    WaitFor(() => server.IsRunning, 900, $"running ({server.VersionText})");
    var detail = (ServerDetailViewModel)vm.CurrentPage;

    // What Restart used to do: stop, then start straight away.
    var before = server.Process.StartedAt;
    async Task OldRestart()
    {
        await server.StopAsync();
        await server.StartAsync();
    }
    var old = OldRestart();
    for (var i = 0; i < 240 && !old.IsCompleted; i++) Pump(250);
    Pump(15000);
    Console.WriteLine($"old restart: state {server.State}, a new process started {server.Process.StartedAt is { } s && s != before}");
    if (!server.IsRunning)
    {
        if (server.State == Modal.Core.Servers.ServerState.Stopped) server.StartCommand.Execute(null);
        WaitFor(() => server.IsRunning, 300, "started again by hand");
    }

    detail.ShowTabCommand.Execute("Properties");
    Pump(800);
    var row =detail.PropertyGroups.SelectMany(g => g.Rows).First(r => r.Key == "max-players");
    Console.WriteLine($"row before: '{row.Value}' ({row.Kind}), file path {model.PropertiesPath}, exists {File.Exists(model.PropertiesPath)}");
    row.Value = "37";
    Pump(900);
    void ShowFile(string when)
    {
        var lines = File.ReadAllLines(model.PropertiesPath);
        var loaded = Modal.Core.Servers.ServerProperties.Load(model.PropertiesPath);
        Console.WriteLine($"{when}: {lines.Length} lines, {loaded.Entries.Count} entries, raw line '{lines.FirstOrDefault(l => l.StartsWith("max-players"))}', " +
                          $"Get '{loaded.Get("max-players") ?? "(null)"}', row now '{row.Value}' error '{row.Error}'; toasts: {string.Join(" | ", services.Toasts.Items.Select(t => t.Title))}");
    }
    ShowFile("after editing");
    var firstStart = server.Process.StartedAt;
    server.RestartCommand.Execute(null);
    WaitFor(() => server.State == Modal.Core.Servers.ServerState.Stopped || server.Process.StartedAt != firstStart, 90, "stopped");
    WaitFor(() => server.IsRunning && server.Process.StartedAt != firstStart, 300, "running again after Restart");
    Console.WriteLine($"state {server.State}");
    ShowFile("after Restart");
    if (server.IsRunning)
    {
        detail.ShowTabCommand.Execute("Console");
        detail.Command = "list";
        detail.SendCommandCommand.Execute(null);
        WaitFor(() => server.Log.Any(l => l.Text.Contains("max of 37") || l.Text.Contains("maximum 37")), 20, "server uses the new max-players (list says 37)");
        Console.WriteLine(server.Log.LastOrDefault(l => l.Text.Contains("players online"))?.Text);
    }
    var tail = server.Log.TakeLast(6).Select(l => l.Text);
    Console.WriteLine("last log lines:\n  " + string.Join("\n  ", tail));
    var stopping = server.StopAsync();
    for (var i = 0; i < 240 && !stopping.IsCompleted; i++) Pump(250);
    window.Close();
    return 0;
}

// `--servers`: a real Paper server, end to end: versions, install, Java, start, console, backup, stop. Plus every tab.
if (args.Contains("--servers"))
{
    T Wait<T>(Task<T> task, int timeoutSeconds = 600)
    {
        var end = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (!task.IsCompleted && DateTime.UtcNow < end) Pump(200);
        return task.IsCompleted ? task.GetAwaiter().GetResult() : throw new TimeoutException();
    }
    void WaitFor(Func<bool> done, int timeoutSeconds, string what)
    {
        var end = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (!done() && DateTime.UtcNow < end) Pump(250);
        Console.WriteLine((done() ? "OK   " : "FAIL ") + what);
    }

    foreach (var software in Enum.GetValues<Modal.Core.Servers.ServerSoftware>())
    {
        try
        {
            var versions = Wait(services.ServerInstaller.GetGameVersionsAsync(software));
            Console.WriteLine($"versions {software}: {versions.Count} (newest {versions.FirstOrDefault()})");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"versions {software}: FAILED {ex.Message}");
        }
    }

    vm.OpenServers();
    Shot("servers-empty");
    _ = NewServerViewModel.ShowAsync(services);
    Shot("server-new", 2500);
    (services.Dialogs.Current as DialogViewModel)?.Dismiss();
    Pump(400);

    var paperVersion = Wait(services.ServerInstaller.GetGameVersionsAsync(Modal.Core.Servers.ServerSoftware.Paper)).First();
    var model = services.ServerManager.Create("Friends SMP", Modal.Core.Servers.ServerSoftware.Paper, paperVersion, 2048);
    // Run from the Claude app, AppData is virtualised (MSIX) and Java's internal Unix socket can't connect in the
    // default temp folder; an un-virtualised folder sidesteps that. Real installs don't need it.
    var socketDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Modal", "tmp");
    Directory.CreateDirectory(socketDir);
    model.Config.JvmArguments = "-Djdk.net.unixdomain.tmpdir=" + socketDir;
    var server = services.Servers.Add(model);
    var rawLines = 0;
    server.Process.Line += (_, _) => Interlocked.Increment(ref rawLines);
    vm.OpenServer(server);
    Shot("server-eula");
    server.AcceptEulaAndStartCommand.Execute(null);
    WaitFor(() => server.IsInstalling, 20, "installing");
    Shot("server-installing", 600);
    WaitFor(() => server.IsStarting || server.IsRunning, 600, $"started ({server.VersionText})");
    WaitFor(() => server.IsRunning, 300, "running");
    Console.WriteLine($"startup {server.Process.StartupTime}, raw lines {rawLines}, console lines {server.Log.Count}");
    var detail = (ServerDetailViewModel)vm.CurrentPage;
    detail.ShowTabCommand.Execute("Overview");
    Shot("server-overview", 1500);
    detail.ShowTabCommand.Execute("Console");
    detail.Command = "list";
    detail.SendCommandCommand.Execute(null);
    WaitFor(() => server.Log.Any(l => l.Text.Contains("players online")), 20, "list answered");
    detail.QuickCommand.Execute(detail.QuickCommands.First(q => q.NeedsInput));
    Shot("server-console", 1500);
    detail.ShowTabCommand.Execute("Properties");
    Shot("server-properties", 1500);
    Console.WriteLine($"properties warming {detail.IsWarmingUp}, groups {detail.PropertyGroups.Count}");
    detail.ShowTabCommand.Execute("Players");
    Shot("server-players", 1500);
    detail.ShowTabCommand.Execute("Worlds");
    Shot("server-worlds", 1500);
    detail.ShowTabCommand.Execute("Plugins");
    Shot("server-plugins", 1500);
    detail.ShowTabCommand.Execute("Backups");
    detail.CreateBackupCommand.Execute(null);
    WaitFor(() => !detail.IsBackingUp && detail.Backups.Count > 0, 120, "backup made while running");
    Shot("server-backups", 1500);
    detail.ShowTabCommand.Execute("Files");
    Shot("server-files", 1500);
    detail.ShowTabCommand.Execute("Settings");
    Shot("server-settings", 2500);

    server.StopCommand.Execute(null);
    WaitFor(() => server.State == Modal.Core.Servers.ServerState.Stopped, 60, "stopped");
    Console.WriteLine("graceful stop: " + server.Log.Any(l => l.Text.Contains("Saving") || l.Text.Contains("Stopping server")));
    Console.WriteLine("properties port: " + server.Port + ", worlds: " + string.Join(", ", Modal.Core.Servers.ServerData.Worlds(model).Select(w => w.Name)));

    // Fabric: install only (a tiny launcher jar).
    var fabricVersion = Wait(services.ServerInstaller.GetGameVersionsAsync(Modal.Core.Servers.ServerSoftware.Fabric)).First();
    var fabric = services.Servers.Add(services.ServerManager.Create("Modded", Modal.Core.Servers.ServerSoftware.Fabric, fabricVersion, 4096));
    Console.WriteLine("fabric install: " + Wait(fabric.InstallAsync()) + " " + fabric.VersionText);

    vm.OpenServers();
    Shot("servers-list", 1500);
    Console.WriteLine($"list warming {vm.Servers.IsWarmingUp}");
    Theme(ThemePreference.Light);
    Shot("servers-list-light", 1500);
    vm.OpenServer(server);
    Shot("server-overview-light", 1500);
    window.Close();
    return 0;
}

// `--accounts`: switching and signing out through the account menu, clicked like a player would.
if (args.Contains("--accounts"))
{
    void Click(Button button)
    {
        // The same path as a real click: the Click event, then the command.
        var peer = Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(button);
        ((Avalonia.Automation.Provider.IInvokeProvider)peer).Invoke();
        Pump(300);
    }
    Console.WriteLine($"accounts: {string.Join(", ", services.Accounts.Accounts.Select(a => a.Username))}; active {services.Accounts.Active?.Username}");
    var chip = window.GetVisualDescendants().OfType<Button>().First(b => b.Name == "AccountButton");
    var menuUnderTest = (Flyout)chip.Flyout!;
    menuUnderTest.ShowAt(chip);
    Pump(400);
    Shot("40a-account-menu", 300);
    var rows = ((Control)menuUnderTest.Content!).GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("menu-row") && b.DataContext is AccountItemViewModel).ToList();
    var other = rows.First(b => !((AccountItemViewModel)b.DataContext!).IsActive);
    Click(other);
    Console.WriteLine($"switch: active is now {services.Accounts.Active?.Username}; menu open {menuUnderTest.IsOpen}; chip says {vm.AccountName}");

    menuUnderTest.ShowAt(chip);
    Pump(400);
    var signOut = ((Control)menuUnderTest.Content!).GetVisualDescendants().OfType<Button>()
        .First(b => b.DataContext is AccountItemViewModel { IsActive: true } && b.Classes.Contains("icon"));
    Click(signOut);
    Pump(400);
    Shot("40b-sign-out-confirm", 300);
    Console.WriteLine($"sign out: dialog {services.Dialogs.Current?.GetType().Name ?? "none"}");
    if (services.Dialogs.Current is ConfirmViewModel confirm)
    {
        confirm.ConfirmCommand.Execute(null);
        Pump(500);
    }
    Console.WriteLine($"sign out: accounts left {string.Join(", ", services.Accounts.Accounts.Select(a => a.Username))}; active {services.Accounts.Active?.Username}; chip says {vm.AccountName}");
    Shot("40c-after-sign-out", 400);
    window.Close();
    return 0;
}

// `--toolbar`: where Discover's toolbar icons sit: their centres, the space before them and the gap to their text.
if (args.Contains("--toolbar"))
{
    vm.OpenDiscover();
    Pump(3000);
    var toolbarY = window.GetVisualDescendants().OfType<TextBox>().First(t => t.PlaceholderText?.StartsWith("Search") == true).TranslatePoint(default, window)!.Value.Y;
    foreach (var icon in window.GetVisualDescendants().OfType<Visual>()
                 .Where(v => (v is Modal.UI.Controls.LucideIcon || v is Avalonia.Controls.Shapes.Path) && v.IsEffectivelyVisible)
                 .Where(v => v.TranslatePoint(default, window) is { } p && p.Y > toolbarY - 20 && p.Y < toolbarY + 40))
    {
        var at = icon.TranslatePoint(default, window)!.Value;
        var host = icon.GetVisualAncestors().OfType<Control>().FirstOrDefault(c => c is Button or ListBoxItem or TextBox or ComboBox);
        var hostAt = host?.TranslatePoint(default, window) ?? default;
        var text = icon.GetVisualParent()?.GetVisualChildren().OfType<TextBlock>().FirstOrDefault()
                   ?? host?.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.IsEffectivelyVisible && t.Text?.Length > 0);
        var textAt = text?.TranslatePoint(default, window);
        Console.WriteLine($"{icon.GetType().Name,-10} in {host?.GetType().Name,-11} size {icon.Bounds.Width:F1}x{icon.Bounds.Height:F1}  centre y {at.Y + icon.Bounds.Height / 2:F1} (host centre {hostAt.Y + (host?.Bounds.Height ?? 0) / 2:F1})  " +
                          $"from host left {at.X - hostAt.X:F1}  gap to text {(textAt is { } tp ? tp.X - (at.X + icon.Bounds.Width) : double.NaN):F1}  text '{text?.Text}'");
    }
    Shot("toolbar", 300);

    // The results list: card heights, and the scroll bar's thumb against the first card and the gap on the right.
    vm.Discover.Query = "fabric api";
    Pump(4000);
    var list = window.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "ResultsList");
    var box = list.FindAncestorOfType<Modal.UI.Controls.SquircleBorder>()!;
    var cards = list.GetVisualDescendants().OfType<Modal.UI.Controls.SquircleBorder>().Where(b => b.Classes.Contains("lift") && b.IsEffectivelyVisible).ToList();
    Console.WriteLine($"card heights: {string.Join(", ", cards.Select(c => c.Bounds.Height.ToString("F0")).Distinct())}  (icons {string.Join(", ", cards.Select(c => c.GetVisualDescendants().OfType<Modal.UI.Controls.SquircleBorder>().First(t => t.Classes.Contains("tile")).Bounds.Height.ToString("F0")).Distinct())})");
    var firstCard = cards.OrderBy(c => c.TranslatePoint(default, window)!.Value.Y).First();
    var cardAt = firstCard.TranslatePoint(default, window)!.Value;
    var boxAt = box.TranslatePoint(default, window)!.Value;
    var thumb = list.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.Thumb>().FirstOrDefault(t => t.IsEffectivelyVisible);
    if (thumb is not null)
    {
        var thumbAt = thumb.TranslatePoint(default, window)!.Value;
        var cardRight = cardAt.X + firstCard.Bounds.Width;
        var boxRight = boxAt.X + box.Bounds.Width - 1; // inside its border
        Console.WriteLine($"thumb top {thumbAt.Y:F1}  first card top {cardAt.Y:F1}   thumb centre x {thumbAt.X + thumb.Bounds.Width / 2:F1}  middle of the gap {(cardRight + boxRight) / 2:F1}  (gap {boxRight - cardRight:F1})");
    }
    Console.WriteLine($"first card top {cardAt.Y - boxAt.Y:F1} below the box's top edge; box clips: {box.ClipToBounds}");
    Shot("toolbar-results", 300);
    window.Close();
    return 0;
}

// `--link`: modal:// links from a website: a mod (where, then the last word), a modpack (just the last word), one Modal
// can't read, and a mod actually installed into a sample instance. Each shot in Lines and Cards.
if (args.Contains("--link"))
{
    services.Settings.Current.ReduceMotion = false;
    vm.ReduceMotion = false;
    window.Activate();
    LinkInstallViewModel Dialog() => (LinkInstallViewModel)vm.Dialog!;

    // What links read as (null: not one Modal acts on)
    foreach (var text in new[]
             {
                 "modal://install/sodium", "modal://install/AANobbMI?version=abc123", "MODAL://install/sodium/",
                 "modal://install?project=fabulously-optimized", "modal://install/sodium?source=modrinth",
                 "modal://install/sodium?source=curseforge", "modal://install/238222?source=curseforge",
                 "modal://install/238222?source=CurseForge&version=5101366", "modal://install/238222?source=curseforge&version=abc",
                 "modal://install/sodium?source=github", "modal://uninstall/x", "modal://install/a%20b",
                 "modal://install/../../etc", "https://modrinth.com/mod/sodium", "modal://install/",
             })
        Console.WriteLine($"parse {text} → {ModalLink.Parse(text)?.ToString() ?? "(rejected)"}");

    // A second Modal hands its link to this one through the pipe
    // (Blocking waits, not awaits: here the UI thread only runs continuations while Pump runs.)
    using var handed = new ManualResetEventSlim();
    string? got = null;
    LinkHandoff.Received += link => { got = link; handed.Set(); };
    LinkHandoff.Listen();
    Thread.Sleep(300);
    // From another process, as when the browser starts Modal.exe for a link while one is open
    var sender = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!)
    {
        ArgumentList = { "--send-link", "modal://install/lithium" },
        RedirectStandardOutput = true,
        UseShellExecute = false,
    })!;
    var senderSaid = sender.StandardOutput.ReadToEnd().Trim();
    sender.WaitForExit(10000);
    handed.Wait(3000);
    Console.WriteLine($"handoff between processes: {senderSaid} (exit {sender.ExitCode}); this Modal (process {Environment.ProcessId}) got {got ?? "(nothing)"}");

    foreach (var lines in new[] { true, false })
    {
        vm.IsLinesLayout = lines;
        var tag = lines ? "lines" : "cards";
        vm.OpenLink("modal://install/sodium");
        Shot($"link-1-loading-{tag}", 60);
        Shot($"link-2-where-{tag}", 3500);
        Console.WriteLine($"{tag}: step {Dialog().Step}, {Dialog().Title}, {Dialog().Byline}, instances {Dialog().Instances.Count}, picked {Dialog().SelectedInstance?.Name}");
        Dialog().NextCommand.Execute(null);
        Shot($"link-3-sure-{tag}", 3500);
        Console.WriteLine($"{tag}: step {Dialog().Step}; into {Dialog().IntoText}; version {Dialog().VersionText}; size {Dialog().SizeText}");
        Console.WriteLine($"  disclaimer: {Dialog().Disclaimer}");
        Dialog().CancelCommand.Execute(null);
        Pump(500);

        vm.OpenLink("modal://install/fabulously-optimized");
        Shot($"link-4-modpack-{tag}", 4500);
        Console.WriteLine($"{tag} modpack: step {Dialog().Step}, back {Dialog().CanGoBack}; into {Dialog().IntoText}; version {Dialog().VersionText}; size {Dialog().SizeText}");
        Dialog().CancelCommand.Execute(null);
        Pump(500);
    }

    // A CurseForge link without a CurseForge key (this sandbox has none): it says so and offers Settings
    vm.OpenLink("modal://install/238222?source=curseforge");
    Shot("link-4b-curseforge-no-key", 1500);
    Console.WriteLine($"curseforge without a key: step {Dialog().Step}, offers settings {Dialog().NeedsKey}: {Dialog().Failure}");
    Dialog().CancelCommand.Execute(null);
    Pump(400);

    vm.OpenLink("modal://install/this-project-does-not-exist-anywhere-12345");
    Shot("link-5-missing", 4000);
    Console.WriteLine($"missing project: step {Dialog().Step}: {Dialog().Failure}");
    Dialog().CancelCommand.Execute(null);
    vm.OpenLink("modal://uninstall/everything");
    Shot("link-6-bad-link", 800);
    Console.WriteLine($"bad link: toasts [{string.Join(" | ", services.Toasts.Items.Select(t => t.Title))}]");
    foreach (var t in services.Toasts.Items.ToList()) t.DismissCommand.Execute(null);

    services.Settings.Current.Theme = ThemePreference.Light;
    ThemeService.Apply(ThemePreference.Light);
    vm.OpenLink("modal://install/lithium");
    Pump(3500);
    Dialog().NextCommand.Execute(null);
    Shot("link-7-sure-light", 3500);
    var into = Dialog().SelectedInstance!;
    Dialog().InstallCommand.Execute(null);
    Pump(9000);
    var installed = Modal.Core.Mods.ModInstaller.LoadIndex(into.Model).Values.Select(r => r.Title).ToList();
    Console.WriteLine($"installed into {into.Name}: [{string.Join(", ", installed)}]; toasts [{string.Join(" | ", services.Toasts.Items.Select(t => t.Title + ": " + t.Message))}]");
    Shot("link-8-installed-light", 300);
    return 0;
}

// `--discover-scroll`: the real Discover at several interface sizes, scrolled down in steps: whether the rows that are
// made reach the bottom of what's visible (rows left unmade show as blank space under the last one).
if (args.Contains("--discover-scroll"))
{
    UiScale.Initialize(services.Settings, null);
    services.Settings.Current.DiscoverProjectPanel = services.Settings.Current.DiscoverProjectPanel;
    window.Width = 1500;
    window.Height = 900;
    vm.OpenDiscover();
    Pump(5000);
    foreach (var lines in new[] { true, false })
        foreach (var scale in new[] { 1.0, 1.3, 1.6, 2.0, 2.5 })
        {
            vm.IsLinesLayout = lines;
            UiScale.Set(scale);
            Pump(1500);
            var list = window.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "ResultsList" && l.IsEffectivelyVisible);
            var scroller = list.GetVisualDescendants().OfType<ScrollViewer>().First();
            var panel = list.GetVisualDescendants().OfType<VirtualizingStackPanel>().First();
            Rect seen = default;
            panel.EffectiveViewportChanged += (_, e) => seen = e.EffectiveViewport;
            foreach (var offset in new[] { 0.0, 900, 1800, 2700 })
            {
                scroller.Offset = new Vector(0, offset);
                Pump(1200);
                var bottom = 0.0;
                var made = 0;
                for (var i = 0; i < list.ItemCount; i++)
                    if (list.ContainerFromIndex(i) is { IsVisible: true } c && c.TranslatePoint(new Point(0, c.Bounds.Height), scroller) is { } end)
                    {
                        made++;
                        bottom = Math.Max(bottom, end.Y);
                    }
                var gap = scroller.Viewport.Height - bottom;
                Console.WriteLine($"{(lines ? "Lines" : "Cards")} {scale:0.0}x, scrolled {scroller.Offset.Y:0} of {scroller.Extent.Height - scroller.Viewport.Height:0}: {made} rows made, last ends {bottom:0} of viewport {scroller.Viewport.Height:0}{(gap > 2 && scroller.Offset.Y + scroller.Viewport.Height < scroller.Extent.Height - 2 ? $"  ← {gap:0} blank" : "")}; panel told y {seen.Y:0} h {seen.Height:0}");
            }
            Shot($"discover-scroll-{(lines ? "lines" : "cards")}-{scale:0.0}", 200);
        }
    UiScale.Set(null);
    return 0;
}

// `--tour-discover`: the tour's working Modal on Discover at several window sizes and interface sizes: how many result
// rows are made against how many fit (rows left unmade show as blank space).
if (args.Contains("--tour-discover"))
{
    services.Settings.Current.ReduceMotion = false;
    vm.ReduceMotion = false;
    window.Activate();
    var tour = vm.Onboarding!;
    tour.Index = 1;
    UiScale.Initialize(services.Settings, null); // (otherwise UiScale.Set does nothing here)
    var real = args.Contains("--real");
    if (real)
    {
        tour.SkipCommand.Execute(null);
        Pump(1500);
        vm.OpenDiscover();
    }
    foreach (var (w, h, scale, lines) in real
                 ? new[] { (1200, 780, 0.75, true), (1200, 780, 0.9, true), (1200, 780, 1.1, true), (1600, 1000, 1.25, true), (1920, 1040, 1.5, true), (1200, 780, 0.9, false) }
                 : new[] { (1200, 780, 1.0, true), (1600, 1000, 1.0, true), (1920, 1040, 1.0, true), (1600, 1000, 1.25, true), (1920, 1040, 1.25, false) })
    {
        UiScale.Set(scale);
        vm.IsLinesLayout = lines;
        window.Width = w;
        window.Height = h;
        Pump(4000);
        var list = window.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "ResultsList" && l.IsEffectivelyVisible && ReferenceEquals(l.DataContext, vm.Discover) == real);
        var scroller = list.GetVisualDescendants().OfType<ScrollViewer>().First();
        var made = Enumerable.Range(0, list.ItemCount).Select(list.ContainerFromIndex).Count(c => c is not null);
        var rowHeight = list.ContainerFromIndex(0)?.Bounds.Height ?? 0;
        Console.WriteLine($"{w}x{h} at {scale:0.##} {(lines ? "Lines" : "Cards")}: viewport {scroller.Viewport.Height:0}, rows of {rowHeight:0} → {Math.Ceiling(scroller.Viewport.Height / Math.Max(1, rowHeight)):0} fit, {made} made of {list.ItemCount}");
        Shot($"tour-discover-{w}-{scale:0.##}-{(lines ? "lines" : "cards")}", 200);
    }
    UiScale.Set(null);
    return 0;
}

// `--modal-icons`: Modal's own icons on a sheet: each large (to see its corners) and at the sidebar's size, beside
// Lucide's, dark and light; then the sidebar itself drawn with them.
// `--pack-update`: an Isolated modpack updated through its dialogs: Fabulously Optimized installed two releases behind,
// files of the player's own added, then Update: the versions, what the newest changes, and installing it. Afterwards:
// the player's files are all still there, the version moved, and no mod is there twice. (Real downloads: a minute or two.)
if (args.Contains("--pack-update"))
{
    vm.IsLinesLayout = true;
    T Until<T>(Func<T?> get, int seconds) where T : class
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (watch.Elapsed.TotalSeconds < seconds)
        {
            if (get() is { } got) return got;
            Pump(250);
        }
        throw new TimeoutException("waited " + seconds + " s");
    }
    var fo = Task.Run(() => services.Modrinth.GetProjectsAsync(new[] { "fabulously-optimized" })).GetAwaiter().GetResult().First();
    var releases = Task.Run(() => services.Modrinth.GetVersionsAsync(fo.ProjectId)).GetAwaiter().GetResult().Where(v => v.Channel == "release").ToList();
    var old = releases[2];
    Console.WriteLine($"installing {fo.Title} {old.VersionNumber} (newest release {releases[0].VersionNumber})");
    var install = services.Modpacks.InstallAsync(fo, old.Id);
    var inst = Until(() => install.IsCompleted ? install.Result : null, 300)!;

    // The player's own: a mod, a resource pack, their options
    var ownMod = Path.Combine(inst.Model.ModsDirectory, "my-own-mod.jar");
    File.WriteAllBytes(ownMod, new byte[] { 0x50, 0x4B, 5, 6 });
    var ownPack = Path.Combine(inst.Model.GameDirectory, "resourcepacks", "My Own Pack.zip");
    Directory.CreateDirectory(Path.GetDirectoryName(ownPack)!);
    File.WriteAllBytes(ownPack, new byte[] { 1, 2, 3 });
    var options = Path.Combine(inst.Model.GameDirectory, "options.txt");
    File.WriteAllText(options, "guiScale:3\nmy:setting");
    var jarsBefore = Directory.GetFiles(inst.Model.ModsDirectory, "*.jar").Length;
    Console.WriteLine($"installed: {inst.Subtitle}, {jarsBefore} jars (with mine), owned list: {File.Exists(Path.Combine(inst.Model.Directory, Modal.Core.Mods.ModpackInstaller.OwnedFilesName))}");

    vm.OpenInstance(inst);
    Shot("pack-instance", 2500);
    var flow = Modal.ViewModels.Dialogs.ModpackUpdate.ShowAsync(services, inst);
    var versionsVm = Until(() => services.Dialogs.Current is Modal.ViewModels.Dialogs.ModpackVersionsViewModel { IsLoading: false } v ? v : null, 60)!;
    Shot("pack-versions", 600);
    var newest = versionsVm.Versions.First(r => r.IsNewer && r.Version.Channel == "release");
    versionsVm.ShowChangesCommand.Execute(newest);
    var changesVm = Until(() => services.Dialogs.Current is Modal.ViewModels.Dialogs.ModpackChangesViewModel { IsLoading: false } c ? c : null, 180)!;
    Console.WriteLine($"changes to {newest.Name}: {changesVm.Error ?? ""} updated {changesVm.Updated.Count}, added {changesVm.Added.Count}, removed {changesVm.Removed.Count}; {changesVm.GameChange} {changesVm.LoaderChange}");
    foreach (var row in changesVm.Updated.Take(3).Concat(changesVm.Added.Take(2)).Concat(changesVm.Removed.Take(2))) Console.WriteLine($"   {row.Name}: {row.Files}");
    Shot("pack-changes", 800);
    // Back to the versions, and into the changes again (the versions mustn't send it straight back)
    changesVm.BackCommand.Execute(null);
    Pump(800);
    Console.WriteLine($"after Back: {services.Dialogs.Current?.GetType().Name}");
    Shot("pack-back", 400);
    ((Modal.ViewModels.Dialogs.ModpackVersionsViewModel)services.Dialogs.Current!).ShowChangesCommand.Execute(newest);
    changesVm = Until(() => services.Dialogs.Current is Modal.ViewModels.Dialogs.ModpackChangesViewModel { IsLoading: false } c ? c : null, 180)!;
    changesVm.InstallCommand.Execute(null);
    Until(() => flow.IsCompleted ? "done" : null, 300);
    Pump(1000);

    var jarsAfter = Directory.GetFiles(inst.Model.ModsDirectory, "*.jar").Length;
    var index = Modal.Core.Mods.ModInstaller.LoadIndex(inst.Model);
    var twice = index.Values.GroupBy(r => r.ProjectId).Where(g => g.Count() > 1).Select(g => g.First().Title).ToList();
    Console.WriteLine($"after update: version {(inst.Model.Config.ModpackVersionId == newest.Version.Id ? "is the newest" : "DIDN'T MOVE")}, {inst.Subtitle}, {jarsAfter} jars");
    Console.WriteLine($"  my mod kept: {File.Exists(ownMod)}, my pack kept: {File.Exists(ownPack)}, my options kept: {File.ReadAllText(options).Contains("my:setting")}");
    Console.WriteLine($"  projects there twice: {(twice.Count == 0 ? "none" : string.Join(", ", twice))}");
    Shot("pack-updated", 2000);
    return 0;
}

// `--links`: a project's link pasted into Discover's search: to its platform and tab and back, and names tidied.
if (args.Contains("--links"))
{
    vm.IsLinesLayout = true;
    vm.OpenDiscover();
    Pump(3000);
    var d = vm.Discover;
    void Report(string what) => Console.WriteLine($"{what}: {d.SelectedSource} · {d.SelectedCategory.Title} · {d.Results.OfType<Modal.ViewModels.Pages.ModResultViewModel>().Count()} results{(d.Results.OfType<Modal.ViewModels.Pages.ModResultViewModel>().FirstOrDefault() is { } r ? " · first: " + r.Title : "")}{(d.ErrorText is { } e ? " · " + e : "")}");
    d.SelectedSource = "CurseForge";
    Pump(1500);
    d.Query = "https://modrinth.com/mod/sodium";
    Pump(5000);
    Report("Modrinth link on CurseForge");
    Shot("links-modrinth", 300);
    d.Query = "iris";
    Pump(3000);
    Report("words again");
    d.SelectedSource = "Modrinth";
    Pump(2000);
    d.Query = "modrinth.com/modpack/fabulously-optimized";
    Pump(5000);
    Report("a modpack's link on Mods");
    d.Query = "lithium";
    Pump(4000);
    Report("words again");
    d.Query = "jei";
    Pump(4000);
    Console.WriteLine("names for 'jei': " + string.Join(" | ", d.Results.OfType<Modal.ViewModels.Pages.ModResultViewModel>().Take(6).Select(c => $"{c.Hit.Title} => {c.Title}")));
    Shot("links-tidy-names", 600);
    // A long name in the panel beside the results: cut at a word, whole in its tooltip
    if (d.Results.OfType<Modal.ViewModels.Pages.ModResultViewModel>().FirstOrDefault(c => c.Hit.Title.Length > 40) is { } longOne)
    {
        services.Settings.Current.DiscoverProjectPanel = true;
        d.OpenProject(longOne.Hit);
        Shot("links-panel-long-name", 5000);
    }
    return 0;
}

// `--tidy`: how project names and descriptions' badge rows come out (names that must stay as they are included).
if (args.Contains("--tidy"))
{
    foreach (var name in new[]
             {
                 "Sodium (Fabric)", "Jade 🔍 ((Neo)Forge)", "AppleSkin - Fabric/Forge", "Clumps Fabric/Forge", "Just Enough Items (JEI)",
                 "[ETF] Entity Texture Features", "Applied Energistics 2 (AE2)", "YetAnotherConfigLib (YACL)", "Cloth Config API (Fabric/Forge/NeoForge)",
                 "Architectury API (Fabric/Forge/NeoForge)", "Xaero's World Map (XWM)", "Roughly Enough Items (REI) [Fabric]", "Farmer's Delight [Forge]",
                 "Mouse Tweaks (Neo/Forge)", "Create Fabric", "Fabric API", "Kotlin for Forge", "Forge Config API Port", "Iris Shaders",
                 "Sodium Extra", "Mod Menu", "Not Enough Animations", "Continuity", "BetterF3 | Fabric & Quilt", "Lithium (Fabric Edition)",
                 "Create: Steam 'n' Rails", "FerriteCore ((Neo)Forge)", "Simple Voice Chat (SVC)", "Waystones [Fabric/Forge/NeoForge] (WS)",
                 "(Fabric)", "Terralith [1.20+]", "Distant Horizons (DH)",
             })
        Console.WriteLine($"{name,-48} -> {Modal.Core.Mods.ProjectNames.Tidy(name)}");

    Console.WriteLine();
    var bodies = new (string, string)[]
    {
        ("markdown badges", "[![CurseForge](https://cf.way2muchnoise.eu/x.svg)](https://curseforge.com/x) [![Modrinth](https://img.shields.io/x)](https://modrinth.com/x)\n\n# Sodium\nSodium is a powerful rendering engine."),
        ("html badges", "<p align=\"center\"><a href=\"https://discord.gg/x\"><img src=\"https://i.imgur.com/a.png\"></a> <a href=\"https://ko-fi.com/x\"><img src=\"https://i.imgur.com/b.png\"></a></p>\n<p>Adds farming.</p>"),
        ("one badge only", "[![Discord](https://img.shields.io/d)](https://discord.gg/x)\n\nA mod that does things."),
        ("banner then badges", "![banner](https://cdn/banner.png)\n\n[![a](https://img/a)](https://a) [![b](https://img/b)](https://b)\n\nText here."),
        ("text first", "Hello! [![a](https://img/a)](https://a) [![b](https://img/b)](https://b)"),
    };
    foreach (var (label, body) in bodies)
        Console.WriteLine($"[{label}]\n  {Modal.Core.Mods.DescriptionBadges.Trim(body).Replace("\n", "\\n")}");
    return 0;
}

// `--languages`: Settings › Languages in US and UK English, the words that change with it (Settings' own, a tag in
// Discover), and Discover's project icons with their edges; dark, and the picker in light too.
if (args.Contains("--languages"))
{
    vm.IsLinesLayout = true;
    string Words() => $"Themes: \"{(vm.Dialog as Modal.ViewModels.Pages.SettingsViewModel)?.Sections.First(s => s.Title == "Themes").Subtitle}\" | tag: \"{Modal.ViewModels.Pages.DiscoverTags.Label("optimization")}\" | {Modal.Services.Spelling.Apply("Minimize while playing")}";
    foreach (var uk in new[] { false, true })
    {
        Modal.Services.Spelling.Use(uk ? Modal.Services.EnglishVariant.UK : Modal.Services.EnglishVariant.US);
        vm.OpenSettings("Languages");
        Shot($"languages-{(uk ? "uk" : "us")}", 1200);
        Console.WriteLine($"{(uk ? "UK" : "US")}: {Words()}");
        vm.OpenSettings("Game");
        Shot($"languages-game-{(uk ? "uk" : "us")}", 600);
        services.Dialogs.Current?.Dismiss();
        Pump(400);
    }
    // Picking one in Settings: the words on screen change with it
    vm.OpenSettings("Languages");
    Pump(800);
    var settingsVm = (Modal.ViewModels.Pages.SettingsViewModel)vm.Dialog!; settingsVm.PickLanguageCommand.Execute(settingsVm.Languages[0]);
    Shot("languages-picked-us", 800);
    Console.WriteLine($"picked US: {Words()}");
    ThemeService.Apply(ThemePreference.Light);
    Shot("languages-light", 1000);
    ThemeService.Apply(ThemePreference.Dark);
    services.Dialogs.Current?.Dismiss();
    vm.OpenDiscover();
    Shot("languages-discover-icons", 4000);
    return 0;
}

// `--icon-variants drafts.json`: drafts of a Modal icon side by side, to choose between: each large (its corners and
// gaps), at 24, 18 and 16 (the sizes it's used at), and as a Discover tab (the icon beside its word), dark and light.
if (args.Contains("--icon-variants"))
{
    var file = args[Array.IndexOf(args, "--icon-variants") + 1];
    using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
    var drafts = doc.RootElement.EnumerateObject().ToList();
    foreach (var light in new[] { false, true })
    {
        ThemeService.Apply(light ? ThemePreference.Light : ThemePreference.Dark);
        Avalonia.Media.IBrush ThemeBrush(string key) =>
            Application.Current!.TryGetResource(key, Application.Current.ActualThemeVariant, out var value) && value is Avalonia.Media.IBrush b ? b : Avalonia.Media.Brushes.Gray;
        var text = ThemeBrush("ModalTextBrush");
        var secondary = ThemeBrush("ModalTextSecondaryBrush");
        var rows = new StackPanel { Spacing = 18, Margin = new Thickness(28) };
        foreach (var draft in drafts)
        {
            var stroke = draft.Value.GetProperty("stroke").GetString();
            var fill = draft.Value.GetProperty("fill").GetString();
            var row = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 28 };
            row.Children.Add(new TextBlock { Text = draft.Name, Width = 90, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Foreground = secondary, FontSize = 12 });
            row.Children.Add(new Border
            {
                Width = 136, Height = 136, BorderThickness = new Thickness(1), BorderBrush = ThemeBrush("ModalBorderBrush"),
                Child = new VariantIcon(stroke, fill, 120) { Brush = text, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center },
            });
            foreach (var size in new[] { 48.0, 24, 18, 16 })
                row.Children.Add(new VariantIcon(stroke, fill, size) { Brush = text, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
            // As a Discover tab: the selected one (text colour) and another (secondary), 15 beside a 13.5 word
            foreach (var (brush, word) in new[] { (text, "Mods"), (secondary, "Mods") })
            {
                var tab = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 7, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
                tab.Children.Add(new VariantIcon(stroke, fill, 15) { Brush = brush, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
                tab.Children.Add(new TextBlock { Text = word, FontSize = 13.5, FontWeight = Avalonia.Media.FontWeight.Medium, Foreground = brush, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
                row.Children.Add(tab);
            }
            rows.Children.Add(row);
        }
        var sheet = new Window { Width = 900, Height = 60 + drafts.Count * 154, Content = rows };
        sheet.Show();
        Pump(400);
#pragma warning disable CS0618
        sheet.CaptureRenderedFrame()?.Save(Path.Combine(output, $"variants-{(light ? "light" : "dark")}.png"));
#pragma warning restore CS0618
        Console.WriteLine("saved " + Path.Combine(output, $"variants-{(light ? "light" : "dark")}.png"));
        sheet.Close();
    }
    return 0;
}

// `--cf-key`: CurseForge's key, asked for in Discover: as it opens, with a copied key offered, and a refused key; in
// Lines and Cards. (The refusal is CurseForge's own answer to a made-up key, so it needs the internet.)
if (args.Contains("--cf-key"))
{
    services.Settings.CurseForgeApiKey = null;
    foreach (var lines in new[] { true, false })
    {
        vm.IsLinesLayout = lines;
        var tag = lines ? "lines" : "cards";
        vm.OpenDiscover();
        vm.Discover.SelectedSource = "Modrinth";
        Shot($"cf-key-before-{tag}", 1200); // the bar as it is on Modrinth, to compare
        vm.Discover.SelectedSource = "CurseForge";
        Shot($"cf-key-{tag}", 1500);
        if (!lines) continue;
        // Leaving the field checks it: a short key (too short to be checked as it's typed), then focus elsewhere
        if (window.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.Name == "KeyField") is { } keyField)
        {
            keyField.Focus();
            vm.Discover.CurseForgeKeyInput = "abc123";
            Pump(300);
            Console.WriteLine($"short key typed: checking = {vm.Discover.IsValidatingKey}");
            window.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.IsEffectivelyVisible && s.Focusable).Focus();
            Pump(200);
            var leftWaited = 0;
            while (vm.Discover.IsValidatingKey && leftWaited < 15000) { Pump(250); leftWaited += 250; }
            Console.WriteLine($"after leaving the field: error = {vm.Discover.KeyError ?? "(none)"}");
            vm.Discover.CurseForgeKeyInput = "";
        }
        vm.Discover.CopiedKey = "$2a$10$" + new string('x', 49) + "Q7vZ";
        Shot("cf-key-copied", 500);
        vm.Discover.CopiedKey = null;
        vm.Discover.CurseForgeKeyInput = "not-a-real-key-" + new string('7', 30);
        Pump(1000); // checked once the typing's stopped for a moment
        var waited = 0;
        while (vm.Discover.IsValidatingKey && waited < 15000) { Pump(250); waited += 250; }
        Console.WriteLine($"refused key: error = {vm.Discover.KeyError ?? "(none)"}");
        Shot("cf-key-refused", 300);
        vm.Discover.IsKeyRevealed = true;
        Shot("cf-key-revealed", 300);
        vm.Discover.CurseForgeKeyInput = "";
        vm.Discover.IsKeyRevealed = false;
    }
    return 0;
}

// `--nav-click`: a sidebar page pressed and let go with the mouse, a frame every few milliseconds through it.
if (args.Contains("--flags"))
{
    // Every language's flag tile, big and at the size Settings shows them
    var sheet = new WrapPanel { Margin = new Thickness(24) };
    foreach (var country in new[] { "US", "GB", "ES", "FR", "CA", "DE", "AT", "CH", "PT", "BR", "HU", "NL", "SE", "FI", "CZ", "BG", "SK", "SI" })
        sheet.Children.Add(new StackPanel
        {
            Margin = new Thickness(10), Spacing = 6,
            Children =
            {
                new Modal.Controls.FlagTile { Country = country, Width = 120, Height = 120 },
                new Modal.Controls.FlagTile { Country = country, Width = 60, Height = 60, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left },
            },
        });
    window.Content = sheet;
    Shot("flags", 600);
    return 0;
}

if (args.Contains("--nav-drag"))
{
    // Moving a sidebar page: picked up (lifted), dragged past two others, pulled past the end (it gives), let go
    // (glides in), and the order after. Reduce motion off, as the player has it.
    vm.IsLinesLayout = true;
    vm.ReduceMotion = false;
    vm.OpenHome();
    Pump(2500);
    var navList = window.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "NavList");
    string Order() => string.Join(", ", Enumerable.Range(0, navList.ItemCount).Select(i => (navList.ContainerFromIndex(i)?.DataContext as NavItem)?.Title));
    Console.WriteLine("before: " + Order());
    var item = navList.ContainerFromIndex(1)!;
    var at = item.TranslatePoint(new Point(40, item.Bounds.Height / 2), window) ?? default;
    var slot = navList.ContainerFromIndex(2)!.Bounds.Y - item.Bounds.Y;
    window.MouseMove(at);
    window.MouseDown(at, Avalonia.Input.MouseButton.Left);
    for (var step = 1; step <= 10; step++)
    {
        window.MouseMove(at + new Vector(0, slot * 2.1 * step / 10));
        Pump(16);
    }
    Shot("navdrag-1-lifted", 300);
    Console.WriteLine($"lifted: {item.Classes.Contains("dragging")}, scale layer {item.GetVisualDescendants().OfType<Panel>().FirstOrDefault(p => p.Name == "PART_Lift")?.RenderTransform}");
    window.MouseMove(at + new Vector(0, slot * 12));
    Shot("navdrag-2-pulled-past-end", 300);
    Console.WriteLine($"pulled 12 places down: moved {item.RenderTransform?.Value.M32:0} px for {(navList.ItemCount - 2) * slot:0} px to the last place");
    window.MouseMove(at + new Vector(0, slot * 2.1));
    Pump(300);
    window.MouseUp(at + new Vector(0, slot * 2.1), Avalonia.Input.MouseButton.Left);
    Shot("navdrag-3-settling", 90);
    Shot("navdrag-4-settled", 600);
    Console.WriteLine("after: " + Order());
    return 0;
}

if (args.Contains("--nav-click"))
{
    vm.IsLinesLayout = true;
    vm.OpenHome();
    Pump(2500);
    var navList = window.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "NavList");
    var target = navList.ContainerFromIndex(1)!;
    var at = target.TranslatePoint(new Point(40, target.Bounds.Height / 2), window) ?? default;
    window.MouseMove(at);
    Shot("nav-0-hover", 400);
    window.MouseDown(at, Avalonia.Input.MouseButton.Left);
    Shot("nav-1-pressed", 60);
    Console.WriteLine($"while held: list cursor {navList.Cursor?.ToString() ?? "(none: the arrow)"}, item cursor {target.Cursor}");
    window.MouseUp(at, Avalonia.Input.MouseButton.Left);
    for (var i = 0; i < 6; i++) Shot($"nav-2-released-{i}", 40);

    // The Settings button at the sidebar's foot: a plain button
    var settingsButton = window.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("nav") && b.Classes.Contains("navtip"));
    var sat = settingsButton.TranslatePoint(new Point(40, settingsButton.Bounds.Height / 2), window) ?? default;
    window.MouseMove(sat);
    Shot("nav-3-settings-hover", 400);
    window.MouseDown(sat, Avalonia.Input.MouseButton.Left);
    Shot("nav-4-settings-pressed", 60);
    window.MouseUp(sat, Avalonia.Input.MouseButton.Left);
    Shot("nav-5-settings-released", 60);
    return 0;
}

// `--logo-png [size]`: Modal's logo alone on a transparent square, as a PNG (for Discord's art assets and the like).
if (args.Contains("--logo-png"))
{
    var at = Array.IndexOf(args, "--logo-png");
    var size = at + 1 < args.Length && int.TryParse(args[at + 1], out var s) ? s : 1024;
    var logo = new Modal.UI.Controls.ModalLogo { Width = size, Height = size };
    logo.Measure(new Size(size, size));
    logo.Arrange(new Rect(0, 0, size, size));
    using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(size, size));
    bitmap.Render(logo);
    var file = Path.Combine(output, "modal-logo.png");
#pragma warning disable CS0618
    bitmap.Save(file);
#pragma warning restore CS0618
    Console.WriteLine("saved " + file);
    return 0;
}

// `--discord`: Discord's status against a stand-in Discord on a pipe of its own (a real one is left alone): connecting,
// what a game and the idle line send, each screen's own line, Discord going away; then Settings › Discord.
if (args.Contains("--discord"))
{
    Modal.Core.Discord.DiscordIpc.PipeName = $"modal-test-discord-{Environment.ProcessId}-";
    var pipeName = Modal.Core.Discord.DiscordIpc.PipeName + "0";
    var sent = new System.Collections.Concurrent.ConcurrentQueue<string>();
    var refuse = false;
    var stopFake = new CancellationTokenSource();

    async Task<(int Op, string Body)> ReadFrame(Stream s, CancellationToken ct)
    {
        var head = new byte[8];
        await s.ReadExactlyAsync(head, ct);
        var body = new byte[System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(4))];
        await s.ReadExactlyAsync(body, ct);
        return (System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(head), System.Text.Encoding.UTF8.GetString(body));
    }
    async Task WriteFrame(Stream s, int op, string json)
    {
        var body = System.Text.Encoding.UTF8.GetBytes(json);
        var frame = new byte[8 + body.Length];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(frame, op);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4), body.Length);
        body.CopyTo(frame, 8);
        await s.WriteAsync(frame);
        await s.FlushAsync();
    }
    var fake = Task.Run(async () =>
    {
        while (!stopFake.IsCancellationRequested)
        {
            await using var pipe = new System.IO.Pipes.NamedPipeServerStream(pipeName, System.IO.Pipes.PipeDirection.InOut, 4,
                System.IO.Pipes.PipeTransmissionMode.Byte, System.IO.Pipes.PipeOptions.Asynchronous);
            try { await pipe.WaitForConnectionAsync(stopFake.Token); }
            catch { break; }
            try
            {
                await ReadFrame(pipe, stopFake.Token); // the handshake
                if (refuse)
                {
                    await WriteFrame(pipe, 2, """{"code":4000,"message":"Invalid Client ID"}""");
                    continue;
                }
                await WriteFrame(pipe, 1, """{"cmd":"DISPATCH","evt":"READY","data":{"v":1,"user":{"username":"tester","global_name":"Tester"}}}""");
                while (true)
                {
                    var (_, body) = await ReadFrame(pipe, stopFake.Token);
                    sent.Enqueue(System.Text.Json.Nodes.JsonNode.Parse(body)?["args"]?["activity"]?.ToJsonString() ?? "null");
                    await WriteFrame(pipe, 1, """{"cmd":"SET_ACTIVITY","evt":null,"data":null}""");
                }
            }
            catch
            {
                // the client left, or the stand-in is closing
            }
        }
    });

    var presence = services.Presence;
    var d = services.Settings.Current.Discord;
    void Step(string what, int ms = 900)
    {
        Pump(ms);
        var last = sent.LastOrDefault() ?? "(nothing sent)";
        Console.WriteLine($"{what}: {presence.Status}{(presence.StatusDetail is { } detail ? " (" + detail + ")" : "")} | {last}");
    }

    d.Enabled = true;
    presence.Refresh();
    Step("turned on, nothing running");
    var game = services.InstanceStore.All.First();
    presence.GameStarted(game, DateTimeOffset.Now, "play.example.net", null);
    Step("playing on a server");
    presence.GameStarted(game, DateTimeOffset.Now, null, null);
    Step("playing, no server");
    d.Details = "{modpack}";
    presence.Refresh();
    Step("a line with nothing known");
    d.Details = DiscordPresenceSettings.DefaultDetails;
    d.ShowElapsed = false;
    presence.Refresh();
    Step("no time");
    presence.GameEnded(game);
    Step("game closed");
    d.ShowWhileIdle = true;
    presence.Refresh();
    Step("idle line on");
    // Each screen says its own line (or the one for anywhere); quick clicks through pages change it once.
    d.ScreenTexts["discover"] = "Browsing {screen}";
    vm.OpenDiscover();
    Step("on Discover", 2200);
    vm.OpenLibrary();
    Step("on Instances (no line of its own)", 2200);
    vm.OpenSkins();
    vm.OpenDiscover();
    Step("quickly through Skins back to Discover", 2200);
    vm.OpenSettings("Discord");
    Step("in Settings", 2200);
    services.Dialogs.Current?.Dismiss();
    Pump(600);
    d.ScreenTexts["discover"] = "Browsing {screen}";

    d.ShowElapsed = true;
    presence.GameStarted(game, DateTimeOffset.Now.AddMinutes(-12), null, null);
    vm.OpenSettings("Discord");
    Shot("discord-settings", 1500);
    if (window.GetVisualDescendants().OfType<Modal.Views.Pages.SettingsView>().FirstOrDefault() is { } settingsView
        && settingsView.GetVisualDescendants().OfType<ScrollViewer>().Where(s => s.IsEffectivelyVisible && s.Extent.Height > s.Viewport.Height + 1)
            .OrderByDescending(s => s.Extent.Height).FirstOrDefault() is { } settingsScroll)
    {
        settingsScroll.Offset = new Vector(0, settingsScroll.Extent.Height);
        Shot("discord-settings-end", 600);
    }
    services.Dialogs.Current?.Dismiss();
    vm.IsLinesLayout = false;
    vm.OpenSettings("Discord");
    Shot("discord-settings-cards", 1500);
    services.Dialogs.Current?.Dismiss();

    stopFake.Cancel();
    presence.Refresh();
    Step("Discord closed", 7000); // a pipe that's going away is given 5 s to answer
    d.Enabled = false;
    presence.Refresh();
    Step("turned off");
    services.Settings.Current.Discord = new DiscordPresenceSettings();
    services.Settings.Save();
    return 0;
}

// `--first-instance`: the tour's "Make your first instance" step: the choices, made (there in the Modal beside it),
// the sign-in step naming it, and the tour ending with it in the real library.
if (args.Contains("--first-instance"))
{
    services.Settings.Current.ReduceMotion = false;
    vm.ReduceMotion = false;
    Modal.UI.Controls.Motion.IsEnabled = true;
    window.Activate();
    var tour = vm.Onboarding!;
    Pump(1500);
    tour.Index = 3;
    Shot("first-1-choices", 1600);
    tour.FirstName = "Diamond Hunters";
    tour.SelectedPlayStyle = "With mods";
    Shot("first-1b-default-icon", 400);
    {
        var png = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Modal", "Assets", "performized-icon.png"));
        typeof(OnboardingViewModel).GetField("_firstPicture", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(tour, ((byte[], string)?)(png, ".png"));
        using var ms = new MemoryStream(png);
        tour.FirstPicturePreview = Avalonia.Media.Imaging.Bitmap.DecodeToWidth(ms, 96);
        tour.SelectedIconStyle = "Custom";
    }
    Shot("first-2-picked", 600);
    tour.CreateFirstCommand.Execute(null);
    var until = DateTime.Now.AddSeconds(20);
    while (tour.IsCreatingFirst || (!tour.HasFirst && tour.FirstError is null && DateTime.Now < until)) Pump(200);
    Console.WriteLine($"made: {tour.First}; error: {tour.FirstError}");
    Shot("first-3-made", 1600);
    Console.WriteLine($"demo library: {string.Join(", ", tour.Demo!.Library.Items.Select(i => i.Name))}");
    tour.NextCommand.Execute(null);
    Shot("first-4-sign-in", 1600);
    Console.WriteLine($"sign-in text: {tour.SignInText}; steps [{string.Join(" ", tour.Marks.Select(d => d.IsCurrent ? $"[{d.Name}]" : d.IsDone ? d.Name + "✓" : d.Name))}]");
    window.Height = 560;
    tour.Index = 3;
    tour.ChangeFirstCommand.Execute(null);
    Shot("first-4b-short-window", 1600);
    window.Height = 780;
    tour.CreateFirstCommand.Execute(null);
    until = DateTime.Now.AddSeconds(20);
    while (tour.IsCreatingFirst || (!tour.HasFirst && DateTime.Now < until)) Pump(200);
    tour.Index = 4;
    var before = vm.Library.Items.Count;
    tour.SkipCommand.Execute(null);
    Pump(1500);
    var mine = vm.Library.Items.FirstOrDefault(i => i.Name == "Diamond Hunters");
    Console.WriteLine($"after the tour: library {before} → {vm.Library.Items.Count}; made: {mine?.Name} {mine?.LoaderName} {mine?.GameVersion} icon {mine?.Icon}");
    Shot("first-5-after", 900);
    // The sidebar's "Check for updates": as usual, then blue with a newer Modal out
    vm.OpenHome();
    Shot("updates-1-none", 900);
    Console.WriteLine($"update button: available {vm.Update.IsUpdateAvailable}, tip \"{vm.Update.UpdateTip}\"");
    vm.Update.PackageUpdate = "1.2.6";
    Shot("updates-2-available", 900);
    Console.WriteLine($"update button: available {vm.Update.IsUpdateAvailable}, tip \"{vm.Update.UpdateTip}\"");
    vm.Update.PackageUpdate = null;
    vm.SidebarWidth = MainWindowViewModel.CompactSidebarWidth;
    vm.Update.PackageUpdate = "1.2.6";
    Shot("updates-3-compact", 900);
    vm.Update.PackageUpdate = null;
    if (mine is not null) { services.InstanceStore.Remove(mine); services.Instances.Delete(mine.Model); }
    window.Close();
    return 0;
}

// `--onboarding`: the welcome tour on a first start: its four steps (→ to go on), narrow and light, and skipping it.
// With `--accounts`, someone's signed in already: the last step says so and leads into Modal.
if (args.Contains("--onboarding"))
{
    services.Settings.Current.ReduceMotion = false;
    vm.ReduceMotion = false;
    Modal.UI.Controls.Motion.IsEnabled = true;
    window.Activate();
    var tour = vm.Onboarding!;
    Console.WriteLine($"first start: tour {vm.HasOnboarding}, open {vm.IsOnboardingOpen}, working Modal {tour.Demo is not null}");
    Shot("onboarding-1", 2500);

    // The working Modal beside the words: its own pages, its sample instances and screenshots, a real search, a
    // made instance, and Play going through its stages and starting nothing.
    if (tour.Demo is { } demo)
    {
        Console.WriteLine($"working Modal: instances [{vmInstances(demo)}]; the real Modal's: [{vmInstances(vm)}]");
        demo.OpenPage(demo.Screenshots);
        Shot("onboarding-1b-demo-screenshots", 2500);
        Console.WriteLine($"working Modal's screenshots: {demo.Screenshots.Summary}");
        demo.OpenDiscover();
        demo.Discover.Query = "shaders";
        Shot("onboarding-1c-demo-search", 5000);
        Console.WriteLine($"working Modal's search \"shaders\": {demo.Discover.Results.Count} results");
        var demoInstance = demo.Library.Items.First();
        demo.OpenInstance(demoInstance);
        demoInstance.PlayCommand.Execute(null);
        Shot("onboarding-1d-demo-playing", 2600);
        Console.WriteLine($"working Modal's Play: {demoInstance.State}, \"{demoInstance.Stage}\" {demoInstance.Progress:0}%");
        Pump(6000);
        Console.WriteLine($"... then {demoInstance.State}; games running: {System.Diagnostics.Process.GetProcessesByName("javaw").Length + System.Diagnostics.Process.GetProcessesByName("java").Length} java processes (the player's own included)");
        Shot("onboarding-1e-demo-running", 300);
        var demoServicesField = typeof(OnboardingViewModel).GetField("_demoServices", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var demoServices = (AppServices)demoServicesField.GetValue(tour)!;
        var root = demoServices.Paths.Root;
        var folders = Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories).Select(d => Path.GetRelativePath(root, d)).Where(d => !d.Contains("screenshots")).OrderBy(d => d).ToList();
        var jsons = Directory.EnumerateFiles(root, "*.json", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(root, f)).ToList();
        Console.WriteLine($"after Play: {folders.Count} folders, e.g. {string.Join(", ", folders.Where(f => f.StartsWith("versions") || f.StartsWith("natives") || f.Contains("minecraft\\")).Take(12))}");
        Console.WriteLine($"JSON files in it (the sample instances' own config and mod lists only): {string.Join(", ", jsons)}");
        demoInstance.StopCommand.Execute(null);
        Pump(300);
        Console.WriteLine($"Stop: {demoInstance.State}, played {demoInstance.PlaytimeText}");
        var made = demo.Library.Items.Count;
        demoServices.InstanceStore.Add(demoServices.Instances.Create("Made in the tour", "1.21.4", Modal.Core.Loaders.LoaderType.Fabric, "0.16.10"));
        Pump(300);
        Console.WriteLine($"made an instance in the working Modal: {made} → {demo.Library.Items.Count}; the real Modal still has {vm.Library.Items.Count}; its folder {demoServices.Paths.Root}");
        tour.Index = 0;
        Pump(800);
    }

    static string vmInstances(MainWindowViewModel m) => string.Join(", ", m.Library.Items.Select(i => i.Name));
    // Mid-way into step 2, to see the pieces coming in
    window.KeyPress(Avalonia.Input.Key.Right, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.ArrowRight, null);
    Console.WriteLine($"→ : step {tour.Index + 1}");
    Shot("onboarding-2a-coming-in", 120);
    Shot("onboarding-2", 1400);
    tour.NextCommand.Execute(null);
    Shot("onboarding-3", 1600);
    tour.NextCommand.Execute(null);
    Shot("onboarding-4", 1800);
    Console.WriteLine($"step 4: skip shown {tour.ShowSkip}, signed in {tour.HasAccount}, steps [{string.Join(" ", tour.Marks.Select(d => d.IsCurrent ? $"[{d.Name}]" : d.IsDone ? d.Name + "✓" : d.Name))}]");
    window.KeyPress(Avalonia.Input.Key.Left, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.ArrowLeft, null);
    Pump(200);
    Console.WriteLine($"← : step {tour.Index + 1}");
    tour.NextCommand.Execute(null);

    // Narrow: the pictures step aside.
    window.Width = 940;
    Shot("onboarding-5-narrow", 1200);
    // Large: the picture grows with the window, and keeps to its side.
    window.Width = 1680;
    window.Height = 1020;
    tour.Index = 1;
    Shot("onboarding-5b-large", 1600);
    window.Width = 1200;
    window.Height = 780;
    tour.Index = 3;

    // Light.
    services.Settings.Current.Theme = Modal.Core.Settings.ThemePreference.Light;
    ThemeService.Apply(services.Settings.Current.Theme);
    tour.Index = 0;
    Shot("onboarding-6-light", 1600);
    tour.Index = 2;
    Shot("onboarding-7-light-play", 1600);
    services.Settings.Current.Theme = Modal.Core.Settings.ThemePreference.Dark;
    ThemeService.Apply(services.Settings.Current.Theme);

    // Appearance: picking Lines there puts the whole window (the picture's Modal too) in lines, and saves it.
    tour.Index = 2;
    Pump(800);
    tour.SelectedLayout = "Lines";
    Shot("onboarding-3b-picked-lines", 1200);
    Console.WriteLine($"picked Lines: saved {services.Settings.Current.LinesLayout}, window {vm.IsLinesLayout}");
    tour.SelectedTheme = "Light";
    Shot("onboarding-3c-picked-light", 1200);
    tour.SelectedTheme = "Dark";
    tour.SelectedLayout = "Cards";
    Pump(400);

    // Lines: the picture's Modal drawn in lines too.
    vm.IsLinesLayout = true;
    tour.Index = 0;
    Shot("onboarding-7b-lines", 1600);
    tour.Index = 1;
    Shot("onboarding-7c-lines-discover", 1600);
    tour.Index = 2;
    Shot("onboarding-7d-lines-play", 1600);
    tour.Index = 3;
    Shot("onboarding-7e-lines-account", 1600);
    vm.IsLinesLayout = false;
    tour.Index = 3;
    Pump(800);

    // Signing in, right in the tour (its states set directly: nothing goes to Microsoft).
    if (!tour.HasAccount)
    {
        var inline = Modal.ViewModels.Dialogs.LoginViewModel.Inline(services);
        tour.Login = inline;
        inline.UserCode = "QX7K-M2PA";
        inline.VerificationUri = "microsoft.com/link";
        inline.Step = Modal.ViewModels.Dialogs.LoginStep.DeviceCode;
        Shot("onboarding-4b-code", 700);
        inline.ErrorText = "Couldn't reach Microsoft. Check your internet connection and try again.";
        inline.Step = Modal.ViewModels.Dialogs.LoginStep.Error;
        Shot("onboarding-4c-error", 500);
        tour.Login = null;
        Pump(200);
    }

    if (tour.HasAccount) tour.DoneCommand.Execute(null);
    else tour.SkipCommand.Execute(null);
    Shot("onboarding-8-closing", 150);
    Pump(700);
    Console.WriteLine($"after {(tour.HasAccount ? "Start playing" : "Skip")}: tour {vm.HasOnboarding}, remembered {services.Settings.Current.OnboardingDone}, page {vm.CurrentPage.GetType().Name}, working Modal gone {tour.Demo is null}, its folder gone {!Directory.Exists(Path.Combine(Path.GetTempPath(), "modal-tour-" + Environment.ProcessId))}");
    Shot("onboarding-9-after", 300);
    return 0;
}

// `--hover`: the sidebar's gliding highlights, where tooltips come out, Discover's right-click menu, one-colour themes.
if (args.Contains("--hover"))
{
    services.Settings.Current.ReduceMotion = false;
    vm.ReduceMotion = false;
    Modal.UI.Controls.Motion.IsEnabled = true;
    window.Activate();
    Pump(800);
    Point Mid(Control c) => c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), window) ?? default;
    var tipProperty = typeof(ToolTip).GetField("ToolTipProperty", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)?.GetValue(null) as AvaloniaProperty;

    // The sidebar dragged narrow: each page's name beside its icon, sliding out from the sidebar's edge.
    var sidebarWidth = vm.SidebarWidth;
    vm.SidebarWidth = 72;
    Pump(500);
    var navTip = window.GetVisualDescendants().OfType<Panel>().First(p => p.Classes.Contains("navtip") && p.IsEffectivelyVisible && ToolTip.GetTip(p) as string == "Discover");
    window.MouseMove(Mid(navTip));
    ToolTip.SetIsOpen(navTip, true);
    var navTipControl = tipProperty is null ? null : navTip.GetValue(tipProperty) as ToolTip;
    // Coming in: its opacity only rises (a blink would show it dropping back to 0 partway).
    var fades = new List<string>();
    var fadeWatch = System.Diagnostics.Stopwatch.StartNew();
    while (fadeWatch.ElapsedMilliseconds < 350)
    {
        Pump(15);
        var frameOpacity = navTipControl?.GetVisualDescendants().OfType<Panel>().FirstOrDefault(p => p.Name == "PART_Frame")?.Opacity;
        fades.Add($"{frameOpacity:0.00}");
    }
    Console.WriteLine($"narrow sidebar tip fading in: {string.Join(" ", fades)}");
    Console.WriteLine($"narrow sidebar, '{ToolTip.GetTip(navTip)}': open {ToolTip.GetIsOpen(navTip)}, placement {ToolTip.GetPlacement(navTip)}, delay {ToolTip.GetShowDelay(navTip)} ms, classes [{string.Join(" ", navTipControl?.Classes ?? new Classes())}]");
    if (navTipControl is { } shownNav)
    {
        var tipLeft = shownNav.PointToScreen(default);
        var sidebarRight = window.GetVisualDescendants().OfType<Modal.UI.Controls.SquircleBorder>().First(b => b.Classes.Contains("sidebar")).PointToScreen(new Point(72, 0));
        var rowMid = navTip.PointToScreen(new Point(0, navTip.Bounds.Height / 2));
        Console.WriteLine($"  tooltip left {tipLeft.X} vs sidebar edge {sidebarRight.X}; tooltip middle y {tipLeft.Y + shownNav.Bounds.Height / 2:0} vs row middle y {rowMid.Y}");
    }
    Shot("hover-1-narrow-sidebar", 100);
    ToolTip.SetIsOpen(navTip, false);
    vm.SidebarWidth = sidebarWidth;
    Pump(400);

    // A tooltip: above its button, centred on it.
    vm.OpenHome();
    Pump(1500);
    var tipped = window.GetVisualDescendants().OfType<Button>().First(b => b.IsEffectivelyVisible && ToolTip.GetTip(b) is string && b.Bounds.Width < 80
                                                                          && b.TranslatePoint(default, window)?.Y > 120);
    window.MouseMove(Mid(tipped));
    Pump(1200);
    // (Headless, the tooltip service may not open it by itself: opened directly, as the service would.)
    if (!ToolTip.GetIsOpen(tipped)) ToolTip.SetIsOpen(tipped, true);
    Pump(400);
    // (The tooltip control itself is kept on its owner in an internal property.)
    var tipControl = tipProperty is null ? null : tipped.GetValue(tipProperty) as ToolTip;
    Console.WriteLine($"tooltip on '{ToolTip.GetTip(tipped)}': open {ToolTip.GetIsOpen(tipped)}, placement {ToolTip.GetPlacement(tipped)}, classes [{string.Join(" ", tipControl?.Classes ?? new Classes())}]");
    if (tipControl is { } shown && TopLevel.GetTopLevel(shown) is { } root && root != window)
    {
        var tipTop = shown.PointToScreen(default);
        var buttonTop = tipped.PointToScreen(default);
        Console.WriteLine($"  tooltip bottom {tipTop.Y + shown.Bounds.Height * root.RenderScaling:0} vs button top {buttonTop.Y:0}; tooltip centre x {tipTop.X + shown.Bounds.Width / 2:0} vs button centre x {buttonTop.X + tipped.Bounds.Width / 2:0}");
    }
    Shot("hover-1b-tooltip-above", 100);
    window.MouseMove(new Point(600, 700));
    Pump(300);

    // Discover: right-click a result.
    vm.OpenDiscover();
    Pump(3000);
    vm.Discover.Query = "sodium";
    Pump(3500);
    var card = window.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("row-host") && b.IsEffectivelyVisible);
    window.MouseMove(Mid(card));
    window.MouseDown(Mid(card), Avalonia.Input.MouseButton.Right);
    window.MouseUp(Mid(card), Avalonia.Input.MouseButton.Right);
    Shot("hover-2-project-menu", 600);
    var menu = card.ContextFlyout is { } flyout ? flyout.IsOpen : false;
    Console.WriteLine($"right-click menu open: {menu}");
    card.ContextFlyout?.Hide();
    Pump(200);

    // One colour: a few colours, dark and light, and how they read.
    foreach (var hex in new[] { "#5CC8FF", "#FF3B30", "#22C55E", "#8B5CF6", "#FFD60A", "#808080", "#0A2A6B" })
        foreach (var light in new[] { false, true })
        {
            var t = Modal.Services.ThemePalette.FromSeed(Modal.Services.ThemePalette.Parse(hex), light);
            var bg = Modal.Services.ThemePalette.Parse(t.Background);
            var text = Modal.Services.ThemePalette.Contrast(Modal.Services.ThemePalette.Parse(t.Text), bg);
            var secondary = Modal.Services.ThemePalette.Contrast(Modal.Services.ThemePalette.Parse(t.SecondaryText), Modal.Services.ThemePalette.Parse(t.Surface));
            var accent = Modal.Services.ThemePalette.Contrast(Modal.Services.ThemePalette.Parse(t.Accent), bg);
            Console.WriteLine($"{hex} {(light ? "light" : "dark ")}: accent {t.Accent} bg {t.Background} sidebar {t.Sidebar} surface {t.Surface} border {t.Border} text {t.Text} 2nd {t.SecondaryText} | text {text:0.0}:1, 2nd {secondary:0.0}:1, accent {accent:0.0}:1");
        }

    vm.OpenSettings("Themes");
    var themeSettings = (SettingsViewModel)services.Dialogs.Current!;
    themeSettings.ThemesPage.CreateCommand.Execute(null);
    var draft = themeSettings.ThemesPage.Editor!;
    draft.Seed.Set("#8B5CF6", notify: true);
    Pump(300);
    var editorScroller = window.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "SectionScroller");
    editorScroller.Offset = new Vector(0, 330);
    Shot("hover-3-one-colour", 500);
    draft.SelectedBase = "Light";
    Pump(300);
    Shot("hover-4-one-colour-light", 500);
    Console.WriteLine($"one colour (light, violet): accent {draft.Accent.Hex}, background {draft.Background.Hex}; mode {draft.SelectedMode}");
    draft.CancelCommand.Execute(null);
    themeSettings.DismissCommand.Execute(null);
    Pump(300);
    return 0;
}

// `--panelclose`: clicking the project that's open beside the results closes it; another one swaps it.
if (args.Contains("--panelclose"))
{
    var d = vm.Discover;
    vm.OpenDiscover();
    Pump(3000);
    d.Query = "sodium";
    Pump(3500);
    var cards = d.Results.OfType<ModResultViewModel>().Take(2).ToList();
    cards[0].OpenCommand.Execute(null);
    Pump(400);
    Console.WriteLine($"first click: panel {d.IsPanelOpen} ({d.PanelProject?.Title})");
    cards[1].OpenCommand.Execute(null);
    Pump(400);
    Console.WriteLine($"another card: panel {d.IsPanelOpen} ({d.PanelProject?.Title})");
    cards[1].OpenCommand.Execute(null);
    Pump(400);
    Console.WriteLine($"same card again: panel {d.IsPanelOpen} (closed expected), marked {cards[1].IsOpenInPanel}");

    // Closing slides the project out as it was, not an empty skeleton; once out of sight it's let go.
    services.Settings.Current.ReduceMotion = false;
    Modal.Controls.Collapsible.Animate = true;
    cards[0].OpenCommand.Execute(null);
    Pump(4000);
    var content = window.GetVisualDescendants().OfType<Modal.Views.Pages.ProjectPanelView>().First();
    var shown = d.PanelProject;
    Shot("panelclose-0-open", 100);
    d.ClosePanelCommand.Execute(null);
    // (The headless clock runs the slide out within a frame, so this looks as it starts rather than halfway.)
    var slide = window.GetVisualDescendants().OfType<Modal.Controls.SlideIn>().First(s => s.Name == "ProjectSlide");
    Console.WriteLine($"closing: still shows the project {ReferenceEquals(content.DataContext, shown) && shown is not null}, still in sight {slide.Child?.IsVisible}, "
        + $"skeletons showing {content.GetVisualDescendants().OfType<Modal.UI.Controls.Skeleton>().Count(s => s.IsEffectivelyVisible)}");
    Pump(500);
    Console.WriteLine($"closed: content let go {content.DataContext is null}");
    cards[1].OpenCommand.Execute(null);
    Pump(200);
    Console.WriteLine($"opened again: shows the new project {ReferenceEquals(content.DataContext, d.PanelProject)}");
    // Closed and opened again before it finished sliding out: the new one stays
    d.ClosePanelCommand.Execute(null);
    Pump(80);
    cards[0].OpenCommand.Execute(null);
    Pump(600);
    Console.WriteLine($"reopened mid-close: shows {(ReferenceEquals(content.DataContext, d.PanelProject) && d.PanelProject is not null ? "the new project" : "WRONG")}");
    return 0;
}

// `--wearwarn`: a "Wear if" rule in effect turns a skin change made by hand into a question.
if (args.Contains("--wearwarn"))
{
    var account = new Modal.Core.Auth.MinecraftAccount { Uuid = "0123456789abcdef0123456789abcdef", Username = "Tester" };
    using (var doc = SkinDocument.CreateStarter(SkinModel.Classic)) services.Skins.Add(doc.ToPng(), "Holiday", SkinModel.Classic);
    var holiday = services.Skins.Entries.First(e => e.Name == "Holiday");
    Console.WriteLine($"no rules: {services.Wear.InEffect(Modal.Core.Skins.WearTarget.Skin, account)?.Message ?? "nothing in effect (ok)"}");
    var today = DateTime.Now;
    var rule = new Modal.Core.Skins.WearRule
    {
        Target = Modal.Core.Skins.WearTarget.Skin, ItemId = holiday.Id, ItemName = holiday.Name,
        Conditions = { new Modal.Core.Skins.WearCondition { Kind = Modal.Core.Skins.WearConditionKind.Dates, FromMonth = today.Month, FromDay = 1,
            ToMonth = today.Month, ToDay = DateTime.DaysInMonth(today.Year, today.Month) } },
    };
    services.WearRules.Save(rule);
    Console.WriteLine($"a date rule that holds today: {services.Wear.InEffect(Modal.Core.Skins.WearTarget.Skin, account)?.Message}");
    Console.WriteLine($"for capes: {services.Wear.InEffect(Modal.Core.Skins.WearTarget.Cape, account)?.Message ?? "nothing (ok)"}");
    rule.Conditions[0].FromMonth = rule.Conditions[0].ToMonth = today.Month % 12 + 1;
    services.WearRules.Save(rule);
    Console.WriteLine($"a date rule for next month: {services.Wear.InEffect(Modal.Core.Skins.WearTarget.Skin, account)?.Message ?? "nothing in effect (ok)"}");
    // An instance rule only counts while its game runs with it on.
    rule.Conditions[0] = new Modal.Core.Skins.WearCondition { Kind = Modal.Core.Skins.WearConditionKind.Instance, InstanceId = services.InstanceStore.All.First().Id };
    services.WearRules.Save(rule);
    Console.WriteLine($"an instance rule, game not running: {services.Wear.InEffect(Modal.Core.Skins.WearTarget.Skin, account)?.Message ?? "nothing in effect (ok)"}");
    var applied = typeof(Modal.Services.WearSwitcher).GetField("_applied", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(services.Wear)!;
    var record = typeof(Modal.Services.WearSwitcher).GetNestedType("Applied", System.Reflection.BindingFlags.NonPublic)!;
    applied.GetType().GetMethod("Add")!.Invoke(applied, new[] { services.InstanceStore.All.First().Id,
        Activator.CreateInstance(record, account.Uuid, services.InstanceStore.All.First().Name, rule, null) });
    Console.WriteLine($"while that game runs with it on: {services.Wear.InEffect(Modal.Core.Skins.WearTarget.Skin, account)?.Message}");
    services.WearRules.Remove(rule);
    return 0;
}

// `--themes`: Settings › Themes: the manager, a new theme in the themeEditor (previewed live), saving and using it, sharing it, and back.
if (args.Contains("--themes"))
{
    foreach (var t in services.Themes.Themes.ToList()) services.Themes.Remove(t);
    services.Settings.Current.CustomThemeId = null;
    if (args.Contains("--lines")) { services.Settings.Current.LinesLayout = true; vm.IsLinesLayout = true; }
    vm.OpenSettings("Themes");
    var themeSettings = (SettingsViewModel)services.Dialogs.Current!;
    var themes = themeSettings.ThemesPage;
    Shot("themes-1-manager", 900);
    Console.WriteLine($"manager: {themes.BuiltIn.Count} built in, {themes.Custom.Count} of yours; active {string.Join(",", themes.BuiltIn.Where(c => c.IsActive).Select(c => c.Name))}");

    themes.CreateCommand.Execute(null);
    var themeEditor = themes.Editor!;
    Shot("themes-2-new", 700);
    Console.WriteLine($"themeEditor: '{themeSettings.HeaderTitle}', name '{themeEditor.Name}', base {themeEditor.SelectedBase}, live {ThemeService.Showing?.Name}");

    // A preset, then a colour typed in: the whole window follows.
    themeEditor.UsePresetCommand.Execute(themeEditor.Presets.First(p => p.Name == "Forest"));
    themeEditor.Accent.Hex = "#FFB020";
    themeEditor.Name = "Golden forest";
    Pump(300);
    var accent = Application.Current!.FindResource("ModalAccentBrush") as Avalonia.Media.ISolidColorBrush;
    var window_ = Application.Current!.FindResource("ModalWindowBrush") as Avalonia.Media.ISolidColorBrush;
    Console.WriteLine($"live preview: accent {accent?.Color}, window {window_?.Color} (expect #FFB020 and Forest's #0A110D)");
    Shot("themes-3-editing", 400);
    var scroller = settingsScroller();
    ScrollViewer settingsScroller() => window.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "SectionScroller");
    scroller.Offset = new Vector(0, scroller.Extent.Height);
    Shot("themes-4-colours", 500);
    var swatch = window.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("color-swatch") && b.IsEffectivelyVisible);
    swatch.Flyout?.ShowAt(swatch);
    Shot("themes-4b-picker", 600);
    swatch.Flyout?.Hide();
    Pump(200);

    // Hard to read: a warning.
    themeEditor.Text.Hex = "#2A3A30";
    Pump(200);
    Console.WriteLine($"low contrast: {themeEditor.ContrastWarning}");
    themeEditor.Text.Hex = "#E3EFE7";
    Pump(100);

    themeEditor.SaveAndApplyCommand.Execute(null);
    Pump(400);
    scroller.Offset = default;
    Shot("themes-5-saved", 600);
    Console.WriteLine($"saved: {themes.Custom.Count} of yours, active {themes.Custom.FirstOrDefault(c => c.IsActive)?.Name}, themeSettings id {services.Settings.Current.CustomThemeId is not null}, showing {ThemeService.Showing?.Name}");

    // Shared and brought back.
    var file = Path.Combine(output, "golden.modaltheme");
    Modal.Core.Settings.CustomThemeStore.Export(services.Themes.Themes[0], file);
    var back = Modal.Core.Settings.CustomThemeStore.Import(file);
    Console.WriteLine($"export → import: {back.Name}, accent {back.Accent}, light {back.IsLight}, same colours {back.Colors.SequenceEqual(services.Themes.Themes[0].Colors)}");
    try { File.WriteAllText(Path.Combine(output, "bad.modaltheme"), "{\"format\":\"modal-theme\",\"colors\":{\"accent\":\"blue\"}}"); Modal.Core.Settings.CustomThemeStore.Import(Path.Combine(output, "bad.modaltheme")); }
    catch (Exception ex) { Console.WriteLine($"bad file: {ex.Message}"); }

    // Settings closed and opened again: still on.
    themeSettings.DismissCommand.Execute(null);
    Pump(400);
    vm.OpenSettings("Appearance");
    themeSettings = (SettingsViewModel)services.Dialogs.Current!;
    Shot("themes-6-appearance", 700);
    Console.WriteLine($"appearance: built-in pick '{themeSettings.SelectedTheme ?? "none"}', note '{themeSettings.CustomThemeName}'");

    // Light base.
    themeSettings.Select("Themes");
    themeSettings.ThemesPage.CreateCommand.Execute(null);
    themeSettings.ThemesPage.Editor!.SelectedBase = "Light";
    Pump(300);
    Shot("themes-7-light-draft", 500);
    themeSettings.ThemesPage.Editor!.CancelCommand.Execute(null);
    Pump(300);
    Console.WriteLine($"cancelled: showing {ThemeService.Showing?.Name ?? "built in"} (expect Golden forest)");

    // Back to built-in Dark, then delete (asked in the card).
    themeSettings.ThemesPage.Apply(themeSettings.ThemesPage.BuiltIn[0]);
    var mine = themeSettings.ThemesPage.Custom[0];
    mine.AskDeleteCommand.Execute(null);
    Shot("themes-8-delete", 500);
    mine.DeleteCommand.Execute(null);
    Pump(200);
    Console.WriteLine($"deleted: {themeSettings.ThemesPage.Custom.Count} of yours, showing {ThemeService.Showing?.Name ?? "built in"}");
    themeSettings.DismissCommand.Execute(null);
    Pump(300);
    return 0;
}

// `--fullscreen`: F11 makes the window full screen and back to what it was.
if (args.Contains("--fullscreen"))
{
    window.Activate();
    Pump(300);
    void F11()
    {
        window.KeyPress(Avalonia.Input.Key.F11, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.F11, null);
        Pump(200);
    }
    string Roles() => string.Join(", ", new[] { "BrandDragArea", "TopDragArea" }.Select(n =>
        Avalonia.Controls.Chrome.WindowDecorationProperties.GetElementRole(window.FindControl<Control>(n)!).ToString()));
    Console.WriteLine($"start: {window.WindowState} (drag areas: {Roles()})");
    F11();
    Console.WriteLine($"after F11: {window.WindowState} (drag areas: {Roles()})");
    F11();
    Console.WriteLine($"after F11 again: {window.WindowState} (drag areas: {Roles()})");
    window.WindowState = WindowState.Maximized;
    Pump(200);
    F11();
    Console.WriteLine($"maximized, then F11: {window.WindowState}");
    F11();
    Console.WriteLine($"and back: {window.WindowState}");
    return 0;
}

// `--crashlog <instance dir> <log>`: what Modal would say about a real log if the game had exited with a failure.
if (Array.IndexOf(args, "--crashlog") is var ci and >= 0 && ci + 2 < args.Length)
{
    var dir = args[ci + 1];
    var config = System.Text.Json.JsonSerializer.Deserialize<Modal.Core.Instances.InstanceConfig>(File.ReadAllText(Path.Combine(dir, "instance.json")),
        new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } })!;
    var real = new Modal.Core.Instances.Instance(dir, config);
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var d = Modal.Core.Crashes.CrashAnalyzer.Analyze(new Modal.Core.Crashes.CrashInput
    {
        Instance = real, Text = File.ReadAllText(args[ci + 2]), ExitCode = 1, MemoryMb = config.MemoryMb ?? 4096, SystemMemoryMb = 16384,
    });
    Console.WriteLine($"{sw.ElapsedMilliseconds} ms: {(d is null ? "nothing recognised" : $"{d.Id}: {d.Title} [{d.Fix.ButtonText}] — {d.Evidence}")}");
    return 0;
}

// `--crashfix-content`: a missing mod that's only turned off is turned back on; one named by its id gets its real
// name and is installed; both show at the top of the instance's Content tab, marked.
if (args.Contains("--crashfix-content"))
{
    var dir = Path.Combine(services.Paths.Root, "instances", "crashfix-test-" + Guid.NewGuid().ToString("N")[..6]);
    var instance = new Modal.Core.Instances.Instance(dir, new Modal.Core.Instances.InstanceConfig
        { Name = "Crash fix test", GameVersion = "1.21.1", Loader = Modal.Core.Loaders.LoaderType.Fabric, LoaderVersion = "0.16.5", MemoryMb = 4096 });
    Directory.CreateDirectory(instance.ModsDirectory);
    void Jar(string file, string id, string name)
    {
        using var zip = System.IO.Compression.ZipFile.Open(Path.Combine(instance.ModsDirectory, file), System.IO.Compression.ZipArchiveMode.Create);
        using var w = new StreamWriter(zip.CreateEntry("fabric.mod.json").Open());
        w.Write($"{{\"schemaVersion\":1,\"id\":\"{id}\",\"name\":\"{name}\",\"version\":\"1.0\"}}");
    }
    Jar("examplemod-1.0.jar", "examplemod", "Example Mod");
    Jar("zoomify-2.14.jar.disabled", "zoomify", "Zoomify");
    services.Instances.Save(instance);
    var ivm = services.InstanceStore.Add(instance);
    vm.OpenInstance(ivm);
    Pump(1500);

    Modal.ViewModels.Dialogs.CrashViewModel Crash(string log)
    {
        var d = Modal.Core.Crashes.CrashAnalyzer.Analyze(new Modal.Core.Crashes.CrashInput { Instance = instance, Text = log, ExitCode = 1, MemoryMb = 4096, SystemMemoryMb = 16384 })!;
        Console.WriteLine($"{d.Id}: {d.Title} | [{d.Fix.ButtonText}] {d.Fix.Kind}");
        var dialog = new Modal.ViewModels.Dialogs.CrashViewModel(services, ivm, d);
        _ = services.Dialogs.ShowAsync(dialog);
        return dialog;
    }
    void Fix(Modal.ViewModels.Dialogs.CrashViewModel dialog, string shot)
    {
        dialog.FixCommand.Execute(null);
        for (var i = 0; i < 600 && (dialog.IsFixing || !dialog.IsFixed) && !dialog.HasError; i++) Pump(100);
        Console.WriteLine($"  fixed {dialog.IsFixed}: {dialog.Result}{dialog.Error}; content button {dialog.ShowContentButton}");
        Shot(shot, 400);
    }

    // Turned off: turned back on, no download.
    var off = Crash("Mod 'Example Mod' (examplemod) 1.0 requires any version of mod 'zoomify' (zoomify), which is missing!");
    Shot("crashfix-1-turned-off", 600);
    Fix(off, "crashfix-2-turned-on");
    services.Dialogs.Current?.Dismiss();
    Pump(800);
    Shot("crashfix-3-content", 600);
    var page = vm.CurrentPage as InstanceDetailViewModel;
    Console.WriteLine("  content: " + string.Join(", ", page?.Items.Take(4).Select(r => $"{r.Name}") ?? Array.Empty<string>()));

    // Named by its id in the log: the real name from Modrinth, then installed.
    var missing = Crash("Mod 'Example Mod' (examplemod) 1.0 requires any version of mod 'sodium-extra' (sodium-extra), which is missing!");
    for (var i = 0; i < 100 && missing.FixButtonText.Contains("sodium-extra"); i++) Pump(100);
    Console.WriteLine($"  named: {missing.Title} | [{missing.FixButtonText}] {missing.FixSummary}");
    Shot("crashfix-4-named", 300);
    Fix(missing, "crashfix-5-installed");
    missing.ShowContentCommand.Execute(null);
    Pump(1500);
    Shot("crashfix-6-content", 600);
    page = vm.CurrentPage as InstanceDetailViewModel;
    Console.WriteLine("  content: " + string.Join(", ", page?.Items.Take(5).Select(r => $"{r.Name}") ?? Array.Empty<string>()));

    vm.OpenLibrary();
    services.InstanceStore.Remove(ivm);
    try { Directory.Delete(dir, true); } catch { }
    window.Close();
    return 0;
}

// `--crashes`: crash output of every kind Modal recognises → the diagnosis and fix; the fixes applied; the popup.
// `--versions`: the version picker. A modpack's instance downloads another version of its pack beside the first, switches
// to it and back (each with its own files); an ordinary instance migrates to another Minecraft version (its mods come
// along where they can). Real downloads: a few minutes.
if (args.Contains("--translate"))
{
    // Spanish and French on the main screens, picked in Settings › Languages; then back to English. Also the patterns
    // (counts, times) and that projects' own words are left alone.
    vm.IsLinesLayout = true;
    void Pick(string code)
    {
        vm.OpenSettings("Languages");
        Pump(800);
        var s = (Modal.ViewModels.Pages.SettingsViewModel)vm.Dialog!;
        s.PickLanguageCommand.Execute(s.Languages.First(l => l.Code == code));
        Pump(600);
    }
    void Check(params string[] texts)
    {
        foreach (var t in texts) Console.WriteLine($"  {t} → {Modal.Services.Translation.Text(t)}");
    }
    foreach (var code in args.Contains("--more") ? new[] { "de-CH", "pt-PT", "hu-HU", "fr-CA" } : new[] { "es-ES", "fr-FR" })
    {
        Pick(code);
        Console.WriteLine(code);
        Check("Played 3 days ago", "Played on Oct 3, 2026", "4 items · 1 mod, 2 resource packs, 1 world", "12.3K mods for Minecraft 1.21.4",
            "Search mods", "Good morning, Steve", "Removed old blocks", "Search for items", "Better World", "Hello, world", "Added 3 files",
            "No shaders yet", "Back to automatic (130% for this screen)");
        Shot($"translate-{code}-languages", 900);
        vm.OpenSettings("Appearance");
        Shot($"translate-{code}-appearance", 800);
        services.Dialogs.Current?.Dismiss();
        Pump(400);
        vm.OpenHome(); Shot($"translate-{code}-home", 1500);
        vm.OpenLibrary(); Shot($"translate-{code}-instances", 1200);
        vm.OpenDiscover(); Shot($"translate-{code}-discover", 4000);
        if (services.InstanceStore.All.FirstOrDefault() is { } shown)
        {
            vm.OpenInstance(shown);
            Shot($"translate-{code}-instance", 1500);
        }
    }
    Pick("en-US");
    Console.WriteLine("back to English: " + Modal.Services.Translation.Text("Played 3 days ago"));
    services.Dialogs.Current?.Dismiss();
    vm.OpenHome(); Shot("translate-en-home", 1500);
    return 0;
}

// `--dates`: dates in every language (Modal has no culture data: each language brings its own names), and a project's
// page in Spanish and Czech, whose details (published, updated) failed to show while that threw.
if (args.Contains("--dates"))
{
    services.Settings.Current.DiscoverProjectPanel = false;
    void PickLanguage(string code)
    {
        vm.OpenSettings("Languages");
        Pump(800);
        var s = (Modal.ViewModels.Pages.SettingsViewModel)vm.Dialog!;
        s.PickLanguageCommand.Execute(s.Languages.First(l => l.Code == code));
        Pump(500);
        services.Dialogs.Current?.Dismiss();
        Pump(300);
    }
    var when = new DateTimeOffset(2026, 1, 9, 14, 5, 0, TimeSpan.Zero);
    var settings = new Modal.ViewModels.Pages.SettingsViewModel(services);
    foreach (var code in settings.Languages.Select(l => l.Code))
    {
        PickLanguage(code);
        Console.WriteLine($"{code,-6} {Modal.Services.Formatting.FullDate(when)}  |  {Modal.Services.Formatting.Relative(when)}  |  "
                          + Modal.Services.Formatting.Date(when.DateTime, d => d.MonthYear, "MMMM yyyy"));
    }
    var hit = Task.Run(() => services.Modrinth.GetProjectsAsync(new[] { "sodium" })).GetAwaiter().GetResult().First();
    foreach (var code in new[] { "es-ES", "cs-CZ" })
    {
        PickLanguage(code);
        services.Toasts.Items.Clear();
        vm.OpenDiscover();
        Pump(1500);
        vm.Discover.OpenProject(hit);
        Shot($"dates-{code}-project", 5000);
        // The side column's details (published, updated) are further down.
        if (window.GetVisualDescendants().OfType<ScrollViewer>().Where(v => v.IsEffectivelyVisible && v.Extent.Height > v.Viewport.Height + 200)
                .OrderByDescending(v => v.Extent.Height).FirstOrDefault() is { } page)
            page.Offset = new Avalonia.Vector(0, 650);
        Shot($"dates-{code}-details", 800);
        Console.WriteLine($"{code}: error toasts {services.Toasts.Items.Count(t => t.Title == "Something went wrong")}");
    }
    PickLanguage("en-US");
    return 0;
}

if (args.Contains("--drops"))
{
    // Dropped files: the Content tab sorts them by kind, Files copies them into the open folder, a server's plugins
    // tab takes .jar files; and the version picker at 130% (it was cut off on both sides).
    vm.IsLinesLayout = true;
    var src = Path.Combine(Path.GetTempPath(), "modal-drops-" + Guid.NewGuid().ToString("N")[..8]);
    Directory.CreateDirectory(src);
    void Zip(string name, params string[] entries)
    {
        using var zip = System.IO.Compression.ZipFile.Open(Path.Combine(src, name), System.IO.Compression.ZipArchiveMode.Create);
        foreach (var e in entries) using (var w = new StreamWriter(zip.CreateEntry(e).Open())) w.Write("x");
    }
    File.WriteAllBytes(Path.Combine(src, "dropped-mod.jar"), new byte[] { 1, 2, 3 });
    Zip("Dropped Pack.zip", "pack.mcmeta", "assets/minecraft/textures/a.png");
    Zip("Dropped Shaders.zip", "shaders/final.fsh");
    Zip("Dropped World.zip", "Castle/level.dat", "Castle/region/r.0.0.mca");
    Zip("Dropped Datapack.zip", "pack.mcmeta", "data/x/functions/a.mcfunction");
    File.WriteAllText(Path.Combine(src, "notes.txt"), "hello");
    var all = Directory.GetFiles(src).ToList();
    foreach (var f in all) Console.WriteLine($"classify {Path.GetFileName(f)}: {Modal.Core.Mods.ContentFiles.Classify(f)?.ToString() ?? "none"}");

    var target = services.InstanceStore.Add(services.Instances.Create("Drop test", "1.21.4", Modal.Core.Loaders.LoaderType.Fabric, "0.16.10"));
    vm.OpenInstance(target);
    Pump(1500);
    var page = (Modal.ViewModels.Pages.InstanceDetailViewModel)vm.CurrentPage!;
    page.SelectTab(Modal.Services.InstanceTab.Content);
    Pump(600);
    page.IsContentDropTarget = true;
    Shot("drops-content-zone", 600);
    page.IsContentDropTarget = false;
    var adding = page.AddContentFilesAsync(all);
    while (!adding.IsCompleted) Pump(100);
    Pump(1500);
    foreach (var folder in new[] { "mods", "resourcepacks", "shaderpacks", "saves" })
    {
        var dir = Path.Combine(target.Model.GameDirectory, folder);
        Console.WriteLine($"{folder}: {(Directory.Exists(dir) ? string.Join(", ", Directory.EnumerateFileSystemEntries(dir).Select(Path.GetFileName)) : "-")}");
    }
    Console.WriteLine("world files: " + string.Join(", ", Directory.EnumerateFiles(Path.Combine(target.Model.SavesDirectory, "Castle"), "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(target.Model.SavesDirectory, p))));
    Shot("drops-content-after", 800);

    page.SelectTab(Modal.Services.InstanceTab.Files);
    Pump(800);
    page.Files.IsDropTarget = true;
    Shot("drops-files-zone", 600);
    page.Files.IsDropTarget = false;
    var copying = page.Files.AddFilesAsync(new[] { Path.Combine(src, "notes.txt") });
    while (!copying.IsCompleted) Pump(100);
    Console.WriteLine($"notes.txt in the game folder: {File.Exists(Path.Combine(target.Model.GameDirectory, "notes.txt"))}");

    // The picker at 130%
    UiScale.Initialize(services.Settings, null);
    UiScale.Set(1.3);
    Pump(800);
    page.LoadVersionsCommand.Execute(null);
    var watch = System.Diagnostics.Stopwatch.StartNew();
    while (page.IsLoadingVersions && watch.Elapsed.TotalSeconds < 60) Pump(250);
    page.VersionFilter = "1.21";
    Console.WriteLine($"filter 1.21: {page.ShownVersions.Count} versions, first {page.ShownVersions.FirstOrDefault()?.Label}");
    page.VersionFilter = "s";
    Console.WriteLine($"filter s: {page.ShownVersions.Count} versions");
    page.VersionFilter = "";
    if (window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "VersionButton") is { Flyout: { } fly } vb)
    {
        fly.ShowAt(vb);
        Shot("drops-picker-130", 900);
        fly.Hide();
    }
    UiScale.Set(null);
    Pump(500);

    // A Paper server that's never started (nothing downloaded): only its folder and plugins tab are needed
    var server = services.Servers.Add(services.ServerManager.Create("Drop test server", Modal.Core.Servers.ServerSoftware.Paper, "1.21.4", 1024));
    vm.OpenServer(server);
    Pump(1500);
    var sp = (ServerDetailViewModel)vm.CurrentPage!;
    sp.SelectedTab = sp.Tabs.First(t => t.Title is "Plugins" or "Mods");
    Pump(800);
    sp.IsAddonsDropTarget = true;
    Shot("drops-server-zone", 600);
    sp.IsAddonsDropTarget = false;
    sp.AddAddonFiles(new[] { Path.Combine(src, "dropped-mod.jar"), Path.Combine(src, "notes.txt") });
    Pump(500);
    var pluginJar = Directory.GetFiles(server.Model.Directory, "dropped-mod.jar", SearchOption.AllDirectories).FirstOrDefault();
    Console.WriteLine($"server got the jar: {pluginJar}");
    if (pluginJar is not null) File.Delete(pluginJar);
    Directory.Delete(src, true);
    return 0;
}

// `--switch-held`: the version picker's switch on an instance page with the game folder held open by another program (a
// picture viewer showing one of its screenshots did it on 2026-11-05), a second switch asked for during the first, and a
// file locked (nothing changes, the toast names it). No network.
if (args.Contains("--switch-held"))
{
    vm.IsLinesLayout = true;
    var made = services.Instances.Create("Held switch", "26.2", Modal.Core.Loaders.LoaderType.Fabric, "0.20.1");
    made.Config.ModpackProjectId = "pack";
    made.Config.ModpackVersionId = "A";
    made.Config.VersionLabel = "1.0 for 26.2";
    void Put(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
    Put(Path.Combine(made.ModsDirectory, "a-mod-1.0.jar"), "a");
    Put(Path.Combine(made.GameDirectory, "screenshots", "shot.png"), "png");
    Put(Path.Combine(made.GameDirectory, "saves", "Survival", "level.dat"), "world");
    var other = Modal.Core.Instances.InstanceVersions.Prepare(made, "pack-B", "26.3", Modal.Core.Loaders.LoaderType.Fabric, "0.20.1", "B");
    Put(Path.Combine(other.ModsDirectory, "b-mod-2.0.jar"), "b");
    Modal.Core.Instances.InstanceVersions.Add(made, other, "pack-B", "2.0 for 26.3");
    services.Instances.Save(made);
    var held = services.InstanceStore.Add(made);
    vm.OpenInstance(held);
    Pump(1500);
    var page = (InstanceDetailViewModel)vm.CurrentPage!;
    string LastToast() => services.Toasts.Items.LastOrDefault() is { } t ? $"{t.Title} — {t.Message}" : "(none)";
    string AllToasts() => string.Join(" | ", services.Toasts.Items.Select(t => t.Title));
    string Mods() => string.Join(", ", Directory.GetFiles(made.ModsDirectory).Select(Path.GetFileName));
    void Pick(string key, string label) =>
        new VersionChoiceViewModel(page, new VersionChoice(key, label, "", true, false, null, null)).PickCommand.Execute(null);
    void Settle()
    {
        for (var i = 0; i < 40 && !held.IsIdle; i++) Pump(100);
        Pump(400);
    }

    using (var handle = FolderHold.Open(made.GameDirectory))
    {
        Console.WriteLine($"game folder held: {!handle.IsInvalid}; mods: {Mods()}; rows on the page: {page.Items.Count}");
        Pick("pack-B", "Minecraft 26.3");
        var second = services.VersionPicker.SwitchAsync(held, new VersionChoice("pack-B", "Minecraft 26.3", "", true, false, null, null));
        Console.WriteLine($"a second switch during the first: {(second.IsCompleted && !second.Result ? "refused" : "STARTED")} — {LastToast()}");
        Settle();
        Console.WriteLine($"after the switch: {held.Model.Config.GameVersion} ({held.Model.Config.ModpackVersionId}); mods: {Mods()}; rows on the page: {page.Items.Count}");
        Console.WriteLine($"  toasts: {AllToasts()}");
        Shot("switch-held-done", 600);
    }

    using (File.Open(Path.Combine(made.ModsDirectory, "b-mod-2.0.jar"), FileMode.Open, FileAccess.Read, FileShare.None))
    {
        Pick("pack-A", "Minecraft 26.2");
        Settle();
        Console.WriteLine($"with a mod locked: {held.Model.Config.GameVersion}; mods: {Mods()}; idle again: {held.IsIdle}");
        Console.WriteLine($"  toast: {LastToast()}");
        Shot("switch-held-locked", 600);
    }

    Pick("pack-A", "Minecraft 26.2");
    Settle();
    Console.WriteLine($"released, back: {held.Model.Config.GameVersion}; mods: {Mods()}; versions: {string.Join(", ", Directory.GetDirectories(Path.Combine(made.Directory, "versions")).Select(Path.GetFileName))}");
    services.Instances.Delete(made);
    window.Close();
    return 0;
}

if (args.Contains("--versions"))
{
    vm.IsLinesLayout = true;
    T Until<T>(Func<T?> get, int seconds) where T : class
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (watch.Elapsed.TotalSeconds < seconds)
        {
            if (get() is { } got) return got;
            Pump(250);
        }
        throw new TimeoutException("waited " + seconds + " s");
    }
    Modal.ViewModels.Pages.InstanceDetailViewModel Page() => (Modal.ViewModels.Pages.InstanceDetailViewModel)vm.CurrentPage!;
    void OpenPicker(string shot)
    {
        Page().LoadVersionsCommand.Execute(null);
        Until(() => Page().IsLoadingVersions ? null : "ok", 60);
        if (window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "VersionButton") is { Flyout: { } f } button)
        {
            f.ShowAt(button);
            Shot(shot, 900);
            f.Hide();
        }
    }
    string State(Modal.ViewModels.InstanceViewModel i) =>
        $"in use: {Modal.Services.InstanceVersionService.LabelOf(i.Model.Config)} ({i.Subtitle}); others: {string.Join(", ", i.Model.Config.OtherVersions.Select(o => o.Label))}; " +
        $"{(Directory.Exists(i.Model.ModsDirectory) ? Directory.GetFiles(i.Model.ModsDirectory, "*.jar").Length : 0)} jars";

    // ---- a modpack
    var fo = Task.Run(() => services.Modrinth.GetProjectsAsync(new[] { "fabulously-optimized" })).GetAwaiter().GetResult().First();
    var releases = Task.Run(() => services.Modrinth.GetVersionsAsync(fo.ProjectId)).GetAwaiter().GetResult().Where(v => v.Channel == "release").ToList();
    var install = services.Modpacks.InstallAsync(fo, releases[2].Id);
    var packInstance = Until(() => install.IsCompleted ? install.Result : null, 300)!;
    File.WriteAllBytes(Path.Combine(packInstance.Model.ModsDirectory, "marker-of-the-first-version.jar"), new byte[] { 1 });
    vm.OpenInstance(packInstance);
    Pump(2000);
    Console.WriteLine("packInstance installed: " + State(packInstance));
    OpenPicker("versions-packInstance-picker");
    var newest = Page().ShownVersions.First(c => c.CanDownload);
    Console.WriteLine($"downloading {newest.Label} from the picker");
    var download = newest.GetCommand.ExecuteAsync(null);
    Until(() => download.IsCompleted ? "done" : null, 300);
    Pump(1000);
    Console.WriteLine("after download: " + State(packInstance) + $"; marker here: {File.Exists(Path.Combine(packInstance.Model.ModsDirectory, "marker-of-the-first-version.jar"))}");
    Shot("versions-packInstance-new", 1200);
    OpenPicker("versions-packInstance-picker-after");
    var firstVersion = Page().ShownVersions.First(c => c.IsInstalled && !c.IsActive);
    var back = firstVersion.PickCommand.ExecuteAsync(null);
    Until(() => back.IsCompleted ? "done" : null, 60);
    Console.WriteLine("switched back: " + State(packInstance) + $"; marker here: {File.Exists(Path.Combine(packInstance.Model.ModsDirectory, "marker-of-the-first-version.jar"))}");

    // ---- an ordinary instance, migrated
    var plain = services.InstanceStore.Add(services.Instances.Create("Migrating", "1.21.1", Modal.Core.Loaders.LoaderType.Fabric,
        Task.Run(() => services.Loader(Modal.Core.Loaders.LoaderType.Fabric).GetVersionsAsync("1.21.1")).GetAwaiter().GetResult().First().Version));
    foreach (var slug in new[] { "sodium", "lithium", "modmenu" })
    {
        var id = Task.Run(() => services.Modrinth.GetProjectsAsync(new[] { slug })).GetAwaiter().GetResult().First().ProjectId;
        Task.Run(() => services.ModInstaller.InstallAsync(Modal.Core.Mods.ModSource.Modrinth, id, plain.Model, null, CancellationToken.None)).GetAwaiter().GetResult();
    }
    vm.OpenInstance(plain);
    Pump(2000);
    Console.WriteLine("plain: " + State(plain));
    OpenPicker("versions-plain-picker");
    var target = Page().ShownVersions.First(c => c.CanMigrate && c.Choice.GameVersion == "1.21.4");
    var migrate = target.GetCommand.ExecuteAsync(null);
    Until(() => migrate.IsCompleted ? "done" : null, 300);
    Pump(1000);
    Console.WriteLine("migrated: " + State(plain) + " · " + string.Join(", ", Modal.Core.Mods.ModInstaller.LoadIndex(plain.Model).Values.Select(r => r.Title)));
    Shot("versions-plain-migrated", 1500);
    return 0;
}

// `--fuzzy`: the instance search's answers for some searches over real mod names, best first.
if (args.Contains("--fuzzy"))
{
    var names = new[]
    {
        "Just Enough Items", "Entity Culling", "Entity Model Features", "Entity Texture Features", "Sodium", "Sodium Extra",
        "Lithium", "Iris Shaders", "Applied Energistics 2", "BetterF3", "Fabric API", "Mod Menu", "Xaero's Minimap",
        "Xaero's World Map", "Continuity", "Cloth Config API", "YetAnotherConfigLib", "ImmediatelyFast", "FerriteCore", "Zoomify",
    };
    foreach (var q in new[] { "jei", "ent cul", "entityculling", "sodum", "lithum", "cull", "ae2", "emf", "xae map", "yacl", "sdm", "f3", "config", "zz" })
    {
        var hits = names.Select(n => (n, s: Modal.ViewModels.Pages.FuzzySearch.Score(q, n))).Where(x => x.s > 0).OrderByDescending(x => x.s).Take(4);
        Console.WriteLine($"{q,-14} -> {string.Join(" | ", hits.Select(h => $"{h.n} {h.s:0}"))}");
    }
    return 0;
}

// `--crash-log file`: what the crash analyzer makes of a real game log (a copy), on an empty Fabric instance.
if (args.Contains("--crash-log"))
{
    var logFile = args[Array.IndexOf(args, "--crash-log") + 1];
    var dir = Path.Combine(Path.GetTempPath(), "modal-crashlog-" + Guid.NewGuid().ToString("N")[..8]);
    var instance = new Modal.Core.Instances.Instance(dir, new Modal.Core.Instances.InstanceConfig
        { Name = "Test", GameVersion = "26.3", Loader = Modal.Core.Loaders.LoaderType.Fabric, LoaderVersion = "0.20.1" });
    Directory.CreateDirectory(instance.ModsDirectory);
    var found = Modal.Core.Crashes.CrashAnalyzer.Analyze(new Modal.Core.Crashes.CrashInput { Instance = instance, Text = File.ReadAllText(logFile), ExitCode = 1, MemoryMb = 4096, SystemMemoryMb = 16000 });
    Console.WriteLine(found is null ? "not recognised" : $"{found.Id}: {found.Title}\n  {found.Explanation}\n  fix: {found.Fix.Kind} \"{found.Fix.ButtonText}\" {string.Join(", ", found.Fix.Targets)}\n  evidence: {found.Evidence}");
    try { Directory.Delete(dir, true); } catch { }
    return 0;
}

if (args.Contains("--crashes"))
{
    var root = Path.Combine(Path.GetTempPath(), "modal-crashes-" + Guid.NewGuid().ToString("N")[..8]);

    // A small jar: fabric.mod.json (or mods.toml), a mixin config, and empty classes.
    void Jar(string mods, string file, string? fabricId = null, string? name = null, string? forgeId = null, string[]? classes = null, bool mixins = false)
    {
        Directory.CreateDirectory(mods);
        using var zip = System.IO.Compression.ZipFile.Open(Path.Combine(mods, file), System.IO.Compression.ZipArchiveMode.Create);
        void Put(string entry, string text)
        {
            using var w = new StreamWriter(zip.CreateEntry(entry).Open());
            w.Write(text);
        }
        if (fabricId is not null)
            Put("fabric.mod.json", $"{{\"schemaVersion\":1,\"id\":\"{fabricId}\",\"name\":\"{name ?? fabricId}\",\"version\":\"1.0\"{(mixins ? $",\"mixins\":[\"{fabricId}.mixins.json\"]" : "")}}}");
        if (forgeId is not null)
            Put("META-INF/mods.toml", $"modLoader=\"javafml\"\n[[mods]]\nmodId=\"{forgeId}\"\ndisplayName=\"{name ?? forgeId}\"\n");
        if (mixins && fabricId is not null) Put($"{fabricId}.mixins.json", "{}");
        foreach (var c in classes ?? Array.Empty<string>()) Put(c.Replace('.', '/') + ".class", "");
    }

    Modal.Core.Instances.Instance MakeInstance(string name, Modal.Core.Loaders.LoaderType loader, Action<string> addMods)
    {
        var dir = Path.Combine(root, name);
        var instance = new Modal.Core.Instances.Instance(dir, new Modal.Core.Instances.InstanceConfig
            { Name = name, GameVersion = "1.21", Loader = loader, LoaderVersion = "0.15.0", MemoryMb = 4096 });
        Directory.CreateDirectory(instance.GameDirectory);
        addMods(instance.ModsDirectory);
        return instance;
    }

    var fabric = MakeInstance("fabric", Modal.Core.Loaders.LoaderType.Fabric, m =>
    {
        Jar(m, "examplemod-1.0.jar", "examplemod", "Example Mod", classes: new[] { "com.example.mod.Thing", "com.example.mod.Loop" }, mixins: true);
        Jar(m, "oldmod-1.0.jar", "oldmod", "Old Mod");
        Jar(m, "newmod-1.0.jar", "newmod", "New Mod");
        Jar(m, "badmod-1.0.jar", "badmod", "Badmod");
        Jar(m, "good-1.0.jar", "good", "Good");
        Jar(m, "a-1.0.jar", "a", "A");
        Jar(m, "lib-1.0.jar", "lib", "Lib");
        Jar(m, "newjava-1.0.jar", "newjavamod", "Shiny New Mod", classes: new[] { "com.example.newmod.Main" });
    });
    Directory.CreateDirectory(Path.Combine(fabric.GameDirectory, "config"));
    File.WriteAllText(Path.Combine(fabric.GameDirectory, "config", "examplemod.json"), "{ broken");
    var forge = MakeInstance("forge", Modal.Core.Loaders.LoaderType.Forge, m =>
    {
        Jar(m, "examplemod-1.0.jar", null, "Example Mod", forgeId: "examplemod", classes: new[] { "com.example.mod.Thing" });
        Jar(m, "oldmod-1.0.jar", null, "Old Mod", forgeId: "oldmod");
    });
    var wrongLoader = MakeInstance("wrongloader", Modal.Core.Loaders.LoaderType.Fabric, m => Jar(m, "forgeonly-1.0.jar", null, "Forge Only", forgeId: "forgeonly"));
    var dupes = MakeInstance("dupes", Modal.Core.Loaders.LoaderType.Fabric, m =>
    {
        Jar(m, "dup-1.0.jar", "dup", "Dupe Mod");
        Thread.Sleep(20);
        Jar(m, "dup-1.1.jar", "dup", "Dupe Mod");
    });
    var optifine = MakeInstance("optifine", Modal.Core.Loaders.LoaderType.Fabric, m =>
    {
        Jar(m, "OptiFine_1.21_HD_U_J1.jar");
        Jar(m, "sodium-0.6.jar", "sodium", "Sodium");
    });
    var shaders = MakeInstance("shaders", Modal.Core.Loaders.LoaderType.Fabric, m =>
    {
        Jar(m, "iris-1.8.jar", "iris", "Iris Shaders");
        Jar(m, "sodium-0.6.jar", "sodium", "Sodium");
    });
    Directory.CreateDirectory(Path.Combine(shaders.GameDirectory, "config"));
    File.WriteAllText(Path.Combine(shaders.GameDirectory, "config", "iris.properties"), "shaderPack=Complementary.zip\nenableShaders=true\n");

    var cases = new (string Expect, Modal.Core.Instances.Instance Instance, string Text, int Exit, string? Report, string? Jvm, string? JvmArgs)[]
    {
        ("out-of-memory", fabric, "Exception in thread \"Render thread\" java.lang.OutOfMemoryError: Java heap space", -1, null, null, null),
        ("out-of-memory", fabric, "java.lang.OutOfMemoryError: GC overhead limit exceeded", -1, null, null, null),
        ("metaspace", fabric, "java.lang.OutOfMemoryError: Metaspace", -1, null, null, null),
        ("direct-memory", fabric, "java.lang.OutOfMemoryError: Direct buffer memory", -1, null, null, null),
        ("heap-too-big", fabric, "Error occurred during initialization of VM\nCould not reserve enough space for 8388608KB object heap", 1, null, null, null),
        ("native-memory", fabric, "", 1, null, "# There is insufficient memory for the Java Runtime Environment to continue.\n# Native memory allocation (malloc) failed to allocate 1048576 bytes", null),
        ("heap-too-small", fabric, "Error occurred during initialization of VM\nToo small maximum heap", 1, null, null, null),
        ("bad-jvm-option", fabric, "Unrecognized VM option 'UseConcMarkSweepGC'\nError: Could not create the Java Virtual Machine.", 1, null, null, "-XX:+UseConcMarkSweepGC"),
        ("bad-memory-argument", fabric, "Invalid maximum heap size: -Xmx4gb\nError: Could not create the Java Virtual Machine.", 1, null, null, "-Xmx4gb"),
        ("bad-jvm-argument", fabric, "Unrecognized option: -fast\nError: Could not create the Java Virtual Machine.", 1, null, null, "-fast"),
        ("java-too-old-options", fabric, "Unrecognized option: --add-opens\nError: Could not create the Java Virtual Machine.", 1, null, null, null),
        ("java-too-old", fabric, "java.lang.UnsupportedClassVersionError: net/minecraft/client/main/Main has been compiled by a more recent version of the Java Runtime (class file version 65.0), this version of the Java Runtime only recognizes class file versions up to 52.0", 1, null, null, null),
        ("mod-needs-newer-java", fabric, "java.lang.UnsupportedClassVersionError: com/example/newmod/Main has been compiled by a more recent version of the Java Runtime (class file version 66.0), this version of the Java Runtime only recognizes class file versions up to 65.0", 1, null, null, null),
        ("jni-error", fabric, "Error: A JNI error has occurred, please check your installation and try again", 1, null, null, null),
        ("main-class-missing", fabric, "Error: Could not find or load main class net.fabricmc.loader.impl.launch.knot.KnotClient", 1, null, null, null),
        ("stray-argument", fabric, "Error: Could not find or load main class G1GC\nCaused by: java.lang.ClassNotFoundException: G1GC", 1, null, null, "-XX:+UseG1GC G1GC"),
        ("corrupt-library", fabric, "java.util.zip.ZipException: zip END header not found\n\tat java.util.zip.ZipFile$Source.zerror(ZipFile.java:1607)\n\tfile: C:\\Users\\x\\AppData\\Roaming\\Modal\\libraries\\org\\ow2\\asm\\asm\\9.6\\asm-9.6.jar", 1, null, null, null),
        ("corrupt-mod", fabric, "java.util.zip.ZipException: invalid LOC header (bad signature)\n\tat net.fabricmc.loader.impl.discovery.ModDiscoverer (oldmod-1.0.jar)", 1, null, null, null),
        ("natives", fabric, "java.lang.UnsatisfiedLinkError: Failed to locate library: lwjgl.dll", -1, null, null, null),
        ("library-missing", fabric, "java.lang.NoClassDefFoundError: org/lwjgl/glfw/GLFW", -1, null, null, null),
        ("no-opengl", fabric, "[Render thread/ERROR]: GLFW error 65542: WGL: The driver does not appear to support OpenGL", -1, null, null, null),
        ("driver-blocked", shaders, "[Render thread/ERROR]: Sodium Renderer: incompatible graphics driver detected (NVIDIA 470)", -1, null, null, null),
        ("vram", fabric, "[Render thread/ERROR]: OpenGL error: GL_OUT_OF_MEMORY", -1, null, null, null),
        ("shader-pack", shaders, "[Render thread/ERROR]: Failed to load shader pack Complementary.zip: syntax error", -1, null, null, null),
        ("driver-crash", shaders, "", -1073741819, null, "# Problematic frame:\n# C  [atio6axx.dll+0x1a2b3c]", null),
        ("driver-crash", fabric, "", -1073741819, null, "# Problematic frame:\n# C  [nvoglv64.dll+0x1a2b3c]", null),
        ("optifine-sodium", optifine, "[main/ERROR]: crash", 1, null, null, null),
        ("missing-dependency", fabric, "net.fabricmc.loader.impl.FormattedException: Mod resolution encountered an incompatible mod set!\nA potential solution has been determined:\n\t - Install fabric-api, any version.\nUnmet dependency listing:\n\t - Mod 'Example Mod' (examplemod) 1.0.0 requires any version of fabric-api, which is missing!", 1, null, null, null),
        ("missing-dependency", fabric, "Mod 'New Mod' (newmod) 1.0 requires any version of mod 'Sodium' (sodium), which is missing!", 1, null, null, null),
        ("wrong-minecraft-version", fabric, "Mod 'Old Mod' (oldmod) 1.0 requires version 1.19.2 of 'Minecraft' (minecraft), but only the wrong version is present: 1.21!", 1, null, null, null),
        ("loader-too-old", fabric, "Mod 'New Mod' (newmod) 1.0 requires version 0.16.0 or later of 'Fabric Loader' (fabricloader), but only the wrong version is present: 0.15.0!", 1, null, null, null),
        ("dependency-wrong-version", fabric, "Mod 'A' (a) 1.0 requires version 2.0.0 or later of mod 'Lib' (lib), but only the wrong version is present: 1.0!", 1, null, null, null),
        ("incompatible-mods", fabric, "Mod 'Good' (good) 1.0 is incompatible with any version of mod 'Badmod' (badmod), but a matching version is present: 1.0!\nA potential solution has been determined:\n\t - Remove mod 'Badmod' (badmod).", 1, null, null, null),
        ("duplicate-mods", dupes, "net.fabricmc.loader.impl.FormattedException: Found duplicate mods: dup", 1, null, null, null),
        ("missing-dependency", forge, "Missing or unsupported mandatory dependencies:\n\tMod ID: 'architectury', Requested by: 'examplemod', Expected range: '[9,)', Actual version: '[MISSING]'", 1, null, null, null),
        ("wrong-minecraft-version", forge, "Missing or unsupported mandatory dependencies:\n\tMod ID: 'minecraft', Requested by: 'oldmod', Expected range: '[1.19,1.20)', Actual version: '1.21'", 1, null, null, null),
        ("loader-too-old", forge, "Missing or unsupported mandatory dependencies:\n\tMod ID: 'forge', Requested by: 'examplemod', Expected range: '[52,)', Actual version: '51.0.1'", 1, null, null, null),
        ("missing-library", fabric, "java.lang.NoClassDefFoundError: dev/architectury/event/Event\n\tat com.example.mod.Thing.init(Thing.java:3)", 1, null, null, null),
        ("early-window", forge, "[main/ERROR]: net.minecraftforge.fml.earlydisplay.DisplayWindow: Failed to initialize the loading window", 1, null, null, null),
        ("wrong-loader", wrongLoader, "[main/ERROR]: something failed", 1, null, null, null),
        ("mod-startup", fabric, "java.lang.RuntimeException: Could not execute entrypoint stage 'client' due to errors, provided by 'examplemod' at 'com.example.mod.Client'!", -1, null, null, null),
        ("mixin", fabric, "org.spongepowered.asm.mixin.transformer.throwables.MixinTransformerError: An unexpected critical error was encountered\nCaused by: org.spongepowered.asm.mixin.throwables.MixinApplyError: Mixin [examplemod.mixins.json:MixinTitleScreen] from mod examplemod failed injection check", -1, null, null, null),
        ("mixin", fabric, "org.spongepowered.asm.mixin.injection.throwables.InvalidInjectionException: Critical injection failure: @Inject annotation on render could not find any targets matching 'x' [PREINJECT Applicator Phase -> examplemod.mixins.json:MixinX -> Prepare Injections]", -1, null, null, null),
        ("mod-failed", forge, "Mod File: /C:/Users/x/mods/examplemod-1.0.jar\n\t\tFailure message: Example Mod (examplemod) has failed to load correctly\n\t\tjava.lang.NullPointerException", -1, null, null, null),
        ("invalid-mod-file", forge, "File oldmod-1.0.jar is not a valid mod file", -1, null, null, null),
        ("broken-config", fabric, "[main/ERROR]: Failed to load config file config/examplemod.json: com.google.gson.JsonSyntaxException", -1, null, null, null),
        ("broken-options", fabric, "[Render thread/ERROR]: Failed to load options\njava.lang.NumberFormatException: For input string: \"x\"", -1, null, null, null),
        ("resource-pack", fabric, "Unable to fit: minecraft:block/stone - size: 4096x4096 - Maybe try a lower resolution resourcepack?", -1, null, null, null),
        ("world-locked", fabric, "net.minecraft.util.DirectoryLock$LockException: C:\\x\\saves\\World\\session.lock: already locked (possibly by other Minecraft instance?)", -1, null, null, null),
        ("disk-full", fabric, "java.io.IOException: There is not enough space on the disk", -1, null, null, null),
        ("access-denied", fabric, "java.nio.file.AccessDeniedException: C:\\x\\options.txt", -1, null, null, null),
        ("world-damaged", fabric, "[Server thread/ERROR]: Couldn't load chunk [12, 4]", -1, null, null, null),
        ("jvm-crash", fabric, "", 1, null, "# Problematic frame:\n# V  [jvm.dll+0x3c1a2b]", null),
        ("stack-overflow", fabric, "java.lang.StackOverflowError\n\tat com.example.mod.Loop.call(Loop.java:10)\n\tat com.example.mod.Loop.call(Loop.java:10)", -1, null, null, null),
        ("suspected-mod", fabric, "crash", -1, "---- Minecraft Crash Report ----\nDescription: Rendering overlay\n\nSuspected Mods: Example Mod (examplemod)", null, null),
        ("outdated-mod", fabric, "java.lang.NoSuchMethodError: 'void net.minecraft.class_310.method_1507(net.minecraft.class_437)'\n\tat com.example.mod.Thing.open(Thing.java:5)", -1, null, null, null),
        ("crash-in-mod", fabric, "crash", -1, "---- Minecraft Crash Report ----\nDescription: Ticking entity\n\njava.lang.NullPointerException\n\tat com.example.mod.Thing.tick(Thing.java:1)\n\tat net.minecraft.class_1297.method_5773(class_1297.java:1)", null, null),
        ("not-responding", fabric, "", -805306369, null, null, null),
        ("native-crash", fabric, "", -1073741819, null, null, null),
        ("native-crash", shaders, "", -1073741819, null, null, null),
    };

    var pass = 0;
    var ids = new HashSet<string>();
    foreach (var (expect, instance, text, exit, report, jvm, jvmArgs) in cases)
    {
        var d = Modal.Core.Crashes.CrashAnalyzer.Analyze(new Modal.Core.Crashes.CrashInput
        {
            Instance = instance, Text = string.Join("\n\n", new[] { text, report, jvm }.Where(t => !string.IsNullOrEmpty(t))),
            CrashReport = report, JvmCrashLog = jvm, ExitCode = exit, MemoryMb = 4096, SystemMemoryMb = 16384, JvmArguments = jvmArgs,
        });
        var ok = d?.Id == expect;
        if (ok) pass++;
        if (d is not null) ids.Add(d.Id);
        Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {expect,-26} → {d?.Id ?? "nothing",-26} {d?.Title} | [{d?.Fix.ButtonText}] {(d?.Fix.Kind is { } k ? k.ToString() : "")} {string.Join(", ", d?.Fix.Targets.Select(Path.GetFileName) ?? Array.Empty<string>())}");
    }
    Console.WriteLine($"{pass}/{cases.Length} recognised as expected; {ids.Count} different diagnoses; {Modal.Core.Crashes.CrashAnalyzer.RuleCount} rules");

    // Nothing recognisable: no popup.
    var none = Modal.Core.Crashes.CrashAnalyzer.Analyze(new Modal.Core.Crashes.CrashInput { Instance = fabric, Text = "[main/INFO]: Stopping!", ExitCode = 1 });
    Console.WriteLine($"plain exit, nothing to go by: {(none is null ? "no diagnosis (ok)" : none.Id)}");

    // ---- the fixes, on a scratch instance
    var fixInstance = MakeInstance("fixes", Modal.Core.Loaders.LoaderType.Fabric, m =>
    {
        Jar(m, "examplemod-1.0.jar", "examplemod", "Example Mod");
        Jar(m, "iris-1.8.jar", "iris", "Iris Shaders");
    });
    var g = fixInstance.GameDirectory;
    Directory.CreateDirectory(Path.Combine(g, "config"));
    File.WriteAllText(Path.Combine(g, "config", "iris.properties"), "shaderPack=Complementary.zip\nenableShaders=true\n");
    File.WriteAllText(Path.Combine(g, "config", "examplemod.json"), "{ broken");
    File.WriteAllText(Path.Combine(g, "options.txt"), "renderDistance:24\nsimulationDistance:16\nresourcePacks:[\"vanilla\",\"fabric\",\"file/Faithful 64x.zip\"]\nincompatibleResourcePacks:[\"file/Old.zip\"]\n");
    services.Instances.Save(fixInstance);
    var fixVm = new Modal.ViewModels.InstanceViewModel(services, fixInstance);
    async Task<string> Apply(Modal.Core.Crashes.CrashFix fix) => await Modal.Services.CrashFixer.ApplyAsync(services, fixVm, fix, null, CancellationToken.None);
    string RunFix(Modal.Core.Crashes.CrashFix fix)
    {
        var t = Apply(fix);
        while (!t.IsCompleted) Pump(30);
        return t.IsFaulted ? "FAILED: " + t.Exception!.InnerException!.Message : t.Result;
    }
    var noTargets = Array.Empty<string>();
    Console.WriteLine("raise memory: " + RunFix(new(Modal.Core.Crashes.CrashFixKind.RaiseMemory, "", "", noTargets, 6144)) + $" (config {fixInstance.Config.MemoryMb})");
    Console.WriteLine("disable mod: " + RunFix(new(Modal.Core.Crashes.CrashFixKind.DisableMods, "", "", new[] { Path.Combine(fixInstance.ModsDirectory, "examplemod-1.0.jar") }))
                      + $" (now {string.Join(", ", Directory.GetFiles(fixInstance.ModsDirectory).Select(Path.GetFileName))})");
    Console.WriteLine("shaders: " + RunFix(new(Modal.Core.Crashes.CrashFixKind.DisableShaders, "", "", noTargets)) + " → " + File.ReadAllText(Path.Combine(g, "config", "iris.properties")).Replace("\n", " | "));
    Console.WriteLine("graphics: " + RunFix(new(Modal.Core.Crashes.CrashFixKind.LowerGraphics, "", "", noTargets)));
    Console.WriteLine("packs: " + RunFix(new(Modal.Core.Crashes.CrashFixKind.ResetResourcePacks, "", "", noTargets)) + " → " + File.ReadAllText(Path.Combine(g, "options.txt")).Replace("\n", " | "));
    Console.WriteLine("config: " + RunFix(new(Modal.Core.Crashes.CrashFixKind.ResetConfigFiles, "", "", new[] { Path.Combine(g, "config", "examplemod.json") }))
                      + $" (broken copy kept: {File.Exists(Path.Combine(g, "config", "examplemod.json.broken"))}, original gone: {!File.Exists(Path.Combine(g, "config", "examplemod.json"))})");
    Console.WriteLine("early window: " + RunFix(new(Modal.Core.Crashes.CrashFixKind.DisableEarlyWindow, "", "", noTargets)) + " → " + File.ReadAllText(Path.Combine(g, "config", "fml.toml")).Trim());
    fixInstance.Config.JvmArguments = "-XX:+UseConcMarkSweepGC";
    Console.WriteLine("jvm args: " + RunFix(new(Modal.Core.Crashes.CrashFixKind.ResetJvmArguments, "", "", noTargets)) + $" (now '{fixInstance.Config.JvmArguments ?? "default"}')");
    fixInstance.Config.InstalledVersionId = "fabric-loader-0.15.0-1.21";
    Console.WriteLine("repair: " + RunFix(new(Modal.Core.Crashes.CrashFixKind.RepairGameFiles, "", "", noTargets)) + $" (installed version now {fixInstance.Config.InstalledVersionId ?? "unset: re-checked next launch"})");
    Console.WriteLine("options: " + RunFix(new(Modal.Core.Crashes.CrashFixKind.ResetOptions, "", "", noTargets)) + $" (options.txt.broken: {File.Exists(Path.Combine(g, "options.txt.broken"))})");
    Console.WriteLine("install fabric-api (network): " + RunFix(new(Modal.Core.Crashes.CrashFixKind.InstallMods, "", "", new[] { "fabric-api" }))
                      + $" (mods: {string.Join(", ", Directory.GetFiles(fixInstance.ModsDirectory).Select(Path.GetFileName))})");
    Console.WriteLine("update loader (network): " + RunFix(new(Modal.Core.Crashes.CrashFixKind.UpdateLoader, "", "", noTargets)));

    // ---- the popup
    var sample = Modal.Core.Crashes.CrashAnalyzer.Analyze(new Modal.Core.Crashes.CrashInput
    {
        Instance = fabric, Text = cases.First(c => c.Expect == "missing-dependency").Text, ExitCode = 1, MemoryMb = 4096, SystemMemoryMb = 16384,
    })!;
    var popupVm = services.InstanceStore.All.First();
    _ = Modal.ViewModels.Dialogs.CrashViewModel.ShowAsync(services, popupVm, sample);
    Shot("crash-1-missing-dependency", 600);
    var memory = Modal.Core.Crashes.CrashAnalyzer.Analyze(new Modal.Core.Crashes.CrashInput
    {
        Instance = fabric, Text = "Exception in thread \"Render thread\" java.lang.OutOfMemoryError: Java heap space", ExitCode = -1, MemoryMb = 4096, SystemMemoryMb = 16384,
    })!;
    var memoryDialog = new Modal.ViewModels.Dialogs.CrashViewModel(services, fixVm, memory);
    _ = services.Dialogs.ShowAsync(memoryDialog);
    Shot("crash-2-memory", 600);
    memoryDialog.FixCommand.Execute(null);
    Pump(400);
    Shot("crash-3-fixed", 300);
    Console.WriteLine($"after Fix: fixed {memoryDialog.IsFixed}, result '{memoryDialog.Result}', memory {fixInstance.Config.MemoryMb}");
    var driver = Modal.Core.Crashes.CrashAnalyzer.Analyze(new Modal.Core.Crashes.CrashInput
    {
        Instance = fabric, Text = "", JvmCrashLog = "# Problematic frame:\n# C  [nvoglv64.dll+0x1a2b3c]", ExitCode = -1073741819, MemoryMb = 4096,
    })!;
    _ = Modal.ViewModels.Dialogs.CrashViewModel.ShowAsync(services, popupVm, driver);
    Shot("crash-4-driver", 600);
    services.Dialogs.Current?.Dismiss();

    try { Directory.Delete(root, true); } catch { }
    return 0;
}

// `--textselect`: selecting across log lines, and the cursor while selecting (text only on text; a hand on links).
if (args.Contains("--textselect"))
{
    string CursorName(Control? c) => c?.Cursor?.ToString() ?? "default";
    // What the pointer actually shows at a point: the nearest cursor set on the element under it or its parents.
    string ShownAt(Point p)
    {
        for (var v = Avalonia.Input.InputExtensions.InputHitTest(window, p) as Visual; v is not null; v = v.GetVisualParent())
            if (v is Avalonia.Input.InputElement { Cursor: { } c }) return c.ToString() + " (" + v.GetType().Name + ")";
        return "default";
    }

    // ---- Logs: drag from line 2 to line 5
    var inst = services.InstanceStore.All.First();
    inst.Log.Clear();
    for (var i = 1; i <= 40; i++)
        inst.AppendLog($"[12:00:{i:00}] [main/INFO]: log line number {i} with some words", i % 7 == 0 ? Modal.Core.Launch.LogLevel.Warn : Modal.Core.Launch.LogLevel.Info);
    vm.OpenInstance(inst, InstanceTab.Logs);
    Pump(1200);
    var list = window.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "LogList" && l.IsEffectivelyVisible);
    var scrollerL = list.GetVisualDescendants().OfType<ScrollViewer>().First();
    scrollerL.Offset = default;
    Pump(300);
    var rows = list.GetVisualDescendants().OfType<SelectableTextBlock>().Where(b => b.IsEffectivelyVisible)
        .OrderBy(b => b.TranslatePoint(default, window)!.Value.Y).ToList();
    Console.WriteLine($"log lines built: {rows.Count}");
    Point At(SelectableTextBlock b, double x) => b.TranslatePoint(new Point(x, b.Bounds.Height / 2), window) ?? default;

    // Hovering: text cursor on the text, arrow past its end.
    window.MouseMove(At(rows[1], 30)); Pump(50);
    Console.WriteLine($"hover on text: {ShownAt(At(rows[1], 30))}");
    window.MouseMove(At(rows[1], rows[1].Bounds.Width - 10)); Pump(50);
    Console.WriteLine($"hover past the end of the line: {ShownAt(At(rows[1], rows[1].Bounds.Width - 10))}");

    var from = At(rows[1], 120);
    var to = At(rows[4], 60);
    window.MouseMove(from);
    window.MouseDown(from, Avalonia.Input.MouseButton.Left);
    window.MouseMove(from + new Vector(10, 4));
    window.MouseMove(to);
    Pump(80);
    Console.WriteLine($"mid-drag on text: {CursorName(list)}");
    window.MouseMove(At(rows[4], rows[4].Bounds.Width - 10));
    Pump(80);
    Console.WriteLine($"mid-drag past the end of a line: {CursorName(list)}");
    window.MouseMove(to);
    window.MouseUp(to, Avalonia.Input.MouseButton.Left);
    Pump(150);
    var selected = Modal.Controls.LineSelection.SelectedText(list);
    Console.WriteLine($"selected {selected.Split('\n').Length} lines:\n{selected}");
    Console.WriteLine($"after the drag: {CursorName(list)}");
    Shot("textselect-logs", 100);

    // Scrolled away and back: still selected.
    scrollerL.Offset = new Vector(0, scrollerL.Extent.Height);
    Pump(200);
    scrollerL.Offset = default;
    Pump(300);
    var shown = list.GetVisualDescendants().OfType<SelectableTextBlock>().Count(b => b.IsEffectivelyVisible && b.SelectionEnd > b.SelectionStart);
    Console.WriteLine($"after scrolling away and back, lines showing the selection: {shown} (4 expected)");

    // Ctrl+A selects every line.
    window.Activate();
    Console.WriteLine($"list focusable {list.Focusable}, enabled {list.IsEffectivelyEnabled}, focus() {list.Focus()}, window active {window.IsActive}");
    Console.WriteLine($"focused: {window.FocusManager?.GetFocusedElement()?.GetType().Name ?? "nothing"}");
    window.KeyPress(Avalonia.Input.Key.A, Avalonia.Input.RawInputModifiers.Control, Avalonia.Input.PhysicalKey.A, "a");
    Pump(100);
    Console.WriteLine($"Ctrl+A: {Modal.Controls.LineSelection.SelectedText(list).Split('\n').Length} lines");

    // ---- Description: the cursor on pressing a link, and beside text
    var d = vm.Discover;
    vm.OpenDiscover();
    Pump(3000);
    d.Query = "sodium";
    Pump(3500);
    d.Results.OfType<ModResultViewModel>().First().OpenCommand.Execute(null);
    Pump(4500);
    var html = window.GetVisualDescendants().OfType<Modal.Controls.HtmlView>().First(h => h.IsEffectivelyVisible);
    var root = html.GetVisualDescendants().OfType<Control>().Prepend(html).First(c => c.Focusable);
    var blocks = html.GetVisualDescendants().OfType<Modal.Controls.RichTextBlock>().Where(b => b.IsEffectivelyVisible && b.Bounds.Height > 0).ToList();

    // A link: the hand from the press on, never the text cursor.
    var linkPoint = (from b in blocks
                     from yy in Enumerable.Range(0, (int)b.Bounds.Height / 4).Select(k => k * 4.0 + 2)
                     from xx in Enumerable.Range(0, (int)b.Bounds.Width / 6).Select(k => k * 6.0 + 2)
                     where b.LinkAt(new Point(xx, yy)) is not null && b.LinkAt(new Point(xx + 2, yy + 2)) is not null
                           && b.LinkAt(new Point(xx - 2, yy - 2)) is not null && Avalonia.Input.InputExtensions.InputHitTest(window, b.TranslatePoint(new Point(xx, yy), window) ?? default) is Visual hitV && (hitV == b || b.IsVisualAncestorOf(hitV))
                     select (Block: b, Point: new Point(xx, yy))).FirstOrDefault();
    if (linkPoint.Block is not null)
    {
        var p = linkPoint.Block.TranslatePoint(linkPoint.Point, window) ?? default;
        window.MouseMove(p); Pump(50);
        Console.WriteLine($"hover on a link: {ShownAt(p)}");
        var opened = "";
        var open = Modal.Controls.RichTextBlock.OpenLink;
        Modal.Controls.RichTextBlock.OpenLink = url => opened = url;
        var panelScroller = html.GetVisualAncestors().OfType<ScrollViewer>().First();
        var offsetBefore = panelScroller.Offset.Y;
        window.MouseDown(p, Avalonia.Input.MouseButton.Left);
        Pump(30);
        Console.WriteLine($"pressing the link: {CursorName(root)}; page scrolled {panelScroller.Offset.Y - offsetBefore:0} px");
        window.MouseMove(p + new Vector(1, 1)); Pump(30);
        Console.WriteLine($"a click's wobble on the link: {CursorName(root)}");
        window.MouseUp(p + new Vector(1, 1), Avalonia.Input.MouseButton.Left);
        Pump(50);
        Console.WriteLine($"released: opened {(opened.Length > 0 ? opened : "nothing")}; cursor {CursorName(root)}");
        Modal.Controls.RichTextBlock.OpenLink = open;
    }
    else Console.WriteLine("no link on screen to test");

    // Text, then past the end of a short line, mid-drag.
    var para = blocks.First(b => b.Bounds.Width > 200 && (b.Inlines?.Text?.Length ?? 0) > 20);
    var start = para.TranslatePoint(new Point(4, 6), window) ?? default;
    window.MouseMove(start);
    window.MouseDown(start, Avalonia.Input.MouseButton.Left);
    window.MouseMove(start + new Vector(40, 0)); Pump(30);
    Console.WriteLine($"description mid-drag on text: {CursorName(root)}");
    var lastLine = para.TextLayout.TextLines[^1];
    var blank = para.TranslatePoint(new Point(Math.Min(para.Bounds.Width - 4, lastLine.Start + lastLine.Width + 60), para.Bounds.Height - 4), window) ?? default;
    window.MouseMove(blank); Pump(30);
    Console.WriteLine($"description mid-drag beside the text (last line ends at {lastLine.Start + lastLine.Width:0}, block {para.Bounds.Width:0} wide): {CursorName(root)}");
    window.MouseUp(blank, Avalonia.Input.MouseButton.Left);
    Pump(50);
    window.MouseMove(blank); Pump(30);
    window.MouseMove(blank + new Vector(1, 0)); Pump(30);
    Console.WriteLine($"description hover beside the text: {ShownAt(blank + new Vector(1, 0))}");
    return 0;
}

// `--gamelog`: a stand-in game that logs only to latest.log (the Logs tab must still fill), then one that logs to both (no repeats).
if (args.Contains("--gamelog"))
{
    var root = Path.Combine(Path.GetTempPath(), "modal-gamelog-" + Guid.NewGuid().ToString("N")[..8]);
    var instance = new Modal.Core.Instances.Instance(root, new Modal.Core.Instances.InstanceConfig { Name = "Log test" });
    var logs = Path.Combine(instance.GameDirectory, "logs");
    Directory.CreateDirectory(logs);

    async Task<List<Modal.Core.Launch.GameLogLine>> RunFake(string script, bool stalePrevious)
    {
        var latest = Path.Combine(logs, "latest.log");
        if (stalePrevious)
        {
            File.WriteAllText(latest, "[10:00:00] [main/INFO]: from an earlier run\n");
            File.SetLastWriteTimeUtc(latest, DateTime.UtcNow.AddHours(-1));
        }
        var psi = new System.Diagnostics.ProcessStartInfo("powershell", "-NoProfile -NonInteractive -Command \"" + script + "\"")
        {
            WorkingDirectory = instance.GameDirectory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        var process = new System.Diagnostics.Process { StartInfo = psi, EnableRaisingEvents = true };
        var session = (Modal.Core.Launch.GameSession)Activator.CreateInstance(typeof(Modal.Core.Launch.GameSession),
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null,
            new object[] { instance, process, "secret-token-123" }, null)!;
        var got = new List<Modal.Core.Launch.GameLogLine>();
        var exited = new TaskCompletionSource();
        session.Exited += _ => exited.TrySetResult();
        typeof(Modal.Core.Launch.GameSession).GetMethod("Start", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(session, null);
        await Task.Delay(300); // subscribing late: the backlog must hand over what came first
        session.LogReceived += l => { lock (got) got.Add(l); };
        await exited.Task.WaitAsync(TimeSpan.FromSeconds(30));
        lock (got) return got.ToList();
    }

    // Rolls the old file away like log4j, then writes only to the file, slowly, with a stack trace and the token.
    // (Held open for the whole run and shared like Java's log4j does.)
    var fileOnly =
        "Move-Item logs/latest.log logs/old.log -Force; " +
        "$f = [IO.File]::Open((Join-Path (Get-Location) 'logs/latest.log'), 'Append', 'Write', 'ReadWrite, Delete'); " +
        "$w = New-Object IO.StreamWriter($f); $w.AutoFlush = $true; " +
        "foreach ($i in 1..6) { $w.WriteLine('[13:51:2' + $i + '] [main/INFO]: line ' + $i); Start-Sleep -Milliseconds 700 }; " +
        "$w.WriteLine('[13:51:29] [Render thread/ERROR]: boom secret-token-123'); " +
        "$w.WriteLine('	at a.b.C(C.java:1)'); " +
        "$w.WriteLine('[13:51:30] [main/WARN]: last line just before exit'); $w.Dispose()";
    var lines = Task.Run(() => RunFake(fileOnly, stalePrevious: true)).GetAwaiter().GetResult();
    Console.WriteLine($"file only: {lines.Count} lines");
    foreach (var l in lines) Console.WriteLine($"  {l.Level,-5} {l.Text}");

    // Appends to the previous run's file instead of rolling it (what some modpacks' logging does).
    var appending =
        "$f = [IO.File]::Open((Join-Path (Get-Location) 'logs/latest.log'), 'Append', 'Write', 'ReadWrite, Delete'); " +
        "$w = New-Object IO.StreamWriter($f); $w.AutoFlush = $true; " +
        "foreach ($i in 1..5) { $w.WriteLine('[13:53:0' + $i + '] [main/INFO]: appended ' + $i); Start-Sleep -Milliseconds 900 }; $w.Dispose()";
    lines = Task.Run(() => RunFake(appending, stalePrevious: true)).GetAwaiter().GetResult();
    Console.WriteLine($"appending to the old file: {lines.Count} lines (5 expected, none from the earlier run)");
    foreach (var l in lines) Console.WriteLine($"  {l.Level,-5} {l.Text}");

    // A real latest.log (if given), appended to: whatever is in it must not stop the reading.
    var realIndex = Array.IndexOf(args, "--gamelog");
    if (realIndex + 1 < args.Length && File.Exists(args[realIndex + 1]))
    {
        File.Copy(args[realIndex + 1], Path.Combine(logs, "latest.log"), true);
        lines = Task.Run(() => RunFake(appending, stalePrevious: false)).GetAwaiter().GetResult();
        Console.WriteLine($"real file appended to: {lines.Count} lines; last: {lines.LastOrDefault()?.Text}");
    }

    // Logs to the console and to the file: the console wins, nothing repeated.
    var both =
        "Remove-Item logs/latest.log -ErrorAction SilentlyContinue; " +
        "foreach ($i in 1..4) { $t = '[13:52:0' + $i + '] [main/INFO]: both ' + $i; Write-Output $t; Add-Content -Encoding utf8 logs/latest.log $t; Start-Sleep -Milliseconds 400 }";
    lines = Task.Run(() => RunFake(both, stalePrevious: false)).GetAwaiter().GetResult();
    Console.WriteLine($"console and file: {lines.Count} lines (4 expected)");
    foreach (var l in lines) Console.WriteLine($"  {l.Level,-5} {l.Text}");

    // Through the instance's own log, as the Logs tab sees it: lines from background threads (the game's output) must arrive.
    var instanceVm = new Modal.ViewModels.InstanceViewModel(services, instance);
    instanceVm.AppendLog("from the UI thread");
    Pump(300); // flushed, so the next line (from a background thread) is the one that schedules the flush
    Task.Run(() => { for (var i = 1; i <= 5; i++) instanceVm.AppendLog("from a background thread " + i); })
        .ContinueWith(t => { if (t.Exception is { } ex) Console.WriteLine("AppendLog threw: " + ex.InnerException?.Message); }).Wait();
    Pump(600);
    Console.WriteLine($"instance log: {instanceVm.Log.Count} lines (6 expected)");

    try { Directory.Delete(root, true); } catch { }
    return 0;
}

// `--probe a b c …`: pings each address given after --probe (to check a server's real address).
if (args.Contains("--probe"))
{
    var candidates = args.SkipWhile(a => a != "--probe").Skip(1).ToList();
    var results = Task.WhenAll(candidates.Select(async a =>
    {
        try
        {
            var where = await Task.Run(() => Modal.Core.Servers.ServerPinger.Locate(a));
            var status = await Task.Run(() => Modal.Core.Servers.ServerPinger.PingAsync(a));
            return $"online   {a,-30} → {where.Host}:{where.Port}  {status.PlayersOnline} players  {status.VersionName}  | {status.Motd.Replace('\n', ' ')}";
        }
        catch (Exception ex)
        {
            return $"failed   {a,-30} {ex.GetType().Name}: {ex.Message}";
        }
    }));
    while (!results.IsCompleted) Pump(200);
    foreach (var line in results.Result) Console.WriteLine(line);
    window.Close();
    return 0;
}

// `--serverlist`: every featured server pinged, the Servers tab, and "Add to instance".
if (args.Contains("--serverlist"))
{
    var d = vm.Discover;
    vm.OpenDiscover();
    Pump(1500);
    d.SelectedCategory = d.Categories.First(c => c.IsServers);
    Pump(25000);
    foreach (var s in d.Servers)
        Console.WriteLine($"{(s.IsOnline ? "online " : s.IsLoading ? "waiting" : "OFFLINE")}  {s.Name,-22} {s.Address,-28} {s.PlayersText,-16} {s.VersionText} {(s.IsOffline ? "— " + s.OfflineReason : "")}");
    Console.WriteLine($"{d.Servers.Count(s => s.IsOnline)} of {d.Servers.Count} online; game modes: {string.Join(", ", d.Filters.Groups.First().Options.Select(o => o.Label))}");
    Shot("serverlist-1", 500);
    var card = d.VisibleServers.First();
    _ = card.AddToInstanceCommand.ExecuteAsync(null);
    Shot("serverlist-2-add-dialog", 800);
    if (services.Dialogs.Current is InstallTargetViewModel pick) pick.ConfirmCommand.Execute(null);
    Pump(800);
    var listed = Modal.Core.Servers.ServerDirectory.List(services.InstanceStore.All.First().Model);
    Console.WriteLine($"multiplayer list of {services.InstanceStore.All.First().Name}: {string.Join(", ", listed.Select(l => l.Name))}");
    _ = card.AddToInstanceCommand.ExecuteAsync(null);
    Pump(600);
    if (services.Dialogs.Current is InstallTargetViewModel again) again.ConfirmCommand.Execute(null);
    Shot("serverlist-3-already", 600);
    window.Close();
    return 0;
}

// `--spinners`: spinners turn when seen, including ones that start inside something hidden and are shown later.
if (args.Contains("--spinners"))
{
    var visibleSpinner = new Modal.UI.Controls.LucideIcon { Kind = Modal.UI.Icons.LucideIconKind.LoaderCircle, Size = 40, Foreground = Avalonia.Media.Brushes.White, Classes = { "spin" } };
    var hiddenSpinner = new Modal.UI.Controls.LucideIcon { Kind = Modal.UI.Icons.LucideIconKind.LoaderCircle, Size = 40, Foreground = Avalonia.Media.Brushes.White, Classes = { "spin" } };
    var hiddenParent = new Border { Child = hiddenSpinner, IsVisible = false, Width = 60, Height = 60 };
    var test = new Window { Width = 200, Height = 100, Background = Avalonia.Media.Brushes.Black,
        Content = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Children = { new Border { Child = visibleSpinner, Width = 60, Height = 60 }, hiddenParent } } };
    test.Show();
    void Tick(int ms) { var end = DateTime.UtcNow.AddMilliseconds(ms); do { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Thread.Sleep(15); } while (DateTime.UtcNow < end); }
    byte[] Pixels(Visual v)
    {
        using var frame = test.CaptureRenderedFrame()!;
        var at = v.TranslatePoint(default, test)!.Value;
        var rect = new PixelRect((int)at.X, (int)at.Y, 40, 40);
        var buffer = new byte[40 * 40 * 4];
        unsafe { fixed (byte* p = buffer) frame.CopyPixels(rect, (IntPtr)p, buffer.Length, 160); }
        return buffer;
    }
    bool Turns(Visual v) { var a = Pixels(v); Tick(200); var b = Pixels(v); return !a.SequenceEqual(b); }
    Tick(500);
    Console.WriteLine($"visible spinner turns: {Turns(visibleSpinner)}");
    Tick(1500);
    hiddenParent.IsVisible = true;
    Tick(500);
    Console.WriteLine($"spinner shown after starting hidden turns: {Turns(hiddenSpinner)}");
    Console.WriteLine($"  both still turning a second later: {Turns(visibleSpinner)} / {Turns(hiddenSpinner)}");
    Modal.UI.Controls.AnimationPause.IsPaused = true;
    Tick(300);
    Console.WriteLine($"paused (minimized): still {(Turns(visibleSpinner) ? "TURNS" : "holds still")}");
    Modal.UI.Controls.AnimationPause.IsPaused = false;
    Tick(300);
    Console.WriteLine($"resumed: turns {Turns(visibleSpinner)}");
    test.Close();
    window.Close();
    return 0;
}

// `--hidden`: minimized for a few minutes, memory sampled every 10 s: does it settle or keep climbing?
if (args.Contains("--hidden"))
{
    vm.OpenHome();
    Pump(8000);
    using var allocations = new AllocationSampler();
    var gcs = GC.CollectionCount(0);
    var allocated = GC.GetTotalAllocatedBytes();
    var cpu = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime;
    window.WindowState = WindowState.Minimized;
    var minutes = args.Contains("--long") ? 10 : 3;
    for (var t = 0; t <= minutes * 60; t += 10)
    {
        if (t > 0) Pump(10_000);
        var now = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime;
        Console.WriteLine($"{t,4} s  {MemoryDiet.Measure()}   gen0 GCs {GC.CollectionCount(0) - gcs,4}   allocated {(GC.GetTotalAllocatedBytes() - allocated) / 1048576.0,6:F1} MB   cpu {(now - cpu).TotalMilliseconds,6:F0} ms");
    }
    Console.WriteLine("animated things still counted as visible:");
    foreach (var v in window.GetVisualDescendants().Where(v => v.IsEffectivelyVisible && (
                 v is Modal.UI.Controls.LucideIcon icon && icon.Classes.Contains("spin")
                 || v is ProgressBar
                 || v is Modal.UI.Controls.Skeleton
                 || v is Avalonia.Controls.Shapes.Ellipse e && e.Classes.Contains("dot"))))
        Console.WriteLine($"  {v.GetType().Name} {(v as Control)?.Name} opacity {v.Opacity:F2} in {v.FindAncestorOfType<UserControl>()?.GetType().Name ?? v.GetVisualParent()?.GetType().Name}"
                          + (v is ProgressBar pb ? $" indeterminate {pb.IsIndeterminate}" : ""));
    Console.WriteLine("what was allocated while minimized (sampled about every 100 KB):");
    foreach (var (type, count) in allocations.Top(25)) Console.WriteLine($"  {count,5}  {type}");
    window.Close();
    return 0;
}

// `--startup`: how long until the first page is on screen, and what that costs in memory.
if (args.Contains("--startup"))
{
    window.CaptureRenderedFrame()?.Dispose();
    var started = System.Diagnostics.Process.GetCurrentProcess().StartTime;
    Console.WriteLine($"first frame after {(DateTime.Now - started).TotalMilliseconds:F0} ms   {MemoryDiet.Measure()}");
    window.Close();
    return 0;
}

// `--leaks`: does leaving a page let its view go? Visits each page several times and counts the views still alive.
if (args.Contains("--leaks"))
{
    var pagesToTest = new (string Name, Action Go)[]
    {
        ("Home", vm.OpenHome), ("Instances", vm.OpenLibrary), ("Discover", () => vm.OpenDiscover()), ("Skins", vm.OpenSkins),
        ("Screenshots", () => vm.OpenPage(vm.Screenshots)), ("Servers", vm.OpenServers),
        ("Instance", () => vm.OpenInstance(services.InstanceStore.All.First())),
        ("Settings", () => { vm.OpenSettings(); }),
    };
    Pump(3000);
    foreach (var (name, go) in pagesToTest)
    {
        var views = new List<WeakReference>();
        var before = 0L;
        for (var i = 0; i < 5; i++)
        {
            go();
            Pump(1500);
            var view = name == "Settings"
                ? (object?)window.GetVisualDescendants().OfType<Modal.Views.Pages.SettingsView>().FirstOrDefault()
                : window.GetVisualDescendants().OfType<TransitioningContentControl>().First().GetVisualDescendants()
                    .OfType<UserControl>().FirstOrDefault(u => ReferenceEquals(u.DataContext, vm.CurrentPage));
            if (view is not null) views.Add(new WeakReference(view));
            services.Dialogs.Current?.Dismiss();
            vm.OpenPage(new BlankPage());
            Pump(800);
            if (i == 0) { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); before = GC.GetTotalMemory(true); }
        }
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        if (name == "Home")
            foreach (var p in window.GetVisualDescendants().OfType<TransitioningContentControl>().First().GetVisualChildren()
                         .SelectMany(c => c.GetVisualDescendants().Prepend(c)).OfType<Avalonia.Controls.Presenters.ContentPresenter>().Take(4))
                Console.WriteLine($"   slot {p.Name}: {p.Content?.GetType().Name ?? "empty"} visible {p.IsVisible} parent {p.TemplatedParent?.GetType().Name}");
        var alive = views.Count(w => w.IsAlive);
        Console.WriteLine($"{name,-12} views alive after leaving: {alive} of {views.Count}   managed grew {(GC.GetTotalMemory(true) - before) / 1048576.0,5:F1} MB over 4 more visits");
    }
    window.Close();
    return 0;
}

// `--catalog`: the five modules that come with Modal, added from Discover: games through Modal, real instance files, and
// Patch Notes asking Mojang for real (it needs the internet).
if (args.Contains("--catalog"))
{
    window.Width = 1400; window.Height = 900;
    services.Settings.Current.ReduceMotion = false;
    services.Settings.Save();
    vm.OpenDiscover(); Pump(2000);
    var d = vm.Discover;
    d.SelectedCategory = d.Categories.First(c => c.IsModules);
    Shot("cat-1-tab", 1200);
    Console.WriteLine($"listed: {string.Join(", ", d.VisibleModules.OfType<ModuleListingViewModel>().Select(l => $"{l.Name} {l.Byline}"))}");
    foreach (var listing in d.VisibleModules.OfType<ModuleListingViewModel>().ToList())
    {
        listing.AddCommand.Execute(null);
        Pump(800);
        var install = (Modal.ViewModels.Dialogs.ModuleInstallViewModel)services.Dialogs.Current!;
        Shot("cat-2-install-" + listing.Entry.Source.Manifest.Id.Split('.').Last(), 300);
        install.AllowCommand.Execute(null);
        Pump(700);
    }
    Pump(1000);
    foreach (var m in services.Modules.Items) Console.WriteLine($"{m.Name} {m.Version}: running {m.IsRunning}, error {m.Error ?? "none"}");
    Console.WriteLine($"sidebar: {string.Join(", ", vm.NavItems.Select(n => n.Title))}");
    Console.WriteLine($"discover: {string.Join(", ", d.Categories.Select(c => c.Title))}");
    void ClosePopups()
    {
        Pump(300);
        while (services.Dialogs.Current is Modal.ViewModels.Dialogs.ModulePopupViewModel open) { open.DismissCommand.Execute(null); Pump(300); }
    }

    // Real settings files, then games through Modal the way they end for real
    var instances = services.InstanceStore.All.ToList();
    foreach (var (instance, fov) in instances.Select((x, n) => (x, 70 + n * 5))) File.WriteAllText(Path.Combine(instance.Model.GameDirectory, "options.txt"), $"fov:{fov}\nmusic:0.5\n");
    for (var game = 0; game < 7; game++)
    {
        var instance = instances[game % instances.Count];
        services.Modules.GameStarted(instance);
        Pump(100);
        services.Modules.GameStopped(instance, 25 + game * 50, crashed: game is 2 or 4);
        Pump(350);
        if (game == 0) Shot("cat-3-first-game", 300);
        ClosePopups();
    }
    Pump(600);

    Control? Clicked(string text)
    {
        var button = window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == text) && b.IsEffectivelyVisible);
        button?.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        return button;
    }
    foreach (var (title, tag) in new[] { ("Milestones", "milestones"), ("Playtime", "playtime"), ("Crash Diary", "crashes"), ("Options Keeper", "keeper") })
    {
        vm.SelectedNav = vm.NavItems.First(n => n.Title.StartsWith(title));
        Pump(1200);
        var nodes = (((ModulePageViewModel)vm.SelectedNav.Page).Node?.Children.Count ?? -1);
        Console.WriteLine($"{title}: top parts {nodes}");
        Shot("cat-4-page-" + tag, 500);
    }

    // Their own tab in Settings, and the check mark everywhere
    vm.OpenSettings("Playtime"); Pump(1200);
    Shot("cat-4-settings-playtime", 500);
    vm.OpenSettings("Modules"); Pump(1200);
    Shot("cat-4-settings-modules", 500);
    services.Dialogs.Current?.Dismiss(); Pump(500);
    vm.SelectedNav = vm.NavItems.First(n => n.Title == "Options Keeper"); Pump(1200);

    // Options Keeper, on real files
    var kept = instances[0];
    var slot = Path.Combine(kept.Model.GameDirectory, "modal-snapshots", "slot-1", "options.txt");
    Console.WriteLine($"keeper: auto copy after a game exists {File.Exists(slot)}: {(File.Exists(slot) ? File.ReadAllText(slot).Replace("\n", " / ") : "")}");
    File.WriteAllText(Path.Combine(kept.Model.GameDirectory, "options.txt"), "fov:110\nmusic:0.1\n");
    Console.WriteLine($"keeper: pressed Save a copy now: {Clicked("Save a copy now") is not null}");
    Pump(800);
    Shot("cat-5-keeper-saved", 400);
    Console.WriteLine($"keeper log: {string.Join(" | ", services.Modules.Find("app.modal.options-keeper")!.Log.TakeLast(3))}");
    Console.WriteLine($"keeper pressed Put it back: {Clicked("Put it back") is not null}");
    Pump(800);
    Shot("cat-6-keeper-ask", 400);
    Clicked("Put it back");
    Pump(800);
    Console.WriteLine($"keeper: options.txt now {File.ReadAllText(Path.Combine(kept.Model.GameDirectory, "options.txt")).Replace("\n", " / ")}");
    ClosePopups();

    // Patch Notes, really asking Mojang
    vm.OpenDiscover(); Pump(1500);
    d.SelectedCategory = d.Categories.First(c => c.Title == "Patch notes");
    Pump(1000);
    Shot("cat-7-notes-gate", 400);
    Console.WriteLine($"patch notes gate: {d.ShowModuleGate}");
    d.AgreeToModuleTabCommand.Execute(null);
    for (var waited = 0; waited < 20 && d.ModuleResults.Count == 0 && d.ModuleTabError is null; waited++) Pump(500);
    Pump(3000);
    Console.WriteLine($"patch notes: {d.ModuleResults.Count} results, error {d.ModuleTabError ?? "none"}, pictures {d.ModuleResults.Take(8).Count(r => r.HasPicture)} of first 8, first: {d.ModuleResults.FirstOrDefault()?.Title}");
    Shot("cat-8-notes", 500);
    d.Query = "26.1";
    Pump(1500);
    Console.WriteLine($"search 26.1: {d.ModuleResults.Count} results, first {d.ModuleResults.FirstOrDefault()?.Title}");
    d.Query = "";
    Pump(1200);
    d.ModuleResults.FirstOrDefault()?.OpenCommand.Execute(null);
    for (var waited = 0; waited < 16 && services.Dialogs.Current is null; waited++) Pump(500);
    Shot("cat-9-notes-read", 500);
    Console.WriteLine($"read: {(services.Dialogs.Current as Modal.ViewModels.Dialogs.ModulePopupViewModel)?.Title}; log: {services.Modules.Find("app.modal.patch-notes")!.Log.LastOrDefault()}");
    ClosePopups();

    vm.OpenHome(); Pump(2500);
    if (window.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Text == "From your modules") is { } heading
        && heading.GetVisualAncestors().OfType<ScrollViewer>().FirstOrDefault() is { } scroller)
    {
        scroller.Offset = new Vector(0, (heading.TranslatePoint(default, (Visual)scroller.Content!)?.Y ?? 0) - 24);
        Pump(400);
        Shot("cat-10-home", 500);
    }
    Console.WriteLine("cards: " + string.Join(" | ", services.Modules.Cards.Select(c => $"{c.ModuleName}: {c.Title} / {c.Text}")));
    window.Close();
    return 0;
}

// `--permissions`: module API 3 through the real host: every action of a test module with everything allowed, each consent
// window, the limits, the sidebar and Settings tab, and the official modules' new pages.
// `--pack-update-safe`: updating a real modpack from Modrinth, in a sandbox: with a game holding its files, with the leftovers
// of an update that never finished, failing half way, and for real. Then a row's own update button. Needs the internet.
if (args.Contains("--pack-update-safe"))
{
    window.Width = 1300; window.Height = 760;
    var problems = 0;
    T Wait<T>(Task<T> task) { while (!task.IsCompleted) Pump(50); return task.GetAwaiter().GetResult(); }
    void WaitDone(Task task) { while (!task.IsCompleted) Pump(50); task.GetAwaiter().GetResult(); }
    void Check(string what, bool ok, string detail = "")
    {
        if (!ok) problems++;
        Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}{(detail.Length > 0 ? ": " + detail : "")}");
    }
    const string fabulouslyOptimized = "1KVo5zza", oldVersion = "OuZrT7BT", newVersion = "FLkaba1E";

    var project = (Wait(services.Modrinth.GetProjectsAsync(new[] { fabulouslyOptimized }, CancellationToken.None))).First();
    var inst = (Wait(services.Modpacks.InstallAsync(project, oldVersion)))!;
    var oldGame = inst.Model.Config.GameVersion;
    var mods = inst.Model.ModsDirectory;
    string[] Jars() => Directory.GetFiles(mods).Select(f => Path.GetFileName(f)!).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray();
    var oldJars = Jars();
    Console.WriteLine($"installed {inst.Model.Config.VersionLabel} (Minecraft {inst.Model.Config.GameVersion}): {oldJars.Length} mods");

    // The player's own things, which an update must leave alone, and a mod they turned off.
    File.WriteAllText(Path.Combine(mods, "my-own-mod-1.0.jar"), "mine");
    Directory.CreateDirectory(Path.Combine(inst.Model.GameDirectory, "resourcepacks"));
    File.WriteAllText(Path.Combine(inst.Model.GameDirectory, "resourcepacks", "my-pack.zip"), "mine");
    var turnedOff = oldJars.First(n => n.StartsWith("zoomify", StringComparison.OrdinalIgnoreCase));
    File.Move(Path.Combine(mods, turnedOff), Path.Combine(mods, turnedOff + ".disabled"));
    var before = Jars();
    var ownedBefore = File.ReadAllText(Path.Combine(inst.Model.Directory, "modpack-files.json"));
    var versions = Wait(services.Modpacks.VersionsAsync(inst));
    var target = versions.First(v => v.Id == newVersion);
    Console.WriteLine($"updating to {target.VersionNumber}");

    bool Unchanged() => Jars().SequenceEqual(before) && File.ReadAllText(Path.Combine(inst.Model.Directory, "modpack-files.json")) == ownedBefore
        && inst.Model.Config.ModpackVersionId == oldVersion && inst.Model.Config.GameVersion == oldGame
        && !Directory.Exists(Path.Combine(inst.Model.Directory, ".pack-update"));

    // 1. A game Modal doesn't know about holds the jars, as one started before Modal was restarted would.
    var held = before.Where(n => n.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) && n != "my-own-mod-1.0.jar")
        .Select(n => new FileStream(Path.Combine(mods, n), FileMode.Open, FileAccess.Read, FileShare.Read)).ToList();
    var worked = Wait(services.Modpacks.UpdateAsync(inst, target));
    foreach (var stream in held) stream.Dispose();
    Check("game holding the files: refused", !worked);
    Check("game holding the files: nothing changed, nothing added", Unchanged(), $"{Jars().Length} files");

    // 2. Something fails half way through the swap: a folder where a new file has to go.
    var targetPlan = Wait(new ModpackInstaller(services.Modrinth, services.Paths.Cache, services.CurseForge)
        .PrepareVersionAsync(ModSource.Modrinth, fabulouslyOptimized, inst.Name, newVersion, CancellationToken.None));
    var incomingNames = targetPlan.Files.Where(f => f.Path.StartsWith("mods/", StringComparison.Ordinal)).Select(f => Path.GetFileName(f.Path)).ToList();
    var blocker = Path.Combine(mods, incomingNames.Except(before, StringComparer.OrdinalIgnoreCase).Last(n => !n.StartsWith("zoomify", StringComparison.OrdinalIgnoreCase)));
    Directory.CreateDirectory(blocker);
    var mid = before.ToList();
    worked = Wait(services.Modpacks.UpdateAsync(inst, target));
    Directory.Delete(blocker);
    Check("failing half way: reported", !worked);
    Check("failing half way: put back as it was", Unchanged(), $"{Jars().Length} files");

    // 3. What the old update left behind in your folder: the new jars beside the old ones, nothing recorded.
    WaitDone(Modal.Core.Net.Downloader.DownloadAsync(targetPlan.Files.Where(f => f.Path.StartsWith("mods/", StringComparison.Ordinal))
        .Select(f => new Modal.Core.Net.DownloadItem(f.Url, Path.Combine(inst.Model.GameDirectory, f.Path), f.Sha1, f.Size))));
    File.Delete(Path.Combine(mods, Path.GetFileName(targetPlan.Files.First(f => f.Path.Contains("zoomify", StringComparison.OrdinalIgnoreCase)).Path)));
    Console.WriteLine($"doubled like the broken update left it: {Jars().Length} files");

    // 4. The update, for real.
    worked = Wait(services.Modpacks.UpdateAsync(inst, target));
    Check("update: worked", worked);
    var expected = targetPlan.Files.Where(f => f.Path.StartsWith("mods/", StringComparison.Ordinal)).Select(f => Path.GetFileName(f.Path)!).ToHashSet(StringComparer.OrdinalIgnoreCase);
    var now = Jars();
    var extra = now.Where(n => !expected.Contains(n.Replace(".disabled", "")) && n != "my-own-mod-1.0.jar").ToList();
    var absent = expected.Where(n => !now.Contains(n) && !now.Contains(n + ".disabled")).ToList();
    Check("update: no old jars left", extra.Count == 0, string.Join(", ", extra.Take(5)));
    Check("update: every new jar there", absent.Count == 0, string.Join(", ", absent.Take(5)));
    var names = now.Where(n => n != "my-own-mod-1.0.jar").ToList();
    Check("update: your own mod kept", now.Contains("my-own-mod-1.0.jar"));
    Check("update: your own resource pack kept", File.Exists(Path.Combine(inst.Model.GameDirectory, "resourcepacks", "my-pack.zip")));
    Check("update: the mod you turned off stays off", now.Any(n => n.StartsWith("zoomify", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
        && !now.Any(n => n.StartsWith("zoomify", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)));
    Check("update: version recorded", inst.Model.Config.ModpackVersionId == newVersion && inst.Model.Config.GameVersion == targetPlan.GameVersion, $"{inst.Model.Config.VersionLabel}, Minecraft {inst.Model.Config.GameVersion}");
    var owned = System.Text.Json.JsonSerializer.Deserialize<List<string>>(File.ReadAllText(Path.Combine(inst.Model.Directory, "modpack-files.json")))!;
    Check("update: the pack's list is the new version's", owned.Where(p => p.StartsWith("mods/", StringComparison.Ordinal)).Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(expected));
    Check("update: mod records match the folder", ModInstaller.LoadIndex(inst.Model).Keys.All(k => now.Contains(k) || now.Contains(k + ".disabled")), $"{ModInstaller.LoadIndex(inst.Model).Count} records");
    Check("update: side folder gone", !Directory.Exists(Path.Combine(inst.Model.Directory, ".pack-update")));

    // 5. Back down again, and up: a second update starts clean.
    var back = versions.First(v => v.Id == oldVersion);
    Check("back to the old version: worked", Wait(services.Modpacks.UpdateAsync(inst, back)));
    var oldSet = oldJars.ToHashSet(StringComparer.OrdinalIgnoreCase);
    var afterBack = Jars().Where(n => n != "my-own-mod-1.0.jar" && !oldSet.Contains(n.Replace(".disabled", ""))).ToList();
    Check("back to the old version: only its jars", afterBack.Count == 0, string.Join(", ", afterBack.Take(5)));

    // 6. A row's own button. Fabric API has many versions for this Minecraft: an old one, and newer ones to find.
    const string fabricApi = "P7dR8mSH";
    var game = inst.Model.Config.GameVersion;
    var apiVersions = (Wait(services.Modrinth.GetVersionsAsync(fabricApi))).Where(v => v.GameVersions.Contains(game) && v.Loaders.Contains("fabric")).ToList();
    Console.WriteLine($"Fabric API has {apiVersions.Count} versions for Minecraft {game}; newest {apiVersions[0].VersionNumber}");
    foreach (var jar in Directory.GetFiles(mods, "fabric-api-*")) File.Delete(jar);
    WaitDone(ModInstaller.UpdateIndexAsync(inst.Model, index => { foreach (var k in index.Keys.Where(k => k.StartsWith("fabric-api-", StringComparison.Ordinal)).ToList()) index.Remove(k); }));
    WaitDone(services.ModInstaller.InstallAsync(ModSource.Modrinth, fabricApi, inst.Model, null, CancellationToken.None, apiVersions[^1].Id));
    var oldApi = Directory.GetFiles(mods, "fabric-api-*").Single();

    vm.OpenInstance(inst);
    Pump(1500);
    var detail = (InstanceDetailViewModel)vm.CurrentPage;
    detail.SelectedKind = detail.ContentKinds.First(k => k.Title == "Mods");
    Pump(6000);
    var rows = detail.Items.OfType<InstalledModViewModel>().ToList();
    Console.WriteLine($"{rows.Count} rows, {rows.Count(r => r.HasUpdate)} with an update, still checking {rows.Count(r => r.IsCheckingUpdate)}");
    foreach (var r in rows.Where(r => r.HasUpdate).Take(8)) Console.WriteLine($"  {r.Name}: {r.FileName} -> {r.Update!.FileName} ({r.UpdateTip})");
    var apiRow = rows.First(r => r.FileName == Path.GetFileName(oldApi));
    Check("row: finds the old Fabric API's update", apiRow.HasUpdate, apiRow.UpdateTip);
    Check("row: nothing found for your own mod", !rows.First(r => r.FileName == "my-own-mod-1.0.jar").HasUpdate);
    Check("row: tip without an update", rows.First(r => r.FileName == "my-own-mod-1.0.jar").UpdateTip == "No update available");
    Shot("rows-updates", 800);

    // With a game holding it: nothing happens to it.
    using (new FileStream(oldApi, FileMode.Open, FileAccess.Read, FileShare.Read))
    {
        WaitDone(apiRow.UpdateCommand.ExecuteAsync(null));
        Check("row: game holding it: refused, no second copy", Directory.GetFiles(mods, "fabric-api-*").SequenceEqual(new[] { oldApi }));
    }
    var wanted = apiRow.Update!;
    WaitDone(apiRow.UpdateCommand.ExecuteAsync(null));
    Pump(800);
    Check("row: update leaves one copy, the new one", Directory.GetFiles(mods, "fabric-api-*").Select(Path.GetFileName).SequenceEqual(new[] { wanted.FileName }), string.Join(", ", Directory.GetFiles(mods, "fabric-api-*").Select(Path.GetFileName)));
    Check("row: record moved to the new file", ModInstaller.LoadIndex(inst.Model).Keys.Count(k => k.StartsWith("fabric-api-", StringComparison.Ordinal)) == 1);

    // A file Modal didn't install, and turned off: recognised by its hash, replaced, stays off.
    foreach (var jar in Directory.GetFiles(mods, "fabric-api-*")) File.Delete(jar);
    WaitDone(ModInstaller.UpdateIndexAsync(inst.Model, index => { foreach (var k in index.Keys.Where(k => k.StartsWith("fabric-api-", StringComparison.Ordinal)).ToList()) index.Remove(k); }));
    var oldFile = Wait(services.Modrinth.GetFileAsync(fabricApi, apiVersions[^1].Id));
    var byHand = Path.Combine(mods, "renamed-by-hand.jar.disabled");
    WaitDone(Modal.Core.Net.Downloader.DownloadFileAsync(new Modal.Core.Net.DownloadItem(oldFile!.DownloadUrl!, byHand, oldFile.Sha1), CancellationToken.None));
    detail.LoadContentCommand.Execute(null);
    Pump(5000);
    var handRow = detail.Items.OfType<InstalledModViewModel>().First(r => r.Mod.FilePath == byHand);
    Check("row: a file Modal didn't install is recognised", handRow.HasUpdate, handRow.UpdateTip);
    WaitDone(handRow.UpdateCommand.ExecuteAsync(null));
    Pump(800);
    var afterHand = Directory.GetFiles(mods).Select(Path.GetFileName).Where(n => n!.StartsWith("fabric-api-", StringComparison.Ordinal) || n.StartsWith("renamed-by-hand", StringComparison.Ordinal)).ToList();
    Check("row: its old file is gone, the new one stays off", afterHand.Count == 1 && afterHand[0]!.EndsWith(".disabled", StringComparison.Ordinal), string.Join(", ", afterHand));

    // Blue beside grey, in both layouts; and updating a row far down the list stays there.
    detail.LoadContentCommand.Execute(null);
    Pump(5000);
    var listBox = window.GetVisualDescendants().OfType<ListBox>().First(l => l.Classes.Contains("content-list"));
    var scroller = listBox.GetVisualDescendants().OfType<ScrollViewer>().First();
    var polytone = detail.Items.OfType<InstalledModViewModel>().First(r => r.Name.Contains("Polytone"));
    Check("row: Polytone has an update", polytone.HasUpdate, polytone.UpdateTip);
    scroller.Offset = new Vector(0, 2650);
    Pump(800);
    var offsetBefore = scroller.Offset.Y;
    Shot("rows-blue-cards", 600);
    services.Settings.Current.LinesLayout = true;
    vm.IsLinesLayout = true;
    Shot("rows-blue-lines", 900);
    services.Settings.Current.LinesLayout = false;
    vm.IsLinesLayout = false;
    Pump(500);
    scroller.Offset = new Vector(0, 2650);
    Pump(500);
    offsetBefore = scroller.Offset.Y;
    WaitDone(polytone.UpdateCommand.ExecuteAsync(null));
    Pump(1500);
    Check("row: the list stays where it was after an update", Math.Abs(scroller.Offset.Y - offsetBefore) < 80, $"{offsetBefore:0} -> {scroller.Offset.Y:0}");
    Check("row: the updated row is grey again", !detail.Items.OfType<InstalledModViewModel>().First(r => r.Name.Contains("Polytone")).HasUpdate);
    scroller.Offset = new Vector(0, 0);

    // The banner, in the themes
    inst.Model.Config.ModpackBannerUrl =args.Length > Array.IndexOf(args, "--pack-update-safe") + 1 ? args[Array.IndexOf(args, "--pack-update-safe") + 1] : inst.Model.Config.ModpackBannerUrl;
    _ = inst.LoadBannerAsync();
    Shot("rows-banner-dark", 1500);
    Theme(ThemePreference.Light);
    Shot("rows-banner-light", 1200);
    Theme(ThemePreference.Dark);

    Console.WriteLine(problems == 0 ? "ALL OK" : $"{problems} PROBLEMS");
    window.Close();
    return problems == 0 ? 0 : 1;
}

// `--break-versions`: a project's Versions tab with the hardest data it meets. The real list of a project (demo), then
// the same list swapped for a worst case, none, one and 1,000 versions, in the side panel and on the full page, at the
// default and the narrowest window, larger interface, light theme and both layouts. Needs the internet for the demo.
// `--sidebar-menus`: the narrow sidebar's sliding name tip (hovering one row, moving on, sweeping over all of them),
// the accent bar gliding over the rows between two pages, the instance page's ⋯ menu, a screenshot's ⋯ and right-click
// menu, menu frames at 140% (even on every side), and exporting an instance as a .mrpack read back as Modal reads one.
if (args.Contains("--sidebar-menus"))
{
    window.Width = 1200; window.Height = 780;
    var bad = 0;
    void Check(string what, bool ok, string detail = "")
    {
        if (!ok) bad++;
        Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}{(detail.Length > 0 ? ": " + detail : "")}");
    }
    Pump(3000);
    var oldMotion = services.Settings.Current.ReduceMotion;
    Modal.UI.Controls.Motion.IsEnabled = true; // what Settings › Reduce motion off sets
    services.Settings.Current.ReduceMotion = false;
    Pump(200);

    // 1. The narrow sidebar's names
    vm.SidebarWidth = MainWindowViewModel.CompactSidebarWidth;
    Pump(1000);
    Modal.UI.Controls.Motion.IsEnabled = true; // (changing the sidebar's width applies the settings again)
    Console.WriteLine("motion on: " + Modal.UI.Controls.Motion.IsEnabled + ", vm reduce: " + vm.ReduceMotion);
    var nav = window.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "NavList");
    var rows = nav.GetRealizedContainers().OfType<Control>().ToList();
    var tip = window.GetVisualDescendants().OfType<Control>().First(c => c.Name == "SidebarTip");
    var tipText = window.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>().First(c => c.Name == "SidebarTipText");
    Point Mid(Control c) => c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), window) ?? default;
    string Title(int i) => ((NavItem)rows[i].DataContext!).Title;
    double Blur() => (tip.Effect as Avalonia.Media.BlurEffect)?.Radius ?? 0;
    double Off(int i) => Math.Abs((tip.TranslatePoint(new Point(0, tip.Bounds.Height / 2), window)?.Y ?? 0) - Mid(rows[i]).Y);
    bool AnyOldTip() => window.GetVisualDescendants().OfType<Control>().Any(c => ToolTip.GetIsOpen(c) && c.Classes.Contains("navtip"));

    window.MouseMove(Mid(rows[0]));
    Pump(120);
    Check("tip: waits a moment first", tip.Opacity < 0.05, $"opacity {tip.Opacity:0.00}");
    Pump(500);
    Check("tip: then shows the row's name beside it", tip.Opacity > 0.95 && tipText.Content as string == Title(0) && Off(0) < 2,
        $"\"{tipText.Content}\", {Off(0):0.0} px off");
    Shot("tip-first", 0);
    // Watched as it happens (a move in this test window takes as long as the slide itself)
    var peak = 0.0;
    var sawSwap = false;
    var ys = new List<double>();
    tip.PropertyChanged += (_, e) =>
    {
        if (e.Property == Visual.EffectProperty) peak = Math.Max(peak, Blur());
        if (e.Property == Canvas.TopProperty) ys.Add(tip.TranslatePoint(new Point(0, tip.Bounds.Height / 2), window)?.Y ?? 0);
    };
    tipText.PropertyChanged += (_, e) =>
    {
        if (e.Property == Avalonia.Controls.Presenters.ContentPresenter.ContentProperty && tipText.Content as string == Title(4))
            sawSwap = ys.Count > 0 && Math.Abs(ys[^1] - Mid(rows[4]).Y) > 8 && Math.Abs(ys[^1] - Mid(rows[0]).Y) > 8;
    };
    window.MouseMove(Mid(rows[4]));
    Pump(300);
    Console.WriteLine("  slide: " + string.Join(", ", ys.Distinct().Select(y => y.ToString("0"))));
    Check("tip: slides to the next row, blurred by its speed", peak > 1.5, $"blur up to {peak:0.0}");
    Check("tip: the name changes on the way, not before or after", sawSwap);
    Pump(400);
    Check("tip: arrives sharp, with that row's name", Blur() == 0 && tipText.Content as string == Title(4) && Off(4) < 2, $"\"{tipText.Content}\", {Off(4):0.0} px off");
    Shot("tip-arrived", 0);

    // Sweeping over every row (and the buttons below) quickly, back and forth: one tip, never a stuck or missing one
    var all = rows.Concat(window.GetVisualDescendants().OfType<Control>().Where(c => c.Classes.Contains("navtip") && c is Button && c.IsEffectivelyVisible)).ToList();
    for (var pass = 0; pass < 4; pass++)
        foreach (var row in pass % 2 == 0 ? all : Enumerable.Reverse(all))
        {
            window.MouseMove(Mid(row));
            Pump(12);
        }
    window.MouseMove(Mid(rows[2]));
    Pump(500);
    Check("tip: after sweeping over all of them, it's on the last one, with its name", tip.Opacity > 0.95 && tipText.Content as string == Title(2) && Off(2) < 2,
        $"\"{tipText.Content}\", {Off(2):0.0} px off, opacity {tip.Opacity:0.00}");
    Check("tip: no row opened a tooltip of its own", !AnyOldTip());
    window.MouseMove(new Point(700, 400));
    Pump(500);
    Check("tip: leaving the sidebar, it goes", tip.Opacity < 0.05);
    window.MouseMove(Mid(rows[1]));
    Pump(80);
    Check("tip: back within a second, it shows at once", tip.Opacity > 0.3 && tipText.Content as string == Title(1));
    window.MouseMove(new Point(700, 400));
    Pump(500);

    // 2. The accent bar between two pages far apart, over the rows between them
    vm.SidebarWidth = MainWindowViewModel.DefaultSidebarWidth;
    Pump(800);
    Modal.UI.Controls.Motion.IsEnabled = true;
    vm.SelectedNav = vm.NavItems[0];
    Pump(1500);
    var layer = window.GetVisualDescendants().OfType<Canvas>().First(c => c.Name == "NavGlide");
    rows = nav.GetRealizedContainers().OfType<Control>().ToList();
    var startY = Mid(rows[0]).Y;
    var endY = Mid(rows[^1]).Y;
    vm.SelectedNav = vm.NavItems[^1];
    var seen = new List<double>();
    for (var n = 0; n < 24; n++)
    {
        Pump(12);
        if (layer.Children.FirstOrDefault() is Control stand) seen.Add(Mid(stand).Y);
        if (n == 9) Shot("bar-gliding", 0);
    }
    var between = seen.Count(y => y > startY + 10 && y < endY - 10);
    Check("bar: drawn over the list on its way", seen.Count > 4, $"{seen.Count} frames");
    Check("bar: passes over the rows between", between >= 3, $"{between} frames between, from {startY:0} to {endY:0}: " + string.Join(", ", seen.Select(y => y.ToString("0"))));
    Check("bar: always moving one way", seen.Zip(seen.Skip(1)).All(p => p.Second >= p.First - 0.5));
    Pump(500);
    var endBar = rows[^1].GetVisualDescendants().OfType<Control>().First(c => c.Name == "PART_Indicator");
    Check("bar: then the row's own bar, the stand-in gone", layer.Children.Count == 0 && endBar.Opacity > 0.99, $"{layer.Children.Count} left, bar {endBar.Opacity:0.00}");

    // 3. The instance page's ⋯ menu, at 140% (its frame even on every side)
    UiScale.Initialize(services.Settings, null);
    UiScale.Set(1.4);
    window.Width = 1500; window.Height = 1000;
    var inst = services.InstanceStore.All.First(i => i.SupportsMods);
    vm.OpenInstance(inst);
    Pump(2500);
    var heroMore = window.GetVisualDescendants().OfType<Button>().First(b => ToolTip.GetTip(b) as string == "More");
    Check("instance: no banner or folder buttons in the header",
        !window.GetVisualDescendants().OfType<Button>().Any(b => ToolTip.GetTip(b) as string is "Change the banner" or "Open instance folder"));
    heroMore.Flyout!.ShowAt(heroMore);
    Pump(800);
    foreach (var root in window.GetVisualDescendants().OfType<FlyoutPresenter>())
    {
        Console.WriteLine($"  presenter {root.Bounds}, parent {root.GetVisualParent()?.GetType().Name} {(root.GetVisualParent() as Visual)?.Bounds}");
        foreach (var v in root.GetVisualDescendants().Take(4)) Console.WriteLine($"    {v.GetType().Name} {v.Bounds} clip {v.ClipToBounds}");
    }
    foreach (var popup in window.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.PopupRoot>()) Console.WriteLine($"  popup root {popup.Bounds}");
    foreach (var host in window.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.OverlayPopupHost>()) Console.WriteLine($"  overlay host {host.Bounds} clip {host.ClipToBounds}");    Shot("instance-heroMore", 300);
    heroMore.Flyout.Hide();
    Pump(400);

    // 4. A screenshot's menu
    var shotsDir = Path.Combine(inst.Model.GameDirectory, "screenshots");
    Directory.CreateDirectory(shotsDir);
    using (var surface = SkiaSharp.SKSurface.Create(new SkiaSharp.SKImageInfo(320, 180)))
    {
        surface.Canvas.Clear(new SkiaSharp.SKColor(70, 130, 180));
        using var data = surface.Snapshot().Encode(SkiaSharp.SKEncodedImageFormat.Png, 90);
        File.WriteAllBytes(Path.Combine(shotsDir, "2026-11-06_12.00.00.png"), data.ToArray());
    }
    vm.SelectedNav = vm.NavItems.First(n => n.Title == "Screenshots");
    Pump(3000);
    var shotMore = window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => ToolTip.GetTip(b) as string == "More");
    Check("screenshots: one ⋯ button instead of four", shotMore is not null &&
        !window.GetVisualDescendants().OfType<Button>().Any(b => ToolTip.GetTip(b) as string is "Delete" or "Show in folder"));
    if (shotMore is not null)
    {
        shotMore.Flyout!.ShowAt(shotMore);
        Pump(800);
        Shot("screenshot-heroMore", 300);
        shotMore.Flyout.Hide();
        Pump(400);
        var card = shotMore.GetVisualAncestors().OfType<Button>().First(b => b.ContextFlyout is not null);
        Check("screenshots: right-click has the same menu", card.ContextFlyout is Flyout { Content: Modal.Views.Components.ScreenshotMenu });
        card.ContextFlyout!.ShowAt(card);
        Pump(800);
        Shot("screenshot-right-click", 300);
        card.ContextFlyout.Hide();
        Pump(300);
    }
    UiScale.Set(1.0);
    window.Width = 1200; window.Height = 780;
    Pump(800);

    // 5. Exporting: real mods (some on Modrinth, one that isn't), settings, and a world that stays out
    var mods = inst.Model.ModsDirectory;
    Directory.CreateDirectory(mods);
    var real = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Modal", "instances", "Fabulously Optimized (2)", "minecraft", "mods");
    var copied = Directory.Exists(real) ? Directory.GetFiles(real, "*.jar").Take(3).ToList() : new List<string>();
    foreach (var jar in copied) File.Copy(jar, Path.Combine(mods, Path.GetFileName(jar)), overwrite: true);
    File.WriteAllBytes(Path.Combine(mods, "my-own-mod-1.0.jar"), System.Text.Encoding.UTF8.GetBytes("not on Modrinth " + Guid.NewGuid()));
    Directory.CreateDirectory(Path.Combine(inst.Model.GameDirectory, "config"));
    File.WriteAllText(Path.Combine(inst.Model.GameDirectory, "config", "sodium-options.json"), "{ }");
    File.WriteAllText(Path.Combine(inst.Model.GameDirectory, "options.txt"), "fov:0.5");
    Directory.CreateDirectory(Path.Combine(inst.Model.GameDirectory, "saves", "World"));
    File.WriteAllText(Path.Combine(inst.Model.GameDirectory, "saves", "World", "level.dat"), "x");
    var exported = Path.Combine(output, "export-test.mrpack");
    var result = Task.Run(() => Modal.Core.Mods.ModpackExporter.ExportAsync(inst.Model, inst.Name, "1.0", services.Modrinth, exported)).GetAwaiter().GetResult();
    using (var zip = System.IO.Compression.ZipFile.OpenRead(exported))
    {
        var names = zip.Entries.Select(e => e.FullName).ToList();
        Check("export: the real mods link to Modrinth", result.Linked == copied.Count, $"{result.Linked} of {copied.Count} linked");
        Check("export: a mod Modrinth doesn't have is in the pack", names.Contains("overrides/mods/my-own-mod-1.0.jar"));
        Check("export: settings come along", names.Contains("overrides/config/sodium-options.json") && names.Contains("overrides/options.txt"));
        Check("export: worlds stay out", !names.Any(n => n.Contains("saves/")));
    }
    var read = typeof(Modal.Core.Mods.ModpackInstaller).GetMethod("Read", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
    var plan = (Modal.Core.Mods.ModpackPlan)read.Invoke(null, new object[] { exported, "", "", "1.0", inst.Name })!;
    Check("export: Modal reads it back as it reads any pack", plan.Files.Count == result.Linked && plan.Loader == inst.Model.Config.Loader && plan.GameVersion == inst.Model.Config.GameVersion,
        $"{plan.Files.Count} files, {plan.Loader} {plan.LoaderVersion}, Minecraft {plan.GameVersion}");

    services.Settings.Current.ReduceMotion = oldMotion;
    Console.WriteLine(bad == 0 ? "ALL OK" : $"{bad} PROBLEMS");
    window.Close();
    return bad == 0 ? 0 : 1;
}

// `--shrink-row`: the row a version's name and details sit in, at widths too narrow for everything.
if (args.Contains("--shrink-row"))
{
    var bad = 0;
    (TextBlock A, TextBlock B, Modal.Controls.ShrinkRow Row) Make(bool drop, double width)
    {
        var a = new TextBlock { Text = "on May 25, 2026  ·  603.4K downloads", TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
        var b = new TextBlock { Text = "  ·  121 KB" };
        var row = new Modal.Controls.ShrinkRow { DropRest = drop, Children = { a, b } };
        row.Measure(new Size(width, 40));
        row.Arrange(new Rect(0, 0, width, 40));
        return (a, b, row);
    }
    var wide = Make(true, 600);
    var full = wide.A.Bounds.Width;
    bool Ok(string what, bool ok) { Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}"); if (!ok) bad++; return ok; }
    Ok("room for both: both shown, in a line", wide.B.Bounds.X < 600 && wide.B.Bounds.X >= full);
    var tight = Make(true, full + 10);
    Ok("no room for the size: it's dropped, the rest stays whole", tight.B.Bounds.X > tight.Row.Bounds.Width && Math.Abs(tight.A.Bounds.Width - full) < 1);
    var tiny = Make(true, 120);
    Ok("narrower still: the rest is cut short", tiny.A.Bounds.Width <= 120 && tiny.B.Bounds.X > 120);
    var name = Make(false, 150);
    Ok("a name with a badge: the badge stays beside it, the name gives way", name.B.Bounds.Right <= 150.5 && name.A.Bounds.Width < full);
    return bad;
}

// `--media-bar`: the video player's bar under a real (headless) pointer: hovering thickens it, pressing and dragging
// scrubs, releasing commits, and the pointer leaving lets it thin again.
if (args.Contains("--media-bar"))
{
    var bad = 0;
    bool Ok(string what, bool ok) { Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}"); if (!ok) bad++; return ok; }
    var bar = new Modal.Controls.MediaBar { Value = 0.25, Buffered = 0.6, Fill = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#5CC8FF")) };
    var test = new Window
    {
        Width = 440, Height = 90,
        Content = new Border { Background = Avalonia.Media.Brushes.Black, Padding = new Thickness(20, 36), Child = bar },
    };
    test.Show();
    Pump(300);
    void Save(string name)
    {
        Pump(400);
#pragma warning disable CS0618
        test.CaptureRenderedFrame()?.Save(Path.Combine(output, name + ".png"));
#pragma warning restore CS0618
    }
    Save("media-bar-idle");
    var scrubbed = new List<double>();
    double? committed = null;
    double? hovered = null;
    bar.Scrubbed += v => scrubbed.Add(v);
    bar.Committed += v => committed = v;
    bar.Hovered += v => hovered = v;
    var y = 45;
    test.MouseMove(new Point(320, y));
    Save("media-bar-hover");
    Ok($"hovering reports where (0.75 expected, {hovered:0.00})", hovered is { } h && Math.Abs(h - 0.75) < 0.02);
    test.MouseDown(new Point(320, y), Avalonia.Input.MouseButton.Left);
    Ok($"pressing jumps there (value {bar.Value:0.00})", Math.Abs(bar.Value - 0.75) < 0.02 && bar.IsDragging);
    test.MouseMove(new Point(120, y));
    test.MouseMove(new Point(500, y)); // past the end: held at the end
    Save("media-bar-drag");
    Ok($"dragging follows, held to the bar's ends (last {scrubbed.LastOrDefault():0.00})", scrubbed.Count >= 3 && scrubbed.Any(v => Math.Abs(v - 0.25) < 0.02) && Math.Abs(scrubbed[^1] - 1) < 0.001);
    Ok("nothing committed while dragging", committed is null);
    test.MouseUp(new Point(200, y), Avalonia.Input.MouseButton.Left);
    Ok($"releasing commits where it was let go (0.45 expected, {committed:0.00})", committed is { } c && Math.Abs(c - 0.45) < 0.02 && !bar.IsDragging);
    test.MouseMove(new Point(200, 5));
    Pump(400);
    Ok("the pointer leaving: no hover", bar.Hover is null && hovered is null);
    Save("media-bar-left");
    test.Close();
    return bad;
}

if (args.Contains("--break-versions"))
{
    window.Width = 1200; window.Height = 780;
    vm.OpenDiscover(null, ContentType.Mod);
    Pump(5000);
    var discover = vm.Discover;
    discover.Query = "reese's sodium options";
    Pump(4000);
    discover.Results.OfType<ModResultViewModel>().First().OpenCommand.Execute(null);
    Pump(2500);
    var project = discover.PanelProject!;
    project.SelectedTab = "Versions";
    Pump(4000);
    Console.WriteLine($"demo: {project.Versions.Count} rows shown");
    foreach (var r in project.Versions.Take(4)) Console.WriteLine($"  {r.Name} | {r.SupportText} | {r.Details}");

    var all = typeof(ProjectDetailViewModel).GetField("_allVersions", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
    var apply = typeof(ProjectDetailViewModel).GetMethod("ApplyVersionFilter", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
    var demo = (List<VersionRowViewModel>)all.GetValue(project)!;
    var now = DateTimeOffset.Now;
    var manyGames = new[] { "1.16", "1.16.1", "1.16.2", "1.16.3", "1.16.4", "1.16.5", "1.17", "1.17.1", "1.18", "1.18.1", "1.18.2",
        "1.19", "1.19.1", "1.19.2", "1.19.3", "1.19.4", "1.20", "1.20.1", "1.20.2", "1.20.3", "1.20.4", "1.20.5", "1.20.6",
        "1.21", "1.21.1", "1.21.2", "1.21.3", "1.21.4" };
    const string longLine = "Fixed the options screen crashing with Sodium 0.6 on NeoForge, see https://github.com/FlashyReese/reeses-sodium-options/issues/2847#issuecomment-2471193345 (sheep no longer flicker).";
    ProjectVersion V(string name, string channel, string[] games, string[] loaders, DateTimeOffset? at, long downloads, long size, string? changelog = null)
        => new(Guid.NewGuid().ToString("N")[..8], name, channel, games, loaders, at, downloads, name + ".jar", size, name, changelog);
    // Spread over the first rows, as real data is: each row breaks something different.
    var worst = new (ProjectVersion Version, bool Fits)[]
    {
        (V("[NeoForge] Reese's Sodium Options 2.0.5 - Minecraft 1.21.1", "alpha", new[] { "1.21.1" }, new[] { "neoforge" }, now.AddDays(-165), 603_412, 123_904, longLine), false),
        (V("Sodium Extra 0.6.0-beta.3+mc1.21.1 for Fabric, Quilt and NeoForge", "beta", manyGames, new[] { "fabric", "quilt", "neoforge", "forge" }, now.AddDays(-400), 999_960, 0), true),
        (V("v2", "release", Array.Empty<string>(), Array.Empty<string>(), now.AddSeconds(-20), 1, 2_048), true),
        (V("0.6.0+mc1.21.1-neoforge-build.17", "release", new[] { "1.16.5", "1.18.2", "1.19.2", "1.19.4", "1.20.1", "1.20.4", "1.21.1" }, new[] { "iris", "optifine", "canvas" }, now.AddHours(-1), 21, 48_211), true),
        (V("桜アップデート 1.3 – Сакура 🌸 Tiếng Việt", "release", new[] { "25w14craftmine", "1.21.5-pre3", "1.21.5-rc1", "1.21.5" }, new[] { "fabric" }, now.AddDays(-1.5), 12_345_678, 262_144_000), true),
        (V("الإصدار 2.0 — تحديث كبير", "beta", new[] { "1.20.1" }, new[] { "forge" }, null, 0, 0), true),
        (V("[Fabric] Reese's Sodium Options 2.0.5", "release", new[] { "26.1", "26.1.1", "26.1.2" }, new[] { "fabric" }, now.AddDays(-216), 2_512_000, 131_072), true),
    };
    var gameOrder = Task.Run(() => services.Manifest.GetAsync()).GetAwaiter().GetResult().Versions.Select(v => v.Id).ToList();
    List<VersionRowViewModel> Rows(IEnumerable<(ProjectVersion Version, bool Fits)> list) => list.Select(r => new VersionRowViewModel(project, r.Version, r.Fits, gameOrder)).ToList();
    var thousand = Enumerable.Range(0, 1000).Select(i => (V($"[Fabric] Reese's Sodium Options 2.{i / 100}.{i % 100}", i % 7 == 0 ? "beta" : "release",
        new[] { "1.21.1" }, new[] { "fabric" }, now.AddDays(-i), 1000 + i * 37, 120_000), true)).ToList();
    var states = new (string Name, List<VersionRowViewModel> Rows)[]
    {
        ("demo", demo), ("worst", Rows(worst)), ("empty", new()), ("one", Rows(worst.Take(1))), ("thousand", Rows(thousand)),
    };

    void Use(List<VersionRowViewModel> rows, string query = "")
    {
        all.SetValue(project, rows);
        project.OnlyCompatible = false;
        project.VersionSearch = query;
        apply.Invoke(project, null);
        Pump(900);
    }
    ListBox VersionList() => window.GetVisualDescendants().OfType<ListBox>().Where(l => l.Classes.Contains("version-list") && l.IsEffectivelyVisible).Last();
    void ScrollToList()
    {
        var list = VersionList();
        var scroller = list.GetVisualAncestors().OfType<ScrollViewer>().First(s => s != list.Scroll);
        var at = list.TranslatePoint(new Point(0, 0), (Visual)scroller.Content!) ?? default;
        scroller.Offset = new Vector(0, Math.Max(0, at.Y - 90));
        Pump(500);
    }
    // What can be measured: a name or badge that runs past its column, a line that's there with nothing in it.
    void Measure(string label)
    {
        var problems = new List<string>();
        foreach (var row in VersionList().GetRealizedContainers().Where(c => c.IsVisible).Take(8))
        {
            var install = row.GetVisualDescendants().OfType<Button>().Last(b => b.Command is not null);
            var inButton = install.GetVisualDescendants().OfType<TextBlock>().ToHashSet();
            var right = install.TranslatePoint(new Point(0, 0), row)?.X ?? double.MaxValue;
            var item = (VersionRowViewModel)row.DataContext!;
            foreach (var text in row.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !inButton.Contains(t) && t.Bounds.X < 5_000))
            {
                var x = text.TranslatePoint(new Point(0, 0), row)?.X ?? 0;
                if (x + text.Bounds.Width > right - 4 && text.Text is { Length: > 0 })
                    problems.Add($"\"{item.Name}\": \"{text.Text}\" runs under the button ({x + text.Bounds.Width:0} > {right:0})");
                if (text.Text is "" && text.Bounds.Height > 0)
                    problems.Add($"\"{item.Name}\": an empty line {text.Bounds.Height:0} px tall");
                if (text.Text is { Length: > 0 } t && text.TextTrimming != Avalonia.Media.TextTrimming.None && text.DesiredSize.Width < MeasureFull(text) - 1 && ToolTip.GetTip(text) is null)
                    problems.Add($"\"{item.Name}\": \"{t}\" is cut off, no tooltip");
            }
            var badge = row.GetVisualDescendants().OfType<Modal.UI.Controls.SquircleBorder>().FirstOrDefault(b => b.Classes.Contains("badge") && b.IsEffectivelyVisible);
            if (badge is not null)
            {
                var bx = badge.TranslatePoint(new Point(0, 0), row)?.X ?? 0;
                if (bx + badge.Bounds.Width > right - 4) problems.Add($"\"{item.Name}\": the Other version badge is pushed under the button");
            }
        }
        Console.WriteLine($"[{label}] summary \"{project.VersionsSummary}\", {project.Versions.Count} rows");
        foreach (var p in problems.Distinct()) Console.WriteLine($"  {p}");
    }
    static double MeasureFull(TextBlock text)
    {
        var copy = new TextBlock { Text = text.Text, FontSize = text.FontSize, FontWeight = text.FontWeight, FontFamily = text.FontFamily };
        copy.Measure(Size.Infinity);
        return copy.DesiredSize.Width;
    }
    void ShotAll(string view)
    {
        foreach (var (name, rows) in states)
        {
            Use(rows);
            ScrollToList();
            Measure($"{view} {name}");
            Shot($"break-{view}-{name}", 300);
        }
        Use(states[1].Rows, "sheep");
        ScrollToList();
        Measure($"{view} search");
        Shot($"break-{view}-search", 300);
    }

    ShotAll("panel");
    window.Width = 900;
    Pump(800);
    ShotAll("panel900");
    window.Width = 1200;
    Pump(800);

    // Larger interface (the zoom check), light theme, the other layout: worst case in the panel.
    Use(states[1].Rows);
    UiScale.Initialize(services.Settings, null);
    UiScale.Set(1.5);
    Pump(1200);
    ScrollToList();
    Measure("panel scale 1.5 worst");
    Shot("break-panel-scale-worst", 300);
    UiScale.Set(1.0);
    Pump(1000);
    services.Settings.Current.Theme = ThemePreference.Light;
    ThemeService.Apply(ThemePreference.Light);
    ScrollToList();
    Shot("break-panel-light-worst", 500);
    services.Settings.Current.Theme = ThemePreference.Dark;
    ThemeService.Apply(ThemePreference.Dark);
    vm.IsLinesLayout = !vm.IsLinesLayout;
    Pump(1200);
    ScrollToList();
    Measure($"panel other layout (lines {vm.IsLinesLayout}) worst");
    Shot("break-panel-otherlayout-worst", 500);
    vm.IsLinesLayout = !vm.IsLinesLayout;
    Pump(1000);

    // 1,000 versions: pages of 30, scrolled to the end; how long a layout pass takes with everything made.
    Use(states[4].Rows);
    ScrollToList();
    var listScroller = VersionList().GetVisualAncestors().OfType<ScrollViewer>().First(s => s != VersionList().Scroll);
    var clock = System.Diagnostics.Stopwatch.StartNew();
    for (var n = 0; n < 60 && project.Versions.Count < 1000; n++)
    {
        listScroller.Offset = new Vector(0, listScroller.Extent.Height);
        Pump(500);
    }
    Console.WriteLine($"[thousand] {project.Versions.Count} rows after {clock.Elapsed.TotalSeconds:0.0}s of scrolling, {VersionList().GetRealizedContainers().Count()} made");
    clock.Restart();
    VersionList().InvalidateMeasure();
    window.UpdateLayout();
    Console.WriteLine($"[thousand] one layout pass with all of them: {clock.ElapsedMilliseconds} ms");
    Shot("break-panel-thousand-end", 300);

    // The full page
    window.Width = 1400; window.Height = 860;
    Use(states[0].Rows);
    discover.ExpandPanelCommand.Execute(null);
    Pump(2500);
    if (vm.CurrentPage is ProjectDetailViewModel page)
    {
        project = page;
        page.SelectedTab = "Versions";
        Pump(2500);
        states[0].Rows = (List<VersionRowViewModel>)all.GetValue(page)!;
        for (var i = 1; i < states.Length; i++) states[i].Rows = states[i].Rows.Select(r => new VersionRowViewModel(page, r.Version, r.IsCompatible, gameOrder)).ToList();
        ShotAll("page");
        window.Width = 900;
        Pump(800);
        ShotAll("page900");
    }
    else Console.WriteLine("the full page didn't open: " + vm.CurrentPage.GetType().Name);
    window.Close();
    return 0;
}

// `--discover-fixes`: Discover's Servers tab (Modal's list and Modrinth's), its lists under fast scrolling, a project's
// versions, and coming back to where things were left. Needs the internet.
if (args.Contains("--discover-fixes"))
{
    window.Width = 1400; window.Height = 860;
    var problems = 0;
    void Check(string what, bool ok, string detail = "")
    {
        if (!ok) problems++;
        Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}{(detail.Length > 0 ? ": " + detail : "")}");
    }
    vm.OpenDiscover(null, ContentType.Mod);
    Pump(5000);
    var discover = vm.Discover;
    Modal.Views.Pages.DiscoverView Page() => window.GetVisualDescendants().OfType<Modal.Views.Pages.DiscoverView>().First();
    bool NoServersShowing() => Page().GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "No servers match" && t.IsEffectivelyVisible);
    ListBox List(string name) => Page().FindControl<ListBox>(name)!;
    ScrollViewer ListScroller(string name) => (ScrollViewer)List(name).Scroll!;
    DiscoverCategory Tab(string title) => discover.Categories.First(c => c.Title == title);

    // 1. The empty message stays on the Servers tab
    discover.SelectedCategory = Tab("Servers");
    Pump(1500);
    discover.Query = "zzzqqqnothing";
    Pump(800);
    Check("servers: nothing found shows the message", NoServersShowing());
    Shot("fix-servers-none", 200);
    foreach (var other in new[] { "Modules", "Mods", "Worlds" })
    {
        discover.SelectedCategory = Tab(other);
        Pump(1500);
        Check($"servers: the message isn't on {other}", !NoServersShowing());
        discover.Query = "zzzqqqagain" + other;
        Pump(700);
        Check($"servers: nor while searching on {other}", !NoServersShowing());
    }
    Shot("fix-modules-no-overlay", 200);
    discover.SelectedCategory = Tab("Servers");
    Pump(1000);
    Check("servers: back on the tab it shows again", NoServersShowing());
    discover.Query = "";
    Pump(800);
    Check("servers: cleared, the list is back", !NoServersShowing() && discover.VisibleServers.Count > 0, $"{discover.VisibleServers.Count} servers");

    // 2. The top right corner and the switch
    Control TargetButton() => Page().FindControl<Control>("TargetButton")!;
    bool NoteShowing() => Page().GetVisualDescendants().OfType<TextBlock>().Any(t => t.Classes.Contains("secondary") && t.FontSize == 13 && t.IsEffectivelyVisible && t.Bounds.Width > 0 && t.TranslatePoint(default, Page())?.Y < 50);
    Check("modal: the switch offers Modal and Modrinth", discover.Sources.SequenceEqual(new[] { "Modal", "Modrinth" }) && discover.ShowPlatformSwitch, string.Join("/", discover.Sources));
    Check("modal: an instance can be picked at the top", TargetButton().IsEffectivelyVisible);
    Shot("fix-servers-modal", 800);
    var pickable = discover.Targets.First(t => t.Instance is not null);
    discover.SelectedTarget = pickable;
    Pump(400);
    var firstServer = discover.VisibleServers[0];
    Check("modal: nothing asked once an instance is picked", services.Dialogs.Current is null);
    Wait2(firstServer.AddToInstanceCommand.ExecuteAsync(null));
    Pump(500);
    Check("modal: Add to instance went straight in", services.Dialogs.Current is null
        && Modal.Core.Servers.ServerDirectory.List(pickable.Instance!.Model).Any(e => e.Address == firstServer.Address));
    discover.SelectedTarget = discover.Targets[0];
    Pump(300);

    void Wait2(Task task) { while (!task.IsCompleted) Pump(30); task.GetAwaiter().GetResult(); }

    discover.SelectedSource = "Modrinth";
    Pump(5000);
    Check("modrinth: its servers load", discover.VisibleServers.Count == 20 && discover.VisibleServers.All(s => s.Listed is not null), $"{discover.VisibleServers.Count}, {discover.ResultSummary}");
    Check("modrinth: nothing in the top right corner", !TargetButton().IsEffectivelyVisible && !NoteShowing() && !discover.ShowHeaderNote);
    Check("modrinth: rows have what they need", discover.VisibleServers.All(s => s.Address.Length > 0 && s.Name.Length > 0));
    foreach (var s in discover.VisibleServers.Take(5)) Console.WriteLine($"    {s.Name} | {s.Address} | {s.PlayersText} | {s.PlaysText} | {string.Join(", ", s.Tags)}{(s.Listed!.PackName is { } pk ? " | needs " + pk : "")}");
    Shot("fix-servers-modrinth", 1500);

    // Scrolling on loads the next page
    var servers = ListScroller("ServersList");
    servers.Offset = new Vector(0, servers.Extent.Height);
    Pump(3500);
    Check("modrinth: scrolling loads more", discover.VisibleServers.Count > 20, $"{discover.VisibleServers.Count} servers");
    discover.Query = "skyblock";
    Pump(4000);
    var skyHits = discover.VisibleServers.Count(s => (s.Name + s.Description + string.Join(" ", s.Tags)).Contains("sky", StringComparison.OrdinalIgnoreCase));
    Check("modrinth: search", skyHits > 0 && discover.ResultSummary.StartsWith("39") || skyHits > 0, $"{discover.ResultSummary}, {skyHits} of {discover.VisibleServers.Count} shown mention it");
    foreach (var s in discover.VisibleServers.Take(3)) Console.WriteLine("    " + s.Name);
    discover.Query = "zzzqqqnothing";
    Pump(3000);
    Check("modrinth: nothing found shows the message", NoServersShowing() && discover.VisibleServers.Count == 0);
    discover.Query = "";
    Pump(3500);
    var filters = discover.Filters;
    Console.WriteLine("modrinth filters: " + string.Join("; ", filters.Groups.Select(g => $"{g.Title} ({g.Options.Count})")));
    var unfiltered = discover.ResultSummary;
    filters.Groups.First(g => g.Title == "Game mode").Options.First(o => o.Id == "skyblock").IsSelected = true;
    Pump(3500);
    var pickedChip = filters.Groups.First(g => g.Title == "Game mode").Options.First(o => o.Id == "skyblock");
    Check("filters: a picked chip isn't marked as left out", pickedChip.IsSelected && !pickedChip.IsExcluded);
    Shot("fix-chip-picked", 300);
    Check("modrinth: a filter narrows it", discover.ResultSummary != unfiltered && discover.VisibleServers.Count > 0, $"{unfiltered} -> {discover.ResultSummary}");
    filters.ClearAllCommand.Execute(null);
    Pump(3500);
    filters.Groups.First(g => g.Title == "Needs").Options.First(o => o.Id == "modpack").IsSelected = true;
    Pump(3500);
    var needsPack = discover.VisibleServers.FirstOrDefault(s => s.Listed!.PackProjectId is not null);
    Check("modrinth: the modpack filter", needsPack is not null && discover.VisibleServers.All(s => s.Listed!.PackProjectId is not null));
    if (needsPack is not null)
    {
        var before = services.InstanceStore.All.Count;
        _ = needsPack.PlayCommand.ExecuteAsync(null);
        Pump(700);
        Check("modrinth: Play on a server with a modpack asks first", services.Dialogs.Current is ConfirmViewModel);
        Shot("fix-servers-pack-confirm", 400);
        ((ConfirmViewModel)services.Dialogs.Current!).CancelCommand.Execute(null);
        Pump(500);
        Check("modrinth: saying no installs nothing", services.InstanceStore.All.Count == before);
    }
    filters.ClearAllCommand.Execute(null);
    Pump(3500);
    var plain = discover.VisibleServers.First(s => s.Listed!.PackProjectId is null);
    _ = plain.AddToInstanceCommand.ExecuteAsync(null);
    Pump(600);
    Check("modrinth: Add to instance asks (no picker here)", services.Dialogs.Current is InstallTargetViewModel);
    ((InstallTargetViewModel)services.Dialogs.Current!).DismissCommand.Execute(null);
    Pump(400);

    // Each tab keeps its own pick
    discover.SelectedCategory = Tab("Mods");
    Pump(1500);
    Check("sources: Mods offers Modrinth and CurseForge again", discover.Sources.SequenceEqual(new[] { "Modrinth", "CurseForge" }) && discover.SelectedSource is "Modrinth" or "CurseForge", discover.SelectedSource);
    // (Worlds only come from CurseForge, and that pick stayed: the platform the tabs share comes back as it was.)
    discover.SelectedSource = "Modrinth";
    Pump(1500);
    discover.SelectedCategory = Tab("Servers");
    Pump(2500);
    discover.SelectedCategory = Tab("Mods");
    Pump(1500);
    Check("sources: Modrinth for mods survives Modal's list", discover.SelectedSource == "Modrinth", discover.SelectedSource);
    discover.SelectedCategory = Tab("Servers");
    Pump(2500);
    Check("sources: Servers stays on Modrinth", discover.SelectedSource == "Modrinth" && discover.VisibleServers.All(s => s.Listed is not null) && discover.VisibleServers.Count > 0);
    discover.SelectedSource = "Modal";
    Pump(1500);
    Check("sources: back to Modal's own list", discover.VisibleServers.All(s => s.Listed is null) && discover.VisibleServers.Count > 0 && TargetButton().IsEffectivelyVisible);

    // 3. Rows are never left blank under a fast scroll
    discover.SelectedCategory = Tab("Mods");
    discover.SelectedSource = "Modrinth";
    Pump(4000);
    double Faintest()
    {
        var rows = List("ResultsList").GetRealizedContainers().Where(c => c.IsVisible).ToList();
        return rows.Count == 0 ? 1 : rows.Min(c => c.Opacity);
    }
    // First a row caught part way through its reveal, or the checks after it would prove nothing.
    services.Settings.Current.ReduceMotion = false; // the test profile has it on
    var caught = 1.0;
    for (var attempt = 0; attempt < 5 && caught > 0.9; attempt++)
    {
        discover.Query = attempt % 2 == 0 ? "ab" : "cd";
        for (var n = 0; n < 500 && caught > 0.9; n++)
        {
            Pump(8);
            caught = Math.Min(caught, Faintest());
        }
    }
    Check("reveal: a row was caught mid-reveal", caught <= 0.9, $"faintest {caught:0.00}");
    var results = ListScroller("ResultsList");
    results.Offset = new Vector(0, 900); // straight into the list, while its reveal is under way
    Pump(40);
    Check("reveal: rows show at once when the list scrolls", Faintest() > 0.99, $"faintest row {Faintest():0.00}");
    // and the same again from the top: a fresh fill, scrolled straight away
    discover.Query = "ef";
    caught = 1.0;
    for (var n = 0; n < 500 && caught > 0.9; n++)
    {
        Pump(8);
        caught = Math.Min(caught, Faintest());
    }
    ListScroller("ResultsList").Offset = new Vector(0, 300);
    Pump(40);
    Check("reveal: a second time", caught <= 0.9 && Faintest() > 0.99, $"caught at {caught:0.00}, then {Faintest():0.00}");
    results = ListScroller("ResultsList");
    results.Offset = new Vector(0, results.Extent.Height);
    Pump(40);
    var made = List("ResultsList").GetRealizedContainers().Count();
    var faintest = Faintest();
    for (var n = 0; n < 30; n++)
    {
        Pump(30);
        results.Offset = new Vector(0, results.Extent.Height);
        faintest = Math.Min(faintest, Faintest());
    }
    Check("reveal: flung to the end while pages load, nothing blank", faintest > 0.99 && discover.Results.Count > 20, $"faintest {faintest:0.00}, {discover.Results.Count} rows, {made} made");
    discover.Query = "";
    Pump(4000);

    // 4. A project's versions
    var card = discover.Results.OfType<ModResultViewModel>().First();
    card.OpenCommand.Execute(null);
    Pump(2500);
    var open = discover.PanelProject!;
    Modal.Views.Pages.ProjectPanelView PanelView() => window.GetVisualDescendants().OfType<Modal.Views.Pages.ProjectPanelView>().First();
    ScrollViewer PanelScroller() => PanelView().GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "PanelScroller");
    int Made() => PanelView().GetVisualDescendants().OfType<ListBox>().First(l => l.Classes.Contains("version-list")).GetRealizedContainers().Count(c => c.IsVisible);
    open.SelectedTab = "Versions";
    Pump(4000);
    Check("versions: opened, every row is there", Made() == open.Versions.Count && open.Versions.Count > 1, $"{Made()} of {open.Versions.Count}");
    Shot("fix-versions", 300);
    open.ChannelChips[1].IsSelected = !open.ChannelChips[1].IsSelected;
    Pump(1200);
    Check("versions: filtered, every row is there", Made() == open.Versions.Count, $"{Made()} of {open.Versions.Count}");
    open.ChannelChips[1].IsSelected = !open.ChannelChips[1].IsSelected;
    Pump(1200);
    var loaded = open.Versions.Count;
    PanelScroller().Offset = new Vector(0, PanelScroller().Extent.Height);
    Pump(1500);
    Check("versions: scrolling loads the next ones, all there", open.Versions.Count > loaded && Made() == open.Versions.Count, $"{Made()} of {open.Versions.Count}");

    // 5. Coming back to where it was left
    PanelScroller().Offset = new Vector(0, 1200);
    Pump(600);
    var row = open.Versions[12];
    row.OpenCommand.Execute(null);
    Pump(1500);
    Check("memory: a version opens at its start", PanelScroller().Offset.Y < 1200, $"{PanelScroller().Offset.Y:0}");
    open.CloseVersionCommand.Execute(null);
    Pump(1500);
    Check("memory: closing it, the list is where it was", Math.Abs(PanelScroller().Offset.Y - 1200) < 2, $"{PanelScroller().Offset.Y:0}");
    open.SelectedTab = open.Tabs[0];
    Pump(1200);
    open.SelectedTab = "Versions";
    Pump(1500);
    Check("memory: another tab and back", Math.Abs(PanelScroller().Offset.Y - 1200) < 2, $"{PanelScroller().Offset.Y:0}");

    discover.ExpandPanelCommand.Execute(null);
    Pump(2000);
    ScrollViewer PageScroller() => window.GetVisualDescendants().OfType<Modal.Views.Pages.ProjectDetailView>().First().GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "PageScroller");
    PageScroller().Offset = new Vector(0, 700);
    Pump(600);
    vm.OpenHome();
    Pump(1500);
    vm.OpenPage(open);
    Pump(2500);
    Check("memory: a full page, somewhere else and back", Math.Abs(PageScroller().Offset.Y - 700) < 2, $"{PageScroller().Offset.Y:0}");
    open.BackCommand.Execute(null);
    Pump(2500);
    Check("memory: back from the full page, the panel is as it was", ReferenceEquals(vm.CurrentPage, discover) && ReferenceEquals(discover.PanelProject, open) && Math.Abs(PanelScroller().Offset.Y - 1200) < 2, $"{PanelScroller().Offset.Y:0}");
    Shot("fix-memory-panel", 300);
    discover.ClosePanelCommand.Execute(null);
    Pump(800);
    results = ListScroller("ResultsList");
    results.Offset = new Vector(0, 1500);
    Pump(800);
    var at = results.Offset.Y;
    var again = discover.Results.OfType<ModResultViewModel>().First();
    again.OpenAsPageCommand.Execute(null);
    Pump(2000);
    ((ProjectDetailViewModel)vm.CurrentPage).BackCommand.Execute(null);
    Pump(2500);
    Check("memory: the results too, after a full page", Math.Abs(ListScroller("ResultsList").Offset.Y - at) < 3, $"{at:0} -> {ListScroller("ResultsList").Offset.Y:0}");
    discover.SelectedCategory = Tab("Modpacks");
    Pump(3000);
    Check("memory: another tab still starts at the top", ListScroller("ResultsList").Offset.Y < 1, $"{ListScroller("ResultsList").Offset.Y:0}");

    Console.WriteLine(problems == 0 ? "ALL OK" : $"{problems} PROBLEMS");
    window.Close();
    return problems == 0 ? 0 : 1;
}

// `--instance-hero <picture>`: an instance's banner, header and tabs as one block, in every state its header can be in.
if (args.Contains("--instance-hero"))
{
    window.Width = 1300; window.Height = 760;
    services.Settings.Current.LinesLayout = args.Contains("--lines");
    vm.IsLinesLayout = args.Contains("--lines");
    var picture = args[Array.IndexOf(args, "--instance-hero") + 1];
    var inst = services.InstanceStore.All[0];
    inst.Model.Config.ModpackProjectId = "1KVo5zza";
    inst.Model.Config.ModpackBannerUrl = picture;
    vm.OpenInstance(inst);
    Pump(1500);
    var detail = (InstanceDetailViewModel)vm.CurrentPage;
    _ = inst.LoadBannerAsync();
    Pump(1500);
    Console.WriteLine($"banner shown: {inst.HasBanner}, isolated: {detail.IsIsolated}");

    void Measure(string step)
    {
        var page = window.GetVisualDescendants().OfType<Modal.Views.Pages.InstanceDetailView>().First();
        var box = page.GetVisualDescendants().OfType<TextBox>().First(t => t.IsEffectivelyVisible);
        var buttons = page.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.Classes.Contains("icon") && Equals(ToolTip.GetTip(b), "Open folder"));
        var folder = buttons.First();
        var boxRight = box.TranslatePoint(new Point(box.Bounds.Width, 0), page)!.Value.X;
        var folderLeft = folder.TranslatePoint(new Point(0, 0), page)!.Value.X;
        var tabs = page.GetVisualDescendants().OfType<ListBox>().First(l => l.Classes.Contains("tab-bar"));
        var tabsBottom = tabs.TranslatePoint(new Point(0, tabs.Bounds.Height), page)!.Value.Y;
        var words = page.GetVisualDescendants().OfType<TextBlock>().Count(t => t.IsEffectivelyVisible && t.Text is "Isolated");
        Console.WriteLine($"{step}: search width {box.Bounds.Width:0}, gap to folder button {folderLeft - boxRight:0}, block ends at {tabsBottom:0}, \"Isolated\" shown {words}x");
    }

    Shot("hero-content", 900);
    Measure("content");
    Console.WriteLine("content tab order: " + string.Join(" > ", window.GetVisualDescendants().OfType<Modal.Views.Pages.InstanceDetailView>().First()
        .GetVisualDescendants().OfType<Grid>().First(g => g.Classes.Contains("list-toolbar")).GetVisualDescendants().OfType<Button>()
        .Where(b => b.IsEffectivelyVisible).Select(b => ToolTip.GetTip(b) as string ?? b.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault()?.Text ?? "?")));
    detail.SelectedTab = detail.Tabs[3];
    Shot("hero-settings", 700);
    detail.SelectedTab = detail.Tabs[0];
    inst.State = InstanceState.Preparing;
    inst.Report(new Modal.Core.Launch.LaunchProgress("Downloading libraries", 0.2, "12 of 60"));
    Shot("hero-preparing", 500);
    inst.State = InstanceState.Running;
    Shot("hero-running", 500);
    inst.State = InstanceState.Idle;
    Theme(ThemePreference.Light);
    Shot("hero-light", 900);
    Theme(ThemePreference.Dark);
    var realName = inst.Model.Config.Name;
    inst.Model.Config.Name = "Fabulously Optimized for the Very Long Weekend Survival Server Edition";
    inst.Refresh();
    Shot("hero-long-name", 500);
    window.Width = 980;
    Shot("hero-narrow", 900);
    window.Width = 900; // the window's smallest
    Shot("hero-narrowest", 900);
    window.Width = 1300;
    inst.Model.Config.Name = realName;
    inst.Refresh();
    // Without a picture nothing here should be any different from before
    inst.Banner = null;
    Shot("hero-no-banner", 800);
    Measure("no banner");
    inst.Model.Config.ModpackProjectId = null;
    inst.Model.Config.ModpackBannerUrl = null;
    vm.OpenLibrary(); Pump(300);
    vm.OpenInstance(inst);
    Shot("hero-plain", 1200);
    window.Close();
    return 0;
}

if (args.Contains("--popup-clicks"))
{
    window.Width = 1400; window.Height = 900;
    vm.OpenHome(); Pump(2000);
    var manifest = """
        { "id": "dev.test.popups", "name": "Popup Test", "version": "1.0.0", "author": "A stranger", "api": 3, "main": "main.js", "icon": "bug",
          "description": "Opens lots of pop-ups.",
          "permissions": ["popup", "sidebar", "discover", "events", "instances.read", "logs"],
          "sidebar": { "title": "Popups", "icon": "bug" },
          "discover": { "title": "Popups", "icon": "bug" } }
        """;
    var code = """
        const ui = modal.ui;
        const many = (name, n) => { for (let i = 1; i <= n; i++) modal.popup({ title: name + " " + i }); };
        modal.on("gameStopped", () => many("event", 8));
        modal.sidebar.render(() => ui.column(
          ui.button("twenty", () => many("button", 20)),
          ui.button("buttons", () => { for (let i = 0; i < 15; i++) modal.popup({ title: "b" + i, buttons: [{ text: "Go", onPress: () => modal.popup({ title: "went " + i }) }] }); }),
          ui.card({ title: "A card", onPress: () => many("card", 6) }),
          ui.switch("A switch", false, () => many("switch", 8)),
          ui.button("later", () => modal.logs.list(modal.instances.list()[0].id).then(() => many("later", 6))),
          ui.button("chain", () => modal.popup({ title: "chain 1", buttons: [{ text: "Next", onPress: () => many("chain-next", 6) }] }))
        ));
        modal.discover.search(() => [{ title: "A result", text: "With a button", onPress: () => many("result", 5), actions: [{ text: "Open many", onPress: () => many("discover", 12) }] }]);
        """;
    var dir = Path.Combine(sandbox, "popups");
    Directory.CreateDirectory(dir);
    var package = Path.Combine(dir, "popups.modalmodule");
    using (var zip = System.IO.Compression.ZipFile.Open(package, System.IO.Compression.ZipArchiveMode.Create))
        foreach (var (name, text) in new[] { ("module.json", manifest), ("main.js", code) })
        {
            using var w = new StreamWriter(zip.CreateEntry(name).Open());
            w.Write(text);
        }
    _ = services.Modules.InstallAsync(Modal.Core.Modules.ModuleStore.ReadPackage(package));
    Pump(800);
    ((Modal.ViewModels.Dialogs.ModuleInstallViewModel)services.Dialogs.Current!).AllowCommand.Execute(null);
    Pump(1000);
    var module = services.Modules.Find("dev.test.popups")!;
    Console.WriteLine($"running {module.IsRunning}, error {module.Error ?? "none"}");

    List<string> CloseAll()
    {
        var seen = new List<string>();
        Pump(500);
        while (services.Dialogs.Current is Modal.ViewModels.Dialogs.ModulePopupViewModel open)
        {
            seen.Add(open.Title);
            open.DismissCommand.Execute(null);
            Pump(120);
        }
        return seen;
    }
    void Report(string what, int expected, List<string> seen) =>
        Console.WriteLine($"{(seen.Count == expected ? "ok  " : "FAIL")} {what}: {seen.Count} shown, expected {expected} ({string.Join(", ", seen.Take(3))}...)");
    void ClickText(string text)
    {
        var button = window.GetVisualDescendants().OfType<Button>().Last(b => b.IsEffectivelyVisible && b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == text));
        if (button.Command is { } command) command.Execute(button.CommandParameter); // a real click runs its command
        else button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    }

    vm.SelectedNav = vm.NavItems.First(n => n.Title == "Popups"); Pump(1200);
    ClickText("twenty"); Report("real click on a page button", 20, CloseAll());
    ClickText("twenty"); Report("and again straight away", 20, CloseAll());
    ClickText("A card"); Report("a card you can click", 6, CloseAll());
    ClickText("later"); Pump(600); Report("after waiting for an answer it asked for", 6, CloseAll());
    ClickText("chain");
    Pump(500);
    var chain = (Modal.ViewModels.Dialogs.ModulePopupViewModel)services.Dialogs.Current!;
    chain.Buttons[0].PressCommand.Execute(null);
    Report("a pop-up's button, from a pop-up you clicked for", 6, CloseAll());

    ClickText("buttons");
    Pump(500);
    ((Modal.ViewModels.Dialogs.ModulePopupViewModel)services.Dialogs.Current!).Buttons[0].PressCommand.Execute(null);
    var behind = CloseAll();
    Report("the first of 15 still has a working button", 15, behind);
    Console.WriteLine($"  its button opened: {behind.Contains("went 0")}");

    // Not clicks: the old limit still holds
    services.Modules.GameStopped(services.InstanceStore.All[0], 60, crashed: false);
    var fromEvent = CloseAll();
    Report("from an event, no click", 3, fromEvent);
    Console.WriteLine($"log: {module.Log.LastOrDefault()}");
    var toggle = window.GetVisualDescendants().OfType<ToggleSwitch>().First(t => t.IsEffectivelyVisible);
    toggle.IsChecked = true;
    Report("from a switch, limit already used up", 0, CloseAll());
    Console.WriteLine("(waiting a minute for the limit to clear)");
    Pump(61000);
    services.Modules.GameStopped(services.InstanceStore.All[0], 60, crashed: false);
    var again = CloseAll();
    Report("limit back after a minute, still 3", 3, again);

    // Discover: results' open and button
    vm.OpenDiscover(); Pump(1500);
    vm.Discover.SelectedCategory = vm.Discover.Categories.First(c => c.Title == "Popups");
    Pump(2500);
    Shot("popups-discover", 300);
    ClickText("Open many"); Report("a button in Discover", 12, CloseAll());
    ClickText("A result"); Report("a Discover result itself", 5, CloseAll());
    Console.WriteLine($"still running {module.IsRunning}, error {module.Error ?? "none"}");
    Environment.Exit(0);
}

if (args.Contains("--permissions"))
{
    window.Width = 1400; window.Height = 900;
    services.Settings.Current.ReduceMotion = false;
    services.Settings.Save();
    vm.OpenHome(); Pump(2000);
    var manifest = """
        { "id": "dev.test.everything", "name": "Everything Test", "version": "1.0.0", "author": "A stranger", "api": 3, "main": "main.js", "icon": "bug",
          "description": "Asks for all of it.",
          "permissions": ["instances.read", "instances.manage", "instances.add", "instances.delete", "logs", "console", "instances.unsafe", "sidebar.edit", "settings.tab", "sidebar", "network", "storage"],
          "network": ["cdn.modrinth.com"],
          "sidebar": { "title": "Everything", "icon": "bug" },
          "settings": { "title": "Everything", "icon": "bug" } }
        """;
    var code = """
        const ui = modal.ui;
        const say = (name) => (r) => modal.log(name + " ok " + JSON.stringify(r).slice(0, 300));
        const no = (name) => (e) => modal.log(name + " refused: " + e.message);
        const run = (name, f) => { let p; try { p = f(); } catch (e) { no(name)(e); return; } p.then(say(name), no(name)); };
        const first = () => modal.instances.list()[0];
        const second = () => modal.instances.list()[1];
        const actions = {
          rename: () => modal.instances.rename(first().id, "Renamed " + Date.now() % 1000),
          icon: () => modal.instances.setIcon(second().id, "trophy"),
          badicon: () => modal.instances.setIcon(first().id, "not-an-icon"),
          window: () => modal.instances.setWindowSize(first().id, 1280, 720),
          badwindow: () => modal.instances.setWindowSize(first().id, 100000, 5),
          installed: () => modal.instances.installed(first().id),
          addmod: () => modal.instances.addMod(first().id, { project: "sodium" }),
          updatemod: () => modal.instances.updateMod(first().id, "sodium"),
          nomod: () => modal.instances.updateMod(first().id, "not-there"),
          nopack: () => modal.instances.updateModpack(first().id),
          pack: () => modal.instances.addModpack({ source: "modrinth", project: "fabulously-optimized" }),
          nosuchpack: () => modal.instances.addModpack({ source: "modrinth", project: "there-is-no-such-pack-xyz" }),
          del: () => modal.instances.delete(second().id),
          logs: () => modal.logs.list(first().id),
          read: () => modal.logs.read(first().id, "logs/latest.log"),
          sneak: () => modal.logs.read(first().id, "../options.txt"),
          current: () => modal.logs.current(first().id),
          servers: () => modal.servers.list(),
          line: () => modal.sidebarEdit.line({ title: "Today: 1 h 20 min", text: "A line from a module", icon: "gauge", progress: 0.4 }),
          label: () => modal.sidebarEdit.label("home", "Start page"),
          selflabel: () => modal.sidebarEdit.label("self", "All of it"),
          instance: () => modal.unsafe.addInstance({ name: "From a module", version: "1.21.1" }),
          jvm: () => modal.unsafe.setJvmArguments(first().id, "-XX:+UseG1GC -Dmodule.test=1"),
          java: () => modal.unsafe.setJavaPath(first().id, "C:/Windows/notepad.exe"),
          file: () => modal.unsafe.addFile(first().id, "mods/test.jar", "JARURL"),
          remove: () => modal.unsafe.removeFile(first().id, "mods/test.jar"),
          fakejava: () => modal.unsafe.setJavaPath(first().id, "FAKEJAVA"),
          oldmod: () => modal.instances.addMod(first().id, { project: "sodium", version: "OLDVERSION" }),
          newinstance: () => modal.instances.delete(modal.instances.list().find((i) => i.name === "From a module").id),
          updatepack: () => modal.instances.updateModpack(modal.instances.list().find((i) => i.modpack).id),
          badurl: () => modal.unsafe.addFile(first().id, "mods/test.jar", "https://evil.example.com/x.jar"),
          badfile: () => modal.unsafe.addFile(first().id, "../../x.jar", "https://cdn.modrinth.com/x.jar"),
          exe: () => modal.unsafe.addFile(first().id, "mods/x.exe", "https://cdn.modrinth.com/x.exe"),
        };
        modal.sidebar.render(() => ui.column(...Object.keys(actions).map((k) => ui.button(k, () => run(k, actions[k])))));
        modal.settingsTab.render(() => ui.column(
          ui.section("From a module", { subtitle: "Its own tab in Settings." }, ui.rows(ui.switch("A switch", true, (v) => modal.log("switch " + v)), ui.select("A choice", ["One", "Two"], "One", (v) => modal.log("choice " + v)))),
          ui.notice("A notice in its tab.")));
        """;
    using var net = new HttpClient();
    net.DefaultRequestHeaders.UserAgent.ParseAdd("Modal-snapshot-test");
    using var versions = System.Text.Json.JsonDocument.Parse(net.GetStringAsync("https://api.modrinth.com/v2/project/sodium/version?loaders=%5B%22fabric%22%5D&game_versions=%5B%221.21.1%22%5D").GetAwaiter().GetResult());
    var older = versions.RootElement[versions.RootElement.GetArrayLength() - 1];
    var fakeJavaPath = Path.Combine(sandbox, "java.exe").Replace('\\', '/');
    File.WriteAllText(fakeJavaPath, "");
    code = code.Replace("JARURL", older.GetProperty("files")[0].GetProperty("url").GetString()).Replace("OLDVERSION", older.GetProperty("id").GetString()).Replace("FAKEJAVA", fakeJavaPath);
    var dir = Path.Combine(sandbox, "v3");
    Directory.CreateDirectory(dir);
    var package = Path.Combine(dir, "everything.modalmodule");
    using (var zip = System.IO.Compression.ZipFile.Open(package, System.IO.Compression.ZipArchiveMode.Create))
        foreach (var (name, text) in new[] { ("module.json", manifest), ("main.js", code) })
        {
            using var w = new StreamWriter(zip.CreateEntry(name).Open());
            w.Write(text);
        }
    var source = Modal.Core.Modules.ModuleStore.ReadPackage(package);
    _ = services.Modules.InstallAsync(source);
    Pump(800);
    Shot("perm-1-install-red", 400);
    ((Modal.ViewModels.Dialogs.ModuleInstallViewModel)services.Dialogs.Current!).AllowCommand.Execute(null);
    Pump(1000);
    var module = services.Modules.Find("dev.test.everything")!;
    Console.WriteLine($"running {module.IsRunning}, error {module.Error ?? "none"}, verified {module.IsVerified}");
    module.AgreeToNetwork();
    Console.WriteLine($"sidebar: {string.Join(", ", vm.NavItems.Select(n => n.Title))}; log: {string.Join(" | ", module.Log.TakeLast(4))}");
    vm.SelectedNav = vm.NavItems.First(n => n.Title == "Everything"); Pump(1200);
    string Last() => module.Log.LastOrDefault()?.ToString() ?? "";
    void Do(string name, int wait = 700, string? answer = null, string? shot = null)
    {
        var node = module.PageNode!.Children.First(n => n.Text == name);
        module.Press("page", node.OnPress!.Value);
        for (var waited = 0; waited < wait; waited += 100)
        {
            Pump(100);
            if (services.Dialogs.Current is Modal.ViewModels.Dialogs.ModuleConsentViewModel) break;
        }
        if (services.Dialogs.Current is Modal.ViewModels.Dialogs.ModuleConsentViewModel consent)
        {
            Console.WriteLine($"  consent ({(consent.IsDanger ? "red" : "plain")}): {consent.Title} | {string.Join("; ", consent.Details.Select(d => d.Label + "=" + d.Value))}");
            if (shot is not null) Shot(shot, 400);
            if (answer == "allow") consent.AllowCommand.Execute(null); else consent.DenyCommand.Execute(null);
            Pump(wait);
        }
        Console.WriteLine($"{name}: {Last()}");
    }
    File.WriteAllText(Path.Combine(services.InstanceStore.All[0].Model.GameDirectory, "x"), "");
    Directory.CreateDirectory(Path.Combine(services.InstanceStore.All[0].Model.GameDirectory, "logs"));
    File.WriteAllText(Path.Combine(services.InstanceStore.All[0].Model.GameDirectory, "logs", "latest.log"), "a log line\n");
    foreach (var name in new[] { "icon", "badicon", "window", "badwindow", "installed", "nomod", "nopack", "logs", "read", "sneak", "current", "servers", "badurl", "badfile", "exe" }) Do(name);
    Do("rename");
    Do("rename"); // (the same instance within 10 seconds)
    Do("addmod", 15000);
    Do("updatemod", 8000);
    Do("nosuchpack", 6000);
    Do("pack", 30000, "deny", "perm-2-consent-pack");
    Do("del", 1500, "deny", "perm-3-consent-delete");
    var count = services.InstanceStore.All.Count;
    Console.WriteLine($"instances still {count}");
    Do("instance", 1500, "deny", "perm-4-consent-red");
    Do("jvm", 1500, "allow", "perm-5-consent-jvm");
    Console.WriteLine($"jvm now: {services.InstanceStore.All[0].Model.Config.JvmArguments}");
    Do("java", 1500);
    Do("file", 8000, "allow", "perm-8-consent-file");
    Console.WriteLine($"jar on disk: {File.Exists(Path.Combine(services.InstanceStore.All[0].Model.GameDirectory, "mods", "test.jar"))}");
    Do("line");
    Do("label");
    Do("selflabel");
    Pump(600);
    Console.WriteLine($"sidebar: {string.Join(", ", vm.NavItems.Select(n => n.Title))}; lines {vm.ModuleLines.Count}");
    Shot("perm-6-sidebar", 400);
    vm.OpenSettings("Everything"); Pump(1200);
    Shot("perm-7-settings-tab", 500);
    services.Dialogs.Current?.Dismiss();
    Pump(600);

    // Saying yes, after the limit on asking has passed
    Console.WriteLine("waiting a minute for the limits...");
    Pump(61000);
    Do("oldmod", 12000);
    Do("updatemod", 15000);
    Do("remove", 1500, "allow");
    Console.WriteLine($"jar on disk: {File.Exists(Path.Combine(services.InstanceStore.All[0].Model.GameDirectory, "mods", "test.jar"))}");
    Do("fakejava", 1500, "allow");
    Console.WriteLine($"java now: {services.InstanceStore.All[0].Model.Config.JavaPath}");
    var before = services.InstanceStore.All.Count;
    Do("instance", 1500, "allow");
    Console.WriteLine($"instances {before} -> {services.InstanceStore.All.Count}");
    Do("newinstance", 1500, "allow");
    Console.WriteLine($"instances now {services.InstanceStore.All.Count}");
    Pump(61000);
    Do("pack", 60000, "allow");
    for (var waited = 0; waited < 60 && !services.InstanceStore.All.Any(i => i.Model.Config.ModpackProjectId is not null && i.IsIdle); waited++) Pump(1000);
    Console.WriteLine($"instances now {services.InstanceStore.All.Count}: {string.Join(", ", services.InstanceStore.All.Select(i => i.Name))}");
    if (services.InstanceStore.All.FirstOrDefault(i => i.Model.Config.ModpackProjectId is not null) is { } packed)
    {
        packed.Model.Config.ModpackVersionId = "an-older-one";
        Do("updatepack", 60000);
        if (services.Dialogs.Current is not null) { Console.WriteLine($"update left open: {services.Dialogs.Current.GetType().Name}"); Shot("perm-9-update-dialog", 400); }
        for (var waited = 0; waited < 60 && !packed.IsIdle; waited++) Pump(1000);
        Console.WriteLine($"{Last()}; version id now {packed.Model.Config.ModpackVersionId}");
    }
    // Many at once: one window at a time, the rest wait, and past the limit they're refused
    Pump(61000);
    foreach (var _ in Enumerable.Range(0, 7)) module.Press("page", module.PageNode!.Children.First(n => n.Text == "jvm").OnPress!.Value);
    Pump(800);
    Shot("perm-10-queued", 300);
    var windows = 0;
    while (services.Dialogs.Current is Modal.ViewModels.Dialogs.ModuleConsentViewModel open) { windows++; open.DenyCommand.Execute(null); Pump(500); }
    Console.WriteLine($"windows shown {windows}; log: {string.Join(" | ", module.Log.TakeLast(7).Select(l => l.ToString()))}");

    vm.OpenSettings("Everything"); Pump(800);
    services.Modules.Remove(module);
    Pump(800);
    Console.WriteLine($"after removing: sidebar {string.Join(", ", vm.NavItems.Select(n => n.Title))}; lines {vm.ModuleLines.Count}; settings on {(services.Dialogs.Current as SettingsViewModel)?.SelectedSection?.Title}");
    window.Close();
    return 0;
}
// `--modules-v2`: module API 2 with a module that uses all of it (Shader Switcher): the install pop-up (one switch
// turned off), its page in the sidebar (asking about its sites first), its tab in Discover, its pop-up, and its row in
// Settings › Modules with its switches.
if (args.Contains("--modules-v2"))
{
    window.Width = 1400; window.Height = 900;
    services.Settings.Current.ReduceMotion = false;
    services.Settings.Save();
    vm.OpenHome(); Pump(2000);
    var manifest = """
        { "id": "studio.lumen.shader-switcher", "name": "Shader Switcher", "version": "1.4.2", "author": "Lumen Studio", "api": 2, "main": "main.js",
          "icon": "sun", "description": "Switch shader packs for every instance from one page, and find new ones in Discover.",
          "permissions": ["instances.files", "network", "instances.launch", "notify", "storage", "popup", "sidebar", "discover"],
          "network": ["api.lumenstudio.dev"],
          "sidebar": { "title": "Shaders", "icon": "sun" },
          "discover": { "title": "Lumen", "icon": "sparkles", "placeholder": "Search Lumen's shader packs" } }
        """;
    var code = """
        const packs = [
          { name: "Complementary Reimagined", about: "Soft light and rich colour, close to vanilla.", tag: "Fantasy", fps: 0.7 },
          { name: "BSL", about: "Bright, clean and fast: a classic for good reason.", tag: "Realistic", fps: 0.8 },
          { name: "Photon", about: "Physically based light with gorgeous skies.", tag: "Realistic", fps: 0.45 },
          { name: "Sildur's Vibrant", about: "Saturated and dreamy, with presets for any PC.", tag: "Vibrant", fps: 0.6 },
        ];
        let active = modal.storage.get("active") ?? "BSL";
        function use(p) {
          active = p.name;
          modal.storage.set("active", active);
          modal.sidebar.refresh();
          modal.notify("Shader pack changed", p.name + " is on for your next game.");
        }
        modal.sidebar.render(() => modal.ui.column(
          modal.ui.text("Pick the shader pack your instances start with. Lumen keeps them in step.", "caption"),
          modal.ui.card({ title: "In use: " + active, text: "Applies the next time you play.", icon: "sun" }),
          modal.ui.heading("Your packs"),
          modal.ui.list(...packs.map((p) => modal.ui.card({ title: p.name, text: p.about, badges: [p.tag, p.name === active ? "In use" : "Ready"], icon: "sparkles", onPress: () => use(p) }))),
          modal.ui.progress(0.75, "3 of 4 instances use a pack"),
          modal.ui.row(
            modal.ui.button("Check for updates", () => modal.popup({ title: "Everything's up to date", text: "All 4 shader packs are on their newest versions.", buttons: [{ text: "Nice", style: "primary" }] }), "primary"),
            modal.ui.button("How it works", () => modal.popup({ title: "How Shader Switcher works", text: "It writes the pack's name into each instance's iris.properties, so the game starts with it.", buttons: [{ text: "Got it" }] }), "ghost"))));
        modal.discover.search((query) => packs
          .filter((p) => p.name.toLowerCase().includes(query.toLowerCase()))
          .map((p) => ({
            title: p.name, text: p.about, author: "Lumen Studio", badges: [p.tag, "Shader"], icon: "sparkles",
            actions: [
              { text: p.name === active ? "In use" : "Use", onPress: () => use(p) },
              { text: "Preview", style: "secondary", onPress: () => modal.popup({
                  title: p.name, text: p.about,
                  body: modal.ui.column(modal.ui.progress(p.fps, "Speed on your PC"), modal.ui.badge(p.tag)),
                  buttons: [{ text: "Not now" }, { text: "Use it", style: "primary", onPress: () => use(p) }] }) },
            ],
          })));
        """;
    var dir = Path.Combine(sandbox, "v2");
    Directory.CreateDirectory(dir);
    var package = Path.Combine(dir, "shader-switcher.modalmodule");
    using (var zip = System.IO.Compression.ZipFile.Open(package, System.IO.Compression.ZipArchiveMode.Create))
        foreach (var (name, text) in new[] { ("module.json", manifest), ("main.js", code) })
        {
            using var w = new StreamWriter(zip.CreateEntry(name).Open());
            w.Write(text);
        }
    var source = Modal.Core.Modules.ModuleStore.ReadPackage(package);

    _ = services.Modules.InstallAsync(source);
    Pump(900);
    Shot("v2-1-install", 400);
    var install = (Modal.ViewModels.Dialogs.ModuleInstallViewModel)services.Dialogs.Current!;
    install.Permissions.First(p => p.Key == "instances.launch").IsGranted = false;
    Pump(300);
    Shot("v2-2-install-one-off", 300);
    Console.WriteLine($"install: {install.Permissions.Count} permissions, warnings {install.HasWarnings}, button '{install.AllowText}'");
    install.AllowCommand.Execute(null);
    Pump(1500);
    var module = services.Modules.Find("studio.lumen.shader-switcher")!;
    Console.WriteLine($"added: running {module.IsRunning}, error {module.Error ?? "none"}, granted {string.Join(",", module.Manifest.Permissions.Where(module.Has))}");
    Console.WriteLine($"sidebar: {string.Join(", ", vm.NavItems.Select(n => n.Title))}; discover tabs: {string.Join(", ", vm.Discover.Categories.Select(c => c.Title))}");

    var page = vm.NavItems.First(n => n.Key.StartsWith("module:"));
    vm.SelectedNav = page;
    Pump(1200);
    Shot("v2-3-page-gate", 400);
    ((ModulePageViewModel)page.Page).AgreeCommand.Execute(null);
    Pump(1200);
    Shot("v2-4-page", 400);

    vm.OpenDiscover(); Pump(2000);
    vm.Discover.SelectedCategory = vm.Discover.Categories.First(c => c.IsModuleTab);
    Pump(1500);
    Shot("v2-5-discover-tab", 500);
    Console.WriteLine($"discover tab: {vm.Discover.ModuleResults.Count} results, gate {vm.Discover.ShowModuleGate}, error {vm.Discover.ModuleTabError ?? "none"}");
    vm.Discover.ModuleResults[2].Actions[1].PressCommand.Execute(null);
    Pump(1200);
    Shot("v2-6-popup", 400);
    Console.WriteLine($"popup: {(services.Dialogs.Current as Modal.ViewModels.Dialogs.ModulePopupViewModel)?.Title}");
    if (services.Dialogs.Current is Modal.ViewModels.Dialogs.ModulePopupViewModel popup) popup.Buttons.Last().PressCommand.Execute(null);
    Pump(1500);
    Shot("v2-7-after-use", 300);

    // More pop-ups than allowed: the 4th in a minute is left out
    for (var i = 0; i < 4; i++) vm.Discover.ModuleResults[0].Actions[1].PressCommand.Execute(null);
    Pump(800);
    var shown = 0;
    while (services.Dialogs.Current is Modal.ViewModels.Dialogs.ModulePopupViewModel open) { shown++; open.DismissCommand.Execute(null); Pump(400); }
    Console.WriteLine($"pop-ups shown after 4 more asked (1 already this minute): {shown}; log: {module.Log.LastOrDefault()}");

    vm.OpenSettings("Modules"); Pump(900);
    var settings = (SettingsViewModel)services.Dialogs.Current!;
    module.IsExpanded = true;
    Pump(700);
    Shot("v2-8-settings", 400);
    window.Close();
    return 0;
}

// `--discover-modules`: Discover › Modules, Add on Milestones (its review in Settings › Modules), allowed, Added in
// Discover, its card on Home; and a search with no module in it.
if (args.Contains("--discover-modules"))
{
    window.Width = 1400; window.Height = 900;
    services.Settings.Current.ReduceMotion = false;
    services.Settings.Save();
    vm.OpenDiscover(); Pump(2500);
    var d = vm.Discover;
    d.SelectedCategory = d.Categories.First(c => c.IsModules);
    Shot("dm-1-tab", 1200);
    Console.WriteLine($"tabs: {string.Join(", ", d.Categories.Select(c => c.Title))}; listed: {d.VisibleModules.Count}, summary '{d.ResultSummary}', filters button {d.ShowFiltersButton}");
    var milestones = d.VisibleModules.OfType<ModuleListingViewModel>().First();
    milestones.AddCommand.Execute(null);
    Pump(900);
    Shot("dm-2-review", 600);
    var install = (Modal.ViewModels.Dialogs.ModuleInstallViewModel)services.Dialogs.Current!;
    Console.WriteLine($"install pop-up: {install.Name}, {install.Permissions.Count} permissions, button {install.AllowText}");
    install.AllowCommand.Execute(null);
    Pump(1200);
    Console.WriteLine($"in Discover: added {milestones.IsAdded}, can add {milestones.CanAdd}");
    Shot("dm-4-discover-added", 600);
    d.Query = "shaders";
    Pump(400);
    Shot("dm-5-no-match", 400);
    Console.WriteLine($"search 'shaders': {d.VisibleModules.Count} rows, no match {d.NoModulesMatch}");
    d.Query = "";
    vm.OpenHome(); Pump(2500);
    if (window.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Text == "From your modules") is { } heading
        && heading.GetVisualAncestors().OfType<ScrollViewer>().FirstOrDefault() is { } scroller)
    {
        scroller.Offset = new Vector(0, (heading.TranslatePoint(default, (Visual)scroller.Content!)?.Y ?? 0) - 24);
        Pump(400);
        Shot("dm-6-home", 500);
    }
    Console.WriteLine("cards: " + string.Join(" | ", services.Modules.Cards.Select(c => $"{c.Title} / {c.Text}")));
    window.Close();
    return 0;
}

// `--modules <demo|worst|empty|one|many> [--narrow] [--big] [--light]`: Settings › Modules (and Home's module cards) with
// one set of modules, added the way a player adds them (.modalmodule files read and allowed, a folder in developer
// mode). The data is the toggle: demo is the kind data it was designed with, worst the realistic worst case.
if (args.Contains("--modules"))
{
    var data = args[Array.IndexOf(args, "--modules") + 1];
    var narrow = args.Contains("--narrow");
    var big = args.Contains("--big");
    if (args.Contains("--light")) ThemeService.Apply(ThemePreference.Light);
    if (big)
    {
        services.Settings.Current.UiScale = 2.0;
        UiScale.Initialize(services.Settings, null);
    }
    window.Width = narrow ? 760 : 1400;
    window.Height = narrow ? 600 : 900;
    var tag = data + (narrow ? "-narrow" : "") + (big ? "-200" : "") + (args.Contains("--light") ? "-light" : "");
    var fixtures = Path.Combine(sandbox, "module-fixtures");
    Directory.CreateDirectory(fixtures);

    string Pack(string file, string json, string code)
    {
        var path = Path.Combine(fixtures, file + ".modalmodule");
        using var zip = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create);
        foreach (var (name, text) in new[] { ("module.json", json), ("main.js", code) })
        {
            using var w = new StreamWriter(zip.CreateEntry(name).Open());
            w.Write(text);
        }
        return path;
    }
    string Manifest(string id, string name, string version, string? author, string? description, int api, string permissions, string options = "", string icon = "") =>
        "{" + $"\"id\": \"{id}\", \"name\": {System.Text.Json.JsonSerializer.Serialize(name)}, \"version\": \"{version}\", "
        + (author is null ? "" : $"\"author\": {System.Text.Json.JsonSerializer.Serialize(author)}, ")
        + (description is null ? "" : $"\"description\": {System.Text.Json.JsonSerializer.Serialize(description)}, ")
        + $"\"api\": {api}, \"main\": \"main.js\", \"permissions\": [{permissions}]"
        + (icon.Length > 0 ? $", \"icon\": \"{icon}\"" : "") + (options.Length > 0 ? $", \"options\": [{options}]" : "") + "}";
    void Add(string file, string json, string code = "")
    {
        try
        {
            services.Modules.Add(Modal.Core.Modules.ModuleStore.ReadPackage(Pack(file, json, code)));
        }
        catch (Modal.Core.Modules.ModuleException ex)
        {
            Console.WriteLine($"fixture {file} refused: {ex.Message}");
        }
    }
    const string Card = "modal.home.card({ title: 'Played 6 h 12 min this week', text: 'Most in Fabulously Optimized.', icon: 'clock' });";

    var pendingFile = (string?)null;
    switch (data)
    {
        case "demo":
            Add("break", Manifest("net.kestrel.break-reminder", "Break Reminder", "1.2.0", "kestrel", "Nudges you to take a break when one session has gone on for a while.", 1,
                "\"events\", \"notify\"", "{ \"key\": \"after\", \"label\": \"Remind me after\", \"type\": \"choice\", \"choices\": [\"1 hour\", \"2 hours\", \"3 hours\"], \"default\": \"2 hours\" }", "coffee"));
            Add("journal", Manifest("dev.mossy.playtime-journal", "Playtime Journal", "0.4.1", "mossy_dev", "A Home card with how long you played this week, for each instance.", 1,
                "\"events\", \"storage\", \"home.card\"", "", "calendar"), Card);
            Add("crash", Manifest("io.github.lune.crash-buddy", "Crash Buddy", "2.0.3", "lune", "When Minecraft closes unexpectedly, explains the likely cause in plain words.", 1,
                "\"events\", \"notify\"", "", "bug"));
            Add("hook", Manifest("gg.hooky.webhook", "Discord Webhook", "0.9.0", "hooky", "Posts to a Discord channel when you start playing.", 3, "\"events\", \"network\"", "", "globe"));
            services.Modules.SetOn(services.Modules.Find("io.github.lune.crash-buddy")!, false);
            pendingFile = Pack("streak", Manifest("dev.mossy.daily-streak", "Daily Streak", "1.0.0", "mossy_dev",
                "Counts the days in a row you've played and shows your streak on Home.", 1, "\"events\", \"storage\", \"home.card\"", "", "flame"), "");
            break;
        case "worst":
            var longDescription = "Tracks every session across all of your instances and shows weekly, monthly and all-time playtime on Home, with a breakdown for modded and vanilla, plus a reminder when one session runs past the limit you set yourself.";
            var longOptions = string.Join(", ", new[]
            {
                "{ \"key\": \"period\", \"label\": \"Show playtime on Home for the last\", \"type\": \"choice\", \"choices\": [\"7 days, counted from today\", \"30 days, counted from today\", \"This calendar month so far\", \"Everything since the module was added\"] }",
                "{ \"key\": \"remind\", \"label\": \"Remind me again if I keep on playing\", \"type\": \"toggle\", \"default\": true }",
                "{ \"key\": \"split\", \"label\": \"Count modded and vanilla instances apart\", \"type\": \"toggle\" }",
                "{ \"key\": \"limit\", \"label\": \"Session limit\", \"type\": \"choice\", \"choices\": [\"45 min\", \"1 h\", \"1 h 30 min\", \"2 h\", \"3 h\", \"4 h\", \"5 h\", \"6 h\", \"8 h\", \"10 h\", \"12 h\", \"Never\"] }",
                "{ \"key\": \"a\", \"label\": \"Round\", \"type\": \"choice\", \"choices\": [\"Up\", \"Down\"] }",
                "{ \"key\": \"b\", \"label\": \"Weeks start on\", \"type\": \"choice\", \"choices\": [\"Monday\", \"Sunday\", \"Saturday\"] }",
                "{ \"key\": \"c\", \"label\": \"Leave out sessions that are under 5 min.\", \"type\": \"toggle\" }",
                "{ \"key\": \"d\", \"label\": \"Card\", \"type\": \"toggle\", \"default\": true }",
            });
            Console.WriteLine($"lengths: description {longDescription.Length}, 40-name {"Aleksandra's Ultimate Session Statistics".Length}, id {"io.github.aleksandra-wisniewska-kowalczyk.session-statistics".Length}");
            Add("stats", Manifest("io.github.aleksandra-wisniewska-kowalczyk.session-statistics", "Aleksandra's Ultimate Session Statistics", "2.0.0-beta.14+build.2611",
                "Aleksandra Wiśniewska-Kowalczyk", longDescription, 1, "\"events\", \"notify\", \"storage\", \"home.card\"", longOptions, "timer"),
                "modal.home.card({ title: 'You played 147 hours and 32 minutes across 12 instances this year', text: 'Most of it in Fabulously Optimized 1.21.1 (63 h), then All the Mods 10 (41 h) and Vanilla 1.21.4 Hardcore Survival (22 h). Longest session: 9 h 12 min.' });");
            Add("x", Manifest("x.jo.x", "X", "1", "Jo", "X.", 1, "\"notify\""));
            Add("unbreakable", Manifest("dev.p.playtimejournalforeveryinstance", "PlaytimeJournalForEveryInstanceEverMade", "10.0.0", "bartholomew.fitzgerald.northwind.ind",
                "https://github.com/bartholomew-fitzgerald/playtime-journal-for-every-instance-ever-made/blob/main/README.md", 1, "\"events\", \"storage\""));
            Add("ja", Manifest("jp.sakura.session-timer", "セッションタイマー", "1.0.0", "さくら", "長いセッションのあとで休憩を取るように知らせます。ホームには今週のプレイ時間を表示します。", 1, "\"events\", \"notify\", \"home.card\""),
                "modal.home.card({ title: '今週は12時間プレイしました', text: '一番長いセッション：3時間20分', icon: 'clock' });");
            Add("ar", Manifest("sa.noor.break", "مذكّر الاستراحة", "1.0.0", "نور", "يذكّرك بأخذ استراحة بعد جلسة لعب طويلة.", 1, "\"events\", \"notify\""));
            Add("emoji", Manifest("dev.emoji.streaks", "🔥 Streaks", "1.0.0", "🦊", "Counts your streak 🔥🔥🔥", 1, "\"events\", \"storage\""));
            Add("bare", Manifest("dev.bare.module", "Bare", "0.1", null, null, 1, ""));
            Add("future", Manifest("gg.hooky.chat-relay", "Chat Relay", "3.0.0", "hooky", "Sends your in-game chat to a Discord channel and back.", 3,
                "\"events\", \"network\", \"files\", \"minecraft.chat\", \"game.launch\""));
            Add("broken", Manifest("dev.oops.broken-thing", "Broken Thing", "0.0.1", "oops", "Worked on my machine.", 1, "\"storage\""),
                "throw new Error(\"Couldn't read the saved settings: Unexpected token '}' in JSON at position 2048 while reading https://example.com/a/very/long/path/that/keeps/on/going/settings.json\");");
            // A folder being written, logging what developers log
            var devFolder = Path.Combine(sandbox, "Aleksandra Wiśniewska-Kowalczyk", "Documents", "Modal modules", "ultimate-session-statistics-for-every-instance");
            Directory.CreateDirectory(devFolder);
            File.WriteAllText(Path.Combine(devFolder, "module.json"), Manifest("dev.aleksandra.wip", "Work in progress", "0.0.1-dev", "Aleksandra Wiśniewska-Kowalczyk", "Not done yet.", 1, "\"events\", \"storage\""));
            File.WriteAllText(Path.Combine(devFolder, "main.js"),
                "for (let i = 0; i < 6; i++) modal.log('tick ' + i);\nmodal.log(JSON.stringify({ instances: ['Fabulously Optimized 1.21.1', 'All the Mods 10'], url: 'https://api.example.com/v2/sessions?from=2026-10-01T00:00:00Z&to=2026-10-31T23:59:59Z&instance=fabulously-optimized' }));\nfor (let i = 0; i < 100; i++) modal.log('flood ' + i);");
            services.Settings.Current.ModuleDeveloperMode = true;
            services.Modules.LoadFolder(devFolder);
            pendingFile = Pack("stats-update", Manifest("io.github.aleksandra-wisniewska-kowalczyk.session-statistics", "Aleksandra's Ultimate Session Statistics",
                "2.0.0-beta.15+build.2612", "Aleksandra Wiśniewska-Kowalczyk", longDescription, 3,
                "\"events\", \"notify\", \"storage\", \"home.card\", \"network\", \"files\"", "", "timer"), "");
            break;
        case "one":
            Add("one", Manifest("net.kestrel.break-reminder", "Break Reminder", "1.2.0", "kestrel", "Nudges you to take a break when one session has gone on for a while.", 1, "\"events\", \"notify\""));
            break;
        case "many":
            var names = new[] { "Break Reminder", "Playtime Journal", "Crash Buddy", "Daily Streak", "Session Stats", "Night Owl", "Screenshot Counter", "World Age", "Mod Watch",
                "Quiet Hours", "Server Pinger", "Build Timer", "Speedrun Splits", "Hardcore Deaths", "Pack Notes", "Weekly Goals", "Focus Mode", "Daylight", "Diary", "Achievements",
                "Seed Keeper", "Backup Reminder", "Version Notes", "Instance Tags", "Shader Hints", "Memory Tips", "Java Notes", "Launch Counter", "Friends Online", "Event Log",
                "Hydration", "Posture", "Eye Rest", "Tip of the Day", "Changelog Reader", "Mod Spotlight", "Random Quote", "Fortune Cookie", "Pomodoro", "Stand Up" };
            for (var i = 0; i < names.Length; i++)
                Add("m" + i, Manifest($"dev.many.m{i}", names[i], $"1.{i}.0", "someone", $"{names[i]} for Modal.", 1, i % 3 == 0 ? "\"events\", \"notify\"" : "\"events\""));
            break;
    }
    if (args.Contains("--example"))
    {
        // What "Make an example…" writes: loaded in developer mode, sent a test event, its card on Home
        services.Settings.Current.ModuleDeveloperMode = true;
        var example = services.Modules.LoadFolder(ModuleHost.WriteExample(sandbox));
        Pump(800);
        services.Modules.SendTest(example);
        Pump(800);
        Console.WriteLine($"example: running {example.IsRunning}, error {example.Error ?? "none"}, card {services.Modules.Cards.FirstOrDefault(c => c.ModuleId == example.Id)?.Title ?? "none"}");
        Console.WriteLine("example log: " + string.Join(" / ", example.Log));
    }
    Pump(1500);
    Console.WriteLine($"{data}: {services.Modules.Items.Count} modules, {services.Modules.Cards.Count} cards, errors: "
                      + string.Join(" | ", services.Modules.Items.Where(m => m.HasError).Select(m => m.Name + ": " + m.Error)));

    vm.GoSettingsCommand.Execute(null); Pump(800);
    var settings = (SettingsViewModel)services.Dialogs.Current!;
    settings.SelectedSection = settings.Sections.First(s => s.Title == "Modules");
    var scroller = window.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "SectionScroller");
    void Scrolled(string name)
    {
        // The whole section, a screen at a time
        scroller.Offset = default;
        Pump(200);
        for (var page = 0; page < 6; page++)
        {
            Shot($"modules-{tag}-{name}-{page}", 400);
            if (scroller.Offset.Y + scroller.Viewport.Height >= scroller.Extent.Height - 1) break;
            scroller.Offset = new Vector(0, scroller.Offset.Y + scroller.Viewport.Height - 40);
        }
    }
    Scrolled("list");
    if (args.Contains("--sample"))
    {
        // The motion, measured: a row's details unfolding and folding, and the review taking the drop strip's place
        services.Settings.Current.ReduceMotion = false;
        services.Settings.Save();
        Pump(100);
        Console.WriteLine($"motion: {Modal.UI.Controls.Motion.IsEnabled}, unfold animates: {Modal.Controls.Collapsible.Animate}");
        var unfolds = window.GetVisualDescendants().OfType<Modal.Controls.Unfold>().ToList();
        string Heights() => string.Join(" ", unfolds.Take(3).Select(u => u.Bounds.Height.ToString("0")));
        void Sample(string what, Action change)
        {
            change();
            var seen = new List<string>();
            var clock = System.Diagnostics.Stopwatch.StartNew(); for (var i = 0; i < 16; i++) { seen.Add($"{clock.ElapsedMilliseconds}ms:{Heights()}"); Pump(12); }
            Console.WriteLine($"{what}: {string.Join(" | ", seen)}");
        }
        Console.WriteLine($"unfolds: review, strip, first row ({unfolds.Count} in all)");
        Sample("row opens", () => settings.Modules.Items[0].IsExpanded = true);
        Sample("row closes", () => settings.Modules.Items[0].IsExpanded = false);
        if (pendingFile is not null)
        {

        }
    }
    foreach (var item in settings.Modules.Items.Take(data == "worst" ? 9 : 2)) item.IsExpanded = true;
    Pump(300);
    Scrolled("open");
    foreach (var item in settings.Modules.Items) item.IsExpanded = false;
    if (pendingFile is not null)
    {
        // Dropped: the install pop-up (Settings comes back after it, on Modules)
        _ = settings.Modules.DropAsync(new[] { pendingFile });
        Pump(800);
        Shot($"modules-{tag}-install", 400);
        if (services.Dialogs.Current is Modal.ViewModels.Dialogs.ModuleInstallViewModel install) install.DenyCommand.Execute(null);
        Pump(800);
        settings = (SettingsViewModel)services.Dialogs.Current!;
    }
    if (data == "worst")
    {
        _ = settings.Modules.DropAsync(new[] { Path.Combine(fixtures, "..", "settings.json") });
        Pump(600);
        Shot($"modules-{tag}-wrong-file", 300);
    }
    services.Dialogs.Current?.Dismiss();
    Pump(500);
    vm.OpenHome();
    Pump(2500);
    if (window.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Text == "From your modules") is { } heading
        && heading.GetVisualAncestors().OfType<ScrollViewer>().FirstOrDefault() is { } cardsScroller)
    {
        cardsScroller.Offset = new Vector(0, (heading.TranslatePoint(default, (Visual)cardsScroller.Content!)?.Y ?? 0) - 24);
        Pump(400);
        Shot($"modules-{tag}-home", 500);
    }
    window.Close();
    return 0;
}

// `--sync-page`: Settings › Sync, off and then on (worlds from all instances combined, settings from one); Discover's tabs.
if (args.Contains("--sync-page"))
{
    window.Width = 1400; window.Height = 900;
    vm.OpenDiscover(); Pump(3000);
    Console.WriteLine("Discover tabs: " + string.Join(", ", vm.Discover.Categories.Select(c => c.Title)));
    Shot("sync-0-discover-tabs", 600);
    vm.GoSettingsCommand.Execute(null); Pump(800);
    var settings = (SettingsViewModel)services.Dialogs.Current!;
    settings.SelectedSection = settings.Sections.First(s => s.Title == "Sync");
    Shot("sync-1-off", 900);
    // Worlds from every instance combined (the last choice, folders only); game settings from the first instance.
    var worlds = settings.SyncOptions.First(o => o.Item == Modal.Core.Instances.SyncItem.Worlds);
    worlds.SelectedSource = worlds.Sources[^1];
    var gameSettings = settings.SyncOptions.First(o => o.Item == Modal.Core.Instances.SyncItem.GameSettings);
    if (gameSettings.Sources.Count > 1) gameSettings.SelectedSource = gameSettings.Sources[1];
    Console.WriteLine($"game settings offer combined: {gameSettings.Sources.Any(s => s.Id == Modal.Core.Settings.LauncherSettings.SyncFromAll)}");
    Pump(1500);
    Shot("sync-2-on", 900);
    Console.WriteLine($"saved: {string.Join(", ", services.Settings.Current.SyncFrom.Select(p => $"{p.Key}={p.Value}"))}");
    window.Close();
    return 0;
}

// `--seasonal [--offline]` (with MODAL_HALLOWEEN=1 for Halloween): the seasonal events in Settings, the Home easter egg,
// and (offline) the game Discover shows, before, during and after a round played by a simple autopilot.
if (args.Contains("--seasonal"))
{
    window.Width = 1400; window.Height = 860;
    Modal.UI.Controls.Motion.IsEnabled = true;
    var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
    var tag = Halloween.Current.IsOn ? "halloween" : "normal";

    vm.OpenHome(); Pump(2500);
    var shell = window.GetVisualDescendants().OfType<Modal.Views.LauncherShell>().First();
    typeof(Modal.Views.LauncherShell).GetMethod("PlayHomeEgg", flags)!.Invoke(shell, null);
    Shot($"seasonal-{tag}-egg-early", 450);
    Shot($"seasonal-{tag}-egg-late", 900);
    Pump(2500);
    Console.WriteLine($"egg gone afterwards: {!window.GetVisualDescendants().OfType<Modal.Controls.HomeEgg>().Any()}");

    vm.GoSettingsCommand.Execute(null); Pump(800);
    var settings = (SettingsViewModel)services.Dialogs.Current!;
    settings.SelectedSection = settings.Sections.First(s => s.Title == "Appearance");
    settings.IsSeasonalOpen = true;
    Shot($"seasonal-{tag}-settings", 900);
    // Turning Halloween off by itself takes it away at once (and on again brings it back)
    var before = Halloween.Current.IsOn;
    settings.HalloweenEvent = false;
    Console.WriteLine($"halloween on: {before} -> with it turned off {Halloween.Current.IsOn}");
    settings.HalloweenEvent = true;
    Console.WriteLine($"   and back on: {Halloween.Current.IsOn}");
    vm.DismissDialogCommand.Execute(null); Pump(400);

    if (args.Contains("--seasonal-offline"))
    {
        vm.OpenDiscover();
        for (var i = 0; i < 40 && !vm.Discover.ShowOfflineGame; i++) Pump(500);
        Shot($"seasonal-{tag}-offline-ready", 900);
        if (Halloween.Current.IsOn)
        {
            var game = window.GetVisualDescendants().OfType<Modal.Controls.HauntedHollow>().First();
            var act = typeof(Modal.Controls.HauntedHollow).GetMethod("Act", flags)!;
            var ghostY = typeof(Modal.Controls.HauntedHollow).GetField("_ghostY", flags)!;
            var obstacles = (System.Collections.IList)typeof(Modal.Controls.HauntedHollow).GetField("_obstacles", flags)!.GetValue(game)!;
            act.Invoke(game, null);
            // Autopilot: float whenever the ghost sinks below the next gap's middle.
            var shotMid = false;
            for (var i = 0; i < 900 && game.IsPlaying; i++)
            {
                Pump(16);
                var next = obstacles.Cast<object>().Select(o => (X: (double)o.GetType().GetField("X")!.GetValue(o)!, C: (double)o.GetType().GetField("GapCenter")!.GetValue(o)!))
                    .Where(o => o.X + 56 > game.Bounds.Width * 0.28 - 20).OrderBy(o => o.X).FirstOrDefault();
                var target = next == default ? game.Bounds.Height * 0.45 : next.C + 18;
                if ((double)ghostY.GetValue(game)! > target) act.Invoke(game, null);
                if (!shotMid && game.Score >= 3) { Shot($"seasonal-{tag}-offline-playing", 0); shotMid = true; }
            }
            Console.WriteLine($"autopilot scored {game.Score} (playing {game.IsPlaying})");
            // Then into a gravestone, to see the end of a round.
            for (var i = 0; i < 400 && game.IsPlaying; i++) Pump(16);
            Shot($"seasonal-{tag}-offline-over", 900);
            Console.WriteLine($"over {game.IsOver}, score {game.Score}, best {game.Best}");
        }
    }
    window.Close();
    return 0;
}

// `--home-rows [--cards]`: does Home make a row (or card) for every recent instance, at different interface sizes and
// window heights, before and after scrolling down to them? Writes a picture of each.
if (args.Contains("--home-rows"))
{
    var lines = !args.Contains("--cards");
    services.Settings.Current.LinesLayout = lines;
    vm.IsLinesLayout = lines;
    UiScale.Initialize(services.Settings, null);
    foreach (var (scale, height) in new[] { (1.0, 780.0), (1.3, 780.0), (1.6, 900.0), (1.3, 1016.0) })
    {
        UiScale.Set(scale);
        window.Width = 1400; window.Height = height;
        vm.OpenPage(new BlankPage()); Pump(300);
        vm.OpenHome(); Pump(2500);
        var scroller = window.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "HomeScroller");
        string Count()
        {
            var want = vm.Home.Recent.Count;
            var list = window.GetVisualDescendants().OfType<ItemsControl>()
                .Where(l => ReferenceEquals(l.ItemsSource, vm.Home.Recent) && l.IsEffectivelyVisible).ToList();
            return string.Join(", ", list.Select(l =>
            {
                var made = l.GetRealizedContainers().Count();
                var shown = l.GetRealizedContainers().Count(c => c.IsEffectivelyVisible && c.Bounds.Height > 1);
                return $"{l.GetType().Name}: {made} made, {shown} laid out, of {want}";
            }));
        }
        Console.WriteLine($"{scale * 100:0}% x {height}: at the top  {Count()}");
        for (var y = 0; y < 6; y++) { scroller.Offset = new Vector(0, scroller.Offset.Y + 160); Pump(200); }
        Console.WriteLine($"{"",12}scrolled      {Count()}");
        Shot($"home-rows-{(lines ? "lines" : "cards")}-{scale * 100:0}-{height}", 300);
    }
    window.Close();
    return 0;
}

// `--stress`: clicking around quickly (projects opened one after another in the panel, their tabs, pages switched),
// then what Task Manager shows straight after, once things are quiet, and what's still alive.
if (args.Contains("--stress"))
{
    window.Width = 1680; window.Height = 1016;
    void Say(string stage)
    {
        var gc = GC.GetGCMemoryInfo();
        Console.WriteLine($"{stage,-34} {MemoryDiet.Measure()}   gc committed {gc.TotalCommittedBytes / 1048576.0,5:F1} MB   pictures {services.Images.Held.Bytes / 1048576.0,4:F1} MB in {services.Images.Held.Count}");
    }
    vm.OpenHome(); Pump(8000);
    Say("home, loaded");
    vm.OpenDiscover(); Pump(5000);
    Say("discover, loaded");
    services.Settings.Current.DiscoverProjectPanel = true;
    var rounds = args.Contains("--long") ? 4 : 2;
    for (var round = 0; round < rounds; round++)
    {
        vm.OpenDiscover(); Pump(1500);
        foreach (var result in vm.Discover.Results.OfType<ModResultViewModel>().Skip(round * 10).Take(10).ToList())
        {
            result.OpenCommand.Execute(null);
            Pump(700);
            if (vm.Discover.PanelProject is { } p)
            {
                foreach (var tab in p.Tabs.ToList()) { p.SelectedTab = tab; Pump(350); }
            }
        }
        vm.Discover.ClosePanelCommand.Execute(null);
        foreach (var go in new Action[] { vm.OpenHome, vm.OpenLibrary, () => vm.OpenDiscover(), vm.OpenSkins, () => vm.OpenPage(vm.Screenshots), vm.OpenServers, vm.OpenHome })
        { go(); Pump(400); }
        Say($"after clicking around #{round + 1}");
    }
    vm.OpenDiscover(); Pump(1500);
    Say("back on discover");
    Pump(10000);
    Say("10 s later, untouched");
    var w = System.Diagnostics.Stopwatch.StartNew();
    MemoryDiet.Settle();
    Say($"settle ({w.ElapsedMilliseconds} ms)");
    GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
    Say("full collection");
    if (args.Contains("--heap"))
    {
        using var target = Microsoft.Diagnostics.Runtime.DataTarget.CreateSnapshotAndAttach(Environment.ProcessId);
        using var runtime = target.ClrVersions[0].CreateRuntime();
        var byType = new Dictionary<string, (long Bytes, int Count)>();
        var live = new HashSet<ulong>();
        var queue = new Queue<ulong>();
        var cameFrom = new Dictionary<ulong, ulong>();
        var rootKind = new Dictionary<ulong, string>();
        var watch = args.Contains("--why") ? args[Array.IndexOf(args, "--why") + 1] : "Modal.ViewModels.Pages.ProjectDetailViewModel";
        var watched = new List<ulong>();
        foreach (var root in runtime.Heap.EnumerateRoots())
            if (root.Object.IsValid && rootKind.TryAdd(root.Object.Address, root.RootKind + " " + root.Object.Type?.Name)) queue.Enqueue(root.Object.Address);
        while (queue.Count > 0)
        {
            var address = queue.Dequeue();
            if (!live.Add(address)) continue;
            var obj = runtime.Heap.GetObject(address);
            if (!obj.IsValid || obj.Type is null) continue;
            var name = obj.Type.Name ?? "?";
            if (name == watch) watched.Add(address);
            var (b, c) = byType.GetValueOrDefault(name);
            byType[name] = (b + (long)obj.Size, c + 1);
            foreach (var reference in obj.EnumerateReferences())
                if (reference.IsValid && !live.Contains(reference.Address) && cameFrom.TryAdd(reference.Address, address)) queue.Enqueue(reference.Address);
        }
        // How the last few of the watched type are reached (the shortest chain from a root)
        foreach (var at0 in watched.TakeLast(2))
        {
            Console.WriteLine($"  {watch} kept alive by:");
            var chain = new List<string>();
            for (var at = at0; ; at = cameFrom[at])
            {
                chain.Add(runtime.Heap.GetObject(at).Type?.Name ?? "?");
                if (!cameFrom.ContainsKey(at)) { chain.Add("ROOT: " + rootKind.GetValueOrDefault(at, "?")); break; }
            }
            foreach (var step in Enumerable.Reverse(chain)) Console.WriteLine("    " + step);
        }
        Console.WriteLine($"  reachable: {byType.Values.Sum(v => v.Bytes) / 1048576.0:F1} MB in {live.Count} objects");
        foreach (var kv in byType.Where(kv => (kv.Key.StartsWith("Modal.Views.") || kv.Key.StartsWith("Modal.ViewModels.")) && !kv.Key.Contains('+')).OrderByDescending(kv => kv.Value.Count).Take(30))
            Console.WriteLine($"    alive: {kv.Value.Count,5} {kv.Key}");
        foreach (var (name, (bytes, count)) in byType.OrderByDescending(kv => kv.Value.Bytes).Take(25))
            Console.WriteLine($"    {bytes / 1024.0,9:F0} KB {count,8}  {name}");
    }
    window.Close();
    return 0;
}

// `--styles`: which styles cost the most: how many style instances each one has on the controls of Home and of
// Discover (one per control a style might match, active or not, each with its activators and setters).
if (args.Contains("--styles"))
{
    var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance;
    var getStore = typeof(AvaloniaObject).GetMethod("GetValueStore", flags)!;
    void Count(string page)
    {
        var bySource = new Dictionary<string, int>();
        var controls = window.GetVisualDescendants().OfType<StyledElement>().ToList();
        var total = 0;
        var active = 0;
        foreach (var c in controls)
        {
            var store = getStore.Invoke(c, null)!;
            var frames = (System.Collections.IEnumerable?)store.GetType().GetField("_frames", flags)?.GetValue(store);
            if (frames is null) continue;
            foreach (var frame in frames)
            {
                if (frame.GetType().Name != "StyleInstance") continue;
                total++;
                var source = frame.GetType().GetProperty("Source", flags)?.GetValue(frame);
                var key = source switch
                {
                    Avalonia.Styling.Style s => s.Selector?.ToString() ?? "(no selector)",
                    Avalonia.Styling.ControlTheme t => "theme " + t.TargetType?.Name,
                    _ => source?.GetType().Name ?? "?",
                };
                bySource[key] = bySource.GetValueOrDefault(key) + 1;
                if ((frame.GetType().GetMethod("IsActive", flags, Type.EmptyTypes)?.Invoke(frame, null) ?? frame.GetType().GetProperty("IsActive", flags)?.GetValue(frame)) is true) active++;
            }
        }
        Console.WriteLine($"  active: {active} of {total}");
        Console.WriteLine($"{page}: {controls.Count} controls, {total} style instances, from {bySource.Count} styles");
        // Hidden subtrees: built, styled and kept, but never seen. By their topmost hidden control.
        var hidden = controls.OfType<Visual>().Where(v => !v.IsVisible && v.GetVisualAncestors().All(a => a.IsVisible)).ToList();
        Console.WriteLine($"  hidden: {controls.OfType<Visual>().Count(v => !v.IsEffectivelyVisible)} controls under {hidden.Count} hidden roots; the biggest:");
        foreach (var h in hidden.Select(h => (h, n: h.GetVisualDescendants().Count() + 1)).OrderByDescending(x => x.n).Take(25))
            Console.WriteLine($"    {h.n,5}  {h.h.GetType().Name}{(h.h is StyledElement se && se.Classes.Count > 0 ? "." + string.Join(".", se.Classes) : "")}{(string.IsNullOrEmpty((h.h as StyledElement)?.Name) ? "" : "#" + ((StyledElement)h.h).Name)} in {h.h.FindAncestorOfType<UserControl>()?.GetType().Name}  (dc {(h.h as StyledElement)?.DataContext?.GetType().Name})");
        foreach (var (k, n) in bySource.OrderByDescending(kv => kv.Value).Take(args.Contains("--all") ? 400 : 40))
            Console.WriteLine($"  {n,6}  {k}");
    }
    vm.OpenHome();
    Pump(9000);
    Count("Home");
    vm.OpenDiscover();
    Pump(6000);
    Count("Discover");
    window.Close();
    return 0;
}

// `--memory`: what Task Manager would show at each stage of a typical session. Run with -c Release.
if (args.Contains("--memory"))
{
    void Report(string stage)
    {
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        var held = services.Images.Held;
        Console.WriteLine($"{stage,-34} {MemoryDiet.Measure()}   pictures {held.Count,3} = {held.Bytes / 1048576.0,5:F1} MB");
        var gc = GC.GetGCMemoryInfo();
        Console.WriteLine($"{"",-34} gc committed {gc.TotalCommittedBytes / 1048576.0,5:F1} MB, fragmented {gc.FragmentedBytes / 1048576.0,5:F1} MB;  skia resources {SkiaSharp.SKGraphics.GetResourceCacheTotalBytesUsed() / 1048576.0,5:F1} MB (limit {SkiaSharp.SKGraphics.GetResourceCacheTotalByteLimit() / 1048576.0:F0}), fonts {SkiaSharp.SKGraphics.GetFontCacheUsed() / 1048576.0,4:F1} MB (limit {SkiaSharp.SKGraphics.GetFontCacheLimit() / 1048576.0:F0})");
    }
    vm.OpenHome();
    Pump(9000); // recommendations and their banners
    Report("home, loaded");
    foreach (var go in new Action[] { vm.OpenLibrary, vm.OpenSkins, () => vm.OpenPage(vm.Screenshots), vm.OpenServers,
                 () => vm.OpenInstance(services.InstanceStore.All.First()), () => vm.OpenDiscover() })
    {
        go();
        Pump(3500);
    }
    Report("after every page");
    // In its own method, so the test itself doesn't keep Discover's controls alive afterwards.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    void ScrollResults()
    {
        var list = window.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.FindAncestorOfType<ListBox>()?.Name == "ResultsList");
        for (var i = 0; i < 50; i++) { list.Offset = new Vector(0, list.Offset.Y + 400); Pump(120); }
    }
    ScrollResults();
    Pump(3000);
    Report($"discover, {vm.Discover.Results.Count} results scrolled");
    var withGallery = vm.Discover.Results.OfType<ModResultViewModel>().First();
    withGallery.OpenCommand.Execute(null);
    Pump(4000);
    if (vm.Discover.PanelProject is { HasGallery: true } project)
    {
        project.SelectedTab = "Gallery";
        Pump(5000);
        project.OpenImageCommand.Execute(project.Gallery.First());
        Pump(5000);
        services.Lightbox.CloseCommand.Execute(null);
        Pump(800);
        Report("project panel, gallery + viewer");
    }
    else Report("project panel");
    vm.OpenHome();
    Pump(2500);
    Report("back on home");
    if (args.Contains("--heap"))
    {
        // What the live managed objects are, by type and by namespace (a snapshot of this very process).
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        using var target = Microsoft.Diagnostics.Runtime.DataTarget.CreateSnapshotAndAttach(Environment.ProcessId);
        using var runtime = target.ClrVersions[0].CreateRuntime();
        var byType = new Dictionary<string, (long Bytes, int Count)>();
        var live = new HashSet<ulong>();
        // Only reachable objects: walk from the roots (breadth first, remembering how each object was reached).
        var cameFrom = new Dictionary<ulong, ulong>();
        var rootKind = new Dictionary<ulong, string>();
        var queue = new Queue<ulong>();
        foreach (var root in runtime.Heap.EnumerateRoots())
            if (root.Object.IsValid && rootKind.TryAdd(root.Object.Address, root.RootKind.ToString())) queue.Enqueue(root.Object.Address);
        ulong discoverView = 0;
        while (queue.Count > 0)
        {
            var address = queue.Dequeue();
            if (!live.Add(address)) continue;
            var obj = runtime.Heap.GetObject(address);
            if (!obj.IsValid || obj.Type is null) continue;
            var name = obj.Type.Name ?? "?";
            if (name == "Modal.Views.Pages.DiscoverView") discoverView = address;
            var (b, c) = byType.GetValueOrDefault(name);
            byType[name] = (b + (long)obj.Size, c + 1);
            foreach (var reference in obj.EnumerateReferences())
                if (reference.IsValid && !live.Contains(reference.Address) && cameFrom.TryAdd(reference.Address, address)) queue.Enqueue(reference.Address);
        }
        if (discoverView != 0 && args.Contains("--path"))
        {
            // The shortest chain of references keeping the page alive, from its root.
            var chain = new List<string>();
            for (var at = discoverView; ; at = cameFrom[at])
            {
                chain.Add(runtime.Heap.GetObject(at).Type?.Name ?? "?");
                if (!cameFrom.ContainsKey(at)) { chain.Add("ROOT: " + rootKind.GetValueOrDefault(at, "?")); break; }
            }
            Console.WriteLine("  kept alive by:");
            foreach (var step in Enumerable.Reverse(chain)) Console.WriteLine("    " + step);
        }
        Console.WriteLine($"  reachable: {byType.Values.Sum(v => v.Bytes) / 1048576.0:F1} MB in {live.Count} objects");
        var inWindow = window.GetVisualDescendants().ToList();
        var controlsAlive = byType.Where(kv => kv.Key.StartsWith("Avalonia.Controls.") || kv.Key.StartsWith("Modal.UI.Controls.") || kv.Key.StartsWith("Modal.Controls.") || kv.Key.StartsWith("Modal.Views."))
            .Sum(kv => kv.Value.Count);
        Console.WriteLine($"  visuals in the window: {inWindow.Count}; control-ish objects alive: {controlsAlive}");
        foreach (var kv in byType.Where(kv => kv.Key.StartsWith("Modal.Views.") || kv.Key.StartsWith("Modal.Controls.")).OrderByDescending(kv => kv.Value.Count))
            Console.WriteLine($"    alive: {kv.Value.Count,5} {kv.Key}");
        foreach (var g in inWindow.GroupBy(v => v.GetType().Name).OrderByDescending(g => g.Count()).Take(12))
            Console.WriteLine($"    {g.Count(),6} {g.Key} in the window, {byType.Where(kv => kv.Key.EndsWith("." + g.Key)).Sum(kv => kv.Value.Count)} alive");
        foreach (var (name, (bytes, count)) in byType.OrderByDescending(kv => kv.Value.Bytes).Take(30))
            Console.WriteLine($"    {bytes / 1024.0,9:F0} KB {count,8}  {name}");
        static string Space(string n) { var g = n.IndexOf('<'); var s = g > 0 ? n[..g] : n; var d = s.LastIndexOf('.'); return d > 0 ? s[..d] : s; }
        Console.WriteLine("  by namespace:");
        foreach (var g in byType.GroupBy(kv => Space(kv.Key)).Select(g => (g.Key, Bytes: g.Sum(x => x.Value.Bytes))).OrderByDescending(x => x.Bytes).Take(15))
            Console.WriteLine($"    {g.Bytes / 1024.0,9:F0} KB  {g.Key}");
    }
    if (args.Contains("--again"))
    {
        // Coming back to Home after looking at projects: does each visit add to what's kept?
        for (var i = 0; i < 4; i++)
        {
            vm.OpenDiscover();
            Pump(1500);
            vm.Discover.Results.OfType<ModResultViewModel>().Skip(i + 1).First().OpenCommand.Execute(null);
            Pump(3000);
            vm.OpenHome();
            Pump(4000);
            Report($"  home again #{i + 1} ({vm.Home.Recommendations.Items.Count} cards)");
        }
    }
    if (args.Contains("--who"))
    {
        // Who holds the managed heap: let go of one thing at a time.
        vm.Discover.ClosePanelCommand.Execute(null);
        Report("  - project panel closed");
        vm.Discover.Results.Clear();
        Report("  - discover results cleared");
        vm.Home.Recommendations.Items.Clear();
        Report("  - recommendation cards cleared");
        var engine = typeof(RecommendationsViewModel).GetField("_recommender", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        Console.WriteLine("  recommender field: " + (engine is null ? "?" : "found"));
        foreach (var f in typeof(RecommendationsViewModel).GetFields(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance))
            Console.WriteLine($"    {f.FieldType.Name} {f.Name}");
    }
    {
        var w = System.Diagnostics.Stopwatch.StartNew();
        MemoryDiet.Tidy();
        Console.WriteLine($"{"idle tidy (" + w.ElapsedMilliseconds + " ms)",-34} {MemoryDiet.Measure()}");
        Pump(2000);
        Console.WriteLine($"{"  2 s later, still on home",-34} {MemoryDiet.Measure()}");
    }
    if (args.Contains("--refault"))
    {
        // What giving pages back costs the next interaction: a redraw and a page switch, before and after.
        double Time(Action a) { var w = System.Diagnostics.Stopwatch.StartNew(); a(); return w.Elapsed.TotalMilliseconds; }
        void Switch() { vm.OpenLibrary(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); window.CaptureRenderedFrame()?.Dispose(); }
        void Back() { vm.OpenHome(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); window.CaptureRenderedFrame()?.Dispose(); }
        Pump(1500);
        Console.WriteLine($"  warm: redraw {Time(() => window.CaptureRenderedFrame()?.Dispose()):F1} ms, switch {Time(Switch):F1} ms, back {Time(Back):F1} ms");
        Pump(1500);
        MemoryDiet.TrimPages();
        Console.WriteLine($"  pages given back: {MemoryDiet.Measure()}");
        Console.WriteLine($"  after: redraw {Time(() => window.CaptureRenderedFrame()?.Dispose()):F1} ms, switch {Time(Switch):F1} ms, back {Time(Back):F1} ms");
        Pump(1500);
        Console.WriteLine($"  settled: {MemoryDiet.Measure()}");
    }
    MemoryDiet.Trim();
    Pump(500);
    Console.WriteLine($"{"trimmed (as when minimized)",-34} {MemoryDiet.Measure()}");
    Pump(3000);
    window.CaptureRenderedFrame()?.Dispose();
    Pump(1500);
    Report("shown again (home)");

    // The real trigger: minimizing the window trims by itself after a few seconds.
    vm.OpenDiscover();
    Pump(3000);
    vm.OpenHome();
    Pump(2000);
    Console.WriteLine($"{"before minimizing",-34} {MemoryDiet.Measure()}");
    window.WindowState = WindowState.Minimized;
    Pump(4500);
    Console.WriteLine($"{"minimized 4.5 s",-34} {MemoryDiet.Measure()}");
    window.WindowState = WindowState.Normal;
    Pump(1500);
    window.CaptureRenderedFrame()?.Dispose();
    Console.WriteLine($"{"restored",-34} {MemoryDiet.Measure()}");
    window.Close();
    return 0;
}

// `--profile`: startup, page switches, idle CPU and memory. Run with -c Release for real numbers.
if (args.Contains("--profile"))
{
    var proc = System.Diagnostics.Process.GetCurrentProcess();
    Console.WriteLine($"startup to here (services, window, first page): {(DateTime.Now - proc.StartTime).TotalMilliseconds:F0} ms");
    Pump(4000);

    static string Ms(IEnumerable<double> v) { var s = v.OrderBy(x => x).ToList(); return $"first {s.Count switch { 0 => 0, _ => s[0] },6:F1}  median {s[s.Count / 2],6:F1}  max {s[^1],6:F1}"; }

    // Page switches: build the view, lay it out, draw one frame.
    var pages = new (string Name, Action Go)[]
    {
        ("Home", vm.OpenHome), ("Instances", vm.OpenLibrary), ("Discover", () => vm.OpenDiscover()), ("Skins", vm.OpenSkins),
        ("Screenshots", () => vm.OpenPage(vm.Screenshots)), ("Servers", vm.OpenServers),
        ("Instance", () => vm.OpenInstance(services.InstanceStore.All.First())),
    };
    foreach (var (name, go) in pages)
    {
        var times = new List<double>();
        for (var i = 0; i < 6; i++)
        {
            vm.OpenPage(new BlankPage());
            Pump(150);
            var w = System.Diagnostics.Stopwatch.StartNew();
            go();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            window.CaptureRenderedFrame()?.Dispose();
            times.Add(w.Elapsed.TotalMilliseconds);
            Pump(250);
        }
        Console.WriteLine($"switch to {name,-12} {Ms(times)} ms   (first: {times[0]:F1})");
    }

    // Where a switch's time goes: making the view, laying it out, drawing it.
    var locator = new ViewLocator();
    foreach (var (name, page) in new (string, object)[] { ("Home", vm.Home), ("Instances", vm.Library), ("Discover", vm.Discover), ("Skins", vm.Skins), ("Servers", vm.Servers) })
    {
        var build = new List<double>();
        for (var i = 0; i < 5; i++)
        {
            var w = System.Diagnostics.Stopwatch.StartNew();
            var view = locator.Build(page);
            build.Add(w.Elapsed.TotalMilliseconds);
        }
        Console.WriteLine($"  new {name,-10} view: {Ms(build)} ms");
    }
    {
        vm.OpenPage(new BlankPage());
        Pump(300);
        var render = new List<double>();
        for (var i = 0; i < 8; i++) { var w = System.Diagnostics.Stopwatch.StartNew(); window.CaptureRenderedFrame()?.Dispose(); render.Add(w.Elapsed.TotalMilliseconds); }
        Console.WriteLine($"  drawing a blank page: {Ms(render)} ms (the headless capture's own cost)");
        vm.OpenDiscover();
        var lw = System.Diagnostics.Stopwatch.StartNew();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Console.WriteLine($"  Discover: attach + layout {lw.Elapsed.TotalMilliseconds:F1} ms");
        lw.Restart();
        window.CaptureRenderedFrame()?.Dispose();
        Console.WriteLine($"  Discover: first draw {lw.Elapsed.TotalMilliseconds:F1} ms");
        Pump(3000);
    }

    // Idle: what each page costs while nothing happens (animations that never stop show up here).
    foreach (var (name, go) in pages)
    {
        go();
        Pump(3500); // past warm-up, loads and transitions
        GC.Collect();
        var cpu0 = proc.TotalProcessorTime;
        var alloc0 = GC.GetTotalAllocatedBytes();
        var frames = 0;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        void Count(TimeSpan _) { frames++; if (sw.ElapsedMilliseconds < 3000) window.RequestAnimationFrame(Count); }
        Pump(3000);
        proc.Refresh();
        Console.WriteLine($"idle on {name,-12} cpu {(proc.TotalProcessorTime - cpu0).TotalMilliseconds / 3000 * 100,5:F1}%   alloc {(GC.GetTotalAllocatedBytes() - alloc0) / 1024.0 / 3,8:F0} KB/s");
    }

    GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
    proc.Refresh();
    Console.WriteLine($"memory after all pages: managed {GC.GetTotalMemory(false) / 1048576.0:F1} MB, working set {proc.WorkingSet64 / 1048576.0:F0} MB, private {proc.PrivateMemorySize64 / 1048576.0:F0} MB");

    // Discover with lots of results (pictures included), scrolled through.
    vm.OpenDiscover();
    Pump(4000);
    var list = window.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.FindAncestorOfType<ListBox>()?.Name == "ResultsList");
    for (var i = 0; i < 40; i++) { list.Offset = new Vector(0, list.Offset.Y + 400); Pump(120); }
    Pump(3000);
    GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
    proc.Refresh();
    Console.WriteLine($"after scrolling {vm.Discover.Results.Count} results: managed {GC.GetTotalMemory(false) / 1048576.0:F1} MB, working set {proc.WorkingSet64 / 1048576.0:F0} MB");
    window.Close();
    return 0;
}

// `--profile-scroll`: what a frame costs to draw in software (as with GPU acceleration off) at 1080p, and how long
// each step of scrolling Discover takes to lay out and draw, with the interface at 120%.
if (args.Contains("--profile-scroll"))
{
    window.Width = 1920;
    window.Height = 1040;
    UiScale.Initialize(services.Settings, null);
    UiScale.Set(1.2);
    vm.OpenDiscover(services.InstanceStore.All.FirstOrDefault());
    Pump(6000);

    static string Stats(List<double> v)
    {
        var s = v.OrderBy(x => x).ToList();
        return $"mean {v.Average(),6:F1}  p50 {s[s.Count / 2],6:F1}  p95 {s[(int)(s.Count * 0.95)],6:F1}  max {s[^1],6:F1}";
    }

    // A still frame (mostly the capture's own overhead) versus a page that has nothing on it.
    void RenderCost(string label)
    {
        Pump(500);
        var times = new List<double>();
        for (var i = 0; i < 25; i++)
        {
            var w = System.Diagnostics.Stopwatch.StartNew();
            window.CaptureRenderedFrame()?.Dispose();
            times.Add(w.Elapsed.TotalMilliseconds);
        }
        Console.WriteLine($"{label,-28} still frame: {Stats(times.Skip(5).ToList())}");
    }
    RenderCost("discover");
    var discoverPage = vm.CurrentPage;
    vm.OpenPage(new BlankPage());
    RenderCost("empty page");
    vm.OpenPage(discoverPage);
    Pump(2000);

    // Scrolling: every step moves the whole list, so all of it is drawn again.
    var scroller = window.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.FindAncestorOfType<ListBox>()?.Name == "ResultsList");
    for (var pass = 0; pass < 2; pass++)
    {
        scroller.Offset = default;
        Pump(400);
        var layout = new List<double>();
        var render = new List<double>();
        var watch = new System.Diagnostics.Stopwatch();
        for (var i = 0; i < 160; i++)
        {
            scroller.Offset = new Vector(0, i * 14);
            watch.Restart();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            layout.Add(watch.Elapsed.TotalMilliseconds);
            watch.Restart();
            window.CaptureRenderedFrame()?.Dispose();
            render.Add(watch.Elapsed.TotalMilliseconds);
        }
        Console.WriteLine($"{(pass == 0 ? "scrolling" : "scrolling (warm)"),-28} layout: {Stats(layout)}   render: {Stats(render)}");
    }
    window.Close();
    return 0;
}

// ---------------------------------------------------------------- dark
Shot("01-home");

// Recommended for you: what was picked and why, the section itself, and more loading at the end.
var recs = vm.Home.Recommendations;
Pump(9000);
Console.WriteLine($"recommendations: {recs.Items.Count} cards, error: {recs.ErrorText ?? "none"}");
foreach (var card in recs.Items.Take(24))
    Console.WriteLine($"  {card.TypeName,-14} {card.Title,-38} {card.Recommendation.Score,6:F3}  {card.Reason}{(card.HasFit ? "  [" + card.FitTip + "]" : "")}");
foreach (var card in recs.Items.Take(12).Where(c => c.Reason.StartsWith("Because")))
{
    Console.WriteLine($"  why {card.Title}: " + string.Join("; ", recs.Engine!.Explain(card.Hit.ProjectId).Take(3)
        .Select(x => $"{x.Seed} sim {x.Similarity:F2} base {x.Baseline:F2} w {x.Weight:F2}")));
}
var modulesHomeScroller = window.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault(s => s.Name == "HomeScroller");
var recList = window.GetVisualDescendants().OfType<ItemsControl>().FirstOrDefault(c => c.Name == "RecommendationList");
if (modulesHomeScroller is not null && recList?.Parent is Visual section)
{
    var top = section.TranslatePoint(default, modulesHomeScroller.Content as Visual ?? modulesHomeScroller) ?? default;
    modulesHomeScroller.Offset = new Vector(0, Math.Max(0, top.Y - 120));
    Shot("01b-home-recommendations", 2500);
    var before = recs.Items.Count;
    modulesHomeScroller.Offset = new Vector(0, modulesHomeScroller.Extent.Height);
    Shot("01c-home-recommendations-loading-more", 400);
    Pump(4000);
    Console.WriteLine($"recommendations infinite scroll: {before} -> {recs.Items.Count} cards");
    modulesHomeScroller.Offset = new Vector(0, modulesHomeScroller.Extent.Height);
    Shot("01d-home-recommendations-end", 1500);
    modulesHomeScroller.Offset = default;
}
// Installing straight from Home: the first mod card that suits an instance.
if (recs.Items.FirstOrDefault(c => c.Hit.Type == ContentType.Mod && c.Recommendation.FitsInstance is not null) is { } installable)
{
    var job = installable.InstallCommand.ExecuteAsync(null);
    Pump(300);
    Console.WriteLine($"home install: '{installable.Title}' installing={installable.IsInstalling}");
    var until = DateTime.UtcNow.AddSeconds(60);
    while (!job.IsCompleted && DateTime.UtcNow < until) Pump(200);
    Console.WriteLine($"home install: '{installable.Title}' -> installed={installable.IsInstalled} ({installable.InstallTip})");
}
// A recommended modpack's page.
if (recs.Items.FirstOrDefault(c => c.Hit.Type == ContentType.Modpack) is { } modpack)
{
    modpack.OpenCommand.Execute(null);
    Shot("01e-modpack-page", 5000);
    vm.OpenHome();
    Pump(300);
}
vm.OpenLibrary();
Shot("02-library");

var first = services.InstanceStore.All.FirstOrDefault();
if (first is not null)
{
    first.AppendLog("[12:00:01] [main/INFO]: Loading Minecraft 1.21.1 with Fabric Loader 0.16.10");
    first.AppendLog("[12:00:03] [main/WARN]: Mod 'example' uses a deprecated API", Modal.Core.Launch.LogLevel.Warn);
    first.AppendLog("[12:00:05] [Render thread/INFO]: Backend library: LWJGL version 3.3.3", Modal.Core.Launch.LogLevel.Info);
    first.AppendLog("[12:00:06] [Render thread/ERROR]: Failed to load texture: missing.png", Modal.Core.Launch.LogLevel.Error);

    vm.OpenInstance(first);
    Shot("03a-instance-warmup", 150);
    Shot("03-instance-content");
    vm.OpenInstance(first, InstanceTab.Logs);
    Shot("04-instance-logs");
    vm.OpenInstance(first, InstanceTab.Settings);
    Shot("05-instance-settings");

    first.State = InstanceState.Preparing;
    first.Report(new Modal.Core.Launch.LaunchProgress("Downloading assets", 0.42, "1,632 of 3,888 files"));
    vm.OpenHome();
    Shot("06-home-preparing");
    first.State = InstanceState.Idle;
}

vm.OpenDiscover(first);
Shot("07-discover-modrinth", 5000);

// Smooth scrolling: one wheel notch glides over several frames instead of jumping.
Modal.UI.Controls.SmoothScroll.IsEnabled = true;
if (window.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault(s => s.FindAncestorOfType<ListBox>()?.Name == "ResultsList") is { } glide)
{
    glide.Offset = default;
    Pump(200);
    var at = glide.TranslatePoint(new Point(glide.Bounds.Width / 2, glide.Bounds.Height / 2), window) ?? new Point(600, 500);
    window.MouseMove(at);
    var steps = new List<double>();
    EventHandler<ScrollChangedEventArgs> record = (_, _) => steps.Add(Math.Round(glide.Offset.Y, 1));
    glide.ScrollChanged += record;
    window.MouseWheel(at, new Vector(0, -1));
    Pump(500);
    glide.ScrollChanged -= record;
    Console.WriteLine($"smooth scroll, one notch in {steps.Count} steps: " + string.Join(" → ", steps));
    window.MouseWheel(at, new Vector(0, -1));
    window.MouseWheel(at, new Vector(0, -1));
    Pump(600);
    Console.WriteLine($"smooth scroll, two more notches: {glide.Offset.Y:F1}");

    // Middle click: a click starts scrolling towards the pointer, the next click stops it.
    var startOffset = glide.Offset.Y;
    window.MouseMove(at);
    window.MouseDown(at, Avalonia.Input.MouseButton.Middle);
    window.MouseUp(at, Avalonia.Input.MouseButton.Middle);
    window.MouseMove(at + new Vector(0, 160));
    Shot("07a2-discover-middle-click-scrolling", 600);
    var midOffset = glide.Offset.Y;
    window.MouseDown(at + new Vector(0, 160), Avalonia.Input.MouseButton.Left);
    window.MouseUp(at + new Vector(0, 160), Avalonia.Input.MouseButton.Left);
    Pump(300);
    var stoppedAt = glide.Offset.Y;
    Pump(300);
    Console.WriteLine($"middle-click scroll: {startOffset:F0} -> {midOffset:F0} in 0.6 s; stopped at {stoppedAt:F0}, still {glide.Offset.Y:F0}");
    glide.Offset = default;
    Pump(200);
}
Modal.UI.Controls.SmoothScroll.IsEnabled = false;

// Infinite scroll: scrolling to the end loads the next page by itself.
var loadedBefore = vm.Discover.Results.Count;
if (window.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault(s => s.FindAncestorOfType<ListBox>()?.Name == "ResultsList") is { } resultsScroller)
{
    resultsScroller.Offset = new Vector(0, resultsScroller.Extent.Height);
    Shot("07a-discover-scrolled-end", 300);
    Pump(5000);
    Console.WriteLine($"infinite scroll: {loadedBefore} -> {vm.Discover.Results.Count} results");
    resultsScroller.Offset = default;
}
else
{
    Console.WriteLine("infinite scroll: results scroller not found");
}

// A Modrinth creator's profile.
vm.OpenCreator("Fuzs");
Shot("07w-creator-skeleton", 200);
Shot("07x-creator", 5000);
if (vm.CurrentPage is CreatorViewModel creatorPage) creatorPage.BackCommand.Execute(null);
Pump(300);

// A project page: description, versions, a narrow window, then a project with a gallery and the image viewer.
var projects = vm.Discover.Results.OfType<ModResultViewModel>().Take(6).ToList();
if (projects.Count > 0)
{
    projects[0].OpenCommand.Execute(null);
    Shot("07p-project-description", 5000);
    if (vm.CurrentPage is ProjectDetailViewModel liking)
    {
        liking.ToggleLikeCommand.Execute(null);
        Shot("07p1-project-liked", 400);
        Console.WriteLine($"like: {liking.IsLiked}, saved: {services.Taste.IsLiked(liking.Hit.ProjectId)}");
    }
    // Hovering a creator in the side column.
    if (window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Classes.Contains("member")) is { } member)
    {
        member.BringIntoView();
        Pump(400);
        var over = member.TranslatePoint(new Point(member.Bounds.Width / 2, member.Bounds.Height / 2), window) ?? default;
        window.MouseMove(over);
        Shot("07p2-project-creator-hover", 500);
        window.MouseMove(new Point(5, 5));
    }
    if (vm.CurrentPage is ProjectDetailViewModel page)
    {
        page.SelectedTab = "Versions";
        Shot("07q-project-versions", 4000);
        // Filter by a Minecraft version chip, search the changelogs, then open a version.
        page.OnlyCompatible = false;
        if (page.GameVersionChips.Count > 2) page.GameVersionChips[2].ToggleCommand.Execute(null);
        Shot("07q1-project-versions-filtered", 1500);
        page.ClearFiltersCommand.Execute(null);
        page.VersionSearch = "fix";
        Shot("07q2-project-versions-search", 1500);
        page.VersionSearch = "";
        Pump(600);
        if (page.Versions.Count > 0)
        {
            page.Versions[0].OpenCommand.Execute(null);
            Shot("07q3-project-version", 3000);
            page.CloseVersionCommand.Execute(null);
        }
        page.SelectedTab = "Description";
        window.Width = 900;
        Shot("07r-project-narrow", 800);
        window.Width = 1200;
        page.BackCommand.Execute(null);
        Pump(300);
    }
    foreach (var candidate in projects.Skip(1))
    {
        candidate.OpenCommand.Execute(null);
        Pump(4000);
        if (vm.CurrentPage is not ProjectDetailViewModel withImages) continue;
        if (withImages.HasGallery)
        {
            withImages.SelectedTab = "Gallery";
            Shot("07s-project-gallery", 3000);
            withImages.OpenImageCommand.Execute(withImages.Gallery[0]);
            Shot("07t-project-viewer", 3000);
            // Click the middle of the picture: it zooms in there.
            window.MouseDown(new Point(600, 380), Avalonia.Input.MouseButton.Left);
            window.MouseUp(new Point(600, 380), Avalonia.Input.MouseButton.Left);
            Shot("07u-project-viewer-zoomed", 800);
            services.Lightbox.CloseCommand.Execute(null);
            withImages.BackCommand.Execute(null);
            Pump(300);
            break;
        }
        withImages.BackCommand.Execute(null);
        Pump(300);
    }
}
// A description with an embedded video (Create's).
var create = Task.Run(() => services.Modrinth.GetProjectsAsync(new[] { "create" })).GetAwaiter().GetResult().FirstOrDefault();
if (create is not null)
{
    vm.Discover.OpenProject(create);
    Pump(5000);
    window.GetVisualDescendants().OfType<Modal.Controls.VideoEmbed>().FirstOrDefault()?.BringIntoView();
    Shot("07v-project-video", 2500);
    if (vm.CurrentPage is ProjectDetailViewModel createPage) createPage.BackCommand.Execute(null);
}

// The instance picker, open.
vm.OpenDiscover(first);
Pump(1500);
if (window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "TargetButton") is { Flyout: { } targetMenu } targetButton)
{
    targetMenu.ShowAt(targetButton);
    Shot("07j-discover-instance-picker", 600);
    targetMenu.Hide();
}
// Modpacks: a tab of their own (no instance to pick: each becomes one).
vm.Discover.SelectedCategory = vm.Discover.Categories.First(c => c.Type == ContentType.Modpack);
Shot("07k-discover-modpacks", 5000);

// Several installs at once into one instance, sharing a dependency (Fabric API), then a whole modpack.
var meadows = services.InstanceStore.All.First(i => i.Name == "Quilted Meadows");
var installs = new[] { "mOgUt4GM", "1IjD5062", "yBW8D80W" } // Mod Menu, Continuity, LambDynamicLights
    .Select(id => Task.Run(() => services.ModInstaller.InstallAsync(ModSource.Modrinth, id, meadows.Model, ContentType.Mod, null, null, CancellationToken.None)))
    .ToList();
try
{
    Task.WhenAll(installs).GetAwaiter().GetResult();
}
catch (Exception ex)
{
    Console.WriteLine("parallel installs failed: " + ex.Message);
}
var recorded = ModInstaller.LoadIndex(meadows.Model);
Console.WriteLine($"parallel installs: {installs.Count(t => t.IsCompletedSuccessfully)} of {installs.Count} ok; mods.json has {recorded.Count} records: "
                  + string.Join(", ", recorded.Values.Select(r => r.Title))
                  + $"; jars on disk: {Directory.GetFiles(meadows.Model.ModsDirectory, "*.jar").Length}");

var pack = vm.Discover.Results.OfType<ModResultViewModel>().FirstOrDefault(r => r.Hit.Slug == "fabulously-optimized")
           ?? Task.Run(() => services.Modrinth.GetProjectsAsync(new[] { "fabulously-optimized" })).GetAwaiter().GetResult()
               .Select(h => new ModResultViewModel(vm.Discover, h, false)).FirstOrDefault();
if (pack is not null)
{
    var watch = System.Diagnostics.Stopwatch.StartNew();
    var job = pack.InstallCommand.ExecuteAsync(null);
    Pump(2500);
    vm.OpenLibrary();
    Shot("07l-modpack-installing", 1500);
    while (!job.IsCompleted && watch.Elapsed < TimeSpan.FromMinutes(4)) Pump(250);
    var made = services.InstanceStore.All.FirstOrDefault(i => i.Model.Config.ModpackProjectId == pack.Hit.ProjectId);
    Console.WriteLine(made is null
        ? "modpack install: no instance"
        : $"modpack install: '{made.Name}' {made.Subtitle} in {watch.Elapsed.TotalSeconds:F0}s, {Directory.GetFiles(made.Model.ModsDirectory, "*.jar").Length} jars, "
          + $"{ModInstaller.LoadIndex(made.Model).Count} records, config folder: {Directory.Exists(Path.Combine(made.Model.GameDirectory, "config"))}, state {made.State}, "
          + $"picture: {made.HasIconImage} ({made.Model.Config.IconFile})");
    Shot("07m-modpack-installed", 800);
}
vm.OpenDiscover(first);
vm.Discover.SelectedCategory = vm.Discover.Categories[0];
Pump(3000);

// Descriptions: a Markdown dropdown (closed, opening, open), selectable text and links.
{
    const string sample = "Intro paragraph with a [link](https://modrinth.com) and **bold** text.\n\n" +
        "<details>\n<summary>What's inside</summary>\n## A heading\n- **Bold** item\n- Item with `code`\n\n> A quote\n\n" +
        "| Mod | Version |\n|---|---|\n| Sodium | 0.6 |\n</details>\n\nAfter the dropdown.";
    var html = new Modal.Controls.HtmlView { Markdown = sample, Margin = new Thickness(24) };
    var test = new Window { Width = 760, Height = 620, Content = new ScrollViewer { Content = html } };
    test.Show();
    void TestShot(string name, int ms)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        do { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Thread.Sleep(15); } while (DateTime.UtcNow < end);
        test.CaptureRenderedFrame()?.Save(Path.Combine(output, name + ".png"));
    }
    TestShot("30a-markdown-dropdown-closed", 400);
    var dropdown = test.GetVisualDescendants().OfType<Modal.Controls.Collapsible>().FirstOrDefault();
    Modal.Controls.Collapsible.Animate = true;
    var closedHeight = dropdown?.Bounds.Height ?? 0;
    dropdown?.Toggle();
    // The height over time while it opens (should ease out over about a third of a second).
    var heights = new List<string>();
    var clock = System.Diagnostics.Stopwatch.StartNew();
    while (clock.ElapsedMilliseconds < 450)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        test.UpdateLayout();
        heights.Add($"{clock.ElapsedMilliseconds}ms:{dropdown?.Bounds.Height:F0}");
        Thread.Sleep(30);
    }
    Console.WriteLine($"dropdown opening, closed {closedHeight:F0}px: " + string.Join("  ", heights));
    TestShot("30c-markdown-dropdown-open", 300);
    dropdown?.Toggle();
    TestShot("30b-markdown-dropdown-closing", 120);
    TestShot("30e-markdown-dropdown-closed-again", 400);
    dropdown?.Toggle();
    TestShot("30c-markdown-dropdown-open", 500);
    // Drag from the start of the first paragraph to the end of the last: everything in between is selected.
    var blocks = test.GetVisualDescendants().OfType<Modal.Controls.RichTextBlock>().ToList();
    var firstBlock = blocks.First();
    var lastBlock = blocks.Last();
    var from = firstBlock.TranslatePoint(new Point(0, firstBlock.Bounds.Height / 2), test) ?? default;
    var to = lastBlock.TranslatePoint(new Point(lastBlock.Bounds.Width - 2, lastBlock.Bounds.Height / 2), test) ?? default;
    test.MouseMove(from);
    test.MouseDown(from, Avalonia.Input.MouseButton.Left);
    test.MouseMove(new Point((from.X + to.X) / 2, (from.Y + to.Y) / 2));
    test.MouseMove(to);
    test.MouseUp(to, Avalonia.Input.MouseButton.Left);
    var selectedBlocks = blocks.Count(b => b.SelectionStart != b.SelectionEnd);
    var selected = string.Join(" | ", blocks.Where(b => b.SelectionStart != b.SelectionEnd).Select(b => b.SelectedText));
    Console.WriteLine($"drag selection: {selectedBlocks} of {blocks.Count} blocks: {selected}");
    Console.WriteLine($"dropdown found: {dropdown is not null}; link opener set: {Modal.Controls.RichTextBlock.OpenLink is not null}");
    TestShot("30d-markdown-selected", 200);
    test.Close();
}

vm.Discover.SelectedSource = "CurseForge";
Shot("08-discover-curseforge-key");
vm.Discover.SelectedSource = "Modrinth";

// Browsing without an instance, skeletons while loading, other content types, servers.
vm.OpenDiscover(null, ContentType.ResourcePack);
Shot("07b-discover-browse-resourcepacks", 4000);
vm.OpenDiscover(null, ContentType.Shader);
Shot("07c-discover-skeleton", 30);
Shot("07d-discover-shaders", 4000);
vm.OpenDiscover(first, ContentType.World);
Shot("07e-discover-worlds-key");
vm.Discover.SelectedCategory = vm.Discover.Categories[^1];
Shot("07f-servers-loading", 30);
Shot("07g-servers", 7000);
_ = InstallTargetViewModel.ForInstallAsync(services, "Terralith", ContentType.DataPack, first);
Shot("07h-dialog-install-target");
services.Dialogs.Current?.Dismiss();
Pump(300);
_ = InstallTargetViewModel.ForInstallAsync(services, "Faithful 32x", ContentType.ResourcePack, null);
Shot("07i-dialog-install-browsing");
services.Dialogs.Current?.Dismiss();
Pump(300);

if (first is not null)
{
    vm.OpenInstance(first);
    if (vm.CurrentPage is InstanceDetailViewModel detail)
    {
        detail.SelectedKind = detail.ContentKinds.First(k => k.Type == ContentType.World);
        Shot("05b-instance-worlds", 800);
        detail.SelectedKind = detail.ContentKinds.First(k => k.Type == ContentType.ResourcePack);
        Shot("05c-instance-resourcepacks", 800);
        detail.SelectedKind = detail.ContentKinds[0];
        detail.SelectTab(InstanceTab.Settings);
        detail.EditName = "Survival Plus+";
        Shot("05d-instance-settings-saved", 900);
    }
}

vm.OpenHome();
if (window.FindControl<Button>("AccountButton") is { Flyout: { } accountMenu } accountButton)
{
    accountMenu.ShowAt(accountButton);
    Shot("09-account-menu");
    accountMenu.Hide();
}
vm.OpenSettings();
Shot("10-settings");

// Interface size: the window content and its popups scale together.
UiScale.Initialize(services.Settings, null);
UiScale.Set(1.3);
Shot("10b-settings-130");
services.Dialogs.Current?.Dismiss(); // Settings is a pop-up
Pump(400);
vm.OpenHome();
if (window.FindControl<Button>("AccountButton") is { Flyout: { } zoomedMenu } zoomedButton)
{
    zoomedMenu.ShowAt(zoomedButton);
    Shot("10c-account-menu-130");
    zoomedMenu.Hide();
}
UiScale.Set(null);

// Skins: a generated starter skin, a slim one, and a real player's skin when online.
using (var classic = SkinDocument.CreateStarter(SkinModel.Classic))
    services.Skins.Add(classic.ToPng(), "Modal Blue", SkinModel.Classic);
using (var slim = SkinDocument.CreateStarter(SkinModel.Slim))
    services.Skins.Add(slim.ToPng(), "Slim starter", SkinModel.Slim);
try
{
    var jeb = Task.Run(() => SkinService.GetPlayerSkinAsync("jeb_", CancellationToken.None)).GetAwaiter().GetResult();
    if (jeb is not null) services.Skins.Add(jeb.Png, jeb.Name, jeb.Model);
}
catch (Exception ex)
{
    Console.WriteLine("player skin skipped: " + ex.Message);
}
vm.OpenSkins();
Shot("16-skins", 800);
vm.Skins.TurnAroundCommand.Execute(null);
Shot("17-skins-back");
vm.Skins.TurnAroundCommand.Execute(null);

var editEntry = services.Skins.Entries.Last();
var editor = SkinEditorViewModel.ForEntry(services, editEntry);
vm.OpenPage(editor);
Shot("18-skin-editor", 800);

// Paint a dab in the middle of the figure (the chest), then show a tool's right-click options, ⋯, and a panel.
editor.Color = Avalonia.Media.Color.Parse("#E5484D");
editor.BrushSize = 2;
var painter = window.GetVisualDescendants().OfType<Modal.Controls.SkinPainter3D>().First();
var middle = painter.TranslatePoint(new Point(painter.Bounds.Width / 2, painter.Bounds.Height * 0.42), window) ?? default;
window.MouseMove(middle);
window.MouseDown(middle, Avalonia.Input.MouseButton.Left);
window.MouseUp(middle, Avalonia.Input.MouseButton.Left);
Shot("18a-skin-editor-painted", 400);
Console.WriteLine($"skin editor: dirty={editor.IsDirty} undo={editor.CanUndo} hover='{editor.HoverText}'");

var editorButtons = window.GetVisualDescendants().OfType<Button>().ToList();
if (editorButtons.FirstOrDefault(b => b.ContextFlyout is not null) is { ContextFlyout: { } toolMenu } pencil)
{
    toolMenu.ShowAt(pencil);
    Shot("18b-skin-editor-tool-options", 600);
    toolMenu.Hide();
}
if (editorButtons.FirstOrDefault(b => b.Name == "MoreButton") is { Flyout: { } moreMenu } more)
{
    moreMenu.ShowAt(more);
    Shot("18c-skin-editor-menu", 600);
    moreMenu.Hide();
}
editor.ShowSkinSettingsCommand.Execute(null);
Shot("18d-skin-editor-skin-panel", 600);
editor.ShowToolSettingsCommand.Execute(null);
Shot("18e-skin-editor-tools-panel", 600);
editor.ClosePanelCommand.Execute(null);

// Drag the toolbar by its grip down to the bottom-left (it stays inside the editor).
if (window.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Name == "Grip") is { } grip)
{
    var from = grip.TranslatePoint(new Point(grip.Bounds.Width / 2, grip.Bounds.Height / 2), window) ?? default;
    window.MouseMove(from);
    window.MouseDown(from, Avalonia.Input.MouseButton.Left);
    Pump(50);
    window.MouseMove(from + new Vector(-120, 300));
    Pump(50);
    window.MouseMove(from + new Vector(-900, 2000)); // past the edge: clamped
    window.MouseUp(from + new Vector(-900, 2000), Avalonia.Input.MouseButton.Left);
    Shot("18f-skin-editor-toolbar-moved", 400);
}
editor.Document.Undo();
editor.IsDirty = false;

_ = ImportSkinViewModel.ShowAsync(services);
Shot("19-dialog-import-skin");
services.Dialogs.Current?.Dismiss();
Pump(300);

// Dialogs
_ = NewInstanceViewModel.ShowAsync(services);
Shot("11-dialog-new-instance", 3500);
services.Dialogs.Current?.Dismiss();
Pump(300);

_ = LoginViewModel.ShowAsync(services);
Shot("13-dialog-login");
services.Dialogs.Current?.Dismiss();
Pump(300);

_ = ConfirmViewModel.ShowAsync(services, "Delete Survival Plus?",
    "This permanently deletes the instance, including its worlds, mods and settings. This can't be undone.", "Delete instance", danger: true);
Shot("14-dialog-confirm");
services.Dialogs.Current?.Dismiss();
Pump(300);

services.Toasts.Success("Installed Sodium", "Plus 1 required dependency.");
services.Toasts.Error("Couldn't start Create Factory", "Check your internet connection and try again.", "View logs", () => { });
vm.OpenHome();
Shot("15-home-toasts");

// ---------------------------------------------------------------- light
Theme(ThemePreference.Light);
Shot("21-light-home");
if (window.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault(s => s.Name == "HomeScroller") is { } lightHome
    && window.GetVisualDescendants().OfType<ItemsControl>().FirstOrDefault(c => c.Name == "RecommendationList")?.Parent is Visual lightSection)
{
    var top = lightSection.TranslatePoint(default, lightHome.Content as Visual ?? lightHome) ?? default;
    lightHome.Offset = new Vector(0, Math.Max(0, top.Y - 120));
    Shot("21b-light-home-recommendations", 1500);
    lightHome.Offset = default;
}
vm.OpenLibrary();
Shot("22-light-library");
if (first is not null)
{
    vm.OpenInstance(first);
    Shot("23-light-instance");
}
vm.OpenDiscover(first);
Shot("24-light-discover", 2500);
vm.OpenSettings();
Shot("25-light-settings");
services.Dialogs.Current?.Dismiss();
Pump(400);
vm.OpenSkins();
Shot("27-light-skins", 800);
vm.OpenPage(SkinEditorViewModel.ForNew(services, SkinModel.Classic));
Shot("28-light-skin-editor", 800);
_ = NewInstanceViewModel.ShowAsync(services);
Shot("26-light-dialog-new-instance", 2500);
services.Dialogs.Current?.Dismiss();
Pump(300);

window.Close();
try { Directory.Delete(sandbox, true); } catch { /* best effort */ }
return 0;

static void Seed(string root, bool withInstances)
{
    var paths = new ModalPaths(root);
    paths.EnsureCreated();
    ModalJson.WriteFile(paths.SettingsFile, new LauncherSettings { ReduceMotion = true, MemoryMb = 4096 });
    if (!withInstances) return;

    var manager = new InstanceManager(paths);
    void Make(string name, string mc, LoaderType loader, string? lv, int hoursAgo, long playMinutes, string? icon = null)
    {
        var i = manager.Create(name, mc, loader, lv, icon);
        i.Config.LastPlayed = hoursAgo < 0 ? null : DateTimeOffset.Now.AddHours(-hoursAgo);
        i.Config.PlaytimeSeconds = playMinutes * 60;
        manager.Save(i);
    }

    Make("Quilted Meadows", "1.21.1", LoaderType.Quilt, "0.30.1", 400, 30);
    Make("Classic Adventure", "1.12.2", LoaderType.Forge, "14.23.5.2859", 120, 1200, "Swords");
    Make("Vanilla 26.3", "26.3", LoaderType.Vanilla, null, 26, 95, "Mountain");
    Make("Create Factory", "1.21.1", LoaderType.NeoForge, "21.1.257", 5, 860, "Anvil");
    Make("Survival Plus", "1.21.1", LoaderType.Fabric, "0.19.5", 1, 2280, "Trees");
    // `--many`: a longer list, enough to fill Home's recent instances and more
    if (Environment.GetCommandLineArgs().Contains("--many"))
        foreach (var (name, hours) in new[] { ("Skyblock", 30), ("Better Minecraft", 50), ("Pixelmon", 70), ("RLCraft", 90), ("All the Mods 10", 200) })
            Make(name, "1.21.1", LoaderType.Fabric, "0.19.5", hours, 60);

    // A couple of worlds and a resource pack so the Content sub-tabs have something to show.
    var survival = manager.LoadAll().First(i => i.Config.Name == "Survival Plus");
    foreach (var world in new[] { "My Survival World", "Creative Builds" })
    {
        var dir = Path.Combine(survival.SavesDirectory, world);
        Directory.CreateDirectory(Path.Combine(dir, "datapacks"));
        File.WriteAllBytes(Path.Combine(dir, "level.dat"), new byte[] { 0 });
    }
    File.WriteAllBytes(Path.Combine(survival.SavesDirectory, "My Survival World", "datapacks", "terralith.zip"), new byte[] { 0 });
    var packs = Path.Combine(survival.GameDirectory, "resourcepacks");
    Directory.CreateDirectory(packs);
    File.WriteAllBytes(Path.Combine(packs, "Faithful 32x - 1.21.zip"), new byte[2048]);

    // Mods installed through Modal (what recommendations learn from), and a little history: a search and a look.
    void Install(Instance instance, string file, string projectId, string title, int daysAgo)
    {
        Directory.CreateDirectory(instance.ModsDirectory);
        File.WriteAllBytes(Path.Combine(instance.ModsDirectory, file), new byte[] { 0 });
        var index = ModInstaller.LoadIndex(instance);
        index[file] = new ModRecord { Source = ModSource.Modrinth, ProjectId = projectId, Title = title, InstalledAt = DateTimeOffset.Now.AddDays(-daysAgo) };
        ModInstaller.SaveIndex(instance, index);
    }
    Install(survival, "sodium.jar", "AANobbMI", "Sodium", 20);
    Install(survival, "lithium.jar", "gvQqBUqZ", "Lithium", 20);
    Install(survival, "iris.jar", "YL57xq9U", "Iris Shaders", 12);
    Install(survival, "fabric-api.jar", "P7dR8mSH", "Fabric API", 20);
    Install(survival, "modmenu.jar", "mOgUt4GM", "Mod Menu", 6);
    var factory = manager.LoadAll().First(i => i.Config.Name == "Create Factory");
    Install(factory, "create.jar", "LNytGWDc", "Create", 3);

    var taste = new Modal.Core.Recommendations.TasteProfile();
    taste.Add(new Modal.Core.Recommendations.TasteEvent
    {
        Signal = Modal.Core.Recommendations.TasteSignal.Search, At = DateTimeOffset.Now.AddDays(-1), Text = "farming",
    });
    taste.Add(new Modal.Core.Recommendations.TasteEvent
    {
        Signal = Modal.Core.Recommendations.TasteSignal.View, At = DateTimeOffset.Now.AddDays(-1), ProjectId = "R2OftAxM",
        Type = ContentType.Mod, Title = "Farmer's Delight", Author = "vectorwing", Categories = new() { "food", "decoration" },
        Text = "A cozy expansion to farming and cooking in Minecraft.",
    });
    taste.Save(Path.Combine(root, "recommendations.json"));
}

/// <summary>
/// For `--site-hero` and `--site-story`: sample instances (the public-domain modpacks marked "instance" in
/// free-content.json, with their own icons, and two with built-in icons) with nothing installed, so no recommendation
/// reason names a real project; for the story, without the pack it installs. A recommendation pool holding only the
/// website's public-domain projects, cached as if just fetched, with their icons already in the image cache. And a
/// signed-in account (no real tokens) wearing the skin editor's starter skin, so Play is offered.
/// </summary>
static void SeedSiteHero(string root, string freeContentFile, bool story)
{
    var paths = new ModalPaths(root);
    paths.EnsureCreated();
    ModalJson.WriteFile(paths.SettingsFile, new LauncherSettings { ReduceMotion = true, MemoryMb = 4096 });
    File.WriteAllText(paths.AccountsFile, $$"""
        { "activeUuid": "11111111111111111111111111111111",
          "accounts": [
            { "uuid": "11111111111111111111111111111111", "username": "Alex", "xuid": "0",
              "skinUrl": "https://{{FakeModrinth.SkinHost}}/starter.png", "skinVariant": "classic" } ] }
        """);

    var website = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(freeContentFile)))!;
    using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(freeContentFile));
    var storyPack = doc.RootElement.GetProperty("storyPack").GetString();

    var manager = new InstanceManager(paths);
    Instance Make(string name, string mc, LoaderType loader, string? lv, int hoursAgo, long playMinutes, string? icon)
    {
        var i = manager.Create(name, mc, loader, lv, icon);
        i.Config.LastPlayed = DateTimeOffset.Now.AddHours(-hoursAgo);
        i.Config.PlaytimeSeconds = playMinutes * 60;
        manager.Save(i);
        return i;
    }

    // The public-domain modpacks as installed instances with their own icons, the most recently played first (so the
    // first is the one Home features), then two of Modal's own to fill the Recent row.
    var played = new[] { (Hours: 1, Minutes: 2280L), (Hours: 5, Minutes: 860L), (Hours: 26, Minutes: 95L) };
    var index = 0;
    var installed = new HashSet<string>();
    foreach (var pack in doc.RootElement.GetProperty("modpacks").EnumerateArray())
    {
        var id = pack.GetProperty("id").GetString()!;
        if (!pack.GetProperty("instance").GetBoolean() || (story && id == storyPack)) continue;
        installed.Add(id);
        var (hours, minutes) = played[Math.Min(index++, played.Length - 1)];
        var instance = Make(pack.GetProperty("title").GetString()!, pack.GetProperty("gameVersion").GetString()!, LoaderType.Fabric,
            pack.GetProperty("loaderVersion").GetString(), hours, minutes, "Package");
        instance.SetIconImage(File.ReadAllBytes(Path.Combine(website, pack.GetProperty("icon").GetString()!)), ".png");
        instance.Config.ModpackProjectId = id;
        manager.Save(instance);
    }
    Make("Vanilla 26.3", "26.3", LoaderType.Vanilla, null, 120, 300, "Mountain");
    Make("Create Factory", "1.21.1", LoaderType.NeoForge, "21.1.257", 300, 860, "Anvil");

    // The website's public-domain projects as the recommendation pool's cached first round.
    var images = Path.Combine(paths.Cache, "images");
    Directory.CreateDirectory(images);
    var projects = new List<BrowsedProject>();
    // The packs already installed above aren't recommended again.
    var seen = installed;
    foreach (var list in new[] { "discover", "recommended" })
    foreach (var p in doc.RootElement.GetProperty(list).EnumerateArray())
    {
        if (!seen.Add(p.GetProperty("id").GetString()!)) continue;
        string S(string name) => p.TryGetProperty(name, out var v) ? v.GetString() ?? "" : "";
        var type = S("type") switch { "modpack" => ContentType.Modpack, "resourcepack" => ContentType.ResourcePack, _ => ContentType.Mod };
        var categories = p.GetProperty("categories").EnumerateArray().Select(c => c.GetString()!).ToList();
        var iconUrl = S("iconSource");
        // The launcher's image cache keys pictures by the SHA-1 of their address (ImageCache.FileFor).
        File.Copy(Path.Combine(website, S("icon")), Path.Combine(images, Hashing.Sha1(iconUrl)), overwrite: true);
        int? color = S("tint") is { Length: 7 } tint ? Convert.ToInt32(tint[1..], 16) : null;
        var hit = new ModSearchHit(ModSource.Modrinth, S("id"), S("id").ToLowerInvariant(), S("title"), S("description"), S("author"),
            iconUrl, p.TryGetProperty("downloads", out var d) ? d.GetInt64() : 1000, DateTimeOffset.UtcNow.AddDays(-20),
            categories.Where(c => c is not ("fabric" or "forge" or "neoforge" or "quilt")).ToList(), S("page"), type);
        projects.Add(new BrowsedProject(hit, p.TryGetProperty("followers", out var f) ? f.GetInt64() : 0, categories, new[] { "1.20.6", "1.21.1", "1.21.11", "26.3" }, DateTimeOffset.UtcNow.AddYears(-1),
            "required", color, Banner: null));
    }
    var pool = new { FetchedAt = DateTimeOffset.UtcNow, Rounds = 1, Projects = projects };
    File.WriteAllText(Path.Combine(paths.Cache, "recommendation-pool-v2.json"),
        System.Text.Json.JsonSerializer.Serialize(pool, new System.Text.Json.JsonSerializerOptions(ModalJson.Options) { WriteIndented = false }));
}

/// <summary>Two signed-in accounts (no real tokens), for the account menu test.</summary>
static void SeedAccounts(string root)
{
    File.WriteAllText(new ModalPaths(root).AccountsFile, """
        { "activeUuid": "11111111111111111111111111111111",
          "accounts": [
            { "uuid": "11111111111111111111111111111111", "username": "Alex", "xuid": "0" },
            { "uuid": "22222222222222222222222222222222", "username": "Steve", "xuid": "0" } ] }
        """);
}

/// <summary>A page with no view (the view locator shows a placeholder): measures the window's own drawing cost.</summary>
sealed class BlankPage : PageViewModel
{
}

/// <summary>A handle on a folder itself, as a picture viewer or File Explorer keeps one: Windows won't rename or delete it.</summary>
static class FolderHold
{
    public static Microsoft.Win32.SafeHandles.SafeFileHandle Open(string folder) =>
        CreateFile(folder, 0x1 /* list */, FileShare.Read | FileShare.Write, IntPtr.Zero, FileMode.Open, 0x02000000 /* a folder */, IntPtr.Zero);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name, uint access, FileShare share, IntPtr security,
        FileMode mode, uint flags, IntPtr template);
}
