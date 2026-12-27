using System.Collections.ObjectModel;

namespace StudyJit.ViewModels;

/// <summary>Bringing a list on screen up to date without making every row again.</summary>
public static class Lists
{
    /// <summary>
    /// Makes <paramref name="shown"/> the same as <paramref name="next"/>: rows that are gone go, new ones come in where
    /// they belong, and the others stay as they are, brought up to date with <paramref name="update"/> (old, new).
    /// </summary>
    public static void Show<T>(this ObservableCollection<T> shown, IReadOnlyList<T> next, Func<T, int> id, Action<T, T> update)
    {
        var keep = next.Select(id).ToHashSet();
        for (var i = shown.Count - 1; i >= 0; i--)
            if (!keep.Contains(id(shown[i])))
                shown.RemoveAt(i);
        for (var i = 0; i < next.Count; i++)
        {
            var at = i;
            while (at < shown.Count && id(shown[at]) != id(next[i]))
                at++;
            if (at == shown.Count)
            {
                shown.Insert(i, next[i]);
                continue;
            }
            if (at != i)
            {
                var moved = shown[at];
                shown.RemoveAt(at);
                shown.Insert(i, moved);
            }
            update(shown[i], next[i]);
        }
    }
}
