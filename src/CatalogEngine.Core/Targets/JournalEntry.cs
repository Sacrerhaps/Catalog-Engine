using CatalogEngine.Diff;

namespace CatalogEngine.Targets;

public enum JournalOperation
{
    Apply,
    Rollback,
}

/// <summary>The complete state of one item before and after a journaled operation (null = absent).</summary>
public sealed record ItemTransition(string Key, CatalogItem? Before, CatalogItem? After)
{
    public string Key { get; init; } = Key ?? throw new ArgumentException("An item transition needs a key.", nameof(Key));
}

/// <summary>
/// An audit record of one apply or rollback: who, when, which changes, and the full before/after state of every
/// touched item. Rollback is computed from the recorded states, not from the change file, so it stays exact even
/// when the apply was forced over diverged values.
/// </summary>
public sealed record JournalEntry
{
    public const int CurrentSchemaVersion = 1;

    private readonly IReadOnlyList<SourceFile> _sourceFiles = [];
    private readonly IReadOnlyList<SourceFile>? _catalogSourceFilesBefore;
    private readonly IReadOnlyList<SourceFile>? _catalogSourceFilesAfter;
    private readonly IReadOnlyList<Change> _changes = [];
    private readonly IReadOnlyList<ItemTransition> _items = [];

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public required string Id { get; init; }

    public required string Actor { get; init; }

    public required DateTimeOffset Utc { get; init; }

    public required JournalOperation Operation { get; init; }

    /// <summary>For rollbacks: the id of the entry this one reverts.</summary>
    public string? Reverts { get; init; }

    /// <summary>True when the operation overrode optimistic-concurrency conflicts.</summary>
    public bool Forced { get; init; }

    /// <summary>
    /// The target's own id for this operation, when it keeps one: for a store reached through the Catalog Target API,
    /// the receipt id of the change set (the store's journal entry). Set by the target as it records the entry; null
    /// for targets that keep no journal of their own.
    /// </summary>
    public string? TargetReceiptId { get; init; }

    /// <summary>Source files of the snapshot the changes came from (for a rollback: those of the reverted entry).</summary>
    public IReadOnlyList<SourceFile> SourceFiles
    {
        get => _sourceFiles;
        init => _sourceFiles = Guard.NoNullEntries(value, "sourceFiles");
    }

    /// <summary>
    /// The target catalog's source file list before this operation. Together with
    /// <see cref="CatalogSourceFilesAfter"/> it lets a rollback restore the list, not only the items. Null in entries
    /// written before the list was journaled; targets then fall back to adding <see cref="SourceFiles"/>.
    /// </summary>
    public IReadOnlyList<SourceFile>? CatalogSourceFilesBefore
    {
        get => _catalogSourceFilesBefore;
        init => _catalogSourceFilesBefore = value is null ? null : Guard.NoNullEntries(value, "catalogSourceFilesBefore");
    }

    /// <summary>The target catalog's source file list after this operation (see <see cref="CatalogSourceFilesBefore"/>).</summary>
    public IReadOnlyList<SourceFile>? CatalogSourceFilesAfter
    {
        get => _catalogSourceFilesAfter;
        init => _catalogSourceFilesAfter = value is null ? null : Guard.NoNullEntries(value, "catalogSourceFilesAfter");
    }

    /// <summary>The changes as selected for this operation.</summary>
    public required IReadOnlyList<Change> Changes
    {
        get => _changes;
        init => _changes = Guard.NoNullEntries(value, "changes");
    }

    /// <summary>One transition per touched key, ordered by key.</summary>
    public required IReadOnlyList<ItemTransition> Items
    {
        get => _items;
        init => _items = Guard.NoNullEntries(value, "items");
    }
}

/// <summary>Questions about a journal as a whole (entries oldest first, as <see cref="ITarget.GetJournal"/> returns them).</summary>
public static class JournalHistory
{
    /// <summary>
    /// For every entry whose effect is currently undone, the rollback that undoes it. A rollback that was itself
    /// rolled back undoes nothing any more, so rolling back a rollback puts the original entry back in effect (and
    /// it can be rolled back again).
    /// </summary>
    public static IReadOnlyDictionary<string, JournalEntry> ActiveRollbacks(IReadOnlyList<JournalEntry> journal)
    {
        ArgumentNullException.ThrowIfNull(journal);
        var active = new Dictionary<string, JournalEntry>(StringComparer.Ordinal);

        // A rollback always comes after the entry it reverts, so walking from the newest entry resolves every
        // rollback's own state before the state of the entry it points to.
        for (var i = journal.Count - 1; i >= 0; i--)
        {
            var entry = journal[i];
            if (entry.Reverts is { } reverted && !active.ContainsKey(entry.Id))
            {
                active.TryAdd(reverted, entry);
            }
        }

        return active;
    }

    /// <summary>The rollback currently undoing entry <paramref name="journalId"/>, or null when it is in effect.</summary>
    public static JournalEntry? FindActiveRollback(IReadOnlyList<JournalEntry> journal, string journalId) =>
        ActiveRollbacks(journal).GetValueOrDefault(journalId);
}
