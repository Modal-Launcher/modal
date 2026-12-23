using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Modal.Services;
using Modal.UI.Controls;
using Modal.ViewModels;
using Modal.ViewModels.Pages;

namespace Modal.Controls;

/// <summary>
/// The rows modules add to the end of a right-click menu ("menus"), each module's under its own name so they're never
/// taken for Modal's. Looked up each time the menu opens; with none, it takes no room.
/// </summary>
public sealed class ModuleMenuRows : StackPanel
{
    public ModuleMenuRows() => Spacing = 4;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Children.Clear();
        var (place, instance, json) = DataContext switch
        {
            InstanceViewModel i => ("instance", i.Id, ModuleSlotView.Describe(i).Json),
            ScreenshotItemViewModel s => ("screenshot", s.Shot.Instance.Id, JsonSerializer.Serialize(new
            {
                id = s.Shot.Instance.Id, instance = s.InstanceName, name = System.IO.Path.GetFileName(s.Path), taken = s.Shot.Taken.ToString("o"),
                image = $"screenshot:{s.Shot.Instance.Id}/{System.IO.Path.GetFileName(s.Path)}",
            })),
            _ => ("", "", ""),
        };
        if (place.Length > 0 && AppServices.Current?.Modules is { } host)
            foreach (var (module, rows) in host.MenuRows(place, instance))
            {
                Children.Add(new Border { Classes = { "divider" }, Margin = new Thickness(8, 4) });
                Children.Add(new TextBlock { Text = module.Name, Classes = { "muted", "caption" }, Margin = new Thickness(8, 4), TextTrimming = TextTrimming.CharacterEllipsis });
                foreach (var row in rows)
                {
                    var icon = new LucideIcon { Kind = row.Icon, Size = 16 };
                    icon.Bind(LucideIcon.ForegroundProperty, icon.GetResourceObservable("ModalTextBrush"));
                    var text = new TextBlock { Text = row.Title, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 140 };
                    text.Bind(TextBlock.ForegroundProperty, text.GetResourceObservable("ModalTextBrush"));
                    var button = new Button { Classes = { "menu-row" }, Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { icon, text } } };
                    button.Click += (_, _) => row.Press(json);
                    Children.Add(button);
                }
            }
        IsVisible = Children.Count > 0;
    }
}
