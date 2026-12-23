using System.Diagnostics;
using System.Text;
using Modal.Core.Instances;
using Modal.Core.Java;
using Modal.Core.Loaders;
using Modal.Core.Minecraft;
using Modal.Core.Net;
using Modal.Core.Util;

namespace Modal.Core.Launch;

/// <summary>The player identity passed to the game.</summary>
public sealed record LaunchAccount(string Username, string Uuid, string AccessToken, string Xuid, string UserType = "msa");

/// <summary>Launcher-wide defaults, overridable per instance.</summary>
public sealed class LaunchDefaults
{
    public int MemoryMb { get; init; } = 4096;
    public string? JvmArguments { get; init; }
    public string? JavaPath { get; init; }
    public int? WindowWidth { get; init; }
    public int? WindowHeight { get; init; }

    /// <summary>A stable, random id for this installation, passed as <c>${clientid}</c>.</summary>
    public string ClientId { get; init; } = "";

    /// <summary>Settings › Game › Sandbox the game is on: the game starts only through <see cref="SandboxHelper"/>.</summary>
    public bool Sandbox { get; init; }

    /// <summary>The sandbox helper to start the game through (<see cref="GameSandbox"/>); null when this copy of Modal lacks it.</summary>
    public string? SandboxHelper { get; init; }

    /// <summary>Sandboxed games may reach the local network and accept connections (otherwise the internet and this computer).</summary>
    public bool SandboxLocalNetwork { get; init; }

    /// <summary>Folders the instance shares with others (Settings › Sync), which its sandboxed game may change too.</summary>
    public IReadOnlyList<string> SandboxSharedFolders { get; init; } = Array.Empty<string>();

    /// <summary>Settings › Linux, or the instance's own; only read there.</summary>
    public Linux.LinuxOptions Linux { get; init; } = new();
}

/// <summary>Everything needed to start the game, produced by <see cref="GameLauncher.PrepareAsync"/>.</summary>
public sealed class PreparedGame
{
    public required Instance Instance { get; init; }
    public required ResolvedVersion Version { get; init; }
    public required JavaRuntime Java { get; init; }
    public required IReadOnlyList<string> Classpath { get; init; }
    public required string NativesDirectory { get; init; }
    public string? LoggingConfigPath { get; init; }

    /// <summary>Every library of the game, by name, with the ones only unpacked from.</summary>
    public IReadOnlyList<string> LibraryNames { get; init; } = Array.Empty<string>();

    /// <summary>Mojang's patched FreeType, used in place of the one the version lists (<see cref="FreeTypePatch"/>).</summary>
    public string? FreeTypeLibrary { get; init; }
}

public sealed class GameLauncher
{
    private readonly ModalPaths _paths;
    private readonly VersionRepository _versions;
    private readonly GameFiles _files;
    private readonly JavaRuntimeService _java;
    private readonly IReadOnlyDictionary<LoaderType, ILoaderProvider> _loaders;

    public GameLauncher(ModalPaths paths, VersionRepository versions, JavaRuntimeService java,
        IEnumerable<ILoaderProvider> loaders)
    {
        _paths = paths;
        _versions = versions;
        _java = java;
        _files = new GameFiles(paths);
        _loaders = loaders.ToDictionary(l => l.Type);
    }

    public GameFiles Files => _files;

    /// <summary>The Mac this is, or null (tests give a made-up one).</summary>
    internal Mac.MacHost? MacHost { get; set; } = Mac.MacHost.Current;

    /// <summary>Downloads and installs everything the instance needs. Safe to call before every launch.</summary>
    public async Task<PreparedGame> PrepareAsync(Instance instance, LaunchDefaults defaults,
        IProgress<LaunchProgress>? progress, Action<string>? log, CancellationToken ct)
    {
        var config = instance.Config;
        Directory.CreateDirectory(instance.GameDirectory);

        // 1. Vanilla version + its Java
        progress?.Report(new LaunchProgress("Checking Minecraft " + config.GameVersion));
        var vanilla = await _versions.EnsureVanillaAsync(config.GameVersion, ct);

        JavaRuntime? java = null;
        async Task<JavaRuntime> GetJavaAsync(VersionInfo forVersion, CancellationToken token)
        {
            if (java is not null) return java;
            var custom = config.JavaPath ?? defaults.JavaPath;
            if (!string.IsNullOrWhiteSpace(custom))
            {
                if (!File.Exists(custom)) throw new FileNotFoundException($"The custom Java path doesn't exist: {custom}");
                if (MacHost is { } mac && Mac.MacLaunch.ProblemOfJava(mac, custom, forVersion) is { } wrong) throw new PlatformNotSupportedException(wrong);
                return java = new JavaRuntime(custom, JavaRuntimeService.DetectMajorVersion(custom), "Custom");
            }

            var component = forVersion.JavaVersion?.Component ?? JavaRuntimeService.LegacyComponent;
            var major = forVersion.JavaVersion?.MajorVersion ?? 8;
            var javaProgress = new Progress<DownloadProgress>(p =>
                progress?.Report(new LaunchProgress($"Downloading Java {major}", p.Fraction, FormatFiles(p))));
            progress?.Report(new LaunchProgress($"Checking Java {major}"));
            return java = await _java.EnsureRuntimeAsync(component, major, javaProgress, token, intel: MacHost is not null && Mac.MacLaunch.NeedsIntel(forVersion));
        }

        // 2. Client jar
        progress?.Report(new LaunchProgress("Downloading game"));
        await _files.EnsureClientJarAsync(vanilla, ct);

        // 3. Mod loader
        var versionId = config.GameVersion;
        if (config.Loader != LoaderType.Vanilla)
        {
            if (config.InstalledVersionId is { } installed && _versions.IsInstalled(installed))
            {
                versionId = installed;
            }
            else
            {
                if (string.IsNullOrEmpty(config.LoaderVersion))
                    throw new InvalidOperationException($"No {LoaderInfo.DisplayName(config.Loader)} version is selected for this instance.");

                var provider = _loaders[config.Loader];
                var context = new LoaderInstallContext
                {
                    Paths = _paths,
                    Versions = _versions,
                    Files = _files,
                    EnsureClientJar = token => _files.EnsureClientJarAsync(vanilla, token),
                    GetJava = async token => (await GetJavaAsync(vanilla, token)).ExecutablePath,
                    Progress = progress,
                    Log = log,
                };
                versionId = await provider.InstallAsync(config.GameVersion, config.LoaderVersion, context, ct);
                config.InstalledVersionId = versionId;
            }
        }

        // 4. Resolve the full version
        var resolved = await _versions.ResolveAsync(versionId, ct);
        var runtime = await GetJavaAsync(resolved.Merged, ct);

        // 5. Libraries
        var libraries = _files.ResolveLibraries(resolved.Merged);
        if (OperatingSystem.IsLinux() && System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64)
        {
            if (Arm64Libraries.ProblemOf(libraries) is { } problem) throw new PlatformNotSupportedException(problem);
            libraries = await Arm64Libraries.WithChecksumsAsync(Arm64Libraries.Swap(libraries, _files.LibraryPath), ct);
        }
        var libProgress = new Progress<DownloadProgress>(p =>
            progress?.Report(new LaunchProgress("Downloading libraries", p.Fraction, FormatFiles(p))));
        await Downloader.DownloadAsync(GameFiles.LibraryDownloads(libraries), libProgress, ct);

        var missing = libraries.FirstOrDefault(l => !l.IsNatives && !File.Exists(l.Path));
        if (missing is not null)
            throw new FileNotFoundException($"A required library is missing: {missing.Name}. Try repairing the instance.");

        var nativesDir = Path.Combine(_paths.Natives, resolved.Id);
        GameFiles.ExtractNatives(libraries, nativesDir);

        // The FreeType font exploit: every game that loads FreeType gets Mojang's patched build (FreeTypePatch).
        string? freeType = null;
        if (FreeTypePatch.ShippedVersion(libraries) is { } shipped)
        {
            if (shipped == FreeTypePatch.Version)
            {
                log?.Invoke($"FreeType: lwjgl-freetype {shipped} (Mojang's patched build)");
            }
            else
            {
                try
                {
                    freeType = await FreeTypePatch.EnsureAsync(_files, _paths.Natives, runtime.ExecutablePath, ct);
                    log?.Invoke(freeType is not null
                        ? $"FreeType: this version lists lwjgl-freetype {shipped}; using Mojang's patched {FreeTypePatch.Version} instead ({freeType})"
                        : $"FreeType: this version lists lwjgl-freetype {shipped}, and Mojang has no patched build for this system. Only join servers you trust.");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log?.Invoke($"FreeType: couldn't get Mojang's patched {FreeTypePatch.Version} ({ex.Message}). This start uses lwjgl-freetype {shipped}: only join servers you trust.");
                }
            }
        }

        // 6. Assets
        var assetProgress = new Progress<DownloadProgress>(p =>
            progress?.Report(new LaunchProgress("Downloading assets", p.Fraction, FormatFiles(p))));
        await _files.DownloadAssetsAsync(resolved.Merged, instance.GameDirectory, assetProgress, ct);

        // 7. Logging config and the game jar
        var logging = await _files.EnsureLoggingConfigAsync(resolved.Merged, ct);
        var gameJar = _files.EnsureVersionJar(resolved.Id, resolved.BaseId);

        var classpath = libraries.Where(l => !l.IsNatives).Select(l => l.Path).ToList();
        classpath.Add(gameJar);

        progress?.Report(new LaunchProgress("Ready", 1));
        return new PreparedGame
        {
            Instance = instance,
            Version = resolved,
            Java = runtime,
            Classpath = classpath,
            NativesDirectory = nativesDir,
            LoggingConfigPath = logging,
            FreeTypeLibrary = freeType,
            LibraryNames = libraries.Select(l => l.Name).ToList(),
        };
    }

    /// <summary>Builds the full Java command line (without the executable).</summary>
    /// <param name="joinServer">A server address ("host" or "host:port") to join right after the game starts.</param>
    /// <param name="joinWorld">A singleplayer world (its folder name) to open right after the game starts.</param>
    public List<string> BuildArguments(PreparedGame game, LaunchAccount account, LaunchDefaults defaults, string? joinServer = null,
        string? joinWorld = null)
        => BuildArguments(game, account, defaults, joinServer, joinWorld, null, out _);

    /// <param name="mainClassAt">Where the main class is in the list: JVM options before it, the game's after.</param>
    private List<string> BuildArguments(PreparedGame game, LaunchAccount account, LaunchDefaults defaults, string? joinServer,
        string? joinWorld, Linux.LinuxLaunch? linux, out int mainClassAt)
    {
        var config = game.Instance.Config;
        var version = game.Version.Merged;
        var width = config.WindowWidth ?? defaults.WindowWidth;
        var height = config.WindowHeight ?? defaults.WindowHeight;
        var features = new LaunchFeatures { HasCustomResolution = width is > 0 && height is > 0 };

        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["auth_player_name"] = account.Username,
            ["version_name"] = game.Version.Id,
            ["game_directory"] = game.Instance.GameDirectory,
            ["assets_root"] = _paths.Assets,
            ["game_assets"] = _files.VirtualAssetsDirectory(version),
            ["assets_index_name"] = version.AssetIndex?.Id ?? version.Assets ?? "legacy",
            ["auth_uuid"] = account.Uuid.Replace("-", ""),
            ["auth_access_token"] = account.AccessToken,
            ["auth_session"] = $"token:{account.AccessToken}:{account.Uuid.Replace("-", "")}",
            ["auth_xuid"] = account.Xuid,
            ["clientid"] = defaults.ClientId,
            ["user_type"] = account.UserType,
            ["user_properties"] = "{}",
            ["version_type"] = version.Type ?? "release",
            ["natives_directory"] = game.NativesDirectory,
            ["launcher_name"] = "Modal",
            ["launcher_version"] = ModalHttp.LauncherVersion,
            ["classpath"] = string.Join(OsInfo.ClasspathSeparator, game.Classpath),
            ["classpath_separator"] = OsInfo.ClasspathSeparator,
            ["library_directory"] = _paths.Libraries,
            ["resolution_width"] = (width ?? 854).ToString(),
            ["resolution_height"] = (height ?? 480).ToString(),
        };

        string Substitute(string arg)
        {
            var sb = new StringBuilder(arg.Length);
            var i = 0;
            while (i < arg.Length)
            {
                var start = arg.IndexOf("${", i, StringComparison.Ordinal);
                if (start < 0) { sb.Append(arg, i, arg.Length - i); break; }
                var end = arg.IndexOf('}', start);
                if (end < 0) { sb.Append(arg, i, arg.Length - i); break; }
                sb.Append(arg, i, start - i);
                var key = arg[(start + 2)..end];
                sb.Append(values.TryGetValue(key, out var v) ? v : arg[start..(end + 1)]);
                i = end + 1;
            }
            return sb.ToString();
        }

        IEnumerable<string> Expand(IEnumerable<ArgumentEntry>? entries) =>
            (entries ?? Enumerable.Empty<ArgumentEntry>())
                .Where(e => RuleEvaluator.IsAllowed(e.Rules, features))
                .SelectMany(e => e.Values)
                .Select(Substitute);

        var args = new List<string>();

        // JVM: memory and the same G1 tuning the official launcher uses, then user arguments.
        var memory = Math.Max(512, config.MemoryMb ?? defaults.MemoryMb);
        args.Add($"-Xmx{memory}M");
        args.Add($"-Xms{Math.Min(memory, 512)}M");
        args.AddRange(new[]
        {
            "-XX:+UnlockExperimentalVMOptions", "-XX:+UseG1GC", "-XX:G1NewSizePercent=20",
            "-XX:G1ReservePercent=20", "-XX:MaxGCPauseMillis=50", "-XX:G1HeapRegionSize=32M",
            "-Dlog4j2.formatMsgNoLookups=true",
        });
        args.AddRange(SplitArguments(config.JvmArguments ?? defaults.JvmArguments));

        if (version.Arguments?.Jvm is { Count: > 0 } jvm)
        {
            args.AddRange(Expand(jvm));
        }
        else
        {
            // Versions from before 1.13 don't describe their JVM arguments.
            if (OsInfo.MojangName == "windows")
                args.Add("-XX:HeapDumpPath=MojangTricksIntelDriversForPerformance_javaw.exe_minecraft.exe.heapdump");
            args.Add(Substitute("-Djava.library.path=${natives_directory}"));
            args.Add(Substitute("-Dminecraft.launcher.brand=${launcher_name}"));
            args.Add(Substitute("-Dminecraft.launcher.version=${launcher_version}"));
            args.Add("-cp");
            args.Add(values["classpath"]);
        }

        if (game.LoggingConfigPath is not null && version.Logging?.Client?.Argument is { } logArg)
            args.Add(logArg.Replace("${path}", game.LoggingConfigPath));

        if (linux is not null) args.AddRange(linux.JvmArguments);
        if (MacHost is not null) Mac.MacLaunch.Complete(args, version, "Minecraft " + config.GameVersion, Mac.MacLaunch.IconOf(_paths, version));

        // Last of the JVM settings, so nothing before it (an instance's own Java arguments) can point FreeType back.
        if (game.FreeTypeLibrary is { } freeType)
            args.Add($"-D{FreeTypePatch.LibraryProperty}={freeType}");

        mainClassAt = args.Count;
        args.Add(version.MainClass ?? throw new InvalidDataException("The version file has no main class."));

        // Game arguments
        if (version.Arguments?.Game is { Count: > 0 } gameArgs)
        {
            args.AddRange(Expand(gameArgs));
        }
        if (!string.IsNullOrWhiteSpace(version.MinecraftArguments))
        {
            args.AddRange(version.MinecraftArguments.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Substitute));
            if (features.HasCustomResolution)
            {
                args.AddRange(new[] { "--width", values["resolution_width"], "--height", values["resolution_height"] });
            }
        }

        if (!string.IsNullOrWhiteSpace(joinServer))
            args.AddRange(JoinServerArguments(version, joinServer.Trim()));
        else if (!string.IsNullOrWhiteSpace(joinWorld) && SupportsQuickPlayWorld(version))
            args.AddRange(new[] { "--quickPlaySingleplayer", joinWorld });

        return args;
    }

    /// <summary>
    /// Whether the version can open a world straight away (Quick Play, 1.20+). Older versions start at the title
    /// screen and the world is picked from Singleplayer.
    /// </summary>
    public static bool SupportsQuickPlayWorld(VersionInfo version) =>
        version.Arguments?.Game?.Any(e => e.Values.Contains("--quickPlaySingleplayer")) == true;

    /// <summary>
    /// 1.20+ understands Quick Play (<c>--quickPlayMultiplayer host:port</c>); older versions take
    /// <c>--server host --port port</c>. Quick Play support shows up as an argument in the version file.
    /// </summary>
    private static IEnumerable<string> JoinServerArguments(VersionInfo version, string address)
    {
        var supportsQuickPlay = version.Arguments?.Game?.Any(e => e.Values.Contains("--quickPlayMultiplayer")) == true;
        if (supportsQuickPlay) return new[] { "--quickPlayMultiplayer", address };

        var colon = address.LastIndexOf(':');
        return colon > 0 && int.TryParse(address[(colon + 1)..], out var port)
            ? new[] { "--server", address[..colon], "--port", port.ToString() }
            : new[] { "--server", address, "--port", "25565" };
    }

    /// <summary>
    /// How the game is started on Linux (its graphics card, window system and so on); null elsewhere. Throws when the
    /// command it's set to start through isn't there.
    /// </summary>
    private Linux.LinuxLaunch? PlanLinux(PreparedGame game, LaunchDefaults defaults)
    {
        if (!OperatingSystem.IsLinux()) return null;
        var plan = Linux.LinuxLaunch.Plan(Linux.LinuxHost.Current, game.Instance.Config.Linux ?? defaults.Linux,
            new Linux.LinuxGame(game.LibraryNames, defaults.Sandbox, game.Instance.Config.JvmArguments ?? defaults.JvmArguments, _paths.Root));
        const string temporary = "-Djava.io.tmpdir=";
        if (plan.JvmArguments.FirstOrDefault(a => a.StartsWith(temporary, StringComparison.Ordinal)) is { } folder)
            Directory.CreateDirectory(folder[temporary.Length..]);
        return plan;
    }

    /// <summary>What starts <paramref name="program"/>: itself, or the player's command with it at the end.</summary>
    private static ProcessStartInfo StartInfo(string program, Linux.LinuxLaunch? linux)
    {
        if (linux is not { Wrapper.Count: > 0 }) return new ProcessStartInfo(program);
        var psi = new ProcessStartInfo(linux.Wrapper[0]);
        foreach (var argument in linux.Wrapper.Skip(1)) psi.ArgumentList.Add(argument);
        psi.ArgumentList.Add(program);
        return psi;
    }

    private static void ApplyEnvironment(ProcessStartInfo psi, Linux.LinuxLaunch? linux)
    {
        psi.Environment.Remove("_JAVA_OPTIONS");
        psi.Environment.Remove("JAVA_TOOL_OPTIONS");
        if (linux is null) return;
        foreach (var (name, value) in linux.Environment)
        {
            if (value is null) psi.Environment.Remove(name);
            else psi.Environment[name] = value;
        }
    }

    /// <summary>What was done for Linux goes in the log, and GameMode hears of the game.</summary>
    private static void AfterStart(GameSession session, Linux.LinuxLaunch? linux)
    {
        if (linux is null) return;
        foreach (var note in linux.Notes) session.Note(note);
        if (linux.GameMode)
            _ = Linux.GameMode.StartForAsync(session.ProcessId).ContinueWith(t => session.Note(t.IsCompletedSuccessfully ? t.Result : "GameMode: couldn't be turned on"), TaskScheduler.Default);
    }

    public GameSession Start(PreparedGame game, LaunchAccount account, LaunchDefaults defaults, string? joinServer = null,
        string? joinWorld = null)
    {
        var linux = PlanLinux(game, defaults);
        if (defaults.Sandbox)
        {
            // Never quietly without it: the player counts on the sandbox, and without it the game gets the real token.
            var helper = defaults.SandboxHelper ?? throw new InvalidOperationException(
                "The game sandbox is on, but its helper (" + (OperatingSystem.IsWindows() ? "modal-sandbox.exe" : "modal-sandbox")
                + ") is missing from Modal's folder, so the game didn't start. Reinstall Modal (your antivirus may have removed it), "
                + "or turn the sandbox off in Settings › Game (or in this instance's settings).");
            return StartSandboxed(helper, game, account, defaults, joinServer, joinWorld, linux);
        }

        var args = BuildArguments(game, account, defaults, joinServer, joinWorld, linux, out _);

        var psi = StartInfo(game.Java.ExecutablePath, linux);
        psi.WorkingDirectory = game.Instance.GameDirectory;
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.StandardOutputEncoding = Encoding.UTF8;
        psi.StandardErrorEncoding = Encoding.UTF8;
        ApplyEnvironment(psi, linux);

        // Windows limits command lines to 32k characters; Java 9+ can read arguments from a file instead. The file
        // holds the account's access token, so only this user can read it and it's gone once the game has closed.
        DeleteArgFiles(_paths.Cache);
        string? argFile = null;
        var length = args.Sum(a => a.Length + 3);
        if (length > 30000 && game.Java.MajorVersion is 0 or >= 9)
        {
            argFile = Path.Combine(_paths.Cache, "launch-" + Guid.NewGuid().ToString("N") + ".args");
            Util.ModalJson.WritePrivateText(argFile, string.Join(Environment.NewLine, args.Select(QuoteForArgFile)));
            psi.ArgumentList.Add("@" + argFile);
        }
        else
        {
            foreach (var a in args) psi.ArgumentList.Add(a);
        }

        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        if (argFile is not null) process.Exited += (_, _) => TryDelete(argFile);
        var session = new GameSession(game.Instance, process, account.AccessToken);
        try
        {
            session.Start();
        }
        catch
        {
            if (argFile is not null) TryDelete(argFile);
            throw;
        }
        AfterStart(session, linux);
        return session;
    }

    /// <summary>
    /// Starts the game through <c>modal-sandbox</c> (<see cref="GameSandbox"/>), which runs Java in an OS sandbox: the
    /// game can change only its instance folder and its own home folder, and only reads what it needs to run. The
    /// launch goes to the helper on its standard input, so the access token isn't on any command line; the game
    /// itself gets a stand-in token (the helper signs it in to servers with the real one).
    /// </summary>
    private GameSession StartSandboxed(string helper, PreparedGame game, LaunchAccount account, LaunchDefaults defaults,
        string? joinServer, string? joinWorld, Linux.LinuxLaunch? linux)
    {
        var placeholder = "modal-token-" + Guid.NewGuid().ToString("N");
        var args = BuildArguments(game, account with { AccessToken = placeholder }, defaults, joinServer, joinWorld,
            linux, out var mainClassAt);

        // The sandbox sets the classpath, native library path and logging config itself, at paths it has opened up.
        var logArgument = game.LoggingConfigPath is not null ? game.Version.Merged.Logging?.Client?.Argument : null;
        var expandedLogArgument = logArgument?.Replace("${path}", game.LoggingConfigPath);
        // Native libraries unpacked as the game starts (JNA, LWJGL, Netty) go where Mojang points them, the natives
        // folder, which the game can only read in the sandbox: they, and Java's temporary files, go to a folder in the
        // sandbox's home instead. (On Linux the sandbox points them at its own /tmp.)
        var home = GameSandbox.HomeDirectory(_paths, game.Instance);
        GameSandbox.DeleteOldSharedHome(_paths);
        // Made (and repaired, whatever the game left there) by the helper, as the game's TEMP: creating it here would
        // fail on a file a mod put in its place, before the helper could put it right.
        var temp = Path.Combine(home, "tmp");
        string[] unpackTo = { "-Djna.tmpdir=", "-Dorg.lwjgl.system.SharedLibraryExtractPath=", "-Dio.netty.native.workdir=" };
        var jvm = new List<string>();
        for (var i = 0; i < mainClassAt; i++)
        {
            var a = args[i];
            if (a is "-cp" or "-classpath" or "--class-path") { i++; continue; }
            if (a.StartsWith("-Djava.library.path=", StringComparison.Ordinal)) continue;
            if (expandedLogArgument is not null && a == expandedLogArgument) continue;
            if (!OperatingSystem.IsLinux())
            {
                if (unpackTo.FirstOrDefault(p => a.StartsWith(p, StringComparison.Ordinal)) is { } property) a = property + temp;
                if (a.StartsWith("-Djava.io.tmpdir=", StringComparison.Ordinal)) continue;
            }
            jvm.Add(a);
        }
        if (!OperatingSystem.IsLinux()) jvm.Insert(0, "-Djava.io.tmpdir=" + temp);

        // The game caches skins in its assets folder, which every instance shares: it gets a view of it with a skins
        // folder of its own (the rest are links to Modal's, which it can read), so one instance's mods can't leave
        // crafted pictures for another's game to load.
        var assets = GameSandbox.AssetsView(_paths, game.Instance);
        var readOnly = new List<string> { _paths.Libraries, _paths.Versions, _paths.Assets };
        if (game.FreeTypeLibrary is { } freeType) readOnly.Add(freeType);
        if (linux is not null) readOnly.AddRange(linux.ReadOnly);
        var gameArgs = args.Skip(mainClassAt + 1)
            .Select(a => string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(_paths.Assets),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) ? assets : a)
            .ToList();

        // Other devices on the local network only when the player allows it. (Servers joined from Modal are public
        // ones from Discover.)
        var localNetwork = defaults.SandboxLocalNetwork;
        var launch = new GameSandbox.Launch
        {
            JavaHome = GameSandbox.JavaHome(game.Java.ExecutablePath) ?? throw new InvalidOperationException(
                $"The sandbox can only run a Java that sits in a Java installation's bin folder, and {game.Java.ExecutablePath} doesn't. "
                + "Pick the java file inside a Java installation's bin folder, or let Modal choose Java."),
            Classpath = game.Classpath.ToList(),
            Natives = game.NativesDirectory,
            Assets = assets,
            Instance = game.Instance.GameDirectory,
            Home = home,
            LauncherFiles = GameSandbox.LauncherFilesDirectory(_paths),
            LoggingConfig = logArgument is null ? null : game.LoggingConfigPath,
            LoggingArgument = logArgument,
            ReadOnly = readOnly,
            ReadWrite = defaults.SandboxSharedFolders.ToList(),
            JvmArgs = jvm,
            MainClass = args[mainClassAt],
            GameArgs = gameArgs,
            TokenPlaceholder = placeholder,
            AccountUuid = account.Uuid,
            AccessToken = account.AccessToken,
            ErrorTag = GameSandbox.NewErrorTag(),
            ContainerName = GameSandbox.ContainerName(game.Instance),
            AllowLocalNetwork = localNetwork,
            // The helper passes on only the variables it knows; these the player or their settings asked for.
            Environment = linux?.Environment.Where(v => v.Value is not null).ToDictionary(v => v.Key, v => v.Value!) ?? new(),
            Blocked = new List<string> { _paths.AccountsFile, _paths.SettingsFile },
            SoftBlocked = new List<string> { _paths.Root },
        };
        Directory.CreateDirectory(game.Instance.GameDirectory);

        var psi = StartInfo(helper, linux);
        // Not the instance folder: the game can write there, and Windows looks for missing DLLs in the working
        // folder last.
        psi.WorkingDirectory = AppContext.BaseDirectory;
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.RedirectStandardInput = true;
        psi.StandardInputEncoding = new UTF8Encoding(false);
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.StandardOutputEncoding = Encoding.UTF8;
        psi.StandardErrorEncoding = Encoding.UTF8;
        ApplySandboxDisplay(psi, linux);

        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var session = new GameSession(game.Instance, process, account.AccessToken, GameSandbox.Serialize(launch), launch.ErrorTag);
        session.Start();
        AfterStart(session, linux);
        return session;
    }

    /// <summary>
    /// The helper itself only gets what decides the sandbox's shape: whether the game is shown the X server or the
    /// Wayland desktop. The rest is for the game alone (a library preloaded into it has no business in the helper).
    /// </summary>
    private static void ApplySandboxDisplay(ProcessStartInfo psi, Linux.LinuxLaunch? linux)
    {
        psi.Environment.Remove("_JAVA_OPTIONS");
        psi.Environment.Remove("JAVA_TOOL_OPTIONS");
        if (linux?.Environment.TryGetValue("DISPLAY", out var display) == true && display is null) psi.Environment.Remove("DISPLAY");
    }

    /// <summary>
    /// Argument files left behind (by a Modal that crashed or closed before its game, or an older Modal that kept
    /// them). Java reads its file as it starts, so one a few minutes old is no longer needed; a newer one may be
    /// another game's that's still starting.
    /// </summary>
    private static void DeleteArgFiles(string folder)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(folder, "launch-*.args"))
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > TimeSpan.FromMinutes(2)) TryDelete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { /* in use by a running game, or already gone */ }
    }

    public static IEnumerable<string> SplitArguments(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) yield break;
        var current = new StringBuilder();
        var inQuotes = false;
        foreach (var c in text)
        {
            if (c == '"') { inQuotes = !inQuotes; continue; }
            if (char.IsWhiteSpace(c) && !inQuotes)
            {
                if (current.Length > 0) { yield return current.ToString(); current.Clear(); }
                continue;
            }
            current.Append(c);
        }
        if (current.Length > 0) yield return current.ToString();
    }

    private static string QuoteForArgFile(string arg)
        => "\"" + arg.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    private static string FormatFiles(DownloadProgress p)
        => p.TotalFiles == 0 ? "Up to date" : $"{p.CompletedFiles} of {p.TotalFiles} files";
}
