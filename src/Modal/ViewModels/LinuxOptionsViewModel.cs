using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Avalonia.Platform.Storage;
using Modal.Core.Linux;
using Modal.Services;

namespace Modal.ViewModels;

/// <summary>One choice in a list of the Linux settings; what's saved for it is <paramref name="Value"/>.</summary>
public sealed record LinuxChoice(string? Value, string Name);

/// <summary>
/// The Linux settings: Settings › Linux, and an instance's own in their place. Works on a <see cref="LinuxOptions"/>
/// it's handed and tells its owner after each change.
/// </summary>
public sealed partial class LinuxOptionsViewModel : ObservableObject
{
    private readonly LinuxHost _host;
    private readonly Action _changed;
    private LinuxOptions _options;

    /// <summary>The Linux settings are there: on Linux, or when MODAL_LINUX_SETTINGS=1 asks to see them elsewhere.</summary>
    public static bool IsShown { get; } = OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("MODAL_LINUX_SETTINGS") == "1";

    /// <summary>The computer to describe; a made-up one when Modal is drawn on another system.</summary>
    public static LinuxHost Host { get; set; } = LinuxHost.Current;

    public LinuxOptionsViewModel(LinuxOptions options, Action changed)
    {
        _host = Host;
        _options = options;
        _changed = changed;

        var cards = GraphicsCards.List(_host);
        var automatic = GraphicsCards.Automatic(_host, cards) ?? cards.FirstOrDefault(c => c.IsDefault);
        var choices = new List<LinuxChoice>
        {
            new(null, automatic is null ? "Automatic" : $"Automatic ({automatic.Name})"),
            new(LinuxOptions.System, "Let the system choose"),
        };
        // (two of the same model are told apart by where they sit)
        choices.AddRange(cards.Select(c => new LinuxChoice(c.Slot, cards.Count(o => o.Name == c.Name) > 1 ? $"{c.Name} ({c.Slot})" : c.Name)));
        if (options.GraphicsCard is { } picked && choices.All(c => c.Value != picked)) choices.Add(new(picked, "A card that isn't here anymore"));
        GraphicsCardChoices = choices;
        HasSeveralCards = cards.Count > 1 || options.GraphicsCard is not null;

        IsGameModeInstalled = Modal.Core.Linux.GameMode.IsInstalled(_host);
        IsMangoHudInstalled = Modal.Core.Linux.MangoHud.IsInstalled(_host);
        Libraries = SystemLibrary.All.Select(l => new LinuxLibraryViewModel(l, l.Find(_host), Browse)).ToList();
        foreach (var library in Libraries) library.Changed += OnLibraryChanged;
        Load(options);
    }

    /// <summary>Shows other options, without counting as a change.</summary>
    public void Load(LinuxOptions options)
    {
        _loading = true;
        _options = options;
        SelectedCard = GraphicsCardChoices.FirstOrDefault(c => c.Value == options.GraphicsCard) ?? GraphicsCardChoices[0];
        SelectedDisplay = DisplayChoices.First(c => c.Value == options.Display.ToString());
        GameMode = options.GameMode;
        MangoHud = options.MangoHud;
        Zink = options.Zink;
        EnvironmentText = options.Environment;
        Wrapper = options.Wrapper;
        foreach (var library in Libraries) library.Load(library.Library.Choice(options));
        _loading = false;
    }

    private bool _loading;

    public IReadOnlyList<LinuxChoice> GraphicsCardChoices { get; }

    /// <summary>With one card there's nothing to choose.</summary>
    public bool HasSeveralCards { get; }

    public IReadOnlyList<LinuxChoice> DisplayChoices { get; } = new LinuxChoice[]
    {
        new(nameof(LinuxDisplay.Automatic), "Automatic"), new(nameof(LinuxDisplay.X11), "X11"), new(nameof(LinuxDisplay.Wayland), "Wayland"),
    };

    public bool IsGameModeInstalled { get; }
    public bool IsMangoHudInstalled { get; }

    /// <summary>It can be switched on when it's installed, and always off.</summary>
    public bool CanSwitchGameMode => IsGameModeInstalled || GameMode;
    public bool CanSwitchMangoHud => IsMangoHudInstalled || MangoHud;

    public IReadOnlyList<LinuxLibraryViewModel> Libraries { get; }

    [ObservableProperty] private LinuxChoice? _selectedCard;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(DisplayNote))] private LinuxChoice? _selectedDisplay;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanSwitchGameMode))] private bool _gameMode;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanSwitchMangoHud))] private bool _mangoHud;
    [ObservableProperty] private bool _zink;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(EnvironmentProblem))] private string? _environmentText;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(WrapperProblem))] private string? _wrapper;

    /// <summary>Why the display picked won't be used, or null.</summary>
    public string? DisplayNote => SelectedDisplay?.Value switch
    {
        nameof(LinuxDisplay.Wayland) when _host.IsFlatpak && !_host.HasWayland =>
            "Modal's Flatpak can't reach Wayland yet. Run this in a terminal, then restart Modal: flatpak override --user --socket=wayland io.github.ModalLauncher.Modal",
        nameof(LinuxDisplay.Wayland) when !_host.HasWayland => "You're not on a Wayland desktop now, so games use X11.",
        nameof(LinuxDisplay.Wayland) => "Minecraft 1.18.2 and older can only use X11, and still do.",
        nameof(LinuxDisplay.X11) when !_host.HasX11 => "XWayland isn't running here, so games use Wayland.",
        _ => null,
    };

    /// <summary>The first line that isn't a variable, or null.</summary>
    public string? EnvironmentProblem =>
        LinuxLaunch.ReadEnvironment(EnvironmentText).Wrong is [{ } line, ..] ? $"\"{line}\" isn't NAME=value and is left out." : null;

    public string? WrapperProblem =>
        Modal.Core.Launch.GameLauncher.SplitArguments(Wrapper).FirstOrDefault() is { } program && _host.FindCommand(program) is null
            ? $"\"{program}\" isn't installed, so games won't start." : null;

    partial void OnSelectedCardChanged(LinuxChoice? value) { if (value is not null) Change(o => o.GraphicsCard = value.Value); }
    partial void OnSelectedDisplayChanged(LinuxChoice? value) { if (value is not null) Change(o => o.Display = Enum.Parse<LinuxDisplay>(value.Value!)); }
    partial void OnGameModeChanged(bool value) => Change(o => o.GameMode = value);
    partial void OnMangoHudChanged(bool value) => Change(o => o.MangoHud = value);
    partial void OnZinkChanged(bool value) => Change(o => o.Zink = value);
    partial void OnEnvironmentTextChanged(string? value) => Change(o => o.Environment = string.IsNullOrWhiteSpace(value) ? null : value);
    partial void OnWrapperChanged(string? value) => Change(o => o.Wrapper = string.IsNullOrWhiteSpace(value) ? null : value.Trim());

    private void OnLibraryChanged(LinuxLibraryViewModel library) => Change(o =>
    {
        if (library.Library == SystemLibrary.Glfw) o.Glfw = library.Choice;
        else if (library.Library == SystemLibrary.Sdl) o.Sdl = library.Choice;
        else o.OpenAl = library.Choice;
    });

    private void Change(Action<LinuxOptions> change)
    {
        if (_loading) return;
        change(_options);
        _changed();
    }

    private static async Task<string?> Browse(string name)
    {
        if (AppServices.Current?.MainWindow is not { } window) return null;
        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = $"Choose a {name} library",
            FileTypeFilter = new[] { new FilePickerFileType("Library") { Patterns = new[] { "*.so", "*.so.*" } } },
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }
}

/// <summary>GLFW, SDL or OpenAL: Minecraft's own, the computer's, or a file.</summary>
public sealed partial class LinuxLibraryViewModel : ObservableObject
{
    private const string File = "file";
    private readonly Func<string, Task<string?>> _browse;
    private bool _loading;

    public LinuxLibraryViewModel(SystemLibrary library, string? installed, Func<string, Task<string?>> browse)
    {
        Library = library;
        _browse = browse;
        Choices = new LinuxChoice[]
        {
            new(null, "Minecraft's own"),
            new(LinuxOptions.System, installed is null ? "This computer's (not installed)" : "This computer's"),
            new(File, "A file…"),
        };
        Installed = installed;
    }

    public SystemLibrary Library { get; }
    public string Name => Library.Name;
    public string Use => Library == SystemLibrary.Glfw ? "The game's window, up to 26.2" : Library == SystemLibrary.Sdl ? "The game's window, from 26.3" : "Sound";
    public string? Installed { get; }
    public IReadOnlyList<LinuxChoice> Choices { get; }
    public string? Choice { get; private set; }
    public event Action<LinuxLibraryViewModel>? Changed;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(PathText))] private LinuxChoice? _selected;

    /// <summary>The file in use, when it isn't the game's own.</summary>
    public string? PathText => Choice switch { null => null, LinuxOptions.System => Installed, var path => path };

    public void Load(string? choice)
    {
        _loading = true;
        Choice = choice;
        Selected = Choices[choice switch { null => 0, LinuxOptions.System => 1, _ => 2 }];
        OnPropertyChanged(nameof(PathText));
        _loading = false;
    }

    partial void OnSelectedChanged(LinuxChoice? value)
    {
        if (_loading || value is null) return;
        if (value.Value == File) { _ = PickAsync(); return; }
        Choice = value.Value;
        OnPropertyChanged(nameof(PathText));
        Changed?.Invoke(this);
    }

    private async Task PickAsync()
    {
        var path = await _browse(Name);
        Load(path ?? Choice); // (nothing picked: back to what it was)
        if (path is not null) Changed?.Invoke(this);
    }
}
