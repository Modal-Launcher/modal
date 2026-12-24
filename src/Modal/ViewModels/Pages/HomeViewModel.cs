using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Services;
using Modal.ViewModels.Dialogs;

namespace Modal.ViewModels.Pages;

public sealed partial class HomeViewModel : PageViewModel
{
    private readonly AppServices _services;

    public HomeViewModel(AppServices services)
    {
        _services = services;
        Recommendations = new RecommendationsViewModel(services);
        services.InstanceStore.Changed += Update;
        services.InstanceStore.All.CollectionChanged += (_, _) => Update();
        services.Accounts.Changed += () => Dispatcher.UIThread.Post(Update);
        services.InstanceStore.All.CollectionChanged += (_, _) => _ = LoadWorldsAsync();
        services.InstanceStore.Changed += () => _ = LoadWorldsAsync(); // e.g. after playing
        services.Banners.Changed += (instanceId, folder) => Dispatcher.UIThread.Post(() =>
        {
            foreach (var card in _allWorlds.Where(c => c.Instance.Model.Id == instanceId && c.World.Folder == folder)) card.RefreshBanner();
        });
        Halloween.Current.PropertyChanged += (_, _) => Update();
        Christmas.Current.PropertyChanged += (_, _) => Update();
        ModuleCards.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasModuleCards));
        Update();
    }

    // ------------------------------------------------------------ modules

    /// <summary>The cards modules put on Home (Settings › Modules).</summary>
    public ObservableCollection<ModuleCardViewModel> ModuleCards => _services.Modules.Cards;

    public bool HasModuleCards => ModuleCards.Count > 0;

    // ------------------------------------------------------------ worlds

    /// <summary>Cards shown before "Show all".</summary>
    private const int WorldPreview = 6;

    private List<WorldCardViewModel> _allWorlds = new();
    private int _worldsLoad;

    /// <summary>The worlds shown on Home, most recently played first.</summary>
    public ObservableCollection<WorldCardViewModel> Worlds { get; } = new();

    /// <summary>With more than one world, Worlds takes Quick actions' place.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowQuickActions))]
    private bool _showWorlds;

    public bool ShowQuickActions => !ShowWorlds;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WorldsMoreText), nameof(WorldsMoreIcon))]
    private bool _showingAllWorlds;

    public bool HasMoreWorlds => _allWorlds.Count > WorldPreview;
    public string WorldsMoreText => ShowingAllWorlds ? "Show fewer" : $"Show all {_allWorlds.Count}";
    public UI.Icons.LucideIconKind WorldsMoreIcon => ShowingAllWorlds ? UI.Icons.LucideIconKind.ChevronUp : UI.Icons.LucideIconKind.ChevronDown;

    /// <summary>Placeholders while the page warms up (as many as there are cards, up to a row's worth).</summary>
    public IReadOnlyList<int> WorldSkeletons => Enumerable.Range(0, Math.Max(1, Worlds.Count)).ToList(); // one per world about to show

    [RelayCommand]
    private void ToggleAllWorlds()
    {
        ShowingAllWorlds = !ShowingAllWorlds;
        FillWorlds();
    }

    private async Task LoadWorldsAsync()
    {
        var id = ++_worldsLoad;
        _worldsLoading = true;
        // Several instances added at once (an import) are read once, after the last
        await Task.Yield();
        if (id != _worldsLoad) return;
        List<WorldEntry> entries;
        try
        {
            entries = await WorldCatalog.LoadAsync(_services.InstanceStore.All);
        }
        catch (Exception)
        {
            if (id == _worldsLoad) WorldsLoaded();
            return; // Home simply keeps Quick actions
        }
        if (id != _worldsLoad) return;
        WorldsLoaded();

        // Cards that are already there are kept, so their pictures don't reload.
        var existing = _allWorlds.ToDictionary(c => (c.Instance, c.World.Path));
        _allWorlds = entries.Select(e => existing.TryGetValue((e.Instance, e.World.Path), out var card) && card.World == e.World
            ? card
            : new WorldCardViewModel(_services, e)).ToList();
        ShowWorlds = _allWorlds.Count > 1;
        FillWorlds();
        OnPropertyChanged(nameof(HasMoreWorlds));
        OnPropertyChanged(nameof(WorldsMoreText));
    }

    // Many worlds can take a while to read; their skeletons stay until they're there.
    private bool _worldsLoading;
    protected override bool IsContentPending => _worldsLoading;

    private void WorldsLoaded()
    {
        _worldsLoading = false;
        // After the cards below are in place, so the skeletons hand straight over to them.
        Avalonia.Threading.Dispatcher.UIThread.Post(UpdateWarmUp);
    }

    private void FillWorlds()
    {
        var wanted = ShowingAllWorlds ? _allWorlds : _allWorlds.Take(WorldPreview).ToList();
        if (!wanted.SequenceEqual(Worlds))
        {
            Worlds.Clear();
            foreach (var w in wanted) Worlds.Add(w);
        }
        OnPropertyChanged(nameof(WorldSkeletons));
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FeaturedMeta))]
    private InstanceViewModel? _featured;

    /// <summary>
    /// The featured instance's banner (see <see cref="InstanceViewModel.Banner"/>), shown (darkened) behind the hero;
    /// null when it has none.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFeaturedImage))]
    private string? _featuredImage;

    public bool HasFeaturedImage => FeaturedImage is not null;

    /// <summary>"Played 1 hour ago · 38 h played" under the hero's title.</summary>
    public string FeaturedMeta => Featured is not { } f ? ""
        : string.Join("  ·  ", new[] { f.LastPlayedText, f.Model.Config.PlaytimeSeconds >= 60 ? f.PlaytimeText : null }
            .Where(s => !string.IsNullOrEmpty(s)));

    private async Task UseBannerAsync(InstanceViewModel instance)
    {
        await instance.LoadBannerAsync();
        if (Featured == instance) FeaturedImage = instance.Banner;
    }

    /// <summary>"Recommended for you", under Quick actions.</summary>
    public RecommendationsViewModel Recommendations { get; }

    public ObservableCollection<InstanceViewModel> Recent { get; } = new();

    /// <summary>Placeholder cards for the recent instances while the page warms up.</summary>
    public IReadOnlyList<int> RecentSkeletons => Enumerable.Range(0, Recent.Count).ToList();

    [ObservableProperty]
    private bool _hasInstances;

    [ObservableProperty]
    private bool _hasRecent;

    [ObservableProperty]
    private bool _hasAccount;

    [ObservableProperty]
    private string _greeting = "";

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(IsWarmingUp)) Recommendations.IsWarmingUp = IsWarmingUp;
    }

    public override void OnNavigatedTo()
    {
        Update();
        Featured?.Refresh();
        _ = LoadWorldsAsync(); // worlds change while playing
        _ = Recommendations.EnsureAsync();
    }

    private void Update()
    {
        var all = _services.InstanceStore.All;
        Featured = all.FirstOrDefault();
        FeaturedImage = Featured?.Banner;
        if (Featured is { } featured) _ = UseBannerAsync(featured);
        OnPropertyChanged(nameof(FeaturedMeta));
        HasInstances = all.Count > 0;

        var recent = all.Skip(1).Take(6).ToList();
        if (!recent.SequenceEqual(Recent))
        {
            Recent.Clear();
            foreach (var r in recent) Recent.Add(r);
        }
        HasRecent = Recent.Count > 0;
        OnPropertyChanged(nameof(RecentSkeletons));

        var account = _services.Accounts.Active;
        HasAccount = account is not null;
        var hour = DateTime.Now.Hour;
        var timeOfDay = hour < 5 ? "Good evening" : hour < 12 ? "Good morning" : hour < 18 ? "Good afternoon" : "Good evening";
        if (Halloween.Current.IsOn)
        {
            Greeting = account is null ? "Happy Halloween" : $"Happy Halloween, {account.Username}";
            Subtitle = "Pick up where you left off, if you dare.";
        }
        else if (Christmas.Current.IsOn)
        {
            Greeting = account is null ? "Merry Christmas" : $"Merry Christmas, {account.Username}";
            Subtitle = "Pick up where you left off, or start something new.";
        }
        else
        {
            Greeting = account is null ? "Welcome to Modal" : $"{timeOfDay}, {account.Username}";
            Subtitle = "Pick up where you left off, or start something new.";
        }
    }

    [ObservableProperty]
    private string _subtitle = "";

    /// <summary>Halloween: Discover, searching for something spooky.</summary>
    [RelayCommand]
    private void FindSpooky()
    {
        _services.Navigator?.OpenDiscover();
        if (_services.Navigator?.Discover is { } discover) discover.Query = "halloween";
    }

    [RelayCommand]
    private async Task NewInstanceAsync()
    {
        var created = await NewInstanceViewModel.ShowAsync(_services);
        if (created is not null) _services.Navigator?.OpenInstance(created);
    }

    [RelayCommand]
    private Task SignInAsync() => LoginViewModel.ShowAsync(_services);

    [RelayCommand]
    private void ViewAll() => _services.Navigator?.OpenLibrary();

    [RelayCommand]
    private void BrowseMods() => _services.Navigator?.OpenDiscover(Featured?.SupportsMods == true ? Featured : null);
}
