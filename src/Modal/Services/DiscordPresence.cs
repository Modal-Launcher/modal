using System.Text.Json.Nodes;
using Avalonia.Threading;
using Modal.Core.Discord;
using Modal.Core.Loaders;
using Modal.Core.Mods;
using Modal.Core.Settings;
using Modal.ViewModels;

namespace Modal.Services;

public enum PresenceStatus
{
    Off,
    /// <summary>On, and Discord isn't open (or isn't answering): Modal keeps looking.</summary>
    Waiting,
    Connected,
    /// <summary>Discord turned it down (a wrong application id, usually).</summary>
    Refused,
}

/// <summary>
/// Discord's activity status for Modal (Settings › Discord): while a game runs, "Playing Modal Launcher" with the instance,
/// its version and loader, the server it joined and the time played, as the player has written it; optionally, while Modal
/// is open with nothing running, a line for the screen they're on. Off unless turned on. Only the Discord app on this PC
/// is talked to.
/// </summary>
public sealed class DiscordPresence
{
    /// <summary>
    /// Modal's Discord application: its name ("Modal Launcher") is the "Playing …" title and its icon is the picture
    /// (Discord shows both itself; Modal sends no picture).
    /// </summary>
    public const string ApplicationId = "1564945386815361104";

    /// <summary>
    /// A new screen waits this long before Discord hears of it: clicking through a few pages changes the status once
    /// (Discord takes about one change every few seconds), and the screen you stop on is the one shown.
    /// </summary>
    private static readonly TimeSpan ScreenDelay = TimeSpan.FromSeconds(1.5);

    /// <summary>How often to look for Discord again while it isn't open.</summary>
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(15);

    private readonly AppServices _services;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly DispatcherTimer _retry;
    private DiscordIpc? _ipc;
    private Game? _game;

    /// <summary>Each running game's original start (and join details), so switching between them keeps the elapsed time.</summary>
    private readonly Dictionary<InstanceViewModel, Game> _games = new();

    /// <summary>Modpacks' names (for {modpack}), looked up once each (null: looked up, nothing found).</summary>
    private readonly Dictionary<string, ModProject?> _packs = new();

    private sealed record Game(InstanceViewModel Instance, DateTimeOffset Started, string? Server, string? World);

    public DiscordPresence(AppServices services)
    {
        _services = services;
        _retry = new DispatcherTimer { Interval = RetryDelay };
        _retry.Tick += (_, _) =>
        {
            _retry.Stop();
            Refresh();
        };
    }

    private DiscordPresenceSettings S => _services.Settings.Current.Discord;

    public PresenceStatus Status { get; private set; } = PresenceStatus.Off;

    /// <summary>Who it's connected as, or what Discord said when it refused.</summary>
    public string? StatusDetail { get; private set; }

    /// <summary>The status changed (raised on the UI thread).</summary>
    public event Action? Changed;

    /// <summary>The screen Modal is on (its key, "discover"…) and its name, for the lines shown while nothing runs.</summary>
    private string? _screen;
    private string? _screenName;
    private DispatcherTimer? _screenTimer;

    /// <summary>
    /// Modal moved to another screen. Only matters while nothing is running and the status shows in Modal: then it
    /// changes to that screen's line, once the player has stayed there a moment.
    /// </summary>
    public void ScreenChanged(string? key, string? name)
    {
        if (_screen == key && _screenName == name) return;
        var before = S.IdleTextFor(_screen);
        _screen = key;
        _screenName = name;
        if (_game is not null || !S.Enabled || !S.ShowWhileIdle) return;
        // The same words on both screens (no line of its own, no {screen}): nothing to tell Discord
        if (before == S.IdleTextFor(key) && !before.Contains("{" + PresenceText.ScreenWord + "}", StringComparison.OrdinalIgnoreCase)) return;
        _screenTimer ??= new DispatcherTimer(ScreenDelay, DispatcherPriority.Background, (_, _) =>
        {
            _screenTimer!.Stop();
            Refresh();
        });
        _screenTimer.Stop();
        _screenTimer.Start();
    }

    // ------------------------------------------------------------ what's happening

    public void GameStarted(InstanceViewModel instance, DateTimeOffset started, string? server, string? world)
    {
        var game = new Game(instance, started, server, world);
        _games[instance] = game;
        _game = game;
        Refresh();
    }

    public void GameEnded(InstanceViewModel instance)
    {
        _games.Remove(instance);
        if (!ReferenceEquals(_game?.Instance, instance)) return;
        // Another game still running (two at once): show the game it started as, not a new timer at now.
        var other = _services.InstanceStore.All.FirstOrDefault(i => i.IsRunning && _games.ContainsKey(i));
        _game = other is not null && _games.TryGetValue(other, out var recorded) ? recorded : null;
        Refresh();
    }

    /// <summary>
    /// Brings Discord in line with the settings and what's running (after either changes). When Modal closes, Discord
    /// clears the status itself as the pipe goes.
    /// </summary>
    public void Refresh() => _ = UpdateAsync();

    // ------------------------------------------------------------ the status itself

    /// <summary>The words for a game, as the lines use them.</summary>
    private Dictionary<string, string?> Values(InstanceViewModel instance, string? server, string? world) => new()
    {
        ["instance"] = instance.Name,
        ["version"] = instance.GameVersion,
        ["loader"] = instance.Loader == LoaderType.Vanilla ? "Minecraft" : instance.LoaderName,
        ["modpack"] = Pack(instance)?.Title,
        ["server"] = server,
        ["world"] = world,
    };

    /// <summary>The line while nothing runs, for a screen: its own, else the one for anywhere, with {screen} filled in.</summary>
    public string? IdleLine(string? screen, string? screenName) =>
        PresenceText.Fill(S.IdleTextFor(screen), new Dictionary<string, string?> { [PresenceText.ScreenWord] = screenName });

    /// <summary>What Discord would show, for the settings' preview: the two lines (the picture is always the app's icon).</summary>
    public (string? Details, string? State) Preview(InstanceViewModel? instance, string? server)
    {
        if (instance is null) return (IdleLine(_screen, _screenName), null);
        var values = Values(instance, server, null);
        return (PresenceText.Fill(S.Details, values), PresenceText.Fill(S.State, values));
    }

    /// <summary>The words a module put there ("discord"), and which one: the last to set them has them until it stops.</summary>
    private (string Module, string? Details, string? State)? _fromModule;

    /// <summary>A module's words instead of Modal's own (both empty: Modal's again, if they were its). Only the words: whether there's a status at all stays the player's choice.</summary>
    public void SetFromModule(string module, string details, string state)
    {
        if (details.Length + state.Length == 0)
        {
            if (_fromModule?.Module != module) return;
            _fromModule = null;
        }
        else _fromModule = (module, details.Length > 0 ? details : null, state.Length > 0 ? state : null);
        if (S.Enabled) Refresh();
    }

    /// <summary>The status to show now; null for none.</summary>
    private JsonObject? Activity()
    {
        if (_fromModule is { } own && (_game is not null || S.ShowWhileIdle))
        {
            var words = Lines(own.Details, own.State);
            if (_game is { } running && S.ShowElapsed) words["timestamps"] = new JsonObject { ["start"] = running.Started.ToUnixTimeSeconds() };
            return words;
        }
        if (_game is { } game)
        {
            var values = Values(game.Instance, game.Server, game.World);
            var activity = Lines(PresenceText.Fill(S.Details, values), PresenceText.Fill(S.State, values));
            if (S.ShowElapsed) activity["timestamps"] = new JsonObject { ["start"] = game.Started.ToUnixTimeSeconds() };
            return activity;
        }
        return S.ShowWhileIdle ? Lines(IdleLine(_screen, _screenName), null) : null;
    }

    private static JsonObject Lines(string? details, string? state)
    {
        var activity = new JsonObject { ["type"] = 0 };
        if (details is not null) activity["details"] = details;
        if (state is not null) activity["state"] = state;
        return activity;
    }

    /// <summary>The modpack an instance came from, looked up in the background the first time.</summary>
    private ModProject? Pack(InstanceViewModel instance)
    {
        var config = instance.Model.Config;
        if (config.ModpackProjectId is not { } id || config.ModpackSource is not { } source) return null;
        var key = source + ":" + id;
        if (_packs.TryGetValue(key, out var known)) return known;
        _packs[key] = null;
        _ = Task.Run(async () =>
        {
            try
            {
                var project = source == ModSource.CurseForge
                    ? await _services.CurseForge.GetProjectAsync(id)
                    : await _services.Modrinth.GetProjectAsync(id);
                Dispatcher.UIThread.Post(() =>
                {
                    _packs[key] = project;
                    Refresh();
                    Changed?.Invoke(); // the preview can show it now
                });
            }
            catch
            {
                // Offline, or no CurseForge key: no {modpack} then.
            }
        });
        return null;
    }

    // ------------------------------------------------------------ Discord

    private async Task UpdateAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (!S.Enabled || _services.IsDemo)
            {
                _retry.Stop();
                await DisconnectAsync(clear: true);
                SetStatus(PresenceStatus.Off, null);
                return;
            }
            if (_ipc is null)
            {
                try
                {
                    _ipc = await DiscordIpc.ConnectAsync(ApplicationId);
                }
                catch (DiscordException ex)
                {
                    SetStatus(PresenceStatus.Refused, ex.Message);
                    return;
                }
                catch (Exception)
                {
                    _ipc = null;
                }
                if (_ipc is null)
                {
                    SetStatus(PresenceStatus.Waiting, null);
                    _retry.Start();
                    return;
                }
            }

            try
            {
                await _ipc.SetActivityAsync(Activity());
                SetStatus(PresenceStatus.Connected, _ipc.UserName);
            }
            catch (DiscordException ex)
            {
                SetStatus(PresenceStatus.Refused, ex.Message);
            }
            catch (Exception)
            {
                // Discord was closed: look for it again in a while.
                await DisconnectAsync(clear: false);
                SetStatus(PresenceStatus.Waiting, null);
                _retry.Start();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task DisconnectAsync(bool clear)
    {
        if (_ipc is not { } ipc) return;
        _ipc = null;
        if (clear)
        {
            try { await ipc.SetActivityAsync(null); }
            catch { /* already gone */ }
        }
        await ipc.DisposeAsync();
    }

    private void SetStatus(PresenceStatus status, string? detail)
    {
        if (Status == status && StatusDetail == detail) return;
        Status = status;
        StatusDetail = detail;
        Dispatcher.UIThread.Post(() => Changed?.Invoke());
    }
}
