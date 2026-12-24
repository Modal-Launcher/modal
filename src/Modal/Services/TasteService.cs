using Avalonia.Threading;
using Modal.Core;
using Modal.Core.Mods;
using Modal.Core.Recommendations;
using Modal.Core.Settings;

namespace Modal.Services;

/// <summary>
/// Notes what the player does that says something about their taste (opening, installing, searching, dismissing),
/// for "Recommended for you". Everything goes into <c>recommendations.json</c> on this PC and nowhere else; with
/// personalised recommendations off, nothing is noted at all. UI thread only.
/// </summary>
public sealed class TasteService
{
    private static readonly TimeSpan SaveDelay = TimeSpan.FromSeconds(2);

    private readonly string _path;
    private readonly SettingsStore _settings;
    private TasteProfile _profile;
    private readonly Dictionary<string, DateTimeOffset> _dismissedThisSession = new(StringComparer.Ordinal);
    private DispatcherTimer? _saveTimer;
    private bool _dirty;

    public TasteService(ModalPaths paths, SettingsStore settings)
    {
        _path = Path.Combine(paths.Root, "recommendations.json");
        _likesPath = Path.Combine(paths.Root, "likes.json");
        _settings = settings;
        _profile = IsPersonalized ? TasteProfile.Load(_path) : new TasteProfile();
        _likes = LoadLikes();
    }

    // ------------------------------------------------------------ likes

    private readonly string _likesPath;
    private readonly List<TasteEvent> _likes;

    /// <summary>
    /// Projects the player liked (the heart on a project's page), newest last. Kept in their own file: they're
    /// the player's choices rather than something learned, so "Forget what Modal learned" leaves them alone.
    /// </summary>
    public IReadOnlyList<TasteEvent> Likes => _likes;

    public bool IsLiked(string projectId) => _likes.Any(l => l.ProjectId == projectId);

    public void SetLiked(ModSearchHit hit, bool liked)
    {
        // (Held by another program as Modal started: the ones in it are here from now on)
        if (Core.Util.ModalJson.IsUnread(_likesPath)) _likes.InsertRange(0, LoadLikes().Where(saved => _likes.All(l => l.ProjectId != saved.ProjectId)).ToList());
        _likes.RemoveAll(l => l.ProjectId == hit.ProjectId);
        if (liked)
        {
            _likes.Add(new TasteEvent
            {
                Signal = TasteSignal.Like,
                At = DateTimeOffset.Now,
                ProjectId = hit.ProjectId,
                Type = hit.Type,
                Title = hit.Title,
                Author = hit.Author.Length > 0 ? hit.Author : null,
                Categories = hit.Categories.Take(8).ToList(),
                Text = hit.Description.Length > 240 ? hit.Description[..240] : hit.Description,
            });
        }
        try
        {
            Core.Util.ModalJson.WriteFile(_likesPath, _likes);
        }
        catch
        {
            // the like still counts for this session
        }
        Revision++; // the feed takes it into account next time Home opens
    }

    private List<TasteEvent> LoadLikes()
    {
        try
        {
            return Core.Util.ModalJson.ReadKeptList<TasteEvent>(_likesPath) ?? new();
        }
        catch
        {
            // held by another program: it's kept aside before the next like is saved over it
        }
        return new();
    }

    public bool IsPersonalized => _settings.Current.PersonalizedRecommendations;

    /// <summary>Goes up when something happened that should reshape the feed (an install, a reset).</summary>
    public int Revision { get; private set; }

    public void Viewed(ModSearchHit hit)
    {
        if (!IsPersonalized || hit.Source != ModSource.Modrinth) return;
        // Coming back to the same page within a few minutes is one look, not several.
        if (_profile.Events.LastOrDefault(e => e.ProjectId == hit.ProjectId && e.Signal == TasteSignal.View) is { } recent
            && DateTimeOffset.Now - recent.At < TimeSpan.FromMinutes(10))
        {
            recent.At = DateTimeOffset.Now;
            Changed();
            return;
        }
        Record(TasteSignal.View, hit);
    }

    public void Installed(ModSearchHit hit)
    {
        if (!IsPersonalized || hit.Source != ModSource.Modrinth) return;
        Record(TasteSignal.Install, hit);
        Revision++;
    }

    public void OpenedRecommendation(ModSearchHit hit)
    {
        if (IsPersonalized) Record(TasteSignal.Click, hit);
    }

    /// <summary>A Discover search. Typing "sod", "sodi", "sodium" in a row counts once, as "sodium".</summary>
    public void Searched(string query)
    {
        query = query.Trim();
        if (!IsPersonalized || query.Length < 3) return;
        if (query.Length > 60) query = query[..60];
        if (_profile.Events.LastOrDefault() is { Signal: TasteSignal.Search, Text: { } previous } last
            && DateTimeOffset.Now - last.At < TimeSpan.FromSeconds(45)
            && (query.StartsWith(previous, StringComparison.OrdinalIgnoreCase) || previous.StartsWith(query, StringComparison.OrdinalIgnoreCase)))
        {
            last.Text = query;
            last.At = DateTimeOffset.Now;
            Changed();
            return;
        }
        Add(new TasteEvent { Signal = TasteSignal.Search, At = DateTimeOffset.Now, Text = query });
    }

    public void VisitedCreator(string username)
    {
        if (!IsPersonalized || username.Length == 0) return;
        Add(new TasteEvent { Signal = TasteSignal.Creator, At = DateTimeOffset.Now, Author = username });
    }

    /// <summary>"Not interested": hidden from now on (for this session only when personalisation is off).</summary>
    public void Dismissed(ModSearchHit hit)
    {
        _dismissedThisSession[hit.ProjectId] = DateTimeOffset.Now;
        if (!IsPersonalized) return;
        _profile.Dismiss(hit.ProjectId, DateTimeOffset.Now);
        Record(TasteSignal.Dismiss, hit);
    }

    /// <summary>Undoes a dismissal.</summary>
    public void Undismissed(ModSearchHit hit)
    {
        _dismissedThisSession.Remove(hit.ProjectId);
        if (!_profile.Dismissed.Remove(hit.ProjectId)) return;
        var index = _profile.Events.FindLastIndex(e => e.Signal == TasteSignal.Dismiss && e.ProjectId == hit.ProjectId);
        if (index >= 0) _profile.Events.RemoveAt(index);
        Changed();
    }

    /// <summary>Recommendations that were on screen: ones scrolled past again and again make room for others.</summary>
    public void Seen(IEnumerable<string> projectIds)
    {
        if (!IsPersonalized) return;
        var now = DateTimeOffset.Now;
        foreach (var id in projectIds) _profile.Seen(id, now);
        Changed();
    }

    /// <summary>A copy to rank with (on another thread), including this session's dismissals.</summary>
    public TasteProfile Snapshot()
    {
        var copy = IsPersonalized ? _profile.Clone() : new TasteProfile();
        foreach (var (id, at) in _dismissedThisSession) copy.Dismissed.TryAdd(id, at);
        return copy;
    }

    /// <summary>Forgets everything learned and deletes the file.</summary>
    public void Clear()
    {
        _profile = new TasteProfile();
        _dismissedThisSession.Clear();
        _dirty = false;
        _saveTimer?.Stop();
        try
        {
            if (File.Exists(_path)) File.Delete(_path);
        }
        catch
        {
            // best effort; the next save overwrites it anyway
        }
        Revision++;
    }

    /// <summary>Called when personalisation is switched on or off.</summary>
    public void SettingChanged()
    {
        if (IsPersonalized) _profile = TasteProfile.Load(_path);
        else Clear();
        Revision++;
    }

    /// <summary>Writes pending changes now (on exit).</summary>
    public void Flush()
    {
        _saveTimer?.Stop();
        if (!_dirty || !IsPersonalized) return;
        _dirty = false;
        try
        {
            _profile.Save(_path);
        }
        catch
        {
            // losing the last few signals isn't worth an error
        }
    }

    private void Record(TasteSignal signal, ModSearchHit hit) => Add(new TasteEvent
    {
        Signal = signal,
        At = DateTimeOffset.Now,
        ProjectId = hit.ProjectId,
        Type = hit.Type,
        Title = hit.Title,
        Author = hit.Author.Length > 0 ? hit.Author : null,
        Categories = hit.Categories.Take(8).ToList(),
        Text = hit.Description.Length > 240 ? hit.Description[..240] : hit.Description,
    });

    private void Add(TasteEvent e)
    {
        _profile.Add(e);
        Changed();
    }

    private void Changed()
    {
        _dirty = true;
        _saveTimer ??= new DispatcherTimer(SaveDelay, DispatcherPriority.Background, (_, _) => Flush());
        _saveTimer.Stop();
        _saveTimer.Start();
    }
}
