using CatalogEngine.Diff;
using CatalogEngine.Reading;
using CatalogEngine.Targets;
using CatalogEngine.Tests.Support;

namespace CatalogEngine.Tests.Diff;

/// <summary>A snapshot remembers what went wrong while it was read, and the diff and apply act on it.</summary>
public sealed class ReadErrorTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private static CatalogSnapshot Live() => Catalog.Snapshot(Catalog.Item("NW 01", 310m), Catalog.Item("NW 05", 120m));

    /// <summary>NW 05's row was rejected for an unreadable price, so it is missing from the reading.</summary>
    private static ReadResult ReadWithError() => new CatalogSnapshotBuilder("northwind-test", new ManualTime())
        .AddSourceFile(new SourceFile("northwind-2026.pdf", new string('b', 64), 2048))
        .AddItem(Catalog.Item("NW 01", 325m))
        .AddProblem(Problem.Error(ProblemCodes.InvalidPrice, "'1,3900.00' in group 'list' is not a price.", source: Catalog.Source(row: 9)))
        .AddProblem(Problem.Info(ProblemCodes.NoPrices, "Matched row.pattern but has no price.", source: Catalog.Source(row: 12)))
        .Build();

    [Fact]
    public void Snapshots_carry_their_read_problems_through_json()
    {
        var read = ReadWithError();
        Assert.Equal(read.Problems, read.Snapshot.Problems);

        var path = _temp.File("snapshot.json");
        CatalogJson.WriteSnapshot(path, read.Snapshot);
        var copy = CatalogJson.ReadSnapshot(path);

        Assert.Equal(read.Problems.Select(p => p.ToString()), copy.Problems.Select(p => p.ToString()));
        Assert.Equal(ProblemCodes.InvalidPrice, Assert.Single(copy.FindBlockingErrors()).Code);
    }

    [Fact]
    public void The_diff_refuses_a_snapshot_with_read_errors_on_either_side()
    {
        var read = ReadWithError();

        var newSide = Assert.Throws<CatalogEngineException>(() => CatalogDiffer.Compare(Live(), read.Snapshot));
        Assert.Contains("the new snapshot has 1 read error(s)", newSide.Message, StringComparison.Ordinal);
        Assert.Contains("invalid-price", newSide.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("no-prices", newSide.Message, StringComparison.Ordinal);

        var oldSide = Assert.Throws<CatalogEngineException>(() => CatalogDiffer.Compare(read.Snapshot, Live()));
        Assert.Contains("the old snapshot has 1", oldSide.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_explicit_override_diffs_and_records_the_errors()
    {
        var changeSet = CatalogDiffer.Compare(Live(), ReadWithError().Snapshot, new DiffOptions { AllowSnapshotErrors = true });

        Assert.Equal(ProblemCodes.InvalidPrice, Assert.Single(changeSet.New.ReadErrors).Code);
        Assert.Empty(changeSet.Old.ReadErrors);
        Assert.Equal(ChangeFlags.Removed, Assert.Single(changeSet.Removed).Flags);

        var report = MarkdownReport.Render(changeSet);
        Assert.Contains("## Read errors (diffed with errors allowed)", report, StringComparison.Ordinal);
        Assert.Contains("| new | invalid-price |", report, StringComparison.Ordinal);

        var copy = CatalogJson.Deserialize<ChangeSet>(CatalogJson.Serialize(changeSet));
        Assert.Equal(changeSet.New.ReadErrors.Select(p => p.ToString()), copy.New.ReadErrors.Select(p => p.ToString()));
    }

    [Fact]
    public void Duplicate_keys_and_warnings_do_not_refuse_the_diff()
    {
        // Both duplicate rows stay in the snapshot, so the differ blocks the key itself; nothing is missing.
        var read = new CatalogSnapshotBuilder("northwind-test")
            .AddItem(Catalog.Item("NW 01", 310m))
            .AddItem(Catalog.Item("NW-01", 320m))
            .AddItem(Catalog.Item("NW 05", 120m))
            .AddProblem(Problem.Warning(ProblemCodes.MissingCode, "Row 7 has a price but no product code; it was not read."))
            .Build();
        Assert.True(read.HasErrors);

        var changeSet = CatalogDiffer.Compare(Live(), read.Snapshot);

        Assert.True(Assert.Single(changeSet.Changes).IsBlocked);
        Assert.Empty(changeSet.New.ReadErrors);
    }

    [Fact]
    public void Apply_refuses_a_change_set_built_over_read_errors_unless_allowed_again()
    {
        var target = new InMemoryTarget(Live());
        var changeSet = CatalogDiffer.Compare(Live(), ReadWithError().Snapshot, new DiffOptions { AllowSnapshotErrors = true });
        var applier = new ChangeApplier(new ManualTime());

        var refused = Assert.Throws<CatalogEngineException>(() => applier.Apply(target, changeSet, null, "alice"));
        Assert.Contains("Refusing to apply", refused.Message, StringComparison.Ordinal);
        Assert.Empty(target.GetJournal());

        var price = changeSet.Changes.Single(c => c.Field == ItemField.Price("List")).Id;
        applier.Apply(target, changeSet, [price], "alice", new ApplyOptions { AllowSnapshotErrors = true });
        Assert.Equal(325m, target.GetSnapshot().ToDictionary()["NW 01"].Prices["List"]);
        Assert.True(target.GetSnapshot().ToDictionary().ContainsKey("NW 05"));
    }

    [Fact]
    public void A_target_is_never_seeded_from_a_snapshot_with_read_errors()
    {
        var error = Assert.Throws<CatalogEngineException>(() => JsonFileTarget.Initialize(_temp.File("t"), ReadWithError().Snapshot));
        Assert.Contains("invalid-price", error.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(_temp.File("t")));

        // Warnings and info do not stop a seed, but the stored catalog is the store's state, not a reading.
        var clean = new CatalogSnapshotBuilder("northwind-test").AddItem(Catalog.Item("NW 01", 1m)).AddProblem(Problem.Info(ProblemCodes.Skipped, "TOTAL row")).Build();
        Assert.Empty(JsonFileTarget.Initialize(_temp.File("ok"), clean.Snapshot).GetSnapshot().Problems);
    }
}
