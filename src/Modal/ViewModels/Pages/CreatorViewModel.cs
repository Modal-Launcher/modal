using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Core.Mods;
using Modal.Services;
using Modal.UI.Icons;

namespace Modal.ViewModels.Pages;

/// <summary>A project on a creator's profile; clicking it opens its page.</summary>
public sealed partial class CreatorProjectViewModel(CreatorViewModel owner, CreatorProject project) : ObservableObject
{
    public CreatorProject Project { get; } = project;
    public ModSearchHit Hit => Project.Hit;
    public string Title => ProjectNames.Show(Hit.Title);
    public string Description => Hit.Description;
    public string? IconUrl => Hit.IconUrl;
    public bool HasNoIcon => Hit.IconUrl is null;
    public LucideIconKind PlaceholderIcon => DiscoverViewModel.IconFor(Hit.Type);
    public string TypeName => CreatorViewModel.TypeTitle(Project.ProjectType, 1);
    public string DownloadsText => Formatting.Count(Hit.Downloads);
    public string FollowersText => Formatting.Count(Project.Followers);
    public string UpdatedText => Hit.Updated is { } u ? "Updated " + Formatting.Relative(u) : "";

    [RelayCommand]
    private void Open() => owner.Open(this);
}

/// <summary>A filter chip above a creator's projects: all of them, or one type, with its count.</summary>
public sealed record CreatorFilter(string Title, string? ProjectType, int Count)
{
    public string CountText => Count.ToString("N0");
}

/// <summary>
/// A Modrinth creator's profile: who they are (avatar, bio, role, when they joined), how far their work has reached
/// (projects, downloads, followers) and everything they've published, filterable by type.
/// </summary>
public sealed partial class CreatorViewModel : PageViewModel
{
    private readonly AppServices _services;
    private readonly DiscoverViewModel _discover;
    private readonly PageViewModel? _returnTo;
    private readonly string _usernameOrId;
    private List<CreatorProjectViewModel> _all = new();

    public CreatorViewModel(AppServices services, DiscoverViewModel discover, string usernameOrId, PageViewModel? returnTo)
    {
        _services = services;
        _discover = discover;
        _usernameOrId = usernameOrId;
        _returnTo = returnTo;
        _ = LoadAsync();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Name), nameof(Username), nameof(ShowUsername), nameof(AvatarUrl), nameof(Bio), nameof(HasBio),
        nameof(RoleText), nameof(HasRole), nameof(JoinedText))]
    private ModrinthUser? _user;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowContent), nameof(ShowSkeleton))]
    private bool _isLoading = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowContent))]
    private string? _errorText;

    public bool ShowSkeleton => IsLoading || IsWarmingUp;
    public bool ShowContent => !ShowSkeleton && ErrorText is null;

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is not (nameof(IsWarmingUp) or nameof(IsLoading) or nameof(ErrorText))) return;
        if (e.PropertyName == nameof(IsWarmingUp))
        {
            OnPropertyChanged(nameof(ShowSkeleton));
            OnPropertyChanged(nameof(ShowContent));
        }
        OnPropertyChanged(nameof(ShowProjectSkeleton));
        OnPropertyChanged(nameof(ShowProjects));
    }

    // ------------------------------------------------------------ who

    public string Name => User?.DisplayName ?? User?.Username ?? _usernameOrId;
    public string Username => "@" + (User?.Username ?? _usernameOrId);
    public bool ShowUsername => User?.DisplayName is { } d && !string.Equals(d, User.Username, StringComparison.OrdinalIgnoreCase);
    public string? AvatarUrl => User?.AvatarUrl;
    public string? Bio => User?.Bio;
    public bool HasBio => !string.IsNullOrWhiteSpace(Bio);
    public string RoleText => User?.Role switch { "admin" => "Modrinth staff", "moderator" => "Moderator", _ => "" };
    public bool HasRole => RoleText.Length > 0;
    public string JoinedText => User?.Joined is { } j ? "Joined " + Formatting.Date(j.LocalDateTime, d => d.MonthYear, "MMMM yyyy") : "";

    // ------------------------------------------------------------ reach

    [ObservableProperty] private string _projectCountText = "0";
    [ObservableProperty] private string _downloadsText = "0";
    [ObservableProperty] private string _followersText = "0";

    // ------------------------------------------------------------ projects

    public ObservableCollection<CreatorFilter> Filters { get; } = new();

    [ObservableProperty] private CreatorFilter? _selectedFilter;

    /// <summary>Filters only show when there's more than one kind of project to choose between.</summary>
    [ObservableProperty] private bool _hasSeveralTypes;

    public ObservableCollection<CreatorProjectViewModel> Projects { get; } = new();

    public bool HasNoProjects => !IsLoading && ErrorText is null && _all.Count == 0;

    /// <summary>Placeholder cards while the profile loads.</summary>
    public IReadOnlyList<int> SkeletonCards { get; } = Enumerable.Range(0, 48).ToList(); // two full rows of the grid (AdaptiveGrid.Rows)

    /// <summary>
    /// A filter was just picked: only the project grid shows its skeleton for a moment; the profile above stays put.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowProjectSkeleton), nameof(ShowProjects))]
    private bool _isSwitching;

    private int _switchId;

    public bool ShowProjectSkeleton => ShowSkeleton || IsSwitching;
    public bool ShowProjects => ShowContent && !IsSwitching;

    partial void OnSelectedFilterChanged(CreatorFilter? value)
    {
        if (!IsLoading)
        {
            var id = ++_switchId;
            IsSwitching = true;
            Avalonia.Threading.DispatcherTimer.RunOnce(() =>
            {
                if (id == _switchId) IsSwitching = false;
            }, Pace.Skeleton);
        }
        Projects.Clear();
        foreach (var p in _all.Where(p => value?.ProjectType is null || p.Project.ProjectType == value.ProjectType)) Projects.Add(p);
    }

    private async Task LoadAsync()
    {
        IsLoading = true;
        ErrorText = null;
        using var _ = _services.Loading.Begin();
        try
        {
            var userTask = Task.Run(() => _services.Modrinth.GetUserAsync(_usernameOrId));
            var projectsTask = Task.Run(() => _services.Modrinth.GetUserProjectsAsync(_usernameOrId));
            await Pace.AtLeast(Task.WhenAll(userTask, projectsTask), Pace.Skeleton);

            User = await userTask ?? throw new ModPlatformException("That Modrinth account no longer exists.");
            _services.Taste.VisitedCreator(User.Username);
            var projects = await projectsTask;
            _all = projects.Select(p => new CreatorProjectViewModel(this, p)).ToList();
            ProjectCountText = projects.Count.ToString("N0");
            DownloadsText = Formatting.Count(projects.Sum(p => p.Hit.Downloads));
            FollowersText = Formatting.Count(projects.Sum(p => p.Followers));

            Filters.Clear();
            Filters.Add(new CreatorFilter("All", null, projects.Count));
            foreach (var group in projects.GroupBy(p => p.ProjectType).OrderByDescending(g => g.Count()))
                Filters.Add(new CreatorFilter(TypeTitle(group.Key, 2), group.Key, group.Count()));
            HasSeveralTypes = Filters.Count > 2;
            SelectedFilter = Filters[0];
        }
        catch (Exception ex)
        {
            ErrorText = ex is ModPlatformException ? ex.Message : "Couldn't load this profile. Check your internet connection.";
        }
        finally
        {
            IsLoading = false;
            OnPropertyChanged(nameof(HasNoProjects));
        }
    }

    [RelayCommand]
    private Task RetryAsync() => LoadAsync();

    public override void OnNavigatedTo() => _services.Loading.Pulse();

    /// <summary>
    /// Projects Modal knows open in Modal; anything else, on Modrinth. One made for mod loaders and for servers opens as
    /// what the player was looking for: a plugin when they came from Discover's Plugins tab.
    /// </summary>
    internal void Open(CreatorProjectViewModel project)
    {
        if (project.Project.ProjectType is not ("mod" or "resourcepack" or "shader" or "datapack" or "modpack" or "plugin"))
            Platform.OpenUrl(project.Hit.WebUrl);
        else if (_discover.IsPlugins && project.Project is { ProjectType: "mod", RunsAsPlugin: true })
            _discover.OpenProject(project.Hit with { Type = ContentType.Plugin });
        else _discover.OpenProject(project.Hit);
    }

    [RelayCommand]
    private void OpenOnModrinth() => Platform.OpenUrl($"https://modrinth.com/user/{User?.Username ?? _usernameOrId}");

    [RelayCommand]
    private void Back()
    {
        if (_returnTo is not null) _services.Navigator?.OpenPage(_returnTo);
        else _services.Navigator?.OpenDiscover();
    }

    internal static string TypeTitle(string projectType, int count) => (projectType, count == 1) switch
    {
        ("mod", true) => "Mod",
        ("mod", false) => "Mods",
        ("resourcepack", true) => "Resource pack",
        ("resourcepack", false) => "Resource packs",
        ("shader", true) => "Shader",
        ("shader", false) => "Shaders",
        ("datapack", true) => "Data pack",
        ("datapack", false) => "Data packs",
        ("modpack", true) => "Modpack",
        ("modpack", false) => "Modpacks",
        ("plugin", true) => "Plugin",
        ("plugin", false) => "Plugins",
        (_, var one) => char.ToUpperInvariant(projectType[0]) + projectType[1..] + (one ? "" : "s"),
    };
}
