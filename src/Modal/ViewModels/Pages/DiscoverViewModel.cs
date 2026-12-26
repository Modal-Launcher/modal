using System.Collections.ObjectModel;
using System.Net.NetworkInformation;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Controls.Scenes;
using Modal.Core.Mods;
using Modal.Core.Net;
using Modal.Core.Servers;
using Modal.Services;
using Modal.UI.Icons;
using Modal.ViewModels.Dialogs;

namespace Modal.ViewModels.Pages;

public sealed record SortOption(string Name, ModSort Sort)
{
    public override string ToString() => Name;
}

/// <summary>
/// A tab in Discover: one content type, the server list (Type null), Modal's list of modules, or a module's own
/// tab (<see cref="Module"/>: what it finds, from its own sites).
/// </summary>
public sealed record DiscoverCategory(string Title, LucideIconKind Icon, ContentType? Type, bool IsModules = false, ModuleViewModel? Module = null)
{
    public bool IsServers => Type is null && !IsModules && Module is null;
    public bool IsModuleTab => Module is not null;
}

/// <summary>
/// An entry of the instance picker: the instance being added to (results only show what works in it), or
/// Instance null for no instance at all (everything shows; Install asks where it goes).
/// </summary>
/// <remarks>On the Plugins tab the entries are servers instead (<see cref="Server"/>; <see cref="ForPlugins"/> for none).</remarks>
public sealed record TargetOption(InstanceViewModel? Instance, bool ForServers = false, ServerViewModel? Server = null, bool ForPlugins = false)
{
    public bool IsBrowsing => Instance is null && Server is null;
    public bool IsInstance => Instance is not null;
    public bool IsServer => Server is not null;

    public string Name => Instance?.Name ?? Server?.Name ?? (ForPlugins ? "No server" : "No instance");

    public string Subtitle => Instance?.Subtitle ?? ServerSubtitle
        ?? (ForServers ? "Play asks which instance" : ForPlugins ? "Shows everything · Install asks which server" : "Shows everything · Install asks which instance");

    /// <summary>The picker button reads as one line: "For Survival Plus" and, quieter, "Fabric · 1.21.1".</summary>
    public string PickerText => Instance is { } i ? $"For {i.Name}" : Server is { } s ? $"For {s.Name}" : ForPlugins ? "For any server" : "For any instance";

    public string PickerDetail => Instance?.Subtitle ?? ServerSubtitle ?? "Shows everything";

    private string? ServerSubtitle => Server is { } s ? $"{s.SoftwareName} · {s.GameVersion}" : null;
}

public sealed partial class ModResultViewModel : ObservableObject
{
    private readonly DiscoverViewModel _owner;

    public ModResultViewModel(DiscoverViewModel owner, ModSearchHit hit, bool installed)
    {
        _owner = owner;
        Hit = hit;
        _isInstalled = installed;
    }

    public ModSearchHit Hit { get; }
    public string Title => ProjectNames.Show(Hit.Title);

    /// <summary>Tidying names was turned on or off: the name is shown again.</summary>
    internal void RefreshTitle() => OnPropertyChanged(nameof(Title));

    /// <summary>The creator's name (no "by": it stands next to the title at the same size).</summary>
    public string Author => Hit.Author;
    public bool HasAuthor => Hit.Author.Length > 0;

    /// <summary>The creator's Modrinth avatar, fetched for a whole page of results at once.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAuthorAvatar))]
    private string? _authorAvatarUrl;

    public bool HasAuthorAvatar => AuthorAvatarUrl is not null;

    /// <summary>Profiles are a Modrinth feature; CurseForge's API has none.</summary>
    public bool CanOpenAuthor => Hit.Source == ModSource.Modrinth && HasAuthor;

    [RelayCommand]
    private void OpenAuthor()
    {
        if (CanOpenAuthor) _owner.OpenCreator(Hit.Author);
    }
    public string Description => Hit.Description;
    public string? IconUrl => Hit.IconUrl;
    public bool HasNoIcon => Hit.IconUrl is null;
    public LucideIconKind PlaceholderIcon => DiscoverViewModel.IconFor(Hit.Type);
    /// <summary>Live once known (the search listing's count is a few days old; see <see cref="LiveCounts"/>).</summary>
    public string DownloadsText => Formatting.Count(_owner.Services.LiveCounts.Downloads(Hit));

    internal void RefreshCounts() => OnPropertyChanged(nameof(DownloadsText));
    /// <summary>
    /// "Today", "Yesterday", "a week ago", "2 months ago": the history icon beside it says what it is. Only the one-word
    /// days are capitalised ("A week ago" reads oddly); each form is a row of its own in the language tables.
    /// </summary>
    public string UpdatedText => Hit.Updated is { } u ? Formatting.Age(u) switch
    {
        "today" => "Today",
        "yesterday" => "Yesterday",
        var age => age,
    } : "";
    public string? UpdatedTip => Hit.Updated is { } u ? "Updated " + Formatting.FullDate(u) : null;
    public bool HasUpdated => Hit.Updated is not null;
    public IReadOnlyList<string> Categories => Hit.Categories.Take(3).Select(Capitalize).ToList();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInstall))]
    private bool _isInstalled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInstall))]
    private bool _isInstalling;

    [ObservableProperty]
    private string? _installStatus;

    public bool CanInstall => !IsInstalled && !IsInstalling;

    /// <summary>Modpacks install as a new instance of their own.</summary>
    public bool IsModpack => Hit.Type == ContentType.Modpack;

    /// <summary>Set for projects opened from an instance: installs go there instead of Discover's pick.</summary>
    public InstanceViewModel? TargetOverride { get; init; }

    [RelayCommand]
    private Task InstallAsync() => _owner.InstallAsync(this, null, TargetOverride);

    [RelayCommand]
    private void OpenWeb() => Platform.OpenUrl(Hit.WebUrl);

    /// <summary>Opens the project: in the panel beside the results, or as its own page.</summary>
    [RelayCommand]
    private void Open() => _owner.OpenProject(this);

    /// <summary>Shown in the panel right now: its card is marked in the list.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OpenText))]
    private bool _isOpenInPanel;

    // ------------------------------------------------------------ the right-click menu

    /// <summary>Install, or what's under way / done instead (the row then can't be clicked).</summary>
    public string InstallText => IsInstalled ? "Installed" : IsInstalling ? "Installing…" : IsModpack ? "Install modpack" : "Install";

    partial void OnIsInstalledChanged(bool value) => OnPropertyChanged(nameof(InstallText));
    partial void OnIsInstallingChanged(bool value) => OnPropertyChanged(nameof(InstallText));

    /// <summary>Clicking the card again closes the panel, so the menu says so too.</summary>
    public string OpenText => IsOpenInPanel ? "Close details" : _owner.OpensBesideResults ? "Open beside results" : "Open";

    public bool CanOpenAsPage => _owner.OpensBesideResults;

    [RelayCommand]
    private void OpenAsPage() => _owner.OpenAsPage(this);

    public bool IsLiked => _owner.Services.Taste.IsLiked(Hit.ProjectId);
    public string LikeText => IsLiked ? "Unlike" : "Like";

    [RelayCommand]
    private void ToggleLike()
    {
        var liked = !IsLiked;
        _owner.Services.Taste.SetLiked(Hit, liked);
        OnPropertyChanged(nameof(IsLiked));
        OnPropertyChanged(nameof(LikeText));
        if (liked) _owner.Toasts.Success($"Liked {Title}", Spelling.Apply("Home's picks lean towards projects like it."));
    }

    public string MoreByText => $"More by {Author}";

    public string OpenWebText => Hit.Source == ModSource.CurseForge ? "Open on CurseForge" : "Open on Modrinth";

    [RelayCommand]
    private async Task CopyLinkAsync()
    {
        await Platform.CopyAsync(Hit.WebUrl);
        _owner.Toasts.Success("Link copied", Hit.WebUrl);
    }

    private static string Capitalize(string s) => Formatting.Platform(s); // NeoForge, OptiFine: as their makers write them
}

/// <summary>The placeholder row at the end of the results while the next page loads.</summary>
public sealed class LoadingRowViewModel
{
}


/// <summary>A server in the Servers tab, with its live status.</summary>
public sealed partial class ServerCardViewModel : ObservableObject
{
    private readonly DiscoverViewModel _owner;

    public ServerCardViewModel(DiscoverViewModel owner, FeaturedServer server)
    {
        _owner = owner;
        Server = server;
    }

    /// <summary>A server listed on Modrinth: what Modrinth last saw of it stands in for asking it from here.</summary>
    public ServerCardViewModel(DiscoverViewModel owner, ModrinthServer listed)
        : this(owner, new FeaturedServer(listed.Name, listed.Address, listed.Summary, Labels(listed)))
    {
        Listed = listed;
        IsLoading = false;
        IsOnline = listed.PlayersOnline is not null;
        PlayersText = listed.PlayersOnline is { } players ? $"{players:N0} online" : "Offline";
        VersionText = listed.VersionName ?? listed.GameVersion ?? "";
        OfflineReason = "Modrinth's last check got no answer.";
        PlayersOnline = listed.PlayersOnline ?? 0;
    }

    private static IReadOnlyList<string> Labels(ModrinthServer listed)
    {
        var labels = listed.Categories.Take(3).Select(DiscoverTags.Label).ToList();
        if (listed.PackProjectId is not null) labels.Insert(0, "Modpack");
        return labels;
    }

    public FeaturedServer Server { get; }

    /// <summary>Set for a server from Modrinth's list.</summary>
    public ModrinthServer? Listed { get; }
    public string? IconUrl => Listed?.IconUrl;
    public bool HasNoPicture => Favicon is null && IconUrl is null;
    public bool HasWebPage => Listed is not null;
    public bool HasLatency => Listed is null;
    public bool HasPlays => Listed is { VerifiedPlays: > 0 };
    public string PlaysText => Listed is { } listed ? $"{Formatting.Count(listed.VerifiedPlays)} plays" : "";

    [RelayCommand]
    private void OpenWeb()
    {
        if (Listed is { } listed) Platform.OpenUrl(listed.WebUrl);
    }
    public string Name => Server.Name;
    public string Address => Server.Address;
    public string Description => Server.Description;
    public IReadOnlyList<string> Tags => Server.Tags;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOffline))]
    private bool _isLoading = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOffline))]
    private bool _isOnline;

    [ObservableProperty] private string _playersText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VersionSuffix), nameof(HasVersion))]
    private string _versionText = "";

    public bool HasVersion => !string.IsNullOrWhiteSpace(VersionText);

    /// <summary>" · Requires MC 1.8 / 1.21" — what the server says it accepts, after its address.</summary>
    public string VersionSuffix => string.IsNullOrWhiteSpace(VersionText) ? "" : "  ·  " + VersionText;
    [ObservableProperty] private string _motd = "";
    [ObservableProperty] private string _latencyText = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoPicture))]
    private Bitmap? _favicon;

    public bool IsOffline => !IsLoading && !IsOnline;

    internal byte[]? FaviconBytes { get; private set; }

    public async Task RefreshAsync(CancellationToken ct)
    {
        IsLoading = true;
        try
        {
            ServerStatus status;
            try
            {
                status = await Task.Run(() => ServerPinger.PingAsync(Address, ct), ct);
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                // Big networks sometimes drop a single status request; one quiet retry avoids a false "Offline".
                await Task.Delay(800, ct);
                status = await Task.Run(() => ServerPinger.PingAsync(Address, ct), ct);
            }
            PlayersOnline = status.PlayersOnline;
            LatencyMs = status.LatencyMs;
            PlayersText = $"{status.PlayersOnline:N0} online";
            VersionText = status.VersionName;
            Motd = status.Motd;
            LatencyText = status.LatencyMs >= 0 ? $"{status.LatencyMs} ms" : "";
            FaviconBytes = status.Favicon;
            if (status.Favicon is { Length: > 0 } png)
            {
                try
                {
                    using var ms = new MemoryStream(png);
                    Favicon = Bitmap.DecodeToWidth(ms, 64);
                }
                catch
                {
                    Favicon = null;
                }
            }
            IsOnline = true;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            IsOnline = false;
            PlayersText = "Offline";
            OfflineReason = ex switch
            {
                OperationCanceledException or TimeoutException => "The server didn't answer in time.",
                System.Net.Sockets.SocketException { SocketErrorCode: System.Net.Sockets.SocketError.HostNotFound } =>
                    "The server's address couldn't be found.",
                System.Net.Sockets.SocketException => "Couldn't connect to the server. It may be down for maintenance.",
                // Big networks close the connection when one address asks for their status too often.
                EndOfStreamException or IOException => "The server closed the connection. It may be limiting requests, so try Refresh in a minute.",
                _ => "The server sent an answer Modal couldn't read.",
            };
        }
        finally
        {
            if (!ct.IsCancellationRequested) IsLoading = false;
        }
    }

    [ObservableProperty] private string _offlineReason = "";

    /// <summary>For sorting the list (0 until the first answer).</summary>
    public int PlayersOnline { get; private set; }

    public long LatencyMs { get; private set; } = -1;

    [RelayCommand]
    private Task PlayAsync() => _owner.PlayServerAsync(this);

    [RelayCommand]
    private Task AddToInstanceAsync() => _owner.AddServerToInstanceAsync(this);


    [RelayCommand]
    private async Task CopyAddressAsync()
    {
        if (await Platform.CopyAsync(Address)) _owner.Toasts.Success("Address copied", Address);
    }
}

public sealed partial class DiscoverViewModel : PageViewModel
{
    private const int PageSize = 20;
    private const string CurseForgeConsoleUrl = "https://console.curseforge.com/";
    private const string Modrinth = "Modrinth";
    private const string CurseForge = "CurseForge";
    private const string ModalList = "Modal";

    private readonly AppServices _services;
    private CancellationTokenSource? _searchCts;
    private CancellationTokenSource? _pingCts;
    private int _offset;
    private HashSet<(ModSource, string)> _installed = new();
    private InstanceViewModel? _preferredTarget;
    private ServerViewModel? _preferredServer;
    private bool _syncingTargets;

    internal AppServices Services => _services;

    public DiscoverViewModel(AppServices services)
    {
        _services = services;
        // Live numbers (from a page of results, or a project opened) update the cards that show that project.
        services.LiveCounts.Changed += (source, id) =>
        {
            foreach (var card in Results.OfType<ModResultViewModel>().Where(c => c.Hit.Source == source && c.Hit.ProjectId == id))
                card.RefreshCounts();
        };
        // Discover lives as long as Modal does, so it listens for as long too.
        NetworkChange.NetworkAddressChanged += OnNetworkMaybeLost;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkMaybeLost;
        Halloween.Current.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(IsHalloweenGame));
            OnPropertyChanged(nameof(OfflineGamePlaying)); // the visible game changed, so the flag it supplies changed too
        };
        _selectedCategory = Categories[0];
        _selectedSource = Modrinth;
        _selectedSort = Sorts[0];
        foreach (var s in ServerDirectory.Featured) Servers.Add(new ServerCardViewModel(this, s));
        // Modules: what comes with Modal and what its library adds; Added follows Settings › Modules
        foreach (var entry in ModuleCatalog.All) _moduleListings.Add(new ModuleListingViewModel(services, entry));
        ModuleCatalog.Changed += () => Avalonia.Threading.Dispatcher.UIThread.Post(ListModules);
        _makeModule = new MakeModuleViewModel(services);
        services.Modules.Items.CollectionChanged += (_, _) =>
        {
            foreach (var listing in _moduleListings) listing.Refresh();
        };
        services.Modules.SurfacesUpdated += SyncModuleTabs;
        SyncModuleTabs();
        services.InstanceStore.All.CollectionChanged += (_, _) => RefreshTargets();
        services.Servers.All.CollectionChanged += (_, _) => RefreshTargets();
        RefreshSources();
        RefreshTargets();
        _isFilterPaneOpen = services.Settings.Current.DiscoverFiltersOpen;
        foreach (var s in Servers) VisibleServers.Add(s);
        UpdateFilters();
        services.Settings.Changed += _ =>
        {
            if (!UsesPanel && PanelProject is not null) ClosePanel(); // turned off in Settings
        };
    }

    internal ToastService Toasts => _services.Toasts;

    // ------------------------------------------------------------ filters

    private readonly Dictionary<(ContentType?, bool), DiscoverFiltersViewModel> _filterSets = new();

    /// <summary>The filters of the tab and platform being shown (each keeps its own picks).</summary>
    [ObservableProperty] private DiscoverFiltersViewModel _filters = null!;

    [ObservableProperty] private bool _isFilterPaneOpen;

    partial void OnIsFilterPaneOpenChanged(bool value)
    {
        _services.Settings.Current.DiscoverFiltersOpen = value;
        _services.Settings.Save();
        OnPropertyChanged(nameof(ShowFilterPane));
        OnPropertyChanged(nameof(IsFilterButtonOn));
        OnPropertyChanged(nameof(CanResizeFilters));
    }

    public const double MinFilterPaneWidth = 220;
    public const double MaxFilterPaneWidth = 460;

    /// <summary>The filter panel's width; dragged by the handle between it and the results.</summary>
    [ObservableProperty]
    private double _filterPaneWidth = Math.Clamp(AppServices.Current?.Settings.Current.DiscoverFiltersWidth ?? 272, MinFilterPaneWidth, MaxFilterPaneWidth);

    /// <summary>The handle shows while the panel sits beside the results (not when it floats over them).</summary>
    public bool CanResizeFilters => ShowFilterPane && !IsNarrow;

    /// <summary>Remembers the width once a drag ends.</summary>
    public void SaveFilterPaneWidth()
    {
        _services.Settings.Current.DiscoverFiltersWidth = Math.Round(FilterPaneWidth);
        _services.Settings.Save();
    }

    [RelayCommand]
    private void ToggleFilters()
    {
        if (IsNarrow) IsOverlayOpen = !IsOverlayOpen;
        else if (IsPanelOpen)
        {
            // The filters were tucked away for the open project: bring them back in its place.
            ClosePanel();
            IsFilterPaneOpen = true;
        }
        else IsFilterPaneOpen = !IsFilterPaneOpen;
    }

    /// <summary>
    /// A narrow window has no room for the panel beside the results: it floats over them instead, only while opened
    /// with the Filters button (and that isn't remembered).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowFilterPane), nameof(IsFilterButtonOn), nameof(CanResizeFilters))]
    private bool _isNarrow;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowFilterPane), nameof(IsFilterButtonOn), nameof(CanResizeFilters))]
    private bool _isOverlayOpen;

    partial void OnIsNarrowChanged(bool value) => IsOverlayOpen = false;

    /// <summary>
    /// The panel shows except while CurseForge waits for a key, and steps aside while a project is open beside the
    /// results: filters, results and a project don't fit side by side, and the results were squeezed to two lines.
    /// </summary>
    public bool ShowFilterPane => (IsNarrow ? IsOverlayOpen : IsFilterPaneOpen && !IsPanelOpen) && !NeedsCurseForgeKey && !ShowOfflineGame && !IsModules && !IsModuleTab;

    /// <summary>The Filters button looks pressed while the panel is showing.</summary>
    public bool IsFilterButtonOn => !NeedsCurseForgeKey && (IsNarrow ? IsOverlayOpen : IsFilterPaneOpen && !IsPanelOpen);

    partial void OnNeedsCurseForgeKeyChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowFiltersButton));
        OnPropertyChanged(nameof(IsFilterButtonOn));
        OnPropertyChanged(nameof(ShowSortPicker));
        OnPropertyChanged(nameof(ShowFilterPane));
        OnPropertyChanged(nameof(CanResizeFilters));
        // CurseForge's categories can only be fetched once there's a key.
        if (!value && Filters is { } set) _ = LoadFiltersAsync(set);
        if (value) WatchForCopiedKey();
    }

    private void UpdateFilters()
    {
        // Servers: Modal's own list, or Modrinth's. Everything else: Modrinth or CurseForge.
        var key = (SelectedCategory.Type, IsServers ? IsModrinthServers : IsProjects && IsCurseForge);
        if (!_filterSets.TryGetValue(key, out var set))
            _filterSets[key] = set = new DiscoverFiltersViewModel(_services, key.Item1, !IsServers && key.Item2, OnFiltersChanged, IsServers && key.Item2);
        ApplyTargetTo(set);
        Filters = set;
        _ = LoadFiltersAsync(set);
    }

    /// <summary>What decides the filters' version: the picked server for plugins, the instance for the rest (not modpacks).</summary>
    private void ApplyTargetTo(DiscoverFiltersViewModel set)
    {
        if (IsPlugins) set.ApplyServer(TargetServer);
        else set.ApplyTarget(IsModpacks ? null : Target);
    }

    private async Task LoadFiltersAsync(DiscoverFiltersViewModel set)
    {
        if (set.IsCurseForge && !_services.CurseForge.IsAvailable) return; // loads once a key is connected
        await set.LoadAsync();
        // Loading may have locked the loader to the instance (groups only exist once loaded).
        if (ReferenceEquals(set, Filters)) ApplyTargetTo(set);
        if (set is { IsServers: true, IsModrinthServers: false } && ReferenceEquals(set, Filters)) ApplyServerFilters();
    }

    private void OnFiltersChanged()
    {
        if (IsModrinthServers) _ = SearchServersAsync(append: false, debounce: true);
        else if (IsServers) ApplyServerFilters();
        else Search(debounce: true);
    }

    /// <summary>The featured servers that match the Servers tab's filters, in the picked order.</summary>
    public ObservableCollection<ServerCardViewModel> VisibleServers { get; } = new();

    [ObservableProperty] private bool _noServersMatch;

    private void ApplyServerFilters()
    {
        if (IsModrinthServers) return; // that list comes from Modrinth, already filtered
        if (!_filterSets.TryGetValue((null, false), out var set)) return;
        var modes = set.PickedIds(FilterGroupKind.ServerModes);
        var onlineOnly = set.Picked(FilterGroupKind.ServerStatus, "online");
        var sort = set.PickedIds(FilterGroupKind.ServerSort).FirstOrDefault() ?? "players";
        var text = Query.Trim();
        var matching = Servers
            .Where(s => text.Length == 0 || s.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase)
                        || s.Address.Contains(text, StringComparison.OrdinalIgnoreCase)
                        || s.Description.Contains(text, StringComparison.CurrentCultureIgnoreCase)
                        || s.Tags.Any(t => t.Contains(text, StringComparison.CurrentCultureIgnoreCase)))
            .Where(s => modes.Count == 0 || s.Tags.Any(t => modes.Contains(t.ToLowerInvariant())))
            .Where(s => !onlineOnly || s.IsOnline);
        var ordered = sort switch
        {
            "ping" => matching.OrderBy(s => s.IsOnline ? 0 : 1).ThenBy(s => s.LatencyMs < 0 ? int.MaxValue : s.LatencyMs),
            "name" => matching.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase),
            // Before the first ping everyone has 0 players, so the featured order stays.
            _ => matching.OrderBy(s => s.IsOnline ? 0 : 1).ThenByDescending(s => s.PlayersOnline),
        };
        var list = ordered.ToList();
        if (!list.SequenceEqual(VisibleServers))
        {
            VisibleServers.Clear();
            foreach (var s in list) VisibleServers.Add(s);
        }
        NoServersMatch = list.Count == 0;
        if (IsServers) ResultSummary = list.Count == 1 ? "1 server" : $"{list.Count} servers";
    }

    public ObservableCollection<DiscoverCategory> Categories { get; } = new()
    {
        new DiscoverCategory("Mods", LucideIconKind.Puzzle, ContentType.Mod),
        new DiscoverCategory("Modpacks", LucideIconKind.Package, ContentType.Modpack),
        new DiscoverCategory("Resource packs", LucideIconKind.Image, ContentType.ResourcePack),
        new DiscoverCategory("Data packs", LucideIconKind.PackageOpen, ContentType.DataPack),
        new DiscoverCategory("Shaders", LucideIconKind.Sun, ContentType.Shader),
        new DiscoverCategory("Worlds", LucideIconKind.Earth, ContentType.World),
        new DiscoverCategory("Plugins", LucideIconKind.Plug, ContentType.Plugin),
        new DiscoverCategory("Servers", LucideIconKind.Server, null),
    };

    /// <summary>In the list only while there are modules to find in it (they can always be added in Settings › Modules).</summary>
    private static readonly DiscoverCategory ModulesCategory = new("Modules", LucideIconKind.Blocks, null, IsModules: true);

    // ------------------------------------------------------------ modules

    private readonly List<ModuleListingViewModel> _moduleListings = new();
    private readonly MakeModuleViewModel _makeModule;

    /// <summary>The Modules tab: the modules that match the search, then the card on making one.</summary>
    public ObservableCollection<object> VisibleModules { get; } = new();

    [ObservableProperty] private bool _noModulesMatch;

    /// <summary>The library changed: cards for what's in it now (the ones that are the same stay as they are).</summary>
    private void ListModules()
    {
        var old = _moduleListings.ToList();
        _moduleListings.Clear();
        foreach (var entry in ModuleCatalog.All)
            _moduleListings.Add(old.FirstOrDefault(l => l.Entry == entry) ?? new ModuleListingViewModel(_services, entry));
        var shown = Categories.Contains(ModulesCategory);
        if (_moduleListings.Count > 0 && !shown) Categories.Insert(Categories.TakeWhile(c => !c.IsModuleTab).Count(), ModulesCategory);
        else if (_moduleListings.Count == 0 && shown && !IsModules) Categories.Remove(ModulesCategory);
        ApplyModuleSearch();
    }

    /// <summary>Discover is open: anything new in the library shows up as it arrives.</summary>
    private void LookForModules()
    {
        if (!_services.IsDemo) _ = ModuleCatalog.RefreshAsync();
    }

    private void ApplyModuleSearch()
    {
        var text = Query.Trim();
        var list = _moduleListings.Where(m => m.Matches(text)).Cast<object>().ToList();
        var count = list.Count;
        list.Add(_makeModule);
        if (!list.SequenceEqual(VisibleModules))
        {
            VisibleModules.Clear();
            foreach (var item in list) VisibleModules.Add(item);
        }
        NoModulesMatch = count == 0 && text.Length > 0;
        if (IsModules) ResultSummary = count == 1 ? "1 module" : $"{count} modules";
    }

    public bool IsModules => SelectedCategory.IsModules;

    // ------------------------------------------------------------ modules' own tabs

    /// <summary>A module's own tab: it finds the results, from its own sites (once the player agreed to them).</summary>
    public bool IsModuleTab => SelectedCategory.IsModuleTab;

    private ModuleViewModel? TabModule => SelectedCategory.Module;

    /// <summary>Modules' tabs after Modal's own: there while the module runs and was allowed one.</summary>
    private void SyncModuleTabs()
    {
        var wanted = _services.Modules.Items.Where(m => m.HasDiscoverTab).ToList();
        foreach (var tab in Categories.Where(c => c.IsModuleTab && !wanted.Contains(c.Module!)).ToList())
        {
            if (ReferenceEquals(SelectedCategory, tab)) SelectedCategory = Categories[0];
            Categories.Remove(tab);
        }
        foreach (var module in wanted.Where(m => Categories.All(c => c.Module != m)))
            Categories.Add(new DiscoverCategory(module.Manifest.Discover!.Title, ModuleViewModel.IconFor(module.Manifest.Discover.Icon ?? module.IconName), null, Module: module));
    }

    public ObservableCollection<ModuleResultViewModel> ModuleResults { get; } = new();

    [ObservableProperty] private bool _isModuleTabLoading;
    [ObservableProperty] private string? _moduleTabError;
    [ObservableProperty] private bool _isModuleTabEmpty;

    /// <summary>Before its first search: what using it means (its sites see your IP address), to agree to.</summary>
    public bool ShowModuleGate => IsModuleTab && TabModule!.NeedsNetworkAgreement;
    public bool ShowModuleResults => IsModuleTab && !ShowModuleGate && !IsWarmingUp;
    public string ModuleGateText => IsModuleTab ? NetworkGate.Text(SelectedCategory.Title, TabModule!) : "";
    public string ModuleTabFrom => IsModuleTab ? $"Results come from {TabModule!.Name}, not Modal" : "";
    public bool HasModuleTabError => ModuleTabError is not null;

    partial void OnModuleTabErrorChanged(string? value) => OnPropertyChanged(nameof(HasModuleTabError));

    [RelayCommand]
    private void AgreeToModuleTab()
    {
        if (TabModule is not { } module) return;
        module.AgreeToNetwork();
        OnPropertyChanged(nameof(ShowModuleGate));
        OnPropertyChanged(nameof(ShowModuleResults));
        _ = SearchModuleTabAsync(debounce: false);
    }

    [RelayCommand]
    private void ManageModuleTab() => (_services.Navigator as MainWindowViewModel)?.OpenSettings("Modules");

    private CancellationTokenSource? _moduleSearch;

    private async Task SearchModuleTabAsync(bool debounce)
    {
        if (TabModule is not { } module || module.NeedsNetworkAgreement) return;
        _moduleSearch?.Cancel();
        var cts = _moduleSearch = new CancellationTokenSource();
        try
        {
            if (debounce) await Task.Delay(350, cts.Token);
            IsModuleTabLoading = true;
            ModuleTabError = null;
            var results = await module.SearchAsync(Query.Trim(), cts.Token);
            if (cts.IsCancellationRequested || TabModule != module) return;
            ModuleResults.Clear();
            foreach (var r in results) ModuleResults.Add(new ModuleResultViewModel(module, r));
            IsModuleTabEmpty = results.Count == 0;
            ResultSummary = results.Count == 1 ? "1 result" : $"{results.Count} results";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Core.Modules.ModuleException ex)
        {
            if (TabModule != module) return;
            ModuleResults.Clear();
            IsModuleTabEmpty = false;
            ModuleTabError = ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_moduleSearch, cts)) IsModuleTabLoading = false;
        }
    }

    /// <summary>The modules, once the tab's skeleton has had its moment.</summary>
    public bool ShowModuleList => IsModules && !IsWarmingUp;

    public static LucideIconKind IconFor(ContentType type) => type switch
    {
        ContentType.ResourcePack => LucideIconKind.Image,
        ContentType.DataPack => LucideIconKind.PackageOpen,
        ContentType.Shader => LucideIconKind.Sun,
        ContentType.World => LucideIconKind.Earth,
        ContentType.Modpack => LucideIconKind.Package,
        ContentType.Plugin => LucideIconKind.Plug,
        _ => LucideIconKind.Puzzle,
    };

    public ObservableCollection<string> Sources { get; } = new();

    public IReadOnlyList<SortOption> Sorts { get; } = new[]
    {
        new SortOption("Relevance", ModSort.Relevance),
        new SortOption("Downloads", ModSort.Downloads),
        new SortOption("Recently updated", ModSort.Updated),
        new SortOption("Newest", ModSort.Newest),
    };

    public ObservableCollection<TargetOption> Targets { get; } = new();

    /// <summary>
    /// Result cards, plus a placeholder row at the very end while the next page loads, so the loading
    /// state only shows once the list has actually been scrolled that far.
    /// </summary>
    public ObservableCollection<object> Results { get; } = new();

    /// <summary>Stand-ins at the end of the list while the next page loads (three, so it reads as more on the way).</summary>
    private readonly LoadingRowViewModel[] _loadingRows = { new(), new(), new() };

    private void RemoveLoadingRows()
    {
        foreach (var row in _loadingRows) Results.Remove(row);
    }


    private IEnumerable<ModResultViewModel> ResultCards => Results.OfType<ModResultViewModel>();

    public ObservableCollection<ServerCardViewModel> Servers { get; } = new();

    /// <summary>Placeholder rows shown while the first page loads.</summary>
    public IReadOnlyList<int> SkeletonRows { get; } = Enumerable.Range(0, PageSize).ToList(); // a page is about to show

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsServers), nameof(IsModules), nameof(ShowModuleList), nameof(IsModuleTab), nameof(ShowModuleGate),
        nameof(ShowModuleResults), nameof(ModuleGateText), nameof(ModuleTabFrom), nameof(IsModpacks), nameof(IsPlugins), nameof(ShowTargetPicker), nameof(ContentType), nameof(SearchPlaceholder),
        nameof(ShowResults), nameof(ShowSourcePicker), nameof(EmptyTitle), nameof(ShowPlatformSwitch), nameof(ShowSortPicker),
        nameof(ShowServerList), nameof(ShowNoServers), nameof(ShowEmptyResults), nameof(ShowList), nameof(ShowSkeleton), nameof(IsModrinthServers),
        nameof(ShowHeaderNote), nameof(TargetTip), nameof(HeaderNoteIcon), nameof(HeaderNote), nameof(ShowOfflineGame), nameof(BackOnlineAction))]
    private DiscoverCategory _selectedCategory;

    [ObservableProperty] private TargetOption? _selectedTarget;
    [ObservableProperty] private string _selectedSource;
    [ObservableProperty] private SortOption _selectedSort;
    [ObservableProperty] private string _query = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSkeleton))]
    private bool _isLoading;

    [ObservableProperty] private bool _isLoadingMore;
    [ObservableProperty] private bool _hasMore;
    [ObservableProperty] private string? _errorText;
    [ObservableProperty] private bool _isEmpty;
    [ObservableProperty] private string _resultSummary = "";

    // CurseForge API key prompt
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowResults), nameof(ShowOfflineGame))]
    private bool _needsCurseForgeKey;


    public bool IsServers => SelectedCategory.IsServers;

    /// <summary>Not the server list: projects from Modrinth or CurseForge.</summary>
    private bool IsProjects => !IsServers && !IsModules && !IsModuleTab;

    // ------------------------------------------------------------ offline

    /// <summary>
    /// No internet: Discover has nothing to show, so it offers Signal Tower (a little game) instead, and keeps checking
    /// for the connection to come back.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowOfflineGame), nameof(ShowResults), nameof(ShowFilterPane), nameof(CanResizeFilters), nameof(ShowFiltersButton))]
    private bool _isOffline;

    /// <summary>The connection came back during a game: offered (Show mods) rather than switched to.</summary>
    [ObservableProperty] private bool _isBackOnline;

    /// <summary>"Try again" is checking.</summary>
    [ObservableProperty] private bool _isCheckingConnection;

    /// <summary>A round of the game the player can actually see is under way (the hidden game must not decide).</summary>
    public bool OfflineGamePlaying => IsHalloweenGame ? HauntedHollowPlaying : SignalTowerPlaying;

    /// <summary>A round of Signal Tower is under way (set by that game, even while its panel is hidden).</summary>
    public bool SignalTowerPlaying { get; set; }

    /// <summary>A round of Haunted Hollow is under way (set by that game, even while its panel is hidden).</summary>
    public bool HauntedHollowPlaying { get; set; }

    public int OfflineGameBest
    {
        get => _services.Settings.Current.OfflineGameBest;
        set
        {
            if (value == _services.Settings.Current.OfflineGameBest) return;
            _services.Settings.Current.OfflineGameBest = value;
            _services.Settings.Save();
            OnPropertyChanged();
        }
    }

    public bool OfflineGameSound
    {
        get => _services.Settings.Current.OfflineGameSound;
        set
        {
            if (value == _services.Settings.Current.OfflineGameSound) return;
            _services.Settings.Current.OfflineGameSound = value;
            _services.Settings.Save();
            OnPropertyChanged();
            OnPropertyChanged(nameof(OfflineSoundTip));
        }
    }

    public string OfflineSoundTip => OfflineGameSound ? "Mute the game" : "Turn the game's sound on";

    /// <summary>On Halloween (when it's on in Settings) the offline game is Haunted Hollow instead of Signal Tower.</summary>
    public bool IsHalloweenGame => Halloween.Current.IsOn;

    /// <summary>Haunted Hollow's best, kept apart from Signal Tower's (the scores don't compare).</summary>
    public int HalloweenGameBest
    {
        get => _services.Settings.Current.HalloweenGameBest;
        set
        {
            if (value == _services.Settings.Current.HalloweenGameBest) return;
            _services.Settings.Current.HalloweenGameBest = value;
            _services.Settings.Save();
            OnPropertyChanged();
        }
    }

    [RelayCommand]
    private void ToggleOfflineGameSound() => OfflineGameSound = !OfflineGameSound;

    // The modules are here already, no internet needed; a module's own tab says what went wrong itself
    public bool ShowOfflineGame => IsOffline && !NeedsCurseForgeKey && !IsModules && !IsModuleTab;

    // ------------------------------------------------------------ what's wrong, and how to fix it

    /// <summary>Why there's no connection, as far as Windows can tell, and what to try (beside the game).</summary>
    [ObservableProperty] private string _offlineTitle = "You're offline";

    [ObservableProperty] private string _offlineDetail = "";

    [ObservableProperty] private IReadOnlyList<string> _offlineSteps = [];

    /// <summary>
    /// Looks at the network adapters: none connected means Wi-Fi or the cable; connected but no answer points at the
    /// router, a VPN or proxy, a firewall, or a Wi-Fi that wants a sign-in page first. A VPN that's on goes to the top.
    /// </summary>
    private void DiagnoseOffline()
    {
        var site = ConnectionCheckUrl.Contains("curseforge") ? "CurseForge" : "Modrinth";
        var vpn = ModalHttp.ActiveVpnName();
        if (!ModalHttp.HasNetwork && !_networkHintWrong)
        {
            OfflineTitle = "Your PC isn't connected";
            OfflineDetail = "Windows doesn't see a working network, so Modal can't reach " + site + ".";
            OfflineSteps =
            [
                "Turn Wi-Fi on and pick your network, or plug the network cable back in.",
                "Make sure airplane mode is off.",
                "If nothing else on your network works either, restart your router.",
            ];
            return;
        }

        OfflineTitle = "Can't reach the internet";
        OfflineDetail = $"Your PC is on a network, but {site} isn't answering.";
        var steps = new List<string>();
        if (vpn is not null) steps.Add($"{vpn} is on: reconnect it or turn it off for a moment.");
        steps.Add("See whether websites open in your browser. If they don't, restart your router.");
        steps.Add("On public Wi-Fi (a café, school or hotel), open your browser and sign in to the network.");
        if (vpn is null) steps.Add("Using a VPN or proxy? Reconnect it or turn it off for a moment.");
        steps.Add("If only Modal is offline, allow it in your firewall or antivirus.");
        OfflineSteps = steps;
    }

    [RelayCommand]
    private static void OpenNetworkSettings() => Platform.OpenSystemSettings("ms-settings:network-status");

    public string BackOnlineAction => IsServers ? "Show servers" : $"Show {ContentTypes.Noun(ContentType, 2)}";

    /// <summary>How long a search may take before it counts as offline.</summary>
    private static readonly TimeSpan SearchTimeout = TimeSpan.FromSeconds(10);

    private DispatcherTimer? _connectionCheck;
    private bool _checkingConnection;

    /// <summary>The internet answered although <see cref="ModalHttp.HasNetwork"/> said it couldn't: don't trust it here.</summary>
    private bool _networkHintWrong;

    /// <summary>The cable came out (or Wi-Fi went) during a search: no need to wait for it to time out.</summary>
    private void OnNetworkLost()
    {
        if (!IsLoading || IsOffline || !IsProjects || _networkHintWrong || ModalHttp.HasNetwork) return;
        _searchCts?.Cancel();
        Results.Clear();
        GoOffline();
    }

    private void GoOffline()
    {
        ErrorText = null;
        IsBackOnline = false;
        DiagnoseOffline();
        IsOffline = true;
        WatchConnection();
    }

    /// <summary>While Discover is open and offline: a check every few seconds, and whenever Windows says the network changed.</summary>
    private void WatchConnection()
    {
        if (_connectionCheck is not null) return;
        _connectionCheck = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        _connectionCheck.Tick += (_, _) => _ = CheckConnectionAsync(quietly: true);
        _connectionCheck.Start();
        NetworkChange.NetworkAvailabilityChanged += OnNetworkChanged;
        NetworkChange.NetworkAddressChanged += OnNetworkChanged; // a cable going in often only changes addresses
    }

    private void StopWatchingConnection()
    {
        _connectionCheck?.Stop();
        _connectionCheck = null;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkChanged;
        NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
    }

    private void OnNetworkChanged(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() => _ = CheckConnectionAsync(quietly: true));

    private void OnNetworkMaybeLost(object? sender, EventArgs e) => Dispatcher.UIThread.Post(OnNetworkLost);

    /// <summary>
    /// For a Discover that goes away before Modal closes (the welcome tour's): Windows' network events are static and
    /// would keep it, and its offline check, going.
    /// </summary>
    public void Release()
    {
        StopWatchingConnection();
        NetworkChange.NetworkAddressChanged -= OnNetworkMaybeLost;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkMaybeLost;
    }

    private string ConnectionCheckUrl => IsProjects && IsCurseForge ? "https://api.curseforge.com/" : "https://api.modrinth.com/";

    [RelayCommand]
    private Task RetryConnectionAsync() => CheckConnectionAsync(quietly: false);

    /// <summary>Back online loads the page, unless a game is going: then it's offered instead.</summary>
    private async Task CheckConnectionAsync(bool quietly)
    {
        if (!IsOffline || IsBackOnline || _checkingConnection) return;
        _checkingConnection = true;
        IsCheckingConnection = !quietly;
        try
        {
            // Asked for, it takes a moment even when the answer is quick, so the spinner reads as trying.
            var reachable = await Pace.AtLeast(ModalHttp.CanReachAsync(ConnectionCheckUrl, TimeSpan.FromSeconds(6)),
                quietly ? TimeSpan.Zero : Pace.Skeleton);
            if (!IsOffline) return;
            if (!reachable)
            {
                DiagnoseOffline(); // the Wi-Fi may have come back without the internet, or the other way round
                if (!quietly) _services.Toasts.Info("Still no connection", "Discover loads by itself once you're back online.");
                return;
            }
            StopWatchingConnection();
            if (!ModalHttp.HasNetwork) _networkHintWrong = true; // or the next search would come straight back here
            if (quietly && OfflineGamePlaying) IsBackOnline = true;
            else ShowOnline();
        }
        finally
        {
            _checkingConnection = false;
            IsCheckingConnection = false;
        }
    }

    [RelayCommand]
    private void ShowOnline()
    {
        IsBackOnline = false;
        IsOffline = false;
        // Rounds from the last offline visit must not decide the next reconnect prompt.
        SignalTowerPlaying = false;
        HauntedHollowPlaying = false;
        if (IsServers)
        {
            _lastPing = default;
            _ = RefreshServersAsync();
        }
        else if (IsProjects)
        {
            Search();
        }
    }

    public override void OnNavigatedFrom()
    {
        base.OnNavigatedFrom();
        StopWatchingConnection();
    }

    /// <summary>Modpacks become a new instance, so there's no instance to pick (or filter by) for them.</summary>
    public bool IsModpacks => SelectedCategory.Type == ContentType.Modpack;

    public bool ShowTargetPicker => (IsProjects && !IsModpacks) || (IsServers && !IsModrinthServers);

    /// <summary>Plugins go into one of the servers (Paper or Purpur), so the picker lists servers there.</summary>
    public bool IsPlugins => SelectedCategory.Type == ContentType.Plugin;

    /// <summary>
    /// Only a module's own tab says something at the top (whose results they are). Modal's own tabs have nothing
    /// there besides the instance picker, where they have one.
    /// </summary>
    public bool ShowHeaderNote => IsModuleTab;

    public string TargetTip => IsServers ? "The instance Play joins with, and Add to instance adds to."
        : IsPlugins ? "The server you're adding to. Results only show plugins made for its software."
        : "The instance you're adding to. Results only show what works in it.";

    // Where the instance picker would be (same size, so nothing shifts).
    public LucideIconKind HeaderNoteIcon => LucideIconKind.Blocks;
    public string HeaderNote => ModuleTabFrom;
    public ContentType ContentType => SelectedCategory.Type ?? ContentType.Mod;
    public bool IsCurseForge => SelectedSource == CurseForge;

    /// <summary>The Servers tab's other list: the servers listed on Modrinth.</summary>
    public bool IsModrinthServers => IsServers && SelectedSource == Modrinth;
    public bool ShowResults => !NeedsCurseForgeKey && !ShowOfflineGame;
    public bool ShowSourcePicker => IsProjects;

    /// <summary>Modrinth / CurseForge where both have this kind of content; Modal / Modrinth for servers.</summary>
    public bool ShowPlatformSwitch => HasSourceChoice && (IsProjects || IsServers);

    public bool ShowSortPicker => IsProjects;

    /// <summary>The offline page has nothing to filter.</summary>
    public bool ShowFiltersButton => !ShowOfflineGame && !IsModules && !IsModuleTab;

    /// <summary>The servers in the results box, once the tab's skeleton has had its moment.</summary>
    public bool ShowServerList => IsServers && !ShowSkeleton && !NoServersMatch;

    /// <summary>Only on the Servers tab: what was typed there stays typed on the other tabs.</summary>
    public bool ShowNoServers => IsServers && !ShowSkeleton && NoServersMatch;

    public bool ShowEmptyResults => IsEmpty && IsProjects && !ShowSkeleton;

    /// <summary>Worlds only come from CurseForge, so there's nothing to choose there.</summary>
    public bool HasSourceChoice => Sources.Count > 1;

    /// <summary>Placeholder cards: on first load, and briefly after every page or tab switch.</summary>
    public bool ShowSkeleton => (IsProjects && IsLoading && Results.Count == 0) || (IsModrinthServers && IsLoading && VisibleServers.Count == 0) || IsWarmingUp;
    public bool ShowList => !ShowSkeleton && IsProjects;

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(IsWarmingUp)) NotifySkeleton();
    }

    private void NotifySkeleton()
    {
        OnPropertyChanged(nameof(ShowSkeleton));
        OnPropertyChanged(nameof(ShowList));
        OnPropertyChanged(nameof(ShowServerList));
        OnPropertyChanged(nameof(ShowNoServers));
        OnPropertyChanged(nameof(ShowModuleList));
        OnPropertyChanged(nameof(ShowModuleResults));
        OnPropertyChanged(nameof(ShowEmptyResults));
    }

    /// <summary>Switching category or platform reads as a short load, like a page switch.</summary>
    private void TabSwitched()
    {
        WarmUp();
        _services.Loading.Pulse();
    }
    public string SearchPlaceholder => IsServers ? "Search servers" : IsModules ? "Search modules"
        : IsModuleTab ? TabModule!.Manifest.Discover?.Placeholder ?? $"Search {SelectedCategory.Title}"
        : $"Search {ContentTypes.Noun(ContentType, 2)}";
    public string EmptyTitle => $"No {ContentTypes.Noun(ContentType, 2)} found";

    /// <summary>Under the empty state: what to try next.</summary>
    public string EmptyText => Filters is { HasActive: true } ? "Try fewer filters, or a different search." : "Try a different search.";

    public string KeyPromptText => SelectedCategory.Type == ContentType.World
        ? "Worlds come from CurseForge, and CurseForge only lets apps search it with a personal API key. Getting one is free and takes about a minute."
        : "CurseForge only lets apps search it with a personal API key. Getting one is free and takes about a minute.";

    private InstanceViewModel? Target => SelectedTarget?.Instance;

    /// <summary>The server picked on the Plugins tab.</summary>
    internal ServerViewModel? TargetServer => SelectedTarget?.Server;

    partial void OnSelectedCategoryChanged(DiscoverCategory value)
    {
        if (!_followingLink) _beforeLink = null; // picked by hand: that's where to stay
        // The open project belongs to the old tab's results (a mod's panel was left over the server list).
        ClosePanel();
        TabSwitched();
        RefreshSources();
        RefreshTargets();
        UpdateKeyState();
        OnPropertyChanged(nameof(KeyPromptText));
        UpdateFilters();
        PlatformNotice = null;
        ErrorText = null;
        OnPropertyChanged(nameof(ShowFiltersButton));
        OnPropertyChanged(nameof(ShowFilterPane));
        OnPropertyChanged(nameof(CanResizeFilters));
        if (value.IsServers)
        {
            ShowServersFromSource();
            return;
        }
        if (value.IsModules)
        {
            ApplyModuleSearch();
            LookForModules();
            return;
        }
        if (value.IsModuleTab)
        {
            ModuleResults.Clear();
            ModuleTabError = null;
            IsModuleTabEmpty = false;
            ResultSummary = "";
            _ = SearchModuleTabAsync(debounce: false);
            return;
        }
        Results.Clear();
        Search();
    }

    partial void OnSelectedTargetChanged(TargetOption? value)
    {
        if (_syncingTargets) return;
        // Each picker keeps its own pick: the instance for most tabs, the server for plugins.
        if (value is { ForPlugins: true } or { Server: not null }) _preferredServer = value.Server;
        else _preferredTarget = value?.Instance;
        _installed = InstalledNow();
        if (Filters is { } set) ApplyTargetTo(set);
        if (IsProjects) Search();
    }

    /// <summary>What counts as installed for the current tab: in the picked instance, or (modpacks) as an instance.</summary>
    private HashSet<(ModSource, string)> InstalledNow() => IsModpacks
        ? _services.Modpacks.Installed()
        : IsPlugins ? TargetServer is { } server ? ServerPlugins.InstalledProjects(server.Model) : new()
        : Target is { } instance ? ModInstaller.InstalledProjects(instance.Model, ContentType) : new();

    partial void OnSelectedSourceChanged(string value)
    {
        OnPropertyChanged(nameof(IsCurseForge));
        OnPropertyChanged(nameof(IsModrinthServers));
        OnPropertyChanged(nameof(ShowTargetPicker));
        OnPropertyChanged(nameof(ShowHeaderNote));
        NotifySkeleton();
        if (_changingSources) return; // the new tab sets itself up
        if (!_followingLink) _beforeLink = null; // picked by hand: that's where to stay
        TabSwitched();
        UpdateKeyState();
        UpdateFilters();
        if (IsServers)
        {
            _serverSource = value;
            RefreshTargets();
            ShowServersFromSource();
        }
        else if (IsProjects) Search();
    }

    partial void OnSelectedSortChanged(SortOption value) => Search();

    partial void OnQueryChanged(string value)
    {
        var link = ProjectAddress.Parse(value);
        // Words again after a link took Discover to the other platform (or tab): back to where it was.
        if (link is null && _beforeLink is { } before)
        {
            _beforeLink = null;
            _followingLink = true;
            if (SelectedCategory != before.Category) SelectedCategory = before.Category;
            if (Sources.Contains(before.Source) && SelectedSource != before.Source) SelectedSource = before.Source;
            _followingLink = false;
        }
        // A project's link on the servers' (or modules') tab: to the tab for its kind of project.
        if (link is not null && (IsServers || IsModules || IsModuleTab))
        {
            _beforeLink ??= (SelectedSource, SelectedCategory);
            _followingLink = true;
            SelectedCategory = LinkCategory(link) ?? Categories.FirstOrDefault(c => c.Type == ContentType.Mod) ?? Categories[0];
            _followingLink = false;
        }
        if (IsModrinthServers) _ = SearchServersAsync(append: false, debounce: true);
        else if (IsServers) ApplyServerFilters(); // the featured list is here already: typing just narrows it
        else if (IsModules) ApplyModuleSearch();
        else if (IsModuleTab) _ = SearchModuleTabAsync(debounce: true);
        else Search(debounce: true);
    }

    partial void OnIsEmptyChanged(bool value) => OnPropertyChanged(nameof(ShowEmptyResults));

    partial void OnNoServersMatchChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowServerList));
        OnPropertyChanged(nameof(ShowNoServers));
    }

    /// <summary>Where each list was left, so coming back from a project's page finds it there.</summary>
    internal Dictionary<string, double> ListOffsets { get; } = new();

    partial void OnIsLoadingChanged(bool value)
    {
        NotifySkeleton();
        UpdateWarmUp();
    }

    // A tab switch keeps its skeleton until that tab's first page has arrived, however long it takes.
    protected override bool IsContentPending => IsLoading && (IsModrinthServers ? VisibleServers.Count == 0 : Results.Count == 0);

    public override void OnNavigatedTo()
    {
        _services.Loading.Pulse(); // Discover's content comes from the internet
        if (IsOffline) WatchConnection();
        RefreshTargets();
        UpdateKeyState();
        LookForModules(); // the Modules tab is there once the library has a module
        if (IsServers)
        {
            if (IsModrinthServers ? VisibleServers.Count == 0 : Servers.All(s => s.IsLoading)) _ = RefreshServersAsync();
            return;
        }
        if (IsModules)
        {
            foreach (var listing in _moduleListings) listing.Refresh();
            ApplyModuleSearch();
            return;
        }
        if (IsModuleTab)
        {
            OnPropertyChanged(nameof(ShowModuleGate));
            OnPropertyChanged(nameof(ShowModuleResults));
            if (ModuleResults.Count == 0) _ = SearchModuleTabAsync(debounce: false);
            return;
        }
        RefreshInstalled();
        if (Results.Count == 0) Search();
    }

    /// <summary>Opens Discover for an instance (or for browsing), optionally on a kind of content and a platform.</summary>
    public void Show(InstanceViewModel? target, ContentType? type, string? source = null)
    {
        _preferredTarget = target;
        if (type is { } t) SelectedCategory = Categories.First(c => c.Type == t);
        if (source is not null && Sources.Contains(source) && SelectedSource != source) SelectedSource = source;
        RefreshTargets();
        SelectedTarget = Targets.FirstOrDefault(o => o.Instance == target) ?? Targets[0];
    }

    /// <summary>Opens the Plugins tab for a server (its Plugins tab's Browse).</summary>
    public void ShowPlugins(ServerViewModel server)
    {
        _preferredServer = server;
        SelectedCategory = Categories.First(c => c.Type == ContentType.Plugin);
        RefreshTargets();
        SelectedTarget = Targets.FirstOrDefault(o => o.Server == server) ?? Targets[0];
    }

    /// <summary>Tidying names was turned on or off (Settings): the results show their names again.</summary>
    public void RefreshNames()
    {
        foreach (var card in ResultCards) card.RefreshTitle();
    }

    private void RefreshInstalled()
    {
        _installed = InstalledNow();
        foreach (var r in ResultCards) r.IsInstalled = _installed.Contains((r.Hit.Source, r.Hit.ProjectId));
    }

    private void RefreshSources()
    {
        var wanted = SelectedCategory.IsServers ? new[] { ModalList, Modrinth } : SelectedCategory.Type switch
        {
            ContentType.World => new[] { CurseForge },
            ContentType.Plugin => new[] { Modrinth },
            _ => new[] { Modrinth, CurseForge },
        };
        if (Sources.SequenceEqual(wanted)) return;
        var previous = SelectedSource;
        var fromServers = Sources.Contains(ModalList);
        // Each keeps its own pick: Modal or Modrinth for servers, the platform everywhere else.
        if (SelectedCategory.IsServers) _projectSource = previous;
        _changingSources = true;
        Sources.Clear();
        foreach (var s in wanted) Sources.Add(s);
        SelectedSource = SelectedCategory.IsServers ? _serverSource
            : fromServers && wanted.Contains(_projectSource) ? _projectSource
            : wanted.Contains(previous) ? previous : wanted[0];
        _changingSources = false;
        OnPropertyChanged(nameof(HasSourceChoice));
        OnPropertyChanged(nameof(ShowPlatformSwitch));
    }

    private string _projectSource = Modrinth;
    private string _serverSource = ModalList;
    private bool _changingSources;

    /// <summary>Mods and shaders need a modded instance; packs, worlds and servers work with any. Plugins go into a server.</summary>
    private void RefreshTargets()
    {
        var options = new List<TargetOption> { new(null, IsServers, ForPlugins: IsPlugins) };
        if (IsPlugins)
            options.AddRange(_services.Servers.All.Where(s => s.HasPlugins).Select(s => new TargetOption(null, Server: s)));
        else
            options.AddRange(_services.InstanceStore.All
                .Where(i => SelectedCategory.Type is not { } type || !ContentTypes.NeedsLoader(type) || i.SupportsMods)
                .Select(i => new TargetOption(i)));

        _syncingTargets = true;
        if (!options.Select(o => (o.Instance, o.Server)).SequenceEqual(Targets.Select(o => (o.Instance, o.Server)))
            || Targets.FirstOrDefault() is not { } first || first.ForServers != IsServers || first.ForPlugins != IsPlugins)
        {
            Targets.Clear();
            foreach (var o in options) Targets.Add(o);
        }
        var wanted = (IsPlugins
            ? Targets.FirstOrDefault(o => o.Server is not null && o.Server == _preferredServer)
            : Targets.FirstOrDefault(o => o.Instance is not null && o.Instance == _preferredTarget)) ?? Targets[0];
        var changed = !Equals(SelectedTarget, wanted);
        SelectedTarget = wanted;
        _syncingTargets = false;

        if (changed) _installed = InstalledNow();
    }

    private void UpdateKeyState() => NeedsCurseForgeKey = IsProjects && IsCurseForge && !_services.CurseForge.IsAvailable;

    private IModProvider Provider => IsCurseForge ? _services.CurseForge : _services.Modrinth;

    private void Search(bool debounce = false) => _ = SearchAsync(append: false, debounce);

    [RelayCommand]
    private Task LoadMoreAsync() => SearchAsync(append: true, debounce: false);

    [RelayCommand]
    private void Retry() => Search();

    private async Task SearchAsync(bool append, bool debounce)
    {
        // A link to the other platform (or another tab's kind of project): there first, even from CurseForge's key
        // prompt. The move searches again, from there.
        if (!append && ProjectAddress.Parse(Query) is { } address
            && MoveForLink(address.Source == ModSource.CurseForge ? CurseForge : Modrinth, LinkCategory(address))) return;
        if (!IsProjects || NeedsCurseForgeKey) return;

        // No way out to the internet: straight to the offline page, rather than waiting for the request to fail (or hang).
        if (!append && !ModalHttp.HasNetwork && !_networkHintWrong)
        {
            _searchCts?.Cancel();
            Results.Clear();
            GoOffline();
            _ = CheckConnectionAsync(quietly: true); // in case the hint is wrong about this PC
            return;
        }

        // Modgrade's malware list, so that Install doesn't have to wait for it
        if (!append) _ = Core.Security.MalwareGuard.ReadyAsync(CancellationToken.None);

        _searchCts?.Cancel();
        var cts = _searchCts = new CancellationTokenSource();
        var ct = cts.Token;
        var type = ContentType;
        // Modpacks bring their own Minecraft version and loader, so the picked instance doesn't narrow them down.
        var target = IsModpacks ? null : Target;

        try
        {
            if (append)
            {
                IsLoadingMore = true;
                if (!Results.Contains(_loadingRows[0])) foreach (var row in _loadingRows) Results.Add(row);
            }
            else
            {
                IsLoading = true;
                _offset = 0;
                // Old results would be misleading while loading: skeletons stand in from the first key typed (and the
                // moment a tab, platform or instance changes), not only once typing has paused.
                Results.Clear();
                ResultSummary = "";
                NotifySkeleton();
            }
            ErrorText = null;
            if (!append && !string.Equals(_platformNoticeFor, Query.Trim(), StringComparison.OrdinalIgnoreCase)) PlatformNotice = null;
            // While typing, the search itself waits for a short pause (so it doesn't ask for every letter).
            if (debounce) await Task.Delay(350, ct);

            // A project's address instead of words: that project, on its own platform (see ShowLinkAsync).
            if (!append && ProjectAddress.Parse(Query) is { } link)
            {
                await ShowLinkAsync(link, ct);
                return;
            }

            // The instance decides version and loader; without one, the filters can.
            var filters = Filters;
            // Unlocked (not for mods), the version picked in the panel wins over the instance's.
            var server = type == ContentType.Plugin ? TargetServer : null;
            var version = filters.VersionLocked ? server?.Config.GameVersion ?? target?.GameVersion : filters.GameVersion;
            var query = new ModSearchQuery(Query.Trim(), version,
                type == ContentType.Mod ? target?.Loader : null, SelectedSort.Sort, _offset, PageSize, type, filters.Build(),
                server is not null ? ServerPlugins.Platforms(server.Software) : null);
            // Loading states stay up for a moment (longer for the next page while scrolling), so they read as loading.
            // The next page while scrolling only shows its skeleton rows; the top bar is for new searches.
            using var busy = append ? null : _services.Loading.Begin();
            // A search takes a second or two; one still going after this has hung (a dropped connection can wait
            // minutes for an answer that won't come), and counts as offline.
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(append ? TimeSpan.FromSeconds(20) : SearchTimeout);
            var page = await Pace.AtLeast(Provider.SearchAsync(query, limit.Token), append ? Pace.MoreRows : Pace.Skeleton);
            if (ct.IsCancellationRequested) return;

            RemoveLoadingRows();
            if (!append) Results.Clear();
            if (IsOffline)
            {
                StopWatchingConnection();
                IsBackOnline = false;
                IsOffline = false;
            }
            var added = page.Hits.Select(hit => new ModResultViewModel(this, hit, _installed.Contains((hit.Source, hit.ProjectId)))).ToList();
            foreach (var card in added) Results.Add(card);
            if (Provider.Source == ModSource.Modrinth)
            {
                _ = LoadAvatarsAsync(added);
                _ = LoadLiveCountsAsync(added);
            }

            if (!append && query.Text.Length > 0 && Provider.Source == ModSource.Modrinth) _services.Taste.Searched(query.Text);
            _offset += page.Consumed; // past what was left out too (see ModSearchPage.Scanned)
            HasMore = page.Consumed == PageSize && _offset < page.TotalHits;
            IsEmpty = !ResultCards.Any();
            var noun = ContentTypes.Noun(type, page.TotalHits);
            ResultSummary = page.TotalHits == 0 ? ""
                : server is not null ? version is null ? $"{Formatting.Count(page.TotalHits)} {noun} for {server.SoftwareName}"
                    : $"{Formatting.Count(page.TotalHits)} {noun} for {server.SoftwareName} {version}"
                : target is null ? $"{Formatting.Count(page.TotalHits)} {noun} on {SelectedSource}"
                : type == ContentType.Mod ? $"{Formatting.Count(page.TotalHits)} {noun} for {target.LoaderName} {target.GameVersion}"
                : version is null ? $"{Formatting.Count(page.TotalHits)} {noun} on {SelectedSource}"
                : $"{Formatting.Count(page.TotalHits)} {noun} for Minecraft {version}";
            if (page.TotalHits > 0 && filters.ActiveCount > 0)
                ResultSummary += filters.ActiveCount == 1 ? " · 1 filter" : $" · {filters.ActiveCount} filters";
            if (!append) _ = CheckPlatformsAsync(query.Text, type, page.Hits, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // superseded by a newer search
        }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;
            // No internet (or no answer at all): the offline page, with its game. Paging further down keeps the list.
            if (!append && (ex is OperationCanceledException || ModalHttp.IsNoConnection(ex)))
            {
                Results.Clear();
                GoOffline();
                return;
            }
            ErrorText = ex is ModPlatformException ? ex.Message : "Search failed. Check your internet connection.";
            if (!append) Results.Clear();
            IsEmpty = false;
            UpdateKeyState();
        }
        finally
        {
            if (ReferenceEquals(_searchCts, cts))
            {
                RemoveLoadingRows();
                IsLoading = false;
                IsLoadingMore = false;
                NotifySkeleton();
            }
        }
    }

    // ------------------------------------------------------------ a project's link

    /// <summary>Where Discover was before a pasted link took it to another platform or tab (null: it's where it was).</summary>
    private (string Source, DiscoverCategory Category)? _beforeLink;

    /// <summary>Discover is moving for a link (or back): the platform and tab changes aren't the player's own picks.</summary>
    private bool _followingLink;

    /// <summary>
    /// A link to a project on Modrinth or CurseForge in the search box: its platform and tab (switching to them, and
    /// back once words are typed again), then that one project as the result.
    /// </summary>
    private async Task ShowLinkAsync(ProjectAddress link, CancellationToken ct)
    {
        var source = link.Source == ModSource.CurseForge ? CurseForge : Modrinth;
        var category = LinkCategory(link);
        if (MoveForLink(source, category)) return; // the move searches again, from there
        if (NeedsCurseForgeKey) return;

        var hit = await link.ResolveAsync(_services.Modrinth, _services.CurseForge, ct);
        if (ct.IsCancellationRequested) return;
        // An address that didn't say what kind it is (modrinth.com/project/…): to its tab, once known.
        // Modrinth files plugins as mods, so a plugin's link stays on the Plugins tab, as a plugin.
        if (hit is not null && link.SaysPlugin) hit = hit with { Type = ContentType.Plugin };
        if (hit is not null && hit.Type != ContentType && Categories.FirstOrDefault(c => c.Type == hit.Type) is { } its && MoveForLink(source, its)) return;

        Results.Clear();
        if (hit is null)
        {
            ResultSummary = "";
            IsEmpty = false;
            ErrorText = $"{SelectedSource} has no project at that link.";
            return;
        }
        Results.Add(new ModResultViewModel(this, hit, _installed.Contains((hit.Source, hit.ProjectId))));
        HasMore = false;
        IsEmpty = false;
        ResultSummary = $"The project at that link, on {SelectedSource}";
    }

    /// <summary>The tab a link's kind of project goes on (null: the link doesn't say).</summary>
    private DiscoverCategory? LinkCategory(ProjectAddress link) => link.SaysPlugin
        ? Categories.FirstOrDefault(c => c.Type == ContentType.Plugin)
        : link.Type is { } type ? Categories.FirstOrDefault(c => c.Type == type) : null;

    /// <summary>To the link's platform and tab, remembering where Discover was; true if it had to move.</summary>
    private bool MoveForLink(string source, DiscoverCategory? category)
    {
        var moveCategory = category is not null && category != SelectedCategory;
        var moveSource = SelectedSource != source;
        if (!moveCategory && !moveSource) return false;
        _beforeLink ??= (SelectedSource, SelectedCategory);
        _followingLink = true;
        if (moveCategory) SelectedCategory = category!;
        if (SelectedSource != source && Sources.Contains(source)) SelectedSource = source;
        _followingLink = false;
        Search();
        return true;
    }

    // ------------------------------------------------------------ only on one platform

    /// <summary>
    /// "‘Sodium’ might only be on Modrinth": shown above the results when the project searched for by name turns up on
    /// this platform but not the other one (or the other way around).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPlatformNotice))]
    private string? _platformNotice;

    /// <summary>The project is only on the other platform: the notice offers to switch there.</summary>
    [ObservableProperty] private bool _platformNoticeOffersSwitch;

    public bool HasPlatformNotice => PlatformNotice is not null;

    private string? _platformNoticeFor;

    // What each platform found for a name alone, so typing back and forth doesn't ask again.
    private readonly Dictionary<(ModSource, ContentType, string), IReadOnlyList<ModSearchHit>> _otherPlatformHits = new();

    [RelayCommand]
    private void SwitchPlatform()
    {
        var other = IsCurseForge ? Modrinth : CurseForge;
        if (Sources.Contains(other)) SelectedSource = other;
    }

    private async Task CheckPlatformsAsync(string text, ContentType type, IReadOnlyList<ModSearchHit> hits, CancellationToken ct)
    {
        _platformNoticeFor = text;
        PlatformNotice = null;
        PlatformNoticeOffersSwitch = false;
        // Only a search for something specific says anything about where a project is.
        if (PlatformMatch.Normalize(text).Length < 3 || Sources.Count < 2) return;
        var here = Provider;
        IModProvider there = here.Source == ModSource.Modrinth ? _services.CurseForge : _services.Modrinth;
        if (there.Source == ModSource.CurseForge && !_services.CurseForge.IsAvailable) return;

        try
        {
            var matchThere = PlatformMatch.Best(text, await UnfilteredAsync(there, text, type, ct));
            // The results here may hide it behind the version or filters; then it's looked for without them too.
            var matchHere = PlatformMatch.Best(text, hits);
            if (matchHere is null && matchThere is not null)
                matchHere = PlatformMatch.Best(text, await UnfilteredAsync(here, text, type, ct));
            if (ct.IsCancellationRequested) return;

            if (matchHere is not null && matchThere is null)
            {
                PlatformNotice = $"‘{matchHere.Title}’ might only be available on {SourceName(here.Source)}.";
            }
            else if (matchHere is null && matchThere is not null)
            {
                PlatformNotice = $"‘{matchThere.Title}’ might only be available on {SourceName(there.Source)}.";
                PlatformNoticeOffersSwitch = true;
            }
        }
        catch (Exception)
        {
            // Not knowing is fine: there's simply no notice.
        }
    }

    /// <summary>A platform's top hits for the text alone: no version, loader or filters.</summary>
    private async Task<IReadOnlyList<ModSearchHit>> UnfilteredAsync(IModProvider provider, string text, ContentType type, CancellationToken ct)
    {
        var key = (provider.Source, type, PlatformMatch.Normalize(text));
        if (_otherPlatformHits.TryGetValue(key, out var hits)) return hits;
        hits = (await provider.SearchAsync(new ModSearchQuery(text, null, null, ModSort.Relevance, 0, 10, type), ct)).Hits;
        if (_otherPlatformHits.Count > 200) _otherPlatformHits.Clear();
        _otherPlatformHits[key] = hits;
        return hits;
    }

    private static string SourceName(ModSource source) => source == ModSource.CurseForge ? CurseForge : Modrinth;

    // ------------------------------------------------------------ installing

    /// <param name="targetOverride">Install into this instance rather than the one picked in Discover.</param>
    internal async Task InstallAsync(ModResultViewModel result, string? versionId = null, InstanceViewModel? targetOverride = null)
    {
        var type = result.Hit.Type;
        if (result.IsInstalling) return;
        result.IsInstalling = true;
        try
        {
            if (await MalwareBlockedViewModel.StopsAsync(_services, result.Hit, result.Title)) return;
        }
        finally
        {
            result.IsInstalling = false;
        }
        if (type == ContentType.Modpack)
        {
            // A modpack becomes an instance of its own; its progress shows on that instance.
            result.IsInstalling = true;
            try
            {
                var created = await _services.Modpacks.InstallAsync(result.Hit, versionId, new Progress<string>(s => result.InstallStatus = s));
                if (created is not null)
                {
                    result.IsInstalled = true;
                    _services.Taste.Installed(result.Hit);
                }
            }
            finally
            {
                result.IsInstalling = false;
                result.InstallStatus = null;
            }
            return;
        }

        if (type == ContentType.Plugin)
        {
            await InstallPluginAsync(result, versionId);
            return;
        }

        var target = targetOverride ?? Target;
        string? world = null;

        // Browsing (no instance chosen) or a data pack (needs a world): ask where it goes.
        if (target is null || type == ContentType.DataPack)
        {
            var choice = await InstallTargetViewModel.ForInstallAsync(_services, result.Title, type, target);
            if (choice is null) return;
            target = choice.Instance;
            world = choice.World;
        }

        // Resource packs and shaders can go in while the game runs (it picks them up from its menus); anything else
        // waits until it has closed, and nothing goes in while an instance is still being set up.
        if (target.IsPreparing)
        {
            _services.Toasts.Warning($"{target.Name} is getting ready", "Try again once it has finished.");
            return;
        }
        if (target.IsRunning && type is not (ContentType.ResourcePack or ContentType.Shader))
        {
            _services.Toasts.Warning("Close the game first", $"{target.Name} is running.");
            return;
        }

        result.IsInstalling = true;
        try
        {
            var status = new Progress<string>(s => result.InstallStatus = s);
            var outcome = await Task.Run(() => _services.ModInstaller.InstallAsync(
                result.Hit.Source, result.Hit.ProjectId, target.Model, type, world, status, CancellationToken.None, versionId));

            if (Target == target) RefreshInstalled();
            if (targetOverride is not null || Target is null) result.IsInstalled = result.IsInstalled || outcome.Installed.Count > 0;

            if (outcome.Installed.Count > 0)
            {
                ShowInstalledToast(result, type, target, world, outcome);
                _services.Taste.Installed(result.Hit);
            }

            foreach (var (title, url) in outcome.NeedsManualDownload)
            {
                _services.Toasts.Show(ToastKind.Warning, $"{title} needs a manual download",
                    $"Its author doesn't allow downloads through other apps. Download it from the website and drop it into the {ContentTypes.Folder(type)} folder.",
                    "Open page", () => Platform.OpenUrl(url));
            }
        }
        catch (Exception ex)
        {
            if (MalwareBlockedViewModel.ShowFor(ex, _services, BlockedWork.Install, result.Title, result.Hit.IconUrl)) return;
            _services.Toasts.Error($"Couldn't install {result.Title}",
                ex is ModPlatformException ? ex.Message : "Check your internet connection and try again.");
        }
        finally
        {
            result.IsInstalling = false;
            result.InstallStatus = null;
        }
    }

    /// <summary>
    /// A plugin goes into a server: the one picked, or (with none picked) the one asked for. Modal picks the file made for
    /// the server's software and Minecraft version, and brings the plugins it needs.
    /// </summary>
    private async Task InstallPluginAsync(ModResultViewModel result, string? versionId)
    {
        var server = TargetServer ?? await PluginServerViewModel.ShowAsync(_services, result.Title);
        if (server is null) return;
        if (!server.HasPlugins)
        {
            _services.Toasts.Warning($"{server.Name} doesn't run plugins", "Plugins need a Paper or Purpur server.");
            return;
        }

        result.IsInstalling = true;
        try
        {
            var status = new Progress<string>(s => result.InstallStatus = s);
            var outcome = await Task.Run(() => ServerPlugins.InstallAsync(_services.Modrinth, result.Hit.ProjectId, server.Model, versionId,
                status, CancellationToken.None));

            if (TargetServer == server) RefreshInstalled();
            else result.IsInstalled = result.IsInstalled || outcome.Installed.Count > 0;

            if (outcome.Installed.Count > 0)
            {
                var extra = outcome.Installed.Count - 1;
                var what = extra > 0 ? $"Added to {server.Name}, with {extra} {(extra == 1 ? "plugin" : "plugins")} it needs." : $"Added to {server.Name}.";
                var when = server.IsOnline ? "Restart the server to load it." : "It loads the next time the server starts.";
                var versionNote = outcome.MadeForOtherVersion
                    ? $" It isn't marked for Minecraft {server.Config.GameVersion}, but plugins usually keep working."
                    : "";
                _services.Toasts.Show(outcome.MadeForOtherVersion ? ToastKind.Warning : ToastKind.Success, $"Installed {result.Title}",
                    $"{what} {when}{versionNote}", "Open server", () => _services.Navigator?.OpenServer(server));
                _services.Taste.Installed(result.Hit);
            }
            if (outcome.Missing.Count > 0)
                _services.Toasts.Warning($"{result.Title} needs more plugins",
                    $"{string.Join(", ", outcome.Missing.Take(3))} {(outcome.Missing.Count == 1 ? "has" : "have")} no file for {server.SoftwareName}. Find {(outcome.Missing.Count == 1 ? "it" : "them")} elsewhere and add {(outcome.Missing.Count == 1 ? "it" : "them")} on the server's Plugins tab.");
            foreach (var (title, url) in outcome.NeedsManualDownload)
                _services.Toasts.Show(ToastKind.Warning, $"{title} needs a manual download",
                    "Its author doesn't allow downloads through other apps. Download it from the website and add it on the server's Plugins tab.",
                    "Open page", () => Platform.OpenUrl(url));
        }
        catch (Exception ex)
        {
            if (MalwareBlockedViewModel.ShowFor(ex, _services, BlockedWork.Install, result.Title, result.Hit.IconUrl)) return;
            _services.Toasts.Error($"Couldn't install {result.Title}",
                ex is ModPlatformException ? ex.Message : "Check your internet connection and try again.");
        }
        finally
        {
            result.IsInstalling = false;
            result.InstallStatus = null;
        }
    }

    private void ShowInstalledToast(ModResultViewModel result, ContentType type, InstanceViewModel target, string? world,
        ModInstallResult outcome)
    {
        var versionNote = outcome.MadeForOtherVersion
            ? $" It isn't marked for Minecraft {target.GameVersion}, but it usually still works."
            : "";

        switch (type)
        {
            case ContentType.Mod:
                var extra = outcome.Installed.Count - 1;
                _services.Toasts.Success($"Installed {result.Title}",
                    extra > 0 ? $"Plus {extra} required {(extra == 1 ? "dependency" : "dependencies")}." : $"Added to {target.Name}.");
                break;
            case ContentType.ResourcePack:
                _services.Toasts.Success($"Installed {result.Title}",
                    $"Turn it on in {target.Name} under Options → Resource Packs.{versionNote}");
                break;
            case ContentType.Shader when !HasShaderLoader(target):
                _services.Toasts.Show(ToastKind.Warning, $"Installed {result.Title}",
                    $"Shaders need Iris (Fabric, Quilt, NeoForge) or OptiFine, and {target.Name} has neither yet.{versionNote}",
                    "Find Iris", () => FindIris(target));
                break;
            case ContentType.Shader:
                _services.Toasts.Success($"Installed {result.Title}", $"Pick it in Video Settings → Shader Packs.{versionNote}");
                break;
            case ContentType.DataPack:
                _services.Toasts.Success($"Installed {result.Title}", $"Added to the world \"{world}\". It loads next time you open it.{versionNote}");
                break;
            case ContentType.World:
                _services.Toasts.Show(ToastKind.Success, $"Installed {result.Title}",
                    $"It's in {target.Name}'s Singleplayer list.{versionNote}", "Play", () => _ = target.PlayCommand.ExecuteAsync(null));
                break;
        }
    }

    /// <summary>Whether the instance has a mod that loads shader packs.</summary>
    private static bool HasShaderLoader(InstanceViewModel target)
    {
        if (!Directory.Exists(target.Model.ModsDirectory)) return false;
        return Directory.EnumerateFiles(target.Model.ModsDirectory, "*.jar").Select(Path.GetFileName)
            .Any(f => f!.Contains("iris", StringComparison.OrdinalIgnoreCase)
                      || f.Contains("oculus", StringComparison.OrdinalIgnoreCase)
                      || f.Contains("optifine", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Jumps to the Mods tab searching for the shader loader that fits the instance.</summary>
    private void FindIris(InstanceViewModel target)
    {
        SelectedSource = Modrinth;
        Show(target, ContentType.Mod);
        Query = target.Loader == Core.Loaders.LoaderType.Forge ? "Oculus" : "Iris Shaders";
        _services.Navigator?.OpenDiscover(target);
    }

    // ------------------------------------------------------------ servers

    private DateTime _lastPing = DateTime.MinValue;

    /// <summary>
    /// Pings every server. Statuses are kept between visits and refreshing is limited to every 20 seconds:
    /// networks rate-limit status requests and stop answering an address that asks too often.
    /// </summary>
    [RelayCommand]
    private async Task RefreshServersAsync()
    {
        if (IsModrinthServers)
        {
            await SearchServersAsync(append: false, debounce: false);
            return;
        }
        if (DateTime.UtcNow - _lastPing < TimeSpan.FromSeconds(20) && Servers.Any(s => !s.IsLoading)) return;
        if (!ModalHttp.HasNetwork)
        {
            GoOffline();
            return;
        }
        _lastPing = DateTime.UtcNow;
        _pingCts?.Cancel();
        var cts = _pingCts = new CancellationTokenSource();
        // A dozen at a time: asking every server at once would be a burst that's slower overall (and noisy).
        using var slots = new SemaphoreSlim(12);
        try
        {
            await Task.WhenAll(Servers.Select(async s =>
            {
                await slots.WaitAsync(cts.Token).ConfigureAwait(true);
                try
                {
                    await s.RefreshAsync(cts.Token);
                }
                finally
                {
                    slots.Release();
                }
            }));
        }
        catch (OperationCanceledException)
        {
            return; // a newer refresh took over
        }
        if (cts.IsCancellationRequested) return;
        // Every server silent: most likely it's this PC that's offline, not all of them at once.
        if (Servers.Count > 0 && Servers.All(s => s.IsOffline) && !await ModalHttp.CanReachAsync(ConnectionCheckUrl, TimeSpan.FromSeconds(6)))
        {
            _lastPing = default; // ping again once back
            GoOffline();
            return;
        }
        if (IsOffline && IsServers)
        {
            StopWatchingConnection();
            IsOffline = false;
        }
        ApplyServerFilters();
    }

    // ------------------------------------------------------------ servers listed on Modrinth

    private const int ServerPageSize = 20;
    private int _serverOffset;

    [ObservableProperty] private bool _hasMoreServers;

    /// <summary>The list the switch is on: Modal's own (asked for its status from here), or a search of Modrinth's.</summary>
    private void ShowServersFromSource()
    {
        if (IsModrinthServers)
        {
            _ = SearchServersAsync(append: false, debounce: false);
            return;
        }
        _searchCts?.Cancel();
        IsLoading = false;
        HasMoreServers = false;
        ApplyServerFilters();
        if (Servers.All(s => s.IsLoading)) _ = RefreshServersAsync();
    }

    [RelayCommand]
    private Task LoadMoreServersAsync() => SearchServersAsync(append: true, debounce: false);

    private async Task SearchServersAsync(bool append, bool debounce)
    {
        if (!IsModrinthServers) return;
        if (!append && !ModalHttp.HasNetwork && !_networkHintWrong)
        {
            _searchCts?.Cancel();
            VisibleServers.Clear();
            GoOffline();
            return;
        }
        _searchCts?.Cancel();
        var cts = _searchCts = new CancellationTokenSource();
        var ct = cts.Token;
        try
        {
            if (append)
            {
                IsLoadingMore = true;
            }
            else
            {
                IsLoading = true;
                _serverOffset = 0;
                VisibleServers.Clear();
                NoServersMatch = false;
                ResultSummary = "";
                ErrorText = null;
                NotifySkeleton();
            }
            if (debounce) await Task.Delay(350, ct);
            var filters = Filters;
            var content = filters.PickedIds(FilterGroupKind.ServerContent);
            var query = new ModrinthServerQuery(Query.Trim(),
                filters.Groups.Where(g => g.Kind == FilterGroupKind.Tags && g.SelectedCount > 0).Select(g => (IReadOnlyList<string>)g.Selected.Select(o => o.Id).ToList()).ToList(),
                filters.Picked(FilterGroupKind.ServerStatus, "online"),
                content.Count == 1 ? content[0] : null, // both picked is the same as neither
                filters.PickedIds(FilterGroupKind.ServerSort).FirstOrDefault() ?? "plays",
                _serverOffset, ServerPageSize);
            using var busy = append ? null : _services.Loading.Begin();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(append ? TimeSpan.FromSeconds(20) : SearchTimeout);
            var page = await Pace.AtLeast(_services.Modrinth.SearchServersAsync(query, limit.Token), append ? Pace.MoreRows : Pace.Skeleton);
            if (ct.IsCancellationRequested || !IsModrinthServers) return;
            if (IsOffline)
            {
                StopWatchingConnection();
                IsBackOnline = false;
                IsOffline = false;
            }
            foreach (var server in page.Servers) VisibleServers.Add(new ServerCardViewModel(this, server));
            _serverOffset += ServerPageSize;
            HasMoreServers = page.Servers.Count > 0 && _serverOffset < page.TotalHits;
            NoServersMatch = VisibleServers.Count == 0;
            ResultSummary = page.TotalHits == 1 ? "1 server on Modrinth" : $"{Formatting.Count(page.TotalHits)} servers on Modrinth";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // superseded by a newer search
        }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;
            if (!append && (ex is OperationCanceledException || ModalHttp.IsNoConnection(ex)))
            {
                VisibleServers.Clear();
                GoOffline();
                return;
            }
            ErrorText = ex is ModPlatformException ? ex.Message : "Search failed. Check your internet connection.";
        }
        finally
        {
            if (ReferenceEquals(_searchCts, cts))
            {
                IsLoading = false;
                IsLoadingMore = false;
                NotifySkeleton();
            }
        }
    }

    /// <summary>A server that needs its modpack: the instance made from that pack, or (once agreed) a new one.</summary>
    private async Task<InstanceViewModel?> InstanceForPackAsync(ModrinthServer listed)
    {
        if (_services.InstanceStore.All.FirstOrDefault(i => i.Model.Config.ModpackProjectId == listed.PackProjectId) is { } have) return have;
        var pack = listed.PackName ?? "its";
        if (!await ConfirmViewModel.ShowAsync(_services, $"{listed.Name} needs a modpack",
                $"It's played with {pack}. Modal installs that as a new instance, then joins.", "Install and play",
                picture: new(ConfirmAct.Land, BlockArt.FromUrl(listed.IconUrl, BlockArt.For(pack == "its" ? listed.Name : pack))))) return null;
        try
        {
            var hit = (await Task.Run(() => _services.Modrinth.GetProjectsAsync(new[] { listed.PackProjectId! }))).FirstOrDefault();
            if (hit is not null) return await _services.Modpacks.InstallAsync(hit, listed.PackVersionId);
            _services.Toasts.Error($"Couldn't install {pack}", "Modrinth no longer has that modpack.");
        }
        catch (Exception ex) when (ex is ModPlatformException or HttpRequestException)
        {
            _services.Toasts.Error($"Couldn't install {pack}", "Check your internet connection and try again.");
        }
        return null;
    }

    internal async Task PlayServerAsync(ServerCardViewModel server)
    {
        InstanceViewModel? instance;
        if (server.Listed is { PackProjectId: not null } needsPack)
        {
            instance = await InstanceForPackAsync(needsPack);
        }
        else
        {
            // An instance picked at the top is the answer already; Modrinth's list has no picker, so it asks.
            instance = (server.Listed is null ? Target : null)
                       ?? (await InstallTargetViewModel.ForServerAsync(_services, server.Name, null))?.Instance;
        }
        if (instance is null) return;
        if (instance.IsBusy)
        {
            _services.Toasts.Warning("Close the game first", $"{instance.Name} is already running.");
            return;
        }
        try
        {
            ServerDirectory.Add(instance.Model, server.Name, server.Address, server.FaviconBytes);
        }
        catch (Exception ex)
        {
            // Joining still works without the list entry.
            _services.Toasts.Warning("Couldn't add the server to the multiplayer list", ex.Message);
        }
        _services.Navigator?.OpenInstance(instance);
        await _services.Sessions.LaunchAsync(instance, server.Address);
    }

    /// <summary>Puts the server in an instance's multiplayer list, without starting the game.</summary>
    internal async Task AddServerToInstanceAsync(ServerCardViewModel server)
    {
        var instance = (server.Listed is null ? Target : null)
                       ?? (await InstallTargetViewModel.ForServerListAsync(_services, server.Name, null))?.Instance;
        if (instance is null) return;
        try
        {
            var added = ServerDirectory.Add(instance.Model, server.Name, server.Address, server.FaviconBytes);
            if (added) _services.Toasts.Success($"Added {server.Name} to {instance.Name}", "It's in the multiplayer list.");
            else _services.Toasts.Info($"{server.Name} is already in {instance.Name}", "It's in the multiplayer list.");
        }
        catch (Exception ex)
        {
            _services.Toasts.Error($"Couldn't add {server.Name} to {instance.Name}",
                instance.IsBusy ? "Close the game first: it keeps the server list open while it runs." : ex.Message);
        }
    }

    // ------------------------------------------------------------ creators

    private readonly Dictionary<string, string?> _avatars = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Fills in the creators' avatars on a page of Modrinth results (one request, remembered afterwards).</summary>
    private async Task LoadAvatarsAsync(IReadOnlyList<ModResultViewModel> cards)
    {
        var missing = cards.Select(c => c.Hit.Author).Where(a => a.Length > 0 && !_avatars.ContainsKey(a))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (missing.Count > 0)
        {
            try
            {
                var found = await Task.Run(() => _services.Modrinth.GetAvatarsAsync(missing));
                foreach (var name in missing) _avatars[name] = found.TryGetValue(name, out var url) ? url : null;
            }
            catch (Exception)
            {
                return; // the cards work without avatars
            }
        }
        foreach (var card in cards)
            if (_avatars.TryGetValue(card.Hit.Author, out var url)) card.AuthorAvatarUrl = url;
    }

    /// <summary>
    /// Replaces a page of Modrinth results' download counts with the live ones (one request for the page): search
    /// reads an index a few days behind, so the list and the project's page would otherwise disagree.
    /// </summary>
    private async Task LoadLiveCountsAsync(IReadOnlyList<ModResultViewModel> cards)
    {
        try
        {
            var ids = cards.Select(c => c.Hit.ProjectId).Distinct().ToList();
            var live = await Task.Run(() => _services.Modrinth.GetProjectsAsync(ids));
            foreach (var project in live) _services.LiveCounts.Set(ModSource.Modrinth, project.ProjectId, project.Downloads);
        }
        catch (Exception)
        {
            // offline or busy: the listing's numbers stay
        }
    }

    internal void OpenCreator(string usernameOrId) => _services.Navigator?.OpenCreator(usernameOrId);

    // ------------------------------------------------------------ pages

    internal void OpenProject(ModResultViewModel result)
    {
        var from = _services.Navigator?.CurrentPage;
        // Clicking the project that's already open beside the results closes it again.
        if (ReferenceEquals(from, this) && PanelProject is { } open && ReferenceEquals(open.Result, result))
        {
            ClosePanel();
            return;
        }
        _services.Taste.Viewed(result.Hit);
        // From Discover's own list it opens beside the results (unless turned off); from anywhere else, as a page.
        if (UsesPanel && ReferenceEquals(from, this))
        {
            ShowInPanel(result, keepHistory: false);
            return;
        }
        _services.Navigator?.OpenPage(new ProjectDetailViewModel(_services, this, result, from, result.TargetOverride));
    }

    // ------------------------------------------------------------ project panel

    private bool UsesPanel => _services.Settings.Current.DiscoverProjectPanel;

    /// <summary>A result opened from the list goes in the panel beside it (rather than a page of its own).</summary>
    internal bool OpensBesideResults => UsesPanel;

    /// <summary>A result as a full page of its own, whatever the panel setting (Back returns to the results).</summary>
    internal void OpenAsPage(ModResultViewModel result)
    {
        _services.Taste.Viewed(result.Hit);
        if (PanelProject is { } open && ReferenceEquals(open.Result, result))
        {
            ExpandPanel();
            return;
        }
        _services.Navigator?.OpenPage(new ProjectDetailViewModel(_services, this, result, _services.Navigator?.CurrentPage, result.TargetOverride));
    }

    /// <summary>The project shown in the panel on the right, if any.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPanelOpen), nameof(ShowFilterPane), nameof(IsFilterButtonOn), nameof(CanResizeFilters))]
    private ProjectDetailViewModel? _panelProject;

    public bool IsPanelOpen => PanelProject is not null;

    // Projects opened from inside the panel (a version's dependencies): Back returns to the one before.
    private readonly Stack<ProjectDetailViewModel> _panelHistory = new();

    public bool CanGoBackInPanel => _panelHistory.Count > 0;

    public const double MinPanelWidth = 380;
    public const double MaxPanelWidth = 760;

    /// <summary>The panel's width; dragged by the handle on its left edge.</summary>
    [ObservableProperty]
    private double _panelWidth = Math.Clamp(AppServices.Current?.Settings.Current.DiscoverPanelWidth ?? 460, MinPanelWidth, MaxPanelWidth);

    /// <summary>Set by the view: too little room beside the results, so the panel floats over them.</summary>
    [ObservableProperty] private bool _isPanelFloating;

    public void SavePanelWidth()
    {
        _services.Settings.Current.DiscoverPanelWidth = Math.Round(PanelWidth);
        _services.Settings.Save();
    }

    partial void OnPanelProjectChanged(ProjectDetailViewModel? oldValue, ProjectDetailViewModel? newValue)
    {
        if (oldValue is not null) oldValue.Result.IsOpenInPanel = false;
        if (newValue is not null) newValue.Result.IsOpenInPanel = true;
        OnPropertyChanged(nameof(CanGoBackInPanel));
    }

    private void ShowInPanel(ModResultViewModel result, bool keepHistory)
    {
        if (PanelProject is { } open && ReferenceEquals(open.Result, result)) return; // already showing
        if (!keepHistory) _panelHistory.Clear();
        else if (PanelProject is { } current) _panelHistory.Push(current);
        var project = new ProjectDetailViewModel(_services, this, result, this, result.TargetOverride);
        project.WarmUp(); // like a page: skeletons first
        PanelProject = project;
    }

    /// <summary>A dependency opened from a version: in the panel when that's where the version is.</summary>
    internal void OpenDependency(ProjectDetailViewModel from, ModSearchHit hit, InstanceViewModel? target)
    {
        // What a plugin needs is a plugin (Modrinth's API calls it a mod): it goes into the same server, not an instance.
        if (from.Hit.Type == ContentType.Plugin && hit.Type == ContentType.Mod) hit = hit with { Type = ContentType.Plugin };
        if (ReferenceEquals(from, PanelProject) && ReferenceEquals(_services.Navigator?.CurrentPage, this))
        {
            _services.Taste.Viewed(hit);
            ShowInPanel(new ModResultViewModel(this, hit, InstalledFor(hit, target)) { TargetOverride = target }, keepHistory: true);
            return;
        }
        OpenProject(hit, target);
    }

    [RelayCommand]
    private void ClosePanel()
    {
        _panelHistory.Clear();
        PanelProject = null;
    }

    [RelayCommand]
    private void PanelBack()
    {
        if (_panelHistory.Count == 0) return;
        PanelProject = _panelHistory.Pop();
    }

    /// <summary>The panel's project as a full page (Back comes back here, with the panel as it was).</summary>
    [RelayCommand]
    private void ExpandPanel()
    {
        if (PanelProject is { } project) _services.Navigator?.OpenPage(project);
    }

    /// <summary>
    /// Opens a project's page from outside the result list: an instance's Content tab or a version's dependencies.
    /// </summary>
    /// <param name="target">The instance installs should go to (null: the one picked in Discover).</param>
    public void OpenProject(ModSearchHit hit, InstanceViewModel? target = null)
    {
        OpenProject(new ModResultViewModel(this, hit, InstalledFor(hit, target)) { TargetOverride = target });
    }

    private bool InstalledFor(ModSearchHit hit, InstanceViewModel? target)
    {
        var check = target ?? Target;
        if (hit.Type == ContentType.Plugin)
            return TargetServer is { } server && ServerPlugins.InstalledProjects(server.Model).Contains((hit.Source, hit.ProjectId));
        return hit.Type == ContentType.Modpack
            ? _services.Modpacks.Installed().Contains((hit.Source, hit.ProjectId))
            : check is not null && ModInstaller.InstalledProjects(check.Model, hit.Type).Contains((hit.Source, hit.ProjectId));
    }


}
