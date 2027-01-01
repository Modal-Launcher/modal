using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Controls.Scenes;
using Modal.Core.Auth;
using Modal.Core.Mods;
using Modal.Core.Net;
using Modal.Core.Settings;
using Modal.Core.Util;
using Modal.Services;
using System.Collections.ObjectModel;

namespace Modal.ViewModels.Pages;

/// <summary>Settings, shown as a dialog with its sections listed down the left.</summary>
public sealed partial class SettingsViewModel : DialogViewModel
{
    private readonly AppServices _services;
    private bool _loading;

    public SettingsViewModel(AppServices services)
    {
        _services = services;
        ThemesPage = new ThemesViewModel(services);
        Modules = new ModulesViewModel(services);
        ThemesPage.EditorChanged += () => OnPropertyChanged(string.Empty); // the header and footer follow the editor
        ThemesPage.AppliedChanged += OnThemeApplied;
        Load();
        LoadSync();
        // Ctrl + scroll can change the size while Settings is open.
        UiScale.Changed += OnUiScaleChanged;
        _services.Presence.Changed += OnPresenceChanged;
        Spelling.Changed += OnSpellingChanged;
        Sections = new ObservableCollection<SettingsSection>
        {
            new SettingsSection("Appearance", "Theme, size and motion", UI.Icons.LucideIconKind.SlidersHorizontal),
            new SettingsSection("Themes", "Your own colours for Modal", UI.Icons.LucideIconKind.Palette),
            new SettingsSection("Discover", "Results, and picks on Home", UI.Icons.LucideIconKind.Compass),
            new SettingsSection("Game", "Memory, Java and the game window", UI.Icons.LucideIconKind.Gamepad2),
            new SettingsSection("Sync", "Worlds and settings shared between instances", UI.Icons.LucideIconKind.RefreshCw),
            new SettingsSection("Modules", "Add-ons that run safely inside Modal", UI.Icons.LucideIconKind.Blocks),
            new SettingsSection("Discord", "What your friends see while you play", UI.Icons.LucideIconKind.MessageCircle),
            new SettingsSection("Languages", "How Modal is written", UI.Icons.LucideIconKind.Languages),
            new SettingsSection("Mod platforms", "Modrinth and CurseForge", UI.Icons.LucideIconKind.Puzzle),
            new SettingsSection("About", "Version and data folder", UI.Icons.LucideIconKind.Info),
        };
        if (LinuxOptionsViewModel.IsShown)
            Sections.Insert(Sections.IndexOf(Sections.First(s => s.Title == "Game")) + 1,
                new SettingsSection("Linux", "Graphics card, display and tools", UI.Icons.LucideIconKind.SquareTerminal));
        _selectedSection = Sections[0];
        SyncModuleSections();
        _services.Modules.SurfacesUpdated += SyncModuleSections;
    }

    /// <summary>
    /// Modules' tabs here: there while the module runs and was allowed one, listed after Modules. If the one open goes
    /// away, back to Modules.
    /// </summary>
    private void SyncModuleSections()
    {
        var wanted = _services.Modules.Items.Where(m => m.HasSettingsTab).ToList();
        foreach (var section in Sections.Where(s => s.Module is { } m && !wanted.Contains(m)).ToList())
        {
            if (ReferenceEquals(SelectedSection, section)) Select("Modules");
            Sections.Remove(section);
        }
        var at = Sections.IndexOf(Sections.First(s => s.Title == "Modules" && s.Module is null)) + 1;
        foreach (var module in wanted)
        {
            if (Sections.FirstOrDefault(s => ReferenceEquals(s.Module, module)) is null)
                Sections.Insert(at, new SettingsSection(module.Manifest.Settings!.Title, $"From {module.Name}", ModuleViewModel.IconFor(module.Manifest.Settings.Icon ?? module.IconName)) { Module = module });
            at++;
        }
    }

    public override void OnClosed()
    {
        UiScale.Changed -= OnUiScaleChanged;
        _services.Modules.SurfacesUpdated -= SyncModuleSections;
        _services.Presence.Changed -= OnPresenceChanged;
        Spelling.Changed -= OnSpellingChanged;
        Modules.Detach();
        FlushDiscordText();
        // Closed mid-edit: the theme being tried goes away again.
        ThemesPage.CloseEditor();
    }

    // ------------------------------------------------------------ sections

    public ObservableCollection<SettingsSection> Sections { get; }

    /// <summary>The module whose tab is open, if it's one of theirs.</summary>
    public ModuleViewModel? SelectedModule => SelectedSection?.Module;
    public bool IsModuleSection => SelectedModule is not null;
    public string ModuleNote => SelectedModule?.IsBuiltIn == true ? "This module is made by Modal."
        : SelectedModule?.IsVerified == true ? "Modal checked and verified this exact version. Everything here still comes from the module, not from Modal."
        : SelectedModule?.IsWithdrawn == true ? "Modal verified this version once, and has since withdrawn that. Everything here comes from this module, not from Modal."
        : "Everything here comes from this module, not from Modal.";

    /// <summary>It goes online, and this tab is the first place to say so.</summary>
    public bool ShowsModuleGate => SelectedModule?.NeedsNetworkAgreement == true;
    public string ModuleGateText => $"This module can reach {SelectedModule?.Hosts}. Those sites will see your IP address, and Modal doesn't check what they send.";

    [RelayCommand]
    private void AgreeModuleNetwork()
    {
        SelectedModule?.AgreeToNetwork();
        OnPropertyChanged(nameof(ShowsModuleGate));
        SelectedModule?.RenderSettings();
    }

    /// <summary>Settings › Modules.</summary>
    public ModulesViewModel Modules { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAppearance), nameof(IsThemes), nameof(IsDiscover), nameof(IsGame), nameof(IsLinux),
        nameof(IsPlatforms), nameof(IsSync), nameof(IsModules), nameof(IsDiscordSection), nameof(IsLanguages), nameof(IsAbout), nameof(HeaderTitle), nameof(HeaderSubtitle), nameof(IsThemeEditor), nameof(SelectedModule), nameof(IsModuleSection), nameof(ModuleNote), nameof(ShowsModuleGate), nameof(ModuleGateText))]
    private SettingsSection _selectedSection;

    partial void OnSelectedSectionChanged(SettingsSection value)
    {
        // A dropdown list can clear its selection; keep showing a section.
        if (value is null) Avalonia.Threading.Dispatcher.UIThread.Post(() => SelectedSection ??= Sections[0]);
        // Another section while a theme's being edited: the edit is dropped (and what's on screen put back).
        else if (value.Title != "Themes") ThemesPage.CloseEditor();
        value?.Module?.RenderSettings();
    }

    private bool Is(string title) => SelectedSection is { Module: null } section && section.Title == title;

    public bool IsAppearance => Is("Appearance");
    public bool IsThemes => Is("Themes");
    public bool IsDiscover => Is("Discover");
    public bool IsGame => Is("Game");
    public bool IsLinux => Is("Linux");
    public bool IsSync => Is("Sync");

    /// <summary>Settings › Linux; made when it's first looked at, since it reads what's installed.</summary>
    public LinuxOptionsViewModel? LinuxOptions => LinuxOptionsViewModel.IsShown
        ? _linuxOptions ??= new LinuxOptionsViewModel(S.Linux, () => { Save(); OnPropertyChanged(nameof(ShowSandboxX11Warning)); })
        : null;
    private LinuxOptionsViewModel? _linuxOptions;
    public bool IsModules => Is("Modules");
    public bool IsPlatforms => Is("Mod platforms");
    public bool IsDiscordSection => Is("Discord");
    public bool IsLanguages => Is("Languages");
    public bool IsAbout => Is("About");

    // ------------------------------------------------------------ sync

    /// <summary>Everything Settings › Sync can share, each with where it comes from.</summary>
    public IReadOnlyList<SyncOptionViewModel> SyncOptions { get; private set; } = Array.Empty<SyncOptionViewModel>();

    public bool HasNoInstancesToSync => _services.InstanceStore.All.Count == 0;

    private void LoadSync()
    {
        var none = new SyncSourceOption(null, "Don't sync", "Each instance keeps its own");
        var instances = _services.InstanceStore.All.Select(i => new SyncSourceOption(i.Id, i.Name, i.Subtitle)).ToList();
        var all = new SyncSourceOption(LauncherSettings.SyncFromAll, "All instances (combined)", "Every instance adds to the same ones");
        SyncOptions = new[]
        {
            (Core.Instances.SyncItem.Worlds, "Worlds", UI.Icons.LucideIconKind.Earth,
                "Every instance plays the same worlds. A world opened in a newer Minecraft is upgraded, and older versions can't open it after that."),
            (Core.Instances.SyncItem.GameSettings, "Game settings", UI.Icons.LucideIconKind.SlidersHorizontal,
                "Video, sound, controls, and which resource packs are on (Minecraft's options.txt)."),
            (Core.Instances.SyncItem.Servers, "Servers", UI.Icons.LucideIconKind.Server, "Your list of multiplayer servers."),
            (Core.Instances.SyncItem.CommandHistory, "Command history", UI.Icons.LucideIconKind.SquareTerminal,
                "Commands you've typed in chat, to bring back with the up arrow."),
            (Core.Instances.SyncItem.CreativeHotbars, "Creative hotbars", UI.Icons.LucideIconKind.LayoutGrid,
                "Hotbars saved in Creative (C and a number key), loaded again with X and the number."),
            (Core.Instances.SyncItem.ResourcePacks, "Resource packs", UI.Icons.LucideIconKind.Image, "Every resource pack you've added, in every instance."),
            (Core.Instances.SyncItem.ShaderPacks, "Shader packs", UI.Icons.LucideIconKind.Sun, "Every shader pack you've added, for instances with a shader mod."),
        }.Select(o =>
        {
            // Folders can also be one pool every instance adds to; a file can't (there's only one).
            var sources = new List<SyncSourceOption> { none };
            sources.AddRange(instances);
            if (Core.Instances.InstanceSync.IsFolder(o.Item1)) sources.Add(all);
            // Synced from an instance that's gone: not synced.
            var picked = S.SyncFrom.TryGetValue(o.Item1.ToString(), out var from) ? sources.FirstOrDefault(s => s.Id == from) : null;
            return new SyncOptionViewModel(o.Item1, o.Item2, o.Item4, o.Item3, sources, picked ?? none, OnSyncSourcePicked);
        }).ToList();
    }

    /// <summary>An item's source picked: saved, and a folder's links put right in every instance not playing.</summary>
    private async void OnSyncSourcePicked(SyncOptionViewModel option)
    {
        try
        {
            await _services.Sync.SetSyncSourceAsync(option.Item, option.SelectedSource?.Id);
        }
        catch (Exception ex)
        {
            _services.Toasts.Error("Couldn't change the sync source", ex.Message);
        }
    }

    // ------------------------------------------------------------ themes

    public ThemesViewModel ThemesPage { get; }

    /// <summary>The theme editor is open (in the Themes section): the header gets a way back, the footer its buttons.</summary>
    public bool IsThemeEditor => IsThemes && ThemesPage.IsEditing;

    public string HeaderTitle => IsThemeEditor ? ThemesPage.Editor!.Title : SelectedSection?.Title ?? "";
    public string HeaderSubtitle => IsThemeEditor
        ? "Modal shows your changes as you make them. Nothing is kept until you save."
        : SelectedSection?.Subtitle ?? "";

    [RelayCommand]
    private void BackToThemes() => ThemesPage.CloseEditor();

    [RelayCommand]
    private void OpenThemes() => Select("Themes");

    /// <summary>Appearance's line about the player's own theme being in use.</summary>
    public string? CustomThemeName => ThemesPage.ActiveCustomName;
    public bool HasCustomTheme => CustomThemeName is not null;

    private void OnThemeApplied()
    {
        _loading = true;
        SelectedTheme = ThemesPage.ActiveCustomName is null ? S.Theme.ToString() : null;
        _loading = false;
        OnPropertyChanged(nameof(CustomThemeName));
        OnPropertyChanged(nameof(HasCustomTheme));
    }

    /// <summary>Opens on a section by its title ("Mod platforms").</summary>
    public void Select(string? title)
    {
        if (Sections.FirstOrDefault(s => s.Title == title) is { } section) SelectedSection = section;
    }

    private LauncherSettings S => _services.Settings.Current;

    // ------------------------------------------------------------ appearance

    public IReadOnlyList<string> Themes { get; } = new[] { "Dark", "Light", "System" };

    /// <summary>The built-in theme picked; none while one of the player's own is in use.</summary>
    [ObservableProperty] private string? _selectedTheme = "Dark";
    [ObservableProperty] private bool _reduceMotion;

    /// <summary>Modal dressing up for times of the year, all of them; each one can also be turned off by itself.</summary>
    [ObservableProperty] private bool _seasonalEvents;

    [ObservableProperty] private bool _halloweenEvent;
    [ObservableProperty] private bool _christmasEvent;

    /// <summary>The list of events under "Seasonal events" is open (its arrow points up).</summary>
    [ObservableProperty] private bool _isSeasonalOpen;

    [RelayCommand]
    private void ToggleSeasonal() => IsSeasonalOpen = !IsSeasonalOpen;

    partial void OnSeasonalEventsChanged(bool value)
    {
        if (_loading) return;
        S.SeasonalEvents = value;
        Save();
        SeasonalEvent.Refresh();
    }

    partial void OnHalloweenEventChanged(bool value)
    {
        if (_loading) return;
        S.HalloweenEvent = value;
        Save();
        SeasonalEvent.Refresh();
    }

    partial void OnChristmasEventChanged(bool value)
    {
        if (_loading) return;
        S.ChristmasEvent = value;
        Save();
        SeasonalEvent.Refresh();
    }

    partial void OnSelectedThemeChanged(string? value)
    {
        if (_loading || value is null) return;
        // Picking a built-in theme puts the player's own away (it stays in Themes).
        S.Theme = Enum.Parse<ThemePreference>(value);
        S.CustomThemeId = null;
        ThemeService.Apply(S.Theme);
        Save();
        ThemesPage.Refresh();
        OnPropertyChanged(nameof(CustomThemeName));
        OnPropertyChanged(nameof(HasCustomTheme));
    }

    public IReadOnlyList<string> Layouts { get; } = new[] { "Lines", "Cards" };

    /// <summary>Cards: panels in raised boxes. Lines: plain areas divided by thin lines.</summary>
    [ObservableProperty] private string _selectedLayout = "Lines";

    partial void OnSelectedLayoutChanged(string value)
    {
        if (_loading) return;
        S.LinesLayout = value == "Lines";
        Save();
    }

    partial void OnReduceMotionChanged(bool value)
    {
        if (_loading) return;
        S.ReduceMotion = value;
        Save();
    }

    public string UiScaleText => $"{UiScale.Current * 100:0}%";
    public bool IsUiScaleAutomatic => UiScale.IsAutomatic;
    public string UiScaleResetTip => $"Back to automatic ({UiScale.Automatic * 100:0}% for this screen)";
    public bool CanShrinkUi => UiScale.Current > UiScale.Minimum + 0.001;
    public bool CanGrowUi => UiScale.Current < UiScale.Maximum - 0.001;

    [RelayCommand]
    private void ShrinkUi() => UiScale.StepBy(-1);

    [RelayCommand]
    private void GrowUi() => UiScale.StepBy(1);

    [RelayCommand]
    private void ResetUiScale() => UiScale.Set(null);

    private void OnUiScaleChanged()
    {
        OnPropertyChanged(nameof(UiScaleText));
        OnPropertyChanged(nameof(IsUiScaleAutomatic));
        OnPropertyChanged(nameof(UiScaleResetTip));
        OnPropertyChanged(nameof(CanShrinkUi));
        OnPropertyChanged(nameof(CanGrowUi));
    }

    [ObservableProperty] private bool _gpuAcceleration;

    partial void OnGpuAccelerationChanged(bool value)
    {
        if (_loading) return;
        S.SoftwareRendering = !value;
        Save();
        _services.Toasts.Info("Restart Modal to apply", value
            ? "Scrolling and animations will be smooth again."
            : "Modal will draw with the CPU: about 80 MB less memory, but choppier scrolling.");
    }

    // ------------------------------------------------------------ recommendations

    [ObservableProperty] private bool _personalizedRecommendations;

    partial void OnPersonalizedRecommendationsChanged(bool value)
    {
        if (_loading) return;
        S.PersonalizedRecommendations = value;
        Save();
        _services.Taste.SettingChanged();
        _services.Toasts.Info(Spelling.Apply(value ? "Personalized picks are on" : "Personalized picks are off"),
            Spelling.Apply(value ? "Modal learns from what you do, on this PC only." : "Modal forgot what it learned and stopped learning."));
    }

    [ObservableProperty] private bool _discoverProjectPanel;
    [ObservableProperty] private bool _tidyProjectNames;
    [ObservableProperty] private bool _trimDescriptionBadges;

    partial void OnTidyProjectNamesChanged(bool value)
    {
        if (_loading) return;
        S.TidyProjectNames = value;
        Save();
        ProjectNames.Enabled = value;
        (_services.Navigator as MainWindowViewModel)?.Discover.RefreshNames(); // the results on screen change with it
    }

    partial void OnTrimDescriptionBadgesChanged(bool value)
    {
        if (_loading) return;
        S.TrimDescriptionBadges = value;
        Save();
        DescriptionBadges.Enabled = value;
    }

    partial void OnDiscoverProjectPanelChanged(bool value)
    {
        if (_loading) return;
        S.DiscoverProjectPanel = value;
        Save();
    }

    [ObservableProperty] private bool _recommendationBanners;

    partial void OnRecommendationBannersChanged(bool value)
    {
        if (_loading) return;
        S.RecommendationBanners = value;
        Save();
    }

    [RelayCommand]
    private async Task ForgetTasteAsync()
    {
        var forget = await Dialogs.ConfirmViewModel.ShowAsync(_services, Spelling.Apply("Forget what Modal learned?"),
            "Your recommendations start over from your instances and what's popular. This can't be undone.", "Forget", danger: true,
            picture: new(ConfirmAct.Shed, BlockArt.Logo));
        if (!forget) return;
        _services.Taste.Clear();
        _services.Toasts.Success("Recommendations reset", Spelling.Apply("Modal forgot what it learned."));
    }

    // ------------------------------------------------------------ game

    [ObservableProperty] private double _memoryMb;
    [ObservableProperty] private string? _jvmArguments;
    [ObservableProperty] private string? _javaPath;
    [ObservableProperty] private bool _useCustomResolution;
    [ObservableProperty] private decimal? _windowWidth;
    [ObservableProperty] private decimal? _windowHeight;
    [ObservableProperty] private bool _minimizeOnLaunch;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSandbox), nameof(SandboxMissing), nameof(ShowSandboxLocalNetwork), nameof(ShowSandboxX11Warning))]
    private bool _sandboxGames;

    [ObservableProperty] private bool _sandboxLocalNetwork;

    /// <summary>This build has the sandbox helper (a build from source may not).</summary>
    public bool SandboxAvailable { get; } = Modal.Core.Launch.GameSandbox.FindHelper() is not null;

    /// <summary>The setting shows where the helper is, and wherever it's on (so it can be turned off again).</summary>
    public bool ShowSandbox => SandboxAvailable || SandboxGames;

    /// <summary>On, but the helper has gone (an antivirus, a broken update): games won't start until one or the other changes.</summary>
    public bool SandboxMissing => SandboxGames && !SandboxAvailable;

    /// <summary>Only Windows keeps the sandbox off this computer's servers and the local network.</summary>
    public bool ShowSandboxLocalNetwork => SandboxGames && OperatingSystem.IsWindows();

    /// <summary>On an X11 desktop the sandbox can't keep a mod from other windows (<see cref="Modal.Core.Launch.GameSandbox.SharesX11Desktop"/>).</summary>
    public bool ShowSandboxX11Warning => SandboxGames && Modal.Core.Launch.GameSandbox.SharesX11Desktop(S.Linux);
    [ObservableProperty] private bool _showSnapshots;
    [ObservableProperty] private bool _hideFabricErrorWindow;

    // A Mac's graphics use the same memory, so more of it is left to them and to macOS.
    public double MaxMemoryMb => Math.Max(2048, OsInfo.TotalMemoryMb - (OperatingSystem.IsMacOS() ? Math.Max(2048, OsInfo.TotalMemoryMb / 4) : 1024));
    public string MemoryText => Formatting.Memory((int)MemoryMb);
    public string SystemMemoryText => $"Your PC has {Formatting.Memory(OsInfo.TotalMemoryMb)} · recommended {Formatting.Memory(LauncherSettings.RecommendedMemoryMb())}";

    partial void OnMemoryMbChanged(double value)
    {
        OnPropertyChanged(nameof(MemoryText));
        if (_loading) return;
        S.MemoryMb = (int)(Math.Round(value / 256) * 256);
        Save();
    }

    partial void OnJvmArgumentsChanged(string? value)
    {
        if (_loading) return;
        S.JvmArguments = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        Save();
    }

    partial void OnJavaPathChanged(string? value)
    {
        if (_loading) return;
        S.JavaPath = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        Save();
    }

    partial void OnUseCustomResolutionChanged(bool value) => SaveResolution();
    partial void OnWindowWidthChanged(decimal? value) => SaveResolution();
    partial void OnWindowHeightChanged(decimal? value) => SaveResolution();

    private void SaveResolution()
    {
        if (_loading) return;
        S.WindowWidth = UseCustomResolution ? (int?)WindowWidth : null;
        S.WindowHeight = UseCustomResolution ? (int?)WindowHeight : null;
        Save();
    }

    partial void OnSandboxGamesChanged(bool value)
    {
        if (_loading) return;
        if (value && !S.SandboxGames)
        {
            // Only turned on once the player has read that it's still experimental: the switch stays off meanwhile.
            Avalonia.Threading.Dispatcher.UIThread.Post(() => SetSandboxSwitch(false));
            _ = ConfirmSandboxAsync();
            return;
        }
        S.SandboxGames = value;
        Save();
    }

    private async Task ConfirmSandboxAsync()
    {
        var sealedIt = await Dialogs.SandboxIntroViewModel.ShowAsync(_services, () =>
        {
            S.SandboxGames = true;
            Save();
            SetSandboxSwitch(true);
        }, () =>
        {
            S.SandboxGames = false;
            Save();
            SetSandboxSwitch(false);
        });
        if (_services.Dialogs.Current is not null) return;
        // Sealed: done, straight to Home. Cancelled: the question took Settings' place, so back to it.
        if (sealedIt is true) _services.Navigator?.OpenHome();
        else _ = _services.Dialogs.ShowAsync(this);
    }

    private void SetSandboxSwitch(bool on)
    {
        _loading = true;
        SandboxGames = on;
        _loading = false;
    }

    partial void OnSandboxLocalNetworkChanged(bool value)
    {
        if (_loading) return;
        S.SandboxLocalNetwork = value;
        Save();
    }

    partial void OnMinimizeOnLaunchChanged(bool value)
    {
        if (_loading) return;
        S.MinimizeOnLaunch = value;
        Save();
    }

    partial void OnShowSnapshotsChanged(bool value)
    {
        if (_loading) return;
        S.ShowSnapshots = value;
        Save();
    }

    partial void OnHideFabricErrorWindowChanged(bool value)
    {
        if (_loading) return;
        S.HideFabricErrorWindow = value;
        Save();
    }

    [RelayCommand]
    private async Task BrowseJavaAsync()
    {
        var storage = _services.MainWindow?.StorageProvider;
        if (storage is null) return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a Java executable",
            AllowMultiple = false,
            FileTypeFilter = OperatingSystem.IsWindows()
                ? new[] { new FilePickerFileType("Java") { Patterns = new[] { "java.exe", "javaw.exe" } } }
                : null,
        });
        if (files.Count > 0) JavaPath = files[0].TryGetLocalPath();
    }

    [RelayCommand]
    private void ClearJavaPath() => JavaPath = null;

    // ------------------------------------------------------------ CurseForge

    [ObservableProperty] private bool _hasCurseForgeKey;
    [ObservableProperty] private string _curseForgeKeyInput = "";
    [ObservableProperty] private bool _isValidatingKey;
    [ObservableProperty] private string? _keyError;
    [ObservableProperty] private string _curseForgeKeyPreview = "";

    [RelayCommand]
    private async Task SaveCurseForgeKeyAsync()
    {
        var key = CurseForgeKeyInput.Trim();
        if (key.Length == 0)
        {
            KeyError = "Paste your key first.";
            return;
        }
        IsValidatingKey = true;
        KeyError = null;
        try
        {
            var problem = await CurseForgeClient.ValidateKeyAsync(key);
            if (problem is not null)
            {
                KeyError = problem;
                return;
            }
            _services.Settings.CurseForgeApiKey = key;
            CurseForgeKeyInput = "";
            RefreshKey();
            _services.Toasts.Success("CurseForge connected");
        }
        finally
        {
            IsValidatingKey = false;
        }
    }

    [RelayCommand]
    private void RemoveCurseForgeKey()
    {
        _services.Settings.CurseForgeApiKey = null;
        RefreshKey();
    }

    [RelayCommand]
    private void OpenCurseForgeConsole() => Platform.OpenUrl("https://console.curseforge.com/");

    private void RefreshKey()
    {
        var key = _services.Settings.CurseForgeApiKey;
        HasCurseForgeKey = key is not null;
        CurseForgeKeyPreview = key is null ? "" : key.Length <= 8 ? "••••••••" : key[..4] + "••••••••" + key[^4..];
    }

    // ------------------------------------------------------------ about

    public string Version => ModalHttp.ShownVersion;
    public string DataFolder => _services.Paths.Root;

    [RelayCommand]
    private void OpenDataFolder() => Platform.OpenFolder(_services.Paths.Root);

    /// <summary>The welcome tour again (Settings closes for it).</summary>
    [RelayCommand]
    private void ShowWelcomeTour()
    {
        Dismiss();
        (_services.Navigator as MainWindowViewModel)?.StartOnboarding();
    }

    /// <summary>Which Terms of Use these are, and when they were agreed to.</summary>
    public string TermsText => S.TermsAgreedAt is { } agreed && S.TermsVersion is { } version
        ? $"Version {version}. You agreed on {Dialogs.TermsViewModel.Day(agreed.LocalDateTime)}."
        : Dialogs.TermsViewModel.VersionText;

    /// <summary>The whole text, then back to Settings.</summary>
    [RelayCommand]
    private async Task ReadTermsAsync()
    {
        await _services.Dialogs.ShowAsync(new Dialogs.TermsViewModel(_services, asks: false));
        if (_services.Dialogs.Current is null) _ = _services.Dialogs.ShowAsync(this);
    }

    [RelayCommand]
    private void OpenLucide() => Platform.OpenUrl("https://lucide.dev");

    /// <summary>The credited works' full licence texts (THIRD-PARTY-NOTICES.txt), shown on request.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LicenseTexts))]
    private bool _showLicenseTexts;

    private string? _licenseTexts;

    public string LicenseTexts => !ShowLicenseTexts ? "" : _licenseTexts ??= ReadLicenseTexts();

    private static string ReadLicenseTexts()
    {
        using var stream = typeof(SettingsViewModel).Assembly.GetManifestResourceStream("Modal.ThirdPartyNotices.txt");
        if (stream is null) return "";
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [RelayCommand]
    private void ToggleLicenseTexts() => ShowLicenseTexts = !ShowLicenseTexts;

    [RelayCommand]
    private void OpenCreditLink(string url) => Platform.OpenUrl(url);

    /// <summary>The usage log: what's done on each screen, kept on this PC to find problems later.</summary>
    [ObservableProperty] private bool _keepUsageLog;

    partial void OnKeepUsageLogChanged(bool value)
    {
        if (_loading) return;
        S.UsageLog = value;
        Save();
        UsageLog.SetEnabled(value);
    }

    [RelayCommand]
    private void OpenUsageLog()
    {
        Directory.CreateDirectory(UsageLog.Folder);
        Platform.OpenFolder(UsageLog.Folder);
    }

    // ------------------------------------------------------------

    private void Load()
    {
        _loading = true;
        SelectedTheme = _services.Themes.Find(S.CustomThemeId) is null ? S.Theme.ToString() : null;
        SelectedLayout = S.LinesLayout ? "Lines" : "Cards";
        ReduceMotion = S.ReduceMotion;
        SeasonalEvents = S.SeasonalEvents;
        HalloweenEvent = S.HalloweenEvent;
        ChristmasEvent = S.ChristmasEvent;
        KeepUsageLog = S.UsageLog;
        GpuAcceleration = !S.SoftwareRendering;
        PersonalizedRecommendations = S.PersonalizedRecommendations;
        RecommendationBanners = S.RecommendationBanners;
        DiscoverProjectPanel = S.DiscoverProjectPanel;
        TidyProjectNames = S.TidyProjectNames;
        TrimDescriptionBadges = S.TrimDescriptionBadges;
        MemoryMb = S.MemoryMb;
        JvmArguments = S.JvmArguments;
        JavaPath = S.JavaPath;
        UseCustomResolution = S.WindowWidth is not null;
        WindowWidth = S.WindowWidth ?? 1280;
        WindowHeight = S.WindowHeight ?? 720;
        MinimizeOnLaunch = S.MinimizeOnLaunch;
        SandboxGames = S.SandboxGames;
        SandboxLocalNetwork = S.SandboxLocalNetwork;
        ShowSnapshots = S.ShowSnapshots;
        HideFabricErrorWindow = S.HideFabricErrorWindow;
        LoadDiscord();
        FilterLanguages();
        RefreshKey();
        _loading = false;
    }

    private void Save() => _services.Settings.Save();
}

/// <summary>A section in Settings' list: its title, a line about it (in Modal's spelling), and its icon.</summary>
public sealed class SettingsSection(string title, string subtitle, UI.Icons.LucideIconKind icon) : ObservableObject
{
    /// <summary>The module this tab belongs to (Modal's own have none).</summary>
    public ModuleViewModel? Module { get; init; }
    public bool IsVerified => Module?.IsVerified == true;

    public string Title { get; } = title;
    public string Subtitle => Spelling.Apply(subtitle);
    public UI.Icons.LucideIconKind Icon { get; } = icon;

    /// <summary>The language changed: the line is spelt again.</summary>
    public void Respell() => OnPropertyChanged(nameof(Subtitle));
}

/// <summary>
/// A choice in a Settings › Sync picker: an instance's id, <see cref="LauncherSettings.SyncFromAll"/> (all instances
/// combined), or null (don't sync).
/// </summary>
public sealed record SyncSourceOption(string? Id, string Name, string Detail)
{
    public override string ToString() => Name;
}

/// <summary>One thing Settings › Sync can share, with where it comes from.</summary>
public sealed partial class SyncOptionViewModel(Core.Instances.SyncItem item, string title, string description, UI.Icons.LucideIconKind icon,
    IReadOnlyList<SyncSourceOption> sources, SyncSourceOption selected, Action<SyncOptionViewModel> changed) : ObservableObject
{
    public Core.Instances.SyncItem Item { get; } = item;
    public string Title { get; } = title;
    public string Description { get; } = description;
    public UI.Icons.LucideIconKind Icon { get; } = icon;

    /// <summary>Shared as a folder (a link to the source's or the pool), not copied file by file.</summary>
    public bool IsFolder => Core.Instances.InstanceSync.IsFolder(Item);

    /// <summary>"Don't sync", every instance, and for folders "All instances (combined)".</summary>
    public IReadOnlyList<SyncSourceOption> Sources { get; } = sources;

    [ObservableProperty] private SyncSourceOption? _selectedSource = selected;

    partial void OnSelectedSourceChanged(SyncSourceOption? value)
    {
        if (value is null) return; // the list cleared its selection, not a pick
        changed(this);
    }
}

