namespace CatalogEngine.Tests.Support;

/// <summary>Builders for the fictional "Northwind Seating" catalog used across the tests.</summary>
internal static class Catalog
{
    public static readonly DateTimeOffset Epoch = new(2026, 1, 15, 9, 30, 0, TimeSpan.Zero);

    public static SourceRef Source(int? page = 1, int? row = null, string file = "northwind-2026.pdf") => new(file, page, row);

    public static CatalogItem Item(
        string code,
        decimal? list = null,
        string? name = null,
        string currency = "USD",
        IReadOnlyDictionary<string, decimal>? prices = null,
        IReadOnlyDictionary<string, string>? attributes = null,
        string? series = null,
        string? type = null,
        SourceRef? source = null) =>
        CatalogItem.Create(
            code,
            currency,
            source ?? Source(),
            prices ?? (list is { } l ? new Dictionary<string, decimal> { ["List"] = l } : null),
            name ?? $"Northwind {code}",
            series,
            type,
            attributes);

    public static CatalogSnapshot Snapshot(params CatalogItem[] items) => new()
    {
        ProfileName = "northwind-test",
        CreatedUtc = Epoch,
        SourceFiles = [new SourceFile("northwind-2026.pdf", new string('a', 64), 1024)],
        Items = items.OrderBy(i => i.Key, StringComparer.Ordinal).ToList(),
    };
}

/// <summary>A clock tests can move forward.</summary>
internal sealed class ManualTime(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public ManualTime()
        : this(Catalog.Epoch)
    {
    }

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>A fresh directory under the system temp folder, deleted on dispose.</summary>
internal sealed class TempDirectory : IDisposable
{
    public TempDirectory()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "catalog-engine-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
            // Best effort: a leftover temp folder must not fail a test run.
        }
    }
}

internal static class RepoPaths
{
    /// <summary>The repository root (the folder holding global.json), found from the test binaries.</summary>
    public static string Root { get; } = FindRoot();

    public static string Combine(params string[] parts) => Path.Combine([Root, .. parts]);

    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "global.json")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
