using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Controls.Scenes;
using Modal.Core.Loaders;
using Modal.Core.Mods;
using Modal.Services;

namespace Modal.ViewModels.Dialogs;

/// <summary>The project a link names, as looked up: its card, and who made it.</summary>
public sealed record LinkProject(ModSearchHit Hit, string Author);

/// <summary>What the player agreed to install: the file, and where (null for a modpack, which becomes an instance).</summary>
public sealed record LinkChoice(ModFile File, InstanceViewModel? Instance, string? World);

/// <summary>
/// A website's "Install with Modal" link (<see cref="ModalLink"/>), one dialog in steps: looking the project up (on
/// Modrinth or CurseForge, as the link says); for
/// anything but a modpack, which instance it goes into (and which world, for a data pack); then what's about to be
/// downloaded (name, creator, version, size, where) and a last "are you sure", since a website started it. Nothing is
/// downloaded before that.
/// </summary>
public sealed partial class LinkInstallViewModel : DialogViewModel
{
    private const string NewInstanceChoice = "new instance";

    private readonly AppServices _services;
    private readonly ModalLink _link;
    private CancellationTokenSource? _work;

    /// <summary>The link's platform: where the project is looked up, and its files come from.</summary>
    private IModProvider Provider => _link.Source == ModSource.CurseForge ? _services.CurseForge : _services.Modrinth;

    private IProjectDetailsProvider Details => _link.Source == ModSource.CurseForge ? _services.CurseForge : _services.Modrinth;

    /// <summary>"Modrinth" or "CurseForge".</summary>
    public string SourceName => _link.SourceName;

    private LinkInstallViewModel(AppServices services, ModalLink link, LinkProject? project, InstanceViewModel? preselected)
    {
        _services = services;
        _link = link;
        _project = project;
        OnProjectChanged(project);
        _preselected = preselected;
    }

    private readonly InstanceViewModel? _preselected;

    /// <summary>Shows the link's project, asks, and installs it if the player agrees.</summary>
    public static async Task RunAsync(AppServices services, ModalLink link)
    {
        UsageLog.Note("link", "opened " + link);
        LinkProject? project = null;
        InstanceViewModel? preselected = null;
        while (true)
        {
            var dialog = new LinkInstallViewModel(services, link, project, preselected);
            var result = await services.Dialogs.ShowAsync(dialog);
            project = dialog.Project;
            if (result is string choice && choice == NewInstanceChoice)
            {
                // The new-instance dialog takes this one's place; then back here, with the new instance picked.
                preselected = await NewInstanceViewModel.ShowAsync(services) ?? preselected;
                continue;
            }
            if (result is LinkChoice install && project is not null) await InstallAsync(services, project, install);
            return;
        }
    }

    // ------------------------------------------------------------ steps

    public enum Steps { Loading, Pick, Confirm, Failed }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoading), nameof(IsPicking), nameof(IsConfirming), nameof(IsFailed), nameof(CanGoBack), nameof(Byline))]
    private Steps _step;

    public bool IsLoading => Step == Steps.Loading;
    public bool IsPicking => Step == Steps.Pick;
    public bool IsConfirming => Step == Steps.Confirm;
    public bool IsFailed => Step == Steps.Failed;

    [ObservableProperty] private string _failure = "";

    /// <summary>The second step, while preparing it (the file for that instance is being looked up).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    private bool _isWorking;

    public override void OnOpened() => _ = StartAsync();

    public override void OnClosed() => _work?.Cancel();

    private async Task StartAsync()
    {
        _work = new CancellationTokenSource();
        var ct = _work.Token;
        try
        {
            if (Project is null)
            {
                Step = Steps.Loading;
                // CurseForge only answers with an API key (Settings › Mod platforms), as in Discover.
                if (!Provider.IsAvailable)
                {
                    NeedsKey = true;
                    Fail("CurseForge projects need a CurseForge API key. Add one in Settings › Mod platforms, then open the link again.");
                    return;
                }
                var hits = await Details.GetProjectsAsync(new[] { _link.ProjectId }, ct);
                if (hits.FirstOrDefault() is not { } hit)
                {
                    Fail($"This project isn't on {SourceName}. The link may be old, or the project may have been removed.");
                    return;
                }
                var author = hit.Author;
                if (author.Length == 0)
                    try
                    {
                        author = (await Details.GetDetailsAsync(hit.ProjectId, hit.Type, ct)).Author;
                    }
                    catch (ModPlatformException)
                    {
                        // Shown without its creator rather than not at all.
                    }
                Project = new LinkProject(hit with { Author = author }, author);
            }

            if (IsModpack) await ConfirmAsync(null, ct);
            else ShowPicker();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Fail(ex is ModPlatformException ? ex.Message : $"Couldn't reach {SourceName}. Check your internet connection and try again.");
        }
    }

    private void Fail(string message)
    {
        Failure = message;
        Step = Steps.Failed;
    }

    /// <summary>It's a CurseForge link and there's no API key yet: the failure offers Settings.</summary>
    [ObservableProperty] private bool _needsKey;

    [RelayCommand]
    private void OpenPlatformSettings()
    {
        Close();
        (_services.Navigator as MainWindowViewModel)?.OpenSettings("Mod platforms");
    }

    // ------------------------------------------------------------ the project

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(Byline), nameof(IsModpack), nameof(TypeName))]
    private LinkProject? _project;

    public string Title => Project is { } p ? $"Install {ProjectNames.Show(p.Hit.Title)}" : "Install from a link";

    /// <summary>"Mod by Author · Modrinth", under the name.</summary>
    public string Byline => Project is { } p
        ? (p.Author.Length > 0 ? $"{TypeName} by {p.Author}" : TypeName) + " · " + SourceName
        : IsFailed ? "From a website's link" : $"Looking it up on {SourceName}…";

    // ---- the picture: the project over the place it goes

    /// <summary>The project, once it's known.</summary>
    [ObservableProperty] private BlockArt? _block;

    /// <summary>The picked instance, or an empty place.</summary>
    [ObservableProperty] private IReadOnlyList<BlockArt?> _places = new BlockArt?[] { null };

    partial void OnProjectChanged(LinkProject? value) => Block = value is { } p ? BlockArt.FromUrl(p.Hit.IconUrl, BlockArt.For(ProjectNames.Show(p.Hit.Title))) : null;

    public bool IsModpack => Project?.Hit.Type == ContentType.Modpack;

    public string TypeName => (Project?.Hit.Type ?? ContentType.Mod) switch
    {
        ContentType.Modpack => "Modpack",
        ContentType.ResourcePack => "Resource pack",
        ContentType.DataPack => "Data pack",
        ContentType.Shader => "Shader",
        ContentType.World => "World",
        _ => "Mod",
    };

    // ------------------------------------------------------------ step 1: where

    public ObservableCollection<InstanceViewModel> Instances { get; } = new();
    public ObservableCollection<string> Worlds { get; } = new();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    private InstanceViewModel? _selectedInstance;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    private string? _selectedWorld;

    private bool NeedsWorld => Project?.Hit.Type == ContentType.DataPack;
    public bool HasInstances => Instances.Count > 0;
    public bool HasWorlds => NeedsWorld && Worlds.Count > 0;
    public bool HasNoWorlds => NeedsWorld && SelectedInstance is not null && Worlds.Count == 0;

    public string PickMessage => Project?.Hit.Type switch
    {
        ContentType.DataPack => "Data packs belong to a world. Choose the instance and the world to add it to.",
        ContentType.World => "The world will appear in this instance's singleplayer list.",
        ContentType.Shader => "Choose the modded instance to add it to. Shaders need Iris or OptiFine, which are mods.",
        ContentType.Mod => "Choose the modded instance to add it to. Modal picks the version made for it.",
        _ => "Choose the instance to add it to. Modal picks the version made for it.",
    };

    public string EmptyText => Project is { } p && ContentTypes.NeedsLoader(p.Hit.Type)
        ? "You don't have a modded instance yet. Make a Fabric, Forge, NeoForge or Quilt instance first."
        : "You don't have any instances yet. Make one first.";

    private void ShowPicker()
    {
        var type = Project!.Hit.Type;
        var needsLoader = ContentTypes.NeedsLoader(type);
        Instances.Clear();
        foreach (var instance in _services.InstanceStore.All.Where(i => !needsLoader || i.SupportsMods)) Instances.Add(instance);
        SelectedInstance = _preselected is not null && Instances.Contains(_preselected) ? _preselected : Instances.FirstOrDefault();
        OnPropertyChanged(nameof(HasInstances));
        OnPropertyChanged(nameof(PickMessage));
        OnPropertyChanged(nameof(EmptyText));
        Step = Steps.Pick;
    }

    partial void OnSelectedInstanceChanged(InstanceViewModel? value)
    {
        Places = new BlockArt?[] { value is null ? null : BlockArt.For(value) };
        Worlds.Clear();
        if (NeedsWorld && value is not null)
            foreach (var world in InstanceContentService.WorldNames(value.Model)) Worlds.Add(world);
        SelectedWorld = Worlds.FirstOrDefault();
        OnPropertyChanged(nameof(HasWorlds));
        OnPropertyChanged(nameof(HasNoWorlds));
    }

    private bool CanGoNext() => !IsWorking && SelectedInstance is not null && (!NeedsWorld || SelectedWorld is not null);

    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private async Task NextAsync()
    {
        try
        {
            await ConfirmAsync(SelectedInstance, _work?.Token ?? default);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Fail(ex is ModPlatformException ? ex.Message : $"Couldn't reach {SourceName}. Check your internet connection and try again.");
        }
    }

    [RelayCommand]
    private void NewInstance() => Close(NewInstanceChoice);

    // ------------------------------------------------------------ step 2: are you sure

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand))]
    private ModFile? _file;

    /// <summary>"New instance" for a modpack, otherwise the instance (and world) it goes into.</summary>
    [ObservableProperty] private string _intoText = "";
    [ObservableProperty] private string _versionText = "";
    [ObservableProperty] private string _sizeText = "";

    /// <summary>Said instead of the details when nothing fits (no version for that instance).</summary>
    [ObservableProperty] private string? _noFileText;

    /// <summary>The last word: what's about to be downloaded, by whom, how big, and from where (and how that place is kept safe).</summary>
    [ObservableProperty] private string _disclaimer = "";

    public bool CanGoBack => IsConfirming && !IsModpack;

    private async Task ConfirmAsync(InstanceViewModel? instance, CancellationToken ct)
    {
        var hit = Project!.Hit;
        IsWorking = true;
        try
        {
            ModFile? file;
            if (_link.VersionId is { } versionId)
                file = await Provider.GetFileAsync(hit.ProjectId, versionId, ct);
            else if (instance is null)
                file = await Provider.GetBestFileAsync(hit.ProjectId, "", LoaderType.Vanilla, hit.Type, ct);
            else
                file = await Provider.GetBestFileAsync(hit.ProjectId, instance.GameVersion, instance.Loader, hit.Type, ct);

            // What it needs comes with it: those not already in the instance count towards the size.
            var needed = new List<ModFile>();
            if (file is not null && instance is not null && hit.Type == ContentType.Mod && file.RequiredDependencies.Count > 0)
            {
                var have = ModInstaller.LoadIndex(instance.Model).Values.Select(r => r.ProjectId).ToHashSet();
                var lookups = file.RequiredDependencies.Where(d => !have.Contains(d.ProjectId)).Take(12).Select(d => d.VersionId is { } v
                    ? Provider.GetFileAsync(d.ProjectId, v, ct)
                    : Provider.GetBestFileAsync(d.ProjectId, instance.GameVersion, instance.Loader, ContentType.Mod, ct));
                needed.AddRange((await Task.WhenAll(lookups)).OfType<ModFile>());
            }

            // Some CurseForge authors only let CurseForge's own site hand their files out: nothing Modal can download.
            Blocked = file is not null && file.Source == ModSource.CurseForge && file.DownloadUrl is null;
            File = file;
            IntoText = instance is null
                ? "A new instance of its own"
                : SelectedWorld is { } world && NeedsWorld ? $"{instance.Name}, in {world}" : $"{instance.Name} ({instance.Subtitle})";
            NoFileText = file is null
                ? instance is null
                    ? "This modpack has no version Modal can install."
                    : $"There's no version of it for {instance.Subtitle}. Go back and pick another instance."
                : null;
            if (file is not null)
            {
                VersionText = file.VersionName;
                var total = file.Size + needed.Sum(n => n.Size);
                SizeText = total <= 0 ? "Unknown"
                    : needed.Count > 0 ? $"{Formatting.Bytes(total)}, with {needed.Count} required {(needed.Count == 1 ? "mod" : "mods")}"
                    : hit.Type == ContentType.Modpack ? $"{Formatting.Bytes(total)} for the pack, then the mods it lists"
                    : Formatting.Bytes(total);
                var by = Project.Author.Length > 0 ? $" by {Project.Author}" : "";
                // (The number and its unit kept on one line.)
                var size = total > 0 ? $" ({Formatting.Bytes(total).Replace(' ', ' ')}{(hit.Type == ContentType.Modpack ? " for the pack" : "")})" : "";
                Disclaimer = $"You're about to download {hit.Title}{by}{size} from {SourceName}. Projects there are checked when " +
                             "they're published, and anything harmful is taken down quickly once it's reported, so problems are rare.";
            }
            Step = Steps.Confirm;
            OnPropertyChanged(nameof(CanGoBack));
        }
        finally
        {
            IsWorking = false;
        }
    }

    [RelayCommand]
    private void Back() => ShowPicker();

    /// <summary>A CurseForge file its author only lets CurseForge's site hand out: shown, but it can't be installed here.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand))]
    private bool _blocked;

    [RelayCommand]
    private void OpenProjectPage()
    {
        if (Project is { } p) Platform.OpenUrl(p.Hit.WebUrl);
    }

    private bool CanInstall() => File is not null && !Blocked;

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private void Install() => Finish(new LinkChoice(File!, IsModpack ? null : SelectedInstance, NeedsWorld ? SelectedWorld : null), PlaceScene.Stays);

    [RelayCommand]
    private void Cancel() => Close();

    // ------------------------------------------------------------ installing

    private static async Task InstallAsync(AppServices services, LinkProject project, LinkChoice choice)
    {
        var hit = project.Hit;
        UsageLog.Note("link", $"installing {hit.Title} ({hit.Type})");
        if (choice.Instance is not { } target)
        {
            // A modpack becomes an instance, which shows its own progress in Instances.
            services.Navigator?.OpenLibrary();
            if (await services.Modpacks.InstallAsync(hit, choice.File.VersionId) is not null) services.Taste.Installed(hit);
            return;
        }

        // As from Discover: packs and shaders can go in while the game runs, nothing goes in while it's getting ready.
        if (target.IsPreparing)
        {
            services.Toasts.Warning($"{target.Name} is getting ready", "Open the link again once it has finished.");
            return;
        }
        if (target.IsRunning && hit.Type is not (ContentType.ResourcePack or ContentType.Shader))
        {
            services.Toasts.Warning("Close the game first", $"{target.Name} is running. Open the link again once it has closed.");
            return;
        }

        using var loading = services.Loading.Begin();
        try
        {
            var outcome = await Task.Run(() => services.ModInstaller.InstallAsync(
                hit.Source, hit.ProjectId, target.Model, hit.Type, choice.World, null, CancellationToken.None, choice.File.VersionId));
            if (outcome.Installed.Count > 0)
            {
                var extra = outcome.Installed.Count - 1;
                services.Toasts.Show(ToastKind.Success, $"Installed {hit.Title}",
                    extra > 0 ? $"Into {target.Name}, with {extra} required {(extra == 1 ? "mod" : "mods")}." : $"Into {target.Name}.",
                    "Open", () => services.Navigator?.OpenInstance(target, InstanceTab.Content));
                services.Taste.Installed(hit);
                services.InstanceStore.NotifyChanged();
            }
            foreach (var (title, url) in outcome.NeedsManualDownload)
                services.Toasts.Show(ToastKind.Warning, $"{title} needs a manual download",
                    $"Its author doesn't allow downloads through other apps. Download it from the website and drop it into the {ContentTypes.Folder(hit.Type)} folder.",
                    "Open page", () => Platform.OpenUrl(url));
        }
        catch (Exception ex)
        {
            if (MalwareBlockedViewModel.ShowFor(ex, services, BlockedWork.Install, hit.Title, hit.IconUrl)) return;
            services.Toasts.Error($"Couldn't install {hit.Title}",
                ex is ModPlatformException ? ex.Message : "Check your internet connection and try again.");
        }
    }
}
