using CatalogEngine.Diff;

namespace CatalogEngine.Targets;

public enum JournalOperation
{
    Apply,
    Rollback,
}

/// <summary>The complete state of one item before and after a journaled operation (null = absent).</summary>
public sealed record ItemTransition(string Key, CatalogItem? Before, CatalogItem? After);

/// <summary>
/// An audit record of one apply or rollback: who, when, which changes, and the full before/after state of every
/// touched item. Rollback is computed from the recorded states, not from the change file, so it stays exact even
/// when the apply was forced over diverged values.
/// </summary>
public sealed record JournalEntry
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public required string Id { get; init; }

    public required string Actor { get; init; }

    public required DateTimeOffset Utc { get; init; }

    public required JournalOperation Operation { get; init; }

    /// <summary>For rollbacks: the id of the entry this one reverts.</summary>
    public string? Reverts { get; init; }

    /// <summary>True when the operation overrode optimistic-concurrency conflicts.</summary>
    public bool Forced { get; init; }

    /// <summary>Source files of the snapshot the changes came from.</summary>
    public IReadOnlyList<SourceFile> SourceFiles { get; init; } = [];

    /// <summary>The changes as selected for this operation.</summary>
    public required IReadOnlyList<Change> Changes { get; init; }

    /// <summary>One transition per touched key, ordered by key.</summary>
    public required IReadOnlyList<ItemTransition> Items { get; init; }
}
