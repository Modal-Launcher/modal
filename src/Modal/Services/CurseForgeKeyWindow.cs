using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform;
using Avalonia.Threading;

namespace Modal.Services;

/// <summary>
/// CurseForge for Studios in a window of Modal's own, for getting a key: it opens on the console's sign-in, goes
/// straight to API keys once you're in, and as soon as a key shows on that page (or you copy it) hands it to Modal
/// and closes. Google won't always sign in inside an app's window; when it says so, the console opens in the
/// browser instead, and Modal still picks the key up when it's copied (see the Discover prompt).
/// </summary>
[SupportedOSPlatform("windows")]
[SupportedOSPlatform("macos")]
[SupportedOSPlatform("linux")]
public sealed partial class CurseForgeKeyWindow : IDisposable
{
    public const string ConsoleUrl = "https://console.curseforge.com/";
    private const string ApiKeysRoute = "#/api-keys";

    [GeneratedRegex(@"\$2a\$10\$[./A-Za-z0-9]{53}")]
    private static partial Regex KeyPattern();

    /// <summary>Google's refusal of a sign-in in an app's window.</summary>
    [GeneratedRegex(@"browser or app may not be secure|disallowed_useragent|Couldn.t sign you in", RegexOptions.IgnoreCase)]
    private static partial Regex GoogleRefusal();

    private readonly TopLevel _owner;
    private readonly string _dataFolder;
    private readonly TaskCompletionSource<Result> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private NativeWebDialog? _dialog;
    private DispatcherTimer? _watch;
    private bool _sentToKeys;
    private bool _reading;

    public enum Outcome { Key, Closed, UseBrowser }

    public sealed record Result(Outcome Outcome, string? Key = null);

    private CurseForgeKeyWindow(TopLevel owner, string dataFolder)
    {
        _owner = owner;
        _dataFolder = dataFolder;
    }

    /// <summary>
    /// Whether a page can be shown inside Modal here. On Windows that needs the Microsoft Edge WebView2 runtime, which
    /// ships with Windows 11 and almost every Windows 10 PC; without it Modal uses the browser.
    /// </summary>
    public static bool IsAvailable()
    {
        if (!OperatingSystem.IsWindows()) return true;
        const string key = @"Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
        foreach (var path in new[] { @"SOFTWARE\WOW6432Node\" + key, @"SOFTWARE\" + key })
        {
            foreach (var hive in new[] { Microsoft.Win32.Registry.LocalMachine, Microsoft.Win32.Registry.CurrentUser })
            {
                using var k = hive.OpenSubKey(path);
                if (k?.GetValue("pv") is string version && version.Length > 0 && version != "0.0.0.0") return true;
            }
        }
        return false;
    }

    /// <summary>Opens the console and waits: for a key, the window being closed, or Google turning the window down.</summary>
    /// <param name="dataFolder">The browser engine's own folder (kept, so you stay signed in to the console next time).</param>
    public static Task<Result> GetKeyAsync(TopLevel owner, string dataFolder)
    {
        var window = new CurseForgeKeyWindow(owner, dataFolder);
        window.Open();
        return window._done.Task;
    }

    private void Open()
    {
        var dialog = new NativeWebDialog { Title = "Get your CurseForge key" };
        dialog.EnvironmentRequested += (_, e) =>
        {
            if (e is WindowsWebView2EnvironmentRequestedEventArgs webView2) webView2.UserDataFolder = _dataFolder;
        };
        dialog.NavigationCompleted += (_, _) => _ = LookAsync();
        dialog.Closing += (_, _) => Finish(new Result(Outcome.Closed));
        _dialog = dialog;
        dialog.Show(_owner);
        dialog.Resize(1080, 760);
        dialog.Navigate(new Uri(ConsoleUrl));

        // The console is one page whose address changes without loading anything, so it's looked at every so often
        // too, not only when a page loads.
        _watch = new DispatcherTimer(TimeSpan.FromMilliseconds(700), DispatcherPriority.Background, (_, _) => _ = LookAsync());
        _watch.Start();
    }

    /// <summary>Where the page is, what it shows, and what's on the clipboard: a key there finishes it.</summary>
    private async Task LookAsync()
    {
        if (_dialog is not { } dialog || _reading || _done.Task.IsCompleted) return;
        _reading = true;
        try
        {
            if (await ClipboardKeyAsync() is { } copied)
            {
                Finish(new Result(Outcome.Key, copied));
                return;
            }

            var raw = await dialog.InvokeScript(
                "JSON.stringify({ href: location.href, text: (document.body ? document.body.innerText : '') + ' ' + " +
                "Array.from(document.querySelectorAll('input, textarea')).map(e => e.value).join(' ') })");
            if (raw is null || _done.Task.IsCompleted) return;
            var json = raw.StartsWith('"') ? JsonSerializer.Deserialize<string>(raw) ?? "" : raw;
            using var page = JsonDocument.Parse(json);
            var href = page.RootElement.GetProperty("href").GetString() ?? "";
            var text = page.RootElement.GetProperty("text").GetString() ?? "";

            if (KeyPattern().Match(text) is { Success: true } shown)
            {
                Finish(new Result(Outcome.Key, shown.Value));
                return;
            }
            if (href.Contains("accounts.google.com", StringComparison.OrdinalIgnoreCase) && GoogleRefusal().IsMatch(text))
            {
                Finish(new Result(Outcome.UseBrowser));
                return;
            }
            // Signed in (the console, past its sign-in pages): straight to the keys, once.
            if (!_sentToKeys && href.StartsWith(ConsoleUrl, StringComparison.OrdinalIgnoreCase)
                && !href.Contains("#/login", StringComparison.OrdinalIgnoreCase) && !href.Contains("#/signup", StringComparison.OrdinalIgnoreCase)
                && !href.Contains(ApiKeysRoute, StringComparison.OrdinalIgnoreCase) && !text.Contains("Please wait", StringComparison.Ordinal))
            {
                _sentToKeys = true;
                await dialog.InvokeScript($"location.hash = '{ApiKeysRoute}'");
            }
        }
        catch
        {
            // Mid-navigation, or the window going: the next look will do.
        }
        finally
        {
            _reading = false;
        }
    }

    /// <summary>A key copied while the window is open (the console's copy button).</summary>
    private async Task<string?> ClipboardKeyAsync()
    {
        if (_owner.Clipboard is not { } clipboard) return null;
        try
        {
            var text = (await clipboard.TryGetTextAsync())?.Trim();
            return text is not null && KeyPattern().Match(text) is { Success: true } m && m.Value.Length == text.Length ? text : null;
        }
        catch
        {
            return null;
        }
    }

    private void Finish(Result result)
    {
        if (!_done.TrySetResult(result)) return;
        Dispatcher.UIThread.Post(Dispose);
    }

    public void Dispose()
    {
        _watch?.Stop();
        _watch = null;
        if (_dialog is not { } dialog) return;
        _dialog = null;
        try { dialog.Close(); } catch { /* already closed */ }
        try { dialog.Dispose(); } catch { /* ignore */ }
    }
}
