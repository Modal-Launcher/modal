using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using Avalonia.Animation;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Controls;
using Modal.Services;
using Modal.UI.Icons;
using Modal.ViewModels.Pages;

namespace Modal.ViewModels;

public sealed partial class NavItem : ObservableObject
{
    private readonly string _ownTitle;

    public NavItem(string key, string title, LucideIconKind icon, PageViewModel page)
    {
        Key = key;
        _ownTitle = title;
        _title = title;
        _icon = icon;
        Page = page;
    }

    /// <summary>Names it in the saved sidebar order (stays the same if the title is reworded).</summary>
    public string Key { get; }

    /// <summary>What the sidebar calls it: its own name, or what a module allowed to has it say instead.</summary>
    [ObservableProperty] private string _title;

    public void Relabel(string? label) => Title = label ?? _ownTitle;

    /// <summary>How many things a module says wait on its page (0: no number shown).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBadge), nameof(BadgeText))]
    private int _badge;

    public bool HasBadge => Badge > 0;
    public string BadgeText => Badge > 99 ? "99+" : Badge.ToString();

    [ObservableProperty] private LucideIconKind _icon;

    /// <summary>A module's own icon, with its own animations, in place of <see cref="Icon"/>.</summary>
    [ObservableProperty] private Modal.UI.Controls.IconDrawing? _drawing;

    /// <summary>Counts up when its module has the icon play its click animation.</summary>
    [ObservableProperty] private int _plays;

    public PageViewModel Page { get; }
}

public sealed partial class MainWindowViewModel : ViewModelBase, INavigator
{
    private readonly AppServices _services;
    private bool _syncingNav;

    // ------------------------------------------------------------ sidebar width

    public const double DefaultSidebarWidth = 236;
    public const double MinSidebarWidth = 200;
    public const double MaxSidebarWidth = 380;

    /// <summary>The compact sidebar: icons only (names show when hovered).</summary>
    public const double CompactSidebarWidth = 72;

    /// <summary>Dragged narrower than this, the sidebar snaps to its compact, icons-only width.</summary>
    private const double CompactBelow = 140;

    /// <summary>The left sidebar's width: dragged by its right edge, remembered.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSidebarCompact))]
    private double _sidebarWidth = DefaultSidebarWidth;

    public bool IsSidebarCompact => SidebarWidth <= CompactSidebarWidth;

    /// <summary>
    /// The width for where the edge was dragged: icons only below <see cref="CompactBelow"/>, otherwise between the
    /// smallest and largest full widths.
    /// </summary>
    public static double SidebarWidthFor(double dragged) =>
        dragged < CompactBelow ? CompactSidebarWidth : Math.Clamp(Math.Round(dragged), MinSidebarWidth, MaxSidebarWidth);

    /// <summary>Remembers the width once a drag ends.</summary>
    public void SaveSidebarWidth()
    {
        _services.Settings.Current.SidebarWidth = Math.Round(SidebarWidth);
        _services.Settings.Save();
    }

    public MainWindowViewModel(AppServices services)
    {
        _services = services;
        Update.ShowNotes = version =>
        {
            if (ReleaseNotes.For(version) is { } notes) _ = services.Dialogs.ShowAsync(new Dialogs.WhatsNewViewModel(notes));
        };
        services.Navigator = this;
        _sidebarWidth = SidebarWidthFor(services.Settings.Current.SidebarWidth);

        Home = new HomeViewModel(services);
        Library = new LibraryViewModel(services);
        Discover = new DiscoverViewModel(services);
        Accounts = new AccountSwitcherViewModel(services);
        Skins = new SkinsViewModel(services);
        Servers = new ServersViewModel(services);
        Screenshots = new ScreenshotsViewModel(services);

        var items = new[]
        {
            new NavItem("home", "Home", LucideIconKind.House, Home),
            new NavItem("instances", "Instances", LucideIconKind.Layers, Library),
            new NavItem("discover", "Discover", LucideIconKind.Compass, Discover),
            new NavItem("skins", "Skins", LucideIconKind.Shirt, Skins),
            new NavItem("screenshots", "Screenshots", LucideIconKind.Images, Screenshots),
            // Your own (hosted) servers; public servers to join are a tab in Discover, so the names say which is which
            new NavItem("servers", "My servers", LucideIconKind.Server, Servers),
        };
        // In the order they were dragged into (pages added since go at the end, in their usual order)
        var order = services.Settings.Current.NavOrder;
        NavItems = new ObservableCollection<NavItem>(items.OrderBy(i => order.IndexOf(i.Key) is var at and >= 0 ? at : order.Count + Array.IndexOf(items, i)));

        _currentPage = Home;
        _selectedNav = NavItems.First(n => n.Page == Home);

        services.Dialogs.CurrentChanged += OnCurrentDialogChanged;
        // While online: an ownership proof for offline accounts, ready for when the internet is gone (AccountStore).
        _ = Task.Run(async () => { try { await services.Accounts.RefreshOwnershipAsync(CancellationToken.None); } catch { /* next start */ } });
        services.Sessions.SandboxedGamesChanged += () => OnPropertyChanged(nameof(IsLockedForSandbox));
        services.Accounts.Changed += () => Dispatcher.UIThread.Post(RefreshAccount);
        services.Settings.Changed += _ => UpdateMotion();
        services.InstanceStore.All.CollectionChanged += OnInstancesChanged;
        foreach (var instance in services.InstanceStore.All) instance.PropertyChanged += OnInstancePropertyChanged;

        RefreshAccount();
        UpdateMotion();
        services.Modules.SurfacesUpdated += SyncModulePages;
        services.Modules.SidebarLabelsChanged += RelabelNav;
        services.Modules.SidebarIconPlayed += key =>
        {
            if (NavItems.FirstOrDefault(n => n.Key == key) is { } item) item.Plays++;
        };
        SyncModulePages();
        Home.OnNavigatedTo(); // the first page is shown without a navigation

        // Right after installing: the welcome tour, once (not in the tour's own working Modal).
        // Its first step is the Terms of Use; after an update they're asked for again, on their own.
        if (!services.IsDemo && !services.Settings.Current.OnboardingDone) StartOnboarding();
        else if (TermsGate.IsClosed(services)) _ = services.Dialogs.ShowAsync(new Dialogs.TermsViewModel(services, asks: true));
    }

    // ------------------------------------------------------------ welcome tour

    /// <summary>The welcome tour, while it's on screen (and fading out).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOnboarding))]
    private OnboardingViewModel? _onboarding;

    public bool HasOnboarding => Onboarding is not null;

    /// <summary>Shown (fading in) or on its way out (fading away, no longer taking clicks).</summary>
    [ObservableProperty] private bool _isOnboardingOpen;

    /// <summary>Opens the welcome tour (first start, or again from Settings › About).</summary>
    public void StartOnboarding()
    {
        if (Onboarding is not null || _services.IsDemo) return;
        if (_services.Dialogs.Current is { } dialog) dialog.Dismiss();
        var tour = new OnboardingViewModel(_services);
        tour.Finished += () => Dispatcher.UIThread.Post(() =>
        {
            IsOnboardingOpen = false;
            // Gone once it's faded out.
            DispatcherTimer.RunOnce(() => { if (ReferenceEquals(Onboarding, tour)) Onboarding = null; }, TimeSpan.FromMilliseconds(450));
            // Where the player chose to start: a new instance, or the modpacks to pick one (once the tour has faded).
            switch (tour.StartWith)
            {
                case OnboardingNext.Modpacks:
                    OpenDiscover(type: Core.Mods.ContentType.Modpack);
                    break;
                case OnboardingNext.FirstInstance when tour.FirstMade is { } first:
                    OpenInstance(first);
                    break;
                case OnboardingNext.Instances:
                    OpenLibrary();
                    break;
                case OnboardingNext.NewInstance:
                    if (!ReferenceEquals(CurrentPage, Home)) OpenHome();
                    DispatcherTimer.RunOnce(() => Home.NewInstanceCommand.Execute(null), TimeSpan.FromMilliseconds(450));
                    break;
                default:
                    if (!ReferenceEquals(CurrentPage, Home)) OpenHome();
                    break;
            }
        });
        Onboarding = tour;
        IsOnboardingOpen = true;
    }

    public HomeViewModel Home { get; }
    public LibraryViewModel Library { get; }
    public DiscoverViewModel Discover { get; }
    /// <summary>The account menu on the sidebar's account chip.</summary>
    public AccountSwitcherViewModel Accounts { get; }
    public SkinsViewModel Skins { get; }
    public ServersViewModel Servers { get; }
    public ScreenshotsViewModel Screenshots { get; }

    /// <summary>The sidebar's pages; drag one up or down to move it (see <see cref="MoveNav"/>).</summary>
    public ObservableCollection<NavItem> NavItems { get; }

    /// <summary>Moves a sidebar page to another place and remembers the order.</summary>
    public void MoveNav(int from, int to)
    {
        if (from == to || from < 0 || to < 0 || from >= NavItems.Count || to >= NavItems.Count) return;
        var selected = SelectedNav;
        _syncingNav = true;
        NavItems.Move(from, to);
        SelectedNav = selected; // moving it can drop the selection; it's still the page that's open
        _syncingNav = false;
        _services.Settings.Current.NavOrder = NavItems.Select(n => n.Key).ToList();
        _services.Settings.Save();
        UsageLog.Note("sidebar", "moved " + NavItems[to].Title + " to place " + (to + 1));
    }

    private readonly Dictionary<string, ModulePageViewModel> _modulePages = new();

    /// <summary>
    /// Modules' pages in the sidebar: there while the module runs and was allowed one, in the place it was dragged to
    /// (new ones at the end), gone when it isn't (back to Home, if it was open).
    /// </summary>
    private void SyncModulePages()
    {
        var wanted = _services.Modules.Items.Where(m => m.HasPage).ToDictionary(m => m.Id);
        foreach (var (id, page) in _modulePages.ToList())
        {
            if (wanted.TryGetValue(id, out var still) && ReferenceEquals(still, page.Module)) continue;
            if (NavItems.FirstOrDefault(n => n.Page == page) is { } item) NavItems.Remove(item);
            if (ReferenceEquals(CurrentPage, page)) OpenHome();
            page.Detach();
            _modulePages.Remove(id);
        }
        var order = _services.Settings.Current.NavOrder;
        foreach (var (id, module) in wanted)
        {
            if (_modulePages.ContainsKey(id)) continue;
            var page = new ModulePageViewModel(_services, module);
            _modulePages[id] = page;
            var (icon, drawing) = page.Look();
            var item = new NavItem("module:" + id, page.Title, icon, page) { Drawing = drawing };
            var at = order.IndexOf(item.Key);
            var index = at < 0 ? NavItems.Count : NavItems.Count(n => order.IndexOf(n.Key) is var o && o >= 0 && o < at);
            NavItems.Insert(Math.Min(index, NavItems.Count), item);
            if (_services.Modules.SidebarLabels.TryGetValue(item.Key, out var label)) item.Relabel(label.Label);
            item.Badge = _services.Modules.SidebarBadges.GetValueOrDefault(item.Key);
        }
    }

    /// <summary>What modules have changed the sidebar's names to (the Settings button isn't theirs to rename).</summary>
    private void RelabelNav()
    {
        foreach (var item in NavItems)
        {
            item.Relabel(_services.Modules.SidebarLabels.TryGetValue(item.Key, out var label) ? label.Label : null);
            item.Badge = _services.Modules.SidebarBadges.GetValueOrDefault(item.Key);
            if (item.Page is ModulePageViewModel page) (item.Icon, item.Drawing) = page.Look();
        }
    }

    /// <summary>What modules have the sidebar say.</summary>
    public ObservableCollection<ModuleSidebarLine> ModuleLines => _services.Modules.SidebarLines;

    /// <summary>Modal updating itself: the card at the bottom of the sidebar, and "Updating Modal" as it restarts.</summary>
    public UpdateStatus Update => UpdateStatus.Current;

    /// <summary>
    /// A sandboxed game is running on an X11 display, which it shares with Modal's window: X11 lets any program click
    /// and type in other windows, so a mod could use Modal to turn the sandbox off or set up its own way out. Modal's
    /// window is locked (everything in it disabled, so faked keys and clicks reach nothing) until the game ends.
    /// </summary>
    public bool IsLockedForSandbox => Modal.Core.Launch.GameSandbox.SharesX11Desktop() && _services.Sessions.SandboxedGameRunning;

    [RelayCommand]
    private void StopSandboxedGame() => _services.Sessions.StopSandboxed();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckForUpdatesCommand))]
    private bool _isCheckingForUpdates;

    /// <summary>
    /// "Check for updates" in the sidebar (blue while there's one). A downloaded one: restart to put it in. Otherwise
    /// it looks now, and says when Modal is up to date; one that's out is offered on the card, never just installed. A copy its package manager updates opens the release page.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanCheckForUpdates))]
    private async Task CheckForUpdatesAsync()
    {
        if (_services.IsDemo)
        {
            _services.Toasts.Success("Modal is up to date", $"You're on version {Core.Net.ModalHttp.ShownVersion}.");
            return;
        }
        if (Update.IsReady)
        {
            Update.RestartNowCommand.Execute(null);
            return;
        }
        if (Update.IsDownloading || Update.IsInstalling) return; // the card shows how it's going
        Update.ShowAgain();

        IsCheckingForUpdates = true;
        try
        {
            if (Updater.Current is { } updater)
            {
                switch (await updater.CheckAsync())
                {
                    case UpdateCheck.UpToDate:
                        _services.Toasts.Success("Modal is up to date", $"You're on version {Core.Net.ModalHttp.ShownVersion}.");
                        break;
                    case UpdateCheck.Waiting:
                        _services.Toasts.Info($"Modal {updater.Waiting} is out", "For safety, Modal offers an update once it's been out for a day.");
                        break;
                    case UpdateCheck.Failed:
                        _services.Toasts.Error("Couldn't check for updates", "Check your internet connection and try again.");
                        break;
                    // Found: the card at the bottom of the sidebar takes it from here.
                }
                return;
            }

            var newer = Update.PackageUpdate ?? await Updater.LookForPackageUpdateAsync();
            if (newer is not null)
                Platform.OpenUrl($"{Updater.RepositoryUrl}/releases/tag/v{newer}");
            else
                _services.Toasts.Success("Modal is up to date", $"You're on version {Core.Net.ModalHttp.ShownVersion}.");
        }
        finally
        {
            IsCheckingForUpdates = false;
        }
    }

    private bool CanCheckForUpdates() => !IsCheckingForUpdates;

    public ObservableCollection<ToastViewModel> Toasts => _services.Toasts.Items;

    /// <summary>The progress bar along the top of the window.</summary>
    public LoadingIndicator Loading => _services.Loading;

    /// <summary>The full-window image viewer.</summary>
    public LightboxViewModel Lightbox => _services.Lightbox;

    // ------------------------------------------------------------ navigation

    [ObservableProperty]
    private PageViewModel _currentPage;

    private DateTime _pageSince = DateTime.UtcNow;

    /// <summary>For the usage log: the screen, its tab, and the dialog over it ("Discover › Mods  [Confirm]").</summary>
    public string UsageWhere
    {
        get
        {
            var where = ScreenName(CurrentPage) + TabOf(CurrentPage);
            if (IsDialogOpen && Dialog is { } dialog) where += $"  [{ScreenName(dialog)}{TabOf(dialog)}]";
            return where;
        }
    }

    private static string ScreenName(object? screen) => screen?.GetType().Name.Replace("ViewModel", "") ?? "nothing";

    /// <summary>The tab or section a screen is showing, if it has them.</summary>
    private static string TabOf(object screen)
    {
        foreach (var name in new[] { "SelectedCategory", "SelectedTab", "SelectedSection" })
        {
            var value = screen.GetType().GetProperty(name)?.GetValue(screen);
            var text = value as string ?? value?.GetType().GetProperty("Title")?.GetValue(value) as string ?? value?.ToString();
            if (text is { Length: > 0 }) return " › " + text;
        }
        return "";
    }

    [ObservableProperty]
    private NavItem? _selectedNav;

    [ObservableProperty]
    private bool _isSettingsActive;

    partial void OnSelectedNavChanged(NavItem? value)
    {
        if (!_syncingNav && value is not null) Show(value.Page);
    }

    /// <summary>To another page once what isn't saved on this one is let go of; the sidebar shows this one until then.</summary>
    private async Task LeaveAsync(PageViewModel from, PageViewModel to)
    {
        LightSection(from);
        if (await from.DiscardChangesAsync() && ReferenceEquals(CurrentPage, from)) Show(to);
    }

    private void Show(PageViewModel page)
    {
        if (!ReferenceEquals(CurrentPage, page) && CurrentPage is { HasUnsavedChanges: true } open)
        {
            // (After the sidebar's own click is done with: it's put back on the section the player is still in)
            Dispatcher.UIThread.Post(() => _ = LeaveAsync(open, page));
            return;
        }
        if (!ReferenceEquals(CurrentPage, page))
        {
            UsageLog.Note("open", $"{ScreenName(page)} (after {(DateTime.UtcNow - _pageSince).TotalSeconds:0} s on {ScreenName(CurrentPage)})");
            _pageSince = DateTime.UtcNow;
            // Every switch reads as a short load: the page shows its skeletons. (The top bar is only for pages
            // that load from the internet; they start it themselves, so local pages never look remote.)
            page.WarmUp();
            var previous = CurrentPage;
            CurrentPage = page;
            previous?.OnNavigatedFrom();
            page.OnNavigatedTo();
        }

        LightSection(page);
        TellPresenceScreen();
    }

    private void LightSection(PageViewModel page)
    {
        _syncingNav = true;
        // Detail pages light up the section they belong to.
        PageViewModel? section = page switch
        {
            InstanceDetailViewModel => Library,
            ServerDetailViewModel => Servers,
            SkinEditorViewModel => Skins,
            _ => page,
        };
        SelectedNav = NavItems.FirstOrDefault(n => n.Page == section);
        _syncingNav = false;
    }

    /// <summary>Discord's status (while nothing runs) says what's written for the screen in view: Settings over a page, else the page.</summary>
    private void TellPresenceScreen()
    {
        var (key, name) = IsSettingsActive ? ("settings", "Settings") : (SelectedNav?.Key ?? "home", SelectedNav?.Title ?? "Home");
        _services.Presence.ScreenChanged(key, Services.Translation.Text(name));
    }

    /// <summary>
    /// A modal:// link (a website's "Install with Modal"): its project, asked about before anything is downloaded
    /// (<see cref="Dialogs.LinkInstallViewModel"/>). A link Modal can't read says so.
    /// </summary>
    public void OpenLink(string text)
    {
        if (_services.IsDemo) return;
        if (TermsGate.IsClosed(_services))
        {
            _ = OpenAfterTermsAsync(text);
            return;
        }
        if (ModalLink.ModuleFile(text) is { } module)
        {
            _ = OpenModuleFileAsync(module);
            return;
        }
        if (ModalLink.IsForMods(text))
        {
            UsageLog.Note("link", "a friend's mods");
            _ = OpenFriendModsAsync(text);
            return;
        }
        if (ModalLink.Parse(text) is not { } link)
        {
            UsageLog.Note("link", "couldn't read " + text);
            _services.Toasts.Error("Modal can't open that link", "It isn't an install link Modal knows. The website may need an update.");
            return;
        }
        _ = Dialogs.LinkInstallViewModel.RunAsync(_services, link);
    }

    /// <summary>The Terms of Use are still being asked for: the link opens once they've agreed.</summary>
    private async Task OpenAfterTermsAsync(string text)
    {
        await TermsGate.WaitAsync(_services);
        await Task.Delay(400); // the pop-up has closed
        OpenLink(text);
    }

    /// <summary>A friend's link: their list, and which instance it's for. Never over the welcome tour or another question.</summary>
    private async Task OpenFriendModsAsync(string link)
    {
        while (HasOnboarding || _services.Dialogs.Current is not (null or SettingsViewModel)) await Task.Delay(300);
        await Dialogs.FriendListViewModel.RunAsync(_services, link);
    }

    /// <summary>A module's file, double-clicked: what it is and what it asks for, before anything of it is kept.</summary>
    private async Task OpenModuleFileAsync(string path)
    {
        try
        {
            var source = await _services.Modules.ReadAsync(path);
            // Never over the welcome tour or another question: those are answered first
            while (HasOnboarding || _services.Dialogs.Current is not (null or SettingsViewModel)) await Task.Delay(300);
            await _services.Modules.InstallAsync(source);
        }
        catch (Core.Modules.ModuleException ex)
        {
            _services.Toasts.Error("Couldn't add that module", ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _services.Toasts.Error("Couldn't add that module", "Modal couldn't read the file: " + ex.Message);
        }
    }

    public void OpenHome() => Show(Home);
    public void OpenLibrary() => Show(Library);
    /// <summary>Settings opens over the current page, on its first section or the one named.</summary>
    public void OpenSettings() => OpenSettings(null);

    public void OpenSettings(string? section)
    {
        if (Dialog is SettingsViewModel { } open && IsDialogOpen)
        {
            open.Select(section);
            return;
        }
        var settings = new SettingsViewModel(_services);
        settings.Select(section);
        _ = _services.Dialogs.ShowAsync(settings);
    }
    public void OpenSkins() => Show(Skins);

    public void OpenServers() => Show(Servers);

    public void OpenServer(ServerViewModel server)
    {
        if (CurrentPage is ServerDetailViewModel current && current.Server == server) return;
        Show(new ServerDetailViewModel(_services, server));
    }
    public void OpenPage(PageViewModel page) => Show(page);

    public void OpenInstance(InstanceViewModel instance, InstanceTab tab = InstanceTab.Content)
    {
        if (CurrentPage is InstanceDetailViewModel current && current.Instance == instance)
        {
            current.SelectTab(tab);
            return;
        }
        Show(new InstanceDetailViewModel(_services, instance, tab));
    }

    public void OpenDiscoverPlugins(ServerViewModel server)
    {
        Discover.ShowPlugins(server);
        Show(Discover);
    }

    public void OpenDiscover(InstanceViewModel? target = null, Core.Mods.ContentType? type = null, string? source = null)
    {
        Discover.Show(target, type, source);
        Show(Discover);
    }

    public void OpenProject(Core.Mods.ModSearchHit hit, InstanceViewModel? target) => Discover.OpenProject(hit, target);

    public void OpenCreator(string usernameOrId) => Show(new CreatorViewModel(_services, Discover, usernameOrId, CurrentPage));

    public void SearchDiscover(string query, InstanceViewModel? target, Core.Mods.ContentType type)
    {
        OpenDiscover(target, type);
        Discover.Query = query;
    }

    [RelayCommand]
    private void GoSettings() => OpenSettings();

    // ------------------------------------------------------------ account chip

    [ObservableProperty]
    private string _accountName = "Sign in";

    [ObservableProperty]
    private string? _accountSkinUrl;

    [ObservableProperty]
    private bool _hasAccount;

    private void RefreshAccount()
    {
        var active = _services.Accounts.Active;
        HasAccount = active is not null;
        AccountName = active?.Username ?? "Sign in";
        AccountSkinUrl = active?.SkinUrl;
    }

    // ------------------------------------------------------------ dialogs

    [ObservableProperty]
    private DialogViewModel? _dialog;

    [ObservableProperty]
    private bool _isDialogOpen;

    private void OnCurrentDialogChanged(DialogViewModel? dialog)
    {
        IsSettingsActive = dialog is SettingsViewModel;
        TellPresenceScreen();
        _dialogEnd?.Dispose();
        _dialogEnd = null;
        if (dialog is not null)
        {
            if (!ReferenceEquals(Dialog, dialog) || !IsDialogOpen)
            {
                _dialogShown = Stopwatch.StartNew();
                _strayClickForgiven = false;
                UsageLog.Note("dialog", "opened " + ScreenName(dialog));
            }
            Dialog = dialog;
            IsDialogOpen = true;
            return;
        }

        if (IsDialogOpen) UsageLog.Note("dialog", $"closed {ScreenName(Dialog)} after {_dialogShown.Elapsed.TotalSeconds:0.0} s");
        // Answered, and its picture shows it happening: it stays up that long. A click or Escape ends it sooner.
        if (IsDialogOpen && Dialog is { IsDone: true, Stays: var stays } && stays > TimeSpan.Zero) _dialogEnd = DispatcherTimer.RunOnce(CloseDialogLayer, stays);
        else CloseDialogLayer();
    }

    /// <summary>The pop-up was answered and is only still up for its picture's end.</summary>
    private IDisposable? _dialogEnd;

    private void CloseDialogLayer()
    {
        _dialogEnd?.Dispose();
        _dialogEnd = null;
        IsDialogOpen = false;
        // Keep the content while the close animation plays.
        var closing = Dialog;
        DispatcherTimer.RunOnce(() =>
        {
            if (!IsDialogOpen && ReferenceEquals(Dialog, closing)) Dialog = null;
        }, TimeSpan.FromMilliseconds(220));
    }

    /// <summary>Escape: closes the image viewer if it's open, otherwise the dialog.</summary>
    [RelayCommand]
    private void DismissDialog()
    {
        UsageLog.Note("dismiss", Lightbox.IsOpen ? "image viewer (Escape)" : "dialog (Escape)");
        if (Lightbox.IsOpen) Lightbox.Dismiss();
        else if (_dialogEnd is not null) CloseDialogLayer();
        else Dialog?.Dismiss();
    }

    /// <summary>A click this soon after a dialog appears is one that was already on its way to something else.</summary>
    private static readonly TimeSpan StrayClickWindow = TimeSpan.FromMilliseconds(600);

    private Stopwatch _dialogShown = Stopwatch.StartNew();
    private bool _strayClickForgiven;

    /// <summary>
    /// A click on the dim area around a dialog closes it, except for one click in its first 600 ms: some dialogs open by
    /// themselves (a crash report when the game closes) and can appear right under a click meant for something else.
    /// A second click means it.
    /// </summary>
    public void DismissDialogFromOutside()
    {
        if (!_strayClickForgiven && _dialogShown.Elapsed < StrayClickWindow)
        {
            _strayClickForgiven = true;
            UsageLog.Note("dismiss", $"ignored a click outside {_dialogShown.ElapsedMilliseconds} ms after it opened");
            return;
        }
        UsageLog.Note("dismiss", "dialog (clicked outside)");
        if (_dialogEnd is not null) CloseDialogLayer();
        else Dialog?.Dismiss();
    }

    // ------------------------------------------------------------ activity (sidebar progress card)

    [ObservableProperty]
    private InstanceViewModel? _activeInstance;

    private void OnInstancesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is not null)
            foreach (InstanceViewModel vm in e.NewItems) vm.PropertyChanged += OnInstancePropertyChanged;
        if (e.OldItems is not null)
            foreach (InstanceViewModel vm in e.OldItems) vm.PropertyChanged -= OnInstancePropertyChanged;
        UpdateActive();
    }

    private void OnInstancePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(InstanceViewModel.State)) UpdateActive();
    }

    private void UpdateActive()
    {
        ActiveInstance = _services.InstanceStore.All.FirstOrDefault(i => i.IsPreparing)
                         ?? _services.InstanceStore.All.FirstOrDefault(i => i.IsRunning);
    }

    // ------------------------------------------------------------ motion

    [ObservableProperty]
    private IPageTransition? _pageTransition;

    [ObservableProperty]
    private bool _reduceMotion;

    /// <summary>The Lines layout: panels drawn as plain areas divided by lines, instead of cards.</summary>
    [ObservableProperty]
    private bool _isLinesLayout;

    partial void OnIsLinesLayoutChanged(bool value) => LayoutState.Current.IsLines = value;

    private void UpdateMotion()
    {
        ReduceMotion = _services.Settings.Current.ReduceMotion;
        IsLinesLayout = _services.Settings.Current.LinesLayout;
        PageTransition = ReduceMotion ? null : new FadeSlideTransition();
        Modal.UI.Controls.SmoothScroll.IsEnabled = !ReduceMotion;
        Modal.UI.Controls.Motion.IsEnabled = !ReduceMotion;
        Controls.Collapsible.Animate = !ReduceMotion;
    }
}
