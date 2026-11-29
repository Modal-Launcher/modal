using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Core.Discord;
using Modal.Core.Settings;
using Modal.Services;

namespace Modal.ViewModels.Pages;

/// <summary>Settings › Discord: the activity status, what it says (while playing, and on each of Modal's screens), and a preview.</summary>
public sealed partial class SettingsViewModel
{
    /// <summary>The server the preview pretends to be on, to show what the [ … {server}] parts do.</summary>
    private const string SampleServer = "play.example.net";

    private DiscordPresenceSettings D => S.Discord;

    /// <summary>Typing changes the status a moment after it stops (Discord takes about one change every few seconds).</summary>
    private DispatcherTimer? _discordTyping;

    [ObservableProperty] private bool _discordEnabled;
    [ObservableProperty] private string _discordDetails = "";
    [ObservableProperty] private string _discordState = "";
    [ObservableProperty] private bool _discordShowElapsed;
    [ObservableProperty] private bool _discordShowWhileIdle;
    [ObservableProperty] private string _discordIdleText = "";

    /// <summary>The preview shows the lines as if on a server.</summary>
    [ObservableProperty] private bool _previewOnServer;

    /// <summary>The words that can go in the lines, for the hint under them.</summary>
    public string DiscordWords => string.Join("  ", PresenceText.Words.Select(w => "{" + w + "}"));

    /// <summary>Modal's screens, each with a line of its own (empty: the one for anywhere).</summary>
    public IReadOnlyList<DiscordScreenText> DiscordScreens { get; private set; } = Array.Empty<DiscordScreenText>();

    private static readonly (string Key, string Title)[] Screens =
    {
        ("home", "Home"), ("instances", "Instances"), ("discover", "Discover"), ("skins", "Skins"),
        ("screenshots", "Screenshots"), ("servers", "My servers"), ("settings", "Settings"),
    };

    private void LoadDiscord()
    {
        DiscordEnabled = D.Enabled;
        DiscordDetails = D.Details;
        DiscordState = D.State;
        DiscordShowElapsed = D.ShowElapsed;
        DiscordShowWhileIdle = D.ShowWhileIdle;
        DiscordIdleText = D.IdleText;
        DiscordScreens = Screens
            .Select(s => new DiscordScreenText(s.Key, s.Title, D.ScreenTexts.GetValueOrDefault(s.Key) ?? "", OnScreenTextChanged))
            .ToList();
        foreach (var screen in DiscordScreens) screen.Refresh(D.IdleText);
        OnPropertyChanged(nameof(DiscordScreens));
    }

    // ------------------------------------------------------------ changes

    partial void OnDiscordEnabledChanged(bool value) => Change(() => D.Enabled = value, now: true);
    partial void OnDiscordShowElapsedChanged(bool value) => Change(() => D.ShowElapsed = value, now: true);
    partial void OnDiscordShowWhileIdleChanged(bool value) => Change(() => D.ShowWhileIdle = value, now: true);
    partial void OnDiscordDetailsChanged(string value) => Change(() => D.Details = value);
    partial void OnDiscordStateChanged(string value) => Change(() => D.State = value);
    partial void OnDiscordIdleTextChanged(string value) => Change(() => D.IdleText = value);
    partial void OnPreviewOnServerChanged(bool value) => NotifyDiscord();

    private void OnScreenTextChanged(DiscordScreenText screen) => Change(() =>
    {
        if (string.IsNullOrWhiteSpace(screen.Text)) D.ScreenTexts.Remove(screen.Key);
        else D.ScreenTexts[screen.Key] = screen.Text;
    });

    private void Change(Action apply, bool now = false)
    {
        if (_loading)
        {
            NotifyDiscord();
            return;
        }
        apply();
        NotifyDiscord();
        Save();
        if (now)
        {
            _discordTyping?.Stop();
            _services.Presence.Refresh();
            return;
        }
        _discordTyping ??= new DispatcherTimer(TimeSpan.FromSeconds(1.2), DispatcherPriority.Background, (_, _) => FlushDiscordText());
        _discordTyping.Stop();
        _discordTyping.Start();
    }

    /// <summary>Typing stopped (or Settings closed mid-word): Discord gets the new lines.</summary>
    private void FlushDiscordText()
    {
        if (_discordTyping is not { IsEnabled: true }) return;
        _discordTyping.Stop();
        _services.Presence.Refresh();
    }

    [RelayCommand]
    private void ResetDiscordLines()
    {
        DiscordDetails = DiscordPresenceSettings.DefaultDetails;
        DiscordState = DiscordPresenceSettings.DefaultState;
        DiscordIdleText = DiscordPresenceSettings.DefaultIdle;
        foreach (var screen in DiscordScreens) screen.Text = "";
    }

    private void OnPresenceChanged() => NotifyDiscord();

    private void NotifyDiscord()
    {
        foreach (var name in new[]
                 {
                     nameof(DiscordStatusText), nameof(DiscordStatusIsGood), nameof(DiscordStatusIsProblem), nameof(PreviewDetails),
                     nameof(PreviewState), nameof(HasPreviewDetails), nameof(HasPreviewState), nameof(PreviewIdleText), nameof(PreviewInstanceNote),
                 })
            OnPropertyChanged(name);
        foreach (var screen in DiscordScreens) screen.Refresh(D.IdleText);
    }

    // ------------------------------------------------------------ status

    public string DiscordStatusText => _services.Presence.Status switch
    {
        PresenceStatus.Connected => _services.Presence.StatusDetail is { } name ? $"Connected to Discord as {name}" : "Connected to Discord",
        PresenceStatus.Waiting => "Discord isn't open. Your status shows once it is.",
        PresenceStatus.Refused => "Discord didn't accept it: " + (_services.Presence.StatusDetail ?? "no reason given"),
        _ => "",
    };

    public bool DiscordStatusIsGood => DiscordEnabled && _services.Presence.Status == PresenceStatus.Connected;
    public bool DiscordStatusIsProblem => DiscordEnabled && _services.Presence.Status is not (PresenceStatus.Connected or PresenceStatus.Off);

    // ------------------------------------------------------------ preview

    /// <summary>The game the preview uses: the one running, else the one played last.</summary>
    private InstanceViewModel? PreviewInstance =>
        _services.InstanceStore.All.FirstOrDefault(i => i.IsRunning)
        ?? _services.InstanceStore.All.OrderByDescending(i => i.Model.Config.LastPlayed ?? DateTimeOffset.MinValue).FirstOrDefault();

    private (string? Details, string? State) PreviewLines =>
        PreviewInstance is { } instance ? _services.Presence.Preview(instance, PreviewOnServer ? SampleServer : null) : default;

    public string? PreviewDetails => PreviewLines.Details;
    public string? PreviewState => PreviewLines.State;
    public bool HasPreviewDetails => PreviewDetails is not null;
    public bool HasPreviewState => PreviewState is not null;

    /// <summary>What it says here (Settings is open, so its line or the one for anywhere).</summary>
    public string? PreviewIdleText => _services.Presence.IdleLine("settings", Translation.Text("Settings"));

    public string PreviewInstanceNote => PreviewInstance is { } instance
        ? $"Shown with {instance.Name}{(instance.IsRunning ? ", running now" : ", your last played")}."
        : "Make an instance to see it with a game.";
}

/// <summary>One of Modal's screens in Settings › Discord, with what the status says while you're on it.</summary>
public sealed partial class DiscordScreenText : ObservableObject
{
    private readonly Action<DiscordScreenText> _changed;

    public DiscordScreenText(string key, string title, string text, Action<DiscordScreenText> changed)
    {
        Key = key;
        Title = title;
        _text = text;
        _changed = changed;
    }

    public string Key { get; }
    public string Title { get; }

    /// <summary>Its own line; empty says what's written for anywhere.</summary>
    [ObservableProperty] private string _text;

    /// <summary>The line for anywhere, shown faintly in an empty box: what this screen says as it is.</summary>
    [ObservableProperty] private string _fallback = "";

    partial void OnTextChanged(string value) => _changed(this);

    public void Refresh(string anywhere) => Fallback = anywhere;
}
