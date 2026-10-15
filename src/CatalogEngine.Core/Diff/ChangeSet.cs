using System.Text.Json.Serialization;

namespace CatalogEngine.Diff;

/// <summary>Who produced a side of the diff, kept so a change file explains itself.</summary>
public sealed record SnapshotInfo(string? ProfileName, DateTimeOffset CreatedUtc, int ItemCount, IReadOnlyList<SourceFile> SourceFiles)
{
    public static SnapshotInfo From(CatalogSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return new SnapshotInfo(snapshot.ProfileName, snapshot.CreatedUtc, snapshot.Items.Count, snapshot.SourceFiles);
    }
}

public sealed record ChangeSummary(int Added, int Removed, int ChangedItems, int FieldChanges, int Unchanged, int Flagged, int Blocked);

/// <summary>
/// Everything that differs between two snapshots, in deterministic order (key, then field). Serializable, so the
/// diff can be reviewed in one place and applied in another.
/// </summary>
public sealed record ChangeSet
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public DateTimeOffset CreatedUtc { get; init; }

    public required SnapshotInfo Old { get; init; }

    public required SnapshotInfo New { get; init; }

    public decimal PriceJumpThresholdPercent { get; init; }

    public required IReadOnlyList<Change> Changes { get; init; }

    /// <summary>Keys present on both sides with no difference at all.</summary>
    public int UnchangedCount { get; init; }

    /// <summary>Counts for a review header. Blocked changes are counted only under <see cref="ChangeSummary.Blocked"/>.</summary>
    public ChangeSummary Summary => new(
        Added.Count(c => !c.IsBlocked),
        Removed.Count(c => !c.IsBlocked),
        Changed.Where(c => !c.IsBlocked).Select(c => c.Key).Distinct(StringComparer.Ordinal).Count(),
        Changed.Count(c => !c.IsBlocked),
        UnchangedCount,
        Changes.Count(c => c.Flags != ChangeFlags.None),
        Changes.Count(c => c.IsBlocked));

    [JsonIgnore]
    public IEnumerable<Change> Added => Changes.Where(c => c.Kind == ChangeKind.Added);

    [JsonIgnore]
    public IEnumerable<Change> Removed => Changes.Where(c => c.Kind == ChangeKind.Removed);

    [JsonIgnore]
    public IEnumerable<Change> Changed => Changes.Where(c => c.Kind == ChangeKind.Changed);

    [JsonIgnore]
    public bool IsEmpty => Changes.Count == 0;

    public Change? Find(string id) => Changes.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.Ordinal));
}

public sealed record DiffOptions
{
    public static DiffOptions Default { get; } = new();

    /// <summary>Price moves strictly above this many percent (either direction) are flagged. Default 15.</summary>
    public decimal PriceJumpThresholdPercent { get; init; } = 15m;
}
