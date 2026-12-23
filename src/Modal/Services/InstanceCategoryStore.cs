using Modal.Core.Settings;
using Modal.ViewModels;

namespace Modal.Services;

/// <summary>
/// The Instances page's categories and its order. Which category an instance is in is the instance's own
/// (<c>Category</c> in its config, so it stays filed when it's copied or synced); the order is the player's, kept in
/// the settings: categories and instances in none mixed at the top level (<see cref="LauncherSettings.InstanceOrder"/>),
/// and each category's own (<see cref="InstanceCategory.Order"/>). Anything the order doesn't know yet (an instance just
/// made) shows first, in the store's order. Deleting a category files its instances nowhere, where it was; they're
/// never deleted with it.
/// </summary>
public sealed class InstanceCategoryStore
{
    private const string CategoryKey = "c:", InstanceKey = "i:";

    private readonly AppServices _services;

    public InstanceCategoryStore(AppServices services)
    {
        _services = services;
    }

    private LauncherSettings Settings => _services.Settings.Current;

    private List<InstanceCategory> List => Settings.InstanceCategories;

    /// <summary>Every category (in the order they were made: <see cref="Arrange"/> has the page's).</summary>
    public IReadOnlyList<InstanceCategory> All => List;

    /// <summary>A category was added, renamed, removed or moved, or an instance was filed or moved.</summary>
    public event Action? Changed;

    public InstanceCategory? Find(string? id) => id is null ? null : List.FirstOrDefault(c => c.Id == id);

    /// <summary>The category an instance is in, or null (none, or one that's since been deleted).</summary>
    public InstanceCategory? Of(InstanceViewModel instance) => Find(instance.Model.Config.Category);

    public static string KeyOf(InstanceCategory category) => CategoryKey + category.Id;

    public static string KeyOf(InstanceViewModel instance) => InstanceKey + instance.Id;

    // ------------------------------------------------------------------ the order

    /// <summary>One thing at the page's top level: a category, or an instance in none.</summary>
    public readonly record struct Entry(InstanceCategory? Category, InstanceViewModel? Instance)
    {
        public string Key => Category is not null ? KeyOf(Category) : KeyOf(Instance!);
    }

    /// <summary>The page as arranged: its top level in order, and each category's instances in order.</summary>
    public sealed record Layout(IReadOnlyList<Entry> Top, IReadOnlyDictionary<InstanceCategory, IReadOnlyList<InstanceViewModel>> Inside);

    public Layout Arrange()
    {
        var all = _services.InstanceStore.All;
        var byId = new Dictionary<string, InstanceViewModel>();
        foreach (var i in all) byId.TryAdd(i.Id, i);

        var inside = new Dictionary<InstanceCategory, IReadOnlyList<InstanceViewModel>>();
        foreach (var category in List)
        {
            var members = all.Where(i => Of(i) == category).ToList();
            inside[category] = Ordered(members, category.Order.Select(id => byId.GetValueOrDefault(id)));
        }

        var loose = all.Where(i => Of(i) is null).ToList();
        var top = new List<Entry>();
        if (Settings.InstanceOrder.Count == 0)
        {
            // Never arranged: the categories, then the rest (the newest first)
            top.AddRange(List.Select(c => new Entry(c, null)));
            top.AddRange(loose.Select(i => new Entry(null, i)));
            return new Layout(top, inside);
        }
        var placed = new HashSet<string>();
        foreach (var key in Settings.InstanceOrder)
        {
            if (!placed.Add(key)) continue;
            if (key.StartsWith(CategoryKey) && Find(key[CategoryKey.Length..]) is { } c) top.Add(new Entry(c, null));
            else if (key.StartsWith(InstanceKey) && byId.GetValueOrDefault(key[InstanceKey.Length..]) is { } i && Of(i) is null) top.Add(new Entry(null, i));
        }
        // New ones: an instance first, a category last
        top.InsertRange(0, loose.Where(i => !placed.Contains(KeyOf(i))).Select(i => new Entry(null, i)));
        top.AddRange(List.Where(c => !placed.Contains(KeyOf(c))).Select(c => new Entry(c, null)));
        return new Layout(top, inside);
    }

    /// <summary><paramref name="members"/> in <paramref name="order"/>'s order, ones it doesn't have first.</summary>
    private static List<InstanceViewModel> Ordered(List<InstanceViewModel> members, IEnumerable<InstanceViewModel?> order)
    {
        var known = order.OfType<InstanceViewModel>().Where(members.Contains).Distinct().ToList();
        return members.Where(m => !known.Contains(m)).Concat(known).ToList();
    }

    /// <summary>Writes the page's order down as it is, so a move changes only what moved.</summary>
    private Layout Freeze()
    {
        var layout = Arrange();
        Settings.InstanceOrder = layout.Top.Select(e => e.Key).ToList();
        foreach (var (category, members) in layout.Inside) category.Order = members.Select(i => i.Id).ToList();
        return layout;
    }

    /// <summary>
    /// Puts an instance in <paramref name="into"/> (null: in no category, at the top level), before the entry with key
    /// <paramref name="before"/> (an instance's, or at the top level a category's too; null: at the end).
    /// </summary>
    public void Place(InstanceViewModel instance, InstanceCategory? into, string? before)
    {
        Freeze();
        var key = KeyOf(instance);
        if (key == before) return;
        Settings.InstanceOrder.Remove(key);
        foreach (var c in List) c.Order.Remove(instance.Id);
        if (into is null) Insert(Settings.InstanceOrder, key, before);
        else Insert(into.Order, instance.Id, before?.StartsWith(InstanceKey) == true ? before[InstanceKey.Length..] : null);
        File(instance, into);
        Save();
    }

    /// <summary>Puts a category before the top-level entry with key <paramref name="before"/> (null: at the end).</summary>
    public void Place(InstanceCategory category, string? before)
    {
        Freeze();
        var key = KeyOf(category);
        if (key == before) return;
        Settings.InstanceOrder.Remove(key);
        Insert(Settings.InstanceOrder, key, before);
        Save();
    }

    private static void Insert(List<string> list, string item, string? before)
    {
        var at = before is null ? -1 : list.IndexOf(before);
        if (at < 0) list.Add(item);
        else list.Insert(at, item);
    }

    // ------------------------------------------------------------------ categories

    /// <summary>A new category, at the end.</summary>
    public InstanceCategory Create(string name)
    {
        Freeze();
        var category = new InstanceCategory { Name = name.Trim() };
        List.Add(category);
        Settings.InstanceOrder.Add(KeyOf(category));
        Save();
        return category;
    }

    public void Rename(InstanceCategory category, string name)
    {
        name = name.Trim();
        if (name.Length == 0 || name == category.Name) return;
        category.Name = name;
        Save();
    }

    /// <summary>Removes the category; its instances stay, filed in no category, where it was.</summary>
    public void Delete(InstanceCategory category)
    {
        var layout = Freeze();
        if (!List.Remove(category)) return;
        var members = layout.Inside.GetValueOrDefault(category) ?? [];
        var at = Settings.InstanceOrder.IndexOf(KeyOf(category));
        if (at >= 0)
        {
            Settings.InstanceOrder.RemoveAt(at);
            Settings.InstanceOrder.InsertRange(at, members.Select(KeyOf));
        }
        foreach (var instance in members) File(instance, null);
        Save();
    }

    public void SetOpen(InstanceCategory category, bool open)
    {
        if (category.IsOpen == open) return;
        category.IsOpen = open;
        _services.Settings.Save(); // only how it's shown: nothing else needs to hear about it
    }

    /// <summary>
    /// Moves a category above the category before it (<paramref name="by"/> below 0) or below the one after it, or to
    /// the very top or end when there's none.
    /// </summary>
    public void Reorder(InstanceCategory category, int by)
    {
        Freeze();
        var order = Settings.InstanceOrder;
        var key = KeyOf(category);
        var from = order.IndexOf(key);
        if (from < 0) return;
        order.RemoveAt(from);
        int to;
        if (by < 0)
        {
            var previous = from == 0 ? -1 : order.FindLastIndex(from - 1, k => k.StartsWith(CategoryKey));
            to = Math.Max(previous, 0);
        }
        else
        {
            var next = from >= order.Count ? -1 : order.FindIndex(from, k => k.StartsWith(CategoryKey));
            to = next < 0 ? order.Count : next + 1;
        }
        order.Insert(to, key);
        Save();
    }

    /// <summary>
    /// Files an instance in a category (first in it), or in none (null: just after the category it was in).
    /// </summary>
    public void Move(InstanceViewModel instance, InstanceCategory? to)
    {
        var layout = Arrange();
        if (to is not null)
        {
            var first = layout.Inside.GetValueOrDefault(to)?.FirstOrDefault(i => i != instance);
            Place(instance, to, first is null ? null : KeyOf(first));
            return;
        }
        string? before = null;
        if (Of(instance) is { } from)
        {
            var at = layout.Top.ToList().FindIndex(e => e.Category == from);
            if (at >= 0 && at + 1 < layout.Top.Count) before = layout.Top[at + 1].Key;
        }
        Place(instance, null, before);
    }

    private void File(InstanceViewModel instance, InstanceCategory? to)
    {
        if (instance.Model.Config.Category == to?.Id) return;
        instance.Model.Config.Category = to?.Id;
        _services.Instances.Save(instance.Model);
    }

    private void Save()
    {
        _services.Settings.Save();
        Changed?.Invoke();
    }
}
