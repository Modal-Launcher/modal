using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Modal.ViewModels.Pages;

namespace Modal.Views.Components;

public partial class ScreenshotCategoryMenu : UserControl
{
    public ScreenshotCategoryMenu()
    {
        AvaloniaXamlLoader.Load(this);
    }

    /// <summary>Each time the menu opens: what it offers depends on where the category stands now.</summary>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        (DataContext as ScreenshotCategoryViewModel)?.RefreshMenu();
    }
}
