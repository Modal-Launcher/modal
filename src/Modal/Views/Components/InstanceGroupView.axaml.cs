using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.VisualTree;
using Modal.UI.Controls;

namespace Modal.Views.Components;

public partial class InstanceGroupView : UserControl
{
    public InstanceGroupView()
    {
        AvaloniaXamlLoader.Load(this);
        Rows = this.FindControl<ListBox>("Rows")!;
        Place = this.FindControl<GiveWay>("Place")!;
        var thread = this.FindControl<ThreadStackLayer>("Thread")!;
        // The stack exists once the list has its template: hand it to the layer that draws its thread
        Rows.TemplateApplied += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => thread.Stack = Stack);
        Rows.LayoutUpdated += (_, _) => { if (thread.Stack is null && Stack is not null) thread.Stack = Stack; };
    }

    /// <summary>Its place on the page, which it gives up while its category is carried elsewhere.</summary>
    public GiveWay Place { get; }

    /// <summary>The rows (a list, so they look and behave like every other list in Lines).</summary>
    public ListBox Rows { get; }

    /// <summary>The rows' stack, which opens, closes and makes room for a dragged instance.</summary>
    public ThreadStack? Stack => Rows.ItemsPanelRoot as ThreadStack;

    /// <summary>The header, for a category (null: the instances filed in none).</summary>
    public InstanceCategoryHeader? Header => this.FindDescendantOfType<InstanceCategoryHeader>() is { IsVisible: true } h ? h : null;
}
