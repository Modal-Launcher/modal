using Modal.Core.Mods;
using Modal.Core.Util;

namespace Modal.Core.Recommendations;

/// <summary>What the player did that says something about their taste.</summary>
public enum TasteSignal
{
    /// <summary>Opened a project's page.</summary>
    View,

    /// <summary>Installed it.</summary>
    Install,

    /// <summary>Opened it from the recommendations (they were right).</summary>
    Click,

    /// <summary>Searched Discover (the words are kept, not the results).</summary>
    Search,

    /// <summary>Opened a creator's profile.</summary>
    Creator,

    /// <summary>"Not interested" on a recommendation.</summary>
    Dismiss,

    /// <summary>Liked it (the heart on its page).</summary>
    Like,
}

/// <summary>
/// One thing the player did, with what's needed to learn from it later: the project's tags and a little text,
/// copied at the time, so nothing has to be looked up (or sent) again.
/// </summary>
public sealed class TasteEvent
{
    public TasteSignal Signal { get; set; }
    public DateTimeOffset At { get; set; }
    public string? ProjectId { get; set; }
    public ContentType Type { get; set; }
    public string? Title { get; set; }
    public string? Author { get; set; }
    public List<string> Categories { get; set; } = new();

    /// <summary>The project's short description, or the search words.</summary>
    public string? Text { get; set; }
}

/// <summary>How often a recommendation was on screen, so ones the player keeps scrolling past make way.</summary>
public sealed class Impression
{
    public int Count { get; set; }
    public DateTimeOffset Last { get; set; }
}

/// <summary>
/// Everything the recommendations learn, kept in one file on this PC (<c>recommendations.json</c>) and never sent
/// anywhere. It's bounded (old entries drop off) and can be cleared from Settings.
/// </summary>
public sealed class TasteProfile
{
    public const int MaxEvents = 500;
    public const int MaxImpressions = 3000;
    public const int MaxDismissed = 1000;

    public int Version { get; set; } = 1;
    public List<TasteEvent> Events { get; set; } = new();
    public Dictionary<string, Impression> Impressions { get; set; } = new();

    /// <summary>Projects the player said they're not interested in, and when.</summary>
    public Dictionary<string, DateTimeOffset> Dismissed { get; set; } = new();

    public void Add(TasteEvent e)
    {
        Events.Add(e);
        if (Events.Count > MaxEvents) Events.RemoveRange(0, Events.Count - MaxEvents);
    }

    public void Seen(string projectId, DateTimeOffset now)
    {
        if (!Impressions.TryGetValue(projectId, out var impression)) Impressions[projectId] = impression = new Impression();
        impression.Count++;
        impression.Last = now;
        if (Impressions.Count > MaxImpressions)
        {
            foreach (var old in Impressions.OrderBy(kv => kv.Value.Last).Take(Impressions.Count - MaxImpressions).Select(kv => kv.Key).ToList())
                Impressions.Remove(old);
        }
    }

    public void Dismiss(string projectId, DateTimeOffset now)
    {
        Dismissed[projectId] = now;
        if (Dismissed.Count > MaxDismissed)
        {
            foreach (var old in Dismissed.OrderBy(kv => kv.Value).Take(Dismissed.Count - MaxDismissed).Select(kv => kv.Key).ToList())
                Dismissed.Remove(old);
        }
    }

    public TasteProfile Clone() => ModalJson.Deserialize<TasteProfile>(ModalJson.Serialize(this)) ?? new TasteProfile();

    public static TasteProfile Load(string path)
    {
        try
        {
            if (ModalJson.ReadKept<TasteProfile>(path) is { } profile) return profile;
        }
        catch
        {
            // One that can't be read just means starting to learn again (it's kept aside when that's saved).
        }
        return new TasteProfile();
    }

    public void Save(string path) => ModalJson.WriteFile(path, this);
}
