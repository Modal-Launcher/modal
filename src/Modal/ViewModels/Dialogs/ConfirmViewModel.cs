using CommunityToolkit.Mvvm.Input;
using Modal.Controls.Scenes;
using Modal.Services;

namespace Modal.ViewModels.Dialogs;

/// <summary>A question before doing something, under a picture of what will happen to what it's about.</summary>
public sealed partial class ConfirmViewModel : DialogViewModel
{
    private ConfirmViewModel(string title, string message, string confirmText, bool danger, ConfirmPicture? picture)
    {
        Picture = picture;
        Title = title;
        Message = message;
        ConfirmText = confirmText;
        IsDanger = danger;
    }

    public string Title { get; }
    public string Message { get; }
    public string ConfirmText { get; }
    public bool IsDanger { get; }
    public bool IsNotDanger => !IsDanger;

    /// <summary>What it's about, and what happens to it (every question in Modal has one).</summary>
    public ConfirmPicture? Picture { get; }
    public bool HasPicture => Picture is not null;

    public static async Task<bool> ShowAsync(AppServices services, string title, string message, string confirmText, bool danger = false, ConfirmPicture? picture = null)
        => await services.Dialogs.ShowAsync(new ConfirmViewModel(title, message, confirmText, danger, picture)) is true;

    [RelayCommand]
    private void Confirm() => Finish(true, ConfirmScene.Stays);

    [RelayCommand]
    private void Cancel() => Close(false);
}
