using CatalogEngine.Diff;

namespace CatalogEngine.Targets;

/// <summary>
/// Where a catalog lives: a JSON directory, a shop database, a search index. The engine reads the current state,
/// decides what to write, and hands the target the changes plus the journal entry describing them.
/// </summary>
/// <remarks>
/// Implementations should persist the changes and the journal entry in one unit of work (one database transaction)
/// and should verify, inside that unit of work, that every <see cref="ItemTransition.Before"/> still matches the
/// stored item; otherwise throw <see cref="TargetConcurrencyException"/>. A target may apply either the field-level
/// <c>changes</c> or the complete <see cref="ItemTransition.After"/> states, whichever suits its storage. If it keeps
/// the catalog's source file list, it updates the list by the entry's difference from
/// <see cref="JournalEntry.CatalogSourceFilesBefore"/> to <see cref="JournalEntry.CatalogSourceFilesAfter"/> (files
/// removed there are removed, files added there are added), so a rollback restores the list as well.
/// </remarks>
public interface ITarget
{
    /// <summary>The current catalog.</summary>
    CatalogSnapshot GetSnapshot();

    /// <summary>Persists <paramref name="changes"/> and <paramref name="entry"/> atomically.</summary>
    void Apply(IReadOnlyList<Change> changes, JournalEntry entry);

    /// <summary>All journal entries, oldest first.</summary>
    IReadOnlyList<JournalEntry> GetJournal();
}
