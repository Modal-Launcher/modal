using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Modal.Views.Components;

namespace Modal.Views.Dialogs;

public partial class TermsView : UserControl
{
    public TermsView()
    {
        AvaloniaXamlLoader.Load(this);
        // A long text: the arrows, Page Up and Page Down scroll it from the start
        AddHandler(KeyDownEvent, (_, e) => this.FindDescendantOfType<TermsText>()?.ScrollWith(e), RoutingStrategies.Tunnel);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Dispatcher.UIThread.Post(() => Focus(), DispatcherPriority.Loaded);
    }
}
