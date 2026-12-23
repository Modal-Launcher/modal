using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Services;
using Modal.ViewModels.Dialogs;

namespace Modal.ViewModels.Pages;

/// <summary>The Servers page: every server as a card. A card opens the server's own page (with Back to return here).</summary>
public sealed partial class ServersViewModel : PageViewModel
{
    private readonly AppServices _services;

    public ServersViewModel(AppServices services)
    {
        _services = services;
        services.Servers.All.CollectionChanged += (_, _) => Filter();
        Filter();
        // The empty and no-match screens wait for the skeleton to finish: never both at once.
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(IsWarmingUp)) return;
            OnPropertyChanged(nameof(ShowEmpty));
            OnPropertyChanged(nameof(ShowNoMatches));
        };
    }

    public ObservableCollection<ServerViewModel> Items { get; } = new();

    [ObservableProperty] private string _search = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowEmpty))] private bool _isEmpty;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowNoMatches))] private bool _hasNoMatches;

    /// <summary>"No servers yet", once the page has loaded (not under its skeleton).</summary>
    public bool ShowEmpty => IsEmpty && !IsWarmingUp;

    public bool ShowNoMatches => HasNoMatches && !IsWarmingUp;

    public IReadOnlyList<int> SkeletonCards => Enumerable.Range(0, Math.Clamp(Items.Count, 1, 6)).ToList();

    partial void OnSearchChanged(string value) => Filter();

    public override void OnNavigatedTo()
    {
        foreach (var s in _services.Servers.All) s.Refresh();
    }

    private void Filter()
    {
        var all = _services.Servers.All;
        var q = Search.Trim();
        var matches = all.Where(s => q.Length == 0
                                     || s.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase)
                                     || s.SoftwareName.Contains(q, StringComparison.OrdinalIgnoreCase)
                                     || s.GameVersion.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        if (!matches.SequenceEqual(Items))
        {
            Items.Clear();
            foreach (var m in matches) Items.Add(m);
        }
        IsEmpty = all.Count == 0;
        HasNoMatches = !IsEmpty && Items.Count == 0;
        OnPropertyChanged(nameof(SkeletonCards));
    }

    [RelayCommand]
    private async Task NewServerAsync()
    {
        var created = await NewServerViewModel.ShowAsync(_services);
        if (created is null) return;
        _services.Navigator?.OpenServer(created);
        _ = created.InstallAsync(); // the software downloads while the player looks around
    }

    /// <summary>Brings in a server folder made elsewhere (it's copied, so the original stays as it was).</summary>
    [RelayCommand]
    private async Task ImportAsync()
    {
        if (_services.MainWindow?.StorageProvider is not { } storage) return;
        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Choose a server folder to import",
            AllowMultiple = false,
        });
        if (folders.Count == 0 || folders[0].TryGetLocalPath() is not { } path) return;
        if (!Directory.GetFiles(path, "*.jar").Any() && !File.Exists(Path.Combine(path, "server.properties")))
        {
            _services.Toasts.Warning("That doesn't look like a server", "Choose the folder with the server's jar and server.properties in it.");
            return;
        }
        using var loading = _services.Loading.Begin();
        try
        {
            var server = await Task.Run(() => _services.ServerManager.Import(path));
            var vm = _services.Servers.Add(server);
            _services.Toasts.Success($"Imported {vm.Name}", $"Detected {vm.VersionText}. You can correct it in the server's Settings.");
            _services.Navigator?.OpenServer(vm);
        }
        catch (Exception ex)
        {
            _services.Toasts.Error("Couldn't import the server", ex.Message);
        }
    }
}
