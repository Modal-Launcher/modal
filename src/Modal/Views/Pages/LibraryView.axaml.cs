using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Modal.ViewModels.Pages;

namespace Modal.Views.Pages;

public partial class LibraryView : UserControl
{
    public LibraryView()
    {
        AvaloniaXamlLoader.Load(this);

        // Modpacks (.mrpack) dropped anywhere on the page are imported as new instances.
        DragDrop.SetAllowDrop(this, true);
        DragDrop.AddDragEnterHandler(this, OnDragOver);
        DragDrop.AddDragOverHandler(this, OnDragOver);
        DragDrop.AddDragLeaveHandler(this, (_, _) => SetDropTarget(false));
        DragDrop.AddDropHandler(this, OnDrop);

        // Instances dragged between categories (Lines)
        InstanceDrag.Attach(this.FindControl<Grid>("LinesArea")!, this.FindControl<ScrollViewer>("GroupScroller")!,
            this.FindControl<ItemsControl>("GroupList")!, this.FindControl<Canvas>("DragLayer")!, () => DataContext as LibraryViewModel);
    }

    private static List<string> Modpacks(DragEventArgs e) =>
        e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().Where(LibraryViewModel.IsModpackFile).ToList()
        ?? new List<string>();

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        var accepts = Modpacks(e).Count > 0;
        e.DragEffects = accepts ? DragDropEffects.Copy : DragDropEffects.None;
        SetDropTarget(accepts);
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        SetDropTarget(false);
        var packs = Modpacks(e);
        if (packs.Count == 0 || DataContext is not LibraryViewModel vm) return;
        e.DragEffects = DragDropEffects.Copy;
        _ = vm.ImportFilesAsync(packs);
    }

    private void SetDropTarget(bool on)
    {
        if (DataContext is LibraryViewModel vm) vm.IsDropTarget = on;
    }
}
