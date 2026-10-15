namespace CatalogEngine.Reading;

/// <summary>What a reader produced: the snapshot plus every problem found while reading.</summary>
/// <remarks>
/// Callers decide what to do with problems; the CLI refuses to continue on errors. Readers never throw for bad data
/// in the document, only for unusable input (unreadable file, invalid profile).
/// </remarks>
public sealed record ReadResult(CatalogSnapshot Snapshot, IReadOnlyList<Problem> Problems)
{
    public bool HasErrors => Problems.Any(p => p.Severity == ProblemSeverity.Error);

    public IEnumerable<Problem> Errors => Problems.Where(p => p.Severity == ProblemSeverity.Error);
}
