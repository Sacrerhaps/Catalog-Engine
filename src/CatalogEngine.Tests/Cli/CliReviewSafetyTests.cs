using System.Text.Json.Nodes;
using CatalogEngine.Cli;
using CatalogEngine.Diff;
using CatalogEngine.Reading;
using CatalogEngine.Targets;
using CatalogEngine.Tests.Support;

namespace CatalogEngine.Tests.Cli;

/// <summary>End-to-end guarantees of the default CLI apply: nothing suspicious reaches the target without review.</summary>
public sealed class CliReviewSafetyTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly ManualTime _time = new();

    public void Dispose() => _temp.Dispose();

    private (int Code, string Out, string Err) Run(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var code = CliApp.Run(args, stdout, stderr, _time);
        return (code, stdout.ToString(), stderr.ToString());
    }

    private string Write(string name, CatalogSnapshot snapshot)
    {
        var path = _temp.File(name);
        CatalogJson.WriteSnapshot(path, snapshot);
        return path;
    }

    /// <summary>Initializes a target from <paramref name="old"/> and writes the change set towards <paramref name="new"/>.</summary>
    private (string TargetDir, string ChangesPath) Prepare(CatalogSnapshot old, CatalogSnapshot @new, params string[] diffOptions)
    {
        var targetDir = _temp.File("target");
        Assert.Equal(0, Run("init", targetDir, "--from", Write("old.json", old)).Code);
        var changes = _temp.File("changes.json");
        var diff = Run(["diff", Path.Combine(targetDir, "catalog.json"), Write("new.json", @new), "--changes", changes, "-o", _temp.File("report.md"), .. diffOptions]);
        Assert.True(diff.Code == 0, diff.Err);
        return (targetDir, changes);
    }

    private static CatalogItem Stored(string targetDir, string key) => new JsonFileTarget(targetDir).GetSnapshot().ToDictionary()[key];

    [Fact]
    public void Apply_never_leaves_a_new_currency_on_old_prices()
    {
        // The supplier switched from lira to dollars: 22,001.00 TRY became 650.00 USD.
        var (targetDir, changes) = Prepare(
            Catalog.Snapshot(Catalog.Item("A-1", 22001m, currency: "TRY")),
            Catalog.Snapshot(Catalog.Item("A-1", 650m, currency: "USD")));

        var applied = Run("apply", changes, "--target", targetDir);

        var item = Stored(targetDir, "A 1");
        Assert.Equal(("TRY", 22001m), (item.Currency, item.Prices["List"]));
        Assert.Equal(CliApp.Refused, applied.Code);
        Assert.Contains("Held for review", applied.Out, StringComparison.Ordinal);
        Assert.Empty(new JsonFileTarget(targetDir).GetJournal());
    }

    [Fact]
    public void Apply_holds_removals_by_default()
    {
        // A row the reader dropped (blank code, price on request...) must not silently delete a live product.
        var (targetDir, changes) = Prepare(
            Catalog.Snapshot(Catalog.Item("NW 01", 310m), Catalog.Item("NW 05", 120m)),
            Catalog.Snapshot(Catalog.Item("NW 01", 310m)));

        var applied = Run("apply", changes, "--target", targetDir);

        Assert.Equal(CliApp.Refused, applied.Code);
        Assert.Contains("Held for review", applied.Out, StringComparison.Ordinal);
        Assert.Contains("NW 05", applied.Out, StringComparison.Ordinal);
        Assert.Equal(120m, Stored(targetDir, "NW 05").Prices["List"]);
    }

    [Fact]
    public void Flags_removed_from_the_change_file_do_not_release_a_held_change()
    {
        var (targetDir, changes) = Prepare(
            Catalog.Snapshot(Catalog.Item("NW 01", 310m)),
            Catalog.Snapshot(Catalog.Item("NW 01", 9.30m)));

        // Someone strips the review flags (they are not part of the change id).
        var document = JsonNode.Parse(File.ReadAllText(changes))!;
        foreach (var change in document["changes"]!.AsArray())
        {
            change!.AsObject().Remove("flags");
        }

        File.WriteAllText(changes, document.ToJsonString());

        var applied = Run("apply", changes, "--target", targetDir);

        Assert.Equal(CliApp.Refused, applied.Code);
        Assert.Contains("flag", applied.Err, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(310m, Stored(targetDir, "NW 01").Prices["List"]);
        Assert.Empty(new JsonFileTarget(targetDir).GetJournal());
    }

    [Fact]
    public void Diff_refuses_a_snapshot_whose_read_had_errors()
    {
        // A row rejected for an unreadable price is missing from the snapshot; the diff must not treat it as removed.
        var read = new CatalogSnapshotBuilder("northwind-test", _time)
            .AddSourceFile(new SourceFile("northwind-2026.pdf", new string('b', 64), 2048))
            .AddItem(Catalog.Item("NW 01", 310m))
            .AddProblem(Problem.Error(ProblemCodes.InvalidPrice, "'1,3900.00' in group 'list' is not a price.", source: Catalog.Source(row: 9)))
            .Build();
        var newPath = Write("new.json", read.Snapshot);
        var oldPath = Write("old.json", Catalog.Snapshot(Catalog.Item("NW 01", 310m), Catalog.Item("NW 05", 120m)));

        var refused = Run("diff", oldPath, newPath, "--changes", _temp.File("changes.json"));

        Assert.Equal(CliApp.Refused, refused.Code);
        Assert.Contains("invalid-price", refused.Err, StringComparison.Ordinal);
        Assert.False(File.Exists(_temp.File("changes.json")));
    }

    [Fact]
    public void A_currency_change_is_approved_as_a_whole_or_not_at_all()
    {
        var (targetDir, changes) = Prepare(
            Catalog.Snapshot(Catalog.Item("A-1", 22001m, currency: "TRY")),
            Catalog.Snapshot(Catalog.Item("A-1", 650m, currency: "USD")));
        var changeSet = CatalogJson.ReadChangeSet(changes);
        var currency = changeSet.Changes.Single(c => c.Field == ItemField.Currency).Id;
        var price = changeSet.Changes.Single(c => c.Field == ItemField.Price("List")).Id;
        Assert.Contains("| **CurrencyChanged** |", File.ReadAllText(_temp.File("report.md")), StringComparison.Ordinal);

        var partial = Run("apply", changes, "--target", targetDir, "--only", currency);
        Assert.Equal(CliApp.Refused, partial.Code);
        Assert.Contains(price, partial.Err, StringComparison.Ordinal);
        Assert.Equal("TRY", Stored(targetDir, "A 1").Currency);

        Assert.Equal(0, Run("apply", changes, "--target", targetDir, "--only", $"{currency},{price}").Code);
        var item = Stored(targetDir, "A 1");
        Assert.Equal(("USD", 650m), (item.Currency, item.Prices["List"]));
    }

    [Fact]
    public void The_hint_for_a_held_currency_change_names_its_whole_unit()
    {
        var (targetDir, changes) = Prepare(
            Catalog.Snapshot(Catalog.Item("A-1", 22001m, currency: "TRY")),
            Catalog.Snapshot(Catalog.Item("A-1", 650m, currency: "USD")));
        var unit = string.Join(',', CatalogJson.ReadChangeSet(changes).Changes.Select(c => c.Id));

        var held = Run("apply", changes, "--target", targetDir);

        var lines = held.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(l => l.StartsWith("Held for review", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, lines.Count);
        Assert.All(lines, l => Assert.Contains($"--only {unit}", l, StringComparison.Ordinal));

        // The suggested command is accepted.
        Assert.Equal(0, Run("apply", changes, "--target", targetDir, "--only", unit).Code);
        Assert.Equal("USD", Stored(targetDir, "A 1").Currency);
    }

    [Fact]
    public void Read_errors_must_be_allowed_explicitly_at_diff_and_at_apply()
    {
        var read = new CatalogSnapshotBuilder("northwind-test", _time)
            .AddItem(Catalog.Item("NW 01", 325m))
            .AddProblem(Problem.Error(ProblemCodes.InvalidPrice, "'1,3900.00' is not a price.", source: Catalog.Source(row: 9)))
            .Build();
        var targetDir = _temp.File("target");
        Assert.Equal(0, Run("init", targetDir, "--from", Write("old.json", Catalog.Snapshot(Catalog.Item("NW 01", 310m), Catalog.Item("NW 05", 120m)))).Code);
        var newPath = Write("new.json", read.Snapshot);
        var changes = _temp.File("changes.json");

        var diff = Run("diff", Path.Combine(targetDir, "catalog.json"), newPath, "--changes", changes, "-o", _temp.File("report.md"), "--allow-errors");
        Assert.Equal(0, diff.Code);
        Assert.Contains("| new | invalid-price |", File.ReadAllText(_temp.File("report.md")), StringComparison.Ordinal);

        var refused = Run("apply", changes, "--target", targetDir);
        Assert.Equal(CliApp.Refused, refused.Code);
        Assert.Contains("read error", refused.Err, StringComparison.Ordinal);
        Assert.Empty(new JsonFileTarget(targetDir).GetJournal());

        var allowed = Run("apply", changes, "--target", targetDir, "--allow-errors");
        Assert.Equal(0, allowed.Code);
        Assert.Contains("Held for review (Removed)", allowed.Out, StringComparison.Ordinal);
        Assert.Equal(325m, Stored(targetDir, "NW 01").Prices["List"]);
        Assert.Equal(120m, Stored(targetDir, "NW 05").Prices["List"]);
    }

    [Fact]
    public void The_journal_listing_follows_rollbacks_of_rollbacks()
    {
        var (targetDir, changes) = Prepare(
            Catalog.Snapshot(Catalog.Item("NW 01", 310m)),
            Catalog.Snapshot(Catalog.Item("NW 01", 320m)));
        Assert.Equal(0, Run("apply", changes, "--target", targetDir).Code);
        var applied = new JsonFileTarget(targetDir).GetJournal().Single().Id;
        Assert.Equal(0, Run("rollback", applied, "--target", targetDir).Code);
        var rollback = new JsonFileTarget(targetDir).GetJournal()[1].Id;
        Assert.Equal(0, Run("rollback", rollback, "--target", targetDir).Code);
        var redo = new JsonFileTarget(targetDir).GetJournal()[2].Id;

        var lines = Run("journal", "--target", targetDir).Out.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.DoesNotContain("rolled back", lines[0], StringComparison.Ordinal);
        Assert.Contains($"reverts {applied} (rolled back by {redo})", lines[1], StringComparison.Ordinal);
        Assert.Contains($"reverts {rollback}", lines[2], StringComparison.Ordinal);
        Assert.Equal(0, Run("rollback", applied, "--target", targetDir).Code);
        Assert.Equal(310m, Stored(targetDir, "NW 01").Prices["List"]);
    }
}
