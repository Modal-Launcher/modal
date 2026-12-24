using Modal.Core.Loaders;
using Modal.Core.Util;

namespace Modal.Core.Skins;

/// <summary>What a rule puts on: a skin from the library, or a cape the account owns.</summary>
public enum WearTarget
{
    Skin,
    Cape,
}

public enum WearConditionKind
{
    /// <summary>Playing this instance.</summary>
    Instance,

    /// <summary>Joining a server (from Modal) whose address contains this text.</summary>
    Server,

    /// <summary>Opening a singleplayer world (from Modal).</summary>
    Singleplayer,

    /// <summary>Playing a Minecraft version that starts with this (1.8 matches 1.8.9).</summary>
    GameVersion,

    /// <summary>Playing with this mod loader.</summary>
    Loader,

    /// <summary>Between two days of the year (every year; can run over New Year).</summary>
    Dates,

    /// <summary>On these days of the week.</summary>
    Weekdays,

    /// <summary>Between two times of day (can run past midnight).</summary>
    TimeOfDay,
}

/// <summary>One "when …" of a rule. Only the fields its kind uses mean anything.</summary>
public sealed class WearCondition
{
    public WearConditionKind Kind { get; set; }

    /// <summary>Instance: its id.</summary>
    public string? InstanceId { get; set; }

    /// <summary>Server: part of the address. GameVersion: the start of the version.</summary>
    public string? Text { get; set; }

    public LoaderType Loader { get; set; }

    public int FromMonth { get; set; } = 12;
    public int FromDay { get; set; } = 1;
    public int ToMonth { get; set; } = 12;
    public int ToDay { get; set; } = 31;

    public List<DayOfWeek> Days { get; set; } = new();

    /// <summary>Minutes after midnight.</summary>
    public int FromMinute { get; set; } = 18 * 60;
    public int ToMinute { get; set; } = 23 * 60;

    public bool Matches(WearContext c) => Kind switch
    {
        WearConditionKind.Instance => InstanceId == c.InstanceId,
        WearConditionKind.Server => c.Server is { } server && Text is { Length: > 0 } part
                                    && server.Contains(part.Trim(), StringComparison.OrdinalIgnoreCase),
        WearConditionKind.Singleplayer => c.Singleplayer,
        WearConditionKind.GameVersion => Text is { Length: > 0 } version
                                         && (c.GameVersion == version.Trim() || c.GameVersion.StartsWith(version.Trim() + ".", StringComparison.Ordinal)),
        WearConditionKind.Loader => Loader == c.Loader,
        WearConditionKind.Dates => InDates(c.Now),
        WearConditionKind.Weekdays => Days.Contains(c.Now.DayOfWeek),
        WearConditionKind.TimeOfDay => InTime(c.Now),
        _ => false,
    };

    private bool InDates(DateTime now)
    {
        var today = now.Month * 100 + now.Day;
        var from = FromMonth * 100 + FromDay;
        var to = ToMonth * 100 + ToDay;
        return from <= to ? today >= from && today <= to : today >= from || today <= to; // over New Year
    }

    private bool InTime(DateTime now)
    {
        var minute = now.Hour * 60 + now.Minute;
        return FromMinute <= ToMinute ? minute >= FromMinute && minute < ToMinute : minute >= FromMinute || minute < ToMinute;
    }
}

/// <summary>"Wear this when …": a skin or cape to put on at Play when its conditions hold.</summary>
public sealed class WearRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public WearTarget Target { get; set; }

    /// <summary>The library skin's id, or the cape's id ("" for no cape).</summary>
    public string ItemId { get; set; } = "";

    /// <summary>Its name when the rule was made (for lists, and in case it's gone since).</summary>
    public string ItemName { get; set; } = "";

    /// <summary>Only for this account (its UUID); null for any.</summary>
    public string? AccountUuid { get; set; }

    /// <summary>All the conditions must hold (true), or any one of them.</summary>
    public bool MatchAll { get; set; } = true;

    public List<WearCondition> Conditions { get; set; } = new();

    /// <summary>Put back what was worn before once the game closes.</summary>
    public bool SwitchBack { get; set; } = true;

    public bool Enabled { get; set; } = true;

    public DateTimeOffset Created { get; set; } = DateTimeOffset.Now;

    public bool Matches(WearContext c) =>
        Enabled && Conditions.Count > 0 && (AccountUuid is null || AccountUuid == c.AccountUuid)
        && (MatchAll ? Conditions.All(x => x.Matches(c)) : Conditions.Any(x => x.Matches(c)));
}

/// <summary>What's being played: what the rules are checked against at Play.</summary>
public sealed record WearContext(
    string AccountUuid, string InstanceId, string GameVersion, LoaderType Loader, string? Server, bool Singleplayer, DateTime Now);

/// <summary>The rules, kept in wear-rules.json.</summary>
public sealed class WearRuleStore
{
    private readonly string _path;
    private readonly List<WearRule> _rules;

    public WearRuleStore(ModalPaths paths)
    {
        _path = Path.Combine(paths.Root, "wear-rules.json");
        _rules = Load();
    }

    public event Action? Changed;

    public IReadOnlyList<WearRule> Rules => _rules;

    public IEnumerable<WearRule> For(WearTarget target, string itemId) => _rules.Where(r => r.Target == target && r.ItemId == itemId);

    public void Save(WearRule rule)
    {
        if (!_rules.Contains(rule)) _rules.Add(rule);
        Persist();
    }

    public void Remove(WearRule rule)
    {
        if (_rules.Remove(rule)) Persist();
    }

    /// <summary>
    /// The rule that decides, if any: of those that match, the most specific (most conditions, all required), then
    /// the newest. A rule for a skin the library no longer has doesn't count.
    /// </summary>
    public WearRule? Pick(WearTarget target, WearContext context, Func<WearRule, bool>? stillThere = null) =>
        _rules.Where(r => r.Target == target && r.Matches(context) && (stillThere?.Invoke(r) ?? true))
            .OrderByDescending(r => r.MatchAll ? r.Conditions.Count : 1)
            .ThenByDescending(r => r.Created)
            .FirstOrDefault();

    private void Persist()
    {
        // (Held by another program as Modal started: the ones in it are here from now on)
        if (ModalJson.IsUnread(_path)) _rules.AddRange(Load().Where(saved => _rules.All(r => r.Id != saved.Id)).ToList());
        ModalJson.WriteFile(_path, _rules);
        Changed?.Invoke();
    }

    private List<WearRule> Load()
    {
        try
        {
            // A damaged file is copied aside before a save goes over it; a rule that can't be read doesn't take the others
            if (ModalJson.ReadKeptList<WearRule>(_path) is { } rules) return rules;
        }
        catch
        {
            // start without rules
        }
        return new List<WearRule>();
    }
}
