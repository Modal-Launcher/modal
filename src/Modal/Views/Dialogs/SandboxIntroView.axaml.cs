using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Modal.Controls;
using Modal.ViewModels.Dialogs;

namespace Modal.Views.Dialogs;

public partial class SandboxIntroView : UserControl
{
    // The switch's knob glides across in 0.36 s (SwitchGlyph): the picture waits for it before it answers.
    private static readonly TimeSpan SwitchSettles = TimeSpan.FromSeconds(0.38);

    private SandboxIntroViewModel? _vm;
    private int _turn; // a newer flip of the switch cancels one still waiting to play

    public SandboxIntroView() => AvaloniaXamlLoader.Load(this);

    private SandboxScene Scene => this.FindControl<SandboxScene>("Scene")!;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null)
        {
            _vm.SealRequested -= OnSealRequested;
            _vm.UnsealRequested -= OnUnsealRequested;
        }
        _vm = DataContext as SandboxIntroViewModel;
        if (_vm is not null)
        {
            _vm.SealRequested += OnSealRequested;
            _vm.UnsealRequested += OnUnsealRequested;
        }
    }

    // Loaded, not attached: the dialog's content is attached before it's on the window, and the scene needs the
    // window's frames.
    protected override void OnLoaded(Avalonia.Interactivity.RoutedEventArgs e)
    {
        base.OnLoaded(e);
        Scene.PlayIntro();
    }

    private void OnSealRequested()
    {
        if (_vm is not { } vm) return;
        AfterSwitch(() => Scene.PlaySeal(() => vm.IsSealed = true, () => PlayExit(vm.Finish)));
    }

    private void OnUnsealRequested()
    {
        if (_vm is not { } vm) return;
        // A seal still running mustn't close the dialog while the switch is on its way back
        Scene.HoldSeal();
        AfterSwitch(() => Scene.PlayUnseal(() => vm.IsSealed = false));
    }

    private void AfterSwitch(Action play)
    {
        var turn = ++_turn;
        if (SandboxScene.MotionReduced)
        {
            play();
            return;
        }
        DispatcherTimer.RunOnce(() =>
        {
            if (turn == _turn) play();
        }, SwitchSettles);
    }

    /// <summary>
    /// The way out once the sandbox is sealed: rather than the usual quick fade, the card lifts away, shrinking and
    /// going soft as it fades, and the backdrop clears just behind it, onto Home. Its own look is put back afterwards,
    /// out of sight, for the next dialog.
    /// </summary>
    private void PlayExit(Action close)
    {
        if (SandboxScene.MotionReduced
            || this.GetVisualAncestors().OfType<Modal.UI.Controls.SquircleBorder>().FirstOrDefault(b => b.Name == "DialogCard") is not { } card)
        {
            close();
            return;
        }
        var ease = (Avalonia.Animation.Easings.Easing)Application.Current!.FindResource("ModalEaseOut")!;
        card.Effect = new ImmutableBlurEffect(0);
        card.Transitions =
        [
            new DoubleTransition { Property = OpacityProperty, Delay = TimeSpan.FromSeconds(0.05), Duration = TimeSpan.FromSeconds(0.32), Easing = ease },
            new TransformOperationsTransition { Property = RenderTransformProperty, Duration = TimeSpan.FromSeconds(0.46), Easing = ease },
            new EffectTransition { Property = EffectProperty, Duration = TimeSpan.FromSeconds(0.4), Easing = ease },
        ];
        card.RenderTransform = TransformOperations.Parse("translateY(-14px) scale(0.92)");
        card.Opacity = 0;
        card.Effect = new ImmutableBlurEffect(10);
        // The backdrop starts clearing a beat after the card, so the card is seen leaving before Home comes up
        DispatcherTimer.RunOnce(close, TimeSpan.FromSeconds(0.12));
        DispatcherTimer.RunOnce(() =>
        {
            card.ClearValue(TransitionsProperty);
            card.ClearValue(EffectProperty);
            card.ClearValue(OpacityProperty);
            card.ClearValue(RenderTransformProperty);
        }, TimeSpan.FromSeconds(0.8));
    }
}
