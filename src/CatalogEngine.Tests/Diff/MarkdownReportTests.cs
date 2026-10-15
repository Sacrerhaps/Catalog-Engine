using CatalogEngine.Diff;
using CatalogEngine.Tests.Support;

namespace CatalogEngine.Tests.Diff;

public class MarkdownReportTests
{
    [Fact]
    public void Report_lists_every_section_with_ids_and_flags()
    {
        var old = Catalog.Snapshot(Catalog.Item("NW 01", 310m), Catalog.Item("NW 20", 210m, name: "Cove | Meeting"));
        var @new = Catalog.Snapshot(
            Catalog.Item("NW 01", 400m),
            Catalog.Item("NW 40", 640m),
            Catalog.Item("NW 50", 1m),
            Catalog.Item("NW-50", 2m));
        var changes = CatalogDiffer.Compare(old, @new);

        var report = MarkdownReport.Render(changes);

        Assert.Contains("# Catalog changes", report, StringComparison.Ordinal);
        Assert.Contains("| 1 | 1 | 1 | 1 | 0 | 3 | 1 |", report, StringComparison.Ordinal);
        Assert.Contains("## Blocked (cannot be applied)", report, StringComparison.Ordinal);
        Assert.Contains("## Added", report, StringComparison.Ordinal);
        Assert.Contains("## Removed", report, StringComparison.Ordinal);
        Assert.Contains("## Changed", report, StringComparison.Ordinal);
        Assert.Contains("| +90 | +29.03% | **PriceJump** |", report, StringComparison.Ordinal);
        Assert.Contains("Cove \\| Meeting", report, StringComparison.Ordinal);
        Assert.All(changes.Changes, c => Assert.Contains($"`{c.Id}`", report, StringComparison.Ordinal));
    }

    [Fact]
    public void Empty_change_sets_say_so()
    {
        var snapshot = Catalog.Snapshot(Catalog.Item("NW 01", 1m));
        Assert.Contains("No differences.", MarkdownReport.Render(CatalogDiffer.Compare(snapshot, snapshot)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, "–")]
    [InlineData("", "–")]
    [InlineData("a|b", "a\\|b")]
    [InlineData("line1\nline2", "line1 line2")]
    [InlineData("back\\slash", "back\\\\slash")]
    public void Cells_are_escaped(string? text, string expected) =>
        Assert.Equal(expected, MarkdownReport.Cell(text));
}
