using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Core.Mods;
using Modal.Services;
using Modal.UI.Icons;

namespace Modal.ViewModels.Dialogs;

/// <summary>Where something gets installed (or which instance plays a server).</summary>
public sealed record InstallTarget(InstanceViewModel Instance, string? World);

/// <summary>
/// Asks which instance to use when Discover is in "just browsing" mode, and which world a data pack goes
/// into. Also used by the Servers tab to pick the instance to play with.
/// </summary>
public sealed partial class InstallTargetViewModel : DialogViewModel
{
    private readonly AppServices _services;
    private readonly bool _needsWorld;

    private InstallTargetViewModel(AppServices services, string title, string message, string confirmText,
        LucideIconKind icon, IEnumerable<InstanceViewModel> instances, InstanceViewModel? preselected, bool needsWorld, bool needsLoader)
    {
        _services = services;
        _needsWorld = needsWorld;
        Title = title;
        Message = message;
        ConfirmText = confirmText;
        Icon = icon;
        NeedsLoader = needsLoader;
        foreach (var i in instances) Instances.Add(i);
        _selectedInstance = preselected is not null && Instances.Contains(preselected) ? preselected : Instances.FirstOrDefault();
        LoadWorlds();
    }

    /// <summary>Picks an instance (and a world for data packs) for installing <paramref name="title"/>.</summary>
    public static Task<InstallTarget?> ForInstallAsync(AppServices services, string title, ContentType type, InstanceViewModel? preselected)
    {
        var needsLoader = ContentTypes.NeedsLoader(type);
        var instances = services.InstanceStore.All.Where(i => !needsLoader || i.SupportsMods);
        var message = type switch
        {
            ContentType.DataPack => "Data packs belong to a world. Choose the instance and the world to add it to.",
            ContentType.World => "The world will appear in this instance's singleplayer list.",
            ContentType.Shader => "Choose the modded instance to add it to. Shaders need Iris or OptiFine, which are mods.",
            ContentType.Mod => "Choose the modded instance to add it to. Modal picks the right version for it.",
            _ => "Choose the instance to add it to. Modal picks the right version for it.",
        };
        var vm = new InstallTargetViewModel(services, $"Install {title}", message, "Install", LucideIconKind.Download,
            instances, preselected, type == ContentType.DataPack, needsLoader);
        return services.Dialogs.ShowAsync<InstallTarget>(vm);
    }

    /// <summary>Picks the instance to join a server with.</summary>
    public static Task<InstallTarget?> ForServerAsync(AppServices services, string serverName, InstanceViewModel? preselected)
    {
        var vm = new InstallTargetViewModel(services, $"Play on {serverName}",
            "Modal starts the instance and joins the server as soon as the game has loaded. The server is also added to its multiplayer list.",
            "Play", LucideIconKind.Play, services.InstanceStore.All, preselected, needsWorld: false, needsLoader: false);
        return services.Dialogs.ShowAsync<InstallTarget>(vm);
    }

    /// <summary>Picks the instance whose multiplayer list gets the server (without starting the game).</summary>
    public static Task<InstallTarget?> ForServerListAsync(AppServices services, string serverName, InstanceViewModel? preselected)
    {
        var vm = new InstallTargetViewModel(services, $"Add {serverName} to an instance",
            "It appears in the instance's multiplayer list, ready to join whenever you play.",
            "Add", LucideIconKind.Plus, services.InstanceStore.All, preselected, needsWorld: false, needsLoader: false);
        return services.Dialogs.ShowAsync<InstallTarget>(vm);
    }

    public string Title { get; }
    public string Message { get; }
    public string ConfirmText { get; }
    public LucideIconKind Icon { get; }
    public bool NeedsLoader { get; }

    public ObservableCollection<InstanceViewModel> Instances { get; } = new();
    public ObservableCollection<string> Worlds { get; } = new();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private InstanceViewModel? _selectedInstance;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private string? _selectedWorld;

    public bool HasInstances => Instances.Count > 0;
    public bool ShowWorlds => _needsWorld && SelectedInstance is not null;
    public bool HasNoWorlds => ShowWorlds && Worlds.Count == 0;
    public bool HasWorlds => ShowWorlds && Worlds.Count > 0;

    public string EmptyText => NeedsLoader
        ? "You don't have a modded instance yet. Create a Fabric, Forge, NeoForge or Quilt instance first."
        : "You don't have any instances yet. Create one first.";

    partial void OnSelectedInstanceChanged(InstanceViewModel? value) => LoadWorlds();

    private void LoadWorlds()
    {
        Worlds.Clear();
        if (_needsWorld && SelectedInstance is { } instance)
            foreach (var world in InstanceContentService.WorldNames(instance.Model)) Worlds.Add(world);
        SelectedWorld = Worlds.FirstOrDefault();
        OnPropertyChanged(nameof(ShowWorlds));
        OnPropertyChanged(nameof(HasNoWorlds));
        OnPropertyChanged(nameof(HasWorlds));
    }

    private bool CanConfirm() => SelectedInstance is not null && (!_needsWorld || SelectedWorld is not null);

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm() => Close(new InstallTarget(SelectedInstance!, _needsWorld ? SelectedWorld : null));

    [RelayCommand]
    private void Cancel() => Close();

    [RelayCommand]
    private async Task NewInstanceAsync()
    {
        // The new-instance dialog replaces this one, so re-ask afterwards with the new instance selected.
        var created = await NewInstanceViewModel.ShowAsync(_services);
        if (created is null) return;
        _services.Toasts.Info($"{created.Name} is ready", "Press Install again to add the content to it.");
    }
}
