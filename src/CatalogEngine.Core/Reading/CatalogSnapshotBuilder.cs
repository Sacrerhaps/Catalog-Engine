namespace CatalogEngine.Reading;

/// <summary>
/// Collects items and problems while a reader walks a document and produces a <see cref="ReadResult"/>.
/// Shared by all readers so ordering and duplicate detection behave identically for every format.
/// </summary>
public sealed class CatalogSnapshotBuilder
{
    private readonly List<CatalogItem> _items = [];
    private readonly List<Problem> _problems = [];
    private readonly List<SourceFile> _sourceFiles = [];
    private readonly string? _profileName;
    private readonly TimeProvider _time;

    public CatalogSnapshotBuilder(string? profileName, TimeProvider? time = null)
    {
        _profileName = profileName;
        _time = time ?? TimeProvider.System;
    }

    public int ItemCount => _items.Count;

    public CatalogSnapshotBuilder AddSourceFile(SourceFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (!_sourceFiles.Any(f => f.Sha256 == file.Sha256 && f.Name == file.Name))
        {
            _sourceFiles.Add(file);
        }

        return this;
    }

    public CatalogSnapshotBuilder AddItem(CatalogItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        _items.Add(item);
        return this;
    }

    public CatalogSnapshotBuilder AddProblem(Problem problem)
    {
        ArgumentNullException.ThrowIfNull(problem);
        _problems.Add(problem);
        return this;
    }

    /// <summary>
    /// Orders items by key (stable, so duplicates keep source order) and appends one
    /// <see cref="ProblemCodes.DuplicateKey"/> error per duplicated key. Duplicates stay in the snapshot, and every
    /// problem is recorded in <see cref="CatalogSnapshot.Problems"/> so a saved snapshot still carries its errors.
    /// </summary>
    public ReadResult Build()
    {
        var snapshot = new CatalogSnapshot
        {
            ProfileName = _profileName,
            CreatedUtc = _time.GetUtcNow(),
            SourceFiles = _sourceFiles.ToList(),
            Items = _items.OrderBy(i => i.Key, StringComparer.Ordinal).ToList(),
        };

        var problems = _problems.Concat(snapshot.FindDuplicateKeys()).ToList();
        return new ReadResult(snapshot with { Problems = problems }, problems);
    }
}
