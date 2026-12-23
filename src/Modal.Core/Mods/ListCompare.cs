using System.Text.RegularExpressions;
using Modal.Core.Sharing;

namespace Modal.Core.Mods;

/// <summary>What the platforms call one of a list's mods (looked up when the list came in, kept with it).</summary>
public sealed record ListedName(string? Title, string? VersionName, string? IconUrl, string? WebUrl, bool Found, bool ByHand, bool Available);

/// <summary>Why a mod on the list can't be downloaded here.</summary>
public enum ByHandReason
{
    /// <summary>It's on CurseForge, and there's no API key.</summary>
    NeedsKey,
    /// <summary>Its author only allows downloads from CurseForge's own site.</summary>
    OnlyOnSite,
    /// <summary>The version isn't on its platform any more.</summary>
    Gone,
    /// <summary>It was added as a file: only its name is known.</summary>
    FileOnly,
}

public enum ListRowKind { Add, Change, TurnOn, TurnOff, ByHand, Stays, LeftAlone }

/// <summary>One mod that differs between a friend's list and an instance (or stays although only one of them has it).</summary>
public sealed record ListRow(ListRowKind Kind, IReadOnlyList<string> Keys, string Title)
{
    public string? IconUrl { get; init; }
    public string? WebUrl { get; init; }

    /// <summary>The version here, and the list's.</summary>
    public string From { get; init; } = "";
    public string To { get; init; } = "";

    /// <summary>The instance's own file, when it has one.</summary>
    public string? File { get; init; }

    /// <summary>What would be put in.</summary>
    public ModKey? Mod { get; init; }
    public ByHandReason? Reason { get; init; }

    /// <summary>Another copy of a mod that's on as well.</summary>
    public bool IsCopy { get; init; }

    /// <summary>Left alone: what it was going to be otherwise.</summary>
    public ListRowKind Was { get; init; }

    /// <summary>Stays: the mod that needs it, or null when it only changes the player's own game or they added it themselves.</summary>
    public string? NeededBy { get; init; }
    public bool IsClientOnly { get; init; }
}

/// <summary>All that differs between a friend's list and an instance's mods.</summary>
public sealed class ListDiff
{
    public required IReadOnlyList<ListRow> Rows { get; init; }

    /// <summary>How many matching changes.</summary>
    public int Count { get; init; }

    /// <summary>The same as long as the same changes are asked for ("Not now" holds for one of these).</summary>
    public string Stamp { get; init; } = "";

    public IEnumerable<ListRow> Of(ListRowKind kind) => Rows.Where(r => r.Kind == kind);
}

/// <summary>What differs between a friend's list and an instance's own mods. Only works things out: nothing is changed here.</summary>
public static partial class ListCompare
{
    [GeneratedRegex(@"[(\[][^)\]]*[)\]]")]
    private static partial Regex Bracketed();

    /// <summary>A title without its extras: "Sodium (Fabric)" and "sodium" are one mod.</summary>
    private static string Plain(string? title) =>
        string.Concat(Bracketed().Replace((title ?? "").ToLowerInvariant(), "").Where(c => char.IsAsciiLetterOrDigit(c) || c >= '\u00c0'));

    public static string KeyOf(ModSource source, string project) => (source == ModSource.CurseForge ? "curseforge:" : "modrinth:") + project;
    public static string KeyOf(SharedMod mod) => KeyOf(mod.Source, mod.ProjectId);
    private static string IdKey(string id) => "id:" + id.ToLowerInvariant();

    /// <summary>Every name a mod goes by here, to remember a choice about it: its projects and its mod id, or its file.</summary>
    public static IReadOnlyList<string> KeysOf(KnownMod mod)
    {
        var keys = mod.Keys.Select(k => KeyOf(k.Source, k.ProjectId)).Concat(mod.Traits.Ids.Take(1).Select(IdKey)).Distinct().ToList();
        return keys.Count > 0 ? keys : new[] { FileKey(mod) };
    }

    private static string FileKey(KnownMod mod) => "file:" + mod.Mod.FileName;

    /// <summary>What's on a list, by the names above: a mod only the instance has goes when it was on the list and isn't any more.</summary>
    public static IReadOnlyList<string> KeysIn(SharedList list) =>
        list.Mods.Select(KeyOf).Concat(list.Others.Where(o => o.ModId.Length > 0).Select(o => IdKey(o.ModId))).ToList();

    /// <summary>One of some other mods that can't run without this one, if any.</summary>
    public static KnownMod? NeededBy(KnownMod mod, IEnumerable<KnownMod> others) =>
        others.FirstOrDefault(o => o != mod && o.Traits.Needs.Any(n => mod.Traits.Ids.Contains(n, StringComparer.OrdinalIgnoreCase)));

    private static ILookup<string, KnownMod> By(IEnumerable<KnownMod> mods, Func<KnownMod, IEnumerable<string>> keys) =>
        mods.SelectMany(m => keys(m).Where(k => k.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Select(k => (Key: k, Mod: m)))
            .ToLookup(x => x.Key, x => x.Mod, StringComparer.OrdinalIgnoreCase);

    /// <param name="names">What the platforms call the list's mods, by <see cref="KeyOf(SharedMod)"/>.</param>
    /// <param name="mine">The instance's mods (<see cref="ModMatch.IdentifyAsync"/>).</param>
    /// <param name="alone">Names of the mods the player said to leave alone.</param>
    /// <param name="listed">
    /// What was on the list the last time everything matched (null: never yet). A mod only this instance has goes when it
    /// was on the list and isn't any more; one the player added since is theirs.
    /// </param>
    public static ListDiff Compare(SharedList list, IReadOnlyDictionary<string, ListedName> names, IReadOnlyList<KnownMod> mine,
        IReadOnlyCollection<string> alone, IReadOnlyCollection<string>? listed)
    {
        var left = alone.ToHashSet();
        var once = listed?.ToHashSet();
        var rows = new List<ListRow>();
        var used = new HashSet<KnownMod>(ReferenceEqualityComparer.Instance);
        var matched = new List<KnownMod>();

        void Put(ListRow row)
        {
            var (from, to) = ModVersionText.Pair(row.From, row.To, list.Game);
            row = row with { From = from, To = to };
            rows.Add(row.Keys.Any(left.Contains) ? row with { Kind = ListRowKind.LeftAlone, Was = row.Kind } : row);
        }
        ListRow Row(ListRowKind kind, string key, KnownMod? m, string title) => new(kind, m is null ? new[] { key } : KeysOf(m).Prepend(key).Distinct().ToList(), title)
        {
            From = m?.Mod.Version ?? "",
            File = m?.Mod.FileName,
            IconUrl = m?.Mod.IconUrl,
        };

        // By project first, for the whole list; only then by name, so a mod is never taken for another that comes later
        var byProject = By(mine, m => m.Keys.Select(k => KeyOf(k.Source, k.ProjectId)));
        var byTitle = By(mine, m => new[] { Plain(m.Mod.DisplayName) });
        var byId = By(mine, m => m.Traits.Ids);
        var wanted = new List<(SharedMod Mod, KnownMod? Mine, bool Exact, List<KnownMod> Copies)>();
        foreach (var w in list.Mods)
        {
            bool Exact(KnownMod m) => m.Keys.Any(k => (k.Source, k.ProjectId, k.VersionId) == (w.Source, w.ProjectId, w.VersionId));
            var all = byProject[KeyOf(w)].Where(m => !used.Contains(m)).ToList();
            var m = all.FirstOrDefault(x => x.Mod.Enabled && Exact(x)) ?? all.FirstOrDefault(Exact) ?? all.FirstOrDefault(x => x.Mod.Enabled) ?? all.FirstOrDefault();
            used.UnionWith(all);
            if (m is not null) matched.Add(m);
            wanted.Add((w, m, m is not null && Exact(m), all.Where(x => x != m && x.Mod.Enabled).ToList()));
        }
        foreach (var (w, found, exact, copies) in wanted)
        {
            var key = KeyOf(w);
            var info = names.GetValueOrDefault(key);
            var m = found;
            if (m is null && Plain(info?.Title) is { Length: > 0 } title)
            {
                // The same mod from the other platform, as another file
                m = byTitle[title].FirstOrDefault(o => !used.Contains(o) && o.Keys.All(k => k.Source != w.Source));
                if (m is not null)
                {
                    used.Add(m);
                    matched.Add(m);
                }
            }
            var row = Row(ListRowKind.Add, key, m, info?.Title ?? m?.Mod.DisplayName ?? w.ProjectId) with
            {
                IconUrl = info?.IconUrl ?? m?.Mod.IconUrl, WebUrl = info?.WebUrl, To = info?.VersionName ?? "", Mod = new ModKey(w.Source, w.ProjectId, w.VersionId),
            };
            if (exact)
            {
                if (!m!.Mod.Enabled) Put(row with { Kind = ListRowKind.TurnOn });
                // Another copy that's on beside it goes off: the game stops when it finds two (a new version replaces them all anyway)
                if (m.Mod.Enabled || !row.Keys.Any(left.Contains))
                    foreach (var c in copies)
                        Put(new ListRow(ListRowKind.TurnOff, new[] { FileKey(c) }, c.Mod.DisplayName) { IconUrl = c.Mod.IconUrl, From = c.Mod.Version ?? "", File = c.Mod.FileName, IsCopy = true });
                continue;
            }
            if (info is { Available: false }) Put(row with { Kind = ListRowKind.ByHand, Reason = ByHandReason.NeedsKey });
            else if (info is { ByHand: true }) Put(row with { Kind = ListRowKind.ByHand, Reason = ByHandReason.OnlyOnSite });
            else if (info is { Found: false }) Put(row with { Kind = ListRowKind.ByHand, Reason = ByHandReason.Gone });
            else Put(row with { Kind = m is null ? ListRowKind.Add : ListRowKind.Change });
        }

        // Mods the friend added by hand: known by their mod id or name only
        foreach (var o in list.Others)
        {
            var m = (o.ModId.Length > 0 ? byId[o.ModId] : byTitle[Plain(o.Title)]).Where(x => !used.Contains(x)).OrderByDescending(x => x.Mod.Enabled).FirstOrDefault();
            var row = Row(ListRowKind.ByHand, o.ModId.Length > 0 ? IdKey(o.ModId) : "name:" + Plain(o.Title), m, o.Title) with { To = o.Version, Reason = ByHandReason.FileOnly };
            if (m is not null)
            {
                used.Add(m);
                matched.Add(m);
            }
            if (m is null || o.Version.Length > 0 && m.Mod.Version is { Length: > 0 } version && version != o.Version) Put(row);
            else if (!m.Mod.Enabled) Put(row with { Kind = ListRowKind.TurnOn, Reason = null });
        }

        // What only this instance has. Anything that stays on keeps what it needs.
        var extras = mine.Where(m => m.Mod.Enabled && !used.Contains(m)).ToList();
        var extra = By(extras, m => m.Traits.Ids);
        bool Own(KnownMod m) => once is not null && !KeysOf(m).Any(once.Contains);
        bool Alone(KnownMod m) => KeysOf(m).Any(left.Contains);
        var staying = new Queue<KnownMod>(matched.Concat(extras.Where(m => m.Traits.ClientOnly || Own(m) || Alone(m))));
        var stays = new HashSet<KnownMod>(staying, ReferenceEqualityComparer.Instance);
        var why = new Dictionary<KnownMod, string>(ReferenceEqualityComparer.Instance);
        while (staying.TryDequeue(out var m))
            foreach (var x in m.Traits.Needs.SelectMany(n => extra[n]))
                if (stays.Add(x))
                {
                    staying.Enqueue(x);
                    why[x] = m.Mod.DisplayName;
                }
        foreach (var m in extras)
        {
            var row = new ListRow(ListRowKind.TurnOff, KeysOf(m), m.Mod.DisplayName) { IconUrl = m.Mod.IconUrl, From = m.Mod.Version ?? "", File = m.Mod.FileName };
            if (Alone(m)) Put(row);
            else if (why.TryGetValue(m, out var needs)) Put(row with { Kind = ListRowKind.Stays, NeededBy = needs });
            else if (m.Traits.ClientOnly) Put(row with { Kind = ListRowKind.Stays, IsClientOnly = true });
            else if (Own(m)) Put(row with { Kind = ListRowKind.Stays });
            else Put(row);
        }

        var sorted = rows.OrderBy(r => r.Kind).ThenBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
        var changes = sorted.Where(r => r.Kind is ListRowKind.Add or ListRowKind.Change or ListRowKind.TurnOn or ListRowKind.TurnOff).ToList();
        return new ListDiff
        {
            Rows = sorted,
            Count = changes.Count,
            Stamp = string.Join("|", changes.Select(r => $"{r.Kind}:{r.Keys[0]}:{(r.Kind is ListRowKind.Add or ListRowKind.Change ? r.Mod?.VersionId : "")}").Order(StringComparer.Ordinal)),
        };
    }
}

/// <summary>A mod as it was last sent to friends: by its first name, with its version.</summary>
public sealed record SentMod(string Key, string Version, string Title, string VersionName)
{
    public static SentMod Of(KnownMod m) =>
        new(ListCompare.KeysOf(m)[0], m.Keys.Count > 0 ? m.Keys[0].VersionId : m.Mod.Version ?? "", m.Mod.DisplayName, m.Mod.Version ?? "");
}

/// <summary>What changed between two of the player's own lists.</summary>
public sealed record SentChanges(IReadOnlyList<SentMod> Added, IReadOnlyList<(SentMod Was, SentMod Now)> Updated, IReadOnlyList<SentMod> Removed)
{
    public int Count => Added.Count + Updated.Count + Removed.Count;

    public static SentChanges Between(IReadOnlyList<SentMod> before, IReadOnlyList<SentMod> now)
    {
        var old = before.GroupBy(m => m.Key).ToDictionary(g => g.Key, g => g.First());
        var keys = now.Select(m => m.Key).ToHashSet();
        return new SentChanges(now.Where(m => !old.ContainsKey(m.Key)).ToList(),
            now.Where(m => old.TryGetValue(m.Key, out var was) && was.Version != m.Version).Select(m => (old[m.Key], m)).ToList(),
            before.Where(m => !keys.Contains(m.Key)).ToList());
    }
}
