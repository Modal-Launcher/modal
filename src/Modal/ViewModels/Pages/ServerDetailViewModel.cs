using System.Collections.ObjectModel;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Controls.Scenes;
using Modal.Core.Servers;
using Modal.Services;
using Modal.UI.Icons;
using Modal.ViewModels.Dialogs;
using Modal.ViewModels.Files;

namespace Modal.ViewModels.Pages;

public sealed record ServerTab(string Title, LucideIconKind Icon);

/// <summary>A one-click console command; commands ending in "…" are put in the input to finish instead of sent.</summary>
public sealed record QuickCommand(string Text)
{
    public bool NeedsInput => Text.EndsWith('…');
}

public enum PropertyKind
{
    Text,
    Number,
    Toggle,
    Choice,
}

/// <summary>One server.properties setting, with a friendly name where Modal knows it.</summary>
public sealed partial class PropertyRowViewModel : ObservableObject
{
    private readonly Action _changed;

    public PropertyRowViewModel(string key, string label, string? description, PropertyKind kind, string value, IReadOnlyList<string>? choices, Action changed)
    {
        Key = key;
        Label = label;
        Description = description;
        Kind = kind;
        Choices = choices ?? Array.Empty<string>();
        _changed = changed;
        _value = value;
        _isOn = value.Equals("true", StringComparison.OrdinalIgnoreCase);
    }

    public string Key { get; }
    public string Label { get; }
    public string? Description { get; }
    public PropertyKind Kind { get; }
    public IReadOnlyList<string> Choices { get; }
    public bool IsToggle => Kind == PropertyKind.Toggle;
    public bool IsChoice => Kind == PropertyKind.Choice;
    public bool IsTextLike => Kind is PropertyKind.Text or PropertyKind.Number;
    public bool HasDescription => Description is not null;

    /// <summary>The raw key, shown under friendly names so people who know server.properties find their way.</summary>
    public bool ShowKey => Label != Key;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Choice))]
    private string _value;

    [ObservableProperty] private bool _isOn;
    [ObservableProperty] private string? _error;

    /// <summary>Changed here and not saved yet: only these are written, so the rest of the file is left alone.</summary>
    public bool IsChanged { get; set; }

    /// <summary>
    /// The drop-down's pick. Every row has a (hidden) drop-down, and one whose list lacks the value clears it; going
    /// through here, only rows that are choices take its answer (it used to blank numbers and text when saved).
    /// </summary>
    public string? Choice
    {
        get => IsChoice ? Value : null;
        set
        {
            if (IsChoice && value is not null) Value = value;
        }
    }

    partial void OnValueChanged(string value)
    {
        value ??= "";
        IsChanged = true;
        if (Kind == PropertyKind.Number && value.Length > 0 && !long.TryParse(value, out _))
        {
            Error = "Numbers only";
            return;
        }
        Error = null;
        _changed();
    }

    partial void OnIsOnChanged(bool value) => Value = value ? "true" : "false";

    public sealed record Group(string Title, LucideIconKind Icon, IReadOnlyList<PropertyRowViewModel> Rows);
}

public sealed partial class ServerListEntryViewModel(ServerDetailViewModel owner, ServerPlayerEntry entry) : ObservableObject
{
    public string Name => entry.Name;
    public string? Detail => entry.Detail;
    public bool HasDetail => !string.IsNullOrEmpty(entry.Detail);
    public string Initial => entry.Name.Length > 0 ? entry.Name[..1].ToUpperInvariant() : "?";

    [RelayCommand]
    private Task RemoveAsync() => owner.RemoveFromListAsync(entry);
}

public sealed partial class OnlinePlayerViewModel(ServerDetailViewModel owner, string name) : ObservableObject
{
    public string Name => name;
    public string Initial => name.Length > 0 ? name[..1].ToUpperInvariant() : "?";

    [RelayCommand]
    private void Op() => owner.Run($"op {name}");

    [RelayCommand]
    private void Kick() => owner.Run($"kick {name}");

    [RelayCommand]
    private Task BanAsync() => owner.BanAsync(name);

    [RelayCommand]
    private void Creative() => owner.Run($"gamemode creative {name}");

    [RelayCommand]
    private void Survival() => owner.Run($"gamemode survival {name}");
}

public sealed partial class WorldRowViewModel(ServerDetailViewModel owner, ServerWorld world) : ObservableObject
{
    public ServerWorld World => world;
    public string Name => world.Name;
    public bool IsMain => world.IsMain;
    public bool CanMakeMain => !world.IsMain && world.Dimension is null;
    public LucideIconKind Icon => world.Dimension switch { "Nether" => LucideIconKind.Flame, "The End" => LucideIconKind.Orbit, _ => LucideIconKind.Earth };
    public string Details => string.Join("  ·  ", new[] { world.Dimension, Formatting.Bytes(world.Size), "Changed " + Formatting.Relative(world.Modified) }
        .Where(s => !string.IsNullOrEmpty(s)));

    [RelayCommand]
    private void MakeMain() => owner.UseWorld(this);

    [RelayCommand]
    private void Reveal() => Platform.OpenFolder(world.Path);

    [RelayCommand]
    private Task DeleteAsync() => owner.DeleteWorldAsync(this);
}

public sealed partial class AddonRowViewModel : ObservableObject
{
    private readonly ServerDetailViewModel _owner;
    private bool _reverting;

    public AddonRowViewModel(ServerDetailViewModel owner, ServerAddon addon)
    {
        _owner = owner;
        Addon = addon;
        _isEnabled = addon.Enabled;
    }

    public ServerAddon Addon { get; private set; }
    public string Name => Addon.Name;
    public string Details => Formatting.Bytes(Addon.Size) + "  ·  " + Path.GetFileName(Addon.Path);

    [ObservableProperty] private bool _isEnabled;

    partial void OnIsEnabledChanged(bool value)
    {
        if (_reverting) return;
        try
        {
            Addon = Addon with { Path = ServerData.SetAddonEnabled(Addon, value), Enabled = value };
            OnPropertyChanged(nameof(Details));
            _owner.AddonsChanged();
        }
        catch (Exception ex)
        {
            _reverting = true;
            IsEnabled = !value;
            _reverting = false;
            _owner.Toast("Couldn't change it", _owner.Server.IsOnline ? "Stop the server first." : ex.Message);
        }
    }

    [RelayCommand]
    private Task DeleteAsync() => _owner.DeleteAddonAsync(this);

    [RelayCommand]
    private void Reveal() => Platform.RevealFile(Addon.Path);
}

public sealed partial class BackupRowViewModel(ServerDetailViewModel owner, ServerBackup backup) : ObservableObject
{
    public ServerBackup Backup => backup;
    public string Name => backup.Name;
    public string Details => $"{Formatting.Bytes(backup.Size)}  ·  {Formatting.Relative(backup.Created)}";
    public string FullDate => Formatting.FullDate(backup.Created);

    [RelayCommand]
    private Task RestoreAsync() => owner.RestoreBackupAsync(this);

    [RelayCommand]
    private void Reveal() => Platform.RevealFile(backup.Path);

    [RelayCommand]
    private Task DeleteAsync() => owner.DeleteBackupAsync(this);
}

/// <summary>
/// One server's page: a header with its state and Start/Stop, the EULA banner while it isn't accepted, and tabs for
/// everything a server owner does (console, properties, players, worlds, plugins or mods, backups, files, settings).
/// </summary>
public sealed partial class ServerDetailViewModel : PageViewModel
{
    private readonly AppServices _services;
    private CancellationTokenSource? _pendingProperties;
    private CancellationTokenSource? _pendingSettings;
    private bool _loadingSettings;
    private readonly List<string> _history = new();
    private bool _recentQueued;

    public ServerDetailViewModel(AppServices services, ServerViewModel server)
    {
        _services = services;
        Server = server;
        Tabs = new[]
        {
            new ServerTab("Overview", LucideIconKind.LayoutDashboard),
            new ServerTab("Console", LucideIconKind.SquareTerminal),
            new ServerTab("Properties", LucideIconKind.SlidersHorizontal),
            new ServerTab("Players", LucideIconKind.Users),
            new ServerTab("Worlds", LucideIconKind.Earth),
            new ServerTab(server.HasPlugins ? "Plugins" : "Mods", server.HasPlugins ? LucideIconKind.Plug : LucideIconKind.Puzzle),
            new ServerTab("Backups", LucideIconKind.Archive),
            new ServerTab("Files", LucideIconKind.Folder),
            new ServerTab("Settings", LucideIconKind.Settings),
        }.Where(t => server.HasAddons || t.Title is not ("Plugins" or "Mods")).ToList();
        _selectedTab = Tabs[0];
        Files = new FileBrowserViewModel(services, server.Model.Directory, server.Name,
            readOnlyReason: () => server.CanEditFiles ? null : "Stop the server to change its files: it reads them as it starts, and writes some of them while it runs.",
            hide: name => name == ManagedServer.ConfigFileName);
        // Weakly: the server and its lists outlive this page (see Weak)
        Weak.OnCollectionChanged(server.Players, this, static (me, _) => me.SyncOnline());
        Weak.OnPropertyChanged(server, this, static (me, e) => me.OnServerChanged(e.PropertyName));
        Weak.OnCollectionChanged(server.Log, this, static (me, _) => me.OnLogChanged());
        LoadSettings();
        SyncOnline();
    }

    public ServerViewModel Server { get; }

    private void OnServerChanged(string? property)
    {
        if (property == nameof(ServerViewModel.CanEditFiles)) Files.NotifyStateChanged();
        if (property != nameof(ServerViewModel.State)) return;
        // Starting creates the world and stopping frees the files: show what changed.
        if (Server.State == ServerState.Stopped || IsOverview) Reload();
        // Once up, the server has written the settings it is using (edits made outside Modal included).
        else if (Server.State == ServerState.Running && IsProperties && _pendingProperties is null) LoadProperties();
        OnPropertyChanged(nameof(PropertiesNote));
        OnPropertyChanged(nameof(ListIconText));
    }

    /// <summary>The overview's console preview follows the output (once per batch of lines, not per line).</summary>
    private void OnLogChanged()
    {
        if (!IsOverview || _recentQueued) return;
        _recentQueued = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            _recentQueued = false;
            OnPropertyChanged(nameof(RecentLog));
        }, Avalonia.Threading.DispatcherPriority.Background);
    }

    // ------------------------------------------------------------ tabs

    public IReadOnlyList<ServerTab> Tabs { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOverview), nameof(IsConsole), nameof(IsProperties), nameof(IsPlayers), nameof(IsWorlds),
        nameof(IsAddons), nameof(IsBackups), nameof(IsFiles), nameof(IsSettings))]
    private ServerTab _selectedTab;

    public bool IsOverview => SelectedTab.Title == "Overview";
    public bool IsConsole => SelectedTab.Title == "Console";
    public bool IsProperties => SelectedTab.Title == "Properties";
    public bool IsPlayers => SelectedTab.Title == "Players";
    public bool IsWorlds => SelectedTab.Title == "Worlds";
    public bool IsAddons => SelectedTab.Title is "Plugins" or "Mods";
    public bool IsBackups => SelectedTab.Title == "Backups";
    public bool IsFiles => SelectedTab.Title == "Files";
    public bool IsSettings => SelectedTab.Title == "Settings";

    partial void OnSelectedTabChanged(ServerTab value)
    {
        WarmUp();
        Reload();
    }

    [RelayCommand]
    private void ShowTab(string title)
    {
        if (Tabs.FirstOrDefault(t => t.Title == title) is { } tab) SelectedTab = tab;
    }

    public override void OnNavigatedTo()
    {
        Server.Refresh();
        Reload();
    }

    /// <summary>Re-reads what the current tab shows from the server's folder.</summary>
    [RelayCommand]
    private void Reload()
    {
        try
        {
            if (IsOverview) LoadOverview();
            else if (IsProperties) LoadProperties();
            else if (IsPlayers) LoadList();
            else if (IsWorlds) LoadWorlds();
            else if (IsAddons) LoadAddons();
            else if (IsBackups) LoadBackups();
            else if (IsFiles && Files.IsBrowsing) Files.Refresh();
            else if (IsSettings) _ = LoadVersionsAsync();
        }
        catch (Exception ex)
        {
            _services.Toasts.Error("Couldn't read the server's folder", ex.Message);
        }
    }

    [RelayCommand]
    private void Back()
    {
        FlushProperties();
        FlushSettings();
        _services.Navigator?.OpenServers();
    }

    public override bool HasUnsavedChanges => Files.Editor is { IsDirty: true } && _services.Servers.All.Contains(Server);

    public override Task<bool> DiscardChangesAsync() => Files.CloseEditorAsync();

    public override void SaveNow()
    {
        FlushProperties();
        FlushSettings();
    }

    internal void Toast(string title, string message) => _services.Toasts.Error(title, message);

    [RelayCommand]
    private void OpenEula() => Platform.OpenUrl("https://www.minecraft.net/eula");

    /// <summary>Sends a command (from a button); says so if the server isn't running.</summary>
    internal void Run(string command) => Server.Send(command);

    // ------------------------------------------------------------ overview

    [ObservableProperty] private string _worldText = "—";
    [ObservableProperty] private string _lanAddress = "";
    [ObservableProperty] private string _motd = "";

    public bool HasLanAddress => LanAddress.Length > 0;

    /// <summary>The newest console lines, for the overview.</summary>
    public IEnumerable<LogLineViewModel> RecentLog => Server.Log.Skip(Math.Max(0, Server.Log.Count - 9));

    partial void OnLanAddressChanged(string value) => OnPropertyChanged(nameof(HasLanAddress));

    private void LoadOverview()
    {
        var properties = ServerProperties.Load(Server.Model.PropertiesPath);
        Motd = StripFormatting(properties.Get("motd") ?? "A Minecraft Server");
        var main = ServerData.Worlds(Server.Model).FirstOrDefault(w => w.IsMain);
        WorldText = main is null ? "Not created yet" : $"{main.Name} · {Formatting.Bytes(main.Size)}";
        LanAddress = LocalNetworkAddress() is { } ip ? (Server.Port == 25565 ? ip : $"{ip}:{Server.Port}") : "";
        OnPropertyChanged(nameof(RecentLog));
    }

    private static string StripFormatting(string motd)
        => System.Text.RegularExpressions.Regex.Replace(motd.Replace("\\n", " "), "[§&][0-9a-fk-or]", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>This PC's address on the home network, for friends on the same Wi-Fi.</summary>
    private static string? LocalNetworkAddress()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
                .Where(n => !n.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase) && !n.Description.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase))
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Select(a => a.Address)
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !System.Net.IPAddress.IsLoopback(a))
                .Select(a => a.ToString())
                .FirstOrDefault(a => a.StartsWith("192.168.") || a.StartsWith("10.") || a.StartsWith("172."));
        }
        catch
        {
            return null;
        }
    }

    [RelayCommand]
    private async Task CopyLanAddressAsync()
    {
        if (HasLanAddress && await Platform.CopyAsync(LanAddress))
            _services.Toasts.Success("Address copied", "Friends on the same network join with it in Multiplayer → Direct connection.");
    }

    // ------------------------------------------------------------ console

    public IReadOnlyList<QuickCommand> QuickCommands { get; } = new[]
    {
        "list", "save-all", "time set day", "weather clear", "say …", "op …", "gamemode …", "tp …",
    }.Select(t => new QuickCommand(t)).ToList();

    [ObservableProperty] private string _command = "";

    /// <summary>Bumped when the input should take focus (a quick command that needs finishing).</summary>
    [ObservableProperty] private int _focusInput;

    private int _historyIndex = -1;

    [RelayCommand]
    private void SendCommand()
    {
        var text = Command.Trim();
        if (text.Length == 0) return;
        if (!Server.Send(text)) return;
        _history.Remove(text);
        _history.Add(text);
        _historyIndex = -1;
        Command = "";
    }

    [RelayCommand]
    private void Quick(QuickCommand quick)
    {
        if (quick.NeedsInput)
        {
            Command = quick.Text.TrimEnd('…') + "";
            if (!Command.EndsWith(' ')) Command += " ";
            FocusInput++;
            return;
        }
        Server.Send(quick.Text);
    }

    /// <summary>Up and Down in the input walk through earlier commands.</summary>
    public void History(int direction)
    {
        if (_history.Count == 0) return;
        _historyIndex = _historyIndex < 0
            ? (direction < 0 ? _history.Count - 1 : -1)
            : _historyIndex + direction;
        if (_historyIndex < 0 || _historyIndex >= _history.Count)
        {
            _historyIndex = -1;
            Command = "";
            return;
        }
        Command = _history[_historyIndex];
    }

    [RelayCommand]
    private async Task CopyLogAsync()
    {
        var sb = new StringBuilder();
        foreach (var line in Server.Log) sb.AppendLine(line.Text);
        if (await Platform.CopyAsync(sb.ToString())) _services.Toasts.Success("Console copied to clipboard");
    }

    [RelayCommand]
    private void ClearLog() => Server.Log.Clear();

    [RelayCommand]
    private void OpenLogsFolder() => Platform.OpenFolder(Path.Combine(Server.Model.Directory, "logs"));

    // ------------------------------------------------------------ properties

    private sealed record Spec(string Key, string Label, string? Description, PropertyKind Kind, string Default, string[]? Choices = null);

    private static readonly (string Group, LucideIconKind Icon, Spec[] Rows)[] Catalog =
    {
        ("Gameplay", LucideIconKind.Swords, new[]
        {
            new Spec("gamemode", "Game mode", "What new players start in.", PropertyKind.Choice, "survival", new[] { "survival", "creative", "adventure", "spectator" }),
            new Spec("difficulty", "Difficulty", "Applies to the world straight away (or when the server next starts).", PropertyKind.Choice, "easy", new[] { "peaceful", "easy", "normal", "hard" }),
            new Spec("hardcore", "Hardcore", "One life: players are banned (spectators) when they die.", PropertyKind.Toggle, "false"),
            new Spec("pvp", "Player versus player", "Players can hurt each other.", PropertyKind.Toggle, "true"),
            new Spec("allow-flight", "Allow flight", "Don't kick players for flying (needed by some mods and plugins).", PropertyKind.Toggle, "false"),
            new Spec("force-gamemode", "Force game mode", "Put players back in the default game mode every time they join.", PropertyKind.Toggle, "false"),
            new Spec("spawn-protection", "Spawn protection", "Radius around spawn only operators can build in (0 turns it off).", PropertyKind.Number, "16"),
            new Spec("enable-command-block", "Command blocks", null, PropertyKind.Toggle, "false"),
        }),
        ("Players", LucideIconKind.Users, new[]
        {
            new Spec("max-players", "Maximum players", null, PropertyKind.Number, "20"),
            new Spec("white-list", "Whitelist", "Only players on the whitelist can join.", PropertyKind.Toggle, "false"),
            new Spec("enforce-whitelist", "Enforce whitelist", "Kick players who aren't on it when the whitelist changes.", PropertyKind.Toggle, "false"),
            new Spec("online-mode", "Online mode", "Check accounts with Microsoft. Turn off only for offline LAN play.", PropertyKind.Toggle, "true"),
            new Spec("player-idle-timeout", "Idle kick (minutes)", "Kick players who are idle this long (0 never kicks).", PropertyKind.Number, "0"),
        }),
        ("World", LucideIconKind.Mountain, new[]
        {
            new Spec("level-name", "World folder", "The world the server loads. A new name creates a new world on the next start.", PropertyKind.Text, "world"),
            new Spec("level-seed", "Seed", "For new worlds. Empty picks a random one.", PropertyKind.Text, ""),
            new Spec("generate-structures", "Generate structures", "Villages, temples, strongholds and so on.", PropertyKind.Toggle, "true"),
            new Spec("allow-nether", "Allow the Nether", null, PropertyKind.Toggle, "true"),
            new Spec("view-distance", "View distance", "Chunks sent to players (3–32). Lower is lighter on the PC.", PropertyKind.Number, "10"),
            new Spec("simulation-distance", "Simulation distance", "Chunks around players where things move and grow.", PropertyKind.Number, "10"),
        }),
        ("Network", LucideIconKind.Network, new[]
        {
            new Spec("motd", "Message of the day", "Shown under the server's name in the server list.", PropertyKind.Text, "A Minecraft Server"),
            new Spec("server-port", "Port", "25565 is the default; change it to run two servers at once.", PropertyKind.Number, "25565"),
            new Spec("enable-status", "Show in server lists", "Answer server-list pings (player count, MOTD).", PropertyKind.Toggle, "true"),
            new Spec("resource-pack", "Resource pack URL", "A pack players are offered when they join.", PropertyKind.Text, ""),
            new Spec("require-resource-pack", "Require the resource pack", null, PropertyKind.Toggle, "false"),
        }),
    };

    public ObservableCollection<PropertyRowViewModel.Group> PropertyGroups { get; } = new();

    [ObservableProperty] private bool _propertiesSaved;

    public string PropertiesNote => Server.IsOnline
        ? "Changes are saved straight away and apply when the server restarts."
        : "Changes are saved straight away and apply the next time the server starts.";

    private bool _loadingProperties;

    private void LoadProperties()
    {
        // A tab switch re-reads the rows. Save a pending debounced edit first: otherwise the new rows start
        // unchanged and the pending save finds nothing to write, silently dropping the edit.
        FlushProperties();
        _loadingProperties = true;
        var file = ServerProperties.Load(Server.Model.PropertiesPath);
        var known = new HashSet<string>();
        PropertyGroups.Clear();
        foreach (var (group, icon, rows) in Catalog)
        {
            var list = rows.Select(r =>
            {
                known.Add(r.Key);
                return new PropertyRowViewModel(r.Key, r.Label, r.Description, r.Kind, file.Get(r.Key) ?? r.Default, r.Choices, PropertiesChanged);
            }).ToList();
            PropertyGroups.Add(new PropertyRowViewModel.Group(group, icon, list));
        }
        var other = file.Entries.Where(e => !known.Contains(e.Key))
            .OrderBy(e => e.Key, StringComparer.Ordinal)
            .Select(e => new PropertyRowViewModel(e.Key, e.Key, null,
                e.Value is "true" or "false" ? PropertyKind.Toggle : long.TryParse(e.Value, out _) ? PropertyKind.Number : PropertyKind.Text,
                e.Value, null, PropertiesChanged))
            .ToList();
        if (other.Count > 0) PropertyGroups.Add(new PropertyRowViewModel.Group("Everything else", LucideIconKind.Settings2, other));
        OnPropertyChanged(nameof(PropertiesNote));
        _loadingProperties = false;
    }

    private void PropertiesChanged()
    {
        if (_loadingProperties) return;
        _pendingProperties?.Cancel();
        var cts = _pendingProperties = new CancellationTokenSource();
        _ = SaveSoonAsync(cts, () => _pendingProperties, () => _pendingProperties = null, SaveProperties);
    }

    private void FlushProperties()
    {
        if (_pendingProperties is null) return;
        _pendingProperties.Cancel();
        _pendingProperties = null;
        SaveProperties();
    }

    private void SaveProperties()
    {
        try
        {
            // Only what was changed here: everything else stays as the file has it (edited elsewhere, or by the server).
            var changed = PropertyGroups.SelectMany(g => g.Rows).Where(r => r.IsChanged && r.Error is null).ToList();
            if (changed.Count == 0) return;
            var file = ServerProperties.Read(Server.Model.PropertiesPath);
            foreach (var row in changed) file.Set(row.Key, row.Value);
            file.Save(Server.Model.PropertiesPath);
            foreach (var row in changed) row.IsChanged = false;
            if (changed.Any(r => r.Key == "difficulty")) Server.ApplyDifficulty(); // right away, if it's running
            Server.Refresh();
            _ = FlashAsync(v => PropertiesSaved = v);
        }
        catch (Exception ex)
        {
            _services.Toasts.Error("Couldn't save server.properties", ex.Message);
        }
    }

    [RelayCommand]
    private void OpenPropertiesFile() => Platform.OpenFile(Server.Model.PropertiesPath);

    // ------------------------------------------------------------ players

    public ObservableCollection<OnlinePlayerViewModel> Online { get; } = new();
    public bool HasOnline => Online.Count > 0;

    public IReadOnlyList<string> ListNames { get; } = new[] { "Operators", "Whitelist", "Banned" };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ListHint), nameof(ListEmptyText))]
    private string _selectedList = "Operators";

    public ObservableCollection<ServerListEntryViewModel> ListEntries { get; } = new();
    public bool ListIsEmpty => ListEntries.Count == 0;

    [ObservableProperty] private string _newPlayer = "";
    [ObservableProperty] private bool _isAddingPlayer;

    private PlayerList CurrentList => SelectedList switch { "Whitelist" => PlayerList.Whitelist, "Banned" => PlayerList.Banned, _ => PlayerList.Operators };

    public string ListHint => CurrentList switch
    {
        PlayerList.Operators => "Operators can use every command, like /gamemode, /tp and /stop.",
        PlayerList.Whitelist => "When the whitelist is on (Properties → Players), only these players can join.",
        _ => "Banned players can't join until they're pardoned.",
    };

    public string ListEmptyText => CurrentList switch
    {
        PlayerList.Operators => "No operators yet. Add yourself to use commands in game.",
        PlayerList.Whitelist => "Nobody is on the whitelist.",
        _ => "Nobody is banned.",
    };

    partial void OnSelectedListChanged(string value) => LoadList();

    private void SyncOnline()
    {
        Online.Clear();
        foreach (var name in Server.Players) Online.Add(new OnlinePlayerViewModel(this, name));
        OnPropertyChanged(nameof(HasOnline));
    }

    private void LoadList()
    {
        ListEntries.Clear();
        foreach (var entry in ServerData.ReadList(Server.Model, CurrentList)) ListEntries.Add(new ServerListEntryViewModel(this, entry));
        OnPropertyChanged(nameof(ListIsEmpty));
    }

    [RelayCommand]
    private async Task AddPlayerAsync()
    {
        var name = NewPlayer.Trim();
        if (name.Length == 0) return;
        if (Server.IsRunning)
        {
            // A running server owns these files; it adds the player (and looks up the UUID) itself.
            Server.Send(CurrentList switch { PlayerList.Operators => $"op {name}", PlayerList.Whitelist => $"whitelist add {name}", _ => $"ban {name}" });
            NewPlayer = "";
            await Task.Delay(900);
            LoadList();
            return;
        }
        IsAddingPlayer = true;
        try
        {
            await ServerData.AddToListAsync(Server.Model, CurrentList, name);
            NewPlayer = "";
            LoadList();
        }
        catch (Exception ex)
        {
            _services.Toasts.Error($"Couldn't add {name}", ex is HttpRequestException ? "Check the name and your internet connection." : ex.Message);
        }
        finally
        {
            IsAddingPlayer = false;
        }
    }

    internal async Task RemoveFromListAsync(ServerPlayerEntry entry)
    {
        if (Server.IsRunning)
        {
            Server.Send(CurrentList switch
            {
                PlayerList.Operators => $"deop {entry.Name}",
                PlayerList.Whitelist => $"whitelist remove {entry.Name}",
                _ => $"pardon {entry.Name}",
            });
            await Task.Delay(900);
            LoadList();
            return;
        }
        try
        {
            ServerData.RemoveFromList(Server.Model, CurrentList, entry.Name);
            LoadList();
        }
        catch (Exception ex)
        {
            _services.Toasts.Error($"Couldn't remove {entry.Name}", ex.Message);
        }
    }

    internal async Task BanAsync(string name)
    {
        var ok = await ConfirmViewModel.ShowAsync(_services, $"Ban {name}?", "They're kicked now and can't join again until you pardon them (Players → Banned).",
            "Ban", danger: true, picture: new(ConfirmAct.Kick, BlockArt.Head(null, name)));
        if (ok) Server.Send($"ban {name}");
    }

    // ------------------------------------------------------------ worlds

    public ObservableCollection<WorldRowViewModel> Worlds { get; } = new();
    public bool HasNoWorlds => Worlds.Count == 0;

    private void LoadWorlds()
    {
        Worlds.Clear();
        foreach (var w in ServerData.Worlds(Server.Model)) Worlds.Add(new WorldRowViewModel(this, w));
        OnPropertyChanged(nameof(HasNoWorlds));
    }

    internal void UseWorld(WorldRowViewModel row)
    {
        try
        {
            var file = ServerProperties.Read(Server.Model.PropertiesPath);
            file.Set("level-name", row.Name);
            file.Save(Server.Model.PropertiesPath);
        }
        catch (Exception ex)
        {
            _services.Toasts.Error("Couldn't save server.properties", ex.Message);
            return;
        }
        LoadWorlds();
        _services.Toasts.Success($"{row.Name} is now the main world", Server.IsOnline ? "Restart the server to load it." : "It loads the next time the server starts.");
    }

    internal async Task DeleteWorldAsync(WorldRowViewModel row)
    {
        if (!Server.CanEditFiles)
        {
            _services.Toasts.Warning("Stop the server first", "A running server keeps its worlds open.");
            return;
        }
        var ok = await ConfirmViewModel.ShowAsync(_services, $"Delete {row.Name}?",
            row.IsMain ? "This is the main world: a new one is generated the next time the server starts. Make a backup first if you might want it back."
                : "The world folder is deleted. Make a backup first if you might want it back.", "Delete world", danger: true,
            picture: new(ConfirmAct.Break, BlockArt.World(row.World.Dimension)));
        if (!ok) return;
        if (!Server.CanEditFiles) // (started again meanwhile, after a crash)
        {
            _services.Toasts.Warning("Stop the server first", "A running server keeps its worlds open.");
            return;
        }
        try
        {
            await Task.Run(() => ServerData.DeleteFolder(row.World.Path));
            LoadWorlds();
            _services.Toasts.Success($"Deleted {row.Name}");
        }
        catch (Exception ex)
        {
            _services.Toasts.Error("Couldn't delete the world", ex.Message);
        }
    }

    /// <summary>Copies a world (a singleplayer save, say) into the server; it can then be made the main world.</summary>
    [RelayCommand]
    private async Task ImportWorldAsync()
    {
        if (_services.MainWindow?.StorageProvider is not { } storage) return;
        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose a world folder (the one with level.dat)" });
        if (folders.Count == 0 || folders[0].TryGetLocalPath() is not { } path) return;
        if (!File.Exists(Path.Combine(path, "level.dat")))
        {
            _services.Toasts.Warning("That isn't a world folder", "Choose the folder that has level.dat in it, e.g. .minecraft/saves/My World.");
            return;
        }
        var name = new string(Path.GetFileName(path).Select(c => Path.GetInvalidFileNameChars().Contains(c) || c == ' ' ? '_' : c).ToArray());
        var target = Path.Combine(Server.Model.Directory, name);
        for (var n = 2; Directory.Exists(target); n++) target = Path.Combine(Server.Model.Directory, $"{name}_{n}");
        try
        {
            using var loading = _services.Loading.Begin();
            await Task.Run(() => ServerData.CopyFolder(path, target));
            LoadWorlds();
            _services.Toasts.Show(ToastKind.Success, $"Imported {Path.GetFileName(target)}", "Make it the main world to play it on the server.",
                "Make main", () => Worlds.FirstOrDefault(w => w.World.Path == target)?.MakeMainCommand.Execute(null));
        }
        catch (Exception ex)
        {
            _services.Toasts.Error("Couldn't import the world", ex.Message);
        }
    }

    [RelayCommand]
    private void OpenServerFolder() => Platform.OpenFolder(Server.Model.Directory);

    // ------------------------------------------------------------ plugins and mods

    public ObservableCollection<AddonRowViewModel> Addons { get; } = new();
    public bool HasNoAddons => Addons.Count == 0;
    public string AddonsSummary => Addons.Count == 0 ? "" : $"{Addons.Count} {Server.AddonsTitle.ToLowerInvariant()} · {Addons.Count(a => a.IsEnabled)} enabled";
    public string AddonsNoun => Server.HasPlugins ? "plugin" : "mod";

    /// <summary>Plugins are found in Discover; server mods on Modrinth's site.</summary>
    public string BrowseAddonsText => Server.HasPlugins ? "Find plugins" : "Browse Modrinth";

    public LucideIconKind BrowseAddonsIcon => Server.HasPlugins ? LucideIconKind.Compass : LucideIconKind.ExternalLink;
    public string AddonsEmptyText => Server.HasPlugins
        ? "Plugins add commands, protection, economies, minigames and more. Drop .jar files in or add them here."
        : "Mods must match the server's loader and Minecraft version. Players need the same mods (except server-only ones).";

    private void LoadAddons()
    {
        Addons.Clear();
        foreach (var a in ServerData.Addons(Server.Model)) Addons.Add(new AddonRowViewModel(this, a));
        AddonsChanged();
    }

    internal void AddonsChanged()
    {
        OnPropertyChanged(nameof(HasNoAddons));
        OnPropertyChanged(nameof(AddonsSummary));
    }

    [RelayCommand]
    private async Task AddAddonAsync()
    {
        if (_services.MainWindow?.StorageProvider is not { } storage || ServerSoftwares.AddonsFolder(Server.Software) is null) return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = $"Add {AddonsNoun}s to {Server.Name}",
            AllowMultiple = true,
            FileTypeFilter = new[] { new FilePickerFileType($"{Server.AddonsTitle} (.jar)") { Patterns = new[] { "*.jar" } } },
        });
        AddAddonFiles(files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList());
    }

    /// <summary>.jar files are being dragged over the tab (its drop zone shows).</summary>
    [ObservableProperty] private bool _isAddonsDropTarget;

    /// <summary>Whether the server takes plugins or mods at all (the drop zone on its tab).</summary>
    public bool TakesAddons => ServerSoftwares.AddonsFolder(Server.Software) is not null;

    /// <summary>Copies .jar files into the server's plugins or mods folder (picked, or dropped on the tab).</summary>
    public void AddAddonFiles(IReadOnlyList<string> paths)
    {
        if (ServerSoftwares.AddonsFolder(Server.Software) is not { } folder) return;
        var jars = paths.Where(p => p.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)).ToList();
        if (jars.Count < paths.Count)
            _services.Toasts.Info($"Only .jar files can be added as {AddonsNoun}s",
                string.Join(", ", paths.Except(jars).Select(Path.GetFileName).Take(3)));
        if (jars.Count == 0) return;
        var dir = Path.Combine(Server.Model.Directory, folder);
        Directory.CreateDirectory(dir);
        var added = 0;
        foreach (var path in jars)
        {
            try
            {
                File.Copy(path, Path.Combine(dir, Path.GetFileName(path)), overwrite: true);
                added++;
            }
            catch (Exception ex)
            {
                _services.Toasts.Error($"Couldn't add {Path.GetFileName(path)}", ex.Message);
            }
        }
        LoadAddons();
        if (added > 0)
            _services.Toasts.Success(added == 1 ? $"Added 1 {AddonsNoun}" : $"Added {added} {AddonsNoun}s",
                Server.IsOnline ? "Restart the server to load them." : "They load the next time the server starts.");
    }

    [RelayCommand]
    private void OpenAddonsFolder()
    {
        if (ServerSoftwares.AddonsFolder(Server.Software) is { } folder) Platform.OpenFolder(Path.Combine(Server.Model.Directory, folder));
    }

    /// <summary>
    /// Plugins: Discover's Plugins tab for this server (Install puts them straight in). Server mods: Modrinth's list of
    /// them for the right loader and version.
    /// </summary>
    [RelayCommand]
    private void BrowseAddons()
    {
        if (Server.HasPlugins && _services.Navigator is { } navigator)
        {
            navigator.OpenDiscoverPlugins(Server);
            return;
        }
        var version = Uri.EscapeDataString(Server.Config.GameVersion);
        var url = Server.Software switch
        {
            ServerSoftware.Paper or ServerSoftware.Purpur => $"https://modrinth.com/plugins?g=categories:paper&v={version}",
            ServerSoftware.Fabric => $"https://modrinth.com/mods?g=categories:fabric&e=server&v={version}",
            ServerSoftware.Forge => $"https://modrinth.com/mods?g=categories:forge&e=server&v={version}",
            _ => $"https://modrinth.com/mods?g=categories:neoforge&e=server&v={version}",
        };
        Platform.OpenUrl(url);
    }

    internal async Task DeleteAddonAsync(AddonRowViewModel row)
    {
        var ok = await ConfirmViewModel.ShowAsync(_services, $"Remove {row.Name}?", $"The {AddonsNoun} file is deleted from the server.", "Remove", danger: true,
            picture: new(ConfirmAct.Break, BlockArt.For(row.Name)));
        if (!ok) return;
        try
        {
            File.Delete(row.Addon.Path);
            Addons.Remove(row);
            AddonsChanged();
        }
        catch (Exception ex)
        {
            _services.Toasts.Error("Couldn't remove it", Server.IsOnline ? "Stop the server first." : ex.Message);
        }
    }

    // ------------------------------------------------------------ backups

    public ObservableCollection<BackupRowViewModel> Backups { get; } = new();
    public bool HasNoBackups => Backups.Count == 0;
    public string BackupsSummary => Backups.Count == 0 ? "" : $"{Backups.Count} backup{(Backups.Count == 1 ? "" : "s")} · {Formatting.Bytes(Backups.Sum(b => b.Backup.Size))}";

    [ObservableProperty] private bool _isBackingUp;

    private void LoadBackups()
    {
        Backups.Clear();
        foreach (var b in ServerData.Backups(Server.Model)) Backups.Add(new BackupRowViewModel(this, b));
        OnPropertyChanged(nameof(HasNoBackups));
        OnPropertyChanged(nameof(BackupsSummary));
    }

    /// <summary>Zips the worlds. A running server is told to save and pause saving while the copy is made.</summary>
    [RelayCommand]
    private async Task CreateBackupAsync()
    {
        if (IsBackingUp) return;
        IsBackingUp = true;
        var running = Server.IsRunning;
        try
        {
            if (running)
            {
                Server.Process.Send("save-off");
                Server.Process.Send("save-all flush");
                await Task.Delay(TimeSpan.FromSeconds(3));
            }
            var backup = await Task.Run(() => ServerData.CreateBackup(Server.Model));
            LoadBackups();
            _services.Toasts.Success("Backup made", $"{backup.Name} · {Formatting.Bytes(backup.Size)}");
        }
        catch (Exception ex)
        {
            _services.Toasts.Error("Couldn't make a backup", ex.Message);
        }
        finally
        {
            if (running) Server.Process.Send("save-on");
            IsBackingUp = false;
        }
    }

    internal async Task RestoreBackupAsync(BackupRowViewModel row)
    {
        if (!Server.CanEditFiles)
        {
            _services.Toasts.Warning("Stop the server first", "Worlds can only be replaced while the server is stopped.");
            return;
        }
        var ok = await ConfirmViewModel.ShowAsync(_services, $"Restore {row.Name}?",
            "The worlds in this backup replace the current ones. Anything built since the backup is lost unless you back it up first.",
            "Restore", danger: true, picture: new(ConfirmAct.Swap, BlockArt.World(), BlockArt.For(row.Backup)));
        if (!ok) return;
        if (!Server.CanEditFiles)
        {
            _services.Toasts.Warning("Stop the server first", "Worlds can only be replaced while the server is stopped.");
            return;
        }
        try
        {
            using var loading = _services.Loading.Begin();
            await Task.Run(() => ServerData.RestoreBackup(Server.Model, row.Backup));
            _services.Toasts.Success("Backup restored", row.Name);
        }
        catch (Exception ex)
        {
            _services.Toasts.Error("Couldn't restore the backup", ex.Message);
        }
    }

    internal async Task DeleteBackupAsync(BackupRowViewModel row)
    {
        var ok = await ConfirmViewModel.ShowAsync(_services, $"Delete {row.Name}?", "The backup file is deleted.", "Delete", danger: true,
            picture: new(ConfirmAct.Break, BlockArt.For(row.Backup)));
        if (!ok) return;
        try
        {
            File.Delete(row.Backup.Path);
            LoadBackups();
        }
        catch (Exception ex)
        {
            _services.Toasts.Error("Couldn't delete the backup", ex.Message);
        }
    }

    [RelayCommand]
    private void OpenBackupsFolder() => Platform.OpenFolder(Server.Model.BackupsDirectory);

    // ------------------------------------------------------------ files

    /// <summary>The server's folder, browsed and edited in the app (YAML configs as settings). Read-only while it runs.</summary>
    public FileBrowserViewModel Files { get; }
    // ------------------------------------------------------------ settings

    [ObservableProperty] private string _editName = "";
    [ObservableProperty] private double _memoryMb;
    [ObservableProperty] private string? _javaPath;
    [ObservableProperty] private string? _jvmArguments;
    [ObservableProperty] private bool _restartOnCrash;
    [ObservableProperty] private string? _nameError;
    [ObservableProperty] private bool _showSaved;

    public double MaxMemoryMb => Math.Max(2048, Core.Util.OsInfo.TotalMemoryMb - 1024);
    public string MemoryText => Formatting.Memory((int)MemoryMb);

    public ObservableCollection<string> AvailableVersions { get; } = new();
    [ObservableProperty] private string? _targetVersion;
    [ObservableProperty] private bool _isLoadingVersions;

    public bool CanChangeVersion => TargetVersion is not null && TargetVersion != Server.Config.GameVersion;

    partial void OnTargetVersionChanged(string? value) => OnPropertyChanged(nameof(CanChangeVersion));

    partial void OnMemoryMbChanged(double value)
    {
        OnPropertyChanged(nameof(MemoryText));
        ScheduleSettings();
    }

    partial void OnEditNameChanged(string value)
    {
        NameError = string.IsNullOrWhiteSpace(value) ? "The name can't be empty." : null;
        ScheduleSettings();
    }

    partial void OnJavaPathChanged(string? value) => ScheduleSettings();
    partial void OnJvmArgumentsChanged(string? value) => ScheduleSettings();
    partial void OnRestartOnCrashChanged(bool value) => ScheduleSettings();

    private void LoadSettings()
    {
        _loadingSettings = true;
        var c = Server.Config;
        EditName = c.Name;
        MemoryMb = c.MemoryMb;
        JavaPath = c.JavaPath;
        JvmArguments = c.JvmArguments;
        RestartOnCrash = c.RestartOnCrash;
        _loadingSettings = false;
        LoadListIcon();
    }

    private void ScheduleSettings()
    {
        if (_loadingSettings) return;
        _pendingSettings?.Cancel();
        var cts = _pendingSettings = new CancellationTokenSource();
        _ = SaveSoonAsync(cts, () => _pendingSettings, () => _pendingSettings = null, SaveSettings);
    }

    private void FlushSettings()
    {
        if (_pendingSettings is null) return;
        _pendingSettings.Cancel();
        _pendingSettings = null;
        SaveSettings();
    }

    private void SaveSettings()
    {
        var c = Server.Config;
        if (!string.IsNullOrWhiteSpace(EditName)) c.Name = EditName.Trim();
        c.MemoryMb = (int)(Math.Round(MemoryMb / 256) * 256);
        c.JavaPath = string.IsNullOrWhiteSpace(JavaPath) ? null : JavaPath.Trim();
        c.JvmArguments = string.IsNullOrWhiteSpace(JvmArguments) ? null : JvmArguments.Trim();
        c.RestartOnCrash = RestartOnCrash;
        _services.Servers.Save(Server);
        Server.Refresh();
        _ = FlashAsync(v => ShowSaved = v);
    }

    // ---- the icon: a picture, or the server's letter

    /// <summary>A picture is being dragged over the icon (it says it takes it).</summary>
    [ObservableProperty] private bool _isIconDropTarget;

    /// <summary>The picture is beside the message of the day too (Minecraft's server-icon.png).</summary>
    [ObservableProperty] private bool _showsListIcon;

    private bool _loadingListIcon;

    public string ListIconText
    {
        get
        {
            if (!Server.HasIconImage) return "Players see it beside the message of the day. Choose a picture first.";
            var text = "Players see it beside the message of the day, made into a 64 × 64 PNG.";
            if (ServerIcon.HasOther(Server.Model))
                text += ShowsListIcon ? " The server-icon.png that was there comes back when you turn this off." : " It takes the place of the server-icon.png this server has now.";
            return Server.IsOnline ? text + " Changes show after the server restarts." : text;
        }
    }

    private void LoadListIcon()
    {
        _loadingListIcon = true;
        ShowsListIcon = ServerIcon.IsListed(Server.Model);
        _loadingListIcon = false;
        OnPropertyChanged(nameof(ListIconText));
    }

    partial void OnShowsListIconChanged(bool value)
    {
        if (_loadingListIcon) return;
        try
        {
            if (value) WriteListIcon();
            else ServerIcon.ClearListIcon(Server.Model);
            _services.Servers.Save(Server);
        }
        catch (Exception ex)
        {
            _services.Toasts.Error("Couldn't change the server list icon", ex.Message);
        }
        // What's really on disk, on the next turn: a switch changed back while it's still changing keeps its old look
        Avalonia.Threading.Dispatcher.UIThread.Post(LoadListIcon);
    }

    private void WriteListIcon()
    {
        if (ServerIcon.PathOf(Server.Model) is not { } path) return;
        var png = ServerIconPicture.ForServerList(File.ReadAllBytes(path)) ?? throw new InvalidDataException("The picture couldn't be read.");
        ServerIcon.SetListIcon(Server.Model, png);
    }

    /// <summary>Any picture as the server's icon (PNG, JPEG, WebP, GIF, BMP), copied into the server's folder.</summary>
    [RelayCommand]
    private async Task ChooseIconAsync()
    {
        if (_services.MainWindow?.StorageProvider is not { } storage) return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a picture for " + Server.Name,
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("Pictures") { Patterns = InstanceDetailViewModel.PictureTypes.Select(t => "*" + t).ToArray() } },
        });
        if (files.Count == 0) return;
        try
        {
            await using var stream = await files[0].OpenReadAsync();
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms);
            UseIconPicture(ms.ToArray(), Path.GetExtension(files[0].Name));
        }
        catch (Exception)
        {
            _services.Toasts.Error("Couldn't use that picture", "Pick a PNG, JPEG, WebP, GIF or BMP image.");
        }
    }

    /// <summary>A picture dropped on the icon.</summary>
    public async Task DropIconAsync(string path)
    {
        try
        {
            UseIconPicture(await File.ReadAllBytesAsync(path), Path.GetExtension(path));
        }
        catch (Exception)
        {
            _services.Toasts.Error("Couldn't use that picture", "Pick a PNG, JPEG, WebP, GIF or BMP image.");
        }
    }

    private void UseIconPicture(byte[] bytes, string extension)
    {
        using (var check = new MemoryStream(bytes)) Avalonia.Media.Imaging.Bitmap.DecodeToWidth(check, 64).Dispose(); // can it be shown?
        ServerIcon.Set(Server.Model, bytes, extension);
        if (ShowsListIcon) WriteListIcon(); // the switch is on: players get the new one too
        _services.Servers.Save(Server);
        Server.ReloadIcon();
        LoadListIcon();
    }

    /// <summary>Back to the server's letter; players see what they saw before the picture.</summary>
    [RelayCommand]
    private void UseLetterIcon()
    {
        try
        {
            if (ShowsListIcon) ServerIcon.ClearListIcon(Server.Model);
        }
        catch (Exception ex)
        {
            _services.Toasts.Error("Couldn't change the server list icon", ex.Message);
        }
        ServerIcon.Clear(Server.Model);
        _services.Servers.Save(Server);
        Server.ReloadIcon();
        LoadListIcon();
    }

    [RelayCommand]
    private async Task LoadVersionsAsync()
    {
        if (IsLoadingVersions || AvailableVersions.Count > 0) return;
        IsLoadingVersions = true;
        try
        {
            foreach (var v in await _services.ServerInstaller.GetGameVersionsAsync(Server.Software)) AvailableVersions.Add(v);
            TargetVersion = AvailableVersions.Contains(Server.Config.GameVersion) ? Server.Config.GameVersion : AvailableVersions.FirstOrDefault();
        }
        catch (Exception)
        {
            _services.Toasts.Error("Couldn't load the versions", "Check your internet connection.");
        }
        finally
        {
            IsLoadingVersions = false;
        }
    }

    /// <summary>Downloads the newest build of the same software and version (Paper builds, Fabric loader, …).</summary>
    [RelayCommand]
    private async Task UpdateSoftwareAsync()
    {
        if (!Server.CanEditFiles)
        {
            _services.Toasts.Warning("Stop the server first");
            return;
        }
        var before = Server.VersionText;
        if (await Server.InstallAsync())
            _services.Toasts.Success(before == Server.VersionText ? "Already up to date" : "Updated", Server.VersionText);
    }

    [RelayCommand]
    private async Task ChangeVersionAsync()
    {
        if (TargetVersion is not { } target || !CanChangeVersion) return;
        if (!Server.CanEditFiles)
        {
            _services.Toasts.Warning("Stop the server first");
            return;
        }
        var older = Core.Util.VersionComparer.Instance.Compare(target, Server.Config.GameVersion) < 0;
        var ok = await ConfirmViewModel.ShowAsync(_services, $"Switch to Minecraft {target}?",
            older
                ? "Going back to an older version can break or corrupt worlds made in a newer one. Make a backup first."
                : "Worlds are upgraded the first time the new version loads them, and can't be opened by older versions after that. A backup first is a good idea.",
            $"Switch to {target}", danger: older,
            picture: new(ConfirmAct.Swap, BlockArt.Version(Server.Config.GameVersion, isNew: false), BlockArt.Version(target, isNew: true)));
        if (!ok) return;
        var previous = Server.Config.GameVersion;
        Server.Config.GameVersion = target; // the right Java for it is picked on the next start
        if (await Server.InstallAsync())
        {
            _services.Toasts.Success($"Now on Minecraft {target}", Server.VersionText);
        }
        else
        {
            Server.Config.GameVersion = previous;
            _services.Servers.Save(Server);
        }
        Server.Refresh();
        OnPropertyChanged(nameof(CanChangeVersion));
    }

    [RelayCommand]
    private async Task BrowseJavaAsync()
    {
        if (_services.MainWindow?.StorageProvider is not { } storage) return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a Java executable",
            AllowMultiple = false,
            FileTypeFilter = OperatingSystem.IsWindows() ? new[] { new FilePickerFileType("Java") { Patterns = new[] { "java.exe" } } } : null,
        });
        if (files.Count > 0) JavaPath = files[0].TryGetLocalPath();
    }

    [RelayCommand]
    private async Task DeleteServerAsync()
    {
        if (Server.IsOnline)
        {
            _services.Toasts.Warning("Stop the server first");
            return;
        }
        var ok = await ConfirmViewModel.ShowAsync(_services, $"Delete {Server.Name}?",
            "This permanently deletes the server folder, including its worlds, plugins, configs and backups. This can't be undone.",
            "Delete server", danger: true, picture: new(ConfirmAct.Break, BlockArt.For(Server)));
        if (!ok) return;
        if (Server.IsOnline)
        {
            _services.Toasts.Warning("Stop the server first");
            return;
        }
        try
        {
            await Task.Run(() => _services.ServerManager.Delete(Server.Model));
            _services.Servers.Remove(Server);
            _services.Navigator?.OpenServers();
            _services.Toasts.Success($"Deleted {Server.Name}");
        }
        catch (Exception ex)
        {
            _services.Toasts.Error("Couldn't delete the server", ex.Message);
        }
    }

    // ------------------------------------------------------------ helpers

    private static async Task SaveSoonAsync(CancellationTokenSource cts, Func<CancellationTokenSource?> current, Action clear, Action save)
    {
        try
        {
            await Task.Delay(450, cts.Token);
        }
        catch (TaskCanceledException)
        {
            return;
        }
        if (!ReferenceEquals(current(), cts)) return;
        clear();
        save();
    }

    private CancellationTokenSource? _flash;

    private async Task FlashAsync(Action<bool> set)
    {
        _flash?.Cancel();
        var cts = _flash = new CancellationTokenSource();
        set(true);
        try
        {
            await Task.Delay(1600, cts.Token);
            set(false);
        }
        catch (TaskCanceledException)
        {
            set(false);
        }
    }
}
