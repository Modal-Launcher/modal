using System.Text.RegularExpressions;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Core.Mods;
using Modal.Services;

namespace Modal.ViewModels.Pages;

/// <summary>
/// CurseForge's key, asked for in its tab: pasting one checks it straight away (no button to find), a key copied in
/// the browser is offered on coming back, it can be shown to check it, and a wrong one says what to do about it.
/// The key is checked with CurseForge, then kept encrypted on this PC.
/// </summary>
public sealed partial class DiscoverViewModel
{
    /// <summary>What CurseForge for Studios' keys look like (a bcrypt-style string). Only used to offer and to explain.</summary>
    [GeneratedRegex(@"^\$2a\$10\$[./A-Za-z0-9]{53}\z")]
    private static partial Regex KeyShape();

    /// <summary>A key long enough to be a whole one is checked this long after the typing stops (a paste: at once).</summary>
    private static readonly TimeSpan CheckDelay = TimeSpan.FromMilliseconds(600);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KeyHint), nameof(CanConnectKey))]
    private string _curseForgeKeyInput = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KeyHint), nameof(CanConnectKey))]
    private bool _isValidatingKey;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KeyHint), nameof(HasKeyError))]
    private string? _keyError;

    /// <summary>The key shows as typed (to check it against CurseForge's page) instead of as dots.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KeyRevealTip))]
    private bool _isKeyRevealed;

    public string KeyRevealTip => IsKeyRevealed ? "Hide the key" : "Show the key";

    /// <summary>A CurseForge key found on the clipboard, offered with a click; null when there isn't one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCopiedKey), nameof(CopiedKeyEnding), nameof(KeyHint))]
    private string? _copiedKey;

    private DispatcherTimer? _keyCheck;
    private bool _watchingClipboard;
    private int _keyAttempt;

    public bool HasKeyError => KeyError is not null;
    public bool HasCopiedKey => CopiedKey is not null;
    public bool CanConnectKey => !IsValidatingKey && CurseForgeKeyInput.Trim().Length > 0;

    /// <summary>The copied key's last four, so it can be told apart without showing it.</summary>
    public string CopiedKeyEnding => CopiedKey is { Length: > 4 } key ? "ending " + key[^4..] : "";

    /// <summary>The quiet line under the field when nothing's wrong.</summary>
    public string? KeyHint => HasKeyError || HasCopiedKey ? null
        : IsValidatingKey ? "Checking it with CurseForge…"
        : "Checked as soon as it's in. Kept encrypted on this PC, and only ever sent to CurseForge.";

    partial void OnCurseForgeKeyInputChanged(string value)
    {
        KeyError = null;
        _keyCheck?.Stop();
        var key = value.Trim();
        if (key.Length > 0) CopiedKey = null; // something's in the field: the offer's done its job
        if (KeyShape().IsMatch(key))
        {
            _ = CheckKeyAsync(); // a whole key arrived (pasted): no need to wait
            return;
        }
        if (key.Length < 40) return;
        _keyCheck ??= new DispatcherTimer(CheckDelay, DispatcherPriority.Background, (_, _) =>
        {
            _keyCheck!.Stop();
            _ = CheckKeyAsync();
        });
        _keyCheck.Start();
    }

    /// <summary>The console's window is open (its button waits, so there aren't two).</summary>
    [ObservableProperty] private bool _isGettingKey;

    /// <summary>
    /// "Get a key": the console in a window of Modal's own that goes to API keys once you're signed in and brings
    /// the key back by itself. Where that window can't run (or Google won't sign in inside it), the browser.
    /// </summary>
    [RelayCommand]
    private async Task OpenCurseForgeConsoleAsync()
    {
        if (IsGettingKey) return;
        if (_services.MainWindow is not { } owner || !CurseForgeKeyWindow.IsAvailable())
        {
            OpenConsoleInBrowser();
            return;
        }
        IsGettingKey = true;
        KeyError = null;
        try
        {
            var result = await CurseForgeKeyWindow.GetKeyAsync(owner, Path.Combine(_services.Paths.Cache, "curseforge-console"));
            switch (result.Outcome)
            {
                case CurseForgeKeyWindow.Outcome.Key:
                    _services.MainWindow?.Activate();
                    CurseForgeKeyInput = result.Key!; // checked as it lands
                    break;
                case CurseForgeKeyWindow.Outcome.UseBrowser:
                    OpenConsoleInBrowser();
                    _services.Toasts.Info("Google wants your browser for this",
                        "CurseForge opened there instead. Copy your key on its API keys page and come back: Modal offers to paste it.");
                    break;
                default:
                    _ = LookForCopiedKeyAsync(); // copied before closing it
                    break;
            }
        }
        catch (Exception)
        {
            OpenConsoleInBrowser();
        }
        finally
        {
            IsGettingKey = false;
        }
    }

    [RelayCommand]
    private void OpenConsoleInBrowser() => Platform.OpenUrl(CurseForgeConsoleUrl + "#/api-keys");

    /// <summary>Leaving the field (a click elsewhere, Tab) checks what's in it, as Enter does.</summary>
    public void KeyFieldLeft()
    {
        _keyCheck?.Stop();
        if (CurseForgeKeyInput.Trim().Length > 0 && !IsValidatingKey && !HasKeyError) _ = CheckKeyAsync();
    }

    [RelayCommand]
    private void ToggleKeyRevealed() => IsKeyRevealed = !IsKeyRevealed;

    [RelayCommand]
    private void UseCopiedKey()
    {
        if (CopiedKey is not { } key) return;
        CopiedKey = null;
        CurseForgeKeyInput = key; // checked as it lands
    }

    [RelayCommand]
    private void UseModrinth()
    {
        if (SelectedCategory.Type == ContentType.World) SelectedCategory = Categories[0];
        SelectedSource = Modrinth;
    }

    /// <summary>Connect (and Enter in the field): checks what's there now.</summary>
    [RelayCommand]
    private async Task SaveCurseForgeKeyAsync()
    {
        _keyCheck?.Stop();
        if (CurseForgeKeyInput.Trim().Length == 0)
        {
            KeyError = "Paste your key into the box first.";
            return;
        }
        await CheckKeyAsync();
    }

    private async Task CheckKeyAsync()
    {
        var key = CurseForgeKeyInput.Trim();
        if (key.Length == 0 || IsValidatingKey && key == _checking) return;
        var attempt = ++_keyAttempt;
        _checking = key;
        IsValidatingKey = true;
        KeyError = null;
        try
        {
            var problem = await CurseForgeClient.ValidateKeyAsync(key);
            if (attempt != _keyAttempt) return; // the field changed while it was being checked
            if (problem is not null)
            {
                // A refusal of something that isn't shaped like a key at all: say what a key looks like.
                KeyError = problem.StartsWith("CurseForge didn't accept", StringComparison.Ordinal) && !KeyShape().IsMatch(key)
                    ? "That doesn't look like a CurseForge key. Keys are 60 characters starting with $2a$10$; copy it again from the API keys page."
                    : problem;
                return;
            }
            _services.Settings.CurseForgeApiKey = key;
            CurseForgeKeyInput = "";
            IsKeyRevealed = false;
            UpdateKeyState();
            _services.Toasts.Success("CurseForge connected", "Your key is saved on this PC. Change it any time in Settings › Mod platforms.");
            Search();
        }
        finally
        {
            if (attempt == _keyAttempt) IsValidatingKey = false;
        }
    }

    private string? _checking;

    // ------------------------------------------------------------ a key copied in the browser

    /// <summary>
    /// While the key's asked for, coming back to Modal (from the browser, where it was copied) looks at the clipboard
    /// for one. It's only read here, on this PC, and only offered: nothing is filled in or sent until it's clicked.
    /// </summary>
    private void WatchForCopiedKey()
    {
        if (!_watchingClipboard && _services.MainWindow is { } window)
        {
            _watchingClipboard = true;
            window.Activated += (_, _) =>
            {
                if (NeedsCurseForgeKey) _ = LookForCopiedKeyAsync();
            };
        }
        _ = LookForCopiedKeyAsync();
    }

    private async Task LookForCopiedKeyAsync()
    {
        if (_services.IsDemo || CurseForgeKeyInput.Trim().Length > 0 || _services.MainWindow?.Clipboard is not { } clipboard) return;
        try
        {
            var text = (await clipboard.TryGetTextAsync())?.Trim();
            CopiedKey = text is not null && KeyShape().IsMatch(text) ? text : null;
        }
        catch
        {
            CopiedKey = null; // another app holding the clipboard: no offer this time
        }
    }
}
