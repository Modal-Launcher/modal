using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.VisualTree;
using Modal.Services;
using Modal.UI.Controls;
using Modal.UI.Icons;

namespace Modal.Controls;

/// <summary>
/// Marks a part of Modal's pages that modules may change or remove ("components"), by its id in
/// <see cref="Core.Modules.ModuleParts"/>. What isn't marked can't be touched, and a mark in the sidebar, in Settings, in
/// a pop-up, on a notification or on something that deletes does nothing. A module's change lies over the part's own
/// values without replacing them, so taking it away shows Modal's as it was.
/// </summary>
public static class Part
{
    public static readonly AttachedProperty<string?> IdProperty = AvaloniaProperty.RegisterAttached<Control, string?>("Id", typeof(Part));

    /// <summary>What only belongs beside a part (the line above it): gone when the part is.</summary>
    public static readonly AttachedProperty<string?> WithProperty = AvaloniaProperty.RegisterAttached<Control, string?>("With", typeof(Part));

    public static string? GetId(Control control) => control.GetValue(IdProperty);
    public static void SetId(Control control, string? value) => control.SetValue(IdProperty, value);
    public static string? GetWith(Control control) => control.GetValue(WithProperty);
    public static void SetWith(Control control, string? value) => control.SetValue(WithProperty, value);

    private static readonly Dictionary<string, HashSet<Marked>> Live = new();

    static Part()
    {
        IdProperty.Changed.AddClassHandler<Control>((c, e) => { if (e.NewValue is string id) _ = new Marked(c, id, false); });
        WithProperty.Changed.AddClassHandler<Control>((c, e) => { if (e.NewValue is string id) _ = new Marked(c, id, true); });
    }

    /// <summary>What modules make of a part changed: everywhere it's on screen follows.</summary>
    internal static void Refresh(string id)
    {
        if (Live.TryGetValue(id, out var marked)) foreach (var one in marked.ToList()) one.Apply();
    }

    /// <summary>Somewhere, or something, no module changes, whatever it's marked as.</summary>
    internal static bool IsExempt(Control control) =>
        control.GetSelfAndVisualAncestors().Any(a => a is Views.Pages.SettingsView or ModuleUiView or Control { Name: "Sidebar" or "DialogLayer" or "ToastList" or "LightboxLayer" })
        || control.Classes.Contains("danger") || control.Classes.Contains("notice")
        || control.GetSelfAndLogicalDescendants().OfType<LucideIcon>().Any(i => i.Kind == LucideIconKind.Trash2);

    /// <summary>One marked control, while it's on screen.</summary>
    private sealed class Marked
    {
        private readonly Control _control;
        private readonly string _id;
        private readonly bool _beside;
        private readonly List<IDisposable> _over = new();
        private IDisposable? _back;
        private string? _background;

        public Marked(Control control, string id, bool beside)
        {
            (_control, _id, _beside) = (control, id, beside);
            control.AttachedToVisualTree += (_, _) => Attach();
            control.DetachedFromVisualTree += (_, _) => Detach();
            if (control.IsAttachedToVisualTree()) Attach();
        }

        private void Attach()
        {
            if (!Live.TryGetValue(_id, out var all)) Live[_id] = all = new();
            all.Add(this);
            Apply();
        }

        private void Detach()
        {
            if (Live.TryGetValue(_id, out var all)) all.Remove(this);
            Undo();
        }

        private void Undo()
        {
            _control.PropertyChanged -= OnPointer;
            _background = null;
            _back?.Dispose();
            _back = null;
            foreach (var one in _over) one.Dispose();
            _over.Clear();
        }

        public void Apply()
        {
            if (_over.Count > 0 || _back is not null) Undo();
            if (AppServices.Current?.Modules.LookOf(_id) is not { } look || IsExempt(_control)) return;
            if (look.Hidden)
            {
                Over(_control, Visual.IsVisibleProperty, false);
                return;
            }
            if (_beside) return;
            var part = Core.Modules.ModuleParts.Find(_id)!;
            if (look.Tip is not null || !part.LiveTip)
            {
                // Whose doing it is, wherever it can be said
                var tip = look.Tip ?? ToolTip.GetTip(_control) as string;
                var by = $"Changed by {look.By}";
                Over(_control, ToolTip.TipProperty, tip is null ? by : (Translation.Text(tip) ?? tip) + "\n" + (Translation.Text(by) ?? by));
            }
            if (_control is TextBox box)
            {
                if (look.Text is not null) Over(box, TextBox.PlaceholderTextProperty, look.Text);
                return;
            }
            var texts = _control.GetSelfAndLogicalDescendants().OfType<TextBlock>().ToList();
            if (look.Text is { } text && (part.Kind == Core.Modules.ModulePartKind.Section ? texts.FirstOrDefault(IsHeading) : texts.FirstOrDefault()) is { } words)
                Over(words, TextBlock.TextProperty, text);
            if (part.Kind is Core.Modules.ModulePartKind.Text && look.Color is { } color && _control is TextBlock line)
                _over.Add(line.Bind(TextBlock.ForegroundProperty, Colour(line, color, "ModalWindowBrush", (c, page) =>
                    ThemePalette.Contrast(c, page) >= 4.5 ? new SolidColorBrush(c) : AvaloniaProperty.UnsetValue), BindingPriority.Animation)); // (one that can't be read isn't used)
            if (_control is not Button button) return;
            var icons = button.GetLogicalDescendants().OfType<LucideIcon>().ToList();
            if (look.Icon is { } kind && icons.Count > 0) Over(icons[0], LucideIcon.KindProperty, kind);
            if (look.Background is not { } background) return;
            _background = background;
            Paint();
            button.PropertyChanged += OnPointer;
            _over.Add(button.Bind(Avalonia.Controls.Primitives.TemplatedControl.BorderBrushProperty, button.GetResourceObservable("ModalClearBrush"), BindingPriority.Animation));
            // Its words and icon in black or white, whichever reads
            IObservable<object?> On(Control c) => Colour(c, background, "ModalWindowBrush", (b, _) => ThemePalette.Contrast(Colors.White, b) >= 4.5 ? Brushes.White : Dark);
            foreach (var t in texts) _over.Add(t.Bind(TextBlock.ForegroundProperty, On(t), BindingPriority.Animation));
            foreach (var i in icons) _over.Add(i.Bind(LucideIcon.ForegroundProperty, On(i), BindingPriority.Animation));
        }

        private static readonly IBrush Dark = new SolidColorBrush(Color.Parse("#0B0E13")).ToImmutable();

        private static bool IsHeading(TextBlock text) => text.Classes.Contains("h2") || text.Classes.Contains("h3") || text.Classes.Contains("group");

        private void Over<T>(Control control, StyledProperty<T> property, T value)
        {
            if (control.SetValue(property, value, BindingPriority.Animation) is { } undo) _over.Add(undo);
        }

        private void OnPointer(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == InputElement.IsPointerOverProperty || e.Property == Button.IsPressedProperty) Paint();
        }

        /// <summary>The button's colour, a little lighter or darker under the pointer (away from its words, so they stay readable).</summary>
        private void Paint()
        {
            var button = (Button)_control;
            var shade = button.IsPressed ? 0.2 : button.IsPointerOver ? 0.1 : 0;
            var before = _back;
            _back = button.Bind(Avalonia.Controls.Primitives.TemplatedControl.BackgroundProperty, Colour(button, _background!, "ModalWindowBrush", (c, _) =>
                new SolidColorBrush(shade == 0 ? c : ThemePalette.Mix(c, ThemePalette.Contrast(Colors.White, c) >= 4.5 ? Colors.Black : Colors.White, shade))), BindingPriority.Animation);
            before?.Dispose();
        }

        /// <summary>A colour by its name (following the theme) or as it is, with the page's behind it.</summary>
        private static IObservable<object?> Colour(Control control, string color, string page, Func<Color, Color, object?> make)
        {
            Color Of(object? brush) => brush is ISolidColorBrush solid ? solid.Color : Colors.Gray;
            return control.GetResourceObservable(color switch { "accent" => "ModalAccentBrush", "success" => "ModalSuccessBrush", "warning" => "ModalWarningBrush", _ => page }, value =>
                make(color[0] == '#' ? Color.Parse(color) : Of(value), Of(control.TryFindResource(page, control.ActualThemeVariant, out var behind) ? behind : null)));
        }
    }
}
