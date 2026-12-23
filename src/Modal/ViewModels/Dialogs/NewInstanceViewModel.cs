using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Core.Loaders;
using Modal.Core.Minecraft;
using Modal.Services;
using Modal.UI.Icons;

namespace Modal.ViewModels.Dialogs;

/// <summary>
/// A loader the dialog offers. <paramref name="Logo"/> is the loader's own logo, for the loaders whose logo is free to use
/// (Fabric and Quilt: CC0; NeoForge: CC BY 4.0, credited in THIRD-PARTY-NOTICES.txt). Vanilla has a pixel grass block and
/// Forge a pixel anvil, both drawn for Modal: they aren't Mojang's art or Forge's logo, whose license doesn't clearly
/// cover it.
/// </summary>
public sealed record LoaderChoice(LoaderType Type, string Name, LucideIconKind Icon, string Description, string? Logo = null)
{
    private static readonly Dictionary<string, Bitmap> Loaded = new();

    /// <summary>The logo, read once from the app's assets; null when the loader has none.</summary>
    public Bitmap? LogoImage
    {
        get
        {
            if (Logo is null) return null;
            if (!Loaded.TryGetValue(Logo, out var bitmap))
                Loaded[Logo] = bitmap = new Bitmap(AssetLoader.Open(new Uri("avares://Modal/Assets/Loaders/" + Logo)));
            return bitmap;
        }
    }

    public bool HasLogo => Logo is not null;
}

public sealed partial class NewInstanceViewModel : DialogViewModel
{
    /// <summary>The docs' section on which loader suits what, linked from the mod loader's info pop-up.</summary>
    public const string LoaderDocsUrl = "https://modallauncher.com/docs#mod-loaders";

    private readonly AppServices _services;
    private List<ManifestVersion> _allVersions = new();
    private CancellationTokenSource? _loaderCts;

    private NewInstanceViewModel(AppServices services)
    {
        _services = services;
        _selectedLoader = Loaders[1]; // Fabric is the most common choice for modded play
        _showSnapshots = services.Settings.Current.ShowSnapshots;
    }

    public static async Task<InstanceViewModel?> ShowAsync(AppServices services)
        => await services.Dialogs.ShowAsync(new NewInstanceViewModel(services)) as InstanceViewModel;

    public IReadOnlyList<LoaderChoice> Loaders => AllLoaders;

    /// <summary>Every loader a new instance can use, in the order the dialog shows them.</summary>
    public static IReadOnlyList<LoaderChoice> AllLoaders { get; } = new[]
    {
        new LoaderChoice(LoaderType.Vanilla, "Vanilla", InstanceViewModel.LoaderIcon(LoaderType.Vanilla), "The game as Mojang ships it", "vanilla.png"),
        new LoaderChoice(LoaderType.Fabric, "Fabric", InstanceViewModel.LoaderIcon(LoaderType.Fabric), "Lightweight, fast updates", "fabric.png"),
        new LoaderChoice(LoaderType.Forge, "Forge", InstanceViewModel.LoaderIcon(LoaderType.Forge), "The classic big-modpack loader", "forge.png"),
        new LoaderChoice(LoaderType.NeoForge, "NeoForge", InstanceViewModel.LoaderIcon(LoaderType.NeoForge), "Modern community fork of Forge", "neoforge.png"),
        new LoaderChoice(LoaderType.Quilt, "Quilt", InstanceViewModel.LoaderIcon(LoaderType.Quilt), "Fabric-compatible, community-run", "quilt.png"),
    };

    public ObservableCollection<string> GameVersions { get; } = new();

    public ObservableCollection<LoaderVersion> LoaderVersions { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NamePlaceholder))]
    private string _name = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NamePlaceholder), nameof(IsModded))]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand))]
    private LoaderChoice _selectedLoader;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NamePlaceholder))]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand))]
    private string? _selectedGameVersion;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand))]
    private LoaderVersion? _selectedLoaderVersion;

    [ObservableProperty] private bool _showSnapshots;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand))]
    private bool _isLoadingVersions;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand))]
    private bool _isLoadingLoaderVersions;

    [ObservableProperty] private string? _loaderMessage;
    [ObservableProperty] private string? _error;

    public bool IsModded => SelectedLoader.Type != LoaderType.Vanilla;

    public string NamePlaceholder => SelectedGameVersion is null
        ? "My instance"
        : SelectedLoader.Type == LoaderType.Vanilla ? $"Minecraft {SelectedGameVersion}" : $"{SelectedLoader.Name} {SelectedGameVersion}";

    public override void OnOpened() => _ = LoadGameVersionsAsync();

    public override void OnClosed() => _loaderCts?.Cancel();

    partial void OnShowSnapshotsChanged(bool value) => FillGameVersions();

    partial void OnSelectedLoaderChanged(LoaderChoice value) => _ = LoadLoaderVersionsAsync();

    partial void OnSelectedGameVersionChanged(string? value) => _ = LoadLoaderVersionsAsync();

    private async Task LoadGameVersionsAsync()
    {
        IsLoadingVersions = true;
        Error = null;
        try
        {
            var manifest = await _services.Manifest.GetAsync();
            _allVersions = manifest.Versions;
            FillGameVersions();
        }
        catch (Exception)
        {
            Error = "Couldn't load the list of Minecraft versions. Check your internet connection.";
        }
        finally
        {
            IsLoadingVersions = false;
        }
    }

    private void FillGameVersions()
    {
        var previous = SelectedGameVersion;
        GameVersions.Clear();
        foreach (var v in _allVersions.Where(v => v.IsRelease || (ShowSnapshots && v.Type == "snapshot")))
            GameVersions.Add(v.Id);
        SelectedGameVersion = previous is not null && GameVersions.Contains(previous) ? previous : GameVersions.FirstOrDefault();
    }

    private async Task LoadLoaderVersionsAsync()
    {
        _loaderCts?.Cancel();
        LoaderVersions.Clear();
        SelectedLoaderVersion = null;
        LoaderMessage = null;
        if (!IsModded || SelectedGameVersion is not { } mc) return;

        var cts = _loaderCts = new CancellationTokenSource();
        IsLoadingLoaderVersions = true;
        try
        {
            var versions = await _services.Loader(SelectedLoader.Type).GetVersionsAsync(mc, cts.Token);
            if (cts.IsCancellationRequested) return;

            foreach (var v in versions.Take(60)) LoaderVersions.Add(v);
            SelectedLoaderVersion = LoaderVersions.FirstOrDefault(v => v.Recommended) ?? LoaderVersions.FirstOrDefault();
            if (LoaderVersions.Count == 0)
                LoaderMessage = $"{SelectedLoader.Name} isn't available for Minecraft {mc} yet.";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception)
        {
            if (!cts.IsCancellationRequested)
                LoaderMessage = $"Couldn't load {SelectedLoader.Name} versions. Check your internet connection.";
        }
        finally
        {
            if (ReferenceEquals(_loaderCts, cts)) IsLoadingLoaderVersions = false;
        }
    }

    private bool CanCreate() => SelectedGameVersion is not null && !IsLoadingVersions && !IsLoadingLoaderVersions
                                && (!IsModded || SelectedLoaderVersion is not null);

    [RelayCommand(CanExecute = nameof(CanCreate))]
    private void Create()
    {
        try
        {
            var name = string.IsNullOrWhiteSpace(Name) ? NamePlaceholder : Name.Trim();
            var instance = _services.Instances.Create(name, SelectedGameVersion!, SelectedLoader.Type, SelectedLoaderVersion?.Version);
            var vm = _services.InstanceStore.Add(instance);
            _services.Toasts.Success($"Created {instance.Config.Name}", "Press Play when you're ready — Modal downloads everything on first launch.");
            Close(vm);
        }
        catch (Exception ex)
        {
            Error = "Couldn't create the instance: " + ex.Message;
        }
    }

    [RelayCommand]
    private static void OpenLoaderDocs() => Platform.OpenUrl(LoaderDocsUrl);

    [RelayCommand]
    private void Cancel() => Close();
}
