using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Core.Modules;
using Modal.Services;
using Modal.UI.Icons;

namespace Modal.ViewModels.Pages;

/// <summary>
/// A module in Discover › Modules: what it is, what it may do, and Add (the same pop-up as a dropped file: what it asks
/// for, to allow or deny), or Added and Manage once it's there.
/// </summary>
public sealed partial class ModuleListingViewModel : ObservableObject
{
    private readonly AppServices _services;

    public ModuleListingViewModel(AppServices services, ModuleCatalog.Entry entry)
    {
        _services = services;
        Entry = entry;
        Refresh();
    }

    public ModuleCatalog.Entry Entry { get; }
    private ModuleManifest M => Entry.Manifest;

    public string Name => M.Name;
    public string Description => M.Description ?? "";
    public string Byline => $"by {M.Author ?? "Unknown author"} · {M.Version}";
    /// <summary>Everything here is: it comes with Modal, or Modal signed it (checked again once it's downloaded).</summary>
    public bool IsVerified => true;
    public LucideIconKind Icon => ModuleViewModel.IconFor(M.Icon ?? "package");
    public IBrush Tint => ModuleViewModel.TintFor(M.Id);
    public IReadOnlyList<string> Tags => Entry.Tags;
    public IReadOnlyList<ModulePermissionViewModel> Permissions => ModulePermissionViewModel.For(M);

    /// <summary>"4 permissions": what it may do is in the tooltip, and in full when adding it.</summary>
    public string PermissionsText => M.Permissions.Count switch
    {
        0 => "Asks for nothing",
        1 => "1 permission",
        var n => $"{n} permissions",
    };

    public string PermissionsTip => string.Join("\n", Permissions.Select(p => p.Label));

    /// <summary>Already added, at this version or a newer one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAdd), nameof(AddText))]
    private bool _isAdded;

    /// <summary>Added, but an older version: Add updates it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AddText))]
    private bool _isOlderAdded;

    public bool CanAdd => !IsAdded;
    public string AddText => IsGetting ? "Getting it…" : IsOlderAdded ? "Update" : "Add";

    /// <summary>Downloading it, before the window that asks what it may do.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AddText))]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    private bool _isGetting;

    public bool Matches(string query) => query.Length == 0
        || Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || Description.Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || Tags.Any(t => t.Contains(query, StringComparison.CurrentCultureIgnoreCase));

    /// <summary>Whether it's been added (and which version), as Settings › Modules has it now.</summary>
    public void Refresh()
    {
        var added = _services.Modules.Find(M.Id);
        var older = added is not null && !added.IsDev && ModuleVersions.IsNewer(M.Version, added.Version);
        IsOlderAdded = older;
        IsAdded = added is not null && !older;
    }

    [RelayCommand(CanExecute = nameof(CanGet))]
    private async Task Add()
    {
        if (IsGetting) return;
        ModuleSource source;
        IsGetting = Entry.BuiltIn is null;
        try
        {
            source = await ModuleCatalog.GetAsync(Entry);
        }
        catch (Exception ex) when (ex is ModuleException or IOException or UnauthorizedAccessException)
        {
            _services.Toasts.Error($"Couldn't get {Name}", ex.Message);
            return;
        }
        finally
        {
            IsGetting = false;
        }
        _ = _services.Modules.InstallAsync(source);
    }

    private bool CanGet => !IsGetting;

    [RelayCommand]
    private void Manage() => (_services.Navigator as MainWindowViewModel)?.OpenSettings("Modules");

    /// <summary>The card itself: what Add shows (its permissions in full) or, once added, where it's managed.</summary>
    [RelayCommand]
    private void Open()
    {
        if (IsAdded) Manage();
        else _ = Add();
    }
}

/// <summary>The card at the end of Discover › Modules: how to make one (Settings › Modules, developer mode).</summary>
public sealed partial class MakeModuleViewModel(AppServices services) : ObservableObject
{
    [RelayCommand]
    private void Start()
    {
        services.Modules.DeveloperMode = true; // its buttons (Make an example, Load a folder) show straight away
        (services.Navigator as MainWindowViewModel)?.OpenSettings("Modules");
    }
}
