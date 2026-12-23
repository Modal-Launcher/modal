using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Modal.ViewModels;

namespace Modal.Views.Components;

public partial class InstanceMenu : UserControl
{
    public InstanceMenu()
    {
        AvaloniaXamlLoader.Load(this);
    }

    /// <summary>Each time the menu opens: the categories it can move the instance to (none: the section stays hidden).</summary>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        var choices = (DataContext as InstanceViewModel)?.CategoryChoices() ?? Array.Empty<CategoryChoice>();
        this.FindControl<ItemsControl>("Choices")!.ItemsSource = choices;
        this.FindControl<StackPanel>("MoveTo")!.IsVisible = choices.Count > 0;
    }
}
