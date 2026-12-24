using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Core.Import;
using Modal.Services;

namespace Modal.ViewModels.Dialogs;

/// <summary>
/// Instances from Prism Launcher: the ones it has on this PC, or in a folder the player picks (a portable copy, another
/// drive). The ones picked are copied in the library, where each shows how far it is.
/// </summary>
public sealed partial class ImportPrismViewModel : DialogViewModel
{
    private readonly AppServices _services;

    internal ImportPrismViewModel(AppServices services, PrismLibrary? library)
    {
        _services = services;
        _picker = library is null ? null : new PrismPickerViewModel(services, library);
    }

    public static async Task ShowAsync(AppServices services)
    {
        PrismLibrary? library;
        using (services.Loading.Begin()) library = await services.Prism.FindAsync();
        await services.Dialogs.ShowAsync(new ImportPrismViewModel(services, library));
    }

    /// <summary>The instances to pick from; null as long as there are none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPicker), nameof(Text), nameof(Folder))]
    private PrismPickerViewModel? _picker;

    partial void OnPickerChanging(PrismPickerViewModel? value) => Picker?.Dispose();

    public bool HasPicker => Picker is not null;

    public string Text => Picker is not { } picker
        ? "Modal didn't find Prism Launcher's instances. If it's a portable copy or keeps them somewhere else, choose its folder."
        : "Modal copies the ones you pick, with their worlds, mods and settings. Prism Launcher keeps its own."
          + (picker.Library.Instances.Any(i => i.Group is not null) ? " Its groups become categories." : "");

    public string Folder => Picker?.Library.Folder.Path ?? "";

    /// <summary>There was nothing in the folder that was picked.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFolderProblem))]
    private string? _folderProblem;

    public bool HasFolderProblem => FolderProblem is not null;

    [RelayCommand]
    private async Task ChooseFolderAsync()
    {
        if (_services.MainWindow?.StorageProvider is not { } storage) return;
        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose Prism Launcher's folder" });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path) await UseFolderAsync(path);
    }

    internal async Task UseFolderAsync(string path)
    {
        PrismLibrary? library;
        using (_services.Loading.Begin()) library = await _services.Prism.OpenAsync(path);
        if (Result.IsCompleted) return; // closed meanwhile
        FolderProblem = library is null ? $"There are no Prism Launcher instances in {path}. Choose the folder it's in, its instances folder, or one instance's folder." : null;
        if (library is not null) Picker = new PrismPickerViewModel(_services, library);
    }

    [RelayCommand]
    private async Task ImportAsync()
    {
        if (Picker is { } picker && await picker.StartAsync() is not null) Close();
    }

    public override void OnClosed() => Picker?.Dispose();
}
