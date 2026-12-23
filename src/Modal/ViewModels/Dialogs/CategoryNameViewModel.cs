using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Services;

namespace Modal.ViewModels.Dialogs;

/// <summary>What a category holds.</summary>
public enum CategoryKind { Instances, Screenshots }

/// <summary>Asks for a category's name: a new one's, or a new name for one there is.</summary>
public sealed partial class CategoryNameViewModel : DialogViewModel
{
    private CategoryNameViewModel(bool isNew, string name, CategoryKind kind)
    {
        IsNew = isNew;
        _kind = kind;
        _name = name;
    }

    /// <summary>The name to make a new category with (null: called off).</summary>
    public static async Task<string?> AskNewAsync(AppServices services, CategoryKind kind = CategoryKind.Instances)
        => await services.Dialogs.ShowAsync(new CategoryNameViewModel(true, "", kind)) as string;

    /// <summary>The category's new name (null: called off, or left as it was).</summary>
    public static async Task<string?> AskRenameAsync(AppServices services, string current, CategoryKind kind = CategoryKind.Instances)
        => await services.Dialogs.ShowAsync(new CategoryNameViewModel(false, current, kind)) is string name && name != current ? name : null;

    private readonly CategoryKind _kind;

    public bool IsNew { get; }

    public string Title => IsNew ? "New category" : "Rename category";

    public string Description => (_kind, IsNew) switch
    {
        (CategoryKind.Screenshots, true) => "Drag screenshots into it, in any order. It can stand beside another category, and be as wide as you like.",
        (CategoryKind.Screenshots, false) => "Its screenshots stay in it.",
        (_, true) => "Drag instances into it to keep them together. It opens and closes, so they're out of the way until you need them.",
        _ => "Its instances stay in it.",
    };

    public string ConfirmText => IsNew ? "Create category" : "Rename";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private string _name;

    private bool CanConfirm() => Name.Trim().Length > 0;

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm() => Close(Name.Trim());

    [RelayCommand]
    private void Cancel() => Dismiss();
}
