using CatalogEngine.Cli;
using CatalogEngine.Profiles;
using CatalogEngine.Readers.Pdf;
using CatalogEngine.Reading;
using CatalogEngine.Samples;
using CatalogEngine.Tests.Support;

namespace CatalogEngine.Tests.Samples;

/// <summary>Keeps samples/northwind-pricelist.pdf, its profile and the README's PDF walkthrough honest.</summary>
public sealed class PdfSampleTests : IDisposable
{
    private static readonly string SamplePdf = RepoPaths.Combine("samples", "northwind-pricelist.pdf");
    private static readonly string SampleProfile = RepoPaths.Combine("samples", "profiles", "northwind-pdf.json");

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private static List<string> Lines(SourceDocument document)
    {
        using var layout = PdfLayoutDocument.Open(document);
        return Enumerable.Range(1, layout.PageCount)
            .SelectMany(p => layout.ReadPage(p).Lines)
            .Select(l => FormattableString.Invariant($"p{l.Page} {l.Baseline:0.00} {l.FontSize:0.0} {string.Join(" ", l.Words.Select(w => $"{w.Left:0.00}:{w.Text}"))}"))
            .ToList();
    }

    [Fact]
    public void The_committed_sample_pdf_matches_its_generator()
    {
        // PdfPig writes a random document id, so compare what a reader sees rather than bytes.
        var generated = Lines(SourceDocument.FromBytes(NorthwindPriceList.Build(), "generated.pdf"));
        var committed = Lines(SourceDocument.Open(SamplePdf));

        Assert.True(
            generated.SequenceEqual(committed),
            "samples/northwind-pricelist.pdf is stale: run 'dotnet run --project samples/generator' and commit the result.");
    }

    [Fact]
    public void The_sample_profile_reads_the_sample_pdf()
    {
        var profile = ProfileLoader.Load(SampleProfile);

        var result = new PdfReader(new ManualTime()).Read(SourceDocument.Open(SamplePdf), profile);

        Assert.False(result.HasErrors);
        Assert.Equal(
            ["NW 01", "NW 02", "NW 03", "NW 04", "NW 05", "NW 10", "NW 11", "NW 12", "NW 13", "NW 20", "NW 21", "NW 22", "NW 23"],
            result.Snapshot.Items.Select(i => i.Key));
        Assert.Equal(
            [(ProblemSeverity.Warning, ProblemCodes.NoPrices, "NW 23"), (ProblemSeverity.Info, ProblemCodes.Skipped, "NW 99")],
            result.Problems.Select(p => (p.Severity, p.Code, p.Source!.RawText![..5])));

        var item = (string key) => Assert.Single(result.Snapshot.Items, i => i.Key == key);
        Assert.Equal(("ARIA", "Leather", 34200m, 35990m), (item("NW 05").Series, item("NW 05").Attributes["Material"], item("NW 05").Prices["A"], item("NW 05").Prices["B"]));
        Assert.False(item("NW 05").Prices.ContainsKey("C"));

        // The Bora series and its fabric block run across the page break.
        Assert.Equal(("BORA", "Fabric", 2), (item("NW 12").Series, item("NW 12").Attributes["Material"], item("NW 12").Source.Page));
        Assert.Equal(8990.50m, item("NW 22").Prices["A"]);

        // "Price on request" is kept as an item without prices, so a diff cannot mistake it for a removed product.
        Assert.Equal(("Cove lounge chair, price on request", "COVE"), (item("NW 23").Name, item("NW 23").Series));
        Assert.Empty(item("NW 23").Prices);
        Assert.All(result.Snapshot.Items, i => Assert.Equal(("TRY", "Northwind Seating"), (i.Currency, i.Attributes["Brand"])));
    }

    [Fact]
    public void The_readme_pdf_commands_run()
    {
        using var stdout = new StringWriter();
        var output = _temp.File("northwind-pdf.json");

        Assert.Equal(CliApp.Success, CliApp.Run(["inspect-pdf", SamplePdf, "--pages", "1"], stdout, TextWriter.Null));
        Assert.Equal(CliApp.Success, CliApp.Run(["inspect-pdf", SamplePdf, "--profile", SampleProfile], stdout, TextWriter.Null));
        Assert.Equal(CliApp.Success, CliApp.Run(["read", SamplePdf, "--profile", SampleProfile, "-o", output], stdout, TextWriter.Null));

        Assert.Contains("Lines by label: text 9, ignored 3, section 3, block 4, item 12, no-price 1, skipped 1", stdout.ToString(), StringComparison.Ordinal);
        Assert.Equal(13, CatalogJson.ReadSnapshot(output).Items.Count);
    }
}
