using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Services;

namespace Modal.ViewModels.Dialogs;

/// <summary>Asks which server a plugin goes into, when Discover's Plugins tab has no server picked.</summary>
public sealed partial class PluginServerViewModel : DialogViewModel
{
    private readonly AppServices _services;

    private PluginServerViewModel(AppServices services, string title)
    {
        _services = services;
        Title = $"Install {title}";
        foreach (var s in services.Servers.All.Where(s => s.HasPlugins)) Servers.Add(s);
        _selectedServer = Servers.FirstOrDefault();
    }

    /// <summary>The server to install <paramref name="title"/> into, or null if the player cancelled.</summary>
    public static async Task<ServerViewModel?> ShowAsync(AppServices services, string title)
        => await services.Dialogs.ShowAsync(new PluginServerViewModel(services, title)) as ServerViewModel;

    public string Title { get; }

    public ObservableCollection<ServerViewModel> Servers { get; } = new();

    public bool HasServers => Servers.Count > 0;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private ServerViewModel? _selectedServer;

    private bool CanConfirm() => SelectedServer is not null;

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm() => Close(SelectedServer);

    [RelayCommand]
    private void Cancel() => Close();

    /// <summary>No Paper or Purpur server yet: makes one (Paper is picked first), then Install is pressed again.</summary>
    [RelayCommand]
    private async Task NewServerAsync()
    {
        // The new-server dialog replaces this one.
        var created = await NewServerViewModel.ShowAsync(_services);
        if (created is null) return;
        _ = created.InstallAsync(); // the software downloads meanwhile, as from the Servers page
        if (created.HasPlugins) _services.Toasts.Info($"{created.Name} is ready for plugins", "Press Install again to add it.");
        else _services.Toasts.Info($"{created.Name} doesn't run plugins", "Plugins need a Paper or Purpur server.");
    }
}
