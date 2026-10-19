using CatalogEngine.Profiles;
using CatalogEngine.Readers;
using CatalogEngine.Readers.Pdf;
using CatalogEngine.Reading;
using CatalogEngine.Tests.Support;

namespace CatalogEngine.Tests.Readers.Pdf;

/// <summary><see cref="PdfInspector.InspectPage"/>: the inspection as data, and the bridge from a snapshot row back to its page.</summary>
public class PdfInspectPageTests
{
    private static readonly SourceDocument Sample = SourceDocument.Open(RepoPaths.Combine("samples", "northwind-pricelist.pdf"));
    private static readonly PdfProfile Profile = (PdfProfile)ProfileLoader.Load(RepoPaths.Combine("samples", "profiles", "northwind-pdf.json"));

    [Fact]
    public void Every_item_of_a_read_is_found_on_its_page_at_its_row()
    {
        var read = ReaderFactory.Create(Profile, Sample.FileName).Read(Sample, Profile).Snapshot;
        var pages = read.Items.Select(i => i.Source.Page!.Value).Distinct()
            .ToDictionary(p => p, p => PdfInspector.InspectPage(Sample, p, new PdfInspectOptions { Profile = Profile }));

        foreach (var item in read.Items)
        {
            var page = pages[item.Source.Page!.Value];
            var line = page.FindRow(item.Source.Row!.Value);
            Assert.NotNull(line);
            Assert.StartsWith(item.Code, line.Line.Text, StringComparison.Ordinal);
            Assert.Contains(line.Label, new[] { "item", "no-price" });
            Assert.True(line.Left >= 0 && line.Right <= page.Width && line.Left < line.Right, item.Key);
            Assert.True(line.Bottom >= 0 && line.Top <= page.Height && line.Bottom < line.Top, item.Key);
        }
    }

    [Fact]
    public void Headers_carry_over_from_earlier_pages_as_they_do_when_reading()
    {
        var page = PdfInspector.InspectPage(Sample, 2, new PdfInspectOptions { Profile = Profile });

        // NW 12 continues the BORA series that starts on page 1.
        var row = page.Lines.Single(l => l.Line.Text.StartsWith("NW 12", StringComparison.Ordinal));
        Assert.Equal("BORA", row.Fields["series"]);
        Assert.Equal(2, page.PageCount);
    }

    [Fact]
    public void Without_a_profile_lines_are_unlabelled_and_a_missing_page_is_refused()
    {
        var page = PdfInspector.InspectPage(Sample, 1);

        Assert.All(page.Lines, l => Assert.Null(l.Label));
        Assert.Throws<CatalogEngineException>(() => PdfInspector.InspectPage(Sample, 3));
    }
}
