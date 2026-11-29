using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.VisualTree;
using Modal.ViewModels.Pages;

namespace Modal.Views.Pages;

public partial class SettingsView : UserControl
{
    private Panel? _layer;
    private SettingsViewModel? _vm;

    public SettingsView()
    {
        AvaloniaXamlLoader.Load(this);
        // A file dropped anywhere on Settings goes to the section open: Modules (any file: one that isn't a module is
        // turned down in words), or Game's pack check once it's unlocked. One handler, so the two can't undo each other.
        Controls.FileDrop.Attach(this,
            accepts: _ => _vm is { IsModules: true } or { IsGame: true, IsPackCheckUnlocked: true },
            showZone: over =>
            {
                if (_vm is null) return;
                if (_vm.IsModules) _vm.Modules.IsDropTarget = over;
                else _vm.IsPackDropTarget = over;
            },
            drop: paths =>
            {
                if (_vm is null) return;
                if (_vm.IsModules) _ = _vm.Modules.DropAsync(paths);
                else _ = _vm.CheckPacksAsync(paths);
            });
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // The dialog fills most of the window, and shrinks with it.
        _layer = this.GetVisualAncestors().OfType<Panel>().FirstOrDefault(p => p.Name == "DialogLayer");
        if (_layer is not null)
        {
            _layer.PropertyChanged += OnLayerChanged;
            Fit();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_layer is not null) _layer.PropertyChanged -= OnLayerChanged;
        _layer = null;
    }

    private void OnLayerChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == BoundsProperty) Fit();
    }

    private void Fit()
    {
        if (_layer is not { Bounds: { Width: > 0, Height: > 0 } bounds }) return;
        // The card keeps 32 around itself; a little more room so it reads as a pop-up.
        Width = Math.Clamp(bounds.Width - 64 - 40, 600, 900);
        Height = Math.Clamp(bounds.Height - 64 - 40, 360, 640);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null) _vm.PropertyChanged -= OnViewModelChanged;
        _vm = DataContext as SettingsViewModel;
        if (_vm is not null) _vm.PropertyChanged += OnViewModelChanged;
    }

    // Each section starts at its top.
    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsViewModel.SelectedSection)) ScrollToTop();
    }

    private void ScrollToTop()
    {
        if (this.FindControl<ScrollViewer>("SectionScroller") is { } scroller) scroller.Offset = default;
    }
}
