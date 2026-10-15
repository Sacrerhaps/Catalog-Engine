using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace CatalogEngine.Diff;

/// <summary>Who produced a side of the diff, kept so a change file explains itself.</summary>
public sealed record SnapshotInfo(string? ProfileName, DateTimeOffset CreatedUtc, int ItemCount, IReadOnlyList<SourceFile> SourceFiles)
{
    private readonly IReadOnlyList<SourceFile> _sourceFiles = Guard.NoNullEntries(SourceFiles ?? [], "sourceFiles");
    private readonly IReadOnlyList<Problem> _readErrors = [];
    private readonly ImmutableSortedDictionary<string, IReadOnlyList<string>> _locks = ImmutableSortedDictionary<string, IReadOnlyList<string>>.Empty;

    public IReadOnlyList<SourceFile> SourceFiles
    {
        get => _sourceFiles;
        init => _sourceFiles = Guard.NoNullEntries(value ?? [], "sourceFiles");
    }

    /// <summary>
    /// Read errors of the snapshot that make it unsafe to apply (see <see cref="CatalogSnapshot.IsBlockingError"/>).
    /// Only present when the diff was explicitly allowed to run over them; the applier refuses such a change set
    /// unless it is explicitly allowed as well.
    /// </summary>
    public IReadOnlyList<Problem> ReadErrors
    {
        get => _readErrors;
        init => _readErrors = Guard.NoNullEntries(value ?? [], "readErrors");
    }

    /// <summary>
    /// The snapshot's <see cref="CatalogSnapshot.Locks"/> for the keys the change set touches: what the changes'
    /// <see cref="ChangeFlags.TargetLocked"/> flags were derived from, so the applier can derive them again.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Locks
    {
        get => _locks;
        init => _locks = TargetLocks.Normalize(value, "locks");
    }

    /// <summary><see cref="Locks"/> as written to JSON: left out when empty.</summary>
    [JsonInclude]
    [JsonPropertyName("locks")]
    private IReadOnlyDictionary<string, IReadOnlyList<string>>? LocksJson
    {
        get => _locks.Count == 0 ? null : _locks;
        init => _locks = TargetLocks.Normalize(value, "locks");
    }

    public static SnapshotInfo From(CatalogSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return new SnapshotInfo(snapshot.ProfileName, snapshot.CreatedUtc, snapshot.Items.Count, snapshot.SourceFiles)
        {
            ReadErrors = snapshot.FindBlockingErrors(),
        };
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

    private readonly IReadOnlyList<Change> _changes = [];

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public DateTimeOffset CreatedUtc { get; init; }

    public required SnapshotInfo Old { get; init; }

    public required SnapshotInfo New { get; init; }

    public decimal PriceJumpThresholdPercent { get; init; }

    public required IReadOnlyList<Change> Changes
    {
        get => _changes;
        init => _changes = Guard.NoNullEntries(value, "changes");
    }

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

    /// <summary>
    /// Diff even when a snapshot carries read errors (other than duplicate keys, which become blocked changes).
    /// The errors are recorded in <see cref="SnapshotInfo.ReadErrors"/>, and applying the result needs
    /// <c>ApplyOptions.AllowSnapshotErrors</c> too. Off by default: a rejected row is missing from its snapshot and
    /// would otherwise be diffed as a removal.
    /// </summary>
    public bool AllowSnapshotErrors { get; init; }
}
