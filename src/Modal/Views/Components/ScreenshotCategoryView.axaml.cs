using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.VisualTree;
using Modal.UI.Controls;

namespace Modal.Views.Components;

/// <summary>A category's block on the Screenshots page (see the .axaml); dragging is ScreenshotDrag's.</summary>
public partial class ScreenshotCategoryView : UserControl
{
    public ScreenshotCategoryView()
    {
        AvaloniaXamlLoader.Load(this);
    }

    /// <summary>The grid its screenshots are in, when it's open.</summary>
    internal TileGrid? Tiles => this.GetVisualDescendants().OfType<TileGrid>().FirstOrDefault(g => g.Classes.Contains("tiles") && g.IsEffectivelyVisible);

    /// <summary>Its name, which stands for it while it's carried.</summary>
    internal Control Head => this.FindControl<Panel>("Head")!;

    internal Border Split => this.FindControl<Border>("Split")!;
}
