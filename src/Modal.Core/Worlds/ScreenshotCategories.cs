using Modal.Core.Util;

namespace Modal.Core.Worlds;

/// <summary>
/// A category on the Screenshots page: a name the player gave it, its screenshots in the order they put them, and
/// where it stands. Categories come in rows: one can stand beside the one before it, and each takes its share of the
/// row's columns.
/// </summary>
public sealed class ScreenshotCategory
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Name { get; set; } = "";
    public bool IsOpen { get; set; } = true;

    /// <summary>In the same row as the category before it (the first of a row: false).</summary>
    public bool Beside { get; set; }

    /// <summary>How much of its row it takes, next to the others' (columns, as they were when the player set it).</summary>
    public int Share { get; set; } = 1;

    /// <summary>Its screenshots (<see cref="Screenshot.Key"/>), as the player arranged them.</summary>
    public List<string> Shots { get; set; } = new();
}

/// <summary>
/// What the page held when it was last read: enough to draw its loading state with everything where it's about to be,
/// before the folders have been read again.
/// </summary>
public sealed class ScreenshotsSeen
{
    public sealed class Day
    {
        public DateTime Date { get; set; }
        public int Count { get; set; }
    }

    /// <summary>The first days of the ones in no category, newest first (as many as the page shows at first).</summary>
    public List<Day> Days { get; set; } = new();

    /// <summary>How many each instance has (by its folder's name).</summary>
    public Dictionary<string, int> Instances { get; set; } = new();

    /// <summary>How many each category had (by its id): one whose picture is gone still has its place in the category.</summary>
    public Dictionary<string, int> Categories { get; set; } = new();

    /// <summary>All of them together, in bytes.</summary>
    public long Size { get; set; }
}

/// <summary>
/// The Screenshots page's categories, kept in Modal's own folder (screenshots.json): the pictures stay where the game
/// put them, and deleting a category only puts its screenshots back under their days. A screenshot is in one category
/// or in none. One that's gone from its folder keeps its place, so it's back in it when it's restored from the bin.
/// </summary>
public sealed class ScreenshotCategories
{
    private sealed class Saved
    {
        public List<ScreenshotCategory> Categories { get; set; } = new();
        public ScreenshotsSeen? Seen { get; set; }
    }

    private readonly string _file;
    private Saved? _saved;
    private Dictionary<string, ScreenshotCategory>? _of;

    public ScreenshotCategories(ModalPaths paths)
    {
        _file = Path.Combine(paths.Root, "screenshots.json");
    }

    /// <summary>A category was added, renamed, moved, widened or removed, or a screenshot was filed.</summary>
    public event Action? Changed;

    private Saved Data
    {
        get
        {
            if (_saved is not null) return _saved;
            _saved = Load();
            Tidy();
            return _saved;
        }
    }

    private Saved Load()
    {
        try
        {
            var saved = ModalJson.ReadKept<Saved>(_file) ?? new();
            saved.Categories ??= new();
            saved.Categories.RemoveAll(c => c is null);
            foreach (var c in saved.Categories)
            {
                c.Shots ??= new();
                c.Share = Math.Max(1, c.Share);
            }
            return saved;
        }
        catch
        {
            return new(); // held by another program: read again before the next change is saved
        }
    }

    /// <summary>Every category, row after row.</summary>
    public IReadOnlyList<ScreenshotCategory> All => Data.Categories;

    public ScreenshotsSeen? Seen => Data.Seen;

    public ScreenshotCategory? Find(string? id) => id is null ? null : Data.Categories.FirstOrDefault(c => c.Id == id);

    /// <summary>The category a screenshot is in, or null.</summary>
    public ScreenshotCategory? Of(string key)
    {
        if (_of is null)
        {
            _of = new();
            foreach (var c in Data.Categories) foreach (var shot in c.Shots) _of.TryAdd(shot, c);
        }
        return _of.GetValueOrDefault(key);
    }

    /// <summary>The categories as they stand: rows, each with those beside each other.</summary>
    public IReadOnlyList<IReadOnlyList<ScreenshotCategory>> Rows => RowsOf(Data.Categories);

    private static List<List<ScreenshotCategory>> RowsOf(IEnumerable<ScreenshotCategory> all)
    {
        var rows = new List<List<ScreenshotCategory>>();
        foreach (var c in all)
        {
            if (rows.Count == 0 || !c.Beside) rows.Add(new());
            rows[^1].Add(c);
        }
        return rows;
    }

    // ------------------------------------------------------------------ screenshots

    /// <summary>
    /// Files screenshots in <paramref name="into"/>, in the order given, before the one with key <paramref name="before"/>
    /// (null: at the end). With no category they go back under their days.
    /// </summary>
    public void Place(IReadOnlyList<string> shots, ScreenshotCategory? into, string? before = null)
    {
        if (shots.Count == 0) return;
        var moving = shots.ToHashSet();
        // Before one that's moving too: before the next that stays
        if (into is not null && before is not null && moving.Contains(before))
            before = into.Shots.Skip(into.Shots.IndexOf(before)).FirstOrDefault(s => !moving.Contains(s));
        foreach (var c in Data.Categories) c.Shots.RemoveAll(moving.Contains);
        if (into is not null)
        {
            var at = before is null ? -1 : into.Shots.IndexOf(before);
            into.Shots.InsertRange(at < 0 ? into.Shots.Count : at, shots.Distinct());
        }
        Save();
    }

    // ------------------------------------------------------------------ categories

    /// <summary>A new category in a row of its own, after the others, with <paramref name="shots"/> in it.</summary>
    public ScreenshotCategory Create(string name, IReadOnlyList<string>? shots = null)
    {
        var category = new ScreenshotCategory { Name = name.Trim() };
        Data.Categories.Add(category);
        if (shots is { Count: > 0 }) Place(shots, category);
        else Save();
        return category;
    }

    public void Rename(ScreenshotCategory category, string name)
    {
        name = name.Trim();
        if (name.Length == 0 || name == category.Name) return;
        category.Name = name;
        Save();
    }

    /// <summary>Removes the category. Its screenshots stay where they are on the disk, under their days on the page.</summary>
    public void Delete(ScreenshotCategory category)
    {
        TakeOut(category);
        Save();
    }

    public void SetOpen(ScreenshotCategory category, bool open)
    {
        if (category.IsOpen == open) return;
        category.IsOpen = open;
        Write(); // only how it's shown: nothing else needs to hear about it
    }

    /// <summary>Puts a category in a row of its own, before the row <paramref name="before"/> is in (null: after the last).</summary>
    public void PlaceRow(ScreenshotCategory category, ScreenshotCategory? before)
    {
        // (Before itself: out of the row it shares, to stand above it)
        var first = before is null ? null : Rows.First(r => r.Contains(before)).FirstOrDefault(c => !ReferenceEquals(c, category));
        if (before is not null && first is null) return;
        TakeOut(category);
        category.Beside = false;
        category.Share = 1;
        var at = first is null ? -1 : Data.Categories.IndexOf(first);
        if (at < 0) Data.Categories.Add(category);
        else Data.Categories.Insert(at, category);
        Save();
    }

    /// <summary>Puts a category in the same row as <paramref name="other"/>, to its left or right. It gets as much of the row as the others have, on average.</summary>
    public void PlaceBeside(ScreenshotCategory category, ScreenshotCategory other, bool after)
    {
        if (ReferenceEquals(category, other)) return;
        var sameRow = Rows.First(r => r.Contains(other)).Contains(category);
        TakeOut(category);
        if (!sameRow)
        {
            var row = Rows.First(r => r.Contains(other));
            // Alone in its row, its share meant nothing: two start as halves
            if (row.Count == 1) other.Share = 1;
            category.Share = Math.Max(1, (int)Math.Round(row.Average(c => c.Share)));
        }
        var at = Data.Categories.IndexOf(other);
        if (after)
        {
            category.Beside = true;
            Data.Categories.Insert(at + 1, category);
        }
        else
        {
            category.Beside = other.Beside;
            other.Beside = true;
            Data.Categories.Insert(at, category);
        }
        Save();
    }

    /// <summary>
    /// A row up or down (<paramref name="by"/> below or above 0), past the whole row there; one that shares its row
    /// comes out of it first, to stand above or below it.
    /// </summary>
    public void Move(ScreenshotCategory category, int by)
    {
        var rows = Rows.ToList();
        var at = rows.FindIndex(r => r.Contains(category));
        if (at < 0) return;
        if (rows[at].Count > 1)
        {
            if (by < 0) PlaceRow(category, category);
            else PlaceRow(category, at + 1 < rows.Count ? rows[at + 1][0] : null);
            return;
        }
        if (by < 0)
        {
            if (at > 0) PlaceRow(category, rows[at - 1][0]);
        }
        else if (at + 1 < rows.Count) PlaceRow(category, at + 2 < rows.Count ? rows[at + 2][0] : null);
    }

    /// <summary>Gives the categories of a row their share of it (columns).</summary>
    public void SetShares(IReadOnlyList<(ScreenshotCategory Category, int Share)> shares)
    {
        if (shares.All(s => s.Category.Share == s.Share)) return;
        foreach (var (category, share) in shares) category.Share = Math.Max(1, share);
        Save();
    }

    /// <summary>Takes a category out of the list; if it began a row, the next one in it does now.</summary>
    private void TakeOut(ScreenshotCategory category)
    {
        var at = Data.Categories.IndexOf(category);
        if (at < 0) return;
        if (!category.Beside && at + 1 < Data.Categories.Count) Data.Categories[at + 1].Beside = false;
        Data.Categories.RemoveAt(at);
    }

    // ------------------------------------------------------------------ the page's columns

    /// <summary>
    /// Shares <paramref name="columns"/> between the categories of a row as their shares say, at least one each. The
    /// ones a whole column rounds off go to who lost most by it. (More categories than columns: see <see cref="Break"/>.)
    /// </summary>
    public static int[] Allocate(int columns, IReadOnlyList<int> shares)
    {
        var n = shares.Count;
        if (n == 0) return [];
        var total = shares.Sum(s => Math.Max(1, s));
        var exact = shares.Select(s => Math.Max(1, s) * columns / (double)total).ToArray();
        var given = exact.Select(e => Math.Max(1, (int)e)).ToArray();
        while (given.Sum() < columns)
        {
            var most = Enumerable.Range(0, n).MaxBy(i => exact[i] - given[i]);
            given[most]++;
        }
        while (given.Sum() > columns && given.Any(g => g > 1))
        {
            var least = Enumerable.Range(0, n).Where(i => given[i] > 1).MinBy(i => exact[i] - given[i]);
            given[least]--;
        }
        return given;
    }

    /// <summary>A row in lines the window has room for: at most <paramref name="columns"/> categories in each.</summary>
    public static IEnumerable<IReadOnlyList<T>> Break<T>(IReadOnlyList<T> row, int columns) =>
        row.Chunk(Math.Max(1, columns));

    // ------------------------------------------------------------------ the file

    /// <summary>What was just read, for the next time the page opens.</summary>
    public void Remember(ScreenshotsSeen seen)
    {
        if (Data.Seen is { } old && old.Size == seen.Size && old.Instances.Count == seen.Instances.Count
            && old.Instances.All(i => seen.Instances.GetValueOrDefault(i.Key) == i.Value)
            && old.Categories.Count == seen.Categories.Count && old.Categories.All(c => seen.Categories.GetValueOrDefault(c.Key, -1) == c.Value)
            && old.Days.Select(d => (d.Date, d.Count)).SequenceEqual(seen.Days.Select(d => (d.Date, d.Count)))) return;
        Data.Seen = seen;
        Write();
    }

    /// <summary>The first category begins a row, and no screenshot is in two (a file changed by hand could say otherwise).</summary>
    private void Tidy()
    {
        if (_saved!.Categories.Count > 0) _saved.Categories[0].Beside = false;
        var known = new HashSet<string>();
        foreach (var c in _saved.Categories) c.Shots.RemoveAll(s => s is null || !known.Add(s));
        _of = null;
    }

    private void Save()
    {
        Tidy();
        Write();
        Changed?.Invoke();
    }

    private void Write()
    {
        try
        {
            if (ModalJson.IsUnread(_file))
            {
                Data.Categories.AddRange(Load().Categories.Where(saved => Data.Categories.All(c => c.Id != saved.Id)).ToList());
                Tidy();
            }
            ModalJson.WriteFile(_file, Data);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // It stays as arranged until Modal closes; the next change tries again
        }
    }
}
