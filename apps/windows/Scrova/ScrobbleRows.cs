using System.Collections.ObjectModel;

namespace Scrova;

/// <summary>Rows for a list of scrobbles, newest first.</summary>
public sealed partial class ScrobbleRows : ObservableCollection<ScrobbleRow>
{
    /// <summary>
    /// Makes the rows match <paramref name="scrobbles"/> while keeping the row objects of
    /// scrobbles that are still listed.
    /// </summary>
    /// <remarks>
    /// Only handles new scrobbles at the top efficiently, because history is never reordered or
    /// removed from. Any other difference still ends up right, but recreates the rows below it.
    /// </remarks>
    internal void Sync(IReadOnlyList<ScrobbleWithCover> scrobbles)
    {
        var now = DateTimeOffset.Now;
        for (var index = 0; index < scrobbles.Count; index++)
        {
            var scrobble = scrobbles[index];
            if (index < Count && this[index].Id == scrobble.Record.Id)
            {
                this[index].Update(scrobble, now);
            }
            else
            {
                Insert(index, new ScrobbleRow(scrobble, now));
            }
        }

        while (Count > scrobbles.Count)
        {
            RemoveAt(Count - 1);
        }
    }

    internal void Append(IEnumerable<ScrobbleWithCover> scrobbles)
    {
        var now = DateTimeOffset.Now;
        foreach (var scrobble in scrobbles)
        {
            Add(new ScrobbleRow(scrobble, now));
        }
    }

    internal void RefreshAges()
    {
        var now = DateTimeOffset.Now;
        foreach (var row in this)
        {
            row.RefreshAge(now);
        }
    }
}
