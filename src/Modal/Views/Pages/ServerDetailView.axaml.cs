using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Modal.ViewModels.Pages;

namespace Modal.Views.Pages;

public partial class ServerDetailView : UserControl
{
    private readonly TextBox? _input;
    private ServerDetailViewModel? _vm;

    public ServerDetailView()
    {
        AvaloniaXamlLoader.Load(this);

        _input = this.FindControl<TextBox>("CommandInput");
        // Enter sends; Up and Down walk through earlier commands (tunnelling, before the TextBox moves the caret).
        _input?.AddHandler(KeyDownEvent, OnInputKeyDown, RoutingStrategies.Tunnel);

        // Plugins or mods (.jar) dropped on their tab go in the server's folder for them
        Modal.Controls.FileDrop.Attach(this.FindControl<DockPanel>("AddonsArea")!,
            accepts: paths => DataContext is ServerDetailViewModel { TakesAddons: true }
                              && paths.Any(p => p.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)),
            showZone: on => { if (DataContext is ServerDetailViewModel vm) vm.IsAddonsDropTarget = on; },
            drop: paths => (DataContext as ServerDetailViewModel)?.AddAddonFiles(paths));

        // One picture dropped on the icon in Settings
        Modal.Controls.FileDrop.Attach(this.FindControl<Button>("IconTarget")!,
            accepts: paths => DataContext is ServerDetailViewModel && paths.Count == 1 && InstanceDetailViewModel.IsPicture(paths[0]),
            showZone: on => { if (DataContext is ServerDetailViewModel vm) vm.IsIconDropTarget = on; },
            drop: paths => _ = (DataContext as ServerDetailViewModel)?.DropIconAsync(paths[0]));

        var head = this.FindControl<Grid>("Head")!;
        SizeChanged += (_, e) => head.Classes.Set("tight", e.NewSize.Width < Modal.Controls.ModulePieces.NarrowBelow);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Detach();
        _vm = DataContext as ServerDetailViewModel;
        if (_vm is null) return;
        _vm.PropertyChanged += OnViewModelChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Detach();
    }

    private void Detach()
    {
        if (_vm is not null) _vm.PropertyChanged -= OnViewModelChanged;
        _vm = null;
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ServerDetailViewModel.FocusInput) && _input is not null)
        {
            Dispatcher.UIThread.Post(() =>
            {
                _input.Focus();
                _input.CaretIndex = _input.Text?.Length ?? 0;
            });
        }

    }

    private void OnInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is null) return;
        switch (e.Key)
        {
            case Key.Enter:
                _vm.SendCommandCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Up:
                _vm.History(-1);
                MoveCaretToEnd();
                e.Handled = true;
                break;
            case Key.Down:
                _vm.History(1);
                MoveCaretToEnd();
                e.Handled = true;
                break;
        }
    }

    private void MoveCaretToEnd()
    {
        if (_input is not null) Dispatcher.UIThread.Post(() => _input.CaretIndex = _input.Text?.Length ?? 0);
    }

}
