using CatalogEngine.Cli;
using CatalogEngine.Diff;
using CatalogEngine.Targets;
using CatalogEngine.Tests.Support;

namespace CatalogEngine.Tests.Samples;

/// <summary>Keeps the bundled samples and the README quick start honest.</summary>
public sealed class SampleTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    private static string Sample(string name) => RepoPaths.Combine("samples", name);

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Sample_snapshots_load_and_diff_into_every_kind_of_change()
    {
        var old = CatalogJson.ReadSnapshot(Sample("northwind-2025.snapshot.json"));
        var @new = CatalogJson.ReadSnapshot(Sample("northwind-2026.snapshot.json"));
        Assert.Empty(old.FindDuplicateKeys());
        Assert.Single(@new.FindDuplicateKeys());

        var changes = CatalogDiffer.Compare(old, @new);

        Assert.Equal(new ChangeSummary(Added: 1, Removed: 1, ChangedItems: 4, FieldChanges: 6, Unchanged: 1, Flagged: 5, Blocked: 1), changes.Summary);
        Assert.Contains(changes.Changes, c => c.Flags == ChangeFlags.PriceJump);
        Assert.Contains(changes.Changes, c => c.Flags == ChangeFlags.PriceMissing);
        Assert.Contains(changes.Changes, c => c.Flags.HasFlag(ChangeFlags.SuspiciousZero));
        Assert.Contains(changes.Changes, c => c.IsBlocked);
        Assert.Contains(changes.Changes, c => c.Flags == ChangeFlags.Removed);
    }

    [Fact]
    public void The_readme_quick_start_runs()
    {
        var target = _temp.File("shop");
        int Run(params string[] args) => CliApp.Run(args, TextWriter.Null, TextWriter.Null);

        Assert.Equal(0, Run("init", target, "--from", Sample("northwind-2025.snapshot.json")));
        Assert.Equal(0, Run("diff", Path.Combine(target, "catalog.json"), Sample("northwind-2026.snapshot.json"), "-o", _temp.File("report.md"), "--changes", _temp.File("changes.json")));
        Assert.Equal(0, Run("apply", _temp.File("changes.json"), "--target", target, "--actor", "demo"));

        var journal = new JsonFileTarget(target).GetJournal();
        Assert.Equal(0, Run("rollback", journal.Single().Id, "--target", target, "--actor", "demo"));
        Assert.Equal(
            CatalogJson.ReadSnapshot(Sample("northwind-2025.snapshot.json")).Items,
            new JsonFileTarget(target).GetSnapshot().Items);
    }
}
