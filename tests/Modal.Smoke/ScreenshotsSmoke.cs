using Modal.Core;
using Modal.Core.Worlds;

namespace Modal.Smoke;

/// <summary>The Screenshots page's categories: rows, sides, shares, the order of what's in them, and the file. No network needed.</summary>
internal static class ScreenshotsSmoke
{
    private static int _failures;

    private static void Check(bool ok, string what, string? detail = null)
    {
        Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {what}{(detail is null || ok ? "" : $" ({detail})")}");
        if (!ok) _failures++;
    }

    internal static int Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "modal-smoke-screenshots-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        try
        {
            Rows(new ScreenshotCategories(new ModalPaths(Path.Combine(root, "rows"))));
            Shots(new ScreenshotCategories(new ModalPaths(Path.Combine(root, "shots"))));
            Shares();
            Kept(Path.Combine(root, "kept"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
        return _failures;
    }

    /// <summary>"A B | C": A and B beside each other, C under them.</summary>
    private static string Board(ScreenshotCategories c) => string.Join(" | ", c.Rows.Select(r => string.Join(" ", r.Select(x => x.Name))));

    private static void Rows(ScreenshotCategories c)
    {
        var (a, b, d, e) = (c.Create("A"), c.Create("B"), c.Create("C"), c.Create("D"));
        void Is(string board, string what) => Check(Board(c) == board, what, Board(c));
        Is("A | B | C | D", "a new one gets a row of its own, last");
        c.PlaceBeside(b, a, after: true); Is("A B | C | D", "beside another, to its right");
        c.PlaceBeside(d, a, after: false); Is("C A B | D", "beside another, to its left");
        c.PlaceBeside(d, b, after: true); Is("A B C | D", "from one end of its row to the other");
        c.PlaceRow(a, null); Is("B C | D | A", "the first of a row leaves it: the next begins it");
        c.PlaceRow(d, d); Is("C | B | D | A", "above the row it was in");
        c.Move(d, -1); Is("C | B | D | A", "up, when it's first already");
        c.Move(d, +1); Is("B | C | D | A", "down past a row");
        c.PlaceBeside(e, d, after: true); Is("B | C D | A", "two in a row");
        c.Move(a, -1); Is("B | A | C D", "up past a whole row");
        c.Move(e, +1); Is("B | A | C | D", "down, out of the row it shares");
        c.PlaceBeside(d, d, after: true); Is("B | A | C | D", "beside itself: nothing");
        c.PlaceBeside(a, b, after: true); c.Delete(b); Is("A | C | D", "the first of a row deleted");
        c.Rename(a, "  "); Is("A | C | D", "an empty name isn't taken");
        c.Rename(a, " E "); Is("E | C | D", "a name is trimmed");
    }

    private static void Shots(ScreenshotCategories c)
    {
        var a = c.Create("A", ["1", "2", "3", "4"]);
        var b = c.Create("B");
        void Is(string inA, string inB, string what) =>
            Check(string.Concat(a.Shots) == inA && string.Concat(b.Shots) == inB, what, $"{string.Concat(a.Shots)} and {string.Concat(b.Shots)}");
        c.Place(["1"], a, "4"); Is("2314", "", "before another in its category");
        c.Place(["3"], b); Is("214", "3", "into another: it's in one only");
        Check(c.Of("3") == b && c.Of("2") == a && c.Of("9") is null, "which one it's in");
        c.Place(["4", "2"], b, "3"); Is("1", "423", "several, in the order given");
        c.Place(["2", "4"], b, "2"); Is("1", "243", "several before one of themselves: before the next that stays");
        c.Place(["2", "3"], null); Is("1", "4", "out of them all");
        c.Place(["5"], b, "gone"); Is("1", "45", "before one that isn't there: last");
        c.Delete(b); Check(c.Of("4") is null && c.All.Count == 1, "deleting a category lets its screenshots go");
    }

    private static void Shares()
    {
        void Is(int columns, int[] shares, int[] given) =>
            Check(ScreenshotCategories.Allocate(columns, shares).SequenceEqual(given), $"{columns} columns for {string.Join(":", shares)}", string.Join(" ", ScreenshotCategories.Allocate(columns, shares)));
        Is(3, [1], [3]);
        Is(4, [1, 1], [2, 2]);
        Is(3, [2, 1], [2, 1]);
        Is(6, [2, 1], [4, 2]);
        Is(2, [5, 1], [1, 1]);
        Is(5, [1, 1, 1], [2, 2, 1]);
        Is(3, [0, -2, 9], [1, 1, 1]);
        // Whatever the shares: every column is given, and each gets one at least
        var random = new Random(7);
        var fine = true;
        for (var i = 0; i < 2000; i++)
        {
            var shares = Enumerable.Range(0, random.Next(1, 7)).Select(_ => random.Next(1, 9)).ToArray();
            var columns = random.Next(shares.Length, 14);
            var given = ScreenshotCategories.Allocate(columns, shares);
            fine &= given.Sum() == columns && given.All(g => g >= 1);
        }
        Check(fine, "2,000 random rows: all columns given, each at least one");
        Check(ScreenshotCategories.Break(new[] { 1, 2, 3, 4, 5 }, 2).Select(l => l.Count).SequenceEqual([2, 2, 1]), "more in a row than columns: more lines");
    }

    private static void Kept(string root)
    {
        var file = Path.Combine(root, "screenshots.json");
        ScreenshotCategories Open() => new(new ModalPaths(root));
        var c = Open();
        var changes = 0;
        c.Changed += () => changes++;
        var a = c.Create("Builds", ["x/1.png"]);
        c.PlaceBeside(c.Create("Sunsets"), a, after: true);
        c.SetShares([(c.All[0], 2), (c.All[1], 1)]);
        c.SetOpen(a, false);
        c.Remember(new ScreenshotsSeen { Days = [new() { Date = new DateTime(2026, 12, 23), Count = 4 }], Instances = { ["x"] = 5 }, Categories = { [a.Id] = 1 }, Size = 9 });
        Check(changes == 4, "told of each change to the page, once", $"{changes}");
        c = Open();
        Check(Board(c) == "Builds Sunsets" && c.All[0] is { Share: 2, IsOpen: false } && c.Of("x/1.png")?.Name == "Builds", "the same after a restart", Board(c));
        Check(c.Seen is { Size: 9, Days: [{ Count: 4 }] } seen && seen.Instances["x"] == 5 && seen.Categories[c.All[0].Id] == 1, "and what the page held");

        File.WriteAllText(file, """{ "categories": [null, { "name": "A", "beside": true, "share": 0, "shots": ["1", null, "2"] }, { "name": "B", "shots": ["2", "3"] }, { "name": "C", "beside": true, "shots": null }] }""");
        c = Open();
        Check(Board(c) == "A | B C" && string.Concat(c.All[0].Shots) == "12" && string.Concat(c.All[1].Shots) == "3" && c.All[0].Share == 1, "a file changed by hand is put right", Board(c));

        File.WriteAllText(file, "{ not json");
        c = Open();
        Check(c.All.Count == 0 && Directory.GetFiles(Path.GetDirectoryName(file)!, Path.GetFileName(file) + ".damaged-*").Any(f => File.ReadAllText(f) == "{ not json"), "a damaged file is kept beside the new one");
        c.Create("New");
        Check(Open().All.Count == 1, "and it carries on");
    }
}
