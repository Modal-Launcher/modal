using System.Collections.ObjectModel;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Core.Security;
using Modal.Services;

namespace Modal.ViewModels.Pages;

/// <summary>
/// Settings › Game › Hidden features: a code unlocks a feature that isn't shown otherwise (announced elsewhere, for
/// whoever wants it). Unlocked stays unlocked. The first: <see cref="PackCheck"/>, a check of a pack for the
/// "minecraft2shell" font exploit.
/// </summary>
public sealed partial class SettingsViewModel
{
    /// <summary>The codes, and what each unlocks.</summary>
    private static readonly Dictionary<string, string> Codes = new(StringComparer.Ordinal)
    {
        ["614173"] = PackCheck,
    };

    private const string PackCheck = "pack-check";

    /// <summary>What's typed in the code box.</summary>
    [ObservableProperty]
    private string _hiddenCode = "";

    /// <summary>What the last code did ("Unlocked: …", or that it doesn't unlock anything).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHiddenCodeMessage))]
    private string? _hiddenCodeMessage;

    [ObservableProperty]
    private bool _hiddenCodeFailed;

    public bool HasHiddenCodeMessage => HiddenCodeMessage is not null;

    public bool IsPackCheckUnlocked => S.UnlockedFeatures.Contains(PackCheck);

    partial void OnHiddenCodeChanged(string value)
    {
        HiddenCodeMessage = null;
        HiddenCodeFailed = false;
    }

    [RelayCommand]
    private void EnterHiddenCode()
    {
        var code = HiddenCode.Trim();
        if (code.Length == 0) return;
        if (!Codes.TryGetValue(code, out var feature))
        {
            HiddenCodeFailed = true;
            HiddenCodeMessage = "That code doesn't unlock anything.";
            return;
        }
        var isNew = !S.UnlockedFeatures.Contains(feature);
        if (isNew)
        {
            S.UnlockedFeatures.Add(feature);
            Save();
        }
        HiddenCode = "";
        HiddenCodeMessage = isNew ? "Unlocked: the minecraft2shell pack check." : "You've already unlocked this.";
        OnPropertyChanged(nameof(IsPackCheckUnlocked));
    }

    // ------------------------------------------------------------ the pack check

    /// <summary>A file is being dragged over Settings while the pack check is open.</summary>
    [ObservableProperty]
    private bool _isPackDropTarget;

    [ObservableProperty]
    private bool _isCheckingPack;

    /// <summary>The packs checked, newest first.</summary>
    public ObservableCollection<PackCheckResult> PackResults { get; } = new();

    public bool HasPackResults => PackResults.Count > 0;


    [RelayCommand]
    private async Task ChoosePackAsync()
    {
        var storage = _services.MainWindow?.StorageProvider;
        if (storage is null) return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Check a pack",
            AllowMultiple = true,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("Packs, modpacks and mods") { Patterns = new[] { "*.zip", "*.mrpack", "*.jar", "*.ttf", "*.otf" } },
            },
        });
        var paths = files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        if (paths.Count > 0) await CheckPacksAsync(paths);
    }

    /// <summary>Files (or folders) dropped on the pack check: each is looked through, one after another.</summary>
    public async Task CheckPacksAsync(IReadOnlyList<string> paths)
    {
        if (IsCheckingPack) return;
        IsCheckingPack = true;
        try
        {
            foreach (var path in paths)
            {
                PackCheckResult result;
                if (!PackScanner.CanScan(path))
                {
                    result = PackCheckResult.NotAPack(Path.GetFileName(path.TrimEnd('/', '\\')));
                }
                else
                {
                    try
                    {
                        result = PackCheckResult.From(await Task.Run(() => PackScanner.Scan(path)));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                    {
                        result = PackCheckResult.Unreadable(Path.GetFileName(path.TrimEnd('/', '\\')), ex.Message);
                    }
                }
                PackResults.Insert(0, result);
            }
            OnPropertyChanged(nameof(HasPackResults));
        }
        finally
        {
            IsCheckingPack = false;
        }
    }

    [RelayCommand]
    private void ClearPackResults()
    {
        PackResults.Clear();
        OnPropertyChanged(nameof(HasPackResults));
    }
}

/// <summary>How a checked pack came out, in words for the list under the drop box.</summary>
public sealed class PackCheckResult
{
    public required string Name { get; init; }

    /// <summary>"clear" (no fonts at all), "fonts" (fonts, all built like fonts), "warning" (a font built wrong), "error".</summary>
    public required string Verdict { get; init; }

    public required string Title { get; init; }
    public required string Detail { get; init; }

    /// <summary>The fonts found (the odd ones first), one line each.</summary>
    public IReadOnlyList<string> Lines { get; init; } = Array.Empty<string>();

    public bool IsClear => Verdict == "clear";
    public bool IsFonts => Verdict == "fonts";
    public bool IsWarning => Verdict == "warning";
    public bool IsError => Verdict == "error";
    public bool HasLines => Lines.Count > 0;

    public UI.Icons.LucideIconKind Icon => Verdict switch
    {
        "clear" => UI.Icons.LucideIconKind.ShieldCheck,
        "fonts" => UI.Icons.LucideIconKind.Shield,
        "warning" => UI.Icons.LucideIconKind.ShieldAlert,
        _ => UI.Icons.LucideIconKind.FileX,
    };

    private const int MaxLines = 12;

    public static PackCheckResult From(PackScanResult scan)
    {
        if (!scan.HasFonts)
            return new PackCheckResult
            {
                Name = scan.Name, Verdict = "clear",
                Title = "No minecraft2shell here",
                Detail = "There are no TrueType or OpenType fonts in it, and the exploit needs one.",
            };

        var lines = scan.Fonts
            .OrderByDescending(f => f.IsMalformed).ThenByDescending(f => f.IsUsedByFontSettings).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .Select(f => f.IsMalformed ? $"{f.Path}: {f.Problem}" : f.IsUsedByFontSettings ? $"{f.Path} (loaded by a font setting)" : f.Path)
            .ToList();
        if (lines.Count > MaxLines) lines = lines.Take(MaxLines).Append(Translation.Text($"and {scan.Fonts.Count - MaxLines} more") ?? "").ToList();

        if (scan.MalformedCount > 0)
            return new PackCheckResult
            {
                Name = scan.Name, Verdict = "warning",
                Title = scan.MalformedCount == 1 ? "A font in it is built wrong" : $"{scan.MalformedCount} fonts in it are built wrong",
                Detail = "That's often how a minecraft2shell font looks. Don't use this pack in another launcher, and tell whoever shared it. Modal's patched FreeType keeps you safe while you play in Modal.",
                Lines = lines,
            };

        return new PackCheckResult
        {
            Name = scan.Name, Verdict = "fonts",
            Title = scan.Fonts.Count == 1 ? "It has a font, and it looks normal" : $"It has {scan.Fonts.Count} fonts, and they look normal",
            Detail = "Nothing points to minecraft2shell, but fonts are where it hides, so only use packs from people you trust. Modal loads every font with Mojang's patched FreeType either way.",
            Lines = lines,
        };
    }

    public static PackCheckResult NotAPack(string name) => new()
    {
        Name = name, Verdict = "error",
        Title = "Not something this can check",
        Detail = "Drop a resource pack, a modpack (.mrpack or .zip), a mod (.jar) or a font.",
    };

    public static PackCheckResult Unreadable(string name, string why) => new()
    {
        Name = name, Verdict = "error",
        Title = "Couldn't open it",
        Detail = why,
    };
}
