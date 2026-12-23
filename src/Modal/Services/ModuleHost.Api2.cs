using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Avalonia.Threading;
using Modal.Core.Modules;
using Modal.Core.Util;
using Modal.ViewModels;
using Modal.ViewModels.Dialogs;
using Modal.ViewModels.Pages;

namespace Modal.Services;

/// <summary>
/// Module API 2: what each module was allowed (and the switches to change that), the install pop-up, modules' own
/// pop-ups, pages and Discover tabs, the internet (only its sites, only once agreed, never this PC's network), and
/// reaching into instances. Every call from a sandbox is checked here against what the player allowed.
/// </summary>
public sealed partial class ModuleHost
{
    // ------------------------------------------------------------ what each module may do

    /// <summary>
    /// What it may do: what the player left on; a folder in developer mode, all it asks; one with nothing saved (added
    /// before API 2, or its settings lost), only what never needed a warning.
    /// </summary>
    internal IReadOnlyCollection<string> GrantsOf(ModuleViewModel vm)
    {
        // A folder being written: everything it asks for, and of what's "optional", what was said yes to
        if (vm.IsDev) return vm.Manifest.Permissions.Concat(vm.Manifest.Optional.Where(p => Settings.ModuleGrants.TryGetValue(vm.Id, out var yes) && yes.Contains(p))).ToList();
        // (Saved before API 4, some under their old names)
        if (Settings.ModuleGrants.TryGetValue(vm.Id, out var granted)) return granted.Select(ModuleManifest.Current).OfType<string>().Distinct().ToList();
        return vm.Manifest.Permissions.Where(p => !ModuleConsent.IsRisky(p)).ToList();
    }

    /// <summary>A switch in its row: saved, and it starts again with that.</summary>
    internal void SetGrant(ModuleViewModel vm, string permission, bool on)
    {
        if (vm.IsDev) return;
        var granted = Settings.ModuleGrants[vm.Id] = GrantsOf(vm).ToList();
        if (on == granted.Contains(permission)) return;
        if (on) granted.Add(permission);
        else granted.Remove(permission);
        _services.Settings.Save();
        vm.AddLog((on ? "Allowed: " : "Taken away: ") + permission);
        if (vm.IsRunning) Start(vm);
        SurfacesChanged();
    }

    private static string AgreementOf(ModuleManifest m) => m.Id + " " + string.Join(",", m.Network);

    /// <summary>The player agreed to its sites (as they are now: a new site means asking again).</summary>
    internal bool IsNetworkAgreed(string id) =>
        Find(id) is { } vm && (vm.IsDev || Settings.ModuleNetworkAgreed.Contains(AgreementOf(vm.Manifest)));

    internal void AgreeNetwork(ModuleViewModel vm)
    {
        var entry = AgreementOf(vm.Manifest);
        if (Settings.ModuleNetworkAgreed.Contains(entry)) return;
        Settings.ModuleNetworkAgreed.RemoveAll(e => e.StartsWith(vm.Id + " ", StringComparison.Ordinal));
        Settings.ModuleNetworkAgreed.Add(entry);
        _services.Settings.Save();
        vm.AddLog("You agreed to its sites: " + vm.Hosts);
    }

    // ------------------------------------------------------------ adding: the pop-up

    /// <summary>
    /// The pop-up in the middle of Modal: what it is, what it asks for (each with a switch), Deny or Allow. Settings, if
    /// it was open, comes back afterwards on Modules.
    /// </summary>
    public async Task InstallAsync(ModuleSource source)
    {
        var fromSettings = _services.Dialogs.Current is SettingsViewModel;
        var dialog = new ModuleInstallViewModel(source, Find(source.Manifest.Id));
        var grants = await _services.Dialogs.ShowAsync<List<string>>(dialog);
        if (grants is not null)
        {
            try
            {
                var replaced = Find(source.Manifest.Id)?.Version;
                var vm = Add(source, grants);
                if (replaced is not null) Toasts.Success($"{vm.Name} updated to {vm.Version}");
                else if (vm.IsSupported) Toasts.Success($"{vm.Name} added", vm.Manifest.Permissions.All(vm.Has)
                    ? "It's on. Turn it off in Settings › Modules any time."
                    : "It's on, without the permissions you left off. Change them in Settings › Modules any time.");
                else Toasts.Info($"{vm.Name} added", "It stays off until Modal can run it.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Toasts.Error("Couldn't add that module", ex.Message);
            }
        }
        if (fromSettings) (_services.Navigator as MainWindowViewModel)?.OpenSettings("Modules");
    }

    // ------------------------------------------------------------ pages and Discover tabs

    /// <summary>A module's page or Discover tab came or went (it started, stopped, or was allowed or not).</summary>
    public event Action? SurfacesUpdated;

    internal void SurfacesChanged() => Dispatcher.UIThread.Post(() => SurfacesUpdated?.Invoke());

    // ------------------------------------------------------------ pop-ups

    private readonly Dictionary<string, ModuleViewModel.Limiter> _popupLimits = new();
    private readonly Queue<ModulePopupViewModel> _popupQueue = new();
    private bool _watchingDialogs;

    /// <summary>
    /// A module's pop-up, shown when nothing else is (never over another dialog): at most 3 a minute each, unless it comes
    /// from you clicking one of its buttons, which has no limit.
    /// </summary>
    internal void ShowPopup(ModuleViewModel vm, int id, ModulePopup popup, bool fromClick = false)
    {
        if (!vm.IsRunning || !vm.Has("popup")) return;
        if (!fromClick)
        {
            if (!_popupLimits.TryGetValue(vm.Id, out var limit)) _popupLimits[vm.Id] = limit = new ModuleViewModel.Limiter(3, TimeSpan.FromMinutes(1));
            if (limit.Take() != ModuleViewModel.Limiter.Result.Yes || _popupQueue.Count >= 5)
            {
                vm.AddLog("Pop-up left out: at most 3 a minute");
                vm.PopupClosed(id);
                return;
            }
        }
        _popupQueue.Enqueue(new ModulePopupViewModel(vm, id, popup));
        if (!_watchingDialogs)
        {
            _watchingDialogs = true;
            _services.Dialogs.CurrentChanged += current =>
            {
                if (current is null) Dispatcher.UIThread.Post(ShowNextPopup, DispatcherPriority.Background);
            };
        }
        ShowNextPopup();
    }

    private readonly List<ModulePopupViewModel> _openPopups = new();

    /// <summary>A pop-up that's open (or waiting its turn), as its module has it now; null closes it.</summary>
    internal void RedrawPopup(ModuleViewModel vm, int id, ModulePopup? popup)
    {
        if (_openPopups.Concat(_popupQueue).FirstOrDefault(p => ReferenceEquals(p.Module, vm) && p.Id == id) is not { } open) return;
        if (popup is not null) open.Show(popup);
        else if (ReferenceEquals(_services.Dialogs.Current, open)) open.Dismiss();
        else open.IsDropped = true;
    }

    private void ShowNextPopup()
    {
        if (_services.Dialogs.Current is not null) return;
        while (_popupQueue.TryDequeue(out var next))
        {
            if (!next.Module.IsRunning) continue;
            if (next.IsDropped) { next.Module.PopupClosed(next.Id); continue; }
            _ = ShowPopupAsync(next);
            return;
        }
    }

    private async Task ShowPopupAsync(ModulePopupViewModel popup)
    {
        if (!popup.WasShown) popup.Module.AddLog("pop-up: " + popup.Title);
        popup.WasShown = true;
        if (!_openPopups.Contains(popup)) _openPopups.Add(popup);
        await _services.Dialogs.ShowAsync(popup);
        if (popup.IsAside) return; // (Modal is asking something, and it comes back)
        _openPopups.Remove(popup);
        popup.Module.PopupClosed(popup.Id);
    }

    // ------------------------------------------------------------ the internet

    private readonly Dictionary<string, ModuleViewModel.Limiter> _requestLimits = new();
    private const int MaxResponseBytes = 2 * 1024 * 1024;
    private const int MaxRequestBytes = 256 * 1024;

    /// <summary>
    /// Modules' own client: no proxy (it would be a way onto this network), no following redirects (they could lead to
    /// another site), and every connection checked to be to the public internet (a site's name can point at this PC or
    /// the router, and change between looking up and connecting).
    /// </summary>
    private static readonly HttpClient Client = new(NewHandler()) { Timeout = TimeSpan.FromSeconds(15) };

    private static SocketsHttpHandler NewHandler() => new()
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        ConnectCallback = async (context, ct) =>
        {
            var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct);
            if (addresses.Length == 0 || addresses.Any(a => !ModuleNetwork.IsPublic(a)))
                throw new HttpRequestException($"{context.DnsEndPoint.Host} isn't on the public internet.");
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        },
    };

    private static readonly HashSet<string> AllowedHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "accept", "accept-language", "authorization", "content-type", "if-none-match", "if-modified-since",
    };

    /// <summary>A request from a module: checked now (what fails here, it hears at once), sent and answered later.</summary>
    internal void Http(ModuleViewModel vm, int id, string method, string url, string headersJson, string? body)
    {
        vm.Used("network");
        if (!vm.Has("network")) throw new ModuleException("It wasn't allowed to connect to the internet.");
        if (!IsNetworkAgreed(vm.Id))
            throw new ModuleException($"You haven't agreed to its sites yet: open its {(vm.Manifest.Discover is not null ? "tab in Discover" : "page")} first.");
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length > 0 || !uri.IsDefaultPort)
            throw new ModuleException($"\"{ModuleViewModel.Clip(url, 80)}\" isn't an https:// address.");
        if (!vm.Manifest.Network.Contains(uri.IdnHost, StringComparer.OrdinalIgnoreCase))
            throw new ModuleException($"{uri.IdnHost} isn't one of the sites in its module.json ({vm.Hosts}).");
        if (method is not ("GET" or "POST" or "PUT" or "PATCH" or "DELETE")) throw new ModuleException("Only GET, POST, PUT, PATCH and DELETE requests are allowed.");
        if (body is not null && Encoding.UTF8.GetByteCount(body) > MaxRequestBytes) throw new ModuleException("That request is bigger than 256 KB.");
        lock (_requestLimits)
        {
            if (!_requestLimits.TryGetValue(vm.Id, out var limit)) _requestLimits[vm.Id] = limit = new ModuleViewModel.Limiter(60, TimeSpan.FromMinutes(1));
            if (limit.Take() != ModuleViewModel.Limiter.Result.Yes) throw new ModuleException("That's more than 60 requests in a minute.");
        }
        Dictionary<string, string>? headers;
        try
        {
            headers = JsonSerializer.Deserialize<Dictionary<string, string>>(headersJson);
        }
        catch (JsonException)
        {
            headers = null;
        }
        _ = SendAsync(vm, id, method, uri, headers ?? new(), body);
    }

    /// <summary>An address's path for the module's activity: long parts are often keys (a webhook's is), so they aren't written down.</summary>
    private static string PathForLog(Uri uri) => string.Join('/', uri.AbsolutePath.Split('/').Select(part => part.Length > 32 ? "…" : part));

    private static async Task SendAsync(ModuleViewModel vm, int id, string method, Uri uri, Dictionary<string, string> headers, string? body)
    {
        try
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), uri);
            request.Headers.UserAgent.ParseAdd($"Modal/{Core.Net.ModalHttp.LauncherVersion}");
            request.Headers.UserAgent.ParseAdd($"(module {vm.Id})");
            var contentType = "application/json";
            foreach (var (name, value) in headers)
            {
                if (!AllowedHeaders.Contains(name) && !name.StartsWith("x-", StringComparison.OrdinalIgnoreCase) || value.Length > 2000) continue;
                if (name.Equals("content-type", StringComparison.OrdinalIgnoreCase)) contentType = value;
                else request.Headers.TryAddWithoutValidation(name, value);
            }
            if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, MediaTypeHeaderValue.TryParse(contentType, out var type) ? type.MediaType! : "application/json");
            using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            await using var stream = await response.Content.ReadAsStreamAsync();
            var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk)) > 0)
            {
                buffer.Write(chunk, 0, read);
                if (buffer.Length > MaxResponseBytes) throw new HttpRequestException("The answer was bigger than 2 MB.");
            }
            var text = Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
            Dispatcher.UIThread.Post(() => vm.AddLog($"{method} {uri.IdnHost}{PathForLog(uri)} → {(int)response.StatusCode}"));
            vm.CompleteHttp(id, true, JsonSerializer.Serialize(new { status = (int)response.StatusCode, text }));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or SocketException)
        {
            var why = ex is TaskCanceledException ? "It took longer than 15 seconds." : ex.Message;
            Dispatcher.UIThread.Post(() => vm.AddLog($"{method} {uri.IdnHost}{PathForLog(uri)} failed: {why}"));
            vm.CompleteHttp(id, false, why);
        }
    }

    private static readonly Dictionary<string, Avalonia.Media.Imaging.Bitmap> Images = new();
    private static readonly Queue<string> ImageOrder = new();
    private const int MaxImageBytes = 5 * 1024 * 1024;
    private const int MaxImages = 200; // (a list of an instance's mods, each with its picture, fits)

    /// <summary>
    /// A picture a module shows (its page, its results): only from its own sites, once agreed, through the same client as
    /// its requests (5 MB at most). The last few dozen are kept.
    /// </summary>
    internal static async Task<Avalonia.Media.Imaging.Bitmap?> LoadImageAsync(ModuleViewModel vm, string url, int width)
    {
        // A screenshot or a world's icon on this PC: Modal shows it, the module only ever had its name
        if (url.StartsWith("screenshot:", StringComparison.Ordinal) || url.StartsWith("world:", StringComparison.Ordinal)
            || url.StartsWith("skin:", StringComparison.Ordinal))
            return AppServices.Current?.Modules.LocalImagePath(vm, url) is { } local ? await LocalImageAsync(local, width) : null;
        // A picture it brought with it
        if (url.StartsWith("asset:", StringComparison.Ordinal)) return await AssetImageAsync(vm, url["asset:".Length..], width);
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort) return null;
        // Its own sites once agreed; with "platforms", the pictures Modrinth and CurseForge show for what it looked up
        var own = vm.Has("network") && !vm.NeedsNetworkAgreement && vm.Manifest.Network.Contains(uri.IdnHost, StringComparer.OrdinalIgnoreCase);
        var platform = vm.Has("platforms") && PlatformImageHosts.Contains(uri.IdnHost);
        if (!own && !platform) return null;
        var key = $"{url}|{width}";
        if (Images.TryGetValue(key, out var cached)) return cached;
        try
        {
            using var response = await Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead);
            if (!response.IsSuccessStatusCode) return null;
            var bytes = await ReadImageBytesAsync(response.Content);
            if (bytes is null) return null;
            var bitmap = await Task.Run(() => Avalonia.Media.Imaging.Bitmap.DecodeToWidth(new MemoryStream(bytes), Math.Clamp(width, 16, 1600)));
            Images[key] = bitmap;
            ImageOrder.Enqueue(key);
            while (ImageOrder.Count > MaxImages && ImageOrder.TryDequeue(out var old)) Images.Remove(old);
            return bitmap;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or SocketException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private static readonly HashSet<string> PlatformImageHosts = new(StringComparer.OrdinalIgnoreCase) { "cdn.modrinth.com", "media.forgecdn.net" };

    private static async Task<Avalonia.Media.Imaging.Bitmap?> AssetImageAsync(ModuleViewModel vm, string name, int width)
    {
        if (vm.Source.File(name) is not { } bytes) return null;
        var key = $"asset:{vm.Id}/{name}|{width}|{bytes.Length}|{vm.Version}";
        if (!vm.IsDev && Images.TryGetValue(key, out var cached)) return cached;
        try
        {
            var bitmap = await Task.Run(() => Avalonia.Media.Imaging.Bitmap.DecodeToWidth(new MemoryStream(bytes), Math.Clamp(width, 16, 1600)));
            if (!vm.IsDev)
            {
                Images[key] = bitmap;
                ImageOrder.Enqueue(key);
                while (ImageOrder.Count > MaxImages && ImageOrder.TryDequeue(out var old)) Images.Remove(old);
            }
            return bitmap;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private static async Task<Avalonia.Media.Imaging.Bitmap?> LocalImageAsync(string path, int width)
    {
        var key = $"{path}|{width}|{File.GetLastWriteTimeUtc(path).Ticks}";
        if (Images.TryGetValue(key, out var cached)) return cached;
        try
        {
            if (new FileInfo(path).Length > 32 * 1024 * 1024) return null;
            var bitmap = await Task.Run(() =>
            {
                using var file = File.OpenRead(path);
                return Avalonia.Media.Imaging.Bitmap.DecodeToWidth(file, Math.Clamp(width, 16, 1600));
            });
            Images[key] = bitmap;
            ImageOrder.Enqueue(key);
            while (ImageOrder.Count > MaxImages && ImageOrder.TryDequeue(out var old)) Images.Remove(old);
            return bitmap;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Reads at most 5 MB, stopping as soon as a chunk would pass the limit (chunked answers have no length).</summary>
    internal static async Task<byte[]?> ReadImageBytesAsync(HttpContent content)
    {
        if (content.Headers.ContentLength > MaxImageBytes) return null;
        await using var stream = await content.ReadAsStreamAsync();
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk)) > 0)
        {
            if (buffer.Length + read > MaxImageBytes) return null;
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    // ------------------------------------------------------------ instances

    private sealed record InstanceInfo(string Id, string Name, string Version, string Loader, string? LoaderVersion, int MemoryMb,
        double PlaytimeMinutes, DateTimeOffset? LastPlayed, string GameDirectory, int? WindowWidth, int? WindowHeight, string? ModpackProject, bool Running);

    /// <summary>The instances as they were last on screen (made on the UI thread, read from the sandboxes').</summary>
    private volatile IReadOnlyList<InstanceInfo> _instances = Array.Empty<InstanceInfo>();

    private void WatchInstances()
    {
        _services.InstanceStore.All.CollectionChanged += (_, _) => SnapInstances();
        _services.InstanceStore.Changed += SnapInstances;
        _services.InstanceStore.Changed += ModsMayHaveChanged;
        SnapInstances();
    }

    /// <summary>Takes the instances as they are now (a game started or stopped, one was added or changed).</summary>
    private void SnapInstances() => Dispatcher.UIThread.Post(() =>
        {
            _instances = _services.InstanceStore.All.Select(i => new InstanceInfo(i.Id, i.Name, i.GameVersion, i.LoaderName,
                i.Model.Config.LoaderVersion, i.Model.Config.MemoryMb ?? Settings.MemoryMb, i.Model.Config.PlaytimeSeconds / 60.0,
                i.Model.Config.LastPlayed, i.Model.GameDirectory, i.Model.Config.WindowWidth, i.Model.Config.WindowHeight, i.Model.Config.ModpackProjectId, i.IsRunning)).ToList();
        });

    private InstanceInfo InstanceFor(ModuleViewModel vm, string id, params string[] permissions)
    {
        var permission = permissions.FirstOrDefault(vm.Has) ?? throw new ModuleException($"It wasn't allowed \"{permissions[0]}\".");
        vm.Used(permission);
        return _instances.FirstOrDefault(i => i.Id == id && vm.Sees(id)) ?? throw new ModuleException($"There's no instance \"{ModuleViewModel.Clip(id, 40)}\".");
    }

    internal string InstancesJson(ModuleViewModel vm)
    {
        if (!vm.Has("instances.read")) throw new ModuleException("It wasn't allowed to see your instances.");
        vm.Used("instances.read");
        return JsonSerializer.Serialize(_instances.Where(i => vm.Sees(i.Id)).Select(i => new
        {
            id = i.Id,
            name = i.Name,
            version = i.Version,
            loader = i.Loader,
            loaderVersion = i.LoaderVersion,
            memoryMb = i.MemoryMb,
            playtimeMinutes = Math.Round(i.PlaytimeMinutes),
            lastPlayed = i.LastPlayed?.ToString("o"),
            mods = Mods(i.GameDirectory),
            windowWidth = i.WindowWidth,
            windowHeight = i.WindowHeight,
            modpack = i.ModpackProject,
            running = i.Running,
        }));

        static IEnumerable<string> Mods(string game)
        {
            var folder = Path.Combine(game, "mods");
            return Directory.Exists(folder)
                ? Directory.EnumerateFiles(folder, "*.jar").Select(Path.GetFileName).OfType<string>().Order(StringComparer.OrdinalIgnoreCase).Take(1000).ToList()
                : new List<string>();
        }
    }

    internal string ReadFile(ModuleViewModel vm, string id, string path) => ModuleFiles.Read(InstanceFor(vm, id, "instances.files").GameDirectory, path);

    internal void WriteFile(ModuleViewModel vm, string id, string path, string text)
    {
        var instance = InstanceFor(vm, id, "instances.files");
        ModuleFiles.Write(instance.GameDirectory, path, text);
        Dispatcher.UIThread.Post(() => vm.AddLog($"Wrote {path} in {instance.Name}"));
    }

    internal string ListFiles(ModuleViewModel vm, string id, string folder) =>
        JsonSerializer.Serialize(ModuleFiles.List(InstanceFor(vm, id, "instances.files").GameDirectory, folder));

    private readonly Dictionary<string, ModuleViewModel.Limiter> _launchLimits = new();

    /// <summary>Starts an instance as Play does, saying so (a module never starts a game quietly), at most once in 30 seconds.</summary>
    internal void Launch(ModuleViewModel vm, string id)
    {
        var instance = InstanceFor(vm, id, "instances.play");
        lock (_launchLimits)
        {
            if (!_launchLimits.TryGetValue(vm.Id, out var limit)) _launchLimits[vm.Id] = limit = new ModuleViewModel.Limiter(1, TimeSpan.FromSeconds(30));
            if (limit.Take() != ModuleViewModel.Limiter.Result.Yes) throw new ModuleException("It can start a game at most once in 30 seconds.");
        }
        Dispatcher.UIThread.Post(() =>
        {
            if (_services.InstanceStore.All.FirstOrDefault(i => i.Id == id) is not { } target) return;
            vm.AddLog($"Started {instance.Name}");
            Toasts.Info($"{vm.Name} is starting {target.Name}");
            _ = _services.Sessions.LaunchAsync(target);
        });
    }

    internal void SetMemory(ModuleViewModel vm, string id, double megabytes)
    {
        var instance = InstanceFor(vm, id, "instances.edit", "instances.play");
        if (!double.IsFinite(megabytes)) throw new ModuleException("Memory is a number of megabytes.");
        var mb = (int)Math.Clamp(Math.Round(megabytes / 256) * 256, 512, Math.Max(1024, OsInfo.TotalMemoryMb - 1024));
        Dispatcher.UIThread.Post(() =>
        {
            if (_services.InstanceStore.All.FirstOrDefault(i => i.Id == id) is not { } target) return;
            target.Model.Config.MemoryMb = mb;
            _services.Instances.Save(target.Model);
            target.Refresh();
            vm.AddLog($"Set {instance.Name}'s memory to {mb} MB");
            Toasts.Info($"{vm.Name} gave {target.Name} {mb / 1024.0:0.##} GB of memory");
        });
    }
}
