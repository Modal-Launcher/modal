using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Controls.Scenes;
using Modal.Core.Instances;
using Modal.Core.Loaders;
using Modal.Core.Mods;
using Modal.Core.Worlds;
using Modal.Services;

namespace Modal.ViewModels.Dialogs;

/// <summary>What was agreed to: a plan to carry out, or mods to put back; and whether worlds are backed up first.</summary>
public sealed record LoaderSwitchChoice(LoaderPlan? Plan, KeptLoader? Restore, bool BackUpWorlds);

/// <summary>A mod in the review: its picture, name, and what happens to it.</summary>
public sealed partial class LoaderModRow
{
    public LoaderModRow(string name, string? iconUrl, byte[]? iconBytes, string detail, string? link = null, bool isOff = false)
    {
        Name = ProjectNames.Show(name);
        Detail = detail;
        Link = link;
        IsOff = isOff;
        if (iconBytes is { Length: > 0 })
        {
            try
            {
                using var stream = new MemoryStream(iconBytes);
                IconBitmap = Bitmap.DecodeToWidth(stream, 64);
            }
            catch
            {
                // a picture Modal can't show: the project's own, or none
            }
        }
        IconUrl = IconBitmap is null ? iconUrl : null;
    }

    public string Name { get; }
    public string Detail { get; }

    /// <summary>The page a file can be downloaded from by hand.</summary>
    public string? Link { get; }
    public bool HasLink => Link is not null;

    /// <summary>Turned off in the instance (it stays that way).</summary>
    public bool IsOff { get; }
    public Bitmap? IconBitmap { get; }
    public string? IconUrl { get; }
    public bool HasNoIcon => IconBitmap is null && IconUrl is null;

    [RelayCommand]
    private void Open()
    {
        if (Link is not null) Platform.OpenUrl(Link);
    }
}

/// <summary>
/// Moving an instance to another loader, reviewed first: which of its mods come along (and as what), what's added for them,
/// what has to stay behind, and a backup of its worlds. Nothing changes until it's agreed to.
/// </summary>
public sealed partial class LoaderSwitchViewModel : DialogViewModel
{
    /// <summary>Mods that come along are what's expected: this many show, the rest on request.</summary>
    private const int FirstRows = 6;

    private const string ModMenu = "mOgUt4GM"; // on Modrinth

    private readonly AppServices _services;
    private readonly InstanceViewModel _instance;
    private readonly LoaderType _loader;
    private readonly KeptLoader? _kept;
    private readonly CancellationTokenSource _closed = new();
    private LoaderPlan? _plan;
    private List<LoaderModRow> _along = new();

    /// <param name="kept">Mods the instance had on that loader: offered as they were, instead of moving today's over.</param>
    public LoaderSwitchViewModel(AppServices services, InstanceViewModel instance, LoaderType loader, KeptLoader? kept)
    {
        _services = services;
        _instance = instance;
        _loader = loader;
        _kept = kept;
        _mode = kept is null ? null : Modes[0];
    }

    private string LoaderName => LoaderInfo.DisplayName(_loader);

    public string Title => $"Switch to {LoaderName}";
    public string SwitchText => $"Switch to {LoaderName}";

    /// <summary>"Survival Plus stays on Minecraft 1.21.1. Its worlds, settings and packs stay as they are."</summary>
    public string Message => $"{_instance.Name} stays on Minecraft {_instance.GameVersion}. Its worlds, settings, resource packs and screenshots stay in place.";

    // ---- the mods it had there, or today's

    public bool HasKept => _kept is not null;
    public IReadOnlyList<string> Modes { get; } = new[] { "Mods from last time", "Today's mods" };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsesKept), nameof(ShowPlan), nameof(ShowLoading), nameof(ShowError), nameof(CanSwitch), nameof(Picture))]
    private string? _mode;

    public bool UsesKept => _kept is not null && Mode == Modes[0];

    [ObservableProperty] private string _keptText = "";

    partial void OnModeChanged(string? value)
    {
        if (!UsesKept && _plan is null && !IsLoading) _ = LoadAsync();
    }

    // ---- today's mods on the other loader

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPlan), nameof(ShowLoading), nameof(CanSwitch), nameof(Picture))]
    private bool _isLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPlan), nameof(ShowError), nameof(CanSwitch), nameof(Picture))]
    private string? _error;

    /// <summary>There's no such loader for this Minecraft version: trying again wouldn't help.</summary>
    [ObservableProperty] private bool _canRetry;

    [ObservableProperty] private string _loadingText = "";

    // ---- the picture: its mods going from one loader to the other

    private IReadOnlyList<ModCube> _planCubes = Array.Empty<ModCube>(), _keptCubes = Array.Empty<ModCube>();

    public ModsPicture Picture => new(BlockArt.LoaderColor(_instance.Loader), _instance.LoaderName, BlockArt.LoaderColor(_loader), LoaderName,
        UsesKept ? _keptCubes : ShowPlan ? _planCubes : Array.Empty<ModCube>());

    private static ModCube Cube(InstalledMod mod, ModFate fate) => new(() => new LoaderModRow(mod.DisplayName, mod.IconUrl, mod.IconBytes, "") is var row && row.IconBitmap is { } picture
        ? BlockArt.For(picture) : BlockArt.FromUrl(row.IconUrl, BlockArt.For(row.Name)), fate);

    public bool ShowLoading => IsLoading && !UsesKept;
    public bool ShowError => Error is not null && !UsesKept;
    public bool ShowPlan => _plan is not null && !IsLoading && Error is null && !UsesKept;
    public bool CanSwitch => UsesKept || ShowPlan;

    /// <summary>"31 of 36 mods come along", or what happens when there's nothing to bring.</summary>
    public string Summary
    {
        get
        {
            if (_plan is not { } plan) return "";
            var all = plan.Mods.Count;
            if (_loader == LoaderType.Vanilla) return all == 0 ? "This instance has no mods" : all == 1 ? "Its mod is set aside" : $"Its {all} mods are set aside";
            if (all == 0) return "This instance has no mods yet";
            var along = plan.ComingAlong.Count();
            if (along == all) return all == 1 ? "Its mod comes along" : $"All {all} mods come along";
            return $"{along} of {all} mods come along";
        }
    }

    public string SummaryText
    {
        get
        {
            if (_plan is not { } plan) return "";
            var size = plan.DownloadSize > 0 ? $" {Formatting.Bytes(plan.DownloadSize)} to download." : "";
            if (_loader == LoaderType.Vanilla)
                return plan.Mods.Count == 0
                    ? "Vanilla runs Minecraft without a mod loader."
                    : $"Vanilla can't run mods, and shader packs need one. Modal keeps them, so switching back to {_instance.LoaderName} brings them back.";
            var version = $"It gets {LoaderName} {plan.LoaderVersion}, the recommended version.";
            return plan.Mods.Count == 0 ? version : $"{version}{size} The mods it has now are kept, so you can switch back to {_instance.LoaderName}.";
        }
    }

    public ObservableCollection<LoaderModRow> Along { get; } = new();
    public ObservableCollection<LoaderModRow> Added { get; } = new();
    public ObservableCollection<LoaderModRow> LeftOut { get; } = new();
    public ObservableCollection<LoaderModRow> NotNeeded { get; } = new();

    public string AlongTitle => $"Come along  {_along.Count}";
    public string AddedTitle => $"Added  {Added.Count}";
    public string LeftOutTitle => $"Stay behind  {LeftOut.Count}";
    public string NotNeededTitle => $"Not needed on {LoaderName}  {NotNeeded.Count}";
    public bool HasAlong => _along.Count > 0;
    public bool HasAdded => Added.Count > 0;
    public bool HasLeftOut => LeftOut.Count > 0;
    public bool HasNotNeeded => NotNeeded.Count > 0;
    public bool HasMoreAlong => Along.Count < _along.Count;
    public string ShowAllText => $"Show all {_along.Count}";

    /// <summary>Things that will probably go wrong: a mod whose dependency has no file for the loader.</summary>
    public string? MissingText { get; private set; }
    public bool HasMissing => MissingText is not null;

    // ---- its worlds

    /// <summary>Worlds are opened with other mods from now on, so there's a copy from before unless it's declined.</summary>
    [ObservableProperty] private bool _backUpWorlds = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWorlds))]
    private int _worlds;

    [ObservableProperty] private string _worldsText = "";

    public bool HasWorlds => Worlds > 0;
    public string BackUpTitle => Worlds == 1 ? "Back up its world first" : $"Back up its {Worlds} worlds first";

    partial void OnWorldsChanged(int value) => OnPropertyChanged(nameof(BackUpTitle));

    public override void OnOpened()
    {
        _ = LoadWorldsAsync();
        if (_kept is { } kept) _ = DescribeKeptAsync(kept);
        if (!UsesKept) _ = LoadAsync();
    }

    public override void OnClosed() => _closed.Cancel();

    private async Task DescribeKeptAsync(KeptLoader kept)
    {
        var (mods, _) = await Task.Run(() => InstanceVersions.Measure(_instance.Model, kept));
        var (what, come) = mods == 1 ? ("The mod", "comes") : ($"The {mods} mods", "come");
        // Today's stay behind, last time's are back.
        var (now, then) = await Task.Run(() => (InstalledModsService.List(_instance.Model), InstalledModsService.List(InstanceVersions.AsInstance(_instance.Model, kept))));
        _keptCubes = now.Select(m => Cube(m, ModFate.Goes)).Concat(then.Select(m => Cube(m, ModFate.Comes))).ToList();
        OnPropertyChanged(nameof(Picture));
        KeptText = $"{what} it had on {LoaderName} {kept.LoaderVersion} {come} back as they were, with nothing to download. "
                   + (_instance.Loader == LoaderType.Vanilla ? "" : $"The ones it has now are kept with {_instance.LoaderName}.");
    }

    private async Task LoadWorldsAsync()
    {
        try
        {
            var (count, size) = await Task.Run(() =>
            {
                var worlds = WorldReader.List(_instance.Model);
                return (worlds.Count, worlds.Sum(w => WorldBackups.SizeOf(w.Path)));
            });
            WorldsText = $"Up to {Formatting.Bytes(size)}. Blocks and items from a mod that's gone disappear from a world once it's opened, and only a backup brings them back.";
            Worlds = count;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // can't be read: nothing to offer
        }
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        IsLoading = true;
        Error = null;
        CanRetry = false;
        LoadingText = _loader == LoaderType.Vanilla ? "Reading its mods" : $"Looking for its mods on {LoaderName}";
        try
        {
            string? version = null;
            if (_loader != LoaderType.Vanilla)
            {
                version = await _services.LoaderSwitch.VersionForAsync(_loader, _instance.GameVersion, _closed.Token);
                if (version is null)
                {
                    Error = $"{LoaderName} isn't available for Minecraft {_instance.GameVersion}.";
                    return;
                }
            }
            _plan = await _services.LoaderSwitch.PlanAsync(_instance, _loader, version, _closed.Token);
            ShowRows(_plan);
        }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            CanRetry = true;
            Error = ex is HttpRequestException or ModPlatformException or OperationCanceledException
                ? "Couldn't look for its mods. Check your internet connection. Nothing was changed."
                : ex.Message;
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void ShowRows(LoaderPlan plan)
    {
        foreach (var list in new[] { Along, Added, LeftOut, NotNeeded }) list.Clear();
        _along = new();
        if (_loader != LoaderType.Vanilla)
        {
            // Changes first (they're news), the jars that stay after them
            _along = plan.ComingAlong.OrderBy(m => m.Move switch { LoaderMove.Replaced => 0, LoaderMove.Changes => 1, _ => 2 })
                .Select(m => Row(m, m.Move switch
                {
                    LoaderMove.Replaced => $"Replaced by {m.Project!.Title}, which does the same on {LoaderName}",
                    LoaderMove.Changes => m.Mod.Version is { Length: > 0 } was && was != m.File!.VersionName ? $"{was}  →  {m.File.VersionName}" : m.File!.VersionName,
                    _ => $"The same file works on {LoaderName}",
                })).ToList();
            foreach (var row in _along.Take(FirstRows + 1 == _along.Count ? _along.Count : FirstRows)) Along.Add(row);
            foreach (var a in plan.Added)
                Added.Add(new LoaderModRow(a.Project.Title, a.Project.IconUrl, null, a.NeededBy.Length > 0 ? $"Needed by {ProjectNames.Show(a.NeededBy)}" : $"Most {LoaderName} mods need it"));
            foreach (var m in plan.LeftOut)
                LeftOut.Add(Row(m, m.Move switch
                {
                    LoaderMove.ByHand => $"Its author only allows downloads on CurseForge's site",
                    LoaderMove.Unknown => "Modal doesn't know this file, so it can't look for another",
                    _ => $"No {LoaderName} version for Minecraft {_instance.GameVersion}",
                }, m.Move == LoaderMove.ByHand ? m.File?.WebUrl : null));
            foreach (var m in plan.NotNeeded)
                NotNeeded.Add(Row(m, m.Project is { } same ? $"{same.Title} already does its job"
                    : m.Mod.Record?.ProjectId == ModMenu ? $"{LoaderName} has a list of mods of its own"
                    : $"Only {_instance.LoaderName} mods use it"));
        }
        _planCubes = plan.Mods.Select(m => Cube(m.Mod, m.Move switch
            {
                LoaderMove.Changes or LoaderMove.Replaced when _loader != LoaderType.Vanilla => ModFate.Changes,
                _ when _loader != LoaderType.Vanilla && plan.ComingAlong.Contains(m) => ModFate.Stays,
                _ => ModFate.Goes,
            })).Concat(plan.Added.Select(a => new ModCube(a.Project.Title, a.Project.IconUrl, ModFate.Comes))).ToList();
        MissingText = plan.Missing.Count == 0 ? null
            : string.Join(" ", plan.Missing.Take(4).Select(m => $"{ProjectNames.Show(m.Mod)} needs {m.Needs}, which has no {LoaderName} version."))
              + " The game may not start until you turn " + (plan.Missing.Select(m => m.Mod).Distinct().Count() == 1 ? "it" : "them") + " off.";
        OnPropertyChanged(string.Empty);
    }

    private static LoaderModRow Row(LoaderMoveItem item, string detail, string? link = null) =>
        new(item.Title, item.IconUrl, item.Mod.IconBytes, detail, link, !item.Mod.Enabled);

    [RelayCommand]
    private void ShowAll()
    {
        foreach (var row in _along.Skip(Along.Count)) Along.Add(row);
        OnPropertyChanged(nameof(HasMoreAlong));
    }

    [RelayCommand]
    private void Switch()
    {
        if (CanSwitch) Finish(new LoaderSwitchChoice(UsesKept ? null : _plan, UsesKept ? _kept : null, BackUpWorlds && HasWorlds), ModsScene.Stays);
    }

    [RelayCommand]
    private void Cancel() => Close();
}
