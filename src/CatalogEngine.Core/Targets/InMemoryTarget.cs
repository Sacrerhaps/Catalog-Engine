using CatalogEngine.Diff;

namespace CatalogEngine.Targets;

/// <summary>A target held in memory; handy for tests and as the smallest possible <see cref="ITarget"/> example.</summary>
public sealed class InMemoryTarget : ITarget
{
    private readonly List<JournalEntry> _journal = [];
    private readonly Lock _gate = new();
    private CatalogSnapshot _snapshot;

    public InMemoryTarget(CatalogSnapshot? initial = null)
    {
        _snapshot = initial ?? CatalogSnapshot.Empty;
    }

    public CatalogSnapshot GetSnapshot()
    {
        lock (_gate)
        {
            return _snapshot;
        }
    }

    public IReadOnlyList<JournalEntry> GetJournal()
    {
        lock (_gate)
        {
            return _journal.ToList();
        }
    }

    public void Apply(IReadOnlyList<Change> changes, JournalEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        lock (_gate)
        {
            var items = _snapshot.Items.ToDictionary(i => i.Key, StringComparer.Ordinal);
            TransitionWriter.Apply(items, entry);
            _snapshot = _snapshot with
            {
                CreatedUtc = entry.Utc,
                Items = items.Values.OrderBy(i => i.Key, StringComparer.Ordinal).ToList(),
                SourceFiles = TransitionWriter.MergeSourceFiles(_snapshot.SourceFiles, entry.SourceFiles),
            };
            _journal.Add(entry);
        }
    }

    /// <summary>Replaces the catalog without journaling, to simulate an edit made outside the engine.</summary>
    public void Overwrite(CatalogSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        lock (_gate)
        {
            _snapshot = snapshot;
        }
    }
}
