using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.VisualTree;
using Modal.Controls;
using Modal.Core.Legal;
using Modal.Services;

namespace Modal.Views.Components;

public partial class TermsText : UserControl
{
    public TermsText()
    {
        AvaloniaXamlLoader.Load(this);
        if (this.FindControl<HtmlView>("Document") is { } document) document.Markdown = Terms.Current.Text;
    }

    /// <summary>Scrolls the text with the keyboard, wherever the focus is beside it.</summary>
    public void ScrollWith(KeyEventArgs e)
    {
        if (e.Handled || e.KeyModifiers != KeyModifiers.None || !IsEffectivelyVisible || this.FindAncestorOfType<ScrollViewer>() is not { } scroll) return;
        switch (e.Key)
        {
            case Key.Down: scroll.LineDown(); break;
            case Key.Up: scroll.LineUp(); break;
            case Key.PageDown: scroll.PageDown(); break;
            case Key.PageUp: scroll.PageUp(); break;
            case Key.Home: scroll.ScrollToHome(); break;
            case Key.End: scroll.ScrollToEnd(); break;
            default: return;
        }
        e.Handled = true;
    }

    private void OnOpenWebsite(object? sender, RoutedEventArgs e) => Platform.OpenUrl(Terms.Url);
}
