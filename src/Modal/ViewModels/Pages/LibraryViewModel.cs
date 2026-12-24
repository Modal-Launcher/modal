using System.Collections.ObjectModel;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Services;
using Modal.ViewModels.Dialogs;

namespace Modal.ViewModels.Pages;

public sealed partial class LibraryViewModel : PageViewModel
{
    private readonly AppServices _services;

    public LibraryViewModel(AppServices services)
    {
        _services = services;
        services.InstanceStore.All.CollectionChanged += (_, _) => Filter();
        services.Categories.Changed += Filter;
        // The empty and no-match screens wait for the skeleton to finish: never both at once.
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(IsWarmingUp)) return;
            OnPropertyChanged(nameof(ShowEmpty));
            OnPropertyChanged(nameof(ShowNoMatches));
        };
        Filter();
    }

    public ObservableCollection<InstanceViewModel> Items { get; } = new();

    /// <summary>
    /// The page in parts, in the player's order: runs of instances in no category, and categories with theirs. A run
    /// comes before, between and after the categories, even an empty one, so there's always somewhere to put
    /// something between two categories.
    /// </summary>
    public ObservableCollection<InstanceGroupViewModel> Groups { get; } = new();

    // The runs, each known by the category before it ("" for the first), so its view model (and rows) carry on
    private readonly Dictionary<string, InstanceGroupViewModel> _runs = new();

    [ObservableProperty]
    private string _search = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty))]
    private bool _isEmpty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNoMatches))]
    private bool _hasNoMatches;

    /// <summary>"No instances yet", once the page has loaded (not under its skeleton).</summary>
    public bool ShowEmpty => IsEmpty && !IsWarmingUp;

    public bool ShowNoMatches => HasNoMatches && !IsWarmingUp;

    public int Count => _services.InstanceStore.All.Count;

    /// <summary>Placeholder cards, one per instance about to show (up to 48), while the page warms up.</summary>
    public IReadOnlyList<int> SkeletonCards => Enumerable.Range(0, Math.Clamp(Items.Count, 1, 48)).ToList();

    partial void OnSearchChanged(string value) => Filter();

    public override void OnNavigatedTo()
    {
        foreach (var i in Items) i.Refresh();
    }

    private void Filter()
    {
        var all = _services.InstanceStore.All;
        var categories = _services.Categories;
        var query = Search.Trim();
        var searching = query.Length > 0;
        bool Matches(InstanceViewModel i) => !searching
                                             || i.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                                             || i.GameVersion.Contains(query, StringComparison.OrdinalIgnoreCase)
                                             || i.LoaderName.Contains(query, StringComparison.OrdinalIgnoreCase);
        // A category whose own name matches shows everything in it
        bool NameMatches(InstanceGroupViewModel g) => searching && g.Category is { } c && c.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase);
        var matches = all.Where(Matches).ToList();

        if (!matches.SequenceEqual(Items))
        {
            Items.Clear();
            foreach (var m in matches) Items.Add(m);
        }

        // The parts: runs and categories, each keeping its view model so its state and animations carry on
        var layout = categories.Arrange();
        var parts = new List<(InstanceGroupViewModel Part, List<InstanceViewModel> Items)>();
        InstanceGroupViewModel Run(string after) => _runs.TryGetValue(after, out var run) ? run : _runs[after] = new InstanceGroupViewModel(this, null) { IsOpen = true };
        var current = (Part: Run(""), Items: new List<InstanceViewModel>());
        foreach (var entry in layout.Top)
        {
            if (entry.Instance is { } instance)
            {
                if (Matches(instance)) current.Items.Add(instance);
                continue;
            }
            var category = entry.Category!;
            parts.Add(current);
            var group = Groups.FirstOrDefault(g => g.Category == category) ?? new InstanceGroupViewModel(this, category);
            parts.Add((group, layout.Inside[category].Where(i => Matches(i) || NameMatches(group)).ToList()));
            current = (Run(category.Id), new List<InstanceViewModel>());
        }
        parts.Add(current);
        foreach (var key in _runs.Keys.Where(k => k.Length > 0 && categories.Find(k) is null).ToList()) _runs.Remove(key);

        Groups.Sync(parts.Select(p => p.Part).ToList());
        foreach (var (group, mine) in parts)
        {
            group.Items.Sync(mine);
            if (group.Category is not { } category) continue;
            group.Name = category.Name;
            // (A category being carried stays folded until it's put down)
            group.IsOpen = !group.IsLifted && (category.IsOpen || (searching && mine.Count > 0));
            group.IsShown = !searching || mine.Count > 0;
        }
        // A line between parts, never after the last one that shows anything
        var shown = Groups.Where(g => g.IsShown && (g.IsCategory || g.Count > 0)).ToList();
        foreach (var group in Groups) group.HasLineBelow = shown.Count > 0 && shown.Contains(group) && group != shown[^1];

        IsEmpty = all.Count == 0 && categories.All.Count == 0;
        HasNoMatches = all.Count > 0 && Items.Count == 0;
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(SkeletonCards));
    }

    // ------------------------------------------------------------ categories

    /// <summary>A new category at the end, named in a popup first.</summary>
    [RelayCommand]
    private async Task NewCategoryAsync()
    {
        if (await CategoryNameViewModel.AskNewAsync(_services) is not { } name) return;
        _services.Categories.Create(name);
    }

    /// <summary>
    /// Puts an instance in a part of the page before what's at <paramref name="index"/> in it now (past its end: at the
    /// end of it). Into a closed category it goes last.
    /// </summary>
    public void PlaceInstance(InstanceViewModel instance, InstanceGroupViewModel part, int index) =>
        _services.Categories.Place(instance, part.Category, BeforeKey(part, index, instance));

    /// <summary>Puts a category before what's at <paramref name="index"/> in a run (past its end: after the run).</summary>
    public void PlaceCategory(InstanceGroupViewModel category, InstanceGroupViewModel run, int index)
    {
        if (category.Category is { } c) _services.Categories.Place(c, BeforeKey(run, index, null));
    }

    /// <summary>
    /// The key of what something put at <paramref name="index"/> in <paramref name="part"/> goes before: the item there
    /// (not the one being moved), or past a run's end, the category after it (null: the very end).
    /// </summary>
    private string? BeforeKey(InstanceGroupViewModel part, int index, InstanceViewModel? moving)
    {
        var next = part.Items.Skip(Math.Max(0, index)).FirstOrDefault(i => !ReferenceEquals(i, moving));
        if (next is not null) return InstanceCategoryStore.KeyOf(next);
        if (part.IsCategory) return null;
        var at = Groups.IndexOf(part);
        var after = Groups.Skip(at + 1).FirstOrDefault(g => g.IsCategory && g.Category is not null);
        return after?.Category is { } c ? InstanceCategoryStore.KeyOf(c) : null;
    }

    /// <summary>The part an instance is shown in now.</summary>
    public InstanceGroupViewModel? GroupOf(InstanceViewModel instance) => Groups.FirstOrDefault(g => g.Items.Contains(instance));

    /// <summary>The parts just before and after a category (runs, maybe empty).</summary>
    public (InstanceGroupViewModel? Before, InstanceGroupViewModel? After) Around(InstanceGroupViewModel category)
    {
        var at = Groups.IndexOf(category);
        return (at > 0 ? Groups[at - 1] : null, at >= 0 && at + 1 < Groups.Count ? Groups[at + 1] : null);
    }

    internal void RememberOpen(InstanceGroupViewModel group, bool open)
    {
        if (group.Category is { } category) _services.Categories.SetOpen(category, open);
    }

    internal async Task RenameGroupAsync(InstanceGroupViewModel group)
    {
        if (group.Category is not { } category) return;
        if (await CategoryNameViewModel.AskRenameAsync(_services, category.Name) is not { } name) return;
        _services.Categories.Rename(category, name);
    }

    internal void DeleteGroup(InstanceGroupViewModel group)
    {
        if (group.Category is { } category) _services.Categories.Delete(category);
    }

    internal void ReorderGroup(InstanceGroupViewModel group, int by)
    {
        if (group.Category is not { } category) return;
        _services.Categories.Reorder(category, by);
    }

    [RelayCommand]
    private async Task NewInstanceAsync()
    {
        var created = await NewInstanceViewModel.ShowAsync(_services);
        if (created is not null) _services.Navigator?.OpenInstance(created);
    }

    // ------------------------------------------------------------ importing modpacks (.mrpack)

    /// <summary>A modpack file is being dragged over the page: it shows where to let go.</summary>
    [ObservableProperty] private bool _isDropTarget;

    public static bool IsModpackFile(string path) => path.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase);

    /// <summary>A friend's link: their list of mods, for one of the instances or a new one.</summary>
    [RelayCommand]
    private Task FriendModsAsync() => FriendListViewModel.RunAsync(_services);

    /// <summary>Not in the welcome tour's working Modal: what's copied there would be gone after the tour.</summary>
    public bool CanImportFromPrism => !_services.IsDemo;

    [RelayCommand]
    private Task ImportFromPrismAsync() => ImportPrismViewModel.ShowAsync(_services);

    [RelayCommand]
    private async Task ImportAsync()
    {
        var storage = _services.MainWindow?.StorageProvider;
        if (storage is null) return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import a modpack",
            AllowMultiple = true,
            FileTypeFilter = new[] { new FilePickerFileType("Modrinth modpack") { Patterns = new[] { "*.mrpack" } } },
        });
        await ImportFilesAsync(files.Select(f => f.TryGetLocalPath()).OfType<string>());
    }

    /// <summary>
    /// Installs each <c>.mrpack</c> as a new instance (several at once, like installs from Discover); each shows up
    /// straight away with its progress. Other files are left alone, with a word about why.
    /// </summary>
    public async Task ImportFilesAsync(IEnumerable<string> paths)
    {
        var list = paths.ToList();
        var packs = list.Where(IsModpackFile).ToList();
        if (packs.Count < list.Count)
            _services.Toasts.Info("Only Modrinth modpacks (.mrpack) can be imported here",
                string.Join(", ", list.Where(p => !IsModpackFile(p)).Select(Path.GetFileName).Take(3)));
        await Task.WhenAll(packs.Select(p => _services.Modpacks.ImportAsync(p)));
    }
}
