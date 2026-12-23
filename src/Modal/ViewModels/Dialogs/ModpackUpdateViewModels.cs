using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Controls.Scenes;
using Modal.Core.Loaders;
using Modal.Core.Mods;
using Modal.Services;

namespace Modal.ViewModels.Dialogs;

/// <summary>
/// Updating an Isolated modpack: its versions to pick from (each can show what it changes, or be installed), then
/// what a version changes compared with the one installed (and install it, or go back to the versions).
/// </summary>
public static class ModpackUpdate
{
    public static async Task ShowAsync(AppServices services, InstanceViewModel instance)
    {
        var versions = new ModpackVersionsViewModel(services, instance);
        try
        {
            while (true)
            {
                if (await services.Dialogs.ShowAsync<ModpackVersionPick>(versions) is not { } pick) return;
                if (!pick.ShowChanges)
                {
                    await services.Modpacks.UpdateAsync(instance, pick.Version.Version);
                    return;
                }
                var changes = new ModpackChangesViewModel(services, instance, pick.Version);
                switch (await services.Dialogs.ShowAsync<string>(changes))
                {
                    case "install":
                        await services.Modpacks.UpdateAsync(instance, pick.Version.Version);
                        return;
                    case "back":
                        continue;
                    default:
                        return;
                }
            }
        }
        finally
        {
            if (instance.State == InstanceState.Idle) services.Modpacks.ForgetPlans(instance);
        }
    }
}

/// <summary>What was picked in the versions: a version, and whether to see its changes (or install it).</summary>
public sealed record ModpackVersionPick(ModpackVersionRow Version, bool ShowChanges);

/// <summary>A version of the pack in the list.</summary>
public sealed class ModpackVersionRow(ProjectVersion version, bool installed, bool newer)
{
    public ProjectVersion Version { get; } = version;
    public string Name => Version.VersionNumber is { Length: > 0 } n && !Version.Name.Contains(n, StringComparison.OrdinalIgnoreCase)
        ? $"{Version.Name} ({n})"
        : Version.Name;
    public bool IsInstalled { get; } = installed;

    /// <summary>Newer than the one installed (the list's top part).</summary>
    public bool IsNewer { get; } = newer;

    public string Channel => Version.Channel switch { "beta" => "Beta", "alpha" => "Alpha", _ => "" };
    public bool HasChannel => Channel.Length > 0;

    public string Details => string.Join("  ·  ", new[]
    {
        Version.Published is { } p ? Formatting.Relative(p) : null,
        Version.GameVersions.Count > 0 ? "Minecraft " + Version.GameVersions[0] : null,
        Version.Loaders.FirstOrDefault() is { } l ? char.ToUpperInvariant(l[0]) + l[1..] : null,
    }.Where(s => s is not null));
}

public sealed partial class ModpackVersionsViewModel : DialogViewModel
{
    private readonly AppServices _services;
    private readonly InstanceViewModel _instance;
    private bool _loaded;

    public ModpackVersionsViewModel(AppServices services, InstanceViewModel instance)
    {
        _services = services;
        _instance = instance;
    }

    public string Title => $"Update {_instance.Name}";
    public string Message => "It's an Isolated modpack: only the pack's own files change. What you've added to it stays as you left it.";
    public string? IconPath => _instance.Model.IconPath;

    public ObservableCollection<ModpackVersionRow> Versions { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowList))]
    private bool _isLoading = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError), nameof(ShowList))]
    private string? _error;

    public bool HasError => Error is not null;
    public bool ShowList => !IsLoading && !HasError;

    /// <summary>"You have the newest version", when nothing is newer.</summary>
    [ObservableProperty] private string? _upToDate;

    public override void OnOpened()
    {
        if (!_loaded) _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        IsLoading = true;
        Error = null;
        try
        {
            var versions = await _services.Modpacks.VersionsAsync(_instance);
            var installed = _instance.Model.Config.ModpackVersionId;
            var installedAt = versions.ToList().FindIndex(v => v.Id == installed);
            Versions.Clear();
            for (var i = 0; i < versions.Count; i++)
                Versions.Add(new ModpackVersionRow(versions[i], versions[i].Id == installed, installedAt < 0 || i < installedAt));
            UpToDate = installedAt == 0 ? $"You have the newest version of {_instance.Name}." : null;
            _loaded = true;
        }
        catch (Exception ex)
        {
            Error = ex is HttpRequestException or ModPlatformException ? "Couldn't get the pack's versions. Check your internet connection." : ex.Message;
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    private void ShowChanges(ModpackVersionRow row) => Close(new ModpackVersionPick(row, ShowChanges: true));

    [RelayCommand]
    private void Install(ModpackVersionRow row) => Close(new ModpackVersionPick(row, ShowChanges: false));

    [RelayCommand]
    private void Cancel() => Close();

    [RelayCommand]
    private Task RetryAsync() => LoadAsync();
}

/// <summary>A project in the changes: its name and icon, and its file before and after.</summary>
public sealed class ModpackChangeRow(ModpackFileChange change)
{
    public string Name { get; } = ProjectNames.Show(change.Name);
    public string? IconUrl { get; } = change.IconUrl;
    public bool HasNoIcon => IconUrl is null;
    public string Kind { get; } = change.Folder switch
    {
        "mods" => "",
        "resourcepacks" => "Resource pack",
        "shaderpacks" => "Shader",
        "datapacks" => "Data pack",
        "saves" => "World",
        "config" => "Config",
        _ => change.Folder,
    };
    public bool HasKind => Kind.Length > 0;
    public string? From { get; } = change.FromFile;
    public string? To { get; } = change.ToFile;

    /// <summary>
    /// For an update, the part of the file names that differs, usually the version: "3.3.5  →  3.3.11" from
    /// entity_model_features-3.3.5-26.2-fabric.jar and …-3.3.11-26.2-fabric.jar. Otherwise the one file.
    /// </summary>
    public string Files => From is not null && To is not null ? Difference(From, To) : To ?? From ?? "";

    /// <summary>Both files in full (the tooltip).</summary>
    public string FilesTip => From is not null && To is not null ? $"{From}\n→ {To}" : To ?? From ?? "";

    private static string Difference(string from, string to)
    {
        const string separators = "-_+ ";
        // The same kind of file: its extension says nothing ("5.5.0.jar → 5.5.1.jar" is "5.5.0 → 5.5.1")
        if (string.Equals(Path.GetExtension(from), Path.GetExtension(to), StringComparison.OrdinalIgnoreCase))
        {
            from = Path.GetFileNameWithoutExtension(from);
            to = Path.GetFileNameWithoutExtension(to);
        }
        var start = 0;
        while (start < from.Length && start < to.Length && from[start] == to[start]) start++;
        // Back to the start of the part that differs ("…-3.3." → "3.3.5")
        while (start > 0 && separators.IndexOf(from[start - 1]) < 0) start--;
        var end = 0;
        while (end < from.Length - start && end < to.Length - start && from[^(end + 1)] == to[^(end + 1)]) end++;
        // On to the end of it ("…5-26.2-fabric.jar" keeps "5")
        while (end > 0 && separators.IndexOf(from[^end]) < 0) end--;
        var a = from[start..^end].Trim(separators.ToCharArray());
        var b = to[start..^end].Trim(separators.ToCharArray());
        return a.Length == 0 || b.Length == 0 || a.Length > 40 || b.Length > 40 ? $"{from}  →  {to}" : $"{a}  →  {b}";
    }
}

public sealed partial class ModpackChangesViewModel : DialogViewModel
{
    private readonly AppServices _services;
    private readonly InstanceViewModel _instance;
    private readonly ModpackVersionRow _version;

    public ModpackChangesViewModel(AppServices services, InstanceViewModel instance, ModpackVersionRow version)
    {
        _services = services;
        _instance = instance;
        _version = version;
    }

    public string Title => $"What's new in {_version.Name}";
    public bool IsInstalledVersion => _version.IsInstalled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowChanges))]
    private bool _isLoading = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError), nameof(ShowChanges), nameof(HasPicture))]
    private string? _error;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowChanges), nameof(HasPicture))]
    private bool _unknownInstalled;

    public bool HasError => Error is not null;
    public bool ShowChanges => !IsLoading && !HasError && !UnknownInstalled;

    /// <summary>Compared with: "Compared with 4.2.1, the version you have".</summary>
    [ObservableProperty] private string _comparedWith = "";

    [ObservableProperty] private string? _gameChange;
    [ObservableProperty] private string? _gameChangeNote;
    [ObservableProperty] private string? _loaderChange;
    [ObservableProperty] private bool _nothingChanges;

    public ObservableCollection<ModpackChangeRow> Updated { get; } = new();
    public ObservableCollection<ModpackChangeRow> Added { get; } = new();
    public ObservableCollection<ModpackChangeRow> Removed { get; } = new();

    public string UpdatedTitle => $"Updated  {Updated.Count}";
    public string AddedTitle => $"Added  {Added.Count}";
    public string RemovedTitle => $"Removed  {Removed.Count}";
    public bool HasUpdated => Updated.Count > 0;
    public bool HasAdded => Added.Count > 0;
    public bool HasRemoved => Removed.Count > 0;
    public bool HasGameChange => GameChange is not null;
    public bool HasLoaderChange => LoaderChange is not null;

    public string InstallText => _version.IsNewer ? "Update to this version" : "Install this version";

    /// <summary>What the version does to the pack's files. Without anything to compare with there's no picture.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPicture))]
    private ModsPicture? _picture;

    public bool HasPicture => Picture is not null && !HasError && !UnknownInstalled && !NothingChanges;

    private ModsPicture PictureOf(IEnumerable<ModCube> mods) => new(null, "", BlockArt.LoaderColor(_instance.Loader), "", mods.ToList());

    public override void OnOpened() => _ = LoadAsync();

    private async Task LoadAsync()
    {
        IsLoading = true;
        Error = null;
        Picture = PictureOf(Array.Empty<ModCube>());
        try
        {
            var changes = await _services.Modpacks.ChangesAsync(_instance, _version.Version.Id);
            if (changes is null)
            {
                UnknownInstalled = true;
                return;
            }
            ComparedWith = $"Compared with {changes.FromVersion}, the version you have.";
            GameChange = changes.GameChanges ? $"Minecraft {changes.FromGame}  →  {changes.ToGame}" : null;
            // Another Minecraft is another of the instance's versions (InstanceVersionService.UpdateOnOtherGameAsync)
            GameChangeNote = changes.GameChanges
                ? $"Your Minecraft {changes.FromGame} version stays as it is, in the list beside Play. This one gets its own files."
                : null;
            LoaderChange = changes.LoaderChanges
                ? $"{Loader(changes.FromLoader, changes.FromLoaderVersion)}  →  {Loader(changes.ToLoader, changes.ToLoaderVersion)}"
                : null;
            foreach (var c in changes.Updated) Updated.Add(new ModpackChangeRow(c));
            foreach (var c in changes.Added) Added.Add(new ModpackChangeRow(c));
            foreach (var c in changes.Removed) Removed.Add(new ModpackChangeRow(c));
            NothingChanges = changes.IsEmpty;
            // (Its own mods that aren't touched are part of it as well.)
            var touched = Updated.Concat(Removed).Select(r => r.From).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
            var stay = await Task.Run(() => InstalledModsService.List(_instance.Model).Where(m => !touched.Contains(m.FileName)).ToList());
            Picture = PictureOf(Updated.Select(r => new ModCube(r.Name, r.IconUrl, ModFate.Changes))
                .Concat(Added.Select(r => new ModCube(r.Name, r.IconUrl, ModFate.Comes)))
                .Concat(Removed.Select(r => new ModCube(r.Name, r.IconUrl, ModFate.Goes)))
                .Concat(stay.Select(m => new ModCube(ProjectNames.Show(m.DisplayName), m.IconUrl, ModFate.Stays))));
            OnPropertyChanged(string.Empty);
        }
        catch (Exception ex)
        {
            Error = ex is HttpRequestException or ModPlatformException or IOException
                ? "Couldn't read both versions of the pack. Check your internet connection."
                : ex.Message;
        }
        finally
        {
            IsLoading = false;
        }
    }

    private static string Loader(LoaderType type, string? version) =>
        type == LoaderType.Vanilla ? "No loader" : $"{LoaderInfo.DisplayName(type)} {version}".Trim();

    [RelayCommand]
    private void Back() => Close("back");

    [RelayCommand]
    private void Install() => Finish("install", ModsScene.Stays);
}
