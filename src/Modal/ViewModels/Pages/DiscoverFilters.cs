using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Core.Loaders;
using Modal.Core.Mods;
using Modal.Services;
using Modal.UI.Icons;

namespace Modal.ViewModels.Pages;

/// <summary>What a filter group stands for in a search.</summary>
public enum FilterGroupKind
{
    /// <summary>Platform tags: Modrinth tag names or CurseForge category ids.</summary>
    Tags,
    Loaders,

    /// <summary>"client" and "server" (Modrinth).</summary>
    Environment,

    /// <summary>Modrinth's content disclosures, excluded or required.</summary>
    Disclosures,

    /// <summary>The Servers tab's own filters, applied to the featured list on this PC.</summary>
    ServerModes,
    ServerStatus,
    ServerSort,

    /// <summary>What a Modrinth server needs to join: nothing special, or a modpack.</summary>
    ServerContent,
}

/// <summary>One choice in a filter group: a chip that's on or off.</summary>
public sealed partial class FilterOptionViewModel : ObservableObject
{
    private readonly FilterGroupViewModel _group;

    public FilterOptionViewModel(FilterGroupViewModel group, string id, string label, LucideIconKind icon = LucideIconKind.None,
        string? iconUrl = null, LoaderType? loader = null)
    {
        _group = group;
        Id = id;
        Label = label;
        Icon = icon;
        IconUrl = iconUrl;
        Loader = loader;
    }

    /// <summary>The platform's value for it (tag name, category id, loader…).</summary>
    public string Id { get; }
    public string Label { get; }
    public LucideIconKind Icon { get; }
    public bool HasIcon => Icon != LucideIconKind.None && IconUrl is null && Loader is null;

    /// <summary>CurseForge's own category picture.</summary>
    public string? IconUrl { get; }
    public bool HasIconUrl => IconUrl is not null;

    /// <summary>Set for loader chips, which show the loader's colour.</summary>
    public LoaderType? Loader { get; }
    public bool IsLoader => Loader is not null;

    /// <summary>CurseForge sub-categories, offered once this one is picked.</summary>
    public List<FilterOptionViewModel> Children { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsExcluded))]
    private bool _isSelected;

    /// <summary>Picked in a group that leaves its picks out (disclosures): shown crossed out instead of highlighted.</summary>
    public bool IsExcluded => IsSelected && _group.CanExclude && _group.Exclude;

    internal void RefreshExcluded() => OnPropertyChanged(nameof(IsExcluded));

    partial void OnIsSelectedChanged(bool value) => _group.OptionChanged(this, value);

    [RelayCommand]
    private void Toggle() => IsSelected = !IsSelected;

    /// <summary>Turns it on or off without telling the group (used while the group itself changes things).</summary>
    internal void Set(bool value)
    {
#pragma warning disable MVVMTK0034 // on purpose: no change notification back to the group
        _isSelected = value;
#pragma warning restore MVVMTK0034
        OnPropertyChanged(nameof(IsSelected));
    }
}

/// <summary>A section of the filter panel: a titled set of chips.</summary>
public sealed partial class FilterGroupViewModel : ObservableObject
{
    /// <summary>Chips shown before "Show all".</summary>
    private const int Preview = 8;

    private readonly Action _changed;
    private bool _bulk;

    public FilterGroupViewModel(string title, LucideIconKind icon, FilterGroupKind kind, Action changed, bool singleSelect = false,
        bool canMatchAll = false, string? hint = null)
    {
        Title = title;
        Icon = icon;
        Kind = kind;
        SingleSelect = singleSelect;
        CanMatchAll = canMatchAll;
        Hint = hint;
        _changed = changed;
    }

    public FilterGroupViewModel(string title, LucideIconKind icon, FilterGroupKind kind, Action changed, bool canExclude)
        : this(title, icon, kind, changed)
    {
        CanExclude = canExclude;
    }

    public string Title { get; }
    public LucideIconKind Icon { get; }
    public FilterGroupKind Kind { get; }
    public string? Hint { get; }
    public bool HasHint => Hint is not null;

    /// <summary>Exactly one choice at a time (sorting).</summary>
    public bool SingleSelect { get; }

    public List<FilterOptionViewModel> Options { get; } = new();

    /// <summary>What's shown: the first few, plus anything picked further down, until "Show all".</summary>
    public ObservableCollection<FilterOptionViewModel> VisibleOptions { get; } = new();

    /// <summary>Sub-categories of what's picked (CurseForge).</summary>
    public ObservableCollection<FilterOptionViewModel> SubOptions { get; } = new();

    public bool HasSubOptions => SubOptions.Count > 0;

    // ---------------------------------------------------- any / all

    /// <summary>Whether results may need every picked tag instead of any one of them (Modrinth categories).</summary>
    public bool CanMatchAll { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MatchModes), nameof(MatchMode))]
    private bool _matchAll;

    public IReadOnlyList<string> MatchModes { get; } = new[] { "Any", "All" };

    /// <summary>The Any / All switch, as a segmented control's selection.</summary>
    public string MatchMode
    {
        get => MatchAll ? "All" : "Any";
        set => MatchAll = value == "All";
    }

    public bool ShowMatchMode => CanMatchAll && SelectedCount > 1;

    public string MatchHint => MatchAll ? "Results have every tag you pick." : "Results have at least one tag you pick.";

    partial void OnMatchAllChanged(bool value)
    {
        OnPropertyChanged(nameof(MatchHint));
        if (SelectedCount > 1) _changed();
    }

    // ---------------------------------------------------- exclude / only

    /// <summary>Whether the picks can either be left out of results or be required (disclosures).</summary>
    public bool CanExclude { get; }

    /// <summary>Picks are left out of results (on by default); off, results need at least one of them.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InclusionMode), nameof(InclusionHint))]
    private bool _exclude = true;

    public IReadOnlyList<string> InclusionModes { get; } = new[] { "Exclude", "Only" };

    /// <summary>The Exclude / Only switch, as a segmented control's selection.</summary>
    public string InclusionMode
    {
        get => Exclude ? "Exclude" : "Only";
        set => Exclude = value != "Only";
    }

    public string InclusionHint
    {
        get
        {
            var hint = Exclude
                ? "Hides projects that disclose any of what you pick."
                : "Shows only projects that disclose at least one of what you pick.";
            // Modrinth's own caution: the warning is up to each author, so its absence proves nothing.
            if (Exclude && Selected.Any(o => o.Id == "epilepsy_triggers"))
                hint += " A project without the warning isn't guaranteed to be photosensitivity-safe.";
            return hint;
        }
    }

    partial void OnExcludeChanged(bool value)
    {
        foreach (var o in Options) o.RefreshExcluded();
        if (SelectedCount > 0) _changed();
    }

    // ---------------------------------------------------- open / show all

    /// <summary>Sections fold up from their header.</summary>
    [ObservableProperty] private bool _isOpen = true;

    [RelayCommand]
    private void ToggleOpen() => IsOpen = !IsOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MoreText), nameof(MoreIcon))]
    private bool _showingAll;

    public bool HasMore => Options.Count > Preview + 2;

    public string MoreText => ShowingAll ? "Show fewer" : $"Show all {Options.Count}";

    public LucideIconKind MoreIcon => ShowingAll ? LucideIconKind.ChevronUp : LucideIconKind.ChevronDown;

    [RelayCommand]
    private void ToggleMore()
    {
        ShowingAll = !ShowingAll;
        RefreshVisible();
    }

    // ---------------------------------------------------- locking

    /// <summary>Decided by the picked instance (its loader), so the chips can't change.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUnlocked), nameof(HasSelection))]
    private bool _isLocked;

    [ObservableProperty] private string? _lockText;

    public bool IsUnlocked => !IsLocked;

    // ---------------------------------------------------- selection

    public int SelectedCount => Options.Count(o => o.IsSelected) + Options.SelectMany(o => o.Children).Count(c => c.IsSelected);

    /// <summary>A count and Clear show for picks the player can change (not sorting, not what an instance decided).</summary>
    public bool HasSelection => SelectedCount > 0 && !SingleSelect && !IsLocked;

    /// <summary>Off for the panel's first section when nothing sits above it.</summary>
    [ObservableProperty] private bool _showDivider = true;

    public string CountText => SelectedCount.ToString();

    public IEnumerable<FilterOptionViewModel> Selected =>
        Options.Where(o => o.IsSelected).Concat(Options.SelectMany(o => o.Children).Where(c => c.IsSelected));

    public void Add(FilterOptionViewModel option) => Options.Add(option);

    /// <summary>Call after the options are added.</summary>
    public void Ready()
    {
        if (SingleSelect && !Options.Any(o => o.IsSelected) && Options.Count > 0) Options[0].Set(true);
        RefreshVisible();
        OnPropertyChanged(nameof(HasMore));
        OnPropertyChanged(nameof(MoreText));
    }

    internal void OptionChanged(FilterOptionViewModel option, bool selected)
    {
        if (_bulk) return;
        if (SingleSelect)
        {
            if (!selected)
            {
                option.Set(true); // one of them is always picked
                return;
            }
            foreach (var other in Options.Where(o => o != option && o.IsSelected)) other.Set(false);
        }
        // A parent that's turned off takes its sub-categories with it.
        if (!selected) foreach (var child in option.Children.Where(c => c.IsSelected)) child.Set(false);
        RefreshVisible();
        _changed();
    }

    [RelayCommand]
    public void Clear()
    {
        if (SingleSelect || SelectedCount == 0) return;
        _bulk = true;
        foreach (var o in Options)
        {
            o.IsSelected = false;
            foreach (var c in o.Children) c.IsSelected = false;
        }
        _bulk = false;
        RefreshVisible();
        _changed();
    }

    /// <summary>Turns one option off (from the active-filter chips above the results).</summary>
    internal void Remove(FilterOptionViewModel option)
    {
        if (SingleSelect) return;
        option.IsSelected = false;
    }

    private void RefreshVisible()
    {
        var wanted = ShowingAll || !HasMore
            ? Options
            : Options.Take(Preview).Concat(Options.Skip(Preview).Where(o => o.IsSelected)).ToList();
        if (!wanted.SequenceEqual(VisibleOptions))
        {
            VisibleOptions.Clear();
            foreach (var o in wanted) VisibleOptions.Add(o);
        }
        var subs = Options.Where(o => o.IsSelected).SelectMany(o => o.Children).ToList();
        if (!subs.SequenceEqual(SubOptions))
        {
            SubOptions.Clear();
            foreach (var s in subs) SubOptions.Add(s);
        }
        OnPropertyChanged(nameof(HasSubOptions));
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(ShowMatchMode));
        if (CanExclude) OnPropertyChanged(nameof(InclusionHint));
    }
}

/// <summary>A picked filter shown above the results; clicking it removes it.</summary>
public sealed partial class ActiveFilterChip(string label, LucideIconKind icon, Action remove) : ObservableObject
{
    public string Label { get; } = label;
    public LucideIconKind Icon { get; } = icon;
    public bool HasIcon => Icon != LucideIconKind.None;

    [RelayCommand]
    private void Remove() => remove();
}

/// <summary>
/// Everything Discover can narrow results by, for one tab on one platform: the Minecraft version, the loader, the
/// platform's own tags (Modrinth categories, features, resolutions, performance; CurseForge's category tree) and,
/// on Modrinth, where it runs and whether it's open source. Each tab and platform keeps its own filters.
/// </summary>
public sealed partial class DiscoverFiltersViewModel : ObservableObject
{
    private const string AnyVersion = "Any version";

    private readonly AppServices _services;
    private readonly Action _changed;
    private bool _loaded;
    private bool _quiet;

    public DiscoverFiltersViewModel(AppServices services, ContentType? type, bool curseForge, Action changed, bool modrinthServers = false)
    {
        _services = services;
        Type = type;
        IsCurseForge = curseForge;
        IsModrinthServers = modrinthServers;
        _changed = changed;
    }

    public ContentType? Type { get; }
    public bool IsCurseForge { get; }

    /// <summary>The servers listed on Modrinth (searched there), rather than Modal's own list.</summary>
    public bool IsModrinthServers { get; }
    public bool IsServers => Type is null;
    public bool IsModrinth => !IsCurseForge && !IsServers;

    public ObservableCollection<FilterGroupViewModel> Groups { get; } = new();

    public ObservableCollection<ActiveFilterChip> ActiveChips { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActive), nameof(ActiveText))]
    private int _activeCount;

    public bool HasActive => ActiveCount > 0;
    public string ActiveText => ActiveCount.ToString();

    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string? _error;

    // ---------------------------------------------------- version

    public bool ShowVersion => !IsServers;

    public ObservableCollection<string> VersionChoices { get; } = new() { AnyVersion };

    [ObservableProperty] private string _versionChoice = AnyVersion;

    [ObservableProperty] private bool _includeSnapshots;

    /// <summary>The picked instance decides the version (and for mods the loader).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VersionUnlocked), nameof(CanUnlockVersion), nameof(CanRelockVersion))]
    private bool _versionLocked;

    [ObservableProperty] private string? _lockText;

    public bool VersionUnlocked => !VersionLocked;

    // The instance would decide the version, but it was unlocked here (not for mods: they need the instance's own).
    private bool _targetDecides;
    private string? _targetVersion;
    private bool _versionOverridden;

    public bool CanUnlockVersion => VersionLocked && Type != ContentType.Mod;
    public bool CanRelockVersion => _targetDecides && _versionOverridden;

    [RelayCommand]
    private void UnlockVersion()
    {
        if (!CanUnlockVersion) return;
        _versionOverridden = true;
        // Starts from the instance's version so nothing changes until a different one is picked.
        if (_targetVersion is not null && !VersionChoices.Contains(_targetVersion)) VersionChoices.Insert(1, _targetVersion);
        _suppressChange = true;
        VersionChoice = _targetVersion ?? AnyVersion;
        _suppressChange = false;
        UpdateLock();
    }

    [RelayCommand]
    private void RelockVersion()
    {
        _versionOverridden = false;
        UpdateLock();
    }

    private bool _suppressChange;

    private void UpdateLock()
    {
        VersionLocked = _targetDecides && !_versionOverridden;
        OnPropertyChanged(nameof(CanRelockVersion));
        OnPropertyChanged(nameof(GameVersion));
        OnPropertyChanged(nameof(HasVersion));
        RefreshActive();
        Changed();
    }

    /// <summary>The version picked here (null: any), when no instance decides it.</summary>
    public string? GameVersion => VersionLocked || VersionChoice == AnyVersion ? null : VersionChoice;

    partial void OnVersionChoiceChanged(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            // A dropdown clears its selection while its list changes; that isn't a choice.
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (string.IsNullOrEmpty(VersionChoice)) VersionChoice = AnyVersion;
            });
            return;
        }
        if (!_suppressChange) Changed();
    }

    partial void OnIncludeSnapshotsChanged(bool value) => _ = FillVersionsAsync();

    [RelayCommand]
    private void ClearVersion() => VersionChoice = AnyVersion;

    public bool HasVersion => GameVersion is not null;

    // ---------------------------------------------------- open source

    public bool ShowOpenSource => IsModrinth;

    [ObservableProperty] private bool _openSource;

    partial void OnOpenSourceChanged(bool value) => Changed();

    // ---------------------------------------------------- building the panel

    /// <summary>Builds the groups for this tab and platform the first time they're shown.</summary>
    public async Task LoadAsync()
    {
        if (_loaded || IsLoading) return;
        IsLoading = true;
        Error = null;
        _quiet = true;
        try
        {
            if (ShowVersion) await FillVersionsAsync();
            if (IsModrinthServers) await BuildModrinthServerGroupsAsync();
            else if (IsServers) BuildServerGroups();
            else if (IsCurseForge) await BuildCurseForgeGroupsAsync();
            else await BuildModrinthGroupsAsync();
            // Without the version section (Servers), nothing sits above the first group to divide it from.
            if (!ShowVersion && Groups.Count > 0) Groups[0].ShowDivider = false;
            _loaded = true;
        }
        catch (Exception)
        {
            Error = $"Couldn't load {(IsCurseForge ? "CurseForge" : "Modrinth")}'s categories. Check your internet connection.";
        }
        finally
        {
            _quiet = false;
            IsLoading = false;
            RefreshActive();
        }
    }

    [RelayCommand]
    private Task RetryAsync()
    {
        Groups.Clear();
        return LoadAsync();
    }

    private async Task FillVersionsAsync()
    {
        try
        {
            var manifest = await _services.Manifest.GetAsync();
            var wanted = new List<string> { AnyVersion };
            wanted.AddRange(manifest.Versions.Where(v => v.IsRelease || (IncludeSnapshots && v.Type == "snapshot")).Select(v => v.Id));
            var previous = VersionChoice;
            if (wanted.SequenceEqual(VersionChoices)) return;
            var quiet = _quiet;
            _quiet = true;
            // "Any version" stays put (only the versions after it change), so a dropdown showing it keeps showing it.
            while (VersionChoices.Count > 1) VersionChoices.RemoveAt(VersionChoices.Count - 1);
            foreach (var v in wanted.Skip(1)) VersionChoices.Add(v);
            VersionChoice = wanted.Contains(previous) ? previous : AnyVersion;
            OnPropertyChanged(nameof(VersionChoice)); // re-selects it in a dropdown that lost it while the list changed
            _quiet = quiet;
        }
        catch (Exception)
        {
            // Offline with no cached list: "Any version" still works.
        }
    }

    private FilterGroupViewModel NewGroup(string title, LucideIconKind icon, FilterGroupKind kind, bool singleSelect = false,
        bool canMatchAll = false, string? hint = null) => new(title, icon, kind, Changed, singleSelect, canMatchAll, hint);

    private void AddLoaderGroup()
    {
        var group = NewGroup("Loader", LucideIconKind.Layers, FilterGroupKind.Loaders);
        foreach (var loader in new[] { LoaderType.Fabric, LoaderType.Forge, LoaderType.NeoForge, LoaderType.Quilt })
            group.Add(new FilterOptionViewModel(group, loader.ToString(), LoaderInfo.DisplayName(loader), InstanceViewModel.LoaderIcon(loader), loader: loader));
        group.Ready();
        Groups.Add(group);
    }

    private async Task BuildModrinthGroupsAsync()
    {
        var type = Type!.Value;
        var tags = await _services.Modrinth.GetTagsAsync();
        // Data packs are tagged with the mod categories on Modrinth.
        var projectType = type is ContentType.DataPack or ContentType.Plugin ? "mod" : ModrinthClient.ProjectType(type)!;
        IEnumerable<ModrinthTag> Header(string header) => tags.Where(t => t.ProjectType == projectType && t.Header == header);

        void AddTags(string header, string title, LucideIconKind icon, bool canMatchAll = false, string? hint = null,
            Func<IEnumerable<ModrinthTag>, IEnumerable<ModrinthTag>>? order = null)
        {
            var list = Header(header).ToList();
            if (list.Count == 0) return;
            var group = NewGroup(title, icon, FilterGroupKind.Tags, canMatchAll: canMatchAll, hint: hint);
            foreach (var tag in (order ?? (l => l.OrderBy(t => DiscoverTags.Label(t.Name), StringComparer.CurrentCultureIgnoreCase)))(list))
                group.Add(new FilterOptionViewModel(group, tag.Name, DiscoverTags.Label(tag.Name), DiscoverTags.Icon(tag.Name, projectType)));
            group.Ready();
            Groups.Add(group);
        }

        switch (type)
        {
            case ContentType.Mod:
            case ContentType.Modpack:
                AddLoaderGroup();
                AddTags("categories", "Categories", LucideIconKind.Tag, canMatchAll: true);
                AddEnvironment();
                break;
            case ContentType.ResourcePack:
                AddTags("categories", "Categories", LucideIconKind.Tag, canMatchAll: true);
                AddTags("features", "Features", LucideIconKind.Sparkles, canMatchAll: true,
                    hint: "What the pack changes.");
                AddTags("resolutions", "Resolution", LucideIconKind.Grid3x3,
                    hint: "Texture size. 16× is the game's own.", order: l => l.OrderBy(t => DiscoverTags.ResolutionOrder(t.Name)));
                break;
            case ContentType.Shader:
                AddShaderLoaders();
                AddTags("categories", "Style", LucideIconKind.Palette, canMatchAll: true);
                AddTags("features", "Features", LucideIconKind.Sparkles, canMatchAll: true);
                AddTags("performance impact", "Performance impact", LucideIconKind.Gauge,
                    hint: "How hard it is on your graphics card.", order: l => l.OrderBy(t => DiscoverTags.PerformanceOrder(t.Name)));
                break;
            default: // data packs and plugins
                AddTags("categories", "Categories", LucideIconKind.Tag, canMatchAll: true);
                break;
        }
        AddDisclosures();
    }

    /// <summary>
    /// What authors disclose about their projects on Modrinth (the "Details" of a project page there). Only the main
    /// kinds: the specific ones ("AI-generated code", "opt-out telemetry"…) always come with their main kind.
    /// </summary>
    private void AddDisclosures()
    {
        var group = new FilterGroupViewModel("Disclosures", LucideIconKind.ShieldAlert, FilterGroupKind.Disclosures, Changed, canExclude: true);
        foreach (var (id, label, icon) in new[]
                 {
                     ("ai_content", "AI-generated content", LucideIconKind.Bot),
                     ("advertisements", "Advertising", LucideIconKind.Megaphone),
                     ("paid_features", "Paid features", LucideIconKind.CircleDollarSign),
                     ("telemetry", "Telemetry", LucideIconKind.Radar),
                     ("derivative_work", "Derivative content", LucideIconKind.GitFork),
                     ("epilepsy_triggers", "Photosensitivity warning", LucideIconKind.TriangleAlert),
                     ("system_interactions", "External system interactions", LucideIconKind.Network),
                     ("archived", "Archived", LucideIconKind.Archive),
                 })
            group.Add(new FilterOptionViewModel(group, id, label, icon));
        group.Ready();
        Groups.Add(group);
    }

    private void AddEnvironment()
    {
        var group = NewGroup("Environment", LucideIconKind.MonitorCog, FilterGroupKind.Environment,
            hint: "Where it has to be installed to work.");
        group.Add(new FilterOptionViewModel(group, "client", "Client", LucideIconKind.Monitor));
        group.Add(new FilterOptionViewModel(group, "server", "Server", LucideIconKind.Server));
        group.Ready();
        Groups.Add(group);
    }

    private void AddShaderLoaders()
    {
        var group = NewGroup("Shader loader", LucideIconKind.Sun, FilterGroupKind.Tags, hint: "The mod that runs the shader.");
        foreach (var (id, label) in new[] { ("iris", "Iris"), ("optifine", "OptiFine"), ("canvas", "Canvas"), ("vanilla", "Vanilla") })
            group.Add(new FilterOptionViewModel(group, id, label, DiscoverTags.Icon(id, "shader")));
        group.Ready();
        Groups.Add(group);
    }

    private async Task BuildCurseForgeGroupsAsync()
    {
        var type = Type!.Value;
        if (type is ContentType.Mod or ContentType.Modpack) AddLoaderGroup();
        var all = await _services.CurseForge.GetCategoriesAsync(type);
        var group = NewGroup("Categories", LucideIconKind.Tag, FilterGroupKind.Tags,
            hint: all.Any(c => c.ParentId != c.ClassId) ? "Pick one to see its more specific categories." : null);
        var byParent = all.ToLookup(c => c.ParentId);
        foreach (var top in byParent[all.FirstOrDefault()?.ClassId ?? 0])
        {
            var option = new FilterOptionViewModel(group, top.Id.ToString(), top.Name, LucideIconKind.Tag, top.IconUrl);
            foreach (var child in byParent[top.Id])
                option.Children.Add(new FilterOptionViewModel(group, child.Id.ToString(), child.Name, LucideIconKind.Tag, child.IconUrl));
            group.Add(option);
        }
        group.Ready();
        if (group.Options.Count > 0) Groups.Add(group);
    }

    private void BuildServerGroups()
    {
        var modes = NewGroup("Game mode", LucideIconKind.Gamepad2, FilterGroupKind.ServerModes);
        foreach (var tag in Core.Servers.ServerDirectory.Featured.SelectMany(s => s.Tags)
                     .GroupBy(t => t, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
                     .OrderBy(t => t, StringComparer.OrdinalIgnoreCase))
            modes.Add(new FilterOptionViewModel(modes, tag.ToLowerInvariant(), tag, DiscoverTags.ServerIcon(tag)));
        modes.Ready();
        Groups.Add(modes);

        var status = NewGroup("Status", LucideIconKind.Activity, FilterGroupKind.ServerStatus);
        status.Add(new FilterOptionViewModel(status, "online", "Online now", LucideIconKind.Wifi));
        status.Ready();
        Groups.Add(status);

        var sort = NewGroup("Sort by", LucideIconKind.ListFilter, FilterGroupKind.ServerSort, singleSelect: true);
        sort.Add(new FilterOptionViewModel(sort, "players", "Most players", LucideIconKind.Users));
        sort.Add(new FilterOptionViewModel(sort, "ping", "Lowest ping", LucideIconKind.SignalHigh));
        sort.Add(new FilterOptionViewModel(sort, "name", "Name", LucideIconKind.Type));
        sort.Ready();
        Groups.Add(sort);
    }

    private async Task BuildModrinthServerGroupsAsync()
    {
        const string projectType = "minecraft_java_server";
        var tags = await _services.Modrinth.GetTagsAsync();
        foreach (var (header, title, icon) in new[]
                 {
                     ("minecraft_server_gameplay", "Game mode", LucideIconKind.Gamepad2),
                     ("minecraft_server_features", "Features", LucideIconKind.Sparkles),
                     ("minecraft_server_community", "Community", LucideIconKind.Users),
                     ("minecraft_server_meta", "Rules", LucideIconKind.Tag),
                 })
        {
            var list = tags.Where(t => t.ProjectType == projectType && t.Header == header).OrderBy(t => DiscoverTags.Label(t.Name), StringComparer.CurrentCultureIgnoreCase).ToList();
            if (list.Count == 0) continue;
            var group = NewGroup(title, icon, FilterGroupKind.Tags);
            foreach (var tag in list) group.Add(new FilterOptionViewModel(group, tag.Name, DiscoverTags.Label(tag.Name), DiscoverTags.ServerIcon(tag.Name)));
            group.Ready();
            Groups.Add(group);
        }

        var content = NewGroup("Needs", LucideIconKind.Package, FilterGroupKind.ServerContent, singleSelect: false);
        content.Add(new FilterOptionViewModel(content, "vanilla", "Nothing extra", LucideIconKind.Box));
        content.Add(new FilterOptionViewModel(content, "modpack", "A modpack", LucideIconKind.Package));
        content.Ready();
        Groups.Add(content);

        var status = NewGroup("Status", LucideIconKind.Activity, FilterGroupKind.ServerStatus);
        status.Add(new FilterOptionViewModel(status, "online", "Players online now", LucideIconKind.Wifi));
        status.Ready();
        Groups.Add(status);

        var sort = NewGroup("Sort by", LucideIconKind.ListFilter, FilterGroupKind.ServerSort, singleSelect: true);
        sort.Add(new FilterOptionViewModel(sort, "plays", "Most played", LucideIconKind.Play));
        sort.Add(new FilterOptionViewModel(sort, "players", "Most players", LucideIconKind.Users));
        sort.Add(new FilterOptionViewModel(sort, "newest", "Newest", LucideIconKind.Sparkles));
        sort.Add(new FilterOptionViewModel(sort, "updated", "Recently updated", LucideIconKind.History));
        sort.Ready();
        Groups.Add(sort);
    }

    // ---------------------------------------------------- the instance

    /// <summary>
    /// With an instance picked, it decides the version (and for mods the loader); those parts of the panel show
    /// what it decided instead of choices.
    /// </summary>
    public void ApplyTarget(InstanceViewModel? target) => Decide(target?.Name, target?.GameVersion, target?.LoaderName);

    /// <summary>Plugins: the picked server decides the version, as an instance does for everything else.</summary>
    public void ApplyServer(ServerViewModel? server) => Decide(server?.Name, server?.Config.GameVersion, server?.SoftwareName);

    private void Decide(string? name, string? gameVersion, string? loaderName)
    {
        var decides = name is not null && !string.IsNullOrEmpty(gameVersion) && Type is not (null or ContentType.Modpack);
        if (gameVersion != _targetVersion || !decides) _versionOverridden = false;
        _targetDecides = decides;
        _targetVersion = decides ? gameVersion : null;
        VersionLocked = decides && !_versionOverridden;
        OnPropertyChanged(nameof(CanRelockVersion));
        LockText = decides ? $"{name} · Minecraft {gameVersion}" : null;
        foreach (var group in Groups.Where(g => g.Kind == FilterGroupKind.Loaders))
        {
            group.IsLocked = decides && Type == ContentType.Mod;
            group.LockText = group.IsLocked ? $"{loaderName}, from {name}" : null;
        }
        OnPropertyChanged(nameof(GameVersion));
        OnPropertyChanged(nameof(HasVersion));
        RefreshActive();
    }

    // ---------------------------------------------------- results

    /// <summary>The picks as a search's filters (tags, loaders, environment, open source).</summary>
    public SearchFilters Build() => new()
    {
        Tags = Groups.Where(g => g.Kind == FilterGroupKind.Tags && g.SelectedCount > 0)
            .Select(g => new FacetGroup(g.Selected.Select(o => o.Id).ToList(), g.MatchAll)).ToList(),
        Loaders = Groups.Where(g => g.Kind == FilterGroupKind.Loaders && !g.IsLocked)
            .SelectMany(g => g.Selected).Select(o => o.Loader).OfType<LoaderType>().ToList(),
        ClientSide = Picked(FilterGroupKind.Environment, "client"),
        ServerSide = Picked(FilterGroupKind.Environment, "server"),
        OpenSource = OpenSource,
        Disclosures = PickedIds(FilterGroupKind.Disclosures),
        ExcludeDisclosures = Groups.FirstOrDefault(g => g.Kind == FilterGroupKind.Disclosures)?.Exclude ?? true,
    };

    public bool Picked(FilterGroupKind kind, string id) =>
        Groups.Where(g => g.Kind == kind).SelectMany(g => g.Selected).Any(o => o.Id == id);

    public IReadOnlyList<string> PickedIds(FilterGroupKind kind) =>
        Groups.Where(g => g.Kind == kind).SelectMany(g => g.Selected).Select(o => o.Id).ToList();

    [RelayCommand]
    private void ClearAll()
    {
        _quiet = true;
        foreach (var g in Groups)
        {
            g.Clear();
            g.Exclude = true;
        }
        VersionChoice = AnyVersion;
        OpenSource = false;
        _quiet = false;
        Changed();
    }

    private void Changed()
    {
        RefreshActive();
        if (!_quiet) _changed();
    }

    private void RefreshActive()
    {
        ActiveChips.Clear();
        if (GameVersion is { } version)
            ActiveChips.Add(new ActiveFilterChip("Minecraft " + version, LucideIconKind.Box, () => VersionChoice = AnyVersion));
        foreach (var group in Groups.Where(g => !g.SingleSelect && !g.IsLocked))
        {
            if (group.Kind == FilterGroupKind.Tags && group.MatchAll && group.SelectedCount > 1)
            {
                // "All of: Magic, Technology" reads better than two chips that look like either/or.
                var picked = group.Selected.ToList();
                ActiveChips.Add(new ActiveFilterChip("All of " + string.Join(", ", picked.Select(o => o.Label)), group.Icon, group.Clear));
                continue;
            }
            if (group.CanExclude)
            {
                foreach (var option in group.Selected)
                    ActiveChips.Add(new ActiveFilterChip((group.Exclude ? "No " : "Only ") + Lower(option.Label),
                        group.Exclude ? LucideIconKind.EyeOff : option.Icon, () => group.Remove(option)));
                continue;
            }
            foreach (var option in group.Selected)
                ActiveChips.Add(new ActiveFilterChip(option.Label, option.Loader is { } l ? InstanceViewModel.LoaderIcon(l) : option.Icon,
                    () => group.Remove(option)));
        }
        if (OpenSource) ActiveChips.Add(new ActiveFilterChip("Open source", LucideIconKind.Code, () => OpenSource = false));
        // Every pick counts, even where several share one chip ("All of …").
        ActiveCount = (GameVersion is null ? 0 : 1) + (OpenSource ? 1 : 0)
                      + Groups.Where(g => !g.SingleSelect && !g.IsLocked).Sum(g => g.SelectedCount);
        OnPropertyChanged(nameof(HasVersion));
    }

    // "No advertising", "Only archived"; "AI" stays as it is.
    private static string Lower(string label) =>
        label.Length > 1 && char.IsUpper(label[1]) ? label : char.ToLowerInvariant(label[0]) + label[1..];
}

/// <summary>Names and icons for Modrinth's tags (and the featured servers' game modes).</summary>
public static class DiscoverTags
{
    private static readonly Dictionary<string, string> Labels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["game-mechanics"] = "Game mechanics",
        ["kitchen-sink"] = "Kitchen sink",
        ["vanilla-like"] = "Vanilla-like",
        ["core-shaders"] = "Core shaders",
        ["gui"] = "Menus (GUI)",
        ["pbr"] = "PBR",
        ["colored-lighting"] = "Coloured lighting",
        ["path-tracing"] = "Path tracing",
        ["worldgen"] = "World generation",
        ["semi-realistic"] = "Semi-realistic",
        ["8x-"] = "8× or less",
        ["512x+"] = "512× or more",
        ["locale"] = "Languages",
        ["mobs"] = "Mobs",
        ["minigame"] = "Minigames",
        ["pvp"] = "PvP",
        ["pve"] = "PvE",
        ["kitpvp"] = "KitPvP",
        ["smp"] = "SMP",
        ["rpg"] = "RPG",
        ["mmo"] = "MMO",
        ["op"] = "OP",
    };

    /// <summary>A tag's name, in Modal's spelling ("Optimisation" in UK English).</summary>
    public static string Label(string tag)
    {
        if (Labels.TryGetValue(tag, out var label)) return Spelling.Apply(label);
        if (tag.EndsWith('x') && int.TryParse(tag[..^1], out _)) return tag[..^1] + "×";
        var words = tag.Replace('-', ' ');
        return words.Length == 0 ? tag : Spelling.Apply(char.ToUpperInvariant(words[0]) + words[1..]);
    }

    public static int ResolutionOrder(string tag) =>
        int.TryParse(new string(tag.TakeWhile(char.IsDigit).ToArray()), out var n) ? n + (tag.EndsWith('+') ? 1 : 0) : 0;

    public static int PerformanceOrder(string tag) => tag switch
    {
        "potato" => 0,
        "low" => 1,
        "medium" => 2,
        "high" => 3,
        _ => 4,
    };

    public static LucideIconKind Icon(string tag, string projectType) => (tag, projectType) switch
    {
        // shaders first: some names mean something else there
        ("realistic", _) => LucideIconKind.Camera,
        ("semi-realistic", _) => LucideIconKind.Aperture,
        ("cartoon", _) => LucideIconKind.Smile,
        ("fantasy", _) => LucideIconKind.Castle,
        ("atmosphere", _) => LucideIconKind.Cloud,
        ("bloom", _) => LucideIconKind.Sun,
        ("colored-lighting", _) => LucideIconKind.Lightbulb,
        ("foliage", _) => LucideIconKind.Leaf,
        ("path-tracing", _) => LucideIconKind.Route,
        ("pbr", _) => LucideIconKind.Layers,
        ("reflections", _) => LucideIconKind.Waves,
        ("shadows", _) => LucideIconKind.Moon,
        ("potato", _) => LucideIconKind.BatteryLow,
        ("low", _) => LucideIconKind.SignalLow,
        ("medium", _) => LucideIconKind.SignalMedium,
        ("high", _) => LucideIconKind.SignalHigh,
        ("screenshot", _) => LucideIconKind.Camera,
        ("iris", _) => LucideIconKind.Flower,
        ("optifine", _) => LucideIconKind.Glasses,
        ("canvas", _) => LucideIconKind.Brush,
        ("vanilla", _) => LucideIconKind.IceCreamCone,
        // mods, data packs, modpacks
        ("adventure", _) => LucideIconKind.Map,
        ("cursed", _) => LucideIconKind.Skull,
        ("decoration", _) => LucideIconKind.Flower2,
        ("economy", _) => LucideIconKind.Coins,
        ("equipment", _) => LucideIconKind.Shield,
        ("food", _) => LucideIconKind.Apple,
        ("game-mechanics", _) => LucideIconKind.Cog,
        ("library", _) => LucideIconKind.Library,
        ("magic", _) => LucideIconKind.WandSparkles,
        ("management", _) => LucideIconKind.Server,
        ("minigame", _) => LucideIconKind.Gamepad2,
        ("mobs", _) => LucideIconKind.Rabbit,
        ("optimization", _) => LucideIconKind.Zap,
        ("social", _) => LucideIconKind.MessageCircle,
        ("storage", _) => LucideIconKind.Archive,
        ("technology", _) => LucideIconKind.Cpu,
        ("transportation", _) => LucideIconKind.TrainFront,
        ("utility", _) => LucideIconKind.Wrench,
        ("worldgen", _) => LucideIconKind.Earth,
        ("challenging", _) => LucideIconKind.Flame,
        ("combat", _) => LucideIconKind.Swords,
        ("kitchen-sink", _) => LucideIconKind.CookingPot,
        ("lightweight", _) => LucideIconKind.Feather,
        ("multiplayer", _) => LucideIconKind.Users,
        ("quests", _) => LucideIconKind.Scroll,
        // resource packs
        ("modded", _) => LucideIconKind.Puzzle,
        ("simplistic", _) => LucideIconKind.Square,
        ("themed", _) => LucideIconKind.Palette,
        ("tweaks", _) => LucideIconKind.SlidersHorizontal,
        ("vanilla-like", _) => LucideIconKind.IceCreamCone,
        ("audio", _) => LucideIconKind.Volume2,
        ("blocks", _) => LucideIconKind.Box,
        ("core-shaders", _) => LucideIconKind.Sparkles,
        ("entities", _) => LucideIconKind.Cat,
        ("environment", _) => LucideIconKind.Leaf,
        ("fonts", _) => LucideIconKind.Type,
        ("gui", _) => LucideIconKind.AppWindow,
        ("items", _) => LucideIconKind.Sword,
        ("locale", _) => LucideIconKind.Languages,
        ("models", _) => LucideIconKind.Shapes,
        _ when tag.Contains('x') => LucideIconKind.Grid2x2,
        _ => LucideIconKind.Tag,
    };

    public static LucideIconKind ServerIcon(string tag) => tag.ToLowerInvariant() switch
    {
        "minigames" => LucideIconKind.Gamepad2,
        "skyblock" => LucideIconKind.Cloud,
        "parkour" => LucideIconKind.Footprints,
        "rpg" => LucideIconKind.Swords,
        "adventure" => LucideIconKind.Map,
        "survival" => LucideIconKind.Trees,
        "pixelmon" => LucideIconKind.Egg,
        "factions" => LucideIconKind.Flag,
        "prison" => LucideIconKind.Lock,
        "creative" => LucideIconKind.Paintbrush,
        "pvp" => LucideIconKind.Sword,
        "anarchy" => LucideIconKind.Skull,
        _ => LucideIconKind.Tag,
    };
}
