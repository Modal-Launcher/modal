using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Modal.Services;

namespace Modal.ViewModels;

public abstract class ViewModelBase : ObservableObject
{
}

/// <summary>A top-level page shown in the main content area.</summary>
public abstract class PageViewModel : ViewModelBase
{
    private bool _isWarmingUp;
    private bool _minimumShown = true;
    private int _warmUpId;

    /// <summary>
    /// True for at least <see cref="Pace.Skeleton"/> after the page (or one of its tabs) is shown, and for as long as
    /// the page is still loading what it shows (<see cref="IsContentPending"/>). Pages show their skeletons meanwhile,
    /// so every switch reads as a short load, and a slow load keeps its skeleton until the content is really there.
    /// </summary>
    public bool IsWarmingUp
    {
        get => _isWarmingUp;
        private set => SetProperty(ref _isWarmingUp, value);
    }

    /// <summary>The page's own loading state; the warm-up doesn't end while it's true.</summary>
    protected virtual bool IsContentPending => false;

    /// <summary>Starts (or restarts) the warm-up; called on navigation and when a page switches tabs.</summary>
    public void WarmUp()
    {
        var id = ++_warmUpId;
        _minimumShown = false;
        IsWarmingUp = true;
        DispatcherTimer.RunOnce(() =>
        {
            if (id != _warmUpId) return;
            _minimumShown = true;
            UpdateWarmUp();
        }, Pace.Skeleton);
    }

    /// <summary>Pages call this when <see cref="IsContentPending"/> changes.</summary>
    protected void UpdateWarmUp()
    {
        if (IsWarmingUp && _minimumShown && !IsContentPending) IsWarmingUp = false;
    }

    /// <summary>Called every time the page becomes visible.</summary>
    public virtual void OnNavigatedTo()
    {
    }

    /// <summary>Called when another page takes its place.</summary>
    public virtual void OnNavigatedFrom()
    {
    }

    /// <summary>Something edited on it is only saved with a button, and wasn't yet: it's asked about before the page goes.</summary>
    public virtual bool HasUnsavedChanges => false;

    /// <summary>Asks whether those changes can go. False when the player stays; after a yes, nothing is unsaved any more.</summary>
    public virtual Task<bool> DiscardChangesAsync() => Task.FromResult(true);

    /// <summary>Modal is closing: what's saved a moment after the last change is saved now.</summary>
    public virtual void SaveNow()
    {
    }
}
