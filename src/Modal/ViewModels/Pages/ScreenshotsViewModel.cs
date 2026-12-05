using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Core.Security;
using Modal.Core.Worlds;
using Modal.Services;
using Modal.ViewModels.Dialogs;

namespace Modal.ViewModels.Pages;

/// <summary>One screenshot in the grid.</summary>
public sealed partial class ScreenshotItemViewModel(ScreenshotsViewModel owner, Screenshot shot) : ObservableObject
{
    public Screenshot Shot { get; } = shot;
    public string Path => Shot.Path;
    public string TimeText => Shot.Taken.ToString("HH:mm", CultureInfo.CurrentCulture);
    public string DateTip => Formatting.FullDate(Shot.Taken);
    public string InstanceName => Shot.Instance.Config.Name;
    public string SizeText => Formatting.Bytes(Shot.Size);

    [RelayCommand]
    private void Open() => owner.Open(this);

    [RelayCommand]
    private Task SetAsBannerAsync() => BannerEditorViewModel.ShowAsync(owner.Services, null, Path);

    [RelayCommand]
    private Task SetAsInstanceBannerAsync() =>
        owner.Services.InstanceStore.All.FirstOrDefault(i => i.Model == Shot.Instance) is { } instance
            ? InstanceBannerViewModel.ShowAsync(owner.Services, instance, Path)
            : Task.CompletedTask;

    [RelayCommand]
    private void Reveal() => Platform.RevealFile(Path);

    [RelayCommand]
    private void OpenFile() => Platform.OpenFile(Path);

    /// <summary>
    /// The picture on the clipboard, both as an image (image editors, most chat boxes) and as the file (File Explorer,
    /// apps that take pasted files). Windows asks for clipboard data only when something is pasted, so the bitmap has
    /// to outlive this method: it used to be disposed straight away, which left nothing to paste. Flushing hands
    /// Windows its own copy of every format at once, so pasting works even after Modal closes.
    /// </summary>
    [RelayCommand]
    private async Task CopyAsync()
    {
        if (owner.Services.MainWindow is not { Clipboard: { } clipboard } window) return;
        try
        {
            var bitmap = await Task.Run(() => new Avalonia.Media.Imaging.Bitmap(Path));
            var item = new Avalonia.Input.DataTransferItem();
            item.SetBitmap(bitmap);
            if (await window.StorageProvider.TryGetFileFromPathAsync(new Uri(System.IO.Path.GetFullPath(Path))) is { } file) item.SetFile(file);
            var data = new Avalonia.Input.DataTransfer();
            data.Add(item);
            await clipboard.SetDataAsync(data);
            await clipboard.FlushAsync();
            // Kept until the next copy: whatever Windows didn't take yet is still there to give.
            var previous = Interlocked.Exchange(ref _onClipboard, bitmap);
            previous?.Dispose();
            owner.Services.Toasts.Success("Copied the screenshot");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            owner.Services.Toasts.Error("Couldn't copy the screenshot", "The file couldn't be read.");
        }
    }

    /// <summary>The picture last put on the clipboard (see <see cref="CopyAsync"/>).</summary>
    private static Avalonia.Media.Imaging.Bitmap? _onClipboard;

    /// <summary>A copy of the screenshot wherever it's wanted (the original stays where the game put it).</summary>
    [RelayCommand]
    private async Task SaveAsAsync()
    {
        if (owner.Services.MainWindow?.StorageProvider is not { } storage) return;
        var extension = System.IO.Path.GetExtension(Path).TrimStart('.');
        var file = await storage.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
        {
            Title = "Save screenshot",
            SuggestedFileName = System.IO.Path.GetFileName(Path),
            DefaultExtension = extension,
            FileTypeChoices = new[] { new Avalonia.Platform.Storage.FilePickerFileType("Image") { Patterns = new[] { "*." + extension } } },
        });
        if (file is null || Avalonia.Platform.Storage.StorageProviderExtensions.TryGetLocalPath(file) is not { } target) return;
        try
        {
            // Never a link's target: the game can make one look like a screenshot and point it at any file.
            if (Core.Util.SafeFiles.IsLink(Path)) throw new IOException("This isn't a screenshot file.");
            if (!SafePaths.SameFile(target, Path))
                await Task.Run(() => File.Copy(Path, target, overwrite: true));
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

/// <summary>A day's screenshots ("Today", "Yesterday", "Monday, 6 October").</summary>
public sealed class ScreenshotGroupViewModel(DateTime day, string title)
{
    public DateTime Day { get; } = day;
    public string Title { get; } = title;
    public ObservableCollection<ScreenshotItemViewModel> Items { get; } = new();
}

/// <summary>A chip above the grid: every instance, or one of them.</summary>
public sealed partial class ScreenshotFilterViewModel(ScreenshotsViewModel owner, InstanceViewModel? instance, string name, int count) : ObservableObject
{
    public InstanceViewModel? Instance { get; } = instance;
    public string Name { get; } = name;
    public string CountText { get; } = count.ToString("N0", CultureInfo.CurrentCulture);

    [ObservableProperty] private bool _isSelected;

    [RelayCommand]
    private void Select() => owner.SelectFilter(this);
}

/// <summary>
/// Every screenshot from every instance, newest first and grouped by day, a page at a time while scrolling. A picture
/// opens in the full-window viewer; from its corner it can become a world's banner, be shown in its folder or deleted.
/// </summary>
public sealed partial class ScreenshotsViewModel : PageViewModel
{
    private const int PageSize = 36;

    private List<Screenshot> _all = new();
    private List<Screenshot> _filtered = new();
    private int _shown;
    private int _loadId;
    private InstanceViewModel? _filter;

    public ScreenshotsViewModel(AppServices services)
    {
        Services = services;
    }

    internal AppServices Services { get; }

    public ObservableCollection<ScreenshotGroupViewModel> Groups { get; } = new();
    public ObservableCollection<ScreenshotFilterViewModel> Filters { get; } = new();

    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _isEmpty;
    [ObservableProperty] private bool _hasMore;
    [ObservableProperty] private string _summary = "";

    /// <summary>Instance chips only help with screenshots in more than one instance.</summary>
    public bool ShowFilters => Filters.Count > 2;

    public IReadOnlyList<int> SkeletonTiles { get; } = Enumerable.Range(0, 6).ToList();

    public bool ShowSkeleton => IsWarmingUp || (IsLoading && Groups.Count == 0);
    public bool ShowGrid => !ShowSkeleton && !IsEmpty;

    /// <summary>"No screenshots yet" only once loading (and its skeleton) is over, never alongside it.</summary>
    public bool ShowEmpty => IsEmpty && !ShowSkeleton;

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(IsWarmingUp) or nameof(IsLoading) or nameof(IsEmpty))
        {
            OnPropertyChanged(nameof(ShowSkeleton));
            OnPropertyChanged(nameof(ShowGrid));
            OnPropertyChanged(nameof(ShowEmpty));
        }
    }

    public override void OnNavigatedTo() => _ = LoadAsync();

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    private async Task LoadAsync()
    {
        var id = ++_loadId;
        IsLoading = true;
        try
        {
            var instances = Services.InstanceStore.All.Select(i => i.Model).ToList();
            var all = await Task.Run(() => ScreenshotLibrary.List(instances).ToList());
            if (id != _loadId) return;
            // Nothing new: keep the grid as it is (pictures and scroll position stay).
            if (all.Select(s => s.Path).SequenceEqual(_all.Select(s => s.Path)) && Groups.Count > 0) return;
            _all = all;
            BuildFilters();
            Apply();
        }
        catch (Exception)
        {
            Services.Toasts.Error("Couldn't read the screenshots folders");
        }
        finally
        {
            if (id == _loadId) IsLoading = false;
        }
    }

    private void BuildFilters()
    {
        var byInstance = _all.GroupBy(s => s.Instance).ToDictionary(g => g.Key, g => g.Count());
        if (_filter is not null && !byInstance.ContainsKey(_filter.Model)) _filter = null;
        Filters.Clear();
        Filters.Add(new ScreenshotFilterViewModel(this, null, "All", _all.Count) { IsSelected = _filter is null });
        foreach (var vm in Services.InstanceStore.All.Where(i => byInstance.ContainsKey(i.Model)))
            Filters.Add(new ScreenshotFilterViewModel(this, vm, vm.Name, byInstance[vm.Model]) { IsSelected = _filter == vm });
        OnPropertyChanged(nameof(ShowFilters));
    }

    internal void SelectFilter(ScreenshotFilterViewModel filter)
    {
        _filter = filter.Instance;
        foreach (var f in Filters) f.IsSelected = f == filter;
        WarmUp();
        Apply();
    }

    private void Apply()
    {
        _filtered = _filter is null ? _all : _all.Where(s => s.Instance == _filter.Model).ToList();
        Groups.Clear();
        _shown = 0;
        LoadMore();
        IsEmpty = _filtered.Count == 0;
        var size = _filtered.Sum(s => s.Size);
        Summary = _filtered.Count == 0 ? ""
            : $"{_filtered.Count:N0} screenshot{(_filtered.Count == 1 ? "" : "s")} · {Formatting.Bytes(size)}";
    }

    /// <summary>The next page, added to its day's group (or a new one).</summary>
    [RelayCommand]
    public void LoadMore()
    {
        foreach (var shot in _filtered.Skip(_shown).Take(PageSize))
        {
            var day = shot.Taken.Date;
            var group = Groups.LastOrDefault();
            if (group is null || group.Day != day)
            {
                group = new ScreenshotGroupViewModel(day, DayTitle(day));
                Groups.Add(group);
            }
            group.Items.Add(new ScreenshotItemViewModel(this, shot));
            _shown++;
        }
        HasMore = _shown < _filtered.Count;
    }

    private static string DayTitle(DateTime day)
    {
        var today = DateTime.Today;
        if (day == today) return "Today";
        if (day == today.AddDays(-1)) return "Yesterday";
        return day.Year == today.Year
            ? Formatting.Date(day, d => d.DayMonth, "dddd, d MMMM")
            : Formatting.Date(day, d => d.Long, "d MMMM yyyy");
    }

    /// <summary>Opens the full-window viewer on this screenshot, with the others (in this view) in its filmstrip.</summary>
    internal void Open(ScreenshotItemViewModel item)
    {
        // The 60 around it: a filmstrip of hundreds would make the viewer read hundreds of pictures.
        var index = Math.Max(0, _filtered.FindIndex(s => s.Path == item.Path));
        var first = Math.Clamp(index - 30, 0, Math.Max(0, _filtered.Count - 60));
        var window = _filtered.Skip(first).Take(60).ToList();
        var images = window.Select((s, i) => new LightboxImage(s.Path, s.Path, s.Instance.Config.Name, Formatting.FullDate(s.Taken), i));
        Services.Lightbox.Show(images, index - first, _filter?.Name ?? "Screenshots");
    }

    internal async Task DeleteAsync(ScreenshotItemViewModel item)
    {
        var ok = await ConfirmViewModel.ShowAsync(Services, "Delete this screenshot?",
            OperatingSystem.IsWindows() ? "It moves to the Recycle Bin, so you can still restore it from there." : "It's deleted from the instance's screenshots folder.",
            "Delete", danger: true);
        if (!ok) return;
        try
        {
            await Task.Run(() => ScreenshotLibrary.Delete(item.Shot));
            _all.Remove(item.Shot);
            _filtered.Remove(item.Shot);
            foreach (var group in Groups.ToList())
            {
                group.Items.Remove(item);
                if (group.Items.Count == 0) Groups.Remove(group);
            }
            _shown = Math.Max(0, _shown - 1);
            IsEmpty = _filtered.Count == 0;
            BuildFilters();
            Summary = _filtered.Count == 0 ? "" : $"{_filtered.Count:N0} screenshot{(_filtered.Count == 1 ? "" : "s")} · {Formatting.Bytes(_filtered.Sum(s => s.Size))}";
        }
        catch (Exception ex)
        {
            Services.Toasts.Error("Couldn't delete the screenshot", ex.Message);
        }
    }

    [RelayCommand]
    private void OpenFolder()
    {
        var instance = _filter ?? Services.InstanceStore.All.FirstOrDefault();
        if (instance is not null) Platform.OpenFolder(ScreenshotLibrary.Folder(instance.Model));
    }
}
