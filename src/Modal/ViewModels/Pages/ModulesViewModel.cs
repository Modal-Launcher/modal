using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Core.Modules;
using Modal.Services;
using Modal.UI.Icons;

namespace Modal.ViewModels.Pages;

/// <summary>
/// Settings › Modules: add one (dropped or chosen, then allowed after seeing what it may do), turn them on and off,
/// change their options, and, in developer mode, load one from the folder it's being written in.
/// </summary>
public sealed partial class ModulesViewModel : ObservableObject
{
    private readonly AppServices _services;

    public ModulesViewModel(AppServices services)
    {
        _services = services;
        foreach (var item in Items) item.PropertyChanged += OnItemChanged;
        Items.CollectionChanged += OnItemsChanged;
        _services.Modules.PauseChanged += OnPauseChanged;
    }

    /// <summary>All of them paused: a switch above the modules' own, for getting Modal back to only its own parts.</summary>
    public bool IsPaused
    {
        get => _services.Modules.IsPaused;
        set => _services.Modules.SetPaused(value);
    }

    public string PauseText => _services.Modules.PauseText;

    private void OnPauseChanged()
    {
        OnPropertyChanged(nameof(IsPaused));
        OnPropertyChanged(nameof(PauseText));
    }

    // Items is the app's own list (it outlives Settings): what's attached to it here comes off when Settings closes.
    private void OnItemsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        Counted();
        foreach (ModuleViewModel item in e.NewItems ?? Array.Empty<ModuleViewModel>()) item.PropertyChanged += OnItemChanged;
        foreach (ModuleViewModel item in e.OldItems ?? Array.Empty<ModuleViewModel>()) item.PropertyChanged -= OnItemChanged;
    }

    /// <summary>Settings has closed: stops following the module list.</summary>
    public void Detach()
    {
        Items.CollectionChanged -= OnItemsChanged;
        _services.Modules.PauseChanged -= OnPauseChanged;
        foreach (var item in Items) item.PropertyChanged -= OnItemChanged;
    }

    public ObservableCollection<ModuleViewModel> Items => _services.Modules.Items;

    public bool HasItems => Items.Count > 0;

    /// <summary>Beside "Added": how many are on.</summary>
    public string OnCount => $"{Items.Count(m => m.IsOn && m.IsSupported)} of {Items.Count} on";

    private void OnItemChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ModuleViewModel.IsOn) or "") OnPropertyChanged(nameof(OnCount));
    }

    private void Counted()
    {
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(OnCount));
    }

    // ------------------------------------------------------------ adding

    /// <summary>A module file is being dragged over Settings.</summary>
    [ObservableProperty]
    private bool _isDropTarget;

    [RelayCommand]
    private async Task ChooseFileAsync()
    {
        var storage = _services.MainWindow?.StorageProvider;
        if (storage is null) return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Add a module",
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("Modal modules") { Patterns = new[] { "*" + ModuleStore.Extension } } },
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path) await OpenAsync(path);
    }

    /// <summary>Files dropped on Settings while Modules is open: the first module among them.</summary>
    public async Task DropAsync(IReadOnlyList<string> paths)
    {
        var path = paths.FirstOrDefault(ModuleStore.IsPackage) ?? paths.FirstOrDefault();
        if (path is not null) await OpenAsync(path);
    }

    private async Task OpenAsync(string path)
    {
        try
        {
            // The pop-up in the middle: what it is and what it asks for, to allow or deny
            var source = await _services.Modules.ReadAsync(path);
            await _services.Modules.InstallAsync(source);
        }
        catch (ModuleException ex)
        {
            _services.Toasts.Error("Couldn't add that module", ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _services.Toasts.Error("Couldn't add that module", "Modal couldn't read the file: " + ex.Message);
        }
    }

    // ------------------------------------------------------------ developer mode

    public bool DeveloperMode
    {
        get => _services.Modules.DeveloperMode;
        set
        {
            _services.Modules.DeveloperMode = value;
            OnPropertyChanged();
        }
    }

    [RelayCommand]
    private async Task LoadFolderAsync()
    {
        var storage = _services.MainWindow?.StorageProvider;
        if (storage is null) return;
        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose a module's folder (the one with module.json)" });
        if (folders.Count == 0 || folders[0].TryGetLocalPath() is not { } path) return;
        Load(path);
    }

    /// <summary>Writes the example module somewhere the player picks, and loads it.</summary>
    [RelayCommand]
    private async Task CreateExampleAsync()
    {
        var storage = _services.MainWindow?.StorageProvider;
        if (storage is null) return;
        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Where should the example module go?" });
        if (folders.Count == 0 || folders[0].TryGetLocalPath() is not { } parent) return;
        try
        {
            var folder = ModuleHost.WriteExample(parent);
            if (Load(folder)) _services.Toasts.Success("Example module made", $"It's in {folder}, with a README on how modules work.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _services.Toasts.Error("Couldn't make the example", ex.Message);
        }
    }

    private bool Load(string folder)
    {
        try
        {
            var vm = _services.Modules.LoadFolder(folder);
            vm.IsExpanded = true;
            return true;
        }
        catch (Exception ex) when (ex is ModuleException or IOException or UnauthorizedAccessException)
        {
            _services.Toasts.Error("Couldn't load that folder", ex.Message);
            return false;
        }
    }
}
