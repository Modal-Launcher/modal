using System.Collections.ObjectModel;
using System.Text;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Controls.Scenes;
using Modal.Core.Mods;
using Modal.Core.Settings;
using Modal.Services;
using Modal.UI.Icons;
using Modal.ViewModels.Dialogs;
using Modal.ViewModels.Files;

namespace Modal.ViewModels.Pages;

/// <summary>A row of the Content tab: a mod or another kind of content. Clicking it opens its project page.</summary>
public abstract partial class ContentRowViewModel : ObservableObject
{
    protected ContentRowViewModel(InstanceDetailViewModel owner)
    {
        Owner = owner;
    }

    protected InstanceDetailViewModel Owner { get; }

    /// <summary>The instance it's in.</summary>
    internal InstanceViewModel Instance => Owner.Instance;

    public abstract string Name { get; }

    /// <summary>The name as the file or platform has it (before tidying), so searching for "JEI" still finds it.</summary>
    public abstract string FullName { get; }
    public abstract ContentType Type { get; }
    public abstract string Details { get; }

    /// <summary>"Mod", "Resource pack", …: shown on the All tab (where kinds are mixed), before the version.</summary>
    public string KindText => ContentTypes.Noun(Type) switch { var n => char.ToUpperInvariant(n[0]) + n[1..] };

    [ObservableProperty] private bool _showKind;

    /// <summary>Set while Modal looks the file up on Modrinth.</summary>
    [ObservableProperty] private bool _isOpening;

    /// <summary>Where Modal installed it from, if it did.</summary>
    internal abstract ModRecord? Record { get; }

    /// <summary>The file to identify by hash when there's no record (null for folders).</summary>
    internal abstract string? HashablePath { get; }

    /// <summary>A newer version of it for this instance, if there is one (its button on the row turns blue).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdate), nameof(UpdateTip))]
    private ModFile? _update;

    public bool HasUpdate => Update is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateTip))]
    private bool _isCheckingUpdate = true;

    [ObservableProperty] private bool _isUpdating;

    public string UpdateTip => Update is { } update ? $"Update to {update.VersionName}"
        : IsCheckingUpdate ? "Checking for updates" : "No update available";

    [RelayCommand]
    private Task UpdateAsync() => Owner.UpdateRowAsync(this);

    [RelayCommand]
    private Task OpenAsync() => Owner.OpenProjectAsync(this);
}

public sealed partial class InstalledModViewModel : ContentRowViewModel
{
    public InstalledModViewModel(InstanceDetailViewModel owner, InstalledMod mod) : base(owner)
    {
        Mod = mod;
        _isEnabled = mod.Enabled;
        if (mod.IconBytes is { Length: > 0 } bytes)
        {
            try
            {
                using var ms = new MemoryStream(bytes);
                IconBitmap = Bitmap.DecodeToWidth(ms, 64);
            }
            catch
            {
                IconBitmap = null;
            }
            mod.IconBytes = null; // the decoded thumbnail is all the list needs
        }
    }

    public InstalledMod Mod { get; private set; }

    public override string Name => ProjectNames.Show(Mod.DisplayName);
    public override string FullName => Mod.DisplayName;
    public override ContentType Type => ContentType.Mod;
    public string? Version => Mod.Version;
    public string FileName => Mod.FileName;
    public override string Details => string.Join("  ·  ", new[] { Mod.Version, Formatting.Bytes(Mod.Size), SourceName }.Where(s => !string.IsNullOrEmpty(s)));
    public string? SourceName => Mod.Record?.Source.ToString();
    public Bitmap? IconBitmap { get; }
    public string? IconUrl => IconBitmap is null ? Mod.IconUrl : null;
    public bool HasNoIcon => IconBitmap is null && Mod.IconUrl is null;
    internal override ModRecord? Record => Mod.Record;
    internal override string? HashablePath => Mod.FilePath;

    [ObservableProperty]
    private bool _isEnabled;

    partial void OnIsEnabledChanged(bool value) => Owner.SetModEnabled(this, value);

    internal void Replace(InstalledMod mod) => Mod = mod;

    /// <summary>How it compares with the friend's list the instance keeps to, or that friends don't get it. Most have none.</summary>
    [ObservableProperty] private Controls.ModListLabel? _listLabel;

    [RelayCommand]
    private Task OpenListAsync() => Owner.OpenListAsync();

    /// <summary>Puts the switch back without touching the file (used when renaming failed).</summary>
    internal void RevertEnabled(bool value)
    {
#pragma warning disable MVVMTK0034 // writing the field on purpose to skip OnIsEnabledChanged
        _isEnabled = value;
#pragma warning restore MVVMTK0034
        OnPropertyChanged(nameof(IsEnabled));
    }

    [RelayCommand]
    private Task DeleteAsync() => Owner.DeleteModAsync(this);
}

/// <summary>A resource pack, shader pack, data pack or world in the instance's Content tab.</summary>
public sealed partial class ContentItemViewModel : ContentRowViewModel
{
    private ModRecord? _record;

    public ContentItemViewModel(InstanceDetailViewModel owner, InstalledContent content) : base(owner)
    {
        Content = content;
        _record = content.Record;
        if (content.IconBytes is { Length: > 0 } bytes)
        {
            try
            {
                using var ms = new MemoryStream(bytes);
                var picture = new Bitmap(ms);
                // Pack pictures are usually small pixel art; big ones are scaled down for the list.
                IconBitmap = picture.PixelSize.Width > 128 ? picture.CreateScaledBitmap(new Avalonia.PixelSize(128, 128 * picture.PixelSize.Height / picture.PixelSize.Width)) : picture;
                IsPixelArt = picture.PixelSize.Width <= 64;
            }
            catch
            {
                IconBitmap = null;
            }
            content.IconBytes = null; // the decoded picture is all the list needs
        }
    }

    public InstalledContent Content { get; }
    private string? _name;
    // A world's name is the player's own: only projects' names are tidied.
    public override string Name => Content.Type == ContentType.World ? FullName : ProjectNames.Show(FullName);
    public override string FullName => _name ?? Content.Name;
    public override ContentType Type => Content.Type;

    /// <summary>The project's icon on Modrinth or CurseForge (installed by Modal, or recognised by its file).</summary>
    public string? IconUrl => _record?.IconUrl;

    /// <summary>The pack's or world's own picture (pack.png, icon.png), when there's no project icon.</summary>
    public Bitmap? IconBitmap { get; }

    public bool ShowIconBitmap => IconUrl is null && IconBitmap is not null;

    /// <summary>Small pictures are pixel art: scaled up without blurring. Larger ones are scaled smoothly.</summary>
    public bool IsPixelArt { get; }
    public bool ShowPixelIcon => ShowIconBitmap && IsPixelArt;
    public bool ShowSmoothIcon => ShowIconBitmap && !IsPixelArt;

    public bool HasNoIcon => IconUrl is null && IconBitmap is null;
    public LucideIconKind Icon => DiscoverViewModel.IconFor(Content.Type);
    internal override ModRecord? Record => _record;

    /// <summary>Recognised on Modrinth by its file: from now on it shows (and opens) that project.</summary>
    internal void Identified(ModRecord record)
    {
        _record = record;
        // The project's name, as a fresh read of the folder would show it (data packs keep their world after it).
        _name = Content.Type == ContentType.DataPack && Content.Name.LastIndexOf(" · ", StringComparison.Ordinal) is var dot and > 0
            ? record.Title + Content.Name[dot..]
            : record.Title;
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(IconUrl));
        OnPropertyChanged(nameof(ShowIconBitmap));
        OnPropertyChanged(nameof(ShowPixelIcon));
        OnPropertyChanged(nameof(ShowSmoothIcon));
        OnPropertyChanged(nameof(HasNoIcon));
        OnPropertyChanged(nameof(Details));
    }
    internal override string? HashablePath => Content.IsFolder ? null : Content.Path;

    public override string Details => string.Join("  ·  ", new[]
    {
        Content.Type == ContentType.World
            ? (Content.DataPackCount > 0 ? $"{Content.DataPackCount} data pack{(Content.DataPackCount == 1 ? "" : "s")}" : null)
            : Content.IsFolder ? "Folder" : Formatting.Bytes(Content.Size),
        Content.Type == ContentType.World ? "Played " + Formatting.Relative(Content.Modified) : null,
        _record?.VersionName,
        _record?.Source.ToString(),
    }.Where(s => !string.IsNullOrEmpty(s)));

    [RelayCommand]
    private Task DeleteAsync() => Owner.DeleteContentAsync(this);

    [RelayCommand]
    private void Reveal() => Platform.OpenFolder(Content.IsFolder ? Content.Path : Path.GetDirectoryName(Content.Path)!);
}

/// <summary>A sub-tab of the Content tab. <see cref="Type"/> is null for "All".</summary>
public sealed record ContentKind(string Title, ContentType? Type, LucideIconKind Icon);

public sealed partial class InstanceDetailViewModel : PageViewModel
{
    private readonly AppServices _services;
    // Settings save on their own a moment after the last change (typing, dragging the memory slider).
    private CancellationTokenSource? _pendingSave;
    private bool _loadingSettings;
    private int _loadId;

    public InstanceDetailViewModel(AppServices services, InstanceViewModel instance, InstanceTab tab)
    {
        _services = services;
        Instance = instance;
        _selectedTab = Tabs[(int)tab];

        _shownLoader = instance.Loader;
        ContentKinds = KindsFor(instance);
        _selectedKind = ContentKinds[0];
        _addFrom = services.Settings.Current.AddContentFrom is "CurseForge" or "File" ? services.Settings.Current.AddContentFrom : "Modrinth";
        LoadSettings();
        // Content is loaded in OnNavigatedTo, which runs as soon as the page is shown.
    }

    public InstanceViewModel Instance { get; }

    /// <summary>
    /// Made from a Modrinth or CurseForge modpack: Isolated. Its Content tab's button updates the pack (where other
    /// instances refresh the list), and only the pack's own files change when it does.
    /// </summary>
    public bool IsIsolated => ModpackService.IsIsolated(Instance);

    public string IsolatedTip => "Isolated modpack: updating it changes only the pack's own files. Mods, packs and worlds you've added stay as they are.";

    /// <summary>Update: the pack's versions to pick from, what each changes, then the update (the list reloads after).</summary>
    [RelayCommand]
    private async Task UpdatePackAsync()
    {
        if (!_services.VersionPicker.CanChange(Instance) || !await LetGoOfFilesAsync()) return;
        await ModpackUpdate.ShowAsync(_services, Instance);
        // (a version for another Minecraft puts that version in use: the whole page is its)
        await VersionChangedAsync();
    }

    /// <summary>Modal's four tabs, then the tabs modules add ("instance.tab"), in the order they're listed.</summary>
    public ObservableCollection<string> Tabs { get; } = new() { "Content", "Logs", "Files", "Settings" };

    private const int OwnTabs = 4;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsContentTab), nameof(IsLogsTab), nameof(IsFilesTab), nameof(IsSettingsTab), nameof(SelectedModule), nameof(IsModuleTab),
        nameof(ModuleNode), nameof(ModuleNote), nameof(ShowsModuleGate), nameof(ShowsModuleContent), nameof(ModuleGateText))]
    private string _selectedTab;

    // ------------------------------------------------------------ modules' tabs

    private readonly List<ModuleViewModel> _moduleTabs = new();

    /// <summary>The module whose tab is open, if it's one of theirs.</summary>
    public ModuleViewModel? SelectedModule => Tabs.IndexOf(SelectedTab) is var at && at >= OwnTabs && at - OwnTabs < _moduleTabs.Count ? _moduleTabs[at - OwnTabs] : null;

    public bool IsModuleTab => SelectedModule is not null;

    /// <summary>What it last drew for this instance.</summary>
    public Core.Modules.ModuleNode? ModuleNode => SelectedModule?.InstanceNode(Instance.Id);

    public string ModuleSurface => "instance:" + Instance.Id;

    public string ModuleNote => SelectedModule?.IsBuiltIn == true ? "This tab comes from a module made by Modal."
        : SelectedModule?.IsVerified == true ? $"This tab comes from {SelectedModule.Name}, a module Modal checked and verified."
        : $"Everything in this tab comes from {SelectedModule?.Name}, not from Modal.";

    /// <summary>It goes online, and this tab is the first place to say so.</summary>
    public bool ShowsModuleGate => SelectedModule?.NeedsNetworkAgreement == true;

    public bool ShowsModuleContent => IsModuleTab && !ShowsModuleGate;

    public string ModuleGateText => SelectedModule is { } m ? NetworkGate.Text(m.Manifest.InstanceTab?.Title ?? m.Name, m) : "";

    [RelayCommand]
    private void AgreeModuleNetwork()
    {
        SelectedModule?.AgreeToNetwork();
        OnPropertyChanged(nameof(ShowsModuleGate));
        OnPropertyChanged(nameof(ShowsModuleContent));
        SelectedModule?.RenderInstance(Instance);
    }

    /// <summary>Modules' tabs: there while the module runs and was allowed one. If the one open goes away, back to Content.</summary>
    private void SyncModuleTabs()
    {
        var wanted = _services.Modules.Items.Where(m => m.HasInstanceTab && m.Sees(Instance.Id)).ToList();
        for (var i = _moduleTabs.Count - 1; i >= 0; i--)
        {
            if (wanted.Contains(_moduleTabs[i])) continue;
            if (Tabs.IndexOf(SelectedTab) == OwnTabs + i) SelectedTab = Tabs[0];
            _moduleTabs[i].InstanceTabDrawn -= OnModuleTabDrawn;
            _moduleTabs.RemoveAt(i);
            Tabs.RemoveAt(OwnTabs + i);
        }
        foreach (var module in wanted.Where(m => !_moduleTabs.Contains(m)))
        {
            var title = module.Manifest.InstanceTab!.Title;
            if (Tabs.Contains(title)) title = $"{title} ({module.Name})";
            _moduleTabs.Add(module);
            Tabs.Add(title);
            module.InstanceTabDrawn += OnModuleTabDrawn;
        }
    }

    private void OnModuleTabDrawn(string instance)
    {
        if (instance == Instance.Id) OnPropertyChanged(nameof(ModuleNode));
    }

    private void ReleaseModuleTabs()
    {
        _services.Modules.SurfacesUpdated -= SyncModuleTabs;
        foreach (var module in _moduleTabs) module.InstanceTabDrawn -= OnModuleTabDrawn;
    }

    public bool IsContentTab => SelectedTab == Tabs[0];
    public bool IsLogsTab => SelectedTab == Tabs[1];
    public bool IsFilesTab => SelectedTab == Tabs[2];
    public bool IsSettingsTab => SelectedTab == Tabs[3];

    /// <summary>A module's own tab, opened from its page or a note of its.</summary>
    public void SelectModule(ModuleViewModel module)
    {
        if (_moduleTabs.IndexOf(module) is var at and >= 0) SelectedTab = Tabs[OwnTabs + at];
    }

    public void SelectTab(InstanceTab tab) => SelectedTab = Tabs[(int)tab];

    partial void OnSelectedTabChanged(string value)
    {
        TabSwitched();
        SelectedModule?.RenderInstance(Instance);
        if (IsFilesTab && Files.IsBrowsing) Files.Refresh();
        if (IsSettingsTab) LoadLoaderVersionsIfNeeded();
    }

    /// <summary>The instance's game folder (config, mods, saves…), browsed and edited in the app.</summary>
    public FileBrowserViewModel Files => _files ??= CreateFiles();

    private FileBrowserViewModel? _files;

    private FileBrowserViewModel CreateFiles()
    {
        var files = new FileBrowserViewModel(_services, Instance.Model.GameDirectory, Instance.Name,
            warning: () => Instance.IsRunning
                ? "Minecraft is running. Some mods save their settings when the game closes, which can undo changes made now."
                : null,
            modalRoot: _services.Paths.Root);
        // Weakly: the instance outlives this page (see Weak)
        Weak.OnPropertyChanged(Instance, files, static (f, e) =>
        {
            if (e.PropertyName == nameof(InstanceViewModel.IsRunning)) f.NotifyStateChanged();
        });
        return files;
    }

    /// <summary>Tab switches show skeletons briefly, like page switches (no top bar: everything here is local).</summary>
    private void TabSwitched() => WarmUp();

    public override void OnNavigatedTo()
    {
        Instance.Refresh();
        _ = Instance.LoadBannerAsync();
        FollowLoader();
        if (IsSettingsTab) LoadLoaderVersionsIfNeeded(); // opened on this tab: it was never switched to
        Instance.ContentChanged -= OnContentChanged;
        Instance.ContentChanged += OnContentChanged;
        _services.SharedMods.Changed -= OnSharedModsChanged;
        _services.SharedMods.Changed += OnSharedModsChanged;
        _ = LoadContentAsync();
        WatchLog();
        OnPropertyChanged(nameof(LogSummary));
        ReleaseModuleTabs();
        _services.Modules.SurfacesUpdated += SyncModuleTabs;
        foreach (var module in _moduleTabs) module.InstanceTabDrawn += OnModuleTabDrawn;
        SyncModuleTabs();
        SelectedModule?.RenderInstance(Instance);
    }

    public override void OnNavigatedFrom()
    {
        Instance.ContentChanged -= OnContentChanged;
        _services.SharedMods.Changed -= OnSharedModsChanged;
        ReleaseModuleTabs();
    }

    // (An instance that's being deleted has nothing left to save)
    public override bool HasUnsavedChanges =>
        _files?.Editor is { IsDirty: true } && !Instance.IsDeleting && _services.InstanceStore.All.Contains(Instance);

    public override Task<bool> DiscardChangesAsync() => LetGoOfFilesAsync();

    public override void SaveNow() => FlushSettings();

    /// <summary>
    /// Before other files take the place of the ones on the page: what's still being saved is, and a file open in the
    /// Files tab closes (asking first when it has changes). False when the player keeps it open.
    /// </summary>
    private async Task<bool> LetGoOfFilesAsync()
    {
        FlushSettings();
        return _files is not { IsEditing: true } files || await files.CloseEditorAsync();
    }

    // Playing with the same mods as a friend: labels after the mods there's something to say about

    private void OnSharedModsChanged(InstanceViewModel instance)
    {
        if (instance == Instance) LabelMods();
    }

    private void LabelMods()
    {
        foreach (var row in _all.OfType<InstalledModViewModel>()) row.ListLabel = _services.SharedMods.LabelFor(Instance, row.FileName, row.IsEnabled);
    }

    internal Task OpenListAsync() => _services.SharedMods.FollowingOf(Instance) is not null
        ? FriendModsViewModel.ShowAsync(_services, Instance) : ShareModsViewModel.ShowAsync(_services, Instance);

    /// <summary>
    /// Content changed while this page is open (files dropped in, a crash fix): the list is read again behind its
    /// skeleton, with what changed at the top. A tab showing another kind of content switches to All so the change
    /// can be seen.
    /// </summary>
    private void OnContentChanged()
    {
        FollowLoader();
        Search = "";
        if (SelectedKind.Type is not (null or ContentType.Mod)) SelectedKind = ContentKinds[0]; // reloads by itself
        else _ = LoadContentAsync();
    }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(IsWarmingUp)) NotifyListState();
    }

    [RelayCommand]
    private void Back()
    {
        FlushSettings();
        _services.Navigator?.OpenLibrary();
    }

    // ------------------------------------------------------------ content kinds

    public IReadOnlyList<ContentKind> ContentKinds { get; private set; }

    /// <summary>What an instance can hold: vanilla runs neither mods nor shaders.</summary>
    private static List<ContentKind> KindsFor(InstanceViewModel instance) => new[]
    {
        new ContentKind("All", null, LucideIconKind.LayoutGrid),
        new ContentKind("Mods", ContentType.Mod, LucideIconKind.Puzzle),
        new ContentKind("Resource packs", ContentType.ResourcePack, LucideIconKind.Image),
        new ContentKind("Shaders", ContentType.Shader, LucideIconKind.Sun),
        new ContentKind("Data packs", ContentType.DataPack, LucideIconKind.PackageOpen),
        new ContentKind("Worlds", ContentType.World, LucideIconKind.Earth),
    }.Where(k => instance.SupportsMods || k.Type is not (ContentType.Mod or ContentType.Shader)).ToList();

    /// <summary>The kinds are being changed: the list losing its selected one meanwhile isn't a choice.</summary>
    private bool _swappingKinds;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAllKind), nameof(IsModsKind), nameof(AddText), nameof(EmptyTitle), nameof(EmptyText),
        nameof(SearchPlaceholder))]
    private ContentKind _selectedKind;

    public bool IsAllKind => SelectedKind.Type is null;
    public bool IsModsKind => SelectedKind.Type == ContentType.Mod;
    public string AddText => SelectedKind.Type is { } type ? "Add " + ContentTypes.Noun(type, 2) : "Add content";
    public string SearchPlaceholder => SelectedKind.Type is { } type ? "Search " + ContentTypes.Noun(type, 2) : "Search everything";
    public string EmptyTitle => SelectedKind.Type is { } type ? $"No {ContentTypes.Noun(type, 2)} yet" : "Nothing installed yet";

    public string EmptyText => SelectedKind.Type switch
    {
        null => "Mods, resource packs, shaders, data packs and worlds you add show up here.",
        ContentType.Mod => "Find mods on Modrinth or CurseForge. Required dependencies are installed for you.",
        ContentType.ResourcePack => "Change how the game looks with resource packs from Modrinth or CurseForge.",
        ContentType.Shader => "Shaders add lighting and shadows. They need Iris or OptiFine as a mod.",
        ContentType.DataPack => "Data packs add recipes, structures and world generation to a world.",
        _ => "Create a world in the game, or download one from CurseForge.",
    };

    /// <summary>Placeholder rows shown while the list loads.</summary>
    public IReadOnlyList<int> SkeletonRows { get; } = Enumerable.Range(0, 5).ToList();

    partial void OnSelectedKindChanged(ContentKind value)
    {
        if (_swappingKinds) return;
        TabSwitched();
        Search = "";
        _ = LoadContentAsync();
    }

    [ObservableProperty] private string _search = "";

    partial void OnSearchChanged(string value) => ApplyFilter();

    /// <summary>Where Add content goes: "Modrinth", "CurseForge" or "File". Its menu picks, and the pick is kept.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AddsFromModrinth), nameof(AddsFromCurseForge), nameof(AddsFromFile))]
    private string _addFrom = "Modrinth";

    public bool AddsFromModrinth => AddFrom == "Modrinth";
    public bool AddsFromCurseForge => AddFrom == "CurseForge";
    public bool AddsFromFile => AddFrom == "File";

    /// <summary>Discover on the platform picked (on this tab's kind of content), or files from this PC.</summary>
    [RelayCommand]
    private Task AddContentAsync()
    {
        if (AddsFromFile) return UploadAsync();
        var type = SelectedKind.Type ?? (Instance.SupportsMods ? ContentType.Mod : ContentType.ResourcePack);
        _services.Navigator?.OpenDiscover(Instance, type, AddFrom);
        return Task.CompletedTask;
    }

    /// <summary>A row of Add content's menu: from now on the button goes there, and it goes there now.</summary>
    [RelayCommand]
    private Task AddFromAsync(string from)
    {
        AddFrom = from;
        _services.Settings.Current.AddContentFrom = from;
        _services.Settings.Save();
        return AddContentAsync();
    }

    /// <summary>Files picked on this PC, added as if dropped on the tab (each goes where its kind belongs).</summary>
    private async Task UploadAsync()
    {
        if (_services.MainWindow?.StorageProvider is not { } storage) return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Add to " + Instance.Name,
            AllowMultiple = true,
        });
        var paths = files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        if (paths.Count > 0) await AddContentFilesAsync(paths);
    }

    [RelayCommand]
    private void OpenContentFolder()
    {
        var folder = SelectedKind.Type switch
        {
            null => Instance.Model.GameDirectory,
            ContentType.DataPack => Instance.Model.SavesDirectory,
            { } type => Path.Combine(Instance.Model.GameDirectory, ContentTypes.Folder(type)),
        };
        Directory.CreateDirectory(folder);
        Platform.OpenFolder(folder);
    }

    // ------------------------------------------------------------ the list

    private List<ContentRowViewModel> _all = new();

    /// <summary>Mods and other content share one list (the All tab mixes them).</summary>
    public ObservableCollection<ContentRowViewModel> Items { get; } = new();

    [ObservableProperty] private bool _isLoadingContent;

    /// <summary>Every time the list is read (even with rows already there), its skeleton stands in.</summary>
    public bool ShowSkeleton => IsLoadingContent || IsWarmingUp;
    public bool ShowList => !ShowSkeleton;
    public bool ShowEmpty => !ShowSkeleton && !IsLoadingContent && _all.Count == 0;

    partial void OnIsLoadingContentChanged(bool value) => NotifyListState();

    private void NotifyListState()
    {
        OnPropertyChanged(nameof(ShowSkeleton));
        OnPropertyChanged(nameof(ShowList));
        OnPropertyChanged(nameof(ShowEmpty));
    }

    /// <summary>Something is being dragged over the Content tab (its drop zone shows).</summary>
    [ObservableProperty] private bool _isContentDropTarget;

    /// <summary>
    /// Files dropped on the Content tab: the skeleton stands in while each goes where its kind belongs (ContentFiles),
    /// then the list shows them first, and anything that couldn't be added says why.
    /// </summary>
    public async Task AddContentFilesAsync(IReadOnlyList<string> paths)
    {
        _loadId++; // a read already going would put the old list back
        ShowReading();
        var results = await Task.Run(() => ContentFiles.Add(Instance.Model, paths));
        var added = results.Where(r => r.Type is not null).ToList();
        if (added.Count > 0)
        {
            Instance.NotifyContentChanged(added.Select(r => (r.Target!, "Just added"))); // reads the list again
            _services.Toasts.Success(added.Count == 1 ? $"Added {Path.GetFileName(added[0].Path)}" : $"Added {added.Count} files",
                Instance.IsRunning ? "Restart Minecraft to use them." : null);
        }
        else _ = LoadContentAsync();
        foreach (var failed in results.Where(r => r.Type is null).Take(3))
            _services.Toasts.Info($"Couldn't add {Path.GetFileName(failed.Path)}", char.ToUpperInvariant(failed.Problem![0]) + failed.Problem[1..] + ".");
    }

    /// <summary>The skeleton in place of the list, until it's read again.</summary>
    private void ShowReading()
    {
        IsLoadingContent = true;
        _all.Clear();
        Items.Clear();
        NotifyListState();
    }

    /// <summary>Reads the list (again), its skeleton standing in meanwhile: on opening, Refresh, and after any change.</summary>
    [RelayCommand]
    private async Task LoadContentAsync()
    {
        var kind = SelectedKind;
        var id = ++_loadId;
        ShowReading();
        try
        {
            var rows = await Pace.AtLeast(Task.Run(() => ReadContent(kind)), Pace.Skeleton);
            if (id != _loadId) return;
            // What changed elsewhere (files dropped in, a crash fix) comes first, so it's seen right away.
            var changed = Instance.TakeContentHighlights();
            if (changed.Count > 0)
                rows = rows.OrderBy(r => r.HashablePath is { } path && changed.ContainsKey(InstanceViewModel.ContentKey(path)) ? 0 : 1)
                    .ToList(); // stable: the rest keep their order
            _all = rows;
            foreach (var row in _all) row.ShowKind = kind.Type is null;
            LabelMods();
            _services.SharedMods.LookSoon(Instance);
            ApplyFilter();
            _ = IdentifyAsync(rows.OfType<ContentItemViewModel>().ToList(), id);
            _ = CheckUpdatesAsync(rows, id);
        }
        catch (Exception ex)
        {
            if (id == _loadId) _services.Toasts.Error("Couldn't read the instance's folders", ex.Message);
        }
        finally
        {
            if (id == _loadId) IsLoadingContent = false;
        }
    }

    /// <summary>Files Modrinth didn't know this run (path, size, time), so they aren't hashed and asked about again.</summary>
    private static readonly HashSet<string> Unknown = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Packs and shaders added without Modal (by hand, or by a modpack) have no project record, so no icon. Their files
    /// are recognised on Modrinth by SHA-1 (one request for all of them); matches get the project's icon and name,
    /// and are remembered in the instance's index so the next visit needs no lookup.
    /// </summary>
    private async Task IdentifyAsync(List<ContentItemViewModel> rows, int loadId)
    {
        var unknown = rows
            .Where(r => r.Record is null && r.Content.Type != ContentType.World && !r.Content.IsFolder && File.Exists(r.Content.Path))
            .Select(r => (Row: r, Key: $"{r.Content.Path}|{r.Content.Size}|{r.Content.Modified.Ticks}"))
            .Where(r => { lock (Unknown) return !Unknown.Contains(r.Key); })
            .ToList();
        if (unknown.Count == 0) return;
        try
        {
            var hashed = await Task.Run(() => unknown.Select(u => (u.Row, u.Key, Hash: Core.Util.Hashing.Sha1File(u.Row.Content.Path))).ToList());
            var found = await Task.Run(() => _services.Modrinth.FindByFileHashesAsync(hashed.Select(h => h.Hash).ToList()));
            var remembered = new Dictionary<string, ModRecord>();
            foreach (var (row, key, hash) in hashed)
            {
                if (!found.TryGetValue(hash, out var match))
                {
                    lock (Unknown) Unknown.Add(key);
                    continue;
                }
                var record = new ModRecord
                {
                    Type = row.Content.Type,
                    Source = ModSource.Modrinth,
                    ProjectId = match.Project.ProjectId,
                    VersionId = match.VersionId,
                    VersionName = match.VersionName,
                    Title = match.Project.Title,
                    IconUrl = match.Project.IconUrl,
                    WebUrl = match.Project.WebUrl,
                };
                remembered[Path.GetRelativePath(Instance.Model.GameDirectory, row.Content.Path)] = record;
                if (loadId == _loadId) row.Identified(record);
            }
            if (remembered.Count > 0)
                await ModInstaller.UpdateContentIndexAsync(Instance.Model, index =>
                {
                    foreach (var (relative, record) in remembered)
                        if (!index.ContainsKey(relative)) index[relative] = record;
                });
        }
        catch (Exception)
        {
            // Offline or Modrinth busy: the rows keep their own pictures, and the next visit tries again.
        }
    }

    /// <summary>Looks for a newer version of everything in the list that's a file (worlds and folders have none).</summary>
    private async Task CheckUpdatesAsync(List<ContentRowViewModel> rows, int loadId)
    {
        var files = rows.Where(r => r.HashablePath is not null && r.Type != ContentType.World)
            .Select(r => new ModUpdateRequest(r.HashablePath!, r.Type, r.Record)).ToList();
        try
        {
            var updates = await Task.Run(() => _services.ModUpdates.CheckAsync(Instance.Model, files));
            if (loadId != _loadId) return;
            foreach (var row in rows)
                if (row.HashablePath is { } path && updates.TryGetValue(path, out var update))
                    row.Update = update;
        }
        catch (Exception)
        {
            // Asked again the next time the list is read.
        }
        foreach (var row in rows) row.IsCheckingUpdate = false;
    }

    /// <summary>A row's update button: the newer version replaces the file, and the list is read again.</summary>
    internal async Task UpdateRowAsync(ContentRowViewModel row)
    {
        if (row.Update is not { } update || row.IsUpdating || row.HashablePath is not { } path) return;
        if (!Instance.IsIdle)
        {
            _services.Toasts.Error($"Couldn't update {row.Name}", "This file is in use, most likely by Minecraft. Close the game and try again.");
            return;
        }
        row.IsUpdating = true;
        try
        {
            await Task.Run(() => _services.ModInstaller.UpdateFileAsync(update, row.Type, path, Instance.Model, CancellationToken.None));
            _services.Toasts.Success($"Updated {row.Name} to {update.VersionName}");
            await LoadContentAsync();
        }
        catch (Exception ex)
        {
            if (MalwareBlockedViewModel.ShowFor(ex, _services, BlockedWork.Update, row.Name,
                    row switch { InstalledModViewModel mod => BlockArt.For(mod), ContentItemViewModel item => BlockArt.For(item), _ => BlockArt.For(row.Name) })) return;
            _services.Toasts.Error($"Couldn't update {row.Name}", ex is ModPlatformException ? ex.Message : "Check your internet connection and try again.");
        }
        finally
        {
            row.IsUpdating = false;
        }
    }

    /// <summary>Reads one kind of content, or everything for All (mods first, then packs, shaders, data packs, worlds).</summary>
    private List<ContentRowViewModel> ReadContent(ContentKind kind)
    {
        var types = kind.Type is { } one ? new[] { one } : ContentKinds.Where(k => k.Type is not null).Select(k => k.Type!.Value).ToArray();
        var rows = new List<ContentRowViewModel>();
        foreach (var type in types)
        {
            if (type == ContentType.Mod)
            {
                if (Instance.SupportsMods) rows.AddRange(InstalledModsService.List(Instance.Model).Select(m => new InstalledModViewModel(this, m)));
            }
            else
            {
                rows.AddRange(InstanceContentService.List(Instance.Model, type).Select(c => new ContentItemViewModel(this, c)));
            }
        }
        return rows;
    }

    private void ApplyFilter()
    {
        // By words, best answers first (FuzzySearch): "jei", "ent cul", "sodum". Empty: the list as it is.
        var q = Search.Trim();
        var wanted = q.Length == 0
            ? _all
            : _all.Select(r => (Row: r, Score: FuzzySearch.Score(q, r.Name, r.FullName, (r as InstalledModViewModel)?.FileName)))
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score)
                .Select(x => x.Row)
                .ToList();
        // Only what changes is touched (rows leave, arrive or move), so the list doesn't redraw or replay its reveal
        // at every key.
        var keep = wanted.ToHashSet();
        for (var i = Items.Count - 1; i >= 0; i--)
            if (!keep.Contains(Items[i])) Items.RemoveAt(i);
        for (var i = 0; i < wanted.Count; i++)
        {
            var at = Items.IndexOf(wanted[i]);
            if (at == i) continue;
            if (at < 0) Items.Insert(i, wanted[i]);
            else Items.Move(at, i);
        }
        NotifyListState();
    }

    /// <summary>
    /// Opens the item's Modrinth or CurseForge page. Things Modal installed remember where they came from; other
    /// files are looked up on Modrinth by their hash.
    /// </summary>
    internal async Task OpenProjectAsync(ContentRowViewModel row)
    {
        if (row.Record is { } record)
        {
            _services.Navigator?.OpenProject(new ModSearchHit(record.Source, record.ProjectId, "", record.Title, "", "", record.IconUrl,
                0, null, Array.Empty<string>(), record.WebUrl ?? "", record.Type), Instance);
            return;
        }

        if (row.HashablePath is not { } path || !File.Exists(path))
        {
            if (row is ContentItemViewModel { Content.IsFolder: true } folder) folder.RevealCommand.Execute(null);
            return;
        }

        row.IsOpening = true;
        try
        {
            var hit = await Task.Run(async () => await _services.Modrinth.FindByFileHashAsync(Core.Util.Hashing.Sha1File(path)));
            if (hit is not null)
            {
                _services.Navigator?.OpenProject(hit with { Type = row.Type }, Instance);
                return;
            }
        }
        catch (Exception)
        {
            // offline or not found: offer a search below
        }
        finally
        {
            row.IsOpening = false;
        }

        _services.Toasts.Show(ToastKind.Info, $"Couldn't find {row.Name} on Modrinth",
            "It was probably added by hand from somewhere else.", "Search Discover",
            () => _services.Navigator?.SearchDiscover(row.Name, Instance, row.Type));
    }

    /// <summary>Why a file couldn't change, in words (a file in use otherwise shows Windows' bare message code).</summary>
    private string WhyNot(Exception ex) =>
        Instance.IsRunning ? "Close the game first."
        : ex is IOException or UnauthorizedAccessException ? "Minecraft or another program is using it. Close it and try again."
        : ex.Message;
    internal async Task DeleteContentAsync(ContentItemViewModel item)
    {
        var isWorld = item.Content.Type == ContentType.World;
        var confirmed = await ConfirmViewModel.ShowAsync(_services, $"Remove {item.Name}?",
            isWorld
                ? "The world moves to the Recycle Bin, so you can still restore it from there."
                : $"The {ContentTypes.Noun(item.Content.Type)} moves to the Recycle Bin.",
            "Remove", danger: true, picture: new(ConfirmAct.Recycle, BlockArt.For(item)));
        if (!confirmed) return;
        try
        {
            await Task.Run(() => InstanceContentService.Delete(Instance.Model, item.Content));
            _all.Remove(item);
            ApplyFilter();
            _services.Toasts.Success($"Removed {item.Name}");
        }
        catch (Exception ex)
        {
            _services.Toasts.Error("Couldn't remove it", WhyNot(ex));
        }
    }

    // ------------------------------------------------------------ mods

    internal void SetModEnabled(InstalledModViewModel vm, bool enabled)
    {
        try
        {
            var newPath = InstalledModsService.SetEnabled(vm.Mod, enabled);
            vm.Replace(new InstalledMod
            {
                FileName = vm.Mod.FileName, FilePath = newPath, Enabled = enabled, Size = vm.Mod.Size,
                DisplayName = vm.Mod.DisplayName, Version = vm.Mod.Version, Description = vm.Mod.Description,
                Authors = vm.Mod.Authors, IconBytes = vm.Mod.IconBytes, IconUrl = vm.Mod.IconUrl, Record = vm.Mod.Record,
            });
            _services.SharedMods.LookSoon(Instance);
        }
        catch (Exception ex)
        {
            vm.RevertEnabled(!enabled);
            _services.Toasts.Error("Couldn't change the mod", WhyNot(ex));
        }
    }

    internal async Task DeleteModAsync(InstalledModViewModel vm)
    {
        var confirmed = await ConfirmViewModel.ShowAsync(_services, $"Remove {vm.Name}?",
            "The mod file will be deleted from this instance.", "Remove", danger: true,
            picture: new(ConfirmAct.Break, BlockArt.For(vm)));
        if (!confirmed) return;
        try
        {
            InstalledModsService.Delete(Instance.Model, vm.Mod);
            _all.Remove(vm);
            ApplyFilter();
            _services.Toasts.Success($"Removed {vm.Name}");
            _services.SharedMods.LookSoon(Instance);
        }
        catch (Exception ex)
        {
            _services.Toasts.Error("Couldn't remove the mod", WhyNot(ex));
        }
    }

    // ------------------------------------------------------------ logs

    /// <summary>Which lines the log shows: everything, or only the problems.</summary>
    public IReadOnlyList<string> LogLevels { get; } = new[] { "All", "Warnings", "Errors" };

    [ObservableProperty] private string _logLevel = "All";
    [ObservableProperty] private string _logSearch = "";

    private ObservableCollection<LogLineViewModel>? _filteredLog;
    private bool _watchingLog;

    private bool IsLogFiltered => LogLevel != "All" || LogSearch.Trim().Length > 0;

    /// <summary>The lines on screen: the game's log itself, or a filtered copy while a filter or search is on.</summary>
    public IEnumerable<LogLineViewModel> VisibleLog => IsLogFiltered ? _filteredLog ??= new() : Instance.Log;

    /// <summary>"2,140 lines · 3 warnings · 1 error", or what the filter found.</summary>
    public string LogSummary
    {
        get
        {
            var log = Instance.Log;
            if (log.Count == 0) return "";
            var warnings = log.Count(l => l.IsWarn);
            var errors = log.Count(l => l.IsError);
            var parts = new List<string> { $"{log.Count:N0} lines" };
            if (warnings > 0) parts.Add($"{warnings:N0} warning{(warnings == 1 ? "" : "s")}");
            if (errors > 0) parts.Add($"{errors:N0} error{(errors == 1 ? "" : "s")}");
            if (IsLogFiltered) parts.Insert(0, $"{_filteredLog?.Count ?? 0:N0} shown");
            return string.Join("  ·  ", parts);
        }
    }

    public bool HasLogMatches => !IsLogFiltered || _filteredLog is { Count: > 0 } || Instance.Log.Count == 0;

    partial void OnLogLevelChanged(string value) => RefilterLog();
    partial void OnLogSearchChanged(string value) => RefilterLog();

    private bool Matches(LogLineViewModel line)
    {
        if (LogLevel == "Errors" && !line.IsError) return false;
        if (LogLevel == "Warnings" && !line.IsWarn && !line.IsError) return false;
        var q = LogSearch.Trim();
        return q.Length == 0 || line.Text.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    private void RefilterLog()
    {
        WatchLog();
        if (IsLogFiltered)
        {
            _filteredLog ??= new();
            _filteredLog.Clear();
            foreach (var line in Instance.Log.Where(Matches)) _filteredLog.Add(line);
        }
        OnPropertyChanged(nameof(VisibleLog));
        OnPropertyChanged(nameof(LogSummary));
        OnPropertyChanged(nameof(HasLogMatches));
    }

    /// <summary>Keeps the filtered copy and the counts in step with new output.</summary>
    private void WatchLog()
    {
        if (_watchingLog) return;
        _watchingLog = true;
        // Weakly: the log outlives this page (see Weak)
        Weak.OnCollectionChanged(Instance.Log, this, static (me, e) => me.OnLogChanged(e));
    }

    private void OnLogChanged(System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (IsLogFiltered && _filteredLog is { } filtered)
        {
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Add && e.NewItems is { } added)
            {
                foreach (LogLineViewModel line in added)
                    if (Matches(line)) filtered.Add(line);
            }
            else if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Remove && e.OldItems is { } removed)
            {
                foreach (LogLineViewModel line in removed) filtered.Remove(line);
            }
            else if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
            {
                filtered.Clear();
            }
        }
        OnPropertyChanged(nameof(LogSummary));
        OnPropertyChanged(nameof(HasLogMatches));
    }

    [RelayCommand]
    private async Task CopyLogAsync()
    {
        // Copies what's shown, so a filtered log copies just the problems.
        var sb = new StringBuilder();
        foreach (var line in VisibleLog) sb.AppendLine(line.Text);
        if (await Platform.CopyAsync(sb.ToString()))
            _services.Toasts.Success(IsLogFiltered ? "Shown lines copied to clipboard" : "Log copied to clipboard");
    }

    [RelayCommand]
    private void ClearLog() => Instance.Log.Clear();

    [RelayCommand]
    private void OpenLogsFolder() => Platform.OpenFolder(Path.Combine(Instance.Model.GameDirectory, "logs"));

    [RelayCommand]
    private void OpenCrashReports() => Platform.OpenFolder(Path.Combine(Instance.Model.GameDirectory, "crash-reports"));

    // ------------------------------------------------------------ settings

    [ObservableProperty] private string _editName = "";
    [ObservableProperty] private bool _useCustomMemory;
    [ObservableProperty] private double _memoryMb;
    [ObservableProperty] private string? _jvmArguments;
    [ObservableProperty] private string? _javaPath;
    [ObservableProperty] private bool _useCustomResolution;

    /// <summary>
    /// Whether this instance's game is sandboxed: Settings › Game's choice until it's switched here. Switched to the
    /// same as Modal's, it follows Modal's again.
    /// </summary>
    [ObservableProperty] private bool _sandboxInstance;

    /// <summary>Where this build has the sandbox's helper, or this instance already has its own choice (to undo it).</summary>
    public bool ShowSandboxSetting => SandboxAvailable || Instance.Model.Config.Sandbox is not null;

    private static readonly bool SandboxAvailable = Modal.Core.Launch.GameSandbox.FindHelper() is not null;

    public string DefaultSandboxText => _services.Settings.Current.SandboxGames ? "Launcher default: sandboxed" : "Launcher default: not sandboxed";
    [ObservableProperty] private decimal? _windowWidth;
    [ObservableProperty] private decimal? _windowHeight;

    public double MaxMemoryMb => Math.Max(2048, Core.Util.OsInfo.TotalMemoryMb - 1024);
    public string MemoryText => Formatting.Memory((int)MemoryMb);
    public string DefaultMemoryText => "Launcher default: " + Formatting.Memory(_services.Settings.Current.MemoryMb);
    public string LoaderVersionText => Instance.LoaderVersion is null ? "—" : $"{Instance.LoaderName} {Instance.LoaderVersion}";

    [ObservableProperty] private string? _nameError;
    [ObservableProperty] private bool _showSaved;

    private CancellationTokenSource? _savedFade;

    partial void OnMemoryMbChanged(double value)
    {
        OnPropertyChanged(nameof(MemoryText));
        ScheduleSave();
    }

    partial void OnEditNameChanged(string value)
    {
        NameError = string.IsNullOrWhiteSpace(value) ? "The name can't be empty." : null;
        ScheduleSave();
    }

    // ---- the icon and the banner: each is changed by clicking it, or by dropping a picture on it

    public static readonly string[] PictureTypes = { ".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp" };

    public static bool IsPicture(string path) => PictureTypes.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>A picture is being dragged over the icon or the banner (each says it takes it).</summary>
    [ObservableProperty] private bool _isIconDropTarget;
    [ObservableProperty] private bool _isBannerDropTarget;

    /// <summary>Any picture as the instance's icon (PNG, JPEG, WebP, GIF, BMP), copied into the instance's folder.</summary>
    [RelayCommand]
    private async Task ChooseIconAsync()
    {
        if (_services.MainWindow?.StorageProvider is not { } storage) return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a picture for " + Instance.Name,
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("Pictures") { Patterns = PictureTypes.Select(t => "*" + t).ToArray() } },
        });
        if (files.Count == 0) return;
        try
        {
            await using var stream = await files[0].OpenReadAsync();
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms);
            UseIconPicture(ms.ToArray(), Path.GetExtension(files[0].Name));
        }
        catch (Exception)
        {
            _services.Toasts.Error("Couldn't use that picture", "Pick a PNG, JPEG, WebP, GIF or BMP image.");
        }
    }

    /// <summary>A picture dropped on the icon.</summary>
    public async Task DropIconAsync(string path)
    {
        try
        {
            UseIconPicture(await File.ReadAllBytesAsync(path), Path.GetExtension(path));
        }
        catch (Exception)
        {
            _services.Toasts.Error("Couldn't use that picture", "Pick a PNG, JPEG, WebP, GIF or BMP image.");
        }
    }

    private void UseIconPicture(byte[] bytes, string extension)
    {
        using (var check = new MemoryStream(bytes)) Bitmap.DecodeToWidth(check, 64).Dispose(); // can it be shown?
        Instance.Model.SetIconImage(bytes, extension);
        Instance.Model.Config.Icon = null; // a module's icon from before stays out of the way
        _services.Instances.Save(Instance.Model);
        Instance.ReloadIcon();
        _services.InstanceStore.NotifyChanged();
    }

    /// <summary>Back to the icon every instance has (its letter): no picture, and no icon a module chose.</summary>
    [RelayCommand]
    private void UseDefaultIcon()
    {
        Instance.Model.ClearIconImage();
        Instance.Model.Config.Icon = null;
        _services.Instances.Save(Instance.Model);
        Instance.ReloadIcon();
        _services.InstanceStore.NotifyChanged();
    }

    /// <summary>A picture dropped on the banner: the banner editor opens with it, to frame the part to show.</summary>
    public Task DropBannerAsync(string path) => InstanceBannerViewModel.ShowAsync(_services, Instance, path);

    [RelayCommand]
    private async Task RemoveBannerAsync()
    {
        Instance.Model.ClearBanner();
        _services.Instances.Save(Instance.Model);
        await Instance.LoadBannerAsync();
        _services.InstanceStore.NotifyChanged();
    }

    partial void OnUseCustomMemoryChanged(bool value) => ScheduleSave();
    partial void OnJvmArgumentsChanged(string? value) => ScheduleSave();
    partial void OnJavaPathChanged(string? value) => ScheduleSave();
    partial void OnUseCustomResolutionChanged(bool value) => ScheduleSave();
    partial void OnSandboxInstanceChanged(bool value)
    {
        if (!_loadingSettings) _sandboxChosen = true;
        ScheduleSave();
    }

    /// <summary>
    /// The player switched it here: from then on it's this instance's own choice, kept even when it matches Modal's
    /// setting (an instance switched on stays sandboxed if Modal's setting is turned off later).
    /// </summary>
    private bool _sandboxChosen;
    partial void OnWindowWidthChanged(decimal? value) => ScheduleSave();
    partial void OnWindowHeightChanged(decimal? value) => ScheduleSave();

    /// <summary>On Linux: whether this instance has its own Linux settings in place of Settings › Linux.</summary>
    public bool ShowLinuxSettings => LinuxOptionsViewModel.IsShown;

    [ObservableProperty] private bool _useCustomLinux;
    [ObservableProperty] private LinuxOptionsViewModel? _linuxOptions;
    private Modal.Core.Linux.LinuxOptions? _ownLinux;

    partial void OnUseCustomLinuxChanged(bool value)
    {
        if (value)
        {
            // The first time they start as Modal's; switched off and on again, they're as they were.
            _ownLinux ??= Instance.Model.Config.Linux ?? _services.Settings.Current.Linux.Copy();
            LinuxOptions ??= new LinuxOptionsViewModel(_ownLinux, ScheduleSave);
        }
        ScheduleSave();
    }

    private void LoadSettings()
    {
        _loadingSettings = true;
        if (ShowLinuxSettings)
        {
            _ownLinux = Instance.Model.Config.Linux;
            LinuxOptions = null;
            UseCustomLinux = false;
            UseCustomLinux = _ownLinux is not null;
        }
        var c = Instance.Model.Config;
        EditName = c.Name;
        UseCustomMemory = c.MemoryMb is not null;
        MemoryMb = c.MemoryMb ?? _services.Settings.Current.MemoryMb;
        JvmArguments = c.JvmArguments;
        JavaPath = c.JavaPath;
        UseCustomResolution = c.WindowWidth is not null;
        SandboxInstance = c.Sandbox ?? _services.Settings.Current.SandboxGames;
        OnPropertyChanged(nameof(DefaultSandboxText));
        WindowWidth = c.WindowWidth ?? 1280;
        WindowHeight = c.WindowHeight ?? 720;
        _loadingSettings = false;
    }

    /// <summary>Settings apply as they change: each change restarts a short wait, so typing saves once, at the end.</summary>
    private void ScheduleSave()
    {
        if (_loadingSettings) return;
        _pendingSave?.Cancel();
        var cts = _pendingSave = new CancellationTokenSource();
        _ = SaveSoonAsync(cts);
    }

    private async Task SaveSoonAsync(CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(450, cts.Token);
        }
        catch (TaskCanceledException)
        {
            return; // a newer change restarted the wait
        }
        if (!ReferenceEquals(_pendingSave, cts)) return;
        _pendingSave = null;
        SaveSettings();
    }

    /// <summary>Saves straight away if a change is still waiting (e.g. when leaving the page).</summary>
    private void FlushSettings()
    {
        if (_pendingSave is null) return;
        _pendingSave.Cancel();
        _pendingSave = null;
        SaveSettings();
    }

    private void SaveSettings()
    {
        var c = Instance.Model.Config;
        // An empty name is shown as an error and simply not applied; everything else still saves.
        if (!string.IsNullOrWhiteSpace(EditName)) c.Name = EditName.Trim();
        c.MemoryMb = UseCustomMemory ? (int)(Math.Round(MemoryMb / 256) * 256) : null;
        c.JvmArguments = string.IsNullOrWhiteSpace(JvmArguments) ? null : JvmArguments.Trim();
        c.JavaPath = string.IsNullOrWhiteSpace(JavaPath) ? null : JavaPath.Trim();
        c.WindowWidth = UseCustomResolution && WindowWidth is { } w ? (int)w : null;
        c.WindowHeight = UseCustomResolution && WindowHeight is { } h ? (int)h : null;
        if (_sandboxChosen) c.Sandbox = SandboxInstance;
        if (ShowLinuxSettings) c.Linux = UseCustomLinux ? _ownLinux : null;
        try
        {
            _services.Instances.Save(Instance.Model);
        }
        catch (Exception ex)
        {
            _services.Toasts.Error("Couldn't save the settings", ex.Message);
            return;
        }
        Instance.Refresh();
        _services.InstanceStore.NotifyChanged();
        _ = FlashSavedAsync();
    }

    private async Task FlashSavedAsync()
    {
        _savedFade?.Cancel();
        var cts = _savedFade = new CancellationTokenSource();
        ShowSaved = true;
        try
        {
            await Task.Delay(1600, cts.Token);
            ShowSaved = false;
        }
        catch (TaskCanceledException)
        {
            // a newer save restarted the indicator
        }
    }

    [RelayCommand]
    private async Task BrowseJavaAsync()
    {
        var storage = _services.MainWindow?.StorageProvider;
        if (storage is null) return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a Java executable",
            AllowMultiple = false,
            FileTypeFilter = OperatingSystem.IsWindows()
                ? new[] { new FilePickerFileType("Java") { Patterns = new[] { "java.exe", "javaw.exe" } } }
                : null,
        });
        if (files.Count > 0) JavaPath = files[0].TryGetLocalPath();
    }

    [RelayCommand]
    private void Repair()
    {
        if (Instance.IsBusy)
        {
            _services.Toasts.Warning("Close the game first");
            return;
        }
        Instance.Model.Config.InstalledVersionId = null;
        _services.Instances.Save(Instance.Model);
        _services.Toasts.Info("Repair scheduled", "Game files and the mod loader will be re-checked on the next launch.");
    }

    [RelayCommand]
    private void Duplicate()
    {
        if (Instance.IsPreparing) // it isn't all there yet
        {
            _services.Toasts.Info($"Wait for {Instance.Name}", $"{Instance.StatusText}. Try again once it's done.");
            return;
        }
        var copy = _services.Instances.Duplicate(Instance.Model, Instance.Name + " (copy)");
        var vm = _services.InstanceStore.Add(copy);
        _services.Toasts.Success("Instance duplicated", copy.Config.Name);
        _services.Navigator?.OpenInstance(vm);
    }

    [RelayCommand]
    private async Task DeleteInstanceAsync()
    {
        if (Instance.IsGameBusy)
        {
            _services.Toasts.Warning("Close the game first");
            return;
        }
        var confirmed = await ConfirmViewModel.ShowAsync(_services, $"Delete {Instance.Name}?",
            "This permanently deletes the instance, including its worlds, mods and settings. This can't be undone.",
            "Delete instance", danger: true, picture: new(ConfirmAct.Break, BlockArt.For(Instance)));
        if (!confirmed) return;
        if (Instance.IsGameBusy)
        {
            _services.Toasts.Warning("Close the game first");
            return;
        }

        // The handover can wait on a launch's sync gate. Hold Play off for that whole window, and check again before
        // deleting in case a launch got through before the flag was set.
        Instance.IsDeleting = true;
        try
        {
            var heir = await _services.Sync.HandOverBeforeDeleteAsync(Instance);
            if (Instance.IsGameBusy)
            {
                _services.Toasts.Warning("Close the game first");
                return;
            }
            _services.Instances.Delete(Instance.Model);
            _services.InstanceStore.Remove(Instance);
            _services.Navigator?.OpenLibrary();
            if (heir is null) _services.Toasts.Success($"Deleted {Instance.Name}");
            else _services.Toasts.Success($"Deleted {Instance.Name}", $"Sync now uses {heir}, which keeps the shared worlds and settings.");
        }
        catch (Exception ex)
        {
            _services.Toasts.Error("Couldn't delete the instance", ex.Message);
        }
        finally
        {
            Instance.IsDeleting = false;
        }
    }
}
