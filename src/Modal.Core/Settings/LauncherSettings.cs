using Modal.Core.Security;
using Modal.Core.Util;

namespace Modal.Core.Settings;

public enum ThemePreference
{
    Dark,
    Light,
    System,
}

public sealed class LauncherSettings
{
    public ThemePreference Theme { get; set; } = ThemePreference.Dark;

    /// <summary>The player's own theme in use (see CustomThemeStore), or null for the built-in one picked by <see cref="Theme"/>.</summary>
    public string? CustomThemeId { get; set; }

    /// <summary>Turns off page transitions and other decorative motion.</summary>
    public bool ReduceMotion { get; set; }

    /// <summary>Hidden features unlocked with their code (Settings › Game › Hidden features), by name ("pack-check").</summary>
    public List<string> UnlockedFeatures { get; set; } = new();

    /// <summary>One-time notices already shown ("minecraft2shell"), so each appears once.</summary>
    public List<string> SeenNotices { get; set; } = new();

    /// <summary>The version the sidebar's "Modal updated" card is up for, or null when it's been put away.</summary>
    public string? UpdatedTo { get; set; }

    /// <summary>How many times Modal has been restarted since it was updated to <see cref="UpdatedTo"/>.</summary>
    public int UpdatedRestarts { get; set; }

    /// <summary>Lines layout: panels are plain areas divided by thin lines, instead of cards.</summary>
    public bool LinesLayout { get; set; } = true;

    /// <summary>Where an instance's Add content button goes: "Modrinth", "CurseForge" or "File" (its menu picks).</summary>
    public string AddContentFrom { get; set; } = "Modrinth";

    /// <summary>Projects' names without the loaders they're for or an abbreviation of themselves ("Sodium (Fabric)").</summary>
    public bool TidyProjectNames { get; set; } = true;

    /// <summary>The project panel leaves out a description's opening row of linked badges (the full page keeps them).</summary>
    public bool TrimDescriptionBadges { get; set; } = true;

    /// <summary>The English Modal is written in: "en-US" or "en-GB" (Settings › Languages); null: as this PC's language suggests.</summary>
    public string? Language { get; set; }

    /// <summary>What Discord shows your friends while you play (Settings › Discord). Off until turned on.</summary>
    public DiscordPresenceSettings Discord { get; set; } = new();

    /// <summary>
    /// Draw with the CPU instead of the GPU. Saves about 80 MB of memory, but a 1080p frame then takes ~45 ms to
    /// draw while scrolling, which looks choppy (worse on high-refresh screens). Takes effect after a restart.
    /// Replaces the old opt-in "GpuAcceleration" setting, so everyone starts on the GPU.
    /// </summary>
    public bool SoftwareRendering { get; set; }

    /// <summary>
    /// How big Modal's interface is drawn (1 = 100%). Null picks a size for the screen, so large monitors
    /// don't get a tiny window. Ctrl + scroll changes it too.
    /// </summary>
    public double? UiScale { get; set; }

    public int MemoryMb { get; set; } = RecommendedMemoryMb();
    public string? JvmArguments { get; set; }
    public string? JavaPath { get; set; }
    public int? WindowWidth { get; set; }
    public int? WindowHeight { get; set; }

    /// <summary>Minimize Modal while the game runs and restore it when the game closes.</summary>
    public bool MinimizeOnLaunch { get; set; }

    /// <summary>Settings › Linux: how games are started there. An instance can have its own (InstanceConfig.Linux).</summary>
    public Linux.LinuxOptions Linux { get; set; } = new();

    /// <summary>Run the game in an OS sandbox (Modal.Core.Launch.GameSandbox). Off unless turned on.</summary>
    public bool SandboxGames { get; set; }

    /// <summary>
    /// Sandboxed games may reach other devices on the local network and accept connections (LAN worlds, servers on
    /// the network). Off: the internet and this computer only, plus a network server Modal itself is told to join.
    /// Windows only; elsewhere the sandbox shares the network.
    /// </summary>
    public bool SandboxLocalNetwork { get; set; }

    /// <summary>The welcome tour (how Modal works, then signing in) has been seen; it shows once, on the first start.</summary>
    public bool OnboardingDone { get; set; }

    /// <summary>The version of Modal the Terms of Use were last agreed to in: another one asks again (<see cref="Legal.Terms"/>).</summary>
    public string? TermsAgreedIn { get; set; }

    /// <summary>Which version of the Terms that was, to say what changed since; and when.</summary>
    public string? TermsVersion { get; set; }
    public DateTimeOffset? TermsAgreedAt { get; set; }

    public bool ShowSnapshots { get; set; }

    /// <summary>
    /// When Fabric stops the game with a problem Modal recognises, close Fabric's own error window before it opens:
    /// Modal's explanation (with its fix) is shown instead, so the same problem isn't reported twice. Problems Modal
    /// doesn't recognise still get Fabric's window.
    /// </summary>
    public bool HideFabricErrorWindow { get; set; } = true;

    /// <summary>
    /// Let "Recommended for you" learn from what the player installs, opens and searches. What it learns stays in a
    /// file on this PC; off, recommendations follow popularity and the player's versions only.
    /// </summary>
    public bool PersonalizedRecommendations { get; set; } = true;

    /// <summary>
    /// Show the recommended projects' banner pictures. They're fetched for the cards on screen, so Modrinth's
    /// image server can tell which projects were shown; off, cards use the project's icon colours instead.
    /// </summary>
    public bool RecommendationBanners { get; set; } = true;

    /// <summary>Whether Discover's filter panel is open.</summary>
    public bool DiscoverFiltersOpen { get; set; } = true;

    /// <summary>The filter panel's width, as last dragged.</summary>
    public double DiscoverFiltersWidth { get; set; } = 272;

    /// <summary>The left sidebar's width, as last dragged by its edge.</summary>
    public double SidebarWidth { get; set; } = 236;

    /// <summary>The sidebar's pages in the order they were dragged into (by key); empty: the default order.</summary>
    public List<string> NavOrder { get; set; } = new();

    /// <summary>
    /// The Instances page's categories, in the order they're shown. Each instance names its own
    /// (<see cref="Instances.InstanceConfig.Category"/>); one naming a category that's gone is shown on its own.
    /// </summary>
    public List<InstanceCategory> InstanceCategories { get; set; } = new();

    /// <summary>
    /// The Instances page's order, as the player arranged it: categories ("c:" and its id) and instances in none ("i:"
    /// and the instance's folder name), mixed. Empty until something is first moved; anything not in it (an instance
    /// just made) shows first.
    /// </summary>
    public List<string> InstanceOrder { get; set; } = new();

    /// <summary>The skin editor's one-time "how to move around" hint was dismissed.</summary>
    public bool SkinEditorHintSeen { get; set; }

    /// <summary>The tallest tower in Signal Tower, the game Discover shows while there's no internet.</summary>
    public int OfflineGameBest { get; set; }

    /// <summary>Signal Tower plays its sounds (muted from the game's corner).</summary>
    public bool OfflineGameSound { get; set; } = true;

    /// <summary>The best score in Haunted Hollow, the offline game on Halloween.</summary>
    public int HalloweenGameBest { get; set; }

    /// <summary>Modal dresses up for times of the year (Settings → Appearance → Seasonal events).</summary>
    public bool SeasonalEvents { get; set; } = true;

    /// <summary>Halloween (31 October), one of the seasonal events; only counts while those are on.</summary>
    public bool HalloweenEvent { get; set; } = true;

    /// <summary>Christmas (20 to 26 December), another of them.</summary>
    public bool ChristmasEvent { get; set; } = true;

    /// <summary>
    /// Settings › Sync, per item: a Modal.Core.Instances.SyncItem name → the id of the instance it comes from, or
    /// <see cref="SyncFromAll"/> (folders only) for a pool every instance shares. An item not here isn't synced.
    /// </summary>
    public Dictionary<string, string> SyncFrom { get; set; } = new();

    /// <summary>In <see cref="SyncFrom"/>: shared by every instance at once (worlds made in one show up in all).</summary>
    public const string SyncFromAll = "all";

    /// <summary>Before per-item sync: the one instance everything synced with. Only read once, into <see cref="SyncFrom"/>.</summary>
    [Obsolete("Use SyncFrom; kept so older settings files still load.")]
    public string? SyncSourceId { get; set; }

    /// <summary>Before per-item sync: what was synced with <see cref="SyncSourceId"/>. Only read once, into <see cref="SyncFrom"/>.</summary>
    [Obsolete("Use SyncFrom; kept so older settings files still load.")]
    public List<string> SyncItems { get; set; } = new();

    /// <summary>The old one-source sync moved into <see cref="SyncFrom"/> (each item from that source), then cleared.</summary>
    public void MigrateSync()
    {
#pragma warning disable CS0618
        if (SyncSourceId is { Length: > 0 } source)
        {
            foreach (var item in SyncItems.Where(i => !string.IsNullOrWhiteSpace(i)))
                SyncFrom.TryAdd(item, source);
        }
        SyncSourceId = null;
        SyncItems = new();
#pragma warning restore CS0618
    }

    /// <summary>Modules that are on (Settings › Modules), by id; one added and allowed starts on.</summary>
    public List<string> EnabledModules { get; set; } = new();

    /// <summary>Modules' options as changed in Settings › Modules: module id → option key → value.</summary>
    public Dictionary<string, Dictionary<string, string>> ModuleOptions { get; set; } = new();

    /// <summary>
    /// What each module is allowed to do (module id → permissions turned on). A module that has none here only gets what
    /// never needs a warning.
    /// </summary>
    public Dictionary<string, List<string>> ModuleGrants { get; set; } = new();

    /// <summary>The instances a module may see, where the player chose some (module id → instance ids). One that isn't here sees them all.</summary>
    public Dictionary<string, List<string>> ModuleInstances { get; set; } = new();

    /// <summary>Modules whose own site is asked once a day for a newer version (turned on by the player), and when it last was.</summary>
    public Dictionary<string, DateTimeOffset> ModuleUpdateChecks { get; set; } = new();

    /// <summary>Modules whose sites the player agreed to (opening its Discover tab or page): until then its requests are refused.</summary>
    public List<string> ModuleNetworkAgreed { get; set; } = new();

    /// <summary>Modules' parts the player hid from a place in Modal's screens: "module-id slot".</summary>
    public List<string> ModuleHiddenSlots { get; set; } = new();

    /// <summary>Modules the player had put Modal's own parts back for (Settings › Modules): what they change or remove doesn't count.</summary>
    public List<string> ModuleComponentsOff { get; set; } = new();

    /// <summary>Every module is paused (Settings › Modules): kept as they are, none running.</summary>
    public bool ModulesPaused { get; set; }

    /// <summary>Modules can be loaded straight from a folder while they're written (Settings › Modules).</summary>
    public bool ModuleDeveloperMode { get; set; }

    /// <summary>The folders loaded in developer mode, loaded again at start while it's on.</summary>
    public List<string> ModuleFolders { get; set; } = new();

    /// <summary>Keep a log of what's done on each screen (logs/usage), to find problems by reading it later.</summary>
    public bool UsageLog { get; set; }

    /// <summary>Projects open in a panel beside Discover's results (off: as a full page).</summary>
    public bool DiscoverProjectPanel { get; set; } = true;

    /// <summary>That panel's width, as last dragged.</summary>
    public double DiscoverPanelWidth { get; set; } = 460;

    /// <summary>Encrypted with the current user's credentials (DPAPI) on Windows.</summary>
    public string? CurseForgeApiKeyProtected { get; set; }

    /// <summary>Random id for this installation, sent to the game as ${clientid}.</summary>
    public string ClientId { get; set; } = Guid.NewGuid().ToString("N");

    public int ConcurrentDownloads { get; set; } = 16;

    public static int RecommendedMemoryMb()
    {
        var total = OsInfo.TotalMemoryMb;
        // Half the machine, clamped to 2–6 GB, rounded to 512 MB.
        var mb = Math.Clamp(total / 2, 2048, 6144);
        return mb / 512 * 512;
    }
}

/// <summary>A category on the Instances page: a name the player gave it, and whether it's open.</summary>
public sealed class InstanceCategory
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Name { get; set; } = "";
    public bool IsOpen { get; set; } = true;

    /// <summary>Its instances' order (their folder names), as the player arranged them; ones not in it show first.</summary>
    public List<string> Order { get; set; } = new();
}

/// <summary>Loads and saves <see cref="LauncherSettings"/> and exposes decrypted secrets.</summary>
public sealed class SettingsStore
{
    private readonly ModalPaths _paths;

    public SettingsStore(ModalPaths paths)
    {
        _paths = paths;
        Current = Load();
        if (ModalJson.IsUnread(paths.SettingsFile)) _began = ModalJson.Deserialize<LauncherSettings>(ModalJson.Serialize(Current));
    }

    /// <summary>The defaults Modal began with because the settings couldn't be read; null when they were.</summary>
    private LauncherSettings? _began;

    public LauncherSettings Current { get; private set; }

    public event Action<LauncherSettings>? Changed;

    public string? CurseForgeApiKey
    {
        get => SecretProtector.Unprotect(Current.CurseForgeApiKeyProtected);
        set
        {
            Current.CurseForgeApiKeyProtected = string.IsNullOrWhiteSpace(value) ? null : SecretProtector.Protect(value.Trim());
            Save();
        }
    }

    public void Save()
    {
        if (_began is not null) TakeUnread(_began);
        ModalJson.WritePrivateFile(_paths.SettingsFile, Current); // holds the CurseForge key
        Changed?.Invoke(Current);
    }

    /// <summary>
    /// The settings couldn't be read as Modal started (another program held them), so it began with defaults: what's in
    /// the file now comes in, except what was changed since.
    /// </summary>
    private void TakeUnread(LauncherSettings began)
    {
        var saved = Load();
        if (ModalJson.IsUnread(_paths.SettingsFile)) return; // still held: ModalJson keeps it aside, or doesn't save
        _began = null;
        foreach (var property in typeof(LauncherSettings).GetProperties().Where(p => p is { CanRead: true, CanWrite: true }))
            if (ModalJson.Serialize(property.GetValue(Current)) == ModalJson.Serialize(property.GetValue(began)))
                property.SetValue(Current, property.GetValue(saved));
    }

    private LauncherSettings Load()
    {
        try
        {
            // Damaged settings are copied aside before anything is saved over them, and a value this Modal can't read
            // (a newer Modal's) only puts that one back to its default
            if (ModalJson.ReadKept<LauncherSettings>(_paths.SettingsFile) is { } settings)
            {
                settings.SyncFrom ??= new();
                settings.MigrateSync();
                return settings;
            }
        }
        catch
        {
            // Unreadable settings: start fresh rather than refusing to open.
        }
        return new LauncherSettings();
    }
}
