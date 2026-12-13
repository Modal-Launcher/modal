using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Services;

namespace Modal.ViewModels.Dialogs;

/// <summary>
/// "Turn on the sandbox?": the experimental warning before the sandbox goes on for every instance. Its Sandboxing
/// switch turns it on straight away (<c>turnOn</c>), then the picture (Controls.SandboxScene) plays the seal and the
/// dialog closes by itself. Until then the switch is the only way out: pressed again it turns the sandbox back off
/// (<c>turnOff</c>), the seal comes undone and the question is back, Cancel and all.
/// </summary>
public sealed partial class SandboxIntroViewModel : DialogViewModel
{
    private readonly Action _turnOn;
    private readonly Action? _turnOff;

    public SandboxIntroViewModel(Action turnOn, Action? turnOff = null)
    {
        _turnOn = turnOn;
        _turnOff = turnOff;
    }

    /// <summary>The view plays the seal and calls back; with no view (tests) the dialog just closes.</summary>
    public event Action? SealRequested;

    /// <summary>The switch was turned back off: the view undoes the seal.</summary>
    public event Action? UnsealRequested;

    /// <summary>The switch is on: Cancel and the close button step aside while the seal plays.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDismiss))]
    private bool _isSealing;

    /// <summary>The seal is far enough along for the words to change to "The sandbox is on".</summary>
    [ObservableProperty]
    private bool _isSealed;

    /// <summary>Once the switch is on, the backdrop and Escape don't close it: only the switch undoes it.</summary>
    public override bool CanDismiss => !IsSealing;

    public static Task<object?> ShowAsync(AppServices services, Action turnOn, Action? turnOff = null) =>
        services.Dialogs.ShowAsync(new SandboxIntroViewModel(turnOn, turnOff));

    [RelayCommand]
    private void Toggle()
    {
        if (IsSealing) TurnOff();
        else TurnOn();
    }

    [RelayCommand]
    private void TurnOn()
    {
        if (IsSealing) return;
        _turnOn();
        IsSealing = true;
        if (SealRequested is null) Finish();
        else SealRequested.Invoke();
    }

    private void TurnOff()
    {
        if (!IsSealing) return;
        _turnOff?.Invoke();
        IsSealing = false;
        if (UnsealRequested is null) IsSealed = false;
        else UnsealRequested.Invoke();
    }

    [RelayCommand]
    private void Cancel()
    {
        if (!IsSealing) Close(false);
    }

    /// <summary>The seal ended.</summary>
    public void Finish()
    {
        if (IsSealing) Close(true);
    }
}
