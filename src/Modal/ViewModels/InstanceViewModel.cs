using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Core.Instances;
using Modal.Core.Launch;
using Modal.Core.Loaders;
using Modal.Services;
using Modal.UI.Icons;

namespace Modal.ViewModels;

public enum InstanceState
{
    Idle,
    Preparing,
    Running,
}

public sealed record LogLineViewModel(string Text, LogLevel Level)
{
    public bool IsError => Level == LogLevel.Error;
    public bool IsWarn => Level == LogLevel.Warn;
    public bool IsDebug => Level == LogLevel.Debug;
}

/// <summary>
/// One instance as shown anywhere in the UI. There is exactly one of these per instance (owned by
/// <see cref="InstanceStore"/>), so launch progress and running state look the same on every page.
/// </summary>
public sealed partial class InstanceViewModel : ObservableObject
{
    private const int MaxLogLines = 3000;

    private readonly AppServices _services;
    private readonly ConcurrentQueue<LogLineViewModel> _pendingLog = new();
    private int _flushScheduled;

    public InstanceViewModel(AppServices services, Instance model)
    {
        _services = services;
        Model = model;
    }

    public Instance Model { get; }

    public string Id => Model.Id;
    public string Name => Model.Config.Name;
    public string GameVersion => Model.Config.GameVersion;
    public LoaderType Loader => Model.Config.Loader;
    public string LoaderName => LoaderInfo.DisplayName(Loader);
    public string? LoaderVersion => Model.Config.LoaderVersion;
    public bool SupportsMods => Model.SupportsMods;

    public string Subtitle => Loader == LoaderType.Vanilla ? $"Minecraft {GameVersion}" : $"{LoaderName} · {GameVersion}";

    public LucideIconKind Icon =>
        Model.Config.Icon is { } icon && Enum.TryParse<LucideIconKind>(icon, out var kind) ? kind : LoaderIcon(Loader);

    /// <summary>No icon was chosen for it: it shows Modal's default (its letter).</summary>
    public bool UsesDefaultIcon => Model.Config.Icon is not { } icon || !Enum.TryParse<LucideIconKind>(icon, out _);

    private Avalonia.Media.Imaging.Bitmap? _iconImage;
    private bool _iconImageLoaded;

    /// <summary>The instance's own picture (chosen in its settings, or a modpack's icon), shown instead of <see cref="Icon"/>.</summary>
    public Avalonia.Media.Imaging.Bitmap? IconImage
    {
        get
        {
            if (_iconImageLoaded) return _iconImage;
            _iconImageLoaded = true;
            if (Model.IconPath is not { } path) return null;
            try
            {
                using var stream = File.OpenRead(path);
                _iconImage = Avalonia.Media.Imaging.Bitmap.DecodeToWidth(stream, 256);
            }
            catch
            {
                _iconImage = null; // a format that can't be shown (SVG…): the built-in icon stands in
            }
            return _iconImage;
        }
    }

    public bool HasIconImage => IconImage is not null;
    public bool HasNoIconImage => !HasIconImage;

    /// <summary>A picture or a module's icon instead of the default one ("Use default icon" has something to do).</summary>
    public bool HasCustomIcon => HasIconImage || !UsesDefaultIcon;

    /// <summary>Call after the picture changed on disk.</summary>
    public void ReloadIcon()
    {
        _iconImageLoaded = false;
        _iconImage = null;
        OnPropertyChanged(nameof(IconImage));
        OnPropertyChanged(nameof(HasIconImage));
        OnPropertyChanged(nameof(HasNoIconImage));
        OnPropertyChanged(nameof(Icon));
        OnPropertyChanged(nameof(UsesDefaultIcon));
        OnPropertyChanged(nameof(HasCustomIcon));
    }

    /// <summary>
    /// The picture at the top of the instance's page and behind it on Home: the one chosen for it, else its modpack's.
    /// Without either it has none; screenshots only become a banner when picked.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBanner), nameof(HasOwnBanner), nameof(BannerTip))]
    private string? _banner;

    public bool HasBanner => Banner is not null;

    /// <summary>A banner chosen for it (removing it goes back to the modpack's, or to none).</summary>
    public bool HasOwnBanner => Model.BannerPath is not null;

    public string BannerTip => HasOwnBanner ? "Change the banner"
        : HasBanner ? "The modpack's banner. Click to use one of your own."
        : "Add a banner";

    /// <summary>Reads <see cref="Banner"/> again (a modpack's is looked up once and remembered).</summary>
    public async Task LoadBannerAsync()
    {
        if (Model.BannerPath is { } chosen)
        {
            Banner = chosen;
            return;
        }
        var pack = await _services.Modpacks.BannerAsync(this);
        Banner = Model.BannerPath ?? pack; // one may have been chosen during the lookup
    }

    [RelayCommand]
    private Task ChooseBannerAsync() => Dialogs.InstanceBannerViewModel.ShowAsync(_services, this);

    public static LucideIconKind LoaderIcon(LoaderType loader) => loader switch
    {
        LoaderType.Fabric => LucideIconKind.Scroll,
        LoaderType.Forge => LucideIconKind.Anvil,
        LoaderType.NeoForge => LucideIconKind.Flame,
        LoaderType.Quilt => LucideIconKind.Grid2x2,
        _ => LucideIconKind.Box,
    };

    public string LastPlayedText => Model.Config.LastPlayed is { } last ? "Played " + Formatting.Relative(last) : "Never played";

    public string PlaytimeText => Formatting.Playtime(Model.Config.PlaytimeSeconds);

    // ------------------------------------------------------------ launch state

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle), nameof(IsPreparing), nameof(IsRunning), nameof(IsBusy), nameof(StatusText))]
    private InstanceState _state;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private string? _stage;

    [ObservableProperty]
    private string? _stageDetail;

    [ObservableProperty]
    private double _progress;

    [ObservableProperty]
    private bool _isProgressIndeterminate = true;

    /// <summary>Set while a delete is waiting on sync handover, so Play can't start into a doomed instance.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle), nameof(IsBusy), nameof(StatusText))]
    private bool _isDeleting;

    public bool IsIdle => State == InstanceState.Idle && !IsDeleting;
    public bool IsPreparing => State == InstanceState.Preparing;
    public bool IsRunning => State == InstanceState.Running;
    public bool IsBusy => State != InstanceState.Idle || IsDeleting;

    /// <summary>Busy because a game is launching or running, not because the instance is being deleted.</summary>
    public bool IsGameBusy => State != InstanceState.Idle;

    public string StatusText => IsDeleting ? "Deleting" : State switch
    {
        InstanceState.Preparing => Stage ?? "Preparing",
        InstanceState.Running => "Running",
        _ => LastPlayedText,
    };

    internal CancellationTokenSource? PrepareCancellation { get; set; }

    public void Report(LaunchProgress p)
    {
        Stage = p.Stage;
        StageDetail = p.Detail;
        if (p.Fraction is { } f)
        {
            IsProgressIndeterminate = false;
            Progress = Math.Clamp(f * 100, 0, 100);
        }
        else
        {
            IsProgressIndeterminate = true;
        }
    }

    // ------------------------------------------------------------ log

    public ObservableCollection<LogLineViewModel> Log { get; } = new();

    /// <summary>Thread-safe; lines are batched onto the UI thread so a chatty game can't flood it.</summary>
    public void AppendLog(string text, LogLevel level = LogLevel.Info)
    {
        _pendingLog.Enqueue(new LogLineViewModel(text, level));
        if (Interlocked.Exchange(ref _flushScheduled, 1) != 0) return;
        // The game's output arrives on background threads, and a timer started there never fires (which left the
        // flag set and the Logs tab silent for good): the timer is always started on the UI thread.
        if (Dispatcher.UIThread.CheckAccess()) ScheduleFlush();
        else Dispatcher.UIThread.Post(ScheduleFlush, DispatcherPriority.Background);
    }

    private void ScheduleFlush() => DispatcherTimer.RunOnce(FlushLog, TimeSpan.FromMilliseconds(80), DispatcherPriority.Background);

    private void FlushLog()
    {
        Interlocked.Exchange(ref _flushScheduled, 0);
        while (_pendingLog.TryDequeue(out var line))
            Log.Add(line);
        var excess = Log.Count - MaxLogLines;
        for (var i = 0; i < excess; i++) Log.RemoveAt(0);
    }

    // ------------------------------------------------------------ commands

    [RelayCommand]
    private Task PlayAsync() => _services.Sessions.LaunchAsync(this);

    [RelayCommand]
    private void Stop() => _services.Sessions.Stop(this);

    [RelayCommand]
    private void CancelLaunch() => PrepareCancellation?.Cancel();

    [RelayCommand]
    private void OpenFolder() => Platform.OpenFolder(Model.GameDirectory);

    /// <summary>
    /// Saves the instance as a Modrinth modpack (.mrpack): what's on Modrinth linked, the rest and its settings
    /// included, worlds left out. It installs in Modal (Instances › Import) and in other launchers.
    /// </summary>
    [RelayCommand]
    private async Task ExportAsync()
    {
        if (_services.MainWindow?.StorageProvider is not { } storage) return;
        var file = await storage.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
        {
            Title = "Export " + Name,
            SuggestedFileName = string.Concat(Name.Split(Path.GetInvalidFileNameChars())) + ".mrpack",
            DefaultExtension = "mrpack",
            FileTypeChoices = new[] { new Avalonia.Platform.Storage.FilePickerFileType("Modrinth modpack") { Patterns = new[] { "*.mrpack" } } },
        });
        if (file is null || Avalonia.Platform.Storage.StorageProviderExtensions.TryGetLocalPath(file) is not { } target) return;

        using var loading = _services.Loading.Begin();
        try
        {
            var version = Model.Config.VersionLabel is { Length: > 0 } label ? label : DateTime.Now.ToString("yyyy.MM.dd");
            var result = await Task.Run(() => Modal.Core.Mods.ModpackExporter.ExportAsync(Model, Name, version, _services.Modrinth, target));
            _services.Toasts.Show(ToastKind.Success, "Exported " + Name,
                result.Linked == 1 ? "1 file links to Modrinth; the rest is in the pack." : $"{result.Linked} files link to Modrinth; the rest is in the pack.",
                "Show in folder", () => Platform.RevealFile(target));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Modal.Core.Mods.ModPlatformException)
        {
            _services.Toasts.Error("Couldn't export " + Name, ex is Modal.Core.Mods.ModPlatformException ? ex.Message : "Modal couldn't write the file there.");
        }
    }

    // Playing with the same mods as a friend (SharedMods)

    /// <summary>The friend's list it keeps to, if any.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FriendListLabel))]
    private InstanceFriendList? _friendList;

    /// <summary>Friends can have its mods.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShareTip))]
    private bool _isShared;

    public string ShareTip => IsShared ? "Shared with friends" : "Share with friends";

    /// <summary>"3 to match", while some of its mods differ from the friend's.</summary>
    public Controls.ModListLabel? FriendListLabel => FriendList is { Count: > 0 and var n }
        ? new($"{n} to match", n == 1 ? "1 mod is different from your friend's" : $"{n} mods are different from your friend's", IsAccent: true) : null;

    [RelayCommand]
    private Task ShareModsAsync() => Dialogs.ShareModsViewModel.ShowAsync(_services, this);

    [RelayCommand]
    private Task OpenFriendModsAsync() => Dialogs.FriendModsViewModel.ShowAsync(_services, this);

    [RelayCommand]
    private void Open() => _services.Navigator?.OpenInstance(this);

    // The right-click menu on an instance (Home's featured one, and every instance card).

    [RelayCommand]
    private void OpenContent() => _services.Navigator?.OpenInstance(this, InstanceTab.Content);

    /// <summary>Discover, adding to this instance: mods when it can load them, resource packs otherwise.</summary>
    [RelayCommand]
    private void AddContent() =>
        _services.Navigator?.OpenDiscover(this, SupportsMods ? Core.Mods.ContentType.Mod : Core.Mods.ContentType.ResourcePack);

    [RelayCommand]
    private void OpenSettings() => _services.Navigator?.OpenInstance(this, InstanceTab.Settings);

    [RelayCommand]
    private void OpenLogs() => _services.Navigator?.OpenInstance(this, InstanceTab.Logs);

    /// <summary>
    /// Where its menu can move it: every category, and out of them all when it's in one. The one it's in is marked.
    /// (A list made when the menu opens, so it's never out of date.)
    /// </summary>
    public IReadOnlyList<CategoryChoice> CategoryChoices()
    {
        var categories = _services.Categories;
        var current = categories.Of(this);
        var choices = categories.All
            .Select(c => new CategoryChoice(string.IsNullOrWhiteSpace(c.Name) ? "New category" : c.Name, ReferenceEquals(c, current),
                new RelayCommand(() => categories.Move(this, c))))
            .ToList();
        if (current is not null) choices.Add(new CategoryChoice("No category", false, new RelayCommand(() => categories.Move(this, null)), IsNone: true));
        return choices;
    }

    /// <summary>Re-reads everything derived from the instance config (after edits or a launch).</summary>
    public void Refresh()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(Icon));
        OnPropertyChanged(nameof(UsesDefaultIcon));
        OnPropertyChanged(nameof(HasCustomIcon));
        OnPropertyChanged(nameof(LastPlayedText));
        OnPropertyChanged(nameof(PlaytimeText));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(LoaderVersion));
        // Another of its versions put in use (the version picker): its Minecraft and loader may differ.
        OnPropertyChanged(nameof(GameVersion));
        OnPropertyChanged(nameof(Loader));
        OnPropertyChanged(nameof(LoaderName));
        OnPropertyChanged(nameof(SupportsMods));
    }

    // ------------------------------------------------------------ content changed elsewhere

    private readonly Dictionary<string, string> _highlights = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Its mods or other content changed (files dropped in, a crash fix): the Content tab, if it's open, reads them
    /// again. UI thread.
    /// </summary>
    public event Action? ContentChanged;

    /// <summary>
    /// Says what changed, so the Content tab shows it: each file (full path, without ".disabled") with a word for what
    /// happened ("Just installed", "Turned on"…). The tab reads its list again and puts these first.
    /// </summary>
    public void NotifyContentChanged(IEnumerable<(string Path, string Label)> changes)
    {
        lock (_highlights)
            foreach (var (path, label) in changes)
                _highlights[ContentKey(path)] = label;
        Dispatcher.UIThread.Post(() => ContentChanged?.Invoke());
    }

    /// <summary>What changed since the Content tab last showed it (it's shown once).</summary>
    internal Dictionary<string, string> TakeContentHighlights()
    {
        lock (_highlights)
        {
            var taken = new Dictionary<string, string>(_highlights, StringComparer.OrdinalIgnoreCase);
            _highlights.Clear();
            return taken;
        }
    }

    /// <summary>A content file's path the same whether it's turned on or off.</summary>
    internal static string ContentKey(string path)
    {
        var full = Path.GetFullPath(path);
        return full.EndsWith(Core.Mods.InstalledModsService.DisabledSuffix, StringComparison.OrdinalIgnoreCase)
            ? full[..^Core.Mods.InstalledModsService.DisabledSuffix.Length]
            : full;
    }
}

/// <summary>The friend's list an instance keeps to: "Mods from Maya", and how many of its mods differ.</summary>
public sealed record InstanceFriendList(string Title, int Count);

/// <summary>A place an instance's menu can move it to: a category, or none.</summary>
public sealed record CategoryChoice(string Name, bool IsCurrent, System.Windows.Input.ICommand Move, bool IsNone = false)
{
    /// <summary>A closed folder: a category it isn't in.</summary>
    public bool ShowsFolder => !IsNone && !IsCurrent;
}
