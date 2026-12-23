using System.Collections.ObjectModel;

namespace Modal.ViewModels;

internal static class ListSync
{
    /// <summary>Puts <paramref name="target"/> in <paramref name="desired"/>'s order with as few moves as it takes (so rows aren't rebuilt).</summary>
    public static void Sync<T>(this ObservableCollection<T> target, IReadOnlyList<T> desired)
    {
        // What's gone goes first: then one thing taken out is one change, not a move of everything after it
        if (target.Count > 0)
        {
            var staying = desired.ToHashSet();
            for (var i = target.Count - 1; i >= 0; i--)
                if (!staying.Contains(target[i])) target.RemoveAt(i);
        }
        for (var i = 0; i < desired.Count; i++)
        {
            if (i < target.Count && EqualityComparer<T>.Default.Equals(target[i], desired[i])) continue;
            var at = target.IndexOf(desired[i]);
            if (at < 0) target.Insert(i, desired[i]);
            else target.Move(at, i);
        }
        while (target.Count > desired.Count) target.RemoveAt(target.Count - 1);
    }
}
