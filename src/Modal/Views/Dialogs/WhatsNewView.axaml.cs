using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.VisualTree;
using Modal.Controls;
using Modal.ViewModels.Dialogs;

namespace Modal.Views.Dialogs;

public partial class WhatsNewView : UserControl
{
    public WhatsNewView()
    {
        AvaloniaXamlLoader.Load(this);
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not WhatsNewViewModel { Notes: { Video: { } video } } || this.FindControl<ContentControl>("Video") is not { Content: null } place) return;
            place.Content = VideoEmbed.YouTube(video, null);
            place.IsVisible = true;
        };
        // The other text starts at its top, not as far down as this one was read
        this.FindControl<ListBox>("Switch")!.SelectionChanged += (_, _) =>
        {
            if (this.FindControl<Control>("Text")!.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is { } text) text.Offset = default;
        };
    }
}
