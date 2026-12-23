using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using Modal.UI.Controls;
using Modal.ViewModels.Pages;

namespace Modal.Views.Components;

/// <summary>
/// A category's header (see the .axaml), and a small pop of its chevron when an instance arrives, so the drop is seen to
/// have landed.
/// </summary>
public partial class InstanceCategoryHeader : UserControl
{
    private readonly Control _tile;
    private InstanceGroupViewModel? _group;
    private int _lastCount = -1;

    public InstanceCategoryHeader()
    {
        AvaloniaXamlLoader.Load(this);
        _tile = this.FindControl<Panel>("Tile")!;
        var more = this.FindControl<Button>("More")!;
        if (more.Flyout is { } flyout)
        {
            flyout.Opened += (_, _) => more.Classes.Add("menu-open");
            flyout.Closed += (_, _) => more.Classes.Remove("menu-open");
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_group is not null) _group.PropertyChanged -= OnGroupChanged;
        _group = DataContext as InstanceGroupViewModel;
        _lastCount = _group?.Count ?? -1;
        if (_group is null) return;
        _group.PropertyChanged += OnGroupChanged;
    }

    private void OnGroupChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_group is null) return;
        if (e.PropertyName == nameof(InstanceGroupViewModel.Count))
        {
            var grew = _group.Count > _lastCount && _lastCount >= 0;
            _lastCount = _group.Count;
            if (grew) Pop();
        }
    }

    // ------------------------------------------------------------------ the chevron's pop

    // Feedback, not decoration: quick up (ease-out), then a soft settle with a touch of overshoot.
    private const double PopUp = 0.09, PopSettle = 0.26, PopScale = 1.18;
    private double _popStart;
    private bool _popFrame;

    private void Pop()
    {
        if (!Motion.IsEnabled) return;
        _popStart = Clock();
        PopFrame();
    }

    private static double Clock() => System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;

    private void PopFrame()
    {
        _popFrame = false;
        var t = Clock() - _popStart;
        double scale;
        if (t < PopUp) scale = 1 + (PopScale - 1) * EaseOut(t / PopUp);
        else if (t < PopUp + PopSettle) scale = PopScale + (1 - PopScale) * BackOut((t - PopUp) / PopSettle);
        else scale = 1;
        _tile.RenderTransform = scale == 1 ? null : new ScaleTransform(scale, scale);
        if (scale == 1 || _popFrame || TopLevel.GetTopLevel(this) is not { } top) return;
        _popFrame = true;
        top.RequestAnimationFrame(_ => PopFrame());
    }

    private static double EaseOut(double t) => 1 - Math.Pow(1 - Math.Clamp(t, 0, 1), 3);

    private static double BackOut(double t)
    {
        t = Math.Clamp(t, 0, 1);
        const double s = 1.6;
        return 1 + (s + 1) * Math.Pow(t - 1, 3) + s * Math.Pow(t - 1, 2);
    }
}
