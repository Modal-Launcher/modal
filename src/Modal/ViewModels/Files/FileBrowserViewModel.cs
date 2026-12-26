using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Controls.Scenes;
using Modal.Core.Files;
using Modal.Core.Util;
using Modal.Services;
using Modal.UI.Icons;
using Modal.ViewModels.Dialogs;

namespace Modal.ViewModels.Files;

/// <summary>One step of the path above the list ("Survival Plus / config / sodium"); a click goes back there.</summary>
public sealed record FolderCrumb(string Name, string Path, bool IsLast);

/// <summary>
/// A folder tree shown in the app (an instance's game folder, a server's folder): folders open in place, and files open
/// in the editor beside it (JSON and YAML as settings). Can't go above its root.
/// </summary>
public sealed partial class FileBrowserViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly Func<string?> _readOnlyReason;
    private readonly Func<string?> _warning;
    private readonly Func<string, bool>? _hide;
    private readonly string? _modalRoot;

    /// <param name="readOnlyReason">Why files can't be changed right now (a running server holds them), or null.</param>
    /// <param name="warning">Something to know before changing them (the game is running), or null.</param>
    /// <param name="hide">Names to leave out of the list (Modal's own bookkeeping).</param>
    /// <param name="modalRoot">Modal's data folder, for an instance: files can then go into the folders Sync shares.</param>
    public FileBrowserViewModel(AppServices services, string root, string rootName, Func<string?>? readOnlyReason = null,
        Func<string?>? warning = null, Func<string, bool>? hide = null, string? modalRoot = null)
    {
        _services = services;
        Root = Path.GetFullPath(root);
        RootName = rootName;
        _readOnlyReason = readOnlyReason ?? (() => null);
        _warning = warning ?? (() => null);
        _hide = hide;
        _modalRoot = modalRoot;
        _currentFolder = Root;
    }

    public string Root { get; }
    public string RootName { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Crumbs), nameof(CanGoUp))]
    private string _currentFolder;

    public ObservableCollection<FileItemViewModel> Items { get; } = new();

    public bool IsEmpty => Items.Count == 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditing), nameof(IsBrowsing), nameof(Crumbs), nameof(CanDrop))]
    private FileEditorViewModel? _editor;

    public bool IsEditing => Editor is not null;
    public bool IsBrowsing => Editor is null;

    public string? ReadOnlyReason => _readOnlyReason();
    public string? Warning => ReadOnlyReason is null ? _warning() : null;
    public bool HasNotice => ReadOnlyReason is not null || Warning is not null;
    public string? Notice => ReadOnlyReason ?? Warning;

    /// <summary>The page says the state changed (the server stopped, the game started).</summary>
    public void NotifyStateChanged()
    {
        OnPropertyChanged(nameof(ReadOnlyReason));
        OnPropertyChanged(nameof(Warning));
        OnPropertyChanged(nameof(HasNotice));
        OnPropertyChanged(nameof(Notice));
        OnPropertyChanged(nameof(CanDrop));
        OnPropertyChanged(nameof(DropFolderName));
        Editor?.NotifyStateChanged();
    }

    /// <summary>The path from the root to what's open, each step clickable.</summary>
    public IReadOnlyList<FolderCrumb> Crumbs
    {
        get
        {
            var crumbs = new List<FolderCrumb>();
            var relative = Path.GetRelativePath(Root, CurrentFolder);
            var path = Root;
            crumbs.Add(new FolderCrumb(RootName, Root, false));
            if (relative != ".")
                foreach (var part in relative.Split(Path.DirectorySeparatorChar))
                {
                    path = Path.Combine(path, part);
                    crumbs.Add(new FolderCrumb(part, path, false));
                }
            if (Editor is not null) crumbs.Add(new FolderCrumb(Editor.Name, Editor.FilePath, false));
            crumbs[^1] = crumbs[^1] with { IsLast = true };
            return crumbs;
        }
    }

    public bool CanGoUp => IsEditing || !SamePath(CurrentFolder, Root);

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);

    private bool IsInside(string path) =>
        Path.GetFullPath(path).StartsWith(Root, StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads the folder again (when the tab is shown, and on Refresh).</summary>
    [RelayCommand]
    public void Refresh()
    {
        if (!Directory.Exists(CurrentFolder) || !IsInside(CurrentFolder)) CurrentFolder = Root;
        Items.Clear();
        foreach (var entry in FolderListing.List(CurrentFolder, _hide)) Items.Add(new FileItemViewModel(this, entry));
        OnPropertyChanged(nameof(IsEmpty));
        NotifyStateChanged();
    }

    private void Navigate(string folder)
    {
        if (!IsInside(folder)) return;
        CurrentFolder = folder;
        Refresh();
    }

    public void Open(FileItemViewModel item)
    {
        if (item.IsFolder)
        {
            Navigate(item.Entry.Path);
            return;
        }
        var editor = new FileEditorViewModel(_services, this, item.Entry.Path);
        editor.Load();
        Editor = editor;
        OnPropertyChanged(nameof(CanGoUp));
    }

    /// <summary>Closes the file (asking first when it has unsaved changes). False when the user kept it open.</summary>
    public async Task<bool> CloseEditorAsync()
    {
        if (Editor is { IsDirty: true } editor
            && !await ConfirmViewModel.ShowAsync(_services, "Discard your changes?",
                $"{editor.Name} has changes that aren't saved yet.", "Discard", danger: true, picture: new(ConfirmAct.Shed, BlockArt.File)))
            return false;
        Editor = null;
        Refresh();
        OnPropertyChanged(nameof(CanGoUp));
        return true;
    }

    [RelayCommand]
    private async Task GoUpAsync()
    {
        if (IsEditing)
        {
            await CloseEditorAsync();
            return;
        }
        if (CanGoUp) Navigate(Path.GetDirectoryName(CurrentFolder) ?? Root);
    }

    [RelayCommand]
    private async Task GoToAsync(string path)
    {
        if (Editor is not null && SamePath(path, Editor.FilePath)) return;
        if (IsEditing && !await CloseEditorAsync()) return;
        Navigate(path);
    }

    [RelayCommand]
    private void OpenInExplorer()
    {
        if (Editor is not null) Platform.RevealFile(Editor.FilePath);
        else Platform.OpenFolder(CurrentFolder);
    }

    // ------------------------------------------------------------ dropped files

    /// <summary>Something is being dragged over the list (its drop zone shows).</summary>
    [ObservableProperty] private bool _isDropTarget;

    /// <summary>Files can be dropped in: a folder is open (not a file) and nothing holds the files.</summary>
    public bool CanDrop => IsBrowsing && ReadOnlyReason is null;

    /// <summary>The folder drops go into, as the drop zone says it.</summary>
    public string DropFolderName => SamePath(CurrentFolder, Root) ? RootName : Path.GetFileName(CurrentFolder);

    /// <summary>
    /// Copies dropped files and folders into the open folder. Anything with the same name there is replaced, after
    /// asking.
    /// </summary>
    public async Task AddFilesAsync(IReadOnlyList<string> paths)
    {
        if (!CanDrop || paths.Count == 0) return;
        var folder = CurrentFolder;
        // Never into itself (a folder dropped from inside this one onto it)
        var sources = paths.Where(p => !SamePath(Path.GetDirectoryName(p) ?? "", folder) && !IsAncestorOf(p, folder)).ToList();
        if (sources.Count == 0) return;
        var clashes = sources.Select(Path.GetFileName).Where(n => File.Exists(Path.Combine(folder, n!)) || Directory.Exists(Path.Combine(folder, n!))).ToList();
        if (clashes.Count > 0
            && !await ConfirmViewModel.ShowAsync(_services, clashes.Count == 1 ? $"Replace {clashes[0]}?" : $"Replace {clashes.Count} items?",
                $"{DropFolderName} already has {(clashes.Count == 1 ? "something" : "items")} with {(clashes.Count == 1 ? "that name" : "those names")}: {string.Join(", ", clashes.Take(3))}{(clashes.Count > 3 ? "…" : "")}.",
                "Replace", danger: true, picture: new(ConfirmAct.Swap, BlockArt.File, BlockArt.NewFile)))
            return;
        var failed = new List<string>();
        var added = new List<string>();
        await Task.Run(() =>
        {
            foreach (var source in sources)
            {
                try
                {
                    var target = Path.Combine(folder, Path.GetFileName(source));
                    // Not into a folder the game linked elsewhere (Sync's own links are fine); a file link the game left
                    // there is replaced, never written through.
                    if (Directory.Exists(source))
                    {
                        SafeFiles.EnsureNoLink(Root, target, _modalRoot);
                        FolderCopy.Copy(source, target);
                    }
                    else SafeFiles.CopyInto(Root, source, target, _modalRoot);
                    added.Add(Path.GetFileName(source) ?? "");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    failed.Add($"{Path.GetFileName(source)}: {ex.Message}");
                }
            }
        });
        Refresh();
        if (added.Count > 0) _services.Toasts.Success(added.Count == 1 ? $"Added {added[0]}" : $"Added {added.Count} items", $"In {DropFolderName}.");
        if (failed.Count > 0) _services.Toasts.Error(failed.Count == 1 ? "Couldn't add 1 item" : $"Couldn't add {failed.Count} items", failed[0]);
    }

    private static bool IsAncestorOf(string folder, string path) =>
        Directory.Exists(folder) && Path.GetFullPath(path).StartsWith(Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}

public sealed partial class FileItemViewModel(FileBrowserViewModel owner, FileEntry entry) : ObservableObject
{
    public FileEntry Entry => entry;
    public string Name => entry.Name;
    public bool IsFolder => entry.IsFolder;
    public string SizeText => entry.IsFolder ? "" : Formatting.Bytes(entry.Size);
    public string ModifiedText => Formatting.Relative(entry.Modified);

    /// <summary>JSON and YAML open as settings: the list says so.</summary>
    public bool IsSettingsFile => !IsFolder && ConfigDocument.IsSettingsFile(entry.Name);

    public LucideIconKind Icon => entry.IsFolder ? LucideIconKind.Folder : Path.GetExtension(entry.Name).ToLowerInvariant() switch
    {
        ".jar" => LucideIconKind.Package,
        ".zip" or ".gz" => LucideIconKind.FileArchive,
        ".yml" or ".yaml" or ".json" or ".json5" or ".jsonc" => LucideIconKind.SlidersHorizontal,
        ".json" or ".json5" or ".toml" or ".properties" or ".conf" or ".cfg" or ".ini" or ".snbt" => LucideIconKind.FileCode,
        ".txt" or ".log" or ".md" => LucideIconKind.FileText,
        ".png" or ".jpg" or ".jpeg" => LucideIconKind.Image,
        _ => LucideIconKind.File,
    };

    [RelayCommand]
    private void Open() => owner.Open(this);

    [RelayCommand]
    private void Reveal() => Platform.RevealFile(entry.Path);
}
