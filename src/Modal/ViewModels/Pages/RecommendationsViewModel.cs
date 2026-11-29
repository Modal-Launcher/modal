using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Core.Mods;
using Modal.Core.Recommendations;
using Modal.Services;
using Modal.UI.Icons;

namespace Modal.ViewModels.Pages;

/// <summary>One recommendation on Home.</summary>
public sealed partial class RecommendationCardViewModel : ObservableObject
{
    private readonly RecommendationsViewModel _owner;

    public RecommendationCardViewModel(RecommendationsViewModel owner, Recommendation recommendation, bool iconReady, bool banners)
    {
        _owner = owner;
        Recommendation = recommendation;
        _iconUrl = iconReady ? Hit.IconUrl : null;
        BannerUrl = banners ? recommendation.Project.Banner : null;
        var c = Project.Color ?? 0x5CC8FF;
        TintColor = Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c);
        _glowColor = TintColor;
        if (_iconUrl is { } icon) _ = TakeIconColourAsync(icon);
    }

    /// <summary>
    /// The header without a banner glows in the icon's own colour, worked out here (Modrinth's own colour until then).
    /// </summary>
    [ObservableProperty] private Color _glowColor;

    private async Task TakeIconColourAsync(string icon)
    {
        if (await IconColors.GetAsync(_owner.Services, icon) is { } colour) GlowColor = colour;
    }

    partial void OnIconUrlChanged(string? value)
    {
        if (value is not null) _ = TakeIconColourAsync(value);
    }

    public Recommendation Recommendation { get; }
    public BrowsedProject Project => Recommendation.Project;
    public ModSearchHit Hit => Project.Hit;
    public string Title => ProjectNames.Show(Hit.Title);
    public string Author => Hit.Author;
    public bool HasAuthor => Hit.Author.Length > 0;
    public string Description => Hit.Description;
    // The listing's numbers are a few days old (Modrinth's search index); the live ones replace them once known.
    public string DownloadsText => Formatting.Count(_owner.Services.LiveCounts.Downloads(Hit));
    public string FollowsText => Formatting.Count(_owner.Services.LiveCounts.Follows(Hit, Project.Follows));

    internal void RefreshCounts()
    {
        OnPropertyChanged(nameof(DownloadsText));
        OnPropertyChanged(nameof(FollowsText));
    }
    public string Reason => Recommendation.ReasonText;
    public LucideIconKind TypeIcon => DiscoverViewModel.IconFor(Hit.Type);

    public string TypeName => Hit.Type switch
    {
        ContentType.Modpack => "Modpack",
        ContentType.ResourcePack => "Resource pack",
        _ => "Mod",
    };

    public LucideIconKind ReasonIcon => Recommendation.Reason switch
    {
        ReasonKind.BecauseYouHave or ReasonKind.BecauseYouInstalled => LucideIconKind.Sparkles,
        ReasonKind.BecauseYouViewed => LucideIconKind.Eye,
        ReasonKind.BecauseYouLiked => LucideIconKind.Heart,
        ReasonKind.BecauseYouSearched => LucideIconKind.Search,
        ReasonKind.FromCreator => LucideIconKind.UserRound,
        ReasonKind.YouLikeCategory => LucideIconKind.Heart,
        ReasonKind.FitsInstance => LucideIconKind.Check,
        ReasonKind.Rising => LucideIconKind.TrendingUp,
        _ => LucideIconKind.Flame,
    };

    /// <summary>The instance it works with (beside a check mark), unless the reason already says so.</summary>
    public string? FitText => Recommendation.FitsInstance is { } name && Recommendation.Reason != ReasonKind.FitsInstance ? name : null;

    public string FitTip => $"Works with {Recommendation.FitsInstance}";
    public bool HasFit => FitText is not null;

    /// <summary>The project's own colour, for its card's header and placeholder tile.</summary>
    public Color TintColor { get; }

    public IBrush TileBrush => new SolidColorBrush(Color.FromArgb(0x38, TintColor.R, TintColor.G, TintColor.B));
    public IBrush TintBrush => new SolidColorBrush(TintColor);

    /// <summary>Set once the icon is on this PC: cards never download their own icon (see the prefetcher).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoIcon))]
    private string? _iconUrl;

    public bool HasNoIcon => IconUrl is null;

    /// <summary>The project's featured picture for the card's header (if it has one and banners are on).</summary>
    public string? BannerUrl { get; }

    public bool HasBanner => BannerUrl is not null;

    // ------------------------------------------------------------ installing right from Home

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInstall))]
    private bool _isInstalling;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInstall))]
    private bool _isInstalled;

    [ObservableProperty] private string? _installStatus;

    public bool CanInstall => !IsInstalling && !IsInstalled;

    /// <summary>What Install does: into the instance it suits, or (modpacks) as a new instance.</summary>
    public string InstallTip => Hit.Type == ContentType.Modpack ? "Install as a new instance"
        : Recommendation.FitsInstance is { } name ? $"Install to {name}" : "Install (you'll pick an instance)";

    [RelayCommand]
    private Task InstallAsync() => _owner.InstallAsync(this);

    [RelayCommand]
    private void Open() => _owner.Open(this);

    [RelayCommand]
    private void Dismiss() => _owner.Dismiss(this);

    // ------------------------------------------------------------ right-click menu

    /// <summary>Liked from the card's menu (the same like as on the project's page).</summary>
    public bool IsLiked => _owner.Services.Taste.IsLiked(Hit.ProjectId);

    public string LikeText => IsLiked ? "Unlike" : "Like";

    [RelayCommand]
    private void ToggleLike()
    {
        _owner.Services.Taste.SetLiked(Hit, !IsLiked);
        OnPropertyChanged(nameof(IsLiked));
        OnPropertyChanged(nameof(LikeText));
    }

    /// <summary>The menu reads afresh each time it opens (it may have been liked on the project's page since).</summary>
    public void RefreshLike()
    {
        OnPropertyChanged(nameof(IsLiked));
        OnPropertyChanged(nameof(LikeText));
    }
}

/// <summary>
/// "Recommended for you" on Home: mods, modpacks and resource packs from Modrinth, picked on this PC
/// (<see cref="Recommender"/>), loading more as the page scrolls.
/// <para>
/// Privacy: the listings come from requests that are identical for every player (<see cref="CandidatePool"/>),
/// and icons are downloaded for the whole listing in its own order, never just for the picks, so neither Modrinth
/// nor its image server can tell what was recommended. What Modal learns stays in a local file.
/// </para>
/// </summary>
public sealed partial class RecommendationsViewModel : ObservableObject
{
    private const int Batch = 12;
    private static readonly TimeSpan FeedLifetime = TimeSpan.FromMinutes(30);

    private readonly AppServices _services;
    private readonly IconPrefetcher _icons;
    private readonly Dictionary<string, List<RecommendationCardViewModel>> _waitingForIcon = new(StringComparer.Ordinal);
    private Recommender? _recommender;
    private CancellationTokenSource? _cts;
    private DateTime _builtAt;
    private int _builtForRevision = -1;
    private bool _builtPersonalized;
    private int _seed = Environment.TickCount;
    private int _seenCount;

    public RecommendationsViewModel(AppServices services)
    {
        _services = services;
        _icons = new IconPrefetcher(services.Images);
        _icons.Ready += url => Dispatcher.UIThread.Post(() => IconReady(url));
        // A project's page shows live numbers; its card here follows them.
        services.LiveCounts.Changed += (source, id) =>
        {
            foreach (var card in Items.Where(c => c.Hit.Source == source && c.Hit.ProjectId == id)) card.RefreshCounts();
        };
    }

    internal AppServices Services => _services;

    public ObservableCollection<RecommendationCardViewModel> Items { get; } = new();

    /// <summary>The ranking behind the current feed (diagnostics).</summary>
    public Recommender? Engine => _recommender;

    /// <summary>
    /// Placeholder cards: two full rows for the first batch, one full row while more load. The grid (AdaptiveGrid.Rows)
    /// shows as many as fit across at this size, so there are plenty to pick from.
    /// </summary>
    public IReadOnlyList<int> SkeletonCards { get; } = Enumerable.Range(0, 2 * MaxColumns).ToList();
    public IReadOnlyList<int> MoreSkeletons { get; } = Enumerable.Range(0, MaxColumns).ToList();

    /// <summary>More columns than any window shows (a 4K screen at the smallest interface size fits about 20).</summary>
    private const int MaxColumns = 24;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSkeleton), nameof(ShowCards))]
    private bool _isLoading;

    /// <summary>Home's short warm-up after it opens: the cards hold their skeletons like the rest of the page.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSkeleton), nameof(ShowCards))]
    private bool _isWarmingUp;

    public bool ShowSkeleton => IsLoading || (IsWarmingUp && Items.Count > 0);
    public bool ShowCards => !ShowSkeleton;

    [ObservableProperty] private bool _isLoadingMore;
    [ObservableProperty] private bool _hasMore = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorText;

    public bool HasError => ErrorText is not null;
    public bool IsEnd => !HasMore && Items.Count > 0 && !IsLoadingMore;

    public string Subtitle => _services.Taste.IsPersonalized
        ? "Picked on this PC from what you play, install and look at. Nothing about you leaves it."
        : Spelling.Apply("Popular picks for your versions. Personalized picks are off in Settings.");

    partial void OnHasMoreChanged(bool value) => OnPropertyChanged(nameof(IsEnd));
    partial void OnIsLoadingMoreChanged(bool value) => OnPropertyChanged(nameof(IsEnd));

    /// <summary>Builds the feed the first time Home opens, and again once it's old or the player's taste changed.</summary>
    public Task EnsureAsync()
    {
        var stale = _recommender is null
                    || DateTime.UtcNow - _builtAt > FeedLifetime
                    || _builtPersonalized != _services.Taste.IsPersonalized
                    || _builtForRevision != _services.Taste.Revision;
        return stale && !IsLoading ? BuildAsync() : Task.CompletedTask;
    }

    /// <summary>A fresh set of picks.</summary>
    [RelayCommand]
    private Task RefreshAsync()
    {
        _seed = unchecked(_seed * 31 + 17);
        return BuildAsync();
    }

    private async Task BuildAsync()
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        var ct = cts.Token;
        IsLoading = true;
        ErrorText = null;
        HasMore = true;
        Items.Clear();
        _waitingForIcon.Clear();
        _seenCount = 0;
        OnPropertyChanged(nameof(Subtitle));

        var pool = _services.RecommendationPool;
        var taste = _services.Taste.Snapshot();
        var likes = _services.Taste.Likes.ToList();
        var personalized = _services.Taste.IsPersonalized;
        var revision = _services.Taste.Revision;
        var instances = _services.InstanceStore.All.Select(i => (i.Name, i.Loader, i.GameVersion, i.Model)).ToList();
        var seed = _seed;
        // The listings come from the internet the first time (and every few hours): show the top bar then.
        using var busy = pool.Rounds == 0 ? _services.Loading.Begin() : null;
        try
        {
            var (recommender, first) = await Pace.AtLeast(Task.Run(async () =>
            {
                await pool.EnsureRoundsAsync(1, ct);
                var profiles = instances.Select(i =>
                {
                    var installed = ModInstaller.InstalledRecords(i.Model)
                        .Where(r => r.Source == ModSource.Modrinth)
                        .Select(r => new InstalledProject(r.ProjectId, r.Type, r.Title, r.InstalledAt))
                        .ToList();
                    // The modpack the instance was made from is installed too, so it isn't suggested again
                    if (i.Model.Config.ModpackProjectId is { } pack && i.Model.Config.ModpackSource is null)
                        installed.Add(new InstalledProject(pack, ContentType.Modpack, i.Name, i.Model.Config.Created));
                    return new InstanceProfile(i.Name, i.Loader, i.GameVersion, i.Model.Config.Created,
                        i.Model.Config.LastPlayed, i.Model.Config.PlaytimeSeconds, installed);
                }).ToList();
                var context = new RecommendationContext(profiles, taste, personalized, seed, DateTimeOffset.Now, likes);
                var built = new Recommender(pool.Snapshot(), context);
                return (built, built.Next(Batch));
            }, ct), Pace.Skeleton);
            if (ct.IsCancellationRequested) return;

            _recommender = recommender;
            _builtAt = DateTime.UtcNow;
            _builtPersonalized = personalized;
            _builtForRevision = revision;
            _icons.Enqueue(pool.Snapshot());
            Show(first);
            HasMore = first.Count > 0;
        }
        catch (OperationCanceledException)
        {
            // replaced by a newer build
        }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;
            ErrorText = ex is ModPlatformException ? ex.Message : "Couldn't load recommendations. Check your internet connection.";
            HasMore = false;
        }
        finally
        {
            if (ReferenceEquals(_cts, cts)) IsLoading = false;
        }
    }

    /// <summary>Infinite scroll: the next picks, fetching further listings when the good ones run low.</summary>
    [RelayCommand]
    private async Task LoadMoreAsync()
    {
        if (_recommender is not { } recommender || _cts is not { } cts || IsLoading || IsLoadingMore || !HasMore) return;
        var ct = cts.Token;
        var pool = _services.RecommendationPool;
        var shown = Items.Count;
        IsLoadingMore = true;
        try
        {
            var next = await Pace.AtLeast(Task.Run(async () =>
            {
                // A further page of listings every three batches scrolled: when Modal asks for more depends only
                // on how far the player scrolls, not on what they like (or the pool running dry, as a last resort).
                if ((shown >= Batch * 3 * pool.Rounds || recommender.Remaining < Batch) && pool.CanGrow)
                {
                    var added = await pool.EnsureRoundsAsync(pool.Rounds + 1, ct);
                    recommender.Add(added);
                    _icons.Enqueue(added);
                }
                return recommender.Next(Batch);
            }, ct), Pace.MoreRows);
            if (ct.IsCancellationRequested || !ReferenceEquals(recommender, _recommender)) return;
            Show(next);
            HasMore = next.Count > 0 && (recommender.Remaining > 0 || pool.CanGrow);
        }
        catch (OperationCanceledException)
        {
            // the feed was rebuilt meanwhile
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested)
                _services.Toasts.Error("Couldn't load more recommendations", ex is ModPlatformException ? ex.Message : "Check your internet connection.");
        }
        finally
        {
            IsLoadingMore = false;
        }
    }

    private void Show(IEnumerable<Recommendation> recommendations)
    {
        foreach (var recommendation in recommendations)
        {
            var url = recommendation.Project.Hit.IconUrl;
            var card = new RecommendationCardViewModel(this, recommendation, url is not null && _services.Images.IsOnDisk(url),
                _services.Settings.Current.RecommendationBanners);
            if (url is not null && card.IconUrl is null)
            {
                if (!_waitingForIcon.TryGetValue(url, out var list)) _waitingForIcon[url] = list = new();
                list.Add(card);
            }
            Items.Add(card);
        }
        OnPropertyChanged(nameof(IsEnd));
    }

    private void IconReady(string url)
    {
        if (!_waitingForIcon.Remove(url, out var cards)) return;
        foreach (var card in cards) card.IconUrl = url;
    }

    /// <summary>Called by the view as cards come into sight: those count as shown (once per feed).</summary>
    public void MarkSeen(int count)
    {
        count = Math.Min(count, Items.Count);
        if (count <= _seenCount) return;
        _services.Taste.Seen(Items.Skip(_seenCount).Take(count - _seenCount).Select(c => c.Hit.ProjectId).ToList());
        _seenCount = count;
    }

    internal void Open(RecommendationCardViewModel card)
    {
        _services.Taste.OpenedRecommendation(card.Hit);
        // Mods and packs open ready to install into the instance they suit.
        var target = card.Recommendation.FitsInstance is { } name
            ? _services.InstanceStore.All.FirstOrDefault(i => i.Name == name)
            : null;
        _services.Navigator?.OpenProject(card.Hit, target);
    }

    /// <summary>
    /// Installs without leaving Home: mods and packs go into the instance they suit (or the player picks one),
    /// modpacks become a new instance. Several can install at once.
    /// </summary>
    internal async Task InstallAsync(RecommendationCardViewModel card)
    {
        if (_services.Navigator?.Discover is not { } discover || !card.CanInstall) return;
        var target = card.Hit.Type == ContentType.Modpack || card.Recommendation.FitsInstance is not { } name
            ? null
            : _services.InstanceStore.All.FirstOrDefault(i => i.Name == name);
        var result = new ModResultViewModel(discover, card.Hit, installed: false) { TargetOverride = target };
        result.PropertyChanged += (_, _) =>
        {
            card.IsInstalling = result.IsInstalling;
            card.InstallStatus = result.InstallStatus;
            card.IsInstalled = result.IsInstalled;
        };
        await discover.InstallAsync(result, null, target);
        card.IsInstalling = false;
        card.IsInstalled = result.IsInstalled;
    }

    internal void Dismiss(RecommendationCardViewModel card)
    {
        var index = Items.IndexOf(card);
        if (index < 0) return;
        Items.RemoveAt(index);
        if (index < _seenCount) _seenCount--;
        _services.Taste.Dismissed(card.Hit);
        _services.Toasts.Show(ToastKind.Info, $"Hid {card.Title}", "You'll see fewer like it.", "Undo", () =>
        {
            _services.Taste.Undismissed(card.Hit);
            Items.Insert(Math.Min(index, Items.Count), card);
        });
    }

    /// <summary>
    /// Downloads the icons of every eligible project in the listings, in the listings' order, a few at a time.
    /// Which pictures get fetched is then the same for every player, so the image server can't infer what was
    /// recommended from it. Once on disk, a card shows its icon without any request.
    /// </summary>
    private sealed class IconPrefetcher(ImageCache images)
    {
        private const int Workers = 4;
        private readonly ConcurrentQueue<string> _queue = new();
        private readonly HashSet<string> _queued = new(StringComparer.Ordinal);
        private int _running;

        /// <summary>Raised on a background thread when an icon is on disk.</summary>
        public event Action<string>? Ready;

        public void Enqueue(IEnumerable<BrowsedProject> projects)
        {
            lock (_queued)
            {
                foreach (var p in projects)
                {
                    if (p.Hit.IconUrl is { } url && Recommender.IsEligible(p) && _queued.Add(url)) _queue.Enqueue(url);
                }
            }
            while (Volatile.Read(ref _running) < Workers && !_queue.IsEmpty)
            {
                Interlocked.Increment(ref _running);
                _ = Task.Run(WorkAsync);
            }
        }

        private async Task WorkAsync()
        {
            try
            {
                while (_queue.TryDequeue(out var url))
                {
                    var ready = await images.PrefetchAsync(url, CancellationToken.None);
                    // Forget the URL once the attempt is over: a failed icon must be allowed back on the
                    // queue when the feed is refreshed (or more listings are loaded) later.
                    lock (_queued) _queued.Remove(url);
                    if (ready) Ready?.Invoke(url);
                }
            }
            finally
            {
                Interlocked.Decrement(ref _running);
            }
        }
    }
}
