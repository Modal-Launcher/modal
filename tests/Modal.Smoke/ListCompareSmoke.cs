using Modal.Core.Loaders;
using Modal.Core.Mods;
using Modal.Core.Sharing;

namespace Modal.Smoke;

/// <summary>What differs between a friend's list and an instance's own mods (ListCompare), and between two of one's own lists.</summary>
internal static class ListCompareSmoke
{
    private static int _failures;

    private static void Check(bool ok, string what)
    {
        Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {what}");
        if (!ok) _failures++;
    }

    private static KnownMod Mod(string title, string version, bool on = true, string? project = null, string? file = null, bool clientOnly = false, string[]? needs = null, ModSource source = ModSource.Modrinth, string? id = null)
    {
        id ??= title.ToLowerInvariant().Replace(" ", "-");
        file ??= $"{id}-{version}.jar{(on ? "" : ".disabled")}";
        return new KnownMod(new InstalledMod { FileName = file, FilePath = file, Enabled = on, Size = 1, DisplayName = title, Version = version },
            new ModTraits(new[] { id }, needs ?? Array.Empty<string>(), clientOnly),
            project is null ? Array.Empty<ModKey>() : new[] { new ModKey(source, project, project + "-" + version) });
    }

    private static SharedMod On(string project, string version, ModSource source = ModSource.Modrinth) => new(source, project, project + "-" + version);

    private static SharedList List(params SharedMod[] mods) => new("Survival", "Ana", "1.21.1", LoaderType.Fabric, "0.19.5", DateTimeOffset.UnixEpoch, "", mods, Array.Empty<SharedOther>());

    private static Dictionary<string, ListedName> Names(params (string Key, string Title, string Version)[] names) =>
        names.ToDictionary(n => n.Key, n => new ListedName(n.Title, n.Version, null, null, true, false, true));

    private static string Said(ListDiff d) => string.Join(", ", d.Rows.Select(r => $"{r.Kind} {r.Title}{(r.From + r.To == "" ? "" : $" {r.From}>{r.To}")}"));

    public static int Run()
    {
        _failures = 0;
        var names = Names(("modrinth:sod", "Sodium", "0.6.1"), ("modrinth:lit", "Lithium", "0.14"), ("modrinth:jei", "Just Enough Items", "19.1"), ("modrinth:api", "Fabric API", "0.115"));
        string[] none = Array.Empty<string>();
        ListDiff Diff(SharedList list, KnownMod[] mine, string[]? alone = null, string[]? listed = null, Dictionary<string, ListedName>? called = null) =>
            ListCompare.Compare(list, called ?? names, mine, alone ?? none, listed);
        void Expect(string what, ListDiff got, int count, string rows) => Check(got.Count == count && Said(got) == rows, $"{what}{(got.Count == count && Said(got) == rows ? "" : $": {got.Count} changes, {Said(got)}")}");

        Console.WriteLine("A friend's list and an instance");
        Expect("the same mods: nothing to do", Diff(List(On("sod", "0.6.1")), new[] { Mod("Sodium", "0.6.1", project: "sod") }), 0, "");
        Expect("one is missing, one is another version, one is off, one is extra",
            Diff(List(On("sod", "0.6.1"), On("lit", "0.14"), On("jei", "19.1")),
                new[] { Mod("Lithium", "0.13", project: "lit"), Mod("Just Enough Items", "19.1", on: false, project: "jei"), Mod("Bosses", "2.0", project: "bos") }),
            4, "Add Sodium >0.6.1, Change Lithium 0.13>0.14, TurnOn Just Enough Items 19.1>19.1, TurnOff Bosses 2.0>");
        var both = Diff(List(On("sod", "0.6.1")), new[] { Mod("Sodium", "0.6.1", project: "sod"), Mod("Sodium", "0.5", project: "sod", file: "old.jar") });
        Check(both.Count == 1 && both.Rows.Single() is { Kind: ListRowKind.TurnOff, IsCopy: true, File: "old.jar" }, "a second copy that's on goes off");
        Expect("an older copy that's off isn't in the way", Diff(List(On("sod", "0.6.1")), new[] { Mod("Sodium", "0.5", on: false, project: "sod"), Mod("Sodium", "0.6.1", project: "sod") }), 0, "");
        Expect("the same mod from CurseForge is changed, not added beside it",
            Diff(List(On("sod", "0.6.1")), new[] { Mod("Sodium (Fabric)", "0.5", project: "394468", source: ModSource.CurseForge) }), 1, "Change Sodium 0.5>0.6.1");
        Expect("another mod with the same name on the same platform is another mod",
            Diff(List(On("sod", "0.6.1")), new[] { Mod("Sodium", "3", project: "zzz") }), 2, "Add Sodium >0.6.1, TurnOff Sodium 3>");

        Console.WriteLine("What stays although only one of them has it");
        Expect("a mod for the player's own game stays on, with what it needs",
            Diff(List(On("sod", "0.6.1")), new[] { Mod("Sodium", "0.6.1", project: "sod"), Mod("Minimap", "1", clientOnly: true, needs: new[] { "maplib" }), Mod("Maplib", "2", needs: new[] { "core" }), Mod("Core", "3") }),
            0, "Stays Core 3>, Stays Maplib 2>, Stays Minimap 1>");
        var kept = Diff(List(On("sod", "0.6.1")), new[] { Mod("Sodium", "0.6.1", project: "sod", needs: new[] { "fabric-api" }), Mod("Fabric API", "0.115", project: "api") });
        Check(kept.Count == 0 && kept.Rows.Single() is { Kind: ListRowKind.Stays, NeededBy: "Sodium" }, "what a listed mod needs stays on, and it says which");
        var ring = Diff(List(On("sod", "0.6.1")), new[] { Mod("Sodium", "0.6.1", project: "sod"), Mod("A", "1", needs: new[] { "b" }), Mod("B", "1", needs: new[] { "a" }) });
        Check(ring.Count == 2, "two extras that only need each other both go off");
        var after = new[] { Mod("Sodium", "0.6.1", project: "sod"), Mod("Bosses", "2", project: "bos"), Mod("Lithium", "0.14", project: "lit") };
        Expect("once matched: one the friend took out goes, one added since stays",
            Diff(List(On("sod", "0.6.1")), after, listed: new[] { "modrinth:sod", "modrinth:lit" }), 1, "TurnOff Lithium 0.14>, Stays Bosses 2>");

        Console.WriteLine("Left alone");
        Expect("a version to keep", Diff(List(On("sod", "0.6.1")), new[] { Mod("Sodium", "0.5", project: "sod") }, alone: new[] { "modrinth:sod" }), 0, "LeftAlone Sodium 0.5>0.6.1");
        Expect("an extra to keep, and what it needs with it",
            Diff(List(On("sod", "0.6.1")), new[] { Mod("Sodium", "0.6.1", project: "sod"), Mod("Bosses", "2", project: "bos", needs: new[] { "core" }), Mod("Core", "3") }, alone: new[] { "modrinth:bos" }),
            0, "Stays Core 3>, LeftAlone Bosses 2>");

        Console.WriteLine("Mods to get by hand");
        var by = new Dictionary<string, ListedName>
        {
            ["curseforge:1"] = new("Key", "1", null, null, true, false, false),
            ["curseforge:2"] = new("Site", "1", null, "https://www.curseforge.com/x", true, true, true),
            ["modrinth:gone"] = new("Gone", null, null, null, false, false, true),
        };
        var hand = Diff(List(On("1", "a", ModSource.CurseForge), On("2", "a", ModSource.CurseForge), On("gone", "a")) with { Others = new[] { new SharedOther("Ana's Recipes", "1.0", "recipes") } }, Array.Empty<KnownMod>(), called: by);
        Check(hand.Count == 0 && hand.Of(ListRowKind.ByHand).Select(r => r.Reason).ToHashSet().SetEquals(new ByHandReason?[] { ByHandReason.NeedsKey, ByHandReason.OnlyOnSite, ByHandReason.Gone, ByHandReason.FileOnly }),
            $"each says why, and none counts as a change ({Said(hand)})");
        var others = List() with { Others = new[] { new SharedOther("Ana's Recipes", "1.0", "recipes") } };
        Expect("a file of the friend's that's here already", Diff(others, new[] { Mod("Recipes", "1.0", id: "recipes") }), 0, "");
        Expect("the same file, but off", Diff(others, new[] { Mod("Recipes", "1.0", on: false, id: "recipes") }), 1, "TurnOn Ana's Recipes 1.0>1.0");
        Expect("the same file, another version", Diff(others, new[] { Mod("Recipes", "0.9", id: "recipes") }), 0, "ByHand Ana's Recipes 0.9>1.0");

        Console.WriteLine("The rest");
        var one = Diff(List(On("sod", "0.6.1"), On("lit", "0.14")), Array.Empty<KnownMod>());
        var other = Diff(List(On("lit", "0.14"), On("sod", "0.6.1")), Array.Empty<KnownMod>());
        var newer = Diff(List(On("lit", "0.15"), On("sod", "0.6.1")), Array.Empty<KnownMod>());
        Check(one.Stamp == other.Stamp && one.Stamp != newer.Stamp && one.Stamp.Length > 0, "the same changes in another order are the same; a newer version isn't");
        Expect("a mod nobody could name keeps its project's ID", Diff(List(On("qqq", "1")), Array.Empty<KnownMod>()), 1, "Add qqq");
        Expect("names that are only signs aren't taken for each other",
            Diff(List(On("s1", "1")), new[] { Mod("???", "1", project: "9", source: ModSource.CurseForge) }, called: Names(("modrinth:s1", "!!!", "1"))), 2, "Add !!! >1, TurnOff ??? 1>");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var many = Enumerable.Range(0, 500).ToArray();
        var big = Diff(List(many.Select(n => On("p" + n, "2")).ToArray()), many.Select(n => Mod("Mod " + n, "1", project: "p" + n, needs: new[] { "mod-" + (n + 1) })).ToArray());
        Check(big.Count == 500 && watch.ElapsedMilliseconds < 1000, $"500 mods against 500 ({watch.ElapsedMilliseconds} ms)");

        SentMod S(string key, string version) => new(key, version, key, version);
        var sent = SentChanges.Between(new[] { S("a", "1"), S("b", "1"), S("c", "1") }, new[] { S("a", "1"), S("b", "2"), S("d", "1") });
        Check(sent.Count == 3 && sent.Added.Single().Key == "d" && sent.Removed.Single().Key == "c" && sent.Updated.Single() is { Was.Version: "1", Now.Version: "2" }, "what changed since it was last sent: one new, one updated, one gone");
        Check(SentChanges.Between(new[] { S("a", "1") }, new[] { S("a", "1"), S("a", "1") }).Count == 0, "the same mod twice is one mod");
        return _failures;
    }
}
