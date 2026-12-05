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

    public bool ShowSnapshots { get; set; }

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
    /// What each module was allowed to do when it was added (module id → permissions left on). A module that has none
    /// here was added before modules could be allowed part of what they ask: it has all of it.
    /// </summary>
    public Dictionary<string, List<string>> ModuleGrants { get; set; } = new();

    /// <summary>Modules whose sites the player agreed to (opening its Discover tab or page): until then its requests are refused.</summary>
    public List<string> ModuleNetworkAgreed { get; set; } = new();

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

    /// <summary>The redirect address Microsoft sign-in accepted last time (tried first next time).</summary>
    public string? MicrosoftRedirectUri { get; set; }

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

/// <summary>Loads and saves <see cref="LauncherSettings"/> and exposes decrypted secrets.</summary>
public sealed class SettingsStore
{
    private readonly ModalPaths _paths;

    public SettingsStore(ModalPaths paths)
    {
        _paths = paths;
        Current = Load();
    }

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
        ModalJson.WritePrivateFile(_paths.SettingsFile, Current); // holds the CurseForge key
        Changed?.Invoke(Current);
    }

    private LauncherSettings Load()
    {
        try
        {
            if (File.Exists(_paths.SettingsFile))
            {
                var settings = ModalJson.Deserialize<LauncherSettings>(File.ReadAllText(_paths.SettingsFile)) ?? new LauncherSettings();
                settings.SyncFrom ??= new();
                settings.MigrateSync();
                return settings;
            }
        }
        catch
        {
            // Corrupt settings: start fresh rather than refusing to open.
        }
        return new LauncherSettings();
    }
}
