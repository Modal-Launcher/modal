using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Modal.ViewModels.Dialogs;

namespace Modal.Views.Dialogs;

public partial class ShareModsView : UserControl
{
    public ShareModsView()
    {
        AvaloniaXamlLoader.Load(this);
        // Each letter typed would be a new list: kept when the box is left
        foreach (var name in new[] { "NameBox", "OtherNameBox", "NoteBox" })
            if (this.FindControl<TextBox>(name) is { } box) box.LostFocus += (_, _) => (DataContext as ShareModsViewModel)?.KeepTextCommand.Execute(null);
    }
}
