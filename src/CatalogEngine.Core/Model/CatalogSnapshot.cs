using System.Collections.Immutable;
using System.Text.Json.Serialization;
using CatalogEngine.Diff;

namespace CatalogEngine;

/// <summary>
/// A complete, immutable reading of a catalog at one moment: the output of a reader, or the current state of a
/// target. Two snapshots are all the diff needs.
/// </summary>
/// <remarks>
/// A snapshot may contain the same key more than once. That is deliberate: a snapshot records what the source said,
/// and merging or dropping rows would hide a real problem in the price list (two rows claiming the same code). The
/// duplicates are reported by <see cref="FindDuplicateKeys"/> and the diff turns them into blocked changes.
/// </remarks>
public sealed record CatalogSnapshot
{
    public const int CurrentSchemaVersion = 1;

    private readonly IReadOnlyList<SourceFile> _sourceFiles = [];
    private readonly IReadOnlyList<CatalogItem> _items = [];
    private readonly IReadOnlyList<Problem> _problems = [];
    private readonly ImmutableSortedDictionary<string, IReadOnlyList<string>> _locks = ImmutableSortedDictionary<string, IReadOnlyList<string>>.Empty;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    /// <summary>Name of the profile that produced the snapshot, if any.</summary>
    public string? ProfileName { get; init; }

    public DateTimeOffset CreatedUtc { get; init; }

    public IReadOnlyList<SourceFile> SourceFiles
    {
        get => _sourceFiles;
        init => _sourceFiles = Guard.NoNullEntries(value, "sourceFiles");
    }

    /// <summary>Items ordered by key (ordinal); ties keep source order.</summary>
    public IReadOnlyList<CatalogItem> Items
    {
        get => _items;
        init => _items = Guard.NoNullEntries(value, "items");
    }

    /// <summary>
    /// Everything the reader reported while producing this snapshot. Kept with the items because a row the reader
    /// rejected is simply absent from <see cref="Items"/>: without its error, a diff would take it for a removal.
    /// Empty for a target's catalog.
    /// </summary>
    public IReadOnlyList<Problem> Problems
    {
        get => _problems;
        init => _problems = Guard.NoNullEntries(value, "problems");
    }

    /// <summary>
    /// Fields the catalog's owner protects, by item key (see <see cref="TargetLocks"/>): a target reports the values a
    /// person set by hand, and the differ holds every change touching them with <see cref="ChangeFlags.TargetLocked"/>.
    /// Only the old side of a diff (the catalog being changed) is consulted. Empty for a supplier's price list.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Locks
    {
        get => _locks;
        init => _locks = TargetLocks.Normalize(value, "locks");
    }

    /// <summary><see cref="Locks"/> as written to JSON: left out when empty, so snapshots without locks stay as they were.</summary>
    [JsonInclude]
    [JsonPropertyName("locks")]
    private IReadOnlyDictionary<string, IReadOnlyList<string>>? LocksJson
    {
        get => _locks.Count == 0 ? null : _locks;
        init => _locks = TargetLocks.Normalize(value, "locks");
    }

    public static CatalogSnapshot Empty { get; } = new();

    /// <summary>
    /// Whether a read problem makes the snapshot unsafe to diff or apply: every error except
    /// <see cref="ProblemCodes.DuplicateKey"/>. Duplicates are exempt because both rows stay in <see cref="Items"/>,
    /// so the differ sees them itself and blocks the key; every other error means a row is missing or wrong.
    /// </summary>
    public static bool IsBlockingError(Problem problem)
    {
        ArgumentNullException.ThrowIfNull(problem);
        return problem.Severity == ProblemSeverity.Error
            && !string.Equals(problem.Code, ProblemCodes.DuplicateKey, StringComparison.Ordinal);
    }

    /// <summary>The read errors that make this snapshot unsafe to diff or apply (see <see cref="IsBlockingError"/>).</summary>
    public IReadOnlyList<Problem> FindBlockingErrors() => Problems.Where(IsBlockingError).ToList();

    /// <summary>One error per key that occurs more than once, listing every occurrence.</summary>
    public IReadOnlyList<Problem> FindDuplicateKeys()
    {
        var problems = new List<Problem>();
        foreach (var group in Items.GroupBy(i => i.Key, StringComparer.Ordinal).Where(g => g.Count() > 1).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var occurrences = group.ToList();
            var where = string.Join("; ", occurrences.Select(i => $"'{i.Code}' at {i.Source}"));
            problems.Add(new Problem
            {
                Severity = ProblemSeverity.Error,
                Code = ProblemCodes.DuplicateKey,
                Key = group.Key,
                Message = $"Key '{group.Key}' appears {occurrences.Count} times: {where}. Fix the source or the profile; duplicates are never merged.",
                Source = occurrences[1].Source,
                Related = occurrences.Select(i => i.Source).ToList(),
            });
        }

        return problems;
    }

    /// <summary>Items indexed by key; throws when the snapshot contains duplicate keys.</summary>
    public IReadOnlyDictionary<string, CatalogItem> ToDictionary()
    {
        var duplicates = FindDuplicateKeys();
        if (duplicates.Count > 0)
        {
            throw new CatalogEngineException(
                $"The snapshot contains duplicate keys: {string.Join(", ", duplicates.Select(d => d.Key))}.");
        }

        return Items.ToDictionary(i => i.Key, StringComparer.Ordinal);
    }
}
