using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Modal.Views.Dialogs;

public partial class LoaderSwitchView : UserControl
{
    public LoaderSwitchView()
    {
        AvaloniaXamlLoader.Load(this);
    }
}
