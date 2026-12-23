using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Core.Launch;
using Modal.Core.Servers;
using Modal.Services;
using Modal.UI.Icons;

namespace Modal.ViewModels;

/// <summary>
/// One server as shown anywhere in the UI (exactly one per server, owned by <see cref="ServerStore"/>), so its state
/// and console are the same on the list and on its page, and survive leaving the page.
/// </summary>
public sealed partial class ServerViewModel : ObservableObject
{
    private const int MaxLogLines = 4000;

    private readonly AppServices _services;
    private readonly ConcurrentQueue<LogLineViewModel> _pendingLog = new();
    private Timer? _clock;
    private int _flushScheduled;
    private CancellationTokenSource? _install;

    public ServerViewModel(AppServices services, ManagedServer model)
    {
        _services = services;
        Model = model;
        Process = new ServerProcess();
        Process.Line += (text, level) => AppendLog(text, level);
        Process.StateChanged += state => Dispatcher.UIThread.Post(() => ApplyState(state));
        Process.PlayersChanged += () => Dispatcher.UIThread.Post(SyncPlayers);
        Process.EulaRequired += () => Dispatcher.UIThread.Post(() => RefreshEula());
        Process.Exited += (crashed, code) => Dispatcher.UIThread.Post(() => OnExited(crashed, code));
        RefreshEula();
    }

    public ManagedServer Model { get; }
    public ServerProcess Process { get; }
    public ServerConfig Config => Model.Config;

    // ------------------------------------------------------------ identity

    public string Name => Config.Name;
    public ServerSoftware Software => Config.Software;
    public string SoftwareName => ServerSoftwares.DisplayName(Software);
    public string GameVersion => Config.GameVersion.Length > 0 ? Config.GameVersion : "Unknown version";

    /// <summary>"Paper 1.21.11 · build 132", "Fabric 1.21.4 · loader 0.16.10", "Vanilla 1.21.4".</summary>
    public string VersionText => Config.Build is { Length: > 0 } build
        ? $"{SoftwareName} {Config.GameVersion} · {(Software is ServerSoftware.Paper or ServerSoftware.Purpur ? "build" : "loader")} {build}"
        : $"{SoftwareName} {Config.GameVersion}".Trim();

    public int Port => Model.Port;

    public string MemoryText => Formatting.Memory(Config.MemoryMb);

    /// <summary>What players type to join from this PC ("localhost", or with the port when it isn't the default).</summary>
    public string Address => Port == 25565 ? "localhost" : $"localhost:{Port}";

    // ---- its icon: the picture chosen for it, or its letter

    private Avalonia.Media.Imaging.Bitmap? _iconImage;
    private bool _iconImageLoaded;

    /// <summary>The server's own picture, or null (it shows its letter).</summary>
    public Avalonia.Media.Imaging.Bitmap? IconImage
    {
        get
        {
            if (_iconImageLoaded) return _iconImage;
            _iconImageLoaded = true;
            if (ServerIcon.PathOf(Model) is not { } path) return null;
            try
            {
                using var stream = File.OpenRead(path);
                _iconImage = Avalonia.Media.Imaging.Bitmap.DecodeToWidth(stream, 256);
            }
            catch
            {
                _iconImage = null; // damaged since: the letter stands in
            }
            return _iconImage;
        }
    }

    public bool HasIconImage => IconImage is not null;

    /// <summary>Call after the picture changed on disk.</summary>
    public void ReloadIcon()
    {
        _iconImageLoaded = false;
        _iconImage = null;
        OnPropertyChanged(nameof(IconImage));
        OnPropertyChanged(nameof(HasIconImage));
    }

    // ---- its software's icon and colour (picking the software of a new server)

    public static LucideIconKind IconFor(ServerSoftware software) => software switch
    {
        ServerSoftware.Paper => LucideIconKind.Feather,
        ServerSoftware.Purpur => LucideIconKind.Gem,
        ServerSoftware.Fabric => LucideIconKind.Paintbrush,
        ServerSoftware.Forge => LucideIconKind.Anvil,
        ServerSoftware.NeoForge => LucideIconKind.Hammer,
        _ => LucideIconKind.Box,
    };

    public static Color ColorFor(ServerSoftware software) => Color.Parse(software switch
    {
        ServerSoftware.Paper => "#3B9EFF",
        ServerSoftware.Purpur => "#A970F5",
        ServerSoftware.Fabric => "#C9A061",
        ServerSoftware.Forge => "#E8794A",
        ServerSoftware.NeoForge => "#F28C28",
        _ => "#2FBF62",
    });

    public bool HasPlugins => ServerSoftwares.HasPlugins(Software);
    public bool HasMods => ServerSoftwares.HasMods(Software);
    public bool HasAddons => HasPlugins || HasMods;
    public string AddonsTitle => HasPlugins ? "Plugins" : "Mods";

    /// <summary>Call after the config or server.properties changed.</summary>
    public void Refresh()
    {
        foreach (var name in new[]
                 {
                     nameof(Name), nameof(Software), nameof(SoftwareName), nameof(GameVersion), nameof(VersionText), nameof(Port),
                     nameof(Address), nameof(HasPlugins), nameof(HasMods),
                     nameof(HasAddons), nameof(AddonsTitle), nameof(LastStartedText), nameof(MaxPlayers), nameof(PlayerCountText),
                     nameof(IsInstalled), nameof(MemoryText),
                 })
            OnPropertyChanged(name);
        RefreshEula();
    }

    // ------------------------------------------------------------ state

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStopped), nameof(IsStarting), nameof(IsRunning), nameof(IsStopping), nameof(IsOnline),
        nameof(StateText), nameof(CanStart), nameof(IsBusy), nameof(ShowEulaBanner), nameof(UptimeText), nameof(StatusDetail), nameof(CanEditFiles))]
    private ServerState _state;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart), nameof(IsBusy), nameof(StateText), nameof(CanEditFiles))]
    private bool _isInstalling;

    [ObservableProperty] private string? _installStatus;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEulaBanner))]
    private bool _eulaAccepted;

    public bool IsStopped => State == ServerState.Stopped && !IsInstalling;
    public bool IsStarting => State == ServerState.Starting;
    public bool IsRunning => State == ServerState.Running;
    public bool IsStopping => State == ServerState.Stopping;

    /// <summary>The process is alive (starting, running or stopping).</summary>
    public bool IsOnline => State != ServerState.Stopped;

    public bool IsBusy => IsInstalling || IsStarting || IsStopping;
    public bool CanStart => State == ServerState.Stopped && !IsInstalling;

    /// <summary>Worlds and backups are only replaced while nothing has them open.</summary>
    public bool CanEditFiles => State == ServerState.Stopped && !IsInstalling;

    public bool ShowEulaBanner => !EulaAccepted && State == ServerState.Stopped;
    public bool IsInstalled => !string.IsNullOrEmpty(Config.Launch);

    public string StateText => IsInstalling ? "Installing" : State switch
    {
        ServerState.Starting => "Starting",
        ServerState.Running => "Running",
        ServerState.Stopping => "Stopping",
        _ => "Stopped",
    };

    public string UptimeText => Process.StartedAt is { } started && IsOnline
        ? Formatting.Duration(DateTimeOffset.Now - started)
        : "—";

    /// <summary>Under the state: how long it has been up, or when it last ran.</summary>
    public string StatusDetail => IsOnline ? "Up " + UptimeText : LastStartedText;

    public string LastStartedText => Config.LastStarted is { } last ? "Last started " + Formatting.Relative(last) : "Never started";

    public void RefreshEula() => EulaAccepted = Model.EulaAccepted;

    private void ApplyState(ServerState state)
    {
        State = state;
        // The uptime ticks once a second while it runs.
        if (state == ServerState.Stopped)
        {
            _clock?.Dispose();
            _clock = null;
        }
        else
        {
            _clock ??= new Timer(_ => Dispatcher.UIThread.Post(() =>
            {
                OnPropertyChanged(nameof(UptimeText));
                OnPropertyChanged(nameof(StatusDetail));
            }), null, 1000, 1000);
        }
        if (state == ServerState.Running)
        {
            OnPropertyChanged(nameof(StartupText));
            // Players already online when Modal restarts don't announce themselves; ask.
            Process.Send("list");
            ApplyDifficulty();
        }
    }

    /// <summary>
    /// Puts server.properties' difficulty into the running world when it has changed since Modal last did (the game
    /// itself only uses it for new worlds, so edits there otherwise do nothing).
    /// </summary>
    public void ApplyDifficulty()
    {
        if (!IsRunning) return;
        var wanted = ServerProperties.Load(Model.PropertiesPath).Get("difficulty")?.Trim().ToLowerInvariant();
        if (wanted is not ("peaceful" or "easy" or "normal" or "hard") || wanted == Config.AppliedDifficulty) return;
        if (!Send("difficulty " + wanted)) return;
        Config.AppliedDifficulty = wanted;
        _services.Servers.Save(this);
    }

    public string? StartupText => Process.StartupTime is { } time ? $"Started in {time}" : null;

    private void OnExited(bool crashed, int code)
    {
        if (!crashed) return;
        AppendLog($"[Modal] The server stopped unexpectedly (exit code {code}).", LogLevel.Error);
        if (Config.RestartOnCrash && EulaAccepted)
        {
            AppendLog("[Modal] Restarting in 5 seconds (Restart on crash is on).", LogLevel.Warn);
            DispatcherTimer.RunOnce(() =>
            {
                if (State == ServerState.Stopped) _ = StartAsync();
            }, TimeSpan.FromSeconds(5));
        }
        else
        {
            _services.Toasts.Error($"{Name} stopped unexpectedly", "Open its console to see why.");
        }
    }

    // ------------------------------------------------------------ players

    public ObservableCollection<string> Players { get; } = new();

    public int MaxPlayers => int.TryParse(ServerProperties.Load(Model.PropertiesPath).Get("max-players"), out var max) ? max : 20;

    public string PlayerCountText => $"{Players.Count} / {MaxPlayers}";

    private void SyncPlayers()
    {
        var now = Process.Players.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
        if (now.SequenceEqual(Players)) return;
        Players.Clear();
        foreach (var p in now) Players.Add(p);
        OnPropertyChanged(nameof(PlayerCountText));
    }

    // ------------------------------------------------------------ console

    public ObservableCollection<LogLineViewModel> Log { get; } = new();

    public void AppendLog(string text, LogLevel level = LogLevel.Info)
    {
        // Console lines arrive on the process's reader threads; the flush is scheduled from the UI thread.
        _pendingLog.Enqueue(new LogLineViewModel(text, level));
        if (Interlocked.Exchange(ref _flushScheduled, 1) == 0)
            Dispatcher.UIThread.Post(() => DispatcherTimer.RunOnce(FlushLog, TimeSpan.FromMilliseconds(60), DispatcherPriority.Background));
    }

    private void FlushLog()
    {
        Interlocked.Exchange(ref _flushScheduled, 0);
        while (_pendingLog.TryDequeue(out var line)) Log.Add(line);
        var excess = Log.Count - MaxLogLines;
        for (var i = 0; i < excess; i++) Log.RemoveAt(0);
    }

    /// <summary>Sends a console command; it shows in the console like it was typed there.</summary>
    public bool Send(string command)
    {
        command = command.Trim().TrimStart('/');
        if (command.Length == 0) return false;
        if (!Process.Send(command))
        {
            _services.Toasts.Warning("The server isn't running", "Start it to send commands.");
            return false;
        }
        AppendLog("> " + command, LogLevel.Debug);
        return true;
    }

    // ------------------------------------------------------------ lifecycle

    /// <summary>Installs the software if needed, then starts it (if the EULA is accepted).</summary>
    [RelayCommand]
    public async Task StartAsync()
    {
        if (!CanStart) return;
        if (_services.IsDemo)
        {
            AppendLog("[Modal] This is the welcome tour's Modal: servers don't start here.", LogLevel.Debug);
            _services.Toasts.Info("Servers don't start in the tour", "Make one in My servers once you're in Modal.");
            return;
        }
        if (!EulaAccepted)
        {
            _services.Toasts.Warning("Accept the EULA first", "Minecraft servers only run once Mojang's EULA is accepted.");
            return;
        }
        try
        {
            if (!IsInstalled || (!Config.Launch!.StartsWith('@') && !File.Exists(Path.Combine(Model.Directory, Config.Launch))))
                if (!await InstallAsync()) return;

            IsInstalling = true;
            InstallStatus = "Getting Java ready";
            string java;
            try
            {
                java = await _services.ServerInstaller.GetJavaAsync(Model);
            }
            finally
            {
                IsInstalling = false;
                InstallStatus = null;
            }

            AppendLog($"[Modal] Starting {VersionText} with {Formatting.Memory(Config.MemoryMb)} of memory", LogLevel.Debug);
            Process.Start(Model, java);
            Config.LastStarted = DateTimeOffset.Now;
            OnPropertyChanged(nameof(LastStartedText));
            _services.Servers.Save(this);
        }
        catch (Exception ex)
        {
            AppendLog("[Modal] Couldn't start: " + ex.Message, LogLevel.Error);
            _services.Toasts.Error($"Couldn't start {Name}", ex is HttpRequestException ? "Check your internet connection and try again." : ex.Message);
        }
    }

    /// <summary>Downloads or updates the server software. Returns whether it worked.</summary>
    public async Task<bool> InstallAsync()
    {
        if (IsInstalling || IsOnline) return false;
        var cts = _install = new CancellationTokenSource();
        IsInstalling = true;
        try
        {
            var progress = new Progress<string>(s =>
            {
                InstallStatus = s;
                AppendLog("[Modal] " + s, LogLevel.Debug);
            });
            await Task.Run(() => _services.ServerInstaller.InstallAsync(Model, progress, cts.Token));
            _services.Servers.Save(this);
            Refresh();
            AppendLog($"[Modal] {VersionText} is installed", LogLevel.Debug);
            return true;
        }
        catch (OperationCanceledException)
        {
            AppendLog(Spelling.Apply("[Modal] Installation cancelled"), LogLevel.Warn);
            return false;
        }
        catch (Exception ex)
        {
            AppendLog("[Modal] Installation failed: " + ex.Message, LogLevel.Error);
            _services.Toasts.Error($"Couldn't install {SoftwareName}", ex is HttpRequestException ? "Check your internet connection and try again." : ex.Message);
            return false;
        }
        finally
        {
            IsInstalling = false;
            InstallStatus = null;
            _install = null;
        }
    }

    [RelayCommand]
    private void CancelInstall() => _install?.Cancel();

    [RelayCommand]
    public async Task StopAsync()
    {
        if (!IsOnline || IsStopping) return;
        AppendLog("[Modal] Stopping (saving the world first)", LogLevel.Debug);
        await Process.StopAsync(TimeSpan.FromSeconds(45));
    }

    [RelayCommand]
    private async Task RestartAsync()
    {
        if (!IsOnline) return;
        await StopAsync();
        // The process has ended, but "stopped" reaches this view model through the dispatcher a moment later. Starting
        // before then is refused (it still looks like it's stopping), which left the server off with the old settings.
        for (var i = 0; i < 100 && (State != ServerState.Stopped || Process.IsAlive); i++) await Task.Delay(100);
        if (State != ServerState.Stopped)
        {
            _services.Toasts.Warning($"{Name} didn't stop", "Try again in a moment, or end it from the menu.");
            return;
        }
        await StartAsync();
    }

    [RelayCommand]
    private void Kill()
    {
        AppendLog("[Modal] Ended the server process", LogLevel.Warn);
        Process.Kill();
    }

    [RelayCommand]
    private async Task AcceptEulaAndStartAsync()
    {
        try
        {
            Model.AcceptEula();
        }
        catch (Exception ex)
        {
            _services.Toasts.Error("Couldn't save the EULA", ex.Message);
            return;
        }
        RefreshEula();
        await StartAsync();
    }

    [RelayCommand]
    private void OpenFolder() => Platform.OpenFolder(Model.Directory);

    [RelayCommand]
    private async Task CopyAddressAsync()
    {
        if (await Platform.CopyAsync(Address)) _services.Toasts.Success("Address copied", $"Join with {Address} in Multiplayer → Direct connection.");
    }

    [RelayCommand]
    private void Open() => _services.Navigator?.OpenServer(this);
}
