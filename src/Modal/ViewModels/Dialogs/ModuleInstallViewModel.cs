using Avalonia.Media;
using CommunityToolkit.Mvvm.Input;
using Modal.Controls.Scenes;
using Modal.Core.Modules;
using Modal.Services;
using Modal.UI.Controls;
using Modal.UI.Icons;

namespace Modal.ViewModels.Dialogs;

/// <summary>
/// Adding a module: a pop-up in the middle of Modal with what it is and each thing it asks for, with a switch. The ones
/// that reach further (yellow and red) come first and start off (<see cref="ModuleConsent"/>): nothing of the module is
/// kept or run before the player answers. Deny adds nothing; Allow adds it with what's on. Answers that list, or null.
/// </summary>
public sealed partial class ModuleInstallViewModel : DialogViewModel
{
    private readonly ModuleSource _source;

    public ModuleInstallViewModel(ModuleSource source, ModuleViewModel? existing)
    {
        _source = source;
        Replaces = existing?.Version;
        LosesVerification = existing?.IsVerified == true && !IsVerified;
        var asked = existing?.Manifest.Permissions;
        var allowed = asked?.Where(existing!.Has).ToList();
        var on = ModuleConsent.StartsOn(source.Manifest.Permissions, ModuleCatalog.IsBuiltIn(source), IsVerified, asked, allowed);
        Permissions = ModulePermissionViewModel.For(source.Manifest, on, (_, _) =>
        {
            OnPropertyChanged(nameof(AllowText));
            OnPropertyChanged(nameof(DataFlowText));
            OnPropertyChanged(nameof(HasDataFlow));
        }).OrderBy(p => p.IsDanger ? 0 : p.IsWarning ? 1 : 2).ToList();
        foreach (var p in Permissions) p.WasOn = !p.IsGranted && allowed?.Contains(p.Key) == true;
    }

    /// <summary>The version it would replace is verified, and this one isn't: it may not be from the same people.</summary>
    public bool LosesVerification { get; }

    /// <summary>With what's on now, it could send what it reads about you to its sites (said in yellow), or null.</summary>
    public string? DataFlowText => ModulePermissionViewModel.DataFlow(M, Permissions.Where(p => p.IsAvailable && p.IsGranted).Select(p => p.Key).ToList());
    public bool HasDataFlow => DataFlowText is not null;

    private ModuleManifest M => _source.Manifest;

    public string Name => M.Name;
    public string Byline => $"by {M.Author ?? "Unknown author"} · v{M.Version.TrimStart('v', 'V')}";
    public string Description => M.Description ?? "";
    public bool HasDescription => Description.Length > 0;

    /// <summary>The module in the picture: its icon, in its own color.</summary>
    public BlockArt Block => _block ??= BlockArt.For(ModuleViewModel.IconFor(M.Icon), (ModuleViewModel.TintFor(M.Id) as ISolidColorBrush)?.Color ?? Colors.Gray);
    private BlockArt? _block;

    public IReadOnlyList<ModulePermissionViewModel> Permissions { get; }
    public bool HasPermissions => Permissions.Count > 0;

    /// <summary>Something it asks for reaches further than the rest (shown in yellow).</summary>
    public bool HasWarnings => Permissions.Any(p => p.IsWarning && p.IsAvailable);

    /// <summary>It asks for something that can run programs on this PC (shown in red).</summary>
    public bool HasDanger => Permissions.Any(p => p.IsDanger && p.IsAvailable);

    /// <summary>With the red one, or one that looks at the PC itself, "nothing outside Modal" wouldn't be true.</summary>
    public bool ShowsNothingElse => HasPermissions && !HasDanger && !Permissions.Any(p => p.Key is "clipboard.read" or "system");

    /// <summary>What it may ask for later, when it needs it (Modal's window again, each on its own).</summary>
    public string? LaterText => ModulePermissionViewModel.For(M, everything: true).Where(p => M.Optional.Contains(p.Key)).Select(p => p.Label).ToList() is { Count: > 0 } later
        ? "It may ask you later to: " + string.Join(", ", later.Select(l => char.ToLowerInvariant(l[0]) + l[1..])) + "." : null;
    public bool HasLater => LaterText is not null;

    public bool IsVerified => ModuleCatalog.IsVerified(_source);

    /// <summary>Modal signed this exact module once, and has since withdrawn that.</summary>
    public bool IsWithdrawn => ModuleTrust.IsWithdrawn(_source);

    public string? Replaces { get; }
    public bool IsUpdate => Replaces is not null;
    public string UpdateText => $"Updates {Replaces}";

    public bool IsSupported => M.IsSupported;
    public string UnsupportedText => M.Api > ModuleManifest.ApiVersion
        ? $"Made for a newer Modal (module API {M.Api}). It can be added, but stays off until Modal can run it."
        : "It asks for something modules can't do yet, so it would stay off.";

    public string Intro => HasPermissions ? "Choose what it may do. You can change it later in Settings." : "It asks for nothing: it can only use its own options and log.";

    public string AllowText
    {
        get
        {
            var available = Permissions.Where(p => p.IsAvailable).ToList();
            if (available.Count == 0 || available.All(p => p.IsGranted)) return HasPermissions ? "Allow all" : "Add";
            return available.Any(p => p.IsGranted) ? "Allow selected" : "Add without them";
        }
    }

    [RelayCommand]
    private void Deny() => Close(null);

    [RelayCommand]
    private void Allow() => Finish(Permissions.Where(p => p.IsAvailable && p.IsGranted).Select(p => p.Key).ToList(), ModuleScene.Stays);
}

/// <summary>
/// A module's own pop-up: its title, text or parts, and its buttons, with Modal's X that the module can't take away, and
/// its name on it so it's never mistaken for Modal's own.
/// </summary>
public sealed partial class ModulePopupViewModel(ModuleViewModel module, int id, ModulePopup popup) : DialogViewModel
{
    private ModulePopup popup = popup;

    public ModuleViewModel Module { get; } = module;
    public int Id { get; } = id;
    public bool IsWide => popup.Wide;
    public string Title => popup.Title.Length > 0 ? popup.Title : Module.Name;
    public string Text => popup.Text;
    public bool HasText => popup.Text.Length > 0;
    public ModuleNode? Body => popup.Body;
    public bool HasButtons => popup.Buttons.Count > 0;

    /// <summary>The row's two, with the main one last like in Modal's own pop-ups.</summary>
    public IReadOnlyList<ModulePopupButton> Buttons => All.Take(DialogButtons.Most).OrderBy(b => b.IsPrimary).ToList();

    /// <summary>What a module asked for on top of those. It's shown above the row.</summary>
    public IReadOnlyList<ModulePopupButton> More => All.Skip(DialogButtons.Most).ToList();
    public bool HasMore => popup.Buttons.Count > DialogButtons.Most;

    /// <summary>The main one first, so it's never the one that doesn't fit in the row.</summary>
    private IEnumerable<ModulePopupButton> All => popup.Buttons.Select(b => new ModulePopupButton(b, this)).OrderByDescending(b => b.IsPrimary);
    public string From => $"From {Module.Name}";

    public string Surface => "popup:" + Id;

    /// <summary>Out of the way while Modal asks about something clicked in it; it opens again after.</summary>
    internal bool IsAside { get; set; }
    internal bool WasShown { get; set; }

    /// <summary>Its module closed it before it got its turn, or while Modal was asking.</summary>
    internal bool IsDropped { get; set; }

    /// <summary>What it says now, in the same pop-up.</summary>
    internal void Show(ModulePopup now)
    {
        popup = now;
        OnPropertyChanged(string.Empty);
    }

    internal void Pressed(ModuleAction action)
    {
        if (!action.Stays) Close();
        if (action.OnPress is { } fn) Module.Press(Surface, fn, clicked: true);
    }
}

public sealed partial class ModulePopupButton(ModuleAction action, ModulePopupViewModel popup)
{
    public string Text => action.Text;
    public bool IsPrimary => action.Style == "primary";
    public bool IsEnabled => !action.Stays || action.OnPress is not null;

    [RelayCommand]
    private void Press() => popup.Pressed(action);
}
