using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using CommunityToolkit.Mvvm.Input;
using Modal.Core.Legal;
using Modal.Services;

namespace Modal.ViewModels.Dialogs;

/// <summary>One of the Terms' main points: what it's about, and the point.</summary>
public sealed record TermsPoint(string Label, string Text);

/// <summary>
/// The Terms of Use. After an update it asks for them again: it can't be dismissed, and the ways on are agreeing or
/// closing Modal. It says what changed since they last agreed. Opened from Settings › About or the welcome tour, it's
/// just there to read.
/// </summary>
public sealed partial class TermsViewModel : DialogViewModel
{
    private readonly AppServices _services;
    private readonly string? _agreedVersion;

    public TermsViewModel(AppServices services, bool asks)
    {
        _services = services;
        Asks = asks;
        _agreedVersion = services.Settings.Current.TermsVersion;
        Changes = asks ? Terms.Current.ChangesSince(_agreedVersion) ?? Array.Empty<TermsChange>() : Array.Empty<TermsChange>();
    }

    /// <summary>It has to be answered; otherwise it's only being read.</summary>
    public bool Asks { get; }

    public override bool CanDismiss => !Asks;

    /// <summary>Nothing opens over it but the critical update's lock: that one is about their safety.</summary>
    public override bool Locks => Asks && !CriticalUpdate.IsBlocking;

    /// <summary>In short: what they mean for someone who plays. Also in the welcome tour.</summary>
    public static IReadOnlyList<TermsPoint> MainPoints { get; } = new TermsPoint[]
    {
        new("Minecraft", "You need a Microsoft account that owns Java Edition"),
        new("Mods", "Other people make them, so check what you install"),
        new("Your data", "Modal sends us no analytics or crash reports"),
        new("Your worlds", "Keep backups, because Modal comes without a guarantee"),
    };

    public IReadOnlyList<TermsPoint> Points => MainPoints;

    public string Intro => Asks
        ? $"Modal was updated to {Core.Net.ModalHttp.ShownVersion}. Please agree to the Terms of Use to keep using it."
        : VersionText;

    public static string VersionText
        => $"Version {Terms.Current.Version}, in effect since {Day(Terms.Current.Effective)}";

    /// <summary>What the versions since the one they agreed to changed.</summary>
    public IReadOnlyList<TermsChange> Changes { get; }

    public bool HasChanges => Changes.Count > 0;

    public bool IsUnchanged => Asks && _agreedVersion == Terms.Current.Version;

    internal static string Day(DateTime day) => Formatting.Date(day, d => d.Long, "d MMMM yyyy");

    [RelayCommand]
    private void Agree()
    {
        TermsGate.Agree(_services);
        Close(true);
    }

    [RelayCommand]
    private static void CloseModal()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) desktop.Shutdown();
    }
}
