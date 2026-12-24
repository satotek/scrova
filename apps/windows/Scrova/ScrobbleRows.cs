using System.Collections.ObjectModel;
using uniffi.scrova_ffi;

namespace Scrova;

/// <summary>Rows for a list of scrobbles, newest first.</summary>
public sealed partial class ScrobbleRows : ObservableCollection<ScrobbleRow>
{
    /// <summary>
    /// Makes the rows match <paramref name="records"/> while keeping the row objects of
    /// scrobbles that are still listed.
    /// </summary>
    internal void Sync(IReadOnlyList<ScrobbleRecord> records, AppServices services)
    {
        var now = DateTimeOffset.Now;
        for (var index = 0; index < records.Count; index++)
        {
            var record = records[index];
            if (index < Count && this[index].Id == record.Id)
            {
                this[index].Update(record, services, now);
            }
            else
            {
                Insert(index, new ScrobbleRow(record, services, now));
            }
        }

        while (Count > records.Count)
        {
            RemoveAt(Count - 1);
        }
    }

    internal void Append(IEnumerable<ScrobbleRecord> records, AppServices services)
    {
        var now = DateTimeOffset.Now;
        foreach (var record in records)
        {
            Add(new ScrobbleRow(record, services, now));
        }
    }
}
