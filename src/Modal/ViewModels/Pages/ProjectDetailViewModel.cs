using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Core.Mods;
using Modal.Services;
using Modal.UI.Icons;

namespace Modal.ViewModels.Pages;

/// <summary>
/// The page of one Modrinth or CurseForge project, laid out like the sites' own: a header with the install button,
/// Description / Gallery / Versions tabs, and a side column with compatibility (which also filters the versions),
/// links, creators and details. Versions can be searched (changelogs included) and opened.
/// Install state is shared with the result card it was opened from.
/// </summary>
public sealed partial class ProjectDetailViewModel : PageViewModel
{
    private const string DescriptionTab = "Description";
    private const string GalleryTab = "Gallery";
    private const string VersionsTab = "Versions";
    private const int VersionPage = 30;
    private const int VisibleGameVersionChips = 10;

    private readonly AppServices _services;
    private readonly DiscoverViewModel _discover;
    private readonly PageViewModel? _returnTo;
    private readonly InstanceViewModel? _target;
    private bool _versionsRequested;
    private int _versionLimit = VersionPage;
    private CancellationTokenSource? _searchDebounce;

    /// <param name="target">The instance to install into; null uses the one picked in Discover.</param>
    public ProjectDetailViewModel(AppServices services, DiscoverViewModel discover, ModResultViewModel result, PageViewModel? returnTo,
        InstanceViewModel? target = null)
    {
        _services = services;
        _discover = discover;
        _returnTo = returnTo;
        _target = target;
        Result = result;
        // Weakly: the result stays in Discover's list long after this page is gone, and a plain handler would keep
        // every project opened from it alive (with all its versions) until the search changes.
        Weak.OnPropertyChanged(Result, this, static (me, e) =>
        {
            if (e.PropertyName == nameof(ModResultViewModel.AuthorAvatarUrl)) me.NotifyCreators();
        });
        _selectedTab = DescriptionTab;
        _isLiked = services.Taste.IsLiked(result.Hit.ProjectId);
        ChannelChips = new[] { "release", "beta", "alpha" }
            .Select(c => new FilterChip(Capitalize(c) + "s", v => v.Channel == c, true, ToggleChannel, isSelected: true))
            .ToList();
        _ = LoadAsync();
    }

    public ModResultViewModel Result { get; }
    public ModSearchHit Hit => Result.Hit;
    private InstanceViewModel? Target => IsPlugin ? null : _target ?? _discover.SelectedTarget?.Instance;

    /// <summary>A plugin goes into a server: the one picked on Discover's Plugins tab.</summary>
    private ServerViewModel? ServerTarget => IsPlugin ? _discover.TargetServer : null;

    private bool IsPlugin => Hit.Type == ContentType.Plugin;

    /// <summary>What Install puts it into: the server's or instance's name.</summary>
    private string? TargetName => ServerTarget?.Name ?? Target?.Name;

    // ------------------------------------------------------------ header

    public string Title => ProjectNames.Show(Details?.Title ?? Hit.Title);

    /// <summary>The longest name the panel beside the results shows in full; longer ones are cut at a word.</summary>
    private const int PanelTitleLength = 40;

    /// <summary>The name in the panel: cut after about 40 characters (at a word, with "…"), as longer ones look odd there.</summary>
    public string PanelTitle
    {
        get
        {
            var title = Title;
            if (title.Length <= PanelTitleLength) return title;
            var space = title.LastIndexOf(' ', PanelTitleLength - 1);
            var cut = space >= PanelTitleLength * 2 / 3 ? space : PanelTitleLength - 1;
            return title[..cut].TrimEnd(' ', '-', '–', ':', ',', '|', '&', '+') + "…";
        }
    }

    /// <summary>The whole name, as a tooltip, when the panel cuts it.</summary>
    public string? PanelTitleTip => Title.Length > PanelTitleLength ? Title : null;
    public string Summary => Details?.Summary is { Length: > 0 } s ? s : Hit.Description;
    public bool HasSummary => !string.IsNullOrWhiteSpace(Summary);
    public string? IconUrl => Details?.IconUrl ?? Hit.IconUrl;
    public bool HasNoIcon => IconUrl is null;
    public LucideIconKind PlaceholderIcon => DiscoverViewModel.IconFor(Hit.Type);
    public bool IsModrinth => Hit.Source == ModSource.Modrinth;
    public string SourceName => Hit.Source.ToString();
    public string OpenOnText => $"Open on {SourceName}";
    public string TypeName => ContentTypes.Noun(Hit.Type) switch { var n => char.ToUpperInvariant(n[0]) + n[1..] };
    public string DownloadsText => Formatting.Count(Details?.Downloads ?? _services.LiveCounts.Downloads(Hit));
    public string FollowersText => Details is { Followers: > 0 } d ? Formatting.Count(d.Followers) : "—";
    public string FollowersLabel => Hit.Source == ModSource.CurseForge ? "likes" : "followers";
    public bool HasFollowers => Details is { Followers: > 0 };
    public bool HasUpdated => (Details?.Updated ?? Hit.Updated) is not null;
    public string UpdatedText => (Details?.Updated ?? Hit.Updated) is { } u ? Formatting.Age(u) : "—";
    public string? UpdatedTip => (Details?.Updated ?? Hit.Updated) is { } u ? Formatting.FullDate(u) : null;

    // ------------------------------------------------------------ like

    /// <summary>Liked by the player: kept on this PC, and the strongest signal for "Recommended for you".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LikeTip))]
    private bool _isLiked;

    public string LikeTip => IsLiked ? "Liked: you'll see more like it on Home. Click to unlike." : "Like: Home recommends more like it";

    [RelayCommand]
    private void ToggleLike()
    {
        IsLiked = !IsLiked;
        _services.Taste.SetLiked(Hit, IsLiked);
    }
    public IReadOnlyList<string> Categories => (Details?.Categories ?? Hit.Categories).Take(6).Select(Capitalize).ToList();

    /// <summary>Where Install puts it, under the button.</summary>
    public string? InstallHint => Result.IsModpack ? "Installs as a new instance"
        : TargetName is { } name ? $"Installs to {name}" : null;

    public LucideIconKind InstallHintIcon => Result.IsModpack ? LucideIconKind.PackagePlus : IsPlugin ? LucideIconKind.Server : LucideIconKind.Layers;

    /// <summary>The line under Install shows only when it says where things go.</summary>
    public bool HasInstallHint => Result.IsModpack || TargetName is not null;

    public bool HasCategories => Categories.Count > 0;

    // ------------------------------------------------------------ creators

    /// <summary>The people behind it, main creator first (the one search results credit, then owners and leads).</summary>
    public IReadOnlyList<ProjectMember> Creators
    {
        get
        {
            var members = Details?.Members ?? (IReadOnlyList<ProjectMember>)Array.Empty<ProjectMember>();
            if (members.Count == 0)
            {
                var author = Details?.Author is { Length: > 0 } a ? a : Hit.Author;
                return author.Length == 0 ? Array.Empty<ProjectMember>() : new[] { new ProjectMember(author, "Owner", Result.AuthorAvatarUrl) };
            }
            return members
                .OrderByDescending(m => string.Equals(m.Name, Hit.Author, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(m => m.Role.Contains("owner", StringComparison.OrdinalIgnoreCase)
                                       || m.Role.Contains("lead", StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
    }

    public bool HasCreators => Creators.Count > 0;
    public string CreatorName => Creators.FirstOrDefault()?.Name ?? "";
    public bool HasMoreCreators => Creators.Count > 1;
    public string MoreCreatorsText => HasMoreCreators ? $"and {Creators.Count - 1} more" : "";

    public string? CreatorTip => Creators.FirstOrDefault()?.ProfileTip;

    /// <summary>
    /// The first three people's faces, in the same order as their names (Modrinth has avatars; CurseForge's API doesn't).
    /// Someone without a picture keeps their place, with a person's icon, so a face is never next to the wrong name.
    /// </summary>
    public IReadOnlyList<ProjectMember> CreatorAvatars => IsModrinth ? Creators.Take(3).ToList() : new List<ProjectMember>();
    public bool HasCreatorAvatars => CreatorAvatars.Count > 0;

    private void NotifyCreators()
    {
        foreach (var name in new[] { nameof(Creators), nameof(HasCreators), nameof(CreatorName), nameof(HasMoreCreators),
                     nameof(MoreCreatorsText), nameof(CreatorTip), nameof(CreatorAvatars), nameof(HasCreatorAvatars) })
            OnPropertyChanged(name);
    }

    /// <summary>Opens a creator's Modrinth profile (the main creator when none is given).</summary>
    [RelayCommand]
    private void OpenCreator(ProjectMember? member)
    {
        if (!IsModrinth || (member ?? Creators.FirstOrDefault()) is not { } who) return;
        _services.Navigator?.OpenCreator(who.UserId ?? who.Name);
    }

    // ------------------------------------------------------------ description, gallery, side column

    public string? BodyMarkdown => Details is { BodyIsHtml: false } d ? d.Body : null;
    public string? BodyHtml => Details is { BodyIsHtml: true } d ? d.Body : null;

    // The panel beside the results is short of room: without the description's opening row of linked badges, when there
    // are two or more (DescriptionBadges; a setting). The full page keeps the description as it is.
    public string? PanelBodyMarkdown => BodyMarkdown is { } md ? DescriptionBadges.Trim(md) : null;
    public string? PanelBodyHtml => BodyHtml is { } html ? DescriptionBadges.Trim(html) : null;

    public IReadOnlyList<GalleryItemViewModel> Gallery =>
        Details?.Gallery.Select((g, i) => new GalleryItemViewModel(g, i)).ToList() ?? new List<GalleryItemViewModel>();
    public bool HasGallery => Gallery.Count > 0;

    /// <summary>The "Links" card: source, issues, wiki, Discord, donations.</summary>
    public IReadOnlyList<LinkRow> Links => Details?.Links.Select(l => new LinkRow(LinkIcon(l.Label), l.Label, l.Url)).ToList()
                                           ?? new List<LinkRow>();
    public bool HasLinks => Links.Count > 0;
    // ---- the "Creators" group: everyone, main creator first; eight of them until the rest are asked for

    private const int VisibleMembers = 8;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Members), nameof(HasHiddenMembers))]
    private bool _showsAllMembers;

    public IReadOnlyList<ProjectMember> Members => Details is not { Members.Count: > 0 } ? Array.Empty<ProjectMember>()
        : ShowsAllMembers ? Creators : Creators.Take(VisibleMembers).ToList();
    public bool HasMembers => Members.Count > 0;
    public bool HasHiddenMembers => HasMembers && Members.Count < Creators.Count;
    public string ShowAllMembersText => $"Show all {Creators.Count}";

    [RelayCommand]
    private void ShowAllMembers() => ShowsAllMembers = true;

    /// <summary>The "Details" card in the side column.</summary>
    public IReadOnlyList<InfoRow> Info
    {
        get
        {
            var rows = new List<InfoRow>();
            var d = Details;
            if (d is null) return rows;
            if (d.License is { Length: > 0 } license)
                rows.Add(new InfoRow(LucideIconKind.Scroll, Spelling.Apply("License"), license, Url: d.LicenseUrl));
            if (d.Published is { } published) rows.Add(InfoRow.Date(LucideIconKind.Calendar, "Published", published));
            if (d.Updated is { } updated) rows.Add(InfoRow.Date(LucideIconKind.History, "Updated", updated));
            rows.Add(new InfoRow(LucideIconKind.Download, "Downloads", d.Downloads.ToString("N0")));
            rows.Add(new InfoRow(LucideIconKind.Globe, "Platform", SourceName));
            rows.Add(new InfoRow(LucideIconKind.Tag, "Project ID", d.ProjectId));
            return rows;
        }
    }

    // ------------------------------------------------------------ loading

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(PanelTitle), nameof(PanelTitleTip), nameof(Summary), nameof(IconUrl), nameof(HasNoIcon),
        nameof(DownloadsText), nameof(FollowersText), nameof(HasFollowers), nameof(UpdatedText), nameof(UpdatedTip), nameof(Categories), nameof(HasCategories), nameof(BodyMarkdown), nameof(PanelBodyMarkdown), nameof(PanelBodyHtml),
        nameof(BodyHtml), nameof(Gallery), nameof(HasGallery), nameof(Links), nameof(HasLinks), nameof(Members), nameof(HasMembers), nameof(HasHiddenMembers),
        nameof(ShowAllMembersText), nameof(HasSummary), nameof(HasUpdated), nameof(Info))]
    private ProjectDetails? _details;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowBody))]
    private bool _isLoading = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowBody))]
    private string? _errorText;

    public bool ShowBody => !IsLoading && ErrorText is null;

    // Skeletons stay up until the page (and on Versions, the version list) has actually loaded.
    protected override bool IsContentPending => IsLoading || (SelectedTab == VersionsTab && IsLoadingVersions);

    partial void OnIsLoadingChanged(bool value) => UpdateWarmUp();

    // ------------------------------------------------------------ the selected tab's own short load

    private int _sectionWarmUpId;

    /// <summary>
    /// The selected tab's part of the page shows its skeleton: briefly after a tab switch (or opening and closing a
    /// version), and while the page itself warms up. The header and side column only follow the page.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSectionWarmingUp))]
    private bool _isSwitchingSection;

    public bool IsSectionWarmingUp => IsWarmingUp || IsSwitchingSection;

    private void SectionWarmUp()
    {
        var id = ++_sectionWarmUpId;
        IsSwitchingSection = true;
        Avalonia.Threading.DispatcherTimer.RunOnce(() =>
        {
            if (id == _sectionWarmUpId) IsSwitchingSection = false;
        }, Pace.Skeleton);
    }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(IsWarmingUp)) OnPropertyChanged(nameof(IsSectionWarmingUp));
    }
    partial void OnIsLoadingVersionsChanged(bool value) => UpdateWarmUp();

    private IProjectDetailsProvider Provider =>
        Hit.Source == ModSource.CurseForge ? _services.CurseForge : _services.Modrinth;

    private async Task LoadAsync()
    {
        IsLoading = true;
        ErrorText = null;
        using var _ = _services.Loading.Begin();
        try
        {
            Details = await Pace.AtLeast(Task.Run(() => Provider.GetDetailsAsync(Hit.ProjectId, Hit.Type)), Pace.Skeleton);
            // The page's numbers are live: the card it was opened from (and any other showing it) follows them.
            _services.LiveCounts.Set(Hit.Source, Hit.ProjectId, Details.Downloads, Details.Followers > 0 ? Details.Followers : null);
        }
        catch (Exception ex)
        {
            ErrorText = ex is ModPlatformException ? ex.Message : "Couldn't load this page. Check your internet connection.";
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    private Task RetryAsync() => LoadAsync();

    /// <summary>Coming back to the page (e.g. from a dependency) runs the top bar: its content is from the internet.</summary>
    public override void OnNavigatedTo() => _services.Loading.Pulse();

    partial void OnDetailsChanged(ProjectDetails? value)
    {
        NotifyCreators();
        if (HasGallery && !Tabs.Contains(GalleryTab)) Tabs.Insert(1, GalleryTab);
        BuildCompatibilityChips();
    }

    // ------------------------------------------------------------ tabs

    /// <summary>Description and Versions always; Gallery only when the project has images (as on Modrinth).</summary>
    public ObservableCollection<string> Tabs { get; } = new() { DescriptionTab, VersionsTab };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOverview), nameof(IsVersions), nameof(IsGalleryTab))]
    private string _selectedTab;

    public bool IsOverview => SelectedTab == DescriptionTab;
    public bool IsVersions => SelectedTab == VersionsTab && SelectedVersion is null;
    public bool IsGalleryTab => SelectedTab == GalleryTab;

    partial void OnSelectedTabChanged(string value)
    {
        // A tab switch reads as a short load of that tab only: the header (icon, name, Install) stays as it is.
        SectionWarmUp();
        _services.Loading.Pulse();
        SelectedVersion = null;
        if (value == VersionsTab && !_versionsRequested) _ = LoadVersionsAsync();
    }

    // ------------------------------------------------------------ gallery

    [RelayCommand]
    private void OpenImage(GalleryItemViewModel image) =>
        _services.Lightbox.Show(Gallery.Select(g => new LightboxImage(g.Url, g.ThumbnailUrl, g.Title, g.Description, g.Index)),
            image.Index, Title);

    // ------------------------------------------------------------ compatibility (filters the versions)

    public ObservableCollection<FilterChip> GameVersionChips { get; } = new();
    public ObservableCollection<FilterChip> LoaderChips { get; } = new();
    public IReadOnlyList<FilterChip> ChannelChips { get; }

    private List<FilterChip> _allGameVersionChips = new();

    public bool HasGameVersions => GameVersionChips.Count > 0;
    public bool HasLoaders => LoaderChips.Count > 0;
    public string? EnvironmentText => Details?.Environment;
    public bool HasEnvironment => EnvironmentText is not null;
    public int HiddenGameVersions => _allGameVersionChips.Count - GameVersionChips.Count;
    public bool HasHiddenGameVersions => HiddenGameVersions > 0;
    public string ShowAllGameVersionsText => $"+{HiddenGameVersions} more";

    public bool HasActiveFilters => _allGameVersionChips.Any(c => c.IsSelected) || LoaderChips.Any(c => c.IsSelected)
                                    || ChannelChips.Any(c => !c.IsSelected);

    /// <summary>
    /// Minecraft versions as chips, newest first: one per minor line ("1.21.x" when several patches are supported,
    /// the exact version when only one is). Snapshots are left out, as on Modrinth. Loaders are clickable when
    /// there's more than one to choose from.
    /// </summary>
    private void BuildCompatibilityChips()
    {
        var releases = (Details?.GameVersions ?? Array.Empty<string>())
            .Where(v => System.Text.RegularExpressions.Regex.IsMatch(v, @"^\d+(\.\d+)+$"))
            .Select(v => (Text: v, Parsed: System.Version.TryParse(v.Count(c => c == '.') == 1 ? v + ".0" : v, out var p) ? p : null))
            .Where(v => v.Parsed is not null)
            .ToList();
        _allGameVersionChips = releases
            .GroupBy(v => (v.Parsed!.Major, v.Parsed.Minor))
            .OrderByDescending(g => g.Key.Major).ThenByDescending(g => g.Key.Minor)
            .Select(g =>
            {
                var (major, minor) = g.Key;
                var line = $"{major}.{minor}";
                return g.Count() > 1
                    ? new FilterChip(line + ".x", v => v.GameVersions.Any(gv => gv == line || gv.StartsWith(line + ".", StringComparison.Ordinal)),
                        true, ToggleChip)
                    : new FilterChip(g.First().Text, v => v.GameVersions.Contains(g.First().Text), true, ToggleChip);
            })
            .ToList();
        GameVersionChips.Clear();
        foreach (var chip in _allGameVersionChips.Take(VisibleGameVersionChips)) GameVersionChips.Add(chip);

        var loaders = Details?.Loaders ?? Array.Empty<string>();
        LoaderChips.Clear();
        foreach (var loader in loaders)
            LoaderChips.Add(new FilterChip(Capitalize(loader), v => v.Loaders.Contains(loader, StringComparer.OrdinalIgnoreCase),
                loaders.Count > 1, ToggleChip));

        OnPropertyChanged(nameof(HasGameVersions));
        OnPropertyChanged(nameof(HasLoaders));
        OnPropertyChanged(nameof(EnvironmentText));
        OnPropertyChanged(nameof(HasEnvironment));
        OnPropertyChanged(nameof(HiddenGameVersions));
        OnPropertyChanged(nameof(HasHiddenGameVersions));
        OnPropertyChanged(nameof(ShowAllGameVersionsText));
    }

    [RelayCommand]
    private void ShowAllGameVersions()
    {
        foreach (var chip in _allGameVersionChips.Skip(GameVersionChips.Count)) GameVersionChips.Add(chip);
        OnPropertyChanged(nameof(HiddenGameVersions));
        OnPropertyChanged(nameof(HasHiddenGameVersions));
    }

    private void ToggleChip(FilterChip chip)
    {
        if (!chip.IsClickable) return;
        chip.IsSelected = !chip.IsSelected;
        FiltersChanged();
    }

    private void ToggleChannel(FilterChip chip)
    {
        // At least one channel stays on, or nothing could ever show.
        if (chip.IsSelected && ChannelChips.Count(c => c.IsSelected) == 1) return;
        chip.IsSelected = !chip.IsSelected;
        FiltersChanged();
    }

    [RelayCommand]
    private void ClearFilters()
    {
        foreach (var chip in _allGameVersionChips.Concat(LoaderChips)) chip.IsSelected = false;
        foreach (var chip in ChannelChips) chip.IsSelected = true;
        VersionSearch = "";
        FiltersChanged();
    }

    /// <summary>Filters apply to the Versions tab, so show it.</summary>
    private void FiltersChanged()
    {
        OnPropertyChanged(nameof(HasActiveFilters));
        if (SelectedTab != VersionsTab) SelectedTab = VersionsTab;
        else
        {
            SelectedVersion = null;
            ApplyVersionFilter();
        }
    }

    // ------------------------------------------------------------ versions

    /// <summary>The rows shown so far; more are added while scrolling (see <see cref="LoadMoreVersionsAsync"/>).</summary>
    public ObservableCollection<VersionRowViewModel> Versions { get; } = new();

    /// <summary>Placeholder rows while the versions load.</summary>
    public IReadOnlyList<int> SkeletonRows { get; } = Enumerable.Range(0, 5).ToList();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoVersions), nameof(CanFilterVersions))]
    private bool _isLoadingVersions;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoVersions))]
    private string? _versionsError;

    [ObservableProperty] private bool _isLoadingMoreVersions;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VersionsSummary))]
    private bool _onlyCompatible = true;

    /// <summary>Searches names, numbers, Minecraft versions, loaders and changelogs ("added sheep").</summary>
    [ObservableProperty] private string _versionSearch = "";

    private List<VersionRowViewModel> _allVersions = new();
    private List<VersionRowViewModel> _filtered = new();

    /// <summary>A modpack is its own instance, so there's no instance to be compatible with.</summary>
    public bool HasTarget => TargetName is not null && !Result.IsModpack;
    public string CompatibleLabel => TargetName is { } name ? $"Only versions for {name}" : "";
    public string VersionsSummary => _allVersions.Count == 0 ? ""
        : _allVersions.Count == 1 ? "1 version"
        : _filtered.Count == _allVersions.Count ? $"{_allVersions.Count} versions"
        : $"{_filtered.Count} of {_allVersions.Count} versions";

    public bool HasMoreVersions => _filtered.Count > Versions.Count;

    public bool HasNoVersions => _versionsRequested && !IsLoadingVersions && VersionsError is null && _filtered.Count == 0;

    /// <summary>Known to have no versions at all: nothing to search or narrow.</summary>
    public bool CanFilterVersions => !HasNoVersions || _allVersions.Count > 0;

    // Nothing shown: a project with no versions at all says so, rather than asking to clear filters there aren't.
    public string NoVersionsTitle => _allVersions.Count == 0 ? "No versions yet" : "No versions match";
    public string NoVersionsHint => _allVersions.Count == 0 ? "This project hasn't published any versions." : "Try another search, or clear the filters.";
    public string SearchPlaceholder => Hit.Source == ModSource.Modrinth ? "Search versions and changelogs" : "Search versions";

    partial void OnOnlyCompatibleChanged(bool value) => ApplyVersionFilter();

    partial void OnVersionSearchChanged(string value)
    {
        // A short pause after typing, so long lists don't refilter on every key.
        _searchDebounce?.Cancel();
        var cts = _searchDebounce = new CancellationTokenSource();
        _ = Task.Delay(220, cts.Token).ContinueWith(_ =>
        {
            if (!cts.IsCancellationRequested) ApplyVersionFilter();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private async Task LoadVersionsAsync()
    {
        _versionsRequested = true;
        IsLoadingVersions = true;
        VersionsError = null;
        using var _ = _services.Loading.Begin();
        try
        {
            // Mojang's list (kept on disk) puts the Minecraft versions in order, for ranges like "1.16 – 1.21.4"
            var order = GameOrderAsync();
            var versions = await Pace.AtLeast(Task.Run(() => Provider.GetVersionsAsync(Hit.ProjectId)), Pace.Skeleton);
            var games = await order;
            var target = Target;
            var server = ServerTarget;
            _allVersions = versions.Select(v => new VersionRowViewModel(this, v,
                server is not null ? Fits(v, server) : target is null || Fits(v, target), games)).ToList();
            ApplyVersionFilter();
        }
        catch (Exception ex)
        {
            VersionsError = ex is ModPlatformException ? ex.Message : "Couldn't load the versions.";
            _versionsRequested = false;
        }
        finally
        {
            IsLoadingVersions = false;
        }
    }

    private async Task<IReadOnlyList<string>?> GameOrderAsync()
    {
        try
        {
            var manifest = await _services.Manifest.GetAsync();
            return manifest.Versions.Select(v => v.Id).ToList();
        }
        catch (Exception)
        {
            return null; // no ranges then: the versions are listed newest first instead
        }
    }

    [RelayCommand]
    private Task RetryVersionsAsync() => LoadVersionsAsync();

    private bool Fits(ProjectVersion v, InstanceViewModel target)
    {
        if (v.GameVersions.Count > 0 && !v.GameVersions.Contains(target.GameVersion)) return false;
        if (Hit.Type != ContentType.Mod || v.Loaders.Count == 0) return true;
        var names = ModrinthClient.LoaderNames(target.Loader);
        return v.Loaders.Any(l => names.Contains(l, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>A plugin's version fits a server made for its Minecraft version, on software that runs it.</summary>
    private static bool Fits(ProjectVersion v, ServerViewModel server)
    {
        if (v.GameVersions.Count > 0 && !v.GameVersions.Contains(server.Config.GameVersion)) return false;
        var platforms = Core.Servers.ServerPlugins.Platforms(server.Software);
        return v.Loaders.Count == 0 || v.Loaders.Any(l => platforms.Contains(l, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Rebuilds the list from the filters: instance, chips (any selected one per group), channels and search.</summary>
    private void ApplyVersionFilter()
    {
        var games = _allGameVersionChips.Where(c => c.IsSelected).ToList();
        var loaders = LoaderChips.Where(c => c.IsSelected).ToList();
        var channels = ChannelChips.Where(c => c.IsSelected).ToList();
        var query = VersionSearch.Trim();

        _filtered = _allVersions.Where(v =>
            (!OnlyCompatible || !HasTarget || v.IsCompatible)
            && (games.Count == 0 || games.Any(c => c.Matches(v.Version)))
            && (loaders.Count == 0 || loaders.Any(c => c.Matches(v.Version)))
            && channels.Any(c => c.Matches(v.Version))
            && v.Matches(query)).ToList();

        _versionLimit = VersionPage;
        Versions.Clear();
        foreach (var v in _filtered.Take(_versionLimit)) Versions.Add(v);
        OnPropertyChanged(nameof(VersionsSummary));
        OnPropertyChanged(nameof(HasMoreVersions));

        OnPropertyChanged(nameof(HasNoVersions));
        OnPropertyChanged(nameof(CanFilterVersions));
        OnPropertyChanged(nameof(NoVersionsTitle));
        OnPropertyChanged(nameof(NoVersionsHint));
        OnPropertyChanged(nameof(HasActiveFilters));
    }

    /// <summary>
    /// Infinite scroll: the view calls this near the end of the list. Skeleton rows show for a moment before the
    /// next rows appear, so loading is noticeable.
    /// </summary>
    [RelayCommand]
    private async Task LoadMoreVersionsAsync()
    {
        if (IsLoadingMoreVersions || !HasMoreVersions) return;
        IsLoadingMoreVersions = true; // only the skeleton rows show: no top bar while scrolling
        await Task.Delay(Pace.MoreRows);
        foreach (var v in _filtered.Skip(Versions.Count).Take(VersionPage)) Versions.Add(v);
        IsLoadingMoreVersions = false;
        OnPropertyChanged(nameof(HasMoreVersions));
    }

    internal Task InstallVersionAsync(VersionRowViewModel row) =>
        Result.IsInstalling ? Task.CompletedTask : _discover.InstallAsync(Result, row.Version.Id, _target);

    // ------------------------------------------------------------ one version

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsVersionOpen), nameof(IsVersions))]
    private VersionDetailViewModel? _selectedVersion;

    public bool IsVersionOpen => SelectedVersion is not null;

    /// <summary>
    /// Where each part of the project was left (kept here because its views come and go), separately for the panel and
    /// the full page, whose layouts differ.
    /// </summary>
    internal Dictionary<string, double> ScrollOffsets { get; } = new();

    /// <summary>What's showing, for <see cref="ScrollOffsets"/>: a tab, or one version.</summary>
    internal string ScrollSection => SelectedVersion is { } version ? "version " + version.Version.Id : SelectedTab;

    internal void OpenVersion(VersionRowViewModel row)
    {
        var detail = new VersionDetailViewModel(row);
        SectionWarmUp();
        _services.Loading.Pulse();
        SelectedVersion = detail;
        _ = detail.LoadAsync(this, Provider, Hit.ProjectId);
    }

    [RelayCommand]
    private void CloseVersion()
    {
        SectionWarmUp();
        SelectedVersion = null;
    }

    internal void OpenDependency(ModSearchHit hit) => _discover.OpenDependency(this, hit, _target);

    // ------------------------------------------------------------ actions

    [RelayCommand]
    private void Back()
    {
        if (_returnTo is not null) _services.Navigator?.OpenPage(_returnTo);
        else _services.Navigator?.OpenDiscover();
    }

    [RelayCommand]
    private void OpenWebsite() => Platform.OpenUrl(Details?.WebUrl ?? Hit.WebUrl);

    [RelayCommand]
    private void OpenLink(string url) => Platform.OpenUrl(url);

    internal static string Capitalize(string s) => Formatting.Platform(s); // NeoForge, OptiFine: as their makers write them

    private static LucideIconKind LinkIcon(string label) => label switch
    {
        "Source code" => LucideIconKind.Code,
        "Issues" => LucideIconKind.Bug,
        "Wiki" => LucideIconKind.ScrollText,
        "Discord" => LucideIconKind.MessageCircle,
        _ when label.StartsWith("Donate", StringComparison.Ordinal) => LucideIconKind.Heart,
        _ => LucideIconKind.Link,
    };
}
