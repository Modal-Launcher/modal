using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;

namespace Modal.Views.Dialogs;

public partial class CategoryNameView : UserControl
{
    public CategoryNameView()
    {
        AvaloniaXamlLoader.Load(this);
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        // Ready to type: a name being changed is selected whole, so typing replaces it
        if (this.FindControl<TextBox>("NameBox") is not { } box) return;
        box.Focus();
        box.SelectAll();
    }
}
