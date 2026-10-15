using CatalogEngine.Cli;
using CatalogEngine.Diff;
using CatalogEngine.Targets;
using CatalogEngine.Tests.Support;

namespace CatalogEngine.Tests.Cli;

public sealed class CliTests : IDisposable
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

    private static CatalogSnapshot Old() => Catalog.Snapshot(Catalog.Item("NW 01", 310m), Catalog.Item("NW 20", 210m));

    private static CatalogSnapshot New() => Catalog.Snapshot(Catalog.Item("NW 01", 400m), Catalog.Item("NW 40", 640m));

    [Fact]
    public void Diff_prints_a_report_or_writes_report_and_change_set()
    {
        var oldPath = Write("old.json", Old());
        var newPath = Write("new.json", New());

        var printed = Run("diff", oldPath, newPath);
        Assert.Equal(0, printed.Code);
        Assert.Contains("# Catalog changes", printed.Out, StringComparison.Ordinal);
        Assert.Contains("**PriceJump**", printed.Out, StringComparison.Ordinal);

        var written = Run("diff", oldPath, newPath, "--price-jump", "50", "-o", _temp.File("report.md"), "--changes", _temp.File("changes.json"));
        Assert.Equal(0, written.Code);
        Assert.Contains("1 added, 1 removed, 1 changed (1 field changes), 0 unchanged, 1 flagged, 0 blocked.", written.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("PriceJump", File.ReadAllText(_temp.File("report.md")), StringComparison.Ordinal);
        Assert.Equal(50m, CatalogJson.ReadChangeSet(_temp.File("changes.json")).PriceJumpThresholdPercent);
    }

    [Fact]
    public void Init_apply_journal_and_rollback_work_end_to_end()
    {
        var targetDir = _temp.File("target");
        Assert.Equal(0, Run("init", targetDir, "--from", Write("old.json", Old())).Code);
        Assert.Equal(0, Run("diff", Path.Combine(targetDir, "catalog.json"), Write("new.json", New()), "--changes", _temp.File("changes.json"), "-o", _temp.File("r.md")).Code);

        var applied = Run("apply", _temp.File("changes.json"), "--target", targetDir, "--actor", "alice", "--include-flagged");
        Assert.Equal(0, applied.Code);
        Assert.Contains("Applied 3 change(s) to 3 item(s).", applied.Out, StringComparison.Ordinal);
        var journalId = new JsonFileTarget(targetDir).GetJournal().Single().Id;
        Assert.Contains(journalId, applied.Out, StringComparison.Ordinal);
        Assert.Equal(New().Items, new JsonFileTarget(targetDir).GetSnapshot().Items);

        var listed = Run("journal", "-t", targetDir);
        Assert.Contains($"{journalId}  2026-01-15 09:30:00Z  apply", listed.Out, StringComparison.Ordinal);
        Assert.Contains("alice", listed.Out, StringComparison.Ordinal);

        var rolledBack = Run("rollback", journalId, "--target", targetDir, "--actor", "bob");
        Assert.Equal(0, rolledBack.Code);
        Assert.Contains($"Rolled back {journalId}", rolledBack.Out, StringComparison.Ordinal);
        Assert.Equal(Old().Items, new JsonFileTarget(targetDir).GetSnapshot().Items);
        Assert.Contains("(rolled back by", Run("journal", "--target", targetDir).Out, StringComparison.Ordinal);

        var again = Run("rollback", journalId, "--target", targetDir);
        Assert.Equal(2, again.Code);
        Assert.Contains("already rolled back", again.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Apply_honours_only_and_force()
    {
        var targetDir = _temp.File("target");
        Run("init", targetDir, "--from", Write("old.json", Old()));
        Run("diff", Write("old2.json", Old()), Write("new.json", New()), "--changes", _temp.File("changes.json"), "-o", _temp.File("r.md"));
        var changeSet = CatalogJson.ReadChangeSet(_temp.File("changes.json"));
        var price = changeSet.Changes.Single(c => c.Field == "price:List").Id;
        var added = changeSet.Added.Single().Id;

        // Someone edits the price in the target after the diff.
        var target = new JsonFileTarget(targetDir);
        var edited = Old().Items.Select(i => i.Key == "NW 01" ? i with { Prices = new Dictionary<string, decimal> { ["List"] = 333m } } : i).ToList();
        File.WriteAllText(target.CatalogPath, CatalogJson.Serialize(Old() with { Items = edited }));

        var refused = Run("apply", _temp.File("changes.json"), "--target", targetDir, "--only", $"{price},{added}");
        Assert.Equal(2, refused.Code);
        Assert.Contains("diverged", refused.Err, StringComparison.Ordinal);

        var forced = Run("apply", _temp.File("changes.json"), "--target", targetDir, "--only", price, "--only", added, "--force");
        Assert.Equal(0, forced.Code);
        Assert.Contains("(forced)", forced.Out, StringComparison.Ordinal);
        Assert.Equal(400m, target.GetSnapshot().ToDictionary()["NW 01"].Prices["List"]);
        Assert.True(target.GetSnapshot().ToDictionary().ContainsKey("NW 20"));
    }

    [Fact]
    public void Apply_holds_flagged_changes_unless_selected_or_included()
    {
        var targetDir = _temp.File("target");
        Run("init", targetDir, "--from", Write("old.json", Old()));
        Run("diff", Path.Combine(targetDir, "catalog.json"), Write("new.json", New()), "--changes", _temp.File("changes.json"), "-o", _temp.File("r.md"));
        var jump = CatalogJson.ReadChangeSet(_temp.File("changes.json")).Changes.Single(c => c.Flags == ChangeFlags.PriceJump);
        var removal = CatalogJson.ReadChangeSet(_temp.File("changes.json")).Changes.Single(c => c.Flags == ChangeFlags.Removed);

        var first = Run("apply", _temp.File("changes.json"), "--target", targetDir);
        Assert.Equal(0, first.Code);
        Assert.Contains("Applied 1 change(s)", first.Out, StringComparison.Ordinal);
        Assert.Contains($"Held for review (PriceJump): {jump.Id} NW 01 price:List", first.Out, StringComparison.Ordinal);
        Assert.Contains($"Held for review (Removed): {removal.Id} NW 20 item", first.Out, StringComparison.Ordinal);
        Assert.Equal(310m, new JsonFileTarget(targetDir).GetSnapshot().ToDictionary()["NW 01"].Prices["List"]);
        Assert.True(new JsonFileTarget(targetDir).GetSnapshot().ToDictionary().ContainsKey("NW 20"));

        Run("diff", Path.Combine(targetDir, "catalog.json"), _temp.File("new.json"), "--changes", _temp.File("rest.json"), "-o", _temp.File("r2.md"));
        var onlyFlagged = Run("apply", _temp.File("rest.json"), "--target", targetDir);
        Assert.Equal(2, onlyFlagged.Code);
        Assert.Contains("Nothing to apply without review.", onlyFlagged.Out, StringComparison.Ordinal);

        Assert.Equal(1, Run("apply", _temp.File("rest.json"), "--target", targetDir, "--only", jump.Id, "--include-flagged").Code);
        Assert.Equal(0, Run("apply", _temp.File("rest.json"), "--target", targetDir, "--only", jump.Id).Code);
        Assert.Equal(400m, new JsonFileTarget(targetDir).GetSnapshot().ToDictionary()["NW 01"].Prices["List"]);
    }

    [Fact]
    public void Apply_reports_skipped_blocked_changes_and_empty_change_sets()
    {
        var targetDir = _temp.File("target");
        Run("init", targetDir);
        var withCollision = Catalog.Snapshot(Catalog.Item("NW 01", 1m), Catalog.Item("NW 50", 1m), Catalog.Item("NW-50", 2m));
        Run("diff", Path.Combine(targetDir, "catalog.json"), Write("new.json", withCollision), "--changes", _temp.File("changes.json"), "-o", _temp.File("r.md"));

        var applied = Run("apply", _temp.File("changes.json"), "--target", targetDir);
        Assert.Equal(0, applied.Code);
        Assert.Contains("Skipped blocked change", applied.Out, StringComparison.Ordinal);

        Run("diff", Path.Combine(targetDir, "catalog.json"), Path.Combine(targetDir, "catalog.json"), "--changes", _temp.File("empty.json"), "-o", _temp.File("r2.md"));
        var nothing = Run("apply", _temp.File("empty.json"), "--target", targetDir);
        Assert.Equal(0, nothing.Code);
        Assert.Contains("Nothing to apply", nothing.Out, StringComparison.Ordinal);

        var onlyBlocked = CatalogDiffer.Compare(CatalogSnapshot.Empty, Catalog.Snapshot(Catalog.Item("NW 60", 1m), Catalog.Item("NW-60", 1m)));
        CatalogJson.WriteChangeSet(_temp.File("blocked.json"), onlyBlocked);
        Assert.Equal(2, Run("apply", _temp.File("blocked.json"), "--target", targetDir).Code);
    }

    [Fact]
    public void Read_refuses_a_profile_that_does_not_fit_the_file()
    {
        var pdf = _temp.File("list.pdf");
        File.WriteAllBytes(pdf, [0x25, 0x50, 0x44, 0x46]);

        var result = Run("read", pdf, "--profile", RepoPaths.Combine("samples", "profiles", "northwind-csv.json"), "-o", _temp.File("s.json"));

        Assert.Equal(2, result.Code);
        Assert.Contains("not '.pdf'", result.Err, StringComparison.Ordinal);
        Assert.False(File.Exists(_temp.File("s.json")));
    }

    [Theory]
    [InlineData]
    [InlineData("frobnicate")]
    [InlineData("diff", "only-one.json")]
    [InlineData("diff", "a.json", "b.json", "--price-jump", "lots")]
    [InlineData("diff", "a.json", "b.json", "--unknown")]
    [InlineData("apply", "changes.json")]
    [InlineData("apply", "changes.json", "--target")]
    [InlineData("inspect-pdf", "x.pdf", "--pages", "9-1")]
    [InlineData("journal", "extra", "--target", "t")]
    public void Usage_errors_exit_with_code_1(params string[] args)
    {
        var result = Run(args);
        Assert.Equal(1, result.Code);
        Assert.Contains("catalog-engine <command>", result.Out + result.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Help_succeeds_and_domain_errors_exit_with_code_2()
    {
        Assert.Equal(0, Run("--help").Code);
        Assert.Equal(2, Run("diff", _temp.File("missing.json"), _temp.File("missing2.json")).Code);
        Assert.Contains("Initialize the target", Run("rollback", "x", "--target", _temp.File("nothing")).Err, StringComparison.Ordinal);
        var missing = Run("journal", "--target", _temp.File("nothing"));
        Assert.Equal(2, missing.Code);
        Assert.Contains("Initialize the target", missing.Err, StringComparison.Ordinal);

        var targetDir = _temp.File("empty-target");
        Assert.Equal(0, Run("init", targetDir).Code);
        Assert.Contains("The journal is empty.", Run("journal", "--target", targetDir).Out, StringComparison.Ordinal);
        Assert.Equal(2, Run("init", targetDir).Code);
    }
}
