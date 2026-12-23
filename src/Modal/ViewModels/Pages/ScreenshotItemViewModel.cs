using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Core.Security;
using Modal.Core.Worlds;
using Modal.Services;
using Modal.ViewModels.Dialogs;

namespace Modal.ViewModels.Pages;

/// <summary>
/// One screenshot on the page, under its day or in a category. While the folders are still being read, one without a
/// picture yet holds its place (<paramref name="shot"/> null).
/// </summary>
public sealed partial class ScreenshotItemViewModel(ScreenshotsViewModel owner, Screenshot? shot) : ObservableObject
{
    private readonly Screenshot? _shot = shot;

    public bool IsPlaceholder => _shot is null;
    public Screenshot Shot => _shot ?? throw new InvalidOperationException("Only a place held for a screenshot");
    public string Key => _shot?.Key ?? "";
    public string? Path => _shot?.Path;
    public string TimeText => _shot?.Taken.ToString("HH:mm", CultureInfo.CurrentCulture) ?? "";
    public string? DateTip => _shot is null ? null : Formatting.FullDate(_shot.Taken);
    public string InstanceName => _shot?.Instance.Config.Name ?? "";
    public string SizeText => _shot is null ? "" : Formatting.Bytes(_shot.Size);

    /// <summary>Picked, to be moved with the others that are.</summary>
    [ObservableProperty] private bool _isSelected;

    /// <summary>Opens it in the viewer; while some are being picked, picks it (or lets it go) instead.</summary>
    [RelayCommand]
    private void Open() => owner.Open(this);

    [RelayCommand]
    private void ToggleSelected() => owner.Select(this, range: false);

    /// <summary>Picked with Ctrl, or with Shift: everything from the last one picked to it.</summary>
    internal void PickWith(bool range) => owner.Select(this, range);

    /// <summary>Where its menu can put it (with the others, when it's one of several picked).</summary>
    public ScreenshotMoves Moves => owner.MovesFor(this);

    [RelayCommand]
    private Task SetAsBannerAsync() => BannerEditorViewModel.ShowAsync(owner.Services, null, Shot.Path);

    [RelayCommand]
    private Task SetAsInstanceBannerAsync() =>
        owner.Services.InstanceStore.All.FirstOrDefault(i => i.Model == Shot.Instance) is { } instance
            ? InstanceBannerViewModel.ShowAsync(owner.Services, instance, Shot.Path)
            : Task.CompletedTask;

    [RelayCommand]
    private void Reveal() => Platform.RevealFile(Shot.Path);

    [RelayCommand]
    private void OpenFile() => Platform.OpenFile(Shot.Path);

    /// <summary>
    /// The picture on the clipboard, both as an image (image editors, most chat boxes) and as the file (File Explorer,
    /// apps that take pasted files). Windows asks for clipboard data only when something is pasted, so the bitmap has
    /// to outlive this method: it used to be disposed straight away, which left nothing to paste. Flushing hands
    /// Windows its own copy of every format at once, so pasting works even after Modal closes.
    /// </summary>
    [RelayCommand]
    private Task CopyAsync() => CopyPictureAsync(owner.Services, Shot.Path);

    /// <summary>Puts a screenshot on the clipboard, as a picture and as a file. False when it couldn't be read.</summary>
    internal static async Task<bool> CopyPictureAsync(AppServices services, string path)
    {
        if (services.MainWindow is not { Clipboard: { } clipboard } window) return false;
        try
        {
            var bitmap = await Task.Run(() => new Avalonia.Media.Imaging.Bitmap(path));
            var item = new Avalonia.Input.DataTransferItem();
            item.SetBitmap(bitmap);
            if (await window.StorageProvider.TryGetFileFromPathAsync(new Uri(System.IO.Path.GetFullPath(path))) is { } file) item.SetFile(file);
            var data = new Avalonia.Input.DataTransfer();
            data.Add(item);
            await clipboard.SetDataAsync(data);
            await clipboard.FlushAsync();
            // Kept until the next copy: whatever Windows didn't take yet is still there to give.
            var previous = Interlocked.Exchange(ref _onClipboard, bitmap);
            previous?.Dispose();
            services.Toasts.Success("Copied the screenshot");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            services.Toasts.Error("Couldn't copy the screenshot", "The file couldn't be read.");
            return false;
        }
    }

    /// <summary>The picture last put on the clipboard (see <see cref="CopyAsync"/>).</summary>
    private static Avalonia.Media.Imaging.Bitmap? _onClipboard;

    /// <summary>A copy of the screenshot wherever it's wanted (the original stays where the game put it).</summary>
    [RelayCommand]
    private async Task SaveAsAsync()
    {
        if (owner.Services.MainWindow?.StorageProvider is not { } storage) return;
        var extension = System.IO.Path.GetExtension(Shot.Path).TrimStart('.');
        var file = await storage.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
        {
            Title = "Save screenshot",
            SuggestedFileName = System.IO.Path.GetFileName(Shot.Path),
            DefaultExtension = extension,
            FileTypeChoices = new[] { new Avalonia.Platform.Storage.FilePickerFileType("Image") { Patterns = new[] { "*." + extension } } },
        });
        if (file is null || Avalonia.Platform.Storage.StorageProviderExtensions.TryGetLocalPath(file) is not { } target) return;
        try
        {
            // Never a link's target: the game can make one look like a screenshot and point it at any file.
            if (Core.Util.SafeFiles.IsLink(Shot.Path)) throw new IOException("This isn't a screenshot file.");
            if (!SafePaths.SameFile(target, Shot.Path))
                await Task.Run(() => File.Copy(Shot.Path, target, overwrite: true));
            owner.Services.Toasts.Show(ToastKind.Success, "Saved the screenshot", null, "Show in folder", () => Platform.RevealFile(target));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            owner.Services.Toasts.Error("Couldn't save the screenshot", "Modal couldn't write the file there.");
        }
    }

    [RelayCommand]
    private Task DeleteAsync() => owner.DeleteAsync(this);
}

/// <summary>A screenshot menu's places to move to.</summary>
/// <param name="Title">"Move to", or how many go ("Move 3 to").</param>
public sealed record ScreenshotMoves(string Title, IReadOnlyList<CategoryChoice> Choices, System.Windows.Input.ICommand New);

/// <summary>A day's screenshots ("Today", "Yesterday", "Monday, 6 October"): the ones in no category.</summary>
public sealed partial class ScreenshotGroupViewModel(DateTime day) : ObservableObject
{
    public DateTime Day { get; } = day;

    /// <summary>What its title is known by when it glides to a new place.</summary>
    public object TitleKey { get; } = new();

    [ObservableProperty] private string _title = "";

    public System.Collections.ObjectModel.ObservableCollection<ScreenshotItemViewModel> Items { get; } = new();
}
