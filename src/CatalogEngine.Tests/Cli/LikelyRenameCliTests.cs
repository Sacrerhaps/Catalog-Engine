using CatalogEngine.Cli;
using CatalogEngine.Diff;
using CatalogEngine.Targets;
using CatalogEngine.Tests.Support;

namespace CatalogEngine.Tests.Cli;

public sealed class LikelyRenameCliTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Apply_holds_both_halves_of_a_likely_rename_by_default()
    {
        var targetDir = _temp.File("target");
        var oldPath = _temp.File("old.json");
        var newPath = _temp.File("new.json");
        CatalogJson.WriteSnapshot(oldPath, Catalog.Snapshot(Catalog.Item("NW01", 310m), Catalog.Item("NW 02", 355m)));
        CatalogJson.WriteSnapshot(newPath, Catalog.Snapshot(Catalog.Item("NW-01", 310m), Catalog.Item("NW 02", 360m)));

        Assert.Equal(0, Run("init", targetDir, "--from", oldPath).Code);
        Assert.Equal(0, Run("diff", Path.Combine(targetDir, "catalog.json"), newPath, "--changes", _temp.File("changes.json"), "-o", _temp.File("r.md")).Code);
        var renames = CatalogJson.ReadChangeSet(_temp.File("changes.json")).Changes.Where(c => c.Flags.HasFlag(ChangeFlags.LikelyRename)).ToList();
        Assert.Equal(2, renames.Count);

        var applied = Run("apply", _temp.File("changes.json"), "--target", targetDir);

        Assert.Equal(0, applied.Code);
        Assert.Contains("Applied 1 change(s)", applied.Out, StringComparison.Ordinal);
        Assert.Contains($"Held for review (LikelyRename): {renames.Single(r => r.Kind == ChangeKind.Added).Id}", applied.Out, StringComparison.Ordinal);
        Assert.Contains($"Held for review (Removed, LikelyRename): {renames.Single(r => r.Kind == ChangeKind.Removed).Id}", applied.Out, StringComparison.Ordinal);
        Assert.Contains($"--only {string.Join(',', renames.Select(r => r.Id))}", applied.Out, StringComparison.Ordinal);
        var items = new JsonFileTarget(targetDir).GetSnapshot().ToDictionary();
        Assert.Equal(310m, items["NW01"].Prices["List"]);
        Assert.False(items.ContainsKey("NW 01"));
    }

    [Fact]
    public void Both_halves_of_a_likely_rename_apply_together_when_selected()
    {
        // The rename flag is re-derived from the change file, so a file written by the differ passes verification.
        var targetDir = _temp.File("target");
        var oldPath = _temp.File("old.json");
        var newPath = _temp.File("new.json");
        CatalogJson.WriteSnapshot(oldPath, Catalog.Snapshot(Catalog.Item("NW01", 310m)));
        CatalogJson.WriteSnapshot(newPath, Catalog.Snapshot(Catalog.Item("NW-01", 310m)));
        Assert.Equal(0, Run("init", targetDir, "--from", oldPath).Code);
        Assert.Equal(0, Run("diff", Path.Combine(targetDir, "catalog.json"), newPath, "--changes", _temp.File("changes.json"), "-o", _temp.File("r.md")).Code);
        var ids = CatalogJson.ReadChangeSet(_temp.File("changes.json")).Changes.Select(c => c.Id);

        var applied = Run("apply", _temp.File("changes.json"), "--target", targetDir, "--only", string.Join(',', ids));

        Assert.Equal(0, applied.Code);
        Assert.Contains("Applied 2 change(s)", applied.Out, StringComparison.Ordinal);
        var items = new JsonFileTarget(targetDir).GetSnapshot().ToDictionary();
        Assert.Equal(["NW 01"], items.Keys);
    }

    private (int Code, string Out, string Err) Run(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var code = CliApp.Run(args, stdout, stderr, new ManualTime());
        return (code, stdout.ToString(), stderr.ToString());
    }
}
