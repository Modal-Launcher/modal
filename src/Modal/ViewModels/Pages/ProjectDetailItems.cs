using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Core.Mods;
using Modal.Services;
using Modal.UI.Icons;

namespace Modal.ViewModels.Pages;

/// <summary>A row of the Versions tab. Clicking it opens the version; its Install button installs that version.</summary>
public sealed partial class VersionRowViewModel : ObservableObject
{
    private readonly ProjectDetailViewModel _owner;
    private string? _plainChangelog;

    private readonly IReadOnlyList<string>? _gameOrder;

    /// <param name="gameOrder">Every Minecraft version, newest first (Mojang's list), for ranges and ordering; null when unknown.</param>
    public VersionRowViewModel(ProjectDetailViewModel owner, ProjectVersion version, bool compatible, IReadOnlyList<string>? gameOrder = null)
    {
        _owner = owner;
        Version = version;
        IsCompatible = compatible;
        _gameOrder = gameOrder;
    }

    public ProjectVersion Version { get; }
    public string Name => Version.Name;
    public string Channel => Version.Channel switch { "beta" => "Beta", "alpha" => "Alpha", _ => "Release" };
    public bool IsRelease => Version.Channel == "release";
    public bool IsBeta => Version.Channel == "beta";
    public bool IsAlpha => Version.Channel == "alpha";
    public bool IsCompatible { get; }

    /// <summary>
    /// Up to three as they are ("1.21, 1.21.1"). More: a range when they're every release from one to another
    /// ("1.16 – 1.21.4"), otherwise all of them newest first, for the row to cut short ("1.21.4, 1.20.6, 1.19.2, …").
    /// </summary>
    public string GameVersionsText
    {
        get
        {
            var games = Version.GameVersions;
            if (games.Count <= 3) return string.Join(", ", games);
            return Range(games) ?? string.Join(", ", NewestFirst(games));
        }
    }

    /// <summary>"1.16 – 1.21.4" when the versions are exactly the releases between two, with nothing missing or extra.</summary>
    private string? Range(IReadOnlyList<string> games)
    {
        if (_gameOrder is null) return null;
        var releases = _gameOrder.Where(IsReleaseId).ToList(); // newest first
        var at = games.Distinct().Select(g => releases.IndexOf(g)).ToList();
        if (at.Any(i => i < 0)) return null;
        var (newest, oldest) = (at.Min(), at.Max());
        return oldest - newest + 1 == at.Count ? $"{releases[oldest]} – {releases[newest]}" : null;
    }

    private static bool IsReleaseId(string id) => Regex.IsMatch(id, @"^\d+(\.\d+){1,2}$");

    private IEnumerable<string> NewestFirst(IReadOnlyList<string> games)
    {
        if (_gameOrder is null) return games.Reverse(); // Modrinth and CurseForge list them oldest first
        int Place(string g) { var i = -1; for (var n = 0; n < _gameOrder.Count; n++) if (_gameOrder[n] == g) { i = n; break; } return i < 0 ? int.MaxValue : i; }
        return games.Select((g, i) => (g, i)).OrderBy(x => Place(x.g)).ThenByDescending(x => x.i).Select(x => x.g);
    }

    public string LoadersText => string.Join(", ", Version.Loaders.Select(Formatting.Platform));

    /// <summary>"1.21.1, 1.21.2  ·  Fabric, Quilt"</summary>
    public string SupportText => string.Join("  ·  ", new[] { GameVersionsText, LoadersText }.Where(s => s.Length > 0));

    /// <summary>Three loaders at most ("Fabric, Forge, Paper +10"): with every one a plugin runs on, nothing else fitted.</summary>
    private string ShortLoadersText => Version.Loaders.Count <= 3 ? LoadersText
        : string.Join(", ", Version.Loaders.Take(3).Select(Formatting.Platform)) + $" +{Version.Loaders.Count - 3}";

    // The row shows the support line in two parts, so a long version list is what gets cut short, never the loaders.
    public string SupportLead => GameVersionsText.Length > 0 ? GameVersionsText : LoadersText;
    public string SupportTail => GameVersionsText.Length > 0 && LoadersText.Length > 0 ? "  ·  " + ShortLoadersText : "";
    public bool HasSupport => SupportLead.Length > 0;

    /// <summary>Every Minecraft version and loader, for the tooltip of a line that may be cut short.</summary>
    public string SupportTip => string.Join("\n", new[]
    {
        Version.GameVersions.Count > 0 ? "Minecraft " + string.Join(", ", Version.GameVersions) : "",
        LoadersText,
    }.Where(s => s.Length > 0));

    private string Downloads => Version.Downloads == 1 ? "1 download" : Formatting.Count(Version.Downloads) + " downloads";

    public string Details => string.Join("  ·  ", new[] { DetailsLead, SizeText }.Where(s => s.Length > 0));

    // The details line in two parts: when space runs out, the size goes before anything is cut.
    public string DetailsLead => string.Join("  ·  ", new[]
    {
        Version.Published is { } p ? Formatting.Relative(p) : null,
        Version.Downloads > 0 ? Downloads : null,
    }.Where(s => s is not null));

    private string SizeText => Version.Size > 0 ? Formatting.Bytes(Version.Size) : "";
    public string DetailsSize => DetailsLead.Length > 0 && SizeText.Length > 0 ? "  ·  " + SizeText : "";
    public string DetailsFirst => DetailsLead.Length > 0 ? DetailsLead : SizeText;
    public bool HasDetails => DetailsFirst.Length > 0;

    // Where a search matched the changelog: the surrounding text, with the match in bold.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSnippet))]
    private string? _snippetMatch;

    [ObservableProperty] private string _snippetBefore = "";
    [ObservableProperty] private string _snippetAfter = "";

    public bool HasSnippet => SnippetMatch is not null;

    /// <summary>The changelog without Markdown/HTML markup, for searching and snippets.</summary>
    private string PlainChangelog => _plainChangelog ??= Plain(Version.Changelog ?? "");

    /// <summary>Whether the version matches a search, setting the changelog snippet when the changelog matched.</summary>
    internal bool Matches(string query)
    {
        SnippetMatch = null;
        if (query.Length == 0) return true;
        var meta = string.Join(' ', Version.Name, Version.VersionNumber, Version.FileName, string.Join(' ', Version.GameVersions),
            string.Join(' ', Version.Loaders), Channel);
        var inMeta = meta.Contains(query, StringComparison.CurrentCultureIgnoreCase);

        var text = PlainChangelog;
        var at = text.IndexOf(query, StringComparison.CurrentCultureIgnoreCase);
        if (at < 0) return inMeta;

        // The changelog line around the match, cut to a readable length.
        var lineStart = text.LastIndexOf('\n', Math.Max(0, at - 1)) + 1;
        var lineEnd = text.IndexOf('\n', at);
        if (lineEnd < 0) lineEnd = text.Length;
        var from = Math.Max(lineStart, at - 60);
        var to = Math.Min(lineEnd, at + query.Length + 90);
        SnippetBefore = (from > lineStart ? "…" : "") + text[from..at].TrimStart();
        SnippetMatch = text.Substring(at, query.Length);
        SnippetAfter = text[(at + query.Length)..to].TrimEnd() + (to < lineEnd ? "…" : "");
        return true;
    }

    private static string Plain(string markup)
    {
        var text = Regex.Replace(markup, @"<[^>]+>", " ");                 // HTML tags
        text = Regex.Replace(text, @"!?\[([^\]]*)\]\([^)]*\)", "$1");        // links and images → their text
        text = Regex.Replace(text, @"[*_`~]+", "");                          // emphasis and code marks
        text = Regex.Replace(text, @"(?m)^[ \t]*(?:[-+>#]+|\d+\.)[ \t]*", ""); // bullets, quotes, headings
        return System.Net.WebUtility.HtmlDecode(text);
    }

    [RelayCommand]
    private Task InstallAsync() => _owner.InstallVersionAsync(this);

    [RelayCommand]
    private void Open() => _owner.OpenVersion(this);
}

public sealed record GalleryItemViewModel(GalleryImage Image, int Index)
{
    public string Url => Image.Url;
    public string ThumbnailUrl => Image.ThumbnailUrl;
    public string? Title => Image.Title;
    public string? Description => Image.Description;
    /// <summary>All of it, for the tooltip of one cut short.</summary>
    public string Caption => string.Join("\n", new[] { Title, Description }.Where(s => !string.IsNullOrWhiteSpace(s)));
    public bool HasCaption => !string.IsNullOrWhiteSpace(Title) || !string.IsNullOrWhiteSpace(Description);
}

/// <param name="Tip">Shown when hovering the value (the full date behind "2 years ago").</param>
/// <param name="Url">Makes the value a link (the license's text).</param>
public sealed record InfoRow(LucideIconKind Icon, string Label, string Value, string? Tip = null, string? Url = null)
{
    public bool IsLink => Url is not null;
    public bool IsText => Url is null;

    public static InfoRow Date(LucideIconKind icon, string label, DateTimeOffset time)
        => new(icon, label, Formatting.Age(time), Formatting.FullDate(time));

    public string TipText => Tip ?? Value;
    public string LinkTip => Value + "\n" + Url;
}

public sealed record LinkRow(LucideIconKind Icon, string Label, string Url)
{
    /// <summary>Where it leads, and its name when that's long enough to be cut short.</summary>
    public string Tip => Label.Length > 28 ? Label + "\n" + Url : Url;
}

/// <summary>
/// A clickable chip in the Compatibility card (a Minecraft version, a platform or a release channel) that filters
/// the Versions tab.
/// </summary>
public sealed partial class FilterChip : ObservableObject
{
    private readonly Action<FilterChip> _toggle;

    public FilterChip(string label, Func<ProjectVersion, bool> matches, bool isClickable, Action<FilterChip> toggle, bool isSelected = false)
    {
        Label = label;
        Matches = matches;
        IsClickable = isClickable;
        _toggle = toggle;
        _isSelected = isSelected;
    }

    public string Label { get; }
    public bool IsClickable { get; }
    internal Func<ProjectVersion, bool> Matches { get; }

    [ObservableProperty] private bool _isSelected;

    [RelayCommand]
    private void Toggle() => _toggle(this);
}

/// <summary>A project another version needs (or can't run with), with a link to its page.</summary>
public sealed partial class DependencyViewModel(ProjectDetailViewModel owner, ModSearchHit hit, DependencyKind kind) : ObservableObject
{
    public ModSearchHit Hit { get; } = hit;
    public DependencyKind Kind { get; } = kind;
    public string Title => ProjectNames.Show(Hit.Title);
    public string? IconUrl => Hit.IconUrl;
    public bool HasNoIcon => Hit.IconUrl is null;
    public LucideIconKind PlaceholderIcon => DiscoverViewModel.IconFor(Hit.Type);
    public string KindText => Kind.ToString();
    public bool IsRequired => Kind == DependencyKind.Required;
    public bool IsIncompatible => Kind == DependencyKind.Incompatible;
    public bool IsOther => Kind is DependencyKind.Optional or DependencyKind.Embedded;

    [RelayCommand]
    private void Open() => owner.OpenDependency(Hit);
}

/// <summary>One version opened from the Versions tab: changelog, files, compatibility and dependencies.</summary>
public sealed partial class VersionDetailViewModel : ObservableObject
{
    public VersionDetailViewModel(VersionRowViewModel row)
    {
        Row = row;
        _changelogMarkdown = row.Version.Changelog;
    }

    public VersionRowViewModel Row { get; }
    public ProjectVersion Version => Row.Version;
    public string Name => Row.Name;
    public string Channel => Row.Channel;
    public bool IsRelease => Row.IsRelease;
    public bool IsBeta => Row.IsBeta;
    public bool IsAlpha => Row.IsAlpha;
    public bool IsCompatible => Row.IsCompatible;
    public IReadOnlyList<string> GameVersions => Version.GameVersions;
    public bool HasGameVersions => GameVersions.Count > 0;
    public IReadOnlyList<string> Loaders => Version.Loaders.Select(ProjectDetailViewModel.Capitalize).ToList();
    public bool HasLoaders => Loaders.Count > 0;

    public IReadOnlyList<InfoRow> Info => new[]
    {
        Version.VersionNumber is { Length: > 0 } number ? new InfoRow(LucideIconKind.Tag, "Version", number) : null,
        new InfoRow(LucideIconKind.Layers, "Channel", Channel),
        Version.Published is { } published ? InfoRow.Date(LucideIconKind.Calendar, "Published", published) : null,
        Version.Downloads > 0 ? new InfoRow(LucideIconKind.Download, "Downloads", Version.Downloads.ToString("N0")) : null,
        Version.FileName is { Length: > 0 } file ? new InfoRow(LucideIconKind.FileText, "File", file) : null,
        Version.Size > 0 ? new InfoRow(LucideIconKind.HardDrive, "Size", Formatting.Bytes(Version.Size)) : null,
    }.OfType<InfoRow>().ToList();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoChangelog))]
    private string? _changelogMarkdown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoChangelog))]
    private string? _changelogHtml;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoChangelog))]
    private bool _isLoadingChangelog = true;

    public bool HasNoChangelog => !IsLoadingChangelog && string.IsNullOrWhiteSpace(ChangelogMarkdown) && string.IsNullOrWhiteSpace(ChangelogHtml);

    public ObservableCollection<DependencyViewModel> Dependencies { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDependencies))]
    private bool _isLoadingDependencies;

    public bool HasDependencies => Dependencies.Count > 0 || IsLoadingDependencies;

    /// <summary>Fetches what the version list didn't include: a CurseForge changelog, dependency names and icons.</summary>
    internal async Task LoadAsync(ProjectDetailViewModel owner, IProjectDetailsProvider provider, string projectId)
    {
        var deps = Version.Dependencies ?? Array.Empty<VersionDependency>();
        IsLoadingDependencies = deps.Count > 0;

        var changelog = Version.Changelog is null
            ? CatchAsync(() => provider.GetChangelogAsync(projectId, Version.Id))
            : Task.FromResult<string?>(Version.Changelog);
        var projects = deps.Count > 0
            ? CatchAsync(() => provider.GetProjectsAsync(deps.Select(d => d.ProjectId).ToList()))
            : Task.FromResult<IReadOnlyList<ModSearchHit>?>(null);

        var text = await Pace.AtLeast(changelog, Pace.Skeleton);
        if (Version.Changelog is null) ChangelogHtml = text; // CurseForge serves HTML
        IsLoadingChangelog = false;

        var hits = await projects;
        if (hits is not null)
        {
            // Required first, then optional and embedded, incompatible last.
            foreach (var dep in deps.OrderBy(d => d.Kind switch { DependencyKind.Required => 0, DependencyKind.Incompatible => 3, _ => 1 }))
                if (hits.FirstOrDefault(h => h.ProjectId == dep.ProjectId) is { } hit)
                    Dependencies.Add(new DependencyViewModel(owner, hit, dep.Kind));
        }
        IsLoadingDependencies = false;
        OnPropertyChanged(nameof(HasDependencies));
    }

    private static async Task<T?> CatchAsync<T>(Func<Task<T>> work) where T : class?
    {
        try
        {
            return await Task.Run(work);
        }
        catch (Exception)
        {
            return null; // the version page works without these
        }
    }

    [RelayCommand]
    private Task InstallAsync() => Row.InstallCommand.ExecuteAsync(null);
}
