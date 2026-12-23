using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Modal.Views.Pages;

public partial class ServersView : UserControl
{
    public ServersView()
    {
        AvaloniaXamlLoader.Load(this);
        var head = this.FindControl<Grid>("Head")!;
        SizeChanged += (_, e) => head.Classes.Set("tight", e.NewSize.Width < Modal.Controls.ModulePieces.NarrowBelow);
    }
}
