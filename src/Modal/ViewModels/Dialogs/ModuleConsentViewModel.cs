using Avalonia.Media;
using CommunityToolkit.Mvvm.Input;
using Modal.Controls.Scenes;

namespace Modal.ViewModels.Dialogs;

/// <summary>One fact in a consent window: what's being added, how big it is, what it will be set to.</summary>
public sealed record ModuleConsentDetail(string Label, string Value);

/// <summary>One of many things in a consent window: a mod, and the version it gets.</summary>
public sealed record ModuleConsentLine(string Title, string Detail);

/// <summary>What happens to many things at once ("Add 12 mods"), each of them named.</summary>
public sealed record ModuleConsentGroup(string Title, IReadOnlyList<ModuleConsentLine> Lines);

/// <summary>
/// Modal asking before a module does something it shouldn't do quietly: adding a modpack, deleting an instance, or (in
/// red) anything from outside Modrinth and CurseForge. Modal writes everything here from what's really about to happen;
/// the module has no say in how it looks. Answers true or false; closing it is a no.
/// </summary>
public sealed partial class ModuleConsentViewModel(ModuleViewModel module, AskPicture picture, string title, string intro, IReadOnlyList<ModuleConsentDetail> details,
    string allowText, bool isDanger = false, string? warning = null) : Services.DialogViewModel
{
    public ModuleViewModel Module { get; } = module;

    /// <summary>What it wants, and what happens to what: Modal's drawing, like everything here.</summary>
    public AskPicture Picture { get; } = picture;

    /// <summary>The module in it: its icon on its color.</summary>
    public BlockArt Block { get; } = BlockArt.For(module.Icon, (module.Tint as ISolidColorBrush)?.Color ?? Colors.Gray);

    public string Title { get; } = title;
    public string Intro { get; } = intro;
    public IReadOnlyList<ModuleConsentDetail> Details { get; } = details;

    /// <summary>With a whole list of changes: every one of them, by kind.</summary>
    public IReadOnlyList<ModuleConsentGroup> Groups { get; init; } = Array.Empty<ModuleConsentGroup>();

    public string AllowText { get; } = allowText;
    public string DenyText { get; init; } = "Deny";
    public bool IsDanger { get; } = isDanger;
    public bool IsNotDanger => !IsDanger;
    public string? Warning { get; } = warning;
    public bool HasWarning => Warning is not null;
    public bool HasYellowWarning => HasWarning && !IsDanger;
    public bool HasRedWarning => HasWarning && IsDanger;
    public string From => $"Asked by {Module.Name}";

    [RelayCommand]
    private void Deny() => Close(false);

    [RelayCommand]
    private void Allow() => Finish(true, AskScene.Stays);
}
