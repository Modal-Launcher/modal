using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Modal.Controls;
using Modal.ViewModels.Pages;

namespace Modal.Views.Pages;

public partial class SkinEditorView : UserControl
{
    private const double Edge = 12;

    private readonly Panel _stage;
    private readonly Control _toolbar;
    private readonly SkinPainter3D _painter;

    /// <summary>Where the toolbar was dragged to; null keeps it centred at the top.</summary>
    private Point? _position;
    private Point? _dragStart;
    private Point _dragOrigin;

    public SkinEditorView()
    {
        AvaloniaXamlLoader.Load(this);
        _stage = this.FindControl<Panel>("Stage")!;
        _toolbar = this.FindControl<Control>("Toolbar")!;
        _painter = this.FindControl<SkinPainter3D>("Painter")!;

        _stage.SizeChanged += (_, _) => PlaceToolbar();
        _toolbar.SizeChanged += (_, _) => PlaceToolbar();

        // The toolbar is dragged by its grip or any gap between its buttons (buttons handle their own presses).
        var pill = this.FindControl<Control>("Pill")!;
        pill.PointerPressed += OnDragStart;
        pill.PointerMoved += OnDragMove;
        pill.PointerReleased += (_, e) => EndDrag(e.Pointer);
        pill.PointerCaptureLost += (_, _) => _dragStart = null;

        // Choosing something in the ⋯ menu closes it.
        if (this.FindControl<Button>("MoreButton")?.Flyout is Flyout { Content: Control menu } flyout)
            menu.AddHandler(Button.ClickEvent, (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(flyout.Hide)); // after the command runs

        // A right-click on the figure (or beside it) opens the body-part menu where it was clicked.
        _partMenu = (Flyout)Resources["PartMenu"]!;
        if (_partMenu.Content is Control partMenu)
            partMenu.AddHandler(Button.ClickEvent, (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(_partMenu.Hide));
        _painter.PartMenuRequested += OnPartMenuRequested;
    }

    private readonly Flyout _partMenu;

    private void OnPartMenuRequested(BodyParts part)
    {
        if (DataContext is not SkinEditorViewModel vm) return;
        vm.PreparePartMenu(part);
        if (_partMenu.Content is Control content) content.DataContext = vm;
        _partMenu.ShowAt(_painter, showAtPointer: true);
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        Focus();
    }

    private void OnResetView(object? sender, RoutedEventArgs e) => _painter.ResetView();

    // ------------------------------------------------------------ turning the figure

    // (Right-drag turns it; the keyboard also turns it a step at a time, below.)
    private const double TurnStep = 45;

    // ------------------------------------------------------------ toolbar dragging

    private Point ToolbarPosition => new(OrZero(Canvas.GetLeft(_toolbar)), OrZero(Canvas.GetTop(_toolbar)));

    private static double OrZero(double value) => double.IsNaN(value) ? 0 : value;

    private void OnDragStart(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(_stage).Properties.IsLeftButtonPressed) return;
        _dragStart = e.GetPosition(_stage);
        _dragOrigin = ToolbarPosition;
        e.Pointer.Capture((IInputElement?)sender);
        e.Handled = true;
    }

    private void OnDragMove(object? sender, PointerEventArgs e)
    {
        if (_dragStart is not { } start) return;
        _position = _dragOrigin + (e.GetPosition(_stage) - start);
        PlaceToolbar();
    }

    private void EndDrag(IPointer pointer)
    {
        if (_dragStart is null) return;
        _dragStart = null;
        pointer.Capture(null);
    }

    /// <summary>Puts the toolbar where it was dragged (top centre until then), kept fully inside the editor.</summary>
    private void PlaceToolbar()
    {
        var stage = _stage.Bounds.Size;
        var size = _toolbar.Bounds.Size;
        if (stage.Width <= 0 || size.Width <= 0) return;

        var wanted = _position ?? new Point((stage.Width - size.Width) / 2, 20);
        var x = Math.Clamp(wanted.X, Edge, Math.Max(Edge, stage.Width - size.Width - Edge));
        var y = Math.Clamp(wanted.Y, Edge, Math.Max(Edge, stage.Height - size.Height - Edge));
        Canvas.SetLeft(_toolbar, Math.Round(x));
        Canvas.SetTop(_toolbar, Math.Round(y));
    }

    // ------------------------------------------------------------ keyboard

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.Key == Key.Space) _painter.HoldToMove(false);
    }

    /// <summary>Editor shortcuts. Letter keys are ignored while typing in a text box.</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || DataContext is not SkinEditorViewModel vm) return;

        if (e.Key == Key.Space && e.Source is not TextBox)
        {
            _painter.HoldToMove(true);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && vm.IsPanelOpen)
        {
            vm.ClosePanelCommand.Execute(null);
            e.Handled = true;
            return;
        }

        var ctrl = Modal.UI.Controls.CommandKey.IsHeld(e.KeyModifiers);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (ctrl)
        {
            switch (e.Key)
            {
                case Key.Z when shift:
                case Key.Y:
                    vm.RedoCommand.Execute(null);
                    e.Handled = true;
                    break;
                case Key.Z:
                    vm.UndoCommand.Execute(null);
                    e.Handled = true;
                    break;
                case Key.S:
                    vm.SaveCommand.Execute(null);
                    e.Handled = true;
                    break;
            }
            return;
        }

        if (e.KeyModifiers != KeyModifiers.None || e.Source is TextBox) return;

        // Arrows turn and tilt the figure; 1–4 look at the front, right side, back and left side.
        double? side = e.Key switch { Key.D1 or Key.NumPad1 => 0, Key.D2 or Key.NumPad2 => 90, Key.D3 or Key.NumPad3 => 180, Key.D4 or Key.NumPad4 => -90, _ => null };
        if (side is { } yaw) { _painter.FaceSide(yaw); e.Handled = true; return; }
        switch (e.Key)
        {
            case Key.Left: _painter.TurnBy(-TurnStep); e.Handled = true; return;
            case Key.Right: _painter.TurnBy(TurnStep); e.Handled = true; return;
            case Key.Up: _painter.TiltBy(-8); e.Handled = true; return;
            case Key.Down: _painter.TiltBy(8); e.Handled = true; return;
        }

        SkinTool? tool = e.Key switch
        {
            Key.B or Key.P => SkinTool.Pencil,
            Key.E => SkinTool.Eraser,
            Key.G => SkinTool.Fill,
            Key.I => SkinTool.Picker,
            Key.R => SkinTool.Turn,
            _ => null,
        };
        if (tool is { } t)
        {
            vm.Tool = t;
            e.Handled = true;
        }
        else if (e.Key == Key.Home)
        {
            _painter.ResetView();
            e.Handled = true;
        }
    }
}
