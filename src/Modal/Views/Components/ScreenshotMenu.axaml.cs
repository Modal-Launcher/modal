using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Modal.ViewModels.Pages;

namespace Modal.Views.Components;

public partial class ScreenshotMenu : UserControl
{
    public ScreenshotMenu()
    {
        AvaloniaXamlLoader.Load(this);
    }

    /// <summary>Each time the menu opens: the categories there are to move it to.</summary>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (DataContext is ScreenshotItemViewModel { IsPlaceholder: false } item) this.FindControl<Control>("MoveTo")!.DataContext = item.Moves;
    }
}
