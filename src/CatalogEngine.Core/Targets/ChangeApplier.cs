using System.Globalization;
using System.Security.Cryptography;
using CatalogEngine.Diff;

namespace CatalogEngine.Targets;

public sealed record ApplyOptions
{
    public static ApplyOptions Default { get; } = new();

    /// <summary>
    /// Override value conflicts (the target changed a field since the diff). Structural conflicts, such as adding
    /// an item that already exists or changing one that no longer exists, are never forced.
    /// </summary>
    public bool Force { get; init; }
}

/// <summary>Applies selected changes to a target and rolls journaled operations back.</summary>
/// <remarks>
/// Every operation is checked optimistically: each change states the value it expects to replace, and nothing is
/// written if any expectation fails (unless forced). This is what makes it safe to review a diff in the morning and
/// apply it in the afternoon, and to roll back last week's import without clobbering today's manual edits.
/// </remarks>
public sealed class ChangeApplier
{
    private readonly TimeProvider _time;

    public ChangeApplier(TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
    }

    /// <summary>
    /// Applies the changes with the given ids (all non-blocked changes when <paramref name="selectedIds"/> is null)
    /// and returns the journal entry that was written.
    /// </summary>
    /// <exception cref="CatalogEngineException">Unknown, blocked, edited or duplicate changes; nothing to apply.</exception>
    /// <exception cref="ApplyConflictException">The target diverged from the change set.</exception>
    public JournalEntry Apply(ITarget target, ChangeSet changeSet, IEnumerable<string>? selectedIds, string actor, ApplyOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(changeSet);
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);

        var selected = Select(changeSet, selectedIds);
        Validate(selected);
        return Execute(target, selected, actor, JournalOperation.Apply, reverts: null, changeSet.New.SourceFiles, options ?? ApplyOptions.Default);
    }

    /// <summary>
    /// Applies the exact inverse of journal entry <paramref name="journalId"/> and journals it as a rollback.
    /// </summary>
    /// <exception cref="CatalogEngineException">Unknown entry, or the entry was already rolled back.</exception>
    /// <exception cref="ApplyConflictException">The target changed those fields since the entry was written.</exception>
    public JournalEntry Rollback(ITarget target, string journalId, string actor, ApplyOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(journalId);
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);

        var journal = target.GetJournal();
        var entry = journal.FirstOrDefault(e => e.Id == journalId)
            ?? throw new CatalogEngineException($"Journal entry '{journalId}' was not found.");
        var reverter = journal.FirstOrDefault(e => e.Reverts == journalId);
        if (reverter is not null)
        {
            throw new CatalogEngineException($"Journal entry '{journalId}' was already rolled back by '{reverter.Id}'.");
        }

        var transitions = entry.Items.ToDictionary(t => t.Key, StringComparer.Ordinal);
        var inverse = entry.Changes
            .Reverse()
            .Select(change => Invert(change, transitions.GetValueOrDefault(change.Key)
                ?? throw new CatalogEngineException($"Journal entry '{journalId}' has no recorded state for '{change.Key}'.")))
            .ToList();

        return Execute(target, inverse, actor, JournalOperation.Rollback, journalId, entry.SourceFiles, options ?? ApplyOptions.Default);
    }

    /// <summary>Dry run: the conflicts the given changes would hit against <paramref name="current"/>.</summary>
    public static IReadOnlyList<ApplyConflict> FindConflicts(IReadOnlyDictionary<string, CatalogItem> current, IEnumerable<Change> changes)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(changes);
        return changes.Select(c => Check(current, c)).OfType<ApplyConflict>().ToList();
    }

    private JournalEntry Execute(
        ITarget target,
        IReadOnlyList<Change> changes,
        string actor,
        JournalOperation operation,
        string? reverts,
        IReadOnlyList<SourceFile> sourceFiles,
        ApplyOptions options)
    {
        var verb = operation == JournalOperation.Apply ? "apply" : "roll back";
        IReadOnlyDictionary<string, CatalogItem> current;
        try
        {
            current = target.GetSnapshot().ToDictionary();
        }
        catch (CatalogEngineException ex)
        {
            throw new CatalogEngineException($"Refusing to {verb}: the target catalog is not consistent. {ex.Message}", ex);
        }

        var conflicts = FindConflicts(current, changes);
        if (conflicts.Count > 0 && (!options.Force || conflicts.Any(c => !c.CanForce)))
        {
            throw new ApplyConflictException(conflicts, verb);
        }

        var working = new Dictionary<string, CatalogItem>(current, StringComparer.Ordinal);
        var before = new Dictionary<string, CatalogItem?>(StringComparer.Ordinal);
        foreach (var change in changes)
        {
            before.TryAdd(change.Key, working.GetValueOrDefault(change.Key));
            Mutate(working, change);
        }

        var now = _time.GetUtcNow();
        var entry = new JournalEntry
        {
            Id = NewJournalId(now),
            Actor = actor.Trim(),
            Utc = now,
            Operation = operation,
            Reverts = reverts,
            Forced = conflicts.Count > 0,
            SourceFiles = sourceFiles,
            Changes = changes,
            Items = before
                .OrderBy(b => b.Key, StringComparer.Ordinal)
                .Select(b => new ItemTransition(b.Key, b.Value, working.GetValueOrDefault(b.Key)))
                .ToList(),
        };

        target.Apply(changes, entry);
        return entry;
    }

    private static List<Change> Select(ChangeSet changeSet, IEnumerable<string>? selectedIds)
    {
        List<Change> selected;
        if (selectedIds is null)
        {
            selected = changeSet.Changes.Where(c => !c.IsBlocked).ToList();
        }
        else
        {
            var ids = selectedIds.Select(id => id.Trim()).Where(id => id.Length > 0).ToHashSet(StringComparer.Ordinal);
            var unknown = ids.Where(id => changeSet.Find(id) is null).Order(StringComparer.Ordinal).ToList();
            if (unknown.Count > 0)
            {
                throw new CatalogEngineException($"Unknown change id(s): {string.Join(", ", unknown)}.");
            }

            // Keep change-set order so the journal reads the same way as the review.
            selected = changeSet.Changes.Where(c => ids.Contains(c.Id)).ToList();
            var blocked = selected.Where(c => c.IsBlocked).ToList();
            if (blocked.Count > 0)
            {
                throw new CatalogEngineException(
                    $"Blocked change(s) cannot be applied: {string.Join(", ", blocked.Select(c => $"{c.Id} ({c.Key}: {c.Flags})"))}.");
            }
        }

        if (selected.Count == 0)
        {
            throw new CatalogEngineException("Nothing to apply: no applicable changes were selected.");
        }

        return selected;
    }

    private static void Validate(IReadOnlyList<Change> changes)
    {
        foreach (var change in changes)
        {
            if (!string.Equals(change.ComputeId(), change.Id, StringComparison.Ordinal))
            {
                throw new CatalogEngineException(
                    $"Change '{change.Id}' ({change.Key} {change.Field}) does not match its content; the change file was edited after the diff. Re-run the diff.");
            }

            var structurallyValid = change.Kind switch
            {
                ChangeKind.Added or ChangeKind.Removed => change.IsItemLevel && change.Item?.Key == change.Key,
                ChangeKind.Changed => !change.IsItemLevel && ItemField.IsValid(change.Field),
                _ => false,
            };
            if (!structurallyValid)
            {
                throw new CatalogEngineException($"Change '{change.Id}' is malformed ({change.Kind} on '{change.Field}').");
            }
        }

        var duplicate = changes.GroupBy(c => (c.Key, c.Field)).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
        {
            throw new CatalogEngineException($"More than one selected change targets {duplicate.Key.Key} {duplicate.Key.Field}.");
        }
    }

    private static ApplyConflict? Check(IReadOnlyDictionary<string, CatalogItem> current, Change change)
    {
        var existing = current.GetValueOrDefault(change.Key);
        switch (change.Kind)
        {
            case ChangeKind.Added when existing is not null:
                return new ApplyConflict(change.Id, change.Key, change.Field, "absent", existing.Code, CanForce: false, "the item already exists");

            case ChangeKind.Removed when existing is null:
                return new ApplyConflict(change.Id, change.Key, change.Field, change.Item?.Code, null, CanForce: false, "the item no longer exists");

            case ChangeKind.Removed when !existing.ContentEquals(change.Item):
                return new ApplyConflict(change.Id, change.Key, change.Field, change.Item?.ContentFingerprint()[..12], existing.ContentFingerprint()[..12], CanForce: true, "the item was modified");

            case ChangeKind.Changed when existing is null:
                return new ApplyConflict(change.Id, change.Key, change.Field, change.Old, null, CanForce: false, "the item no longer exists");

            case ChangeKind.Changed:
                var actual = ItemField.Read(existing, change.Field);
                return string.Equals(actual, change.Old, StringComparison.Ordinal)
                    ? null
                    : new ApplyConflict(change.Id, change.Key, change.Field, change.Old, actual, CanForce: true, "the value was modified");

            default:
                return null;
        }
    }

    private static void Mutate(Dictionary<string, CatalogItem> items, Change change)
    {
        switch (change.Kind)
        {
            case ChangeKind.Added:
                items[change.Key] = change.Item!;
                break;
            case ChangeKind.Removed:
                items.Remove(change.Key);
                break;
            case ChangeKind.Changed:
                var existing = items[change.Key];
                items[change.Key] = ItemField.Write(existing, change.Field, change.New) with { Source = change.Source ?? existing.Source };
                break;
        }
    }

    private static Change Invert(Change change, ItemTransition transition) => change.Kind switch
    {
        ChangeKind.Added => Change.Removed(transition.After
            ?? throw new CatalogEngineException($"Cannot invert the addition of '{change.Key}': no state after it was recorded.")),
        ChangeKind.Removed => Change.Added(transition.Before
            ?? throw new CatalogEngineException($"Cannot invert the removal of '{change.Key}': no state before it was recorded.")),
        _ => Change.FieldChanged(
            change.Key,
            change.Field,
            transition.After is null ? null : ItemField.Read(transition.After, change.Field),
            transition.Before is null ? null : ItemField.Read(transition.Before, change.Field),
            transition.Before?.Source),
    };

    private static string NewJournalId(DateTimeOffset now) =>
        now.UtcDateTime.ToString("yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture)
        + "-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(3));
}
