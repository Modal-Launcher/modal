using System.Windows.Input;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Modal.UI.Controls;
using Modal.UI.Icons;

namespace Modal.Controls;

/// <summary>A few words after a name in a list: how an instance, or one of its mods, compares with a friend's list.</summary>
public sealed record ModListLabel(string Text, string Tip, bool IsAccent = false);

/// <summary>Shows a <see cref="ModListLabel"/>; clicking it opens the list. On a row without room for the words it's only its icon.</summary>
public sealed class ListLabel : Decorator
{
    public static readonly StyledProperty<ModListLabel?> LabelProperty = AvaloniaProperty.Register<ListLabel, ModListLabel?>(nameof(Label));
    public static readonly StyledProperty<ICommand?> CommandProperty = AvaloniaProperty.Register<ListLabel, ICommand?>(nameof(Command));

    public ListLabel() => IsVisible = false;

    public ModListLabel? Label { get => GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public ICommand? Command { get => GetValue(CommandProperty); set => SetValue(CommandProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == LabelProperty) Rebuild();
    }

    private void Rebuild()
    {
        IsVisible = Label is not null;
        Child = null;
        if (Label is not { } label) return;
        var brush = label.IsAccent ? "ModalAccentTextBrush" : "ModalTextSecondaryBrush";
        var icon = new LucideIcon { Kind = LucideIconKind.UsersRound, Size = 12, VerticalAlignment = VerticalAlignment.Center };
        icon.Bind(LucideIcon.ForegroundProperty, icon.GetResourceObservable(brush));
        var text = new TextBlock { Text = label.Text, FontSize = 11.5, FontWeight = FontWeight.Medium, VerticalAlignment = VerticalAlignment.Center };
        text.Bind(TextBlock.ForegroundProperty, text.GetResourceObservable(brush));
        var badge = new SquircleBorder { Classes = { "badge" }, Padding = new Thickness(8, 0), Height = 20, Child = new IconThenText { Children = { icon, text } } };
        var button = new Button { Theme = Application.Current?.FindResource("ModalCardButton") as ControlTheme, Classes = { "module-label" }, Content = badge };
        AutomationProperties.SetName(button, label.Text);
        ToolTip.SetTip(button, label.Tip);
        button.Click += (_, e) =>
        {
            e.Handled = true; // the row under it stays closed
            Command?.Execute(null);
        };
        Child = button;
    }
}
