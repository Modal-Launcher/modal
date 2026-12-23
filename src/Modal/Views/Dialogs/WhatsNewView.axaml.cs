using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.VisualTree;

namespace Modal.Views.Dialogs;

public partial class WhatsNewView : UserControl
{
    public WhatsNewView()
    {
        AvaloniaXamlLoader.Load(this);
        // The other text starts at its top, not as far down as this one was read
        this.FindControl<ListBox>("Switch")!.SelectionChanged += (_, _) =>
        {
            if (this.FindControl<Control>("Text")!.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is { } text) text.Offset = default;
        };
    }
}
