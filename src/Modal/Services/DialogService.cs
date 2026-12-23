using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Controls.Scenes;

namespace Modal.Services;

/// <summary>Base for in-window dialogs. A dialog completes when it calls <see cref="Close"/>.</summary>
public abstract partial class DialogViewModel : ObservableObject
{
    private TaskCompletionSource<object?> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<object?> Result => _result.Task;

    /// <summary>
    /// Shown again after it closed (a list to go back to, like a modpack's versions): it waits for a new answer instead
    /// of giving its last one straight back.
    /// </summary>
    internal void PrepareToShow()
    {
        if (_result.Task.IsCompleted) _result = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        IsDone = false;
        Stays = TimeSpan.Zero;
    }

    /// <summary>It was answered with the thing it's for, and its picture (Controls.Scenes) plays that. It takes no more clicks.</summary>
    [ObservableProperty] private bool _isDone;

    /// <summary>How long it stays up for that. What was asked for doesn't wait for it: <see cref="Result"/> is there at once.</summary>
    public TimeSpan Stays { get; private set; }

    /// <summary>Closes it with an answer its picture has an ending for, which the pop-up stays up for.</summary>
    protected void Finish(object? result, TimeSpan stays)
    {
        if (_result.Task.IsCompleted) return;
        Stays = BlockScene.IsWatched ? stays : TimeSpan.Zero;
        IsDone = true;
        Close(result);
    }

    /// <summary>Whether clicking the backdrop or pressing Escape closes the dialog.</summary>
    public virtual bool CanDismiss => true;

    /// <summary>While it's open no other dialog can take its place (the critical update lock).</summary>
    public virtual bool Locks => false;

    protected void Close(object? result = null) => _result.TrySetResult(result);

    [RelayCommand]
    public void Dismiss()
    {
        if (CanDismiss) Close();
    }

    /// <summary>Called when the dialog is shown; override to start work.</summary>
    public virtual void OnOpened() { }

    /// <summary>Called after the dialog closed, for cleanup (cancel work, stop timers).</summary>
    public virtual void OnClosed() { }
}

public sealed class DialogService
{
    private DialogViewModel? _current;

    public event Action<DialogViewModel?>? CurrentChanged;

    public DialogViewModel? Current => _current;

    public async Task<object?> ShowAsync(DialogViewModel dialog)
    {
        // One dialog at a time: a new one replaces (and dismisses) the old, unless the old one is a lock.
        if (_current is { Locks: true } && !ReferenceEquals(_current, dialog)) return null;
        _current?.Dismiss();
        dialog.PrepareToShow();
        _current = dialog;
        CurrentChanged?.Invoke(dialog);
        dialog.OnOpened();

        try
        {
            return await dialog.Result;
        }
        finally
        {
            dialog.OnClosed();
            if (ReferenceEquals(_current, dialog))
            {
                _current = null;
                CurrentChanged?.Invoke(null);
            }
        }
    }

    public async Task<TResult?> ShowAsync<TResult>(DialogViewModel dialog)
        => await ShowAsync(dialog) is TResult result ? result : default;
}
