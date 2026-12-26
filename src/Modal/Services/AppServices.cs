using Avalonia.Controls;
using Modal.Core;
using Modal.Core.Auth;
using Modal.Core.Instances;
using Modal.Core.Java;
using Modal.Core.Launch;
using Modal.Core.Loaders;
using Modal.Core.Minecraft;
using Modal.Core.Mods;
using Modal.Core.Net;
using Modal.Core.Recommendations;
using Modal.Core.Servers;
using Modal.Core.Settings;
using Modal.Core.Skins;
using Modal.Core.Worlds;
using Modal.ViewModels;

namespace Modal.Services;

/// <summary>The app's composition root: one instance of every service, created at startup.</summary>
public sealed class AppServices
{
    private AppServices()
    {
        Paths = ModalPaths.CreateDefault();
        Paths.EnsureCreated();

        Settings = new SettingsStore(Paths);
        Spelling.Use(Spelling.FromSetting(Settings.Current.Language)); // before any words are shown
        Translation.Install();
        Translation.Use(Settings.Current.Language);
        ProjectNames.Enabled = Settings.Current.TidyProjectNames;
        DescriptionBadges.Enabled = Settings.Current.TrimDescriptionBadges;
        Themes = new Core.Settings.CustomThemeStore(Paths);
        Downloader.DefaultParallelism = Math.Clamp(Settings.Current.ConcurrentDownloads, 2, 64);

        Manifest = new VersionManifestService(Paths);
        Versions = new VersionRepository(Paths, Manifest);
        Java = new JavaRuntimeService(Paths);
        Loaders = new ILoaderProvider[]
        {
            FabricLikeProvider.Fabric(),
            ForgeProvider.Forge(),
            ForgeProvider.NeoForge(),
            FabricLikeProvider.Quilt(),
        };
        Launcher = new GameLauncher(Paths, Versions, Java, Loaders);
        Instances = new InstanceManager(Paths);

        // Every sign-in uses Modal's own app.
        Auth = new MicrosoftAuthService(() => MicrosoftClientIds.BuiltIn);
        Accounts = new AccountStore(Paths, Auth);
        Skins = new SkinLibrary(Paths);
        SkinService = new SkinService(Accounts);
        WearRules = new WearRuleStore(Paths);
        Wear = new WearSwitcher(this);

        Modrinth = new ModrinthClient();
        CurseForge = new CurseForgeClient(() => Settings.CurseForgeApiKey);
        Downloader.CurseForgeApiKey = () => Settings.CurseForgeApiKey;
        ModInstaller = new ModInstaller(new IModProvider[] { Modrinth, CurseForge });
        ModUpdates = new ModUpdates(Modrinth, CurseForge);
        Modgrade = new Core.Security.ModgradeList(Paths);
        Core.Security.MalwareGuard.List = Modgrade;

        Toasts = new ToastService();
        Dialogs = new DialogService();
        Loading = new LoadingIndicator();
        Lightbox = new LightboxViewModel();
        Images = new ImageCache(Path.Combine(Paths.Cache, "images"));
        Images.CompressExistingInBackground(); // pictures cached before compression existed (once, after start-up)
        LiveCounts = new LiveCounts();
        Taste = new TasteService(Paths, Settings);
        RecommendationPool = new CandidatePool(Modrinth, Paths.Cache);
        InstanceStore = new InstanceStore(this);
        Categories = new InstanceCategoryStore(this);
        Modpacks = new ModpackService(this);
        Prism = new PrismImports(this);
        _ = Task.Run(Instances.ClearUnfinished); // what an import left half done when Modal closed
        Sessions = new GameSessionManager(this);
        Sync = new SyncService(this);
        Presence = new DiscordPresence(this);
        VersionPicker = new InstanceVersionService(this);
        LoaderSwitch = new LoaderSwitchService(this);
        ServerManager = new ServerManager(Paths);
        ServerInstaller = new ServerInstaller(Paths, Manifest, Versions, Java);
        Servers = new ServerStore(this);
        Banners = new WorldBannerStore(Paths);
        ScreenshotCategories = new ScreenshotCategories(Paths);
        ModChanges = new ModChanges(this);
        SharedMods = new SharedMods(this);
        Modules = new ModuleHost(this);
    }

    /// <summary>
    /// The welcome tour's working Modal: the player's own settings, themes and skins (so a theme picked there is the
    /// real one), and the same caches and clients; but accounts (none: it's shown signed out), instances (with
    /// screenshots), servers and what recommendations learn live in a folder of its own, seeded with samples and
    /// deleted afterwards, and it never starts the game or a server.
    /// </summary>
    private AppServices(AppServices real, ModalPaths sandbox)
    {
        IsDemo = true;
        Paths = sandbox;
        Paths.EnsureCreated();

        Settings = real.Settings;
        Themes = real.Themes;
        Manifest = real.Manifest;
        Versions = real.Versions;
        Java = real.Java;
        Loaders = real.Loaders;
        Launcher = real.Launcher;
        Auth = real.Auth;
        // Accounts of its own, in the sandbox (so none): the demo shows Modal as it is before signing in, whoever's
        // signed in for real. The tour's own sign-in step uses the real accounts.
        Accounts = new AccountStore(Paths, Auth);
        Skins = real.Skins;
        SkinService = new SkinService(Accounts);
        Modrinth = real.Modrinth;
        CurseForge = real.CurseForge;
        ModInstaller = real.ModInstaller;
        ModUpdates = real.ModUpdates;
        Modgrade = real.Modgrade;
        Images = real.Images;
        LiveCounts = real.LiveCounts;
        RecommendationPool = real.RecommendationPool;
        MainWindow = real.MainWindow;

        Instances = new InstanceManager(Paths);
        WearRules = new WearRuleStore(Paths);
        Wear = new WearSwitcher(this);
        Toasts = new ToastService();
        Dialogs = new DialogService();
        Loading = new LoadingIndicator();
        Lightbox = new LightboxViewModel();
        Taste = new TasteService(Paths, Settings);
        InstanceStore = new InstanceStore(this);
        Categories = new InstanceCategoryStore(this);
        Modpacks = new ModpackService(this);
        Prism = new PrismImports(this);
        Sessions = new GameSessionManager(this);
        Sync = new SyncService(this);
        Presence = real.Presence; // the tour's pretend games don't show on Discord (only real ones call it)
        VersionPicker = new InstanceVersionService(this);
        LoaderSwitch = new LoaderSwitchService(this);
        ServerManager = new ServerManager(Paths);
        ServerInstaller = new ServerInstaller(Paths, Manifest, Versions, Java);
        Servers = new ServerStore(this);
        Banners = new WorldBannerStore(Paths);
        ScreenshotCategories = new ScreenshotCategories(Paths);
        ModChanges = new ModChanges(this);
        SharedMods = new SharedMods(this); // (it sends and looks up nothing here)
        Modules = real.Modules; // the tour's pretend games don't reach modules (only real ones call them)
    }

    /// <summary>The welcome tour's working copy (see the constructor above): Play and server Start do nothing real.</summary>
    public bool IsDemo { get; }

    /// <summary>A working copy of Modal for the welcome tour, in a fresh folder with sample instances and screenshots.</summary>
    public static AppServices CreateDemo(AppServices real)
    {
        var root = Path.Combine(Path.GetTempPath(), "modal-tour-" + Environment.ProcessId);
        try
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
        catch
        {
            root += "-" + Guid.NewGuid().ToString("N")[..6]; // a folder left locked by an earlier run
        }
        var paths = new ModalPaths(root);
        paths.EnsureCreated();
        DemoData.SeedInstances(paths);
        var demo = new AppServices(real, paths);
        DemoData.DrawScreenshotsInBackground(demo.InstanceStore.All.Select(i => i.Model).ToList());
        return demo;
    }

    /// <summary>The working copy's folder goes (in the background; anything still in use is left for the next time).</summary>
    public void DeleteDemoFiles()
    {
        if (!IsDemo) return;
        var root = Paths.Root;
        _ = Task.Run(() =>
        {
            try { Directory.Delete(root, recursive: true); }
            catch { /* in use or already gone */ }
        });
    }

    public static AppServices Current { get; private set; } = null!;

    /// <summary>The player's own themes (Settings › Themes).</summary>
    public Core.Settings.CustomThemeStore Themes { get; }

    public static AppServices Initialize() => Current = new AppServices();

    public ModalPaths Paths { get; }
    public SettingsStore Settings { get; }
    public VersionManifestService Manifest { get; }
    public VersionRepository Versions { get; }
    public JavaRuntimeService Java { get; }
    public IReadOnlyList<ILoaderProvider> Loaders { get; }
    public GameLauncher Launcher { get; }

    /// <summary>Modgrade's malware list, kept on this PC and checked before every start.</summary>
    public Core.Security.ModgradeList Modgrade { get; }
    public InstanceManager Instances { get; }
    public MicrosoftAuthService Auth { get; }
    public AccountStore Accounts { get; }
    public SkinLibrary Skins { get; }
    public SkinService SkinService { get; }

    /// <summary>"Wear if" rules: a skin or cape put on at Play when its conditions hold.</summary>
    public WearRuleStore WearRules { get; }

    /// <summary>Applies those rules at Play, and switches back after.</summary>
    public WearSwitcher Wear { get; }

    /// <summary>What Discord shows while you play (Settings › Discord).</summary>
    public DiscordPresence Presence { get; }

    /// <summary>An instance's versions, picked beside Play (switching, downloading a pack's, migrating).</summary>
    public InstanceVersionService VersionPicker { get; }

    /// <summary>Moves instances to another mod loader.</summary>
    public LoaderSwitchService LoaderSwitch { get; }

    public ModrinthClient Modrinth { get; }
    public CurseForgeClient CurseForge { get; }
    public ModInstaller ModInstaller { get; }
    public ModUpdates ModUpdates { get; }
    public ToastService Toasts { get; }
    public DialogService Dialogs { get; }
    public LoadingIndicator Loading { get; }

    /// <summary>The full-window image viewer (project galleries).</summary>
    public LightboxViewModel Lightbox { get; }
    public ImageCache Images { get; }

    /// <summary>Projects' live download and follower counts (search listings lag behind).</summary>
    public LiveCounts LiveCounts { get; }

    /// <summary>What the recommendations learn about the player (kept on this PC).</summary>
    public TasteService Taste { get; }

    /// <summary>The public Modrinth listings recommendations are picked from.</summary>
    public CandidatePool RecommendationPool { get; }

    public InstanceStore InstanceStore { get; }

    /// <summary>The Instances page's categories, and which instance is in which.</summary>
    public InstanceCategoryStore Categories { get; }

    /// <summary>Installs modpacks as new instances.</summary>
    public ModpackService Modpacks { get; }

    /// <summary>Copies instances over from Prism Launcher.</summary>
    public PrismImports Prism { get; }
    public GameSessionManager Sessions { get; }

    /// <summary>Settings › Sync: what instances share with the one picked.</summary>
    public SyncService Sync { get; }

    /// <summary>Changes a whole list of an instance's mods in one go.</summary>
    public ModChanges ModChanges { get; }

    /// <summary>Playing with the same mods as a friend.</summary>
    public SharedMods SharedMods { get; }

    /// <summary>Settings › Modules: the modules added, running in their sandboxes.</summary>
    public ModuleHost Modules { get; }

    /// <summary>Minecraft servers run from this PC.</summary>
    public ServerManager ServerManager { get; }
    public ServerInstaller ServerInstaller { get; }
    public ServerStore Servers { get; }

    /// <summary>Pictures set as worlds' banners.</summary>
    public WorldBannerStore Banners { get; }

    /// <summary>The Screenshots page's categories, and which screenshot is in which.</summary>
    public ScreenshotCategories ScreenshotCategories { get; }

    /// <summary>Set once the main window exists (used for clipboard, pickers and minimize-on-launch).</summary>
    public Window? MainWindow { get; set; }

    /// <summary>Set by the main window's view model.</summary>
    public INavigator? Navigator { get; set; }

    public ILoaderProvider Loader(LoaderType type) => Loaders.First(l => l.Type == type);

    public LaunchDefaults LaunchDefaults => LaunchDefaultsFor(null);

    /// <summary>The defaults for starting <paramref name="instance"/>: its own sandbox choice, when it has one.</summary>
    public LaunchDefaults LaunchDefaultsFor(Modal.Core.Instances.Instance? instance)
    {
        {
            var s = Settings.Current;
            var sandbox = instance?.Config.Sandbox ?? s.SandboxGames;
            return new LaunchDefaults
            {
                MemoryMb = s.MemoryMb,
                JvmArguments = s.JvmArguments,
                JavaPath = s.JavaPath,
                WindowWidth = s.WindowWidth,
                WindowHeight = s.WindowHeight,
                ClientId = s.ClientId,
                Sandbox = sandbox,
                SandboxHelper = sandbox ? Modal.Core.Launch.GameSandbox.FindHelper() : null,
                SandboxLocalNetwork = s.SandboxLocalNetwork,
                Linux = s.Linux,
                SandboxSharedFolders = sandbox && instance is not null ? Sync.SandboxSharedFolders(instance) : Array.Empty<string>(),
            };
        }
    }
}
