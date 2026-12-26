using System.Collections.Concurrent;
using System.Collections.Specialized;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Modal.Controls.Scenes;
using Modal.Core.Crashes;
using Modal.Core.Launch;
using Modal.Core.Mods;
using Modal.Core.Modules;
using Modal.Core.Worlds;
using Modal.UI.Icons;
using Modal.ViewModels;
using Modal.ViewModels.Dialogs;

namespace Modal.Services;

/// <summary>
/// The rest of module API 4, the parts that talk: live connections, downloads and signing in on a module's own sites,
/// messages between modules, what modules do before a game starts, what they hear about mods, screenshots and players,
/// and looking for a module's own updates.
/// </summary>
public sealed partial class ModuleHost
{
    // ------------------------------------------------------------ what they hear

    /// <summary>Some of what happens is about things with a permission of their own: only modules with that hear it.</summary>
    private static readonly Dictionary<string, string[]> EventNeeds = new()
    {
        ["modAdded"] = ["instances.read", "instances.mods"],
        ["modUpdated"] = ["instances.read", "instances.mods"],
        ["modRemoved"] = ["instances.read", "instances.mods"],
        ["screenshotTaken"] = ["screenshots"],
        ["worldBackedUp"] = ["worlds"],
        ["playerJoined"] = ["servers.read"],
        ["playerLeft"] = ["servers.read"],
    };

    private void RaiseFor(string? instance, string name, object payload, ModuleViewModel? except = null)
    {
        foreach (var vm in Items.Where(m => m.IsRunning && m != except && (instance is null || m.Sees(instance))).ToList())
            if (!EventNeeds.TryGetValue(name, out var needs) || needs.Any(vm.Has)) vm.Raise(name, payload);
    }

    private static object About(InstanceViewModel i) => new { id = i.Id, instance = i.Name, version = i.GameVersion, loader = i.LoaderName };

    /// <summary>Modal worked out why a game crashed (or that it doesn't know).</summary>
    public void GameCrashed(InstanceViewModel instance, CrashDiagnosis diagnosis) => RaiseFor(instance.Id, "gameCrashed", new
    {
        id = instance.Id, instance = instance.Name, version = instance.GameVersion, loader = instance.LoaderName,
        problem = diagnosis.Id, title = diagnosis.Title, text = diagnosis.Explanation, known = diagnosis.Id != "unrecognised",
    });

    /// <summary>The screenshots a game that just ended took.</summary>
    private void TellScreenshots(InstanceViewModel instance, DateTime since)
    {
        if (!Items.Any(m => m.IsRunning && m.Has("events") && m.Has("screenshots"))) return;
        var model = instance.Model;
        _ = Task.Run(() =>
        {
            var taken = ScreenshotLibrary.List(new[] { model }).Where(s => s.Taken >= since).Take(50).Reverse().ToList();
            Dispatcher.UIThread.Post(() =>
            {
                foreach (var s in taken)
                    RaiseFor(instance.Id, "screenshotTaken", new { id = instance.Id, instance = instance.Name, name = s.FileName, taken = s.Taken.ToString("o"), image = $"screenshot:{instance.Id}/{s.FileName}" });
            });
        });
    }

    private void FollowPlayers(ServerViewModel server) => server.Players.CollectionChanged += (_, e) =>
    {
        if (e.Action is not (NotifyCollectionChangedAction.Add or NotifyCollectionChangedAction.Remove)) return;
        foreach (string name in e.NewItems ?? Array.Empty<string>()) RaiseFor(null, "playerJoined", new { id = server.Model.Id, server = server.Name, player = name });
        foreach (string name in e.OldItems ?? Array.Empty<string>()) RaiseFor(null, "playerLeft", new { id = server.Model.Id, server = server.Name, player = name });
    };

    // Each instance's mods as last looked at (file → project, title, version): what's different next time is what happened
    private readonly Dictionary<string, Dictionary<string, (string? Project, string Title, string? Version)>> _knownMods = new();
    private IDisposable? _modsDue;
    private bool _lookingAtMods;

    /// <summary>Something about the instances changed: a moment later (changes come in bursts), what it did to their mods.</summary>
    private void ModsMayHaveChanged()
    {
        if (!Items.Any(m => m.IsRunning && m.Has("events") && EventNeeds["modAdded"].Any(m.Has)))
        {
            _knownMods.Clear(); // nobody listens: looked at afresh when somebody does
            return;
        }
        _modsDue?.Dispose();
        _modsDue = DispatcherTimer.RunOnce(async () =>
        {
            if (_lookingAtMods) { ModsMayHaveChanged(); return; }
            _lookingAtMods = true;
            try
            {
                var instances = _services.InstanceStore.All.Where(i => i.SupportsMods).ToList();
                var now = await Task.Run(() => instances.ToDictionary(i => i.Id, i => ModsOf(i.Model)));
                foreach (var gone in _knownMods.Keys.Except(now.Keys).ToList()) _knownMods.Remove(gone);
                foreach (var instance in instances)
                {
                    var after = now[instance.Id];
                    if (_knownMods.TryGetValue(instance.Id, out var before)) TellMods(instance, before, after);
                    _knownMods[instance.Id] = after;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Files in use: seen the next time something changes
            }
            finally
            {
                _lookingAtMods = false;
            }
        }, TimeSpan.FromMilliseconds(800));
    }

    private static Dictionary<string, (string?, string, string?)> ModsOf(Core.Instances.Instance instance)
    {
        var index = ModInstaller.LoadIndex(instance);
        var files = Directory.Exists(instance.ModsDirectory)
            ? Directory.EnumerateFiles(instance.ModsDirectory).Select(f => Path.GetFileName(f)!).Select(f => f.EndsWith(InstalledModsService.DisabledSuffix, StringComparison.OrdinalIgnoreCase) ? f[..^InstalledModsService.DisabledSuffix.Length] : f)
                .Where(f => f.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase)
            : Array.Empty<string>();
        return files.ToDictionary(f => f, f => index.TryGetValue(f, out var r) ? ((string?)r.ProjectId, r.Title, r.VersionName) : (null, Path.GetFileNameWithoutExtension(f), null), StringComparer.OrdinalIgnoreCase);
    }

    private void TellMods(InstanceViewModel instance, Dictionary<string, (string? Project, string Title, string? Version)> before, Dictionary<string, (string? Project, string Title, string? Version)> after)
    {
        var gone = before.Where(b => !after.ContainsKey(b.Key)).ToDictionary(b => b.Key, b => b.Value);
        var come = after.Where(a => !before.ContainsKey(a.Key)).ToList();
        if (gone.Count + come.Count > 200) return; // a whole modpack changed: that's not news about a mod
        object Row(string file, (string? Project, string Title, string? Version) m, string? from = null) =>
            new { id = instance.Id, instance = instance.Name, file, title = m.Title, version = m.Version, project = m.Project, from };
        foreach (var (file, mod) in come)
        {
            var old = mod.Project is null ? default : gone.FirstOrDefault(g => g.Value.Project == mod.Project);
            if (old.Key is not null)
            {
                gone.Remove(old.Key);
                RaiseFor(instance.Id, "modUpdated", Row(file, mod, old.Value.Version));
            }
            else RaiseFor(instance.Id, "modAdded", Row(file, mod));
        }
        foreach (var (file, mod) in gone) RaiseFor(instance.Id, "modRemoved", Row(file, mod));
    }

    // ------------------------------------------------------------ before a game starts

    private static readonly TimeSpan BeforeLaunchLimit = TimeSpan.FromSeconds(60);

    /// <summary>
    /// A game is being got ready: each module that does something first ("modal.beforeLaunch") does it now, one after the
    /// other, a minute each at most (longer only while it waits for you, or while Modal changes the mods for it), with its name in the instance's progress. Cancel stops the wait, and the game.
    /// </summary>
    public async Task BeforeLaunchAsync(InstanceViewModel instance, CancellationToken ct)
    {
        RaiseFor(instance.Id, "gamePreparing", About(instance));
        var game = JsonSerializer.Serialize(About(instance));
        foreach (var vm in Items.Where(m => m.IsRunning && m.Has("launch.check") && m.Sees(instance.Id)).ToList())
        {
            _services.ModChanges.Starting.Add(instance);
            try
            {
                var shown = false;
                await vm.BeforeLaunchAsync(game, text =>
                {
                    shown = true;
                    instance.Report(new LaunchProgress($"{vm.Name}: {(text.Length > 0 ? text : "getting ready")}"));
                }, BeforeLaunchLimit, ct);
                if (shown) vm.Used("launch.check");
            }
            catch (TimeoutException)
            {
                vm.AddLog($"It took longer than {BeforeLaunchLimit.TotalSeconds:0} s before {instance.Name} started, so the game started.");
            }
            finally
            {
                // It may be asking you about the mods, or changing them: a game never starts on half of that
                while (_services.ModChanges.Going(instance) is { } change) await change;
                _services.ModChanges.Starting.Remove(instance);
            }
            ct.ThrowIfCancellationRequested();
        }
    }

    // ------------------------------------------------------------ "modules": messages

    /// <summary>The modules it talks to that are here, on, allowed to, and name it back.</summary>
    private IEnumerable<ModuleViewModel> Partners(ModuleViewModel vm) =>
        Items.Where(m => m != vm && m.IsRunning && m.Has("modules") && vm.Manifest.TalksTo.Contains(m.Id) && m.Manifest.TalksTo.Contains(vm.Id));

    private readonly ConcurrentDictionary<int, (ModuleViewModel To, TaskCompletionSource<string> Answer)> _messages = new();
    private int _messageSeq;

    private async Task<object?> SendMessageAsync(ModuleViewModel vm, string id, string json)
    {
        var to = Partners(vm).FirstOrDefault(m => m.Id == id)
            ?? throw new ModuleException($"{ModuleViewModel.Clip(id, 64)} isn't here, isn't on, or doesn't talk to this module.");
        if (json.Length > 256 * 1024) throw new ModuleException("A message is at most 256 KB.");
        Limit($"messages:{vm.Id}", 120, TimeSpan.FromMinutes(1), "That's more than 120 messages in a minute.");
        var token = ++_messageSeq;
        var answer = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _messages[token] = (to, answer);
        to.Used("modules");
        try
        {
            to.Message(token, vm.Id, json);
            using var doc = JsonDocument.Parse(await answer.Task.WaitAsync(TimeSpan.FromSeconds(15)));
            return doc.RootElement.Clone();
        }
        catch (TimeoutException)
        {
            throw new ModuleException($"{to.Name} took too long to answer.");
        }
        finally
        {
            _messages.TryRemove(token, out _);
        }
    }

    /// <summary>A module's answer to a message (any thread): only the one it was sent to can give it.</summary>
    internal void MessageAnswered(ModuleViewModel vm, int token, bool ok, string payload)
    {
        if (!_messages.TryGetValue(token, out var waiting) || waiting.To != vm) return;
        if (ok && payload.Length <= 256 * 1024) waiting.Answer.TrySetResult(payload);
        else waiting.Answer.TrySetException(new ModuleException(ok ? "Its answer was bigger than 256 KB." : ModuleViewModel.Clip(payload, 300)));
    }

    // ------------------------------------------------------------ "network": live connections

    private sealed class ModuleSocket(ClientWebSocket socket)
    {
        public ClientWebSocket Socket { get; } = socket;
        public CancellationTokenSource Stop { get; } = new();
        public SemaphoreSlim Sending { get; } = new(1, 1);
    }

    private const int MaxSocketMessage = 256 * 1024;
    private readonly Dictionary<(ModuleViewModel Module, int Id), ModuleSocket> _sockets = new();
    private static readonly HttpMessageInvoker SocketInvoker = new(NewHandler());

    private async Task<object?> OpenSocketAsync(ModuleViewModel vm, int id, string url)
    {
        if (!url.StartsWith("wss://", StringComparison.OrdinalIgnoreCase)) throw new ModuleException("A live connection starts with wss://.");
        var uri = new UriBuilder(SiteUrl(vm, "https://" + url["wss://".Length..])) { Scheme = "wss", Port = -1 }.Uri;
        if (_sockets.Keys.Count(k => k.Module == vm) >= 3) throw new ModuleException("It can keep 3 connections open at once.");
        Limit($"sockets:{vm.Id}", 10, TimeSpan.FromMinutes(1), "That's more than 10 connections in a minute.");
        var connection = new ModuleSocket(new ClientWebSocket());
        connection.Socket.Options.SetRequestHeader("User-Agent", $"Modal/{Core.Net.ModalHttp.LauncherVersion} (module {vm.Id})");
        connection.Socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(30);
        _sockets[(vm, id)] = connection;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(connection.Stop.Token);
            limit.CancelAfter(TimeSpan.FromSeconds(15));
            await connection.Socket.ConnectAsync(uri, SocketInvoker, limit.Token);
        }
        catch (Exception ex) when (ex is WebSocketException or HttpRequestException or OperationCanceledException or SocketException)
        {
            _sockets.Remove((vm, id));
            connection.Socket.Dispose();
            throw new ModuleException(ex is OperationCanceledException ? "It took longer than 15 seconds." : (ex.InnerException ?? ex).Message);
        }
        vm.AddLog("Connected to " + uri.IdnHost);
        vm.Socket(id, "open", "");
        _ = Task.Run(() => ReceiveAsync(vm, id, connection));
        return new { open = true };
    }

    private async Task ReceiveAsync(ModuleViewModel vm, int id, ModuleSocket connection)
    {
        var why = "It was closed.";
        var perSecond = new ModuleViewModel.Limiter(50, TimeSpan.FromSeconds(1));
        try
        {
            var chunk = new byte[16 * 1024];
            using var message = new MemoryStream();
            while (true)
            {
                var got = await connection.Socket.ReceiveAsync(chunk.AsMemory(), connection.Stop.Token);
                if (got.MessageType == WebSocketMessageType.Close) break;
                if (message.Length + got.Count > MaxSocketMessage) { why = "A message was bigger than 256 KB."; break; }
                message.Write(chunk, 0, got.Count);
                if (!got.EndOfMessage) continue;
                if (got.MessageType == WebSocketMessageType.Text && perSecond.Take() == ModuleViewModel.Limiter.Result.Yes)
                    vm.Socket(id, "message", Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length));
                message.SetLength(0);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException or ObjectDisposedException)
        {
            if (ex is WebSocketException) why = "The connection was lost.";
        }
        Dispatcher.UIThread.Post(() =>
        {
            if (!_sockets.Remove((vm, id))) return;
            connection.Socket.Dispose();
            vm.Socket(id, "close", why);
        });
    }

    private async Task<object?> SendSocketAsync(ModuleViewModel vm, int id, string text)
    {
        if (!_sockets.TryGetValue((vm, id), out var connection) || connection.Socket.State != WebSocketState.Open) throw new ModuleException("That connection isn't open.");
        var bytes = Encoding.UTF8.GetBytes(text);
        if (bytes.Length > MaxSocketMessage) throw new ModuleException("A message is at most 256 KB.");
        Limit($"socketsend:{vm.Id}", 600, TimeSpan.FromMinutes(1), "That's more than 600 messages in a minute.");
        await connection.Sending.WaitAsync();
        try
        {
            await connection.Socket.SendAsync(bytes, WebSocketMessageType.Text, true, connection.Stop.Token);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            throw new ModuleException("The connection was lost.");
        }
        finally
        {
            connection.Sending.Release();
        }
        return null;
    }

    private async Task<object?> CloseSocketAsync(ModuleViewModel vm, int id)
    {
        if (!_sockets.TryGetValue((vm, id), out var connection)) return null;
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            if (connection.Socket.State == WebSocketState.Open) await connection.Socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, limit.Token);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            // Closing anyway
        }
        connection.Stop.CancelAfter(TimeSpan.FromSeconds(3));
        return null;
    }

    /// <summary>A module stopped: its connections, menu rows, keys, Discord status, badge and changed icon go with it.</summary>
    internal void LetGo(ModuleViewModel vm)
    {
        foreach (var key in _sockets.Keys.Where(k => k.Module == vm).ToList())
            if (_sockets.Remove(key, out var connection))
            {
                connection.Stop.Cancel();
                connection.Socket.Dispose();
            }
        foreach (var key in _menus.Keys.Where(k => k.Module == vm).ToList()) _menus.Remove(key);
        if (_shortcuts.Remove(vm)) vm.ShowShortcuts(Array.Empty<ModuleShortcut>());
        foreach (var waiting in _messages.Values.Where(m => m.To == vm)) waiting.Answer.TrySetException(new ModuleException($"{vm.Name} stopped."));
        _services.Presence.SetFromModule(vm.Id, "", "");
        if (SidebarBadges.Remove("module:" + vm.Id) | SidebarIcons.Remove("module:" + vm.Id)) SidebarLabelsChanged?.Invoke();
    }

    // ------------------------------------------------------------ "network": files

    private async Task<object?> FetchBytesAsync(ModuleViewModel vm, string url)
    {
        var uri = SiteUrl(vm, url);
        Limit($"bytes:{vm.Id}", 60, TimeSpan.FromMinutes(1), "That's more than 60 files in a minute.");
        using var response = await Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead);
        var bytes = await ReadImageBytesAsync(response.Content) ?? throw new ModuleException("It's bigger than 5 MB.");
        vm.AddLog($"GET {uri.IdnHost}{uri.AbsolutePath} → {(int)response.StatusCode}");
        return new { status = (int)response.StatusCode, ok = response.IsSuccessStatusCode, type = response.Content.Headers.ContentType?.MediaType, base64 = Convert.ToBase64String(bytes) };
    }

    // Nothing that runs, or that Windows opens as a program
    private static readonly HashSet<string> DownloadKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".json", ".csv", ".md", ".log", ".toml", ".yml", ".yaml", ".properties", ".cfg", ".png", ".jpg", ".jpeg", ".webp", ".gif", ".mp4", ".webm", ".ogg", ".mp3", ".wav", ".pdf",
        ".zip", ".mrpack", ".litematic", ".schem", ".schematic", ".nbt", ".mcfunction",
    };

    private const long MaxDownload = 1024L * 1024 * 1024;

    /// <summary>A file from one of its sites, saved where the player picks, after they clicked for it.</summary>
    private async Task<object?> DownloadAsync(ModuleViewModel vm, string url, string name)
    {
        var uri = SiteUrl(vm, url);
        var suggested = string.Concat(ModuleViewModel.Clip(name.Length > 0 ? name : Path.GetFileName(uri.LocalPath), 80).Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        var kind = Path.GetExtension(suggested);
        if (!DownloadKinds.Contains(kind)) throw new ModuleException($"Modules can't download {(kind.Length > 0 ? kind : "that kind of")} files.");
        if (_services.MainWindow?.StorageProvider is not { } storage) return new { saved = false };
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = $"Save a file from {uri.IdnHost}", SuggestedFileName = suggested, DefaultExtension = kind.TrimStart('.'), ShowOverwritePrompt = true,
            FileTypeChoices = new[] { new FilePickerFileType(kind.TrimStart('.').ToUpperInvariant()) { Patterns = new[] { "*" + kind } } },
        });
        if (file?.TryGetLocalPath() is not { } target) return new { saved = false };
        // (The window lets any name be typed: what's saved is still the kind that was offered)
        if (!Path.GetExtension(target).Equals(kind, StringComparison.OrdinalIgnoreCase)) target += kind;
        var temp = target + ".part";
        try
        {
            using var response = await Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead);
            if (!response.IsSuccessStatusCode) throw new ModuleException($"{uri.IdnHost} answered with an error ({(int)response.StatusCode}).");
            var total = await Task.Run(async () =>
            {
                await using var from = await response.Content.ReadAsStreamAsync();
                await using var to = File.Create(temp);
                var buffer = new byte[81920];
                long size = 0;
                int read;
                while ((read = await from.ReadAsync(buffer)) > 0)
                {
                    if ((size += read) > MaxDownload) throw new ModuleException("It's bigger than 1 GB.");
                    await to.WriteAsync(buffer.AsMemory(0, read));
                }
                return size;
            });
            await Core.Security.MalwareGuard.ReadyAsync(CancellationToken.None);
            if (Core.Security.MalwareGuard.Find(Core.Mods.ModSource.Modrinth, null, await Task.Run(() => Core.Util.Hashing.Sha1File(temp))) is { } malware)
                throw new ModuleException($"Modgrade found malware in it ({malware.Title}), so it wasn't saved.");
            File.Move(temp, target, overwrite: true);
            vm.AddLog($"Downloaded {Path.GetFileName(target)} from {uri.IdnHost}, where you chose");
            return new { saved = true, name = Path.GetFileName(target), size = total };
        }
        finally
        {
            try { File.Delete(temp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    // ------------------------------------------------------------ "signin"

    private readonly HashSet<string> _signingIn = new();

    /// <summary>
    /// Signing in to a service on one of the module's sites: OAuth with PKCE, in the player's own browser, so neither the
    /// module nor Modal ever sees a password. The answer comes back to this PC only (a one-use address on localhost), is
    /// checked to belong to this very request, and Modal swaps it for the token itself.
    /// </summary>
    private async Task<object?> SignInAsync(ModuleViewModel vm, JsonElement o)
    {
        var authorize = SiteUrl(vm, Prop(o, "authorize") ?? "");
        var token = SiteUrl(vm, Prop(o, "token") ?? "");
        var client = Prop(o, "clientId") ?? "";
        var scope = Prop(o, "scope") ?? "";
        if (client.Length is 0 or > 300 || scope.Length > 1000) throw new ModuleException("Signing in needs { authorize, token, clientId, scope }.");
        if (!_signingIn.Add(vm.Id)) throw new ModuleException("It's already signing in.");
        try
        {
            Limit($"signin:{vm.Id}", 3, TimeSpan.FromMinutes(1), "It can ask you to sign in 3 times a minute.");
            var allowed = await ConsentAsync(vm, new ModuleConsentViewModel(vm, new(LucideIconKind.UserRound, AskPicture.Website), $"Sign in at {authorize.IdnHost}?",
                $"The module {vm.Name} is sending you to this website. Modal isn't, and hasn't checked it. Once you've signed in there, the module gets a key to use the service as you, not your password.",
                new[] { new ModuleConsentDetail("Site", authorize.IdnHost), new ModuleConsentDetail("Asks for", scope.Length > 0 ? ModuleViewModel.Clip(scope, 200) : "The basics") }, "Open website",
                warning: "Be careful there. Only sign in if you trust the website and this module.") { DenyText = "Stay in Modal" }, overIts: true);
            if (!allowed) throw new ModuleException("You said no.");

            static string Random(int bytes) => Url(RandomNumberGenerator.GetBytes(bytes));
            static string Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            var (verifier, state) = (Random(48), Random(24));
            // (A port of the module's choosing when the service only knows one address; otherwise any free one)
            var port = o.TryGetProperty("port", out var p) && p.TryGetInt32(out var wanted) && wanted is >= 1024 and <= 65535 ? wanted : 0;
            using var listener = new TcpListener(IPAddress.Loopback, port);
            try { listener.Start(); }
            catch (SocketException) { throw new ModuleException($"Something else on this PC is using port {port}."); }
            var redirect = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/callback";
            var query = new Dictionary<string, string>
            {
                ["response_type"] = "code", ["client_id"] = client, ["redirect_uri"] = redirect, ["state"] = state,
                ["code_challenge"] = Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))), ["code_challenge_method"] = "S256",
            };
            if (scope.Length > 0) query["scope"] = scope;
            _openWebsite(authorize.GetLeftPart(UriPartial.Path) + "?" + string.Join("&", query.Select(q => $"{Uri.EscapeDataString(q.Key)}={Uri.EscapeDataString(q.Value)}")));
            vm.AddLog("Signing in at " + authorize.IdnHost);

            string code;
            try
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                code = await Task.Run(() => ModuleSignIn.WaitForCodeAsync(listener, state, limit.Token));
            }
            catch (OperationCanceledException)
            {
                throw new ModuleException("Nobody signed in within 5 minutes.");
            }
            using var response = await Client.PostAsync(token, new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = redirect, ["client_id"] = client, ["code_verifier"] = verifier,
            }));
            var answer = await ReadImageBytesAsync(response.Content) ?? throw new ModuleException("The answer was far too big.");
            if (!response.IsSuccessStatusCode) throw new ModuleException($"{token.IdnHost} didn't accept the sign-in ({(int)response.StatusCode}).");
            using var doc = JsonDocument.Parse(answer);
            var access = Prop(doc.RootElement, "access_token") ?? throw new ModuleException($"{token.IdnHost} gave no key back.");
            vm.AddLog("Signed in at " + authorize.IdnHost);
            _services.MainWindow?.Activate();
            return new
            {
                accessToken = access,
                refreshToken = Prop(doc.RootElement, "refresh_token"),
                expiresIn = doc.RootElement.TryGetProperty("expires_in", out var e) && e.ValueKind == JsonValueKind.Number ? e.GetDouble() : (double?)null,
                scope = Prop(doc.RootElement, "scope"),
            };
        }
        finally
        {
            _signingIn.Remove(vm.Id);
        }
    }

    // ------------------------------------------------------------ a module's own updates

    /// <summary>Looks once a day by itself, for this module (off unless the player turns it on: its site sees their IP address).</summary>
    internal bool ChecksDaily(string id) => Settings.ModuleUpdateChecks.ContainsKey(id);

    internal void SetChecksDaily(ModuleViewModel vm, bool on)
    {
        if (on) Settings.ModuleUpdateChecks.TryAdd(vm.Id, DateTimeOffset.MinValue);
        else Settings.ModuleUpdateChecks.Remove(vm.Id);
        _services.Settings.Save();
        if (on) _ = CheckForUpdateAsync(vm, quiet: true);
    }

    /// <summary>The daily looks, a little after Modal opened and then every few hours.</summary>
    private void WatchForUpdates()
    {
        async void Look()
        {
            foreach (var vm in Items.Where(m => !m.IsDev && m.Manifest.Updates is not null).ToList())
                if (Settings.ModuleUpdateChecks.TryGetValue(vm.Id, out var last) && DateTimeOffset.Now - last > TimeSpan.FromHours(20)) await CheckForUpdateAsync(vm, quiet: true);
        }
        DispatcherTimer.RunOnce(Look, TimeSpan.FromSeconds(40));
        DispatcherTimer.Run(() => { Look(); return true; }, TimeSpan.FromHours(4));
    }

    /// <summary>
    /// Asks the address in its module.json what its newest version is ({"version": "1.2.0", "url": "https://…"}). A newer
    /// one is downloaded and shown in the same window as any module being added: nothing changes until the player allows it.
    /// </summary>
    internal async Task CheckForUpdateAsync(ModuleViewModel vm, bool quiet)
    {
        if (vm.Manifest.Updates is not { } address || vm.IsDev) return;
        try
        {
            var bytes = await FetchPublicAsync(new Uri(address), 64 * 1024);
            using var doc = JsonDocument.Parse(bytes);
            var version = Prop(doc.RootElement, "version") ?? "";
            if (Settings.ModuleUpdateChecks.ContainsKey(vm.Id))
            {
                Settings.ModuleUpdateChecks[vm.Id] = DateTimeOffset.Now;
                _services.Settings.Save();
            }
            if (!ModuleVersions.IsNewer(version, vm.Version))
            {
                if (!quiet) Toasts.Success($"{vm.Name} is up to date", vm.Version);
                return;
            }
            var url = Prop(doc.RootElement, "url");
            if (!ModuleManifest.IsSiteAddress(url)) throw new ModuleException("Its update doesn't say where to get it.");
            async Task Get()
            {
                try
                {
                    var source = await DownloadModuleAsync(new Uri(url!));
                    if (source.Manifest.Id != vm.Id) throw new ModuleException("What its site offers is a different module.");
                    if (!ModuleVersions.IsNewer(source.Manifest.Version, vm.Version)) throw new ModuleException("What its site offers isn't newer.");
                    await InstallAsync(source);
                }
                catch (Exception ex) when (ex is ModuleException or HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException or JsonException)
                {
                    Toasts.Error($"Couldn't update {vm.Name}", ex is TaskCanceledException ? "Its site took too long to answer." : ex.Message);
                }
            }
            if (quiet) Toasts.Show(ToastKind.Info, $"{vm.Name} {ModuleViewModel.Clip(version, 24)} is out", $"You have {vm.Version}.", "See it", () => _ = Get());
            else await Get();
        }
        catch (Exception ex) when (ex is ModuleException or HttpRequestException or TaskCanceledException or IOException or JsonException or SocketException)
        {
            vm.AddLog("Couldn't look for an update: " + ex.Message);
            if (!quiet) Toasts.Error($"Couldn't look for an update of {vm.Name}", ex is JsonException ? "Its site answered with something Modal can't read." : ex is TaskCanceledException ? "Its site took too long to answer." : ex.Message);
        }
    }

    private static async Task<ModuleSource> DownloadModuleAsync(Uri url)
    {
        var bytes = await FetchPublicAsync(url, 10 * 1024 * 1024);
        var path = Path.Combine(Path.GetTempPath(), "modal-update-" + Guid.NewGuid().ToString("N") + ModuleStore.Extension);
        try
        {
            await File.WriteAllBytesAsync(path, bytes);
            return await Task.Run(() => ModuleCatalog.RefuseImpostor(ModuleStore.ReadPackage(path)));
        }
        finally
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    /// <summary>A file from the public internet, following a few redirects (GitHub's downloads are), each checked the same.</summary>
    private static async Task<byte[]> FetchPublicAsync(Uri url, int max)
    {
        for (var hop = 0; hop < 5; hop++)
        {
            if (!ModuleManifest.IsSiteAddress(url.AbsoluteUri)) throw new ModuleException("It leads somewhere that isn't an https:// site.");
            using var response = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } next)
            {
                url = new Uri(url, next);
                continue;
            }
            if (!response.IsSuccessStatusCode) throw new ModuleException($"{url.IdnHost} answered with an error ({(int)response.StatusCode}).");
            await using var stream = await response.Content.ReadAsStreamAsync();
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk)) > 0)
            {
                if (buffer.Length + read > max) throw new ModuleException("It's far bigger than it should be.");
                buffer.Write(chunk, 0, read);
            }
            return buffer.ToArray();
        }
        throw new ModuleException("It keeps leading somewhere else.");
    }
}
