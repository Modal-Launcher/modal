using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Modal.Core.Worlds;
using Modal.Services;

namespace Modal.ViewModels.Pages;

/// <summary>One thing to filter by: an instance, a category, or a stretch of time. A click picks it or lets it go.</summary>
public sealed partial class ScreenshotChoice(ScreenshotFilters owner, string id, Func<Screenshot, bool>? matches) : ObservableObject
{
    public string Id { get; } = id;

    /// <summary>Which screenshots it stands for (null: all of them, letting the others of its kind go).</summary>
    internal Func<Screenshot, bool>? Matches { get; set; } = matches;

    [ObservableProperty] private string _name = "";
    [ObservableProperty] private bool _isSelected;

    /// <summary>How many it would show, with the other kinds of filter as they are.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountText), nameof(IsNone))]
    private int _count;

    public string CountText => Count.ToString("N0", CultureInfo.CurrentCulture);
    public bool IsNone => Count == 0 && !IsSelected;

    [RelayCommand]
    private void Toggle() => owner.Toggle(this);
}

/// <summary>
/// What narrows the Screenshots page: any of its instances, any of its categories, and when they were taken. Of one kind,
/// any that's picked will do; the kinds together all have to match. Each choice says how many it would show.
/// </summary>
public sealed partial class ScreenshotFilters(ScreenshotsViewModel owner) : ObservableObject
{
    private const string Everything = "", NoCategory = "-";

    private readonly HashSet<string> _instances = new(), _categories = new();
    private string _time = Everything;

    /// <summary>"All", then every instance with screenshots.</summary>
    public ObservableCollection<ScreenshotChoice> Instances { get; } = new();

    /// <summary>Every category, and "No category".</summary>
    public ObservableCollection<ScreenshotChoice> Categories { get; } = new();

    /// <summary>"Any time", "Today", "Last 7 days", … and one of <see cref="Months"/>: a single one of them all.</summary>
    public ObservableCollection<ScreenshotChoice> Times { get; } = new();

    /// <summary>The months there are screenshots from, newest first.</summary>
    public ObservableCollection<ScreenshotChoice> Months { get; } = new();

    /// <summary>The picked ones that aren't in the row of instances, each with an × there.</summary>
    public ObservableCollection<ScreenshotChoice> Active { get; } = new();

    /// <summary>Instances to pick from only help with more than one.</summary>
    public bool HasInstances => Instances.Count > 2;
    public bool HasCategories => Categories.Count > 0;
    public bool HasMonths => Months.Count > 1;

    public int ActiveCount => _instances.Count + _categories.Count + (_time == Everything ? 0 : 1);
    public bool HasActive => ActiveCount > 0;
    public string ActiveText => ActiveCount.ToString("N0", CultureInfo.CurrentCulture);

    /// <summary>The one instance picked, when it's just one.</summary>
    internal string? OnlyInstance => _instances.Count == 1 ? _instances.First() : null;

    /// <summary>A category that's picked shows even with nothing in it.</summary>
    internal bool IsPicked(ScreenshotCategory category) => _categories.Contains(category.Id);

    // ------------------------------------------------------------------ picking

    internal void Toggle(ScreenshotChoice choice)
    {
        if (Instances.Contains(choice)) Flip(_instances, choice.Id);
        else if (Categories.Contains(choice)) Flip(_categories, choice.Id);
        else _time = _time == choice.Id ? Everything : choice.Id;
        owner.Move(owner.Apply);

        static void Flip(HashSet<string> picked, string id)
        {
            if (id == Everything) picked.Clear();
            else if (!picked.Remove(id)) picked.Add(id);
        }
    }

    [RelayCommand]
    private void Clear()
    {
        if (!HasActive) return;
        _instances.Clear();
        _categories.Clear();
        _time = Everything;
        owner.Move(owner.Apply);
    }

    // ------------------------------------------------------------------ what's left

    /// <summary>
    /// The choices there are now, with how many each would show, and the screenshots that match what's picked. What's
    /// picked and isn't there any more (the last screenshot of an instance deleted) is let go.
    /// </summary>
    internal List<Screenshot> Apply(IReadOnlyList<Screenshot> all, ScreenshotCategories categories, IEnumerable<(string Id, string Name)> instances, DateTime today)
    {
        var mine = all.Select(s => s.Instance.Id).ToHashSet();
        var shown = instances.Where(i => mine.Contains(i.Id)).ToList();
        Offer(Instances, shown.Count == 0 ? [] : shown.Select(i => Choice(i.Id, i.Name, s => s.Instance.Id == i.Id)).Prepend(Choice(Everything, "All", null)));

        string CategoryOf(Screenshot s) => categories.Of(s.Key)?.Id ?? NoCategory;
        Offer(Categories, categories.All.Count == 0 ? [] : categories.All
            .Select(c => Choice(c.Id, c.Name, s => CategoryOf(s) == c.Id))
            .Append(Choice(NoCategory, "No category", s => CategoryOf(s) == NoCategory)));

        Func<Screenshot, bool> Since(DateTime day) => s => s.Taken >= day;
        Offer(Times, all.Count == 0 ? [] : new (string, string, Func<Screenshot, bool>?)[]
        {
            (Everything, "Any time", null),
            ("today", "Today", Since(today)),
            ("7", "Last 7 days", Since(today.AddDays(-6))),
            ("30", "Last 30 days", Since(today.AddDays(-29))),
            ("year", "This year", Since(new DateTime(today.Year, 1, 1))),
        });
        Offer(Months, all.Select(s => new DateTime(s.Taken.Year, s.Taken.Month, 1)).Distinct().OrderDescending()
            .Select(m => Choice($"{m:yyyy-MM}", Formatting.Date(m, d => d.MonthYear, "MMMM yyyy"), s => s.Taken >= m && s.Taken < m.AddMonths(1))));

        _instances.IntersectWith(Instances.Select(c => c.Id));
        _categories.IntersectWith(Categories.Select(c => c.Id));
        if (!Times.Concat(Months).Any(c => c.Id == _time)) _time = Everything;

        foreach (var c in Instances) c.IsSelected = c.Id == Everything ? _instances.Count == 0 : _instances.Contains(c.Id);
        foreach (var c in Categories) c.IsSelected = _categories.Contains(c.Id);
        foreach (var c in Times.Concat(Months)) c.IsSelected = c.Id == _time;

        // Each kind on its own, so a choice can count what it would show with the other kinds as they are
        Func<Screenshot, bool> Any(IEnumerable<ScreenshotChoice> kind)
        {
            var picked = kind.Where(c => c.IsSelected && c.Matches is not null).Select(c => c.Matches!).ToList();
            return picked.Count == 0 ? _ => true : s => picked.Any(m => m(s));
        }
        var byInstance = Any(Instances);
        var byCategory = Any(Categories);
        var byTime = Any(Times.Concat(Months));
        void CountUp(IEnumerable<ScreenshotChoice> kind, Func<Screenshot, bool> others)
        {
            var rest = all.Where(others).ToList();
            foreach (var c in kind) c.Count = c.Matches is null ? rest.Count : rest.Count(c.Matches);
        }
        CountUp(Instances, s => byCategory(s) && byTime(s));
        CountUp(Categories, s => byInstance(s) && byTime(s));
        CountUp(Times.Concat(Months), s => byInstance(s) && byCategory(s));

        Active.Sync(Times.Concat(Months).Where(c => c.IsSelected && c.Matches is not null)
            .Concat(Categories.Where(c => c.IsSelected)).ToList());
        OnPropertyChanged(nameof(HasInstances));
        OnPropertyChanged(nameof(HasCategories));
        OnPropertyChanged(nameof(HasMonths));
        OnPropertyChanged(nameof(ActiveCount));
        OnPropertyChanged(nameof(HasActive));
        OnPropertyChanged(nameof(ActiveText));
        return all.Where(s => byInstance(s) && byCategory(s) && byTime(s)).ToList();
    }

    private static (string Id, string Name, Func<Screenshot, bool>? Matches) Choice(string id, string name, Func<Screenshot, bool>? matches) => (id, name, matches);

    /// <summary>Puts a kind's choices up, keeping the ones already there (what's picked and under the pointer stays put).</summary>
    private void Offer(ObservableCollection<ScreenshotChoice> kind, IEnumerable<(string Id, string Name, Func<Screenshot, bool>? Matches)> choices)
    {
        var known = kind.ToDictionary(c => c.Id);
        kind.Sync(choices.Select(c =>
        {
            var choice = known.GetValueOrDefault(c.Id) ?? new ScreenshotChoice(this, c.Id, c.Matches);
            choice.Name = c.Name;
            choice.Matches = c.Matches; // ("today" moves on)
            return choice;
        }).ToList());
    }

    /// <summary>The instances and how many each had when they were last read, until they've been read again.</summary>
    internal void Preview(IReadOnlyList<(string Id, string Name, int Count)> instances)
    {
        Offer(Instances, instances.Count == 0 ? [] : instances.Select(i => Choice(i.Id, i.Name, s => s.Instance.Id == i.Id)).Prepend(Choice(Everything, "All", null)));
        foreach (var c in Instances)
        {
            c.IsSelected = c.Id == Everything;
            c.Count = c.Id == Everything ? instances.Sum(i => i.Count) : instances.First(i => i.Id == c.Id).Count;
        }
        OnPropertyChanged(nameof(HasInstances));
    }
}
