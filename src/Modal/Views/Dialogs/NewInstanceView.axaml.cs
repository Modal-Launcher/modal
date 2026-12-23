using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Modal.UI.Controls;

namespace Modal.Views.Dialogs;

public partial class NewInstanceView : UserControl
{
    /// <summary>Hover the (i) this long before its pop-up opens, so passing over it on the way elsewhere doesn't.</summary>
    private static readonly TimeSpan OpenDelay = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// Leaving the (i) or the pop-up closes it after this long: time to cross the gap between them, so the link in the
    /// pop-up can be reached.
    /// </summary>
    private static readonly TimeSpan CloseDelay = TimeSpan.FromMilliseconds(300);

    private readonly Button _help;
    private readonly Popup _helpPopup;
    private readonly Control _helpCard;
    private readonly DispatcherTimer _helpTimer = new();

    /// <summary>What the timer does when it fires: opens the pop-up, or closes it.</summary>
    private bool _helpTimerOpens;

    public NewInstanceView()
    {
        AvaloniaXamlLoader.Load(this);
        _help = this.FindControl<Button>("LoaderHelp")!;
        _helpPopup = this.FindControl<Popup>("LoaderHelpPopup")!;
        _helpCard = this.FindControl<Control>("LoaderHelpCard")!;

        _helpTimer.Tick += (_, _) =>
        {
            _helpTimer.Stop();
            SetHelpOpen(_helpTimerOpens);
        };

        // Hover: the (i) opens it, and it stays while the pointer is on the (i) or on the pop-up itself
        _help.PointerEntered += (_, _) => Schedule(open: true);
        _help.PointerExited += (_, _) => Schedule(open: false);
        _helpCard.PointerEntered += (_, _) => _helpTimer.Stop();
        _helpCard.PointerExited += (_, _) => Schedule(open: false);

        // Click, touch or the keyboard: it opens and closes it, and Escape closes it
        _help.Click += (_, _) => SetHelpOpen(!_helpPopup.IsOpen);
        _help.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape || !_helpPopup.IsOpen) return;
            SetHelpOpen(false);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        _helpPopup.Closed += (_, _) => _help.Classes.Set("open", false);
        // Following the link opens the browser; the pop-up has done its job
        this.FindControl<Button>("LoaderDocsLink")!.Click += (_, _) => SetHelpOpen(false);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _helpTimer.Stop();
        _helpPopup.IsOpen = false;
    }

    private void Schedule(bool open)
    {
        _helpTimer.Stop();
        if (open == _helpPopup.IsOpen) return;
        _helpTimerOpens = open;
        _helpTimer.Interval = open ? OpenDelay : CloseDelay;
        _helpTimer.Start();
    }

    /// <summary>Opens or closes the pop-up; it fades in (with Reduce motion on, it's simply there).</summary>
    private void SetHelpOpen(bool open)
    {
        _helpTimer.Stop();
        if (open == _helpPopup.IsOpen) return;
        _help.Classes.Set("open", open);
        if (!open)
        {
            _helpPopup.IsOpen = false;
            return;
        }

        _helpCard.Transitions = null;
        _helpCard.Opacity = Motion.IsEnabled ? 0 : 1;
        _helpPopup.IsOpen = true;
        if (!Motion.IsEnabled) return;
        _helpCard.Transitions = new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(150) } };
        Dispatcher.UIThread.Post(() => _helpCard.Opacity = 1, DispatcherPriority.Render);
    }
}
