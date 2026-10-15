using CatalogEngine.Reading;
using CatalogEngine.Tests.Support;

namespace CatalogEngine.Tests.Model;

public class CatalogSnapshotTests
{
    [Fact]
    public void Builder_orders_items_by_key_and_records_sources()
    {
        var time = new ManualTime();
        var result = new CatalogSnapshotBuilder("northwind", time)
            .AddSourceFile(new SourceFile("list.pdf", "abc", 10))
            .AddSourceFile(new SourceFile("list.pdf", "abc", 10))
            .AddItem(Catalog.Item("NW 20", 1m))
            .AddItem(Catalog.Item("NW 03", 1m))
            .AddItem(Catalog.Item("NW 10", 1m))
            .Build();

        Assert.False(result.HasErrors);
        Assert.Equal(["NW 03", "NW 10", "NW 20"], result.Snapshot.Items.Select(i => i.Key));
        Assert.Equal("northwind", result.Snapshot.ProfileName);
        Assert.Equal(Catalog.Epoch, result.Snapshot.CreatedUtc);
        Assert.Single(result.Snapshot.SourceFiles);
    }

    [Fact]
    public void Duplicate_keys_are_errors_and_are_never_merged()
    {
        var first = Catalog.Item("NW-01", 310m, source: Catalog.Source(page: 3, row: 12));
        var second = Catalog.Item("nw 01", 320m, source: Catalog.Source(page: 5, row: 2));
        var result = new CatalogSnapshotBuilder("northwind")
            .AddItem(first)
            .AddItem(Catalog.Item("NW 02", 100m))
            .AddItem(second)
            .Build();

        Assert.True(result.HasErrors);
        var problem = Assert.Single(result.Errors);
        Assert.Equal(ProblemCodes.DuplicateKey, problem.Code);
        Assert.Equal("NW 01", problem.Key);
        Assert.Equal([first.Source, second.Source], problem.Related);
        Assert.Contains("appears 2 times", problem.Message, StringComparison.Ordinal);

        // Both rows stay, in source order, so the reviewer sees exactly what the price list said.
        Assert.Equal([first, second], result.Snapshot.Items.Where(i => i.Key == "NW 01"));
        Assert.Equal(3, result.Snapshot.Items.Count);
    }

    [Fact]
    public void Reader_problems_are_kept_alongside_duplicate_errors()
    {
        var result = new CatalogSnapshotBuilder(null)
            .AddProblem(Problem.Warning(ProblemCodes.InvalidPrice, "bad cell", "NW 01", Catalog.Source(row: 4)))
            .AddProblem(Problem.Info(ProblemCodes.Skipped, "TOTAL row"))
            .AddItem(Catalog.Item("NW 01", 1m))
            .Build();

        Assert.False(result.HasErrors);
        Assert.Equal(2, result.Problems.Count);
        Assert.StartsWith("WARNING invalid-price: bad cell [northwind-2026.pdf p.1 r.4]", result.Problems[0].ToString(), StringComparison.Ordinal);
        Assert.Equal(ProblemSeverity.Error, Problem.Error("x", "y").Severity);
    }

    [Fact]
    public void ToDictionary_refuses_ambiguous_snapshots()
    {
        var ok = Catalog.Snapshot(Catalog.Item("NW 01", 1m), Catalog.Item("NW 02", 2m));
        Assert.Equal(2, ok.ToDictionary().Count);

        var ambiguous = Catalog.Snapshot(Catalog.Item("NW 01", 1m), Catalog.Item("NW-01", 2m));
        var error = Assert.Throws<CatalogEngineException>(() => ambiguous.ToDictionary());
        Assert.Contains("NW 01", error.Message, StringComparison.Ordinal);
    }
}
