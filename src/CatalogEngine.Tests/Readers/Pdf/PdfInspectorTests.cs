using CatalogEngine.Cli;
using CatalogEngine.Profiles;
using CatalogEngine.Readers;
using CatalogEngine.Readers.Pdf;
using CatalogEngine.Tests.Support;

namespace CatalogEngine.Tests.Readers.Pdf;

public sealed class PdfInspectorTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private static TestPdf PriceList()
    {
        var pdf = new TestPdf();
        pdf.Page()
            .Text(40, 790, "ARIA SERIES", 18)
            .Text(40, 760, "Fabric upholstery")
            .Text(40, 745, "NW 01")  // caption
            .Row(720, "NW 01", "Aria task chair", "1,250.00", "1,410.00")
            .Row(705, "NW 02", "Aria high back", "1,3900.00", "-")
            .Text(40, 40, "www.northwind.example");
        pdf.Page().Row(740, "NW 03", "Aria stool", "640.00", "-");
        return pdf;
    }

    private static string Inspect(TestPdf pdf, PageRange pages, PdfInspectOptions? options = null)
    {
        using var output = new StringWriter();
        ReaderFactory.InspectPdf(pdf.Document("list.pdf"), pages, output, options);
        return output.ToString();
    }

    [Fact]
    public void Prints_each_line_with_page_baseline_font_size_and_word_positions()
    {
        using var pdf = PriceList();

        var text = Inspect(pdf, PageRange.Parse("1"));

        Assert.StartsWith("list.pdf: page 1 of 2.", text, StringComparison.Ordinal);
        Assert.Contains("Words within 2pt of a line's baseline join it.", text, StringComparison.Ordinal);
        Assert.Contains("page 1 (595 x 842 pt, 6 lines)", text, StringComparison.Ordinal);
        Assert.Contains("r.1   y= 790.00  size=18.0  ARIA SERIES", text, StringComparison.Ordinal);
        Assert.Contains("r.4   y= 720.00  size=10.0  NW 01 Aria task chair 1,250.00 1,410.00", text, StringComparison.Ordinal);
        Assert.Contains("x: 40.00-56.66 NW | 59.44-70.56 01 | 100.00-", text, StringComparison.Ordinal);
        Assert.DoesNotContain("page 2", text, StringComparison.Ordinal);
        Assert.DoesNotContain("->", text, StringComparison.Ordinal);
    }

    [Fact]
    public void With_a_profile_every_line_is_labelled_with_what_the_reader_makes_of_it()
    {
        using var pdf = PriceList();
        var profile = (PdfProfile)ProfileLoader.Parse("""
            { "kind": "pdf", "name": "northwind-pdf", "currency": "USD",
              "section": { "pattern": "^(?<value>[A-Z]+) SERIES$", "minFontSize": 14 },
              "block": { "pattern": "^(?<value>Fabric|Leather) upholstery$", "field": "attr:Material" },
              "row": { "pattern": "^(?<code>NW \\d{2})(?: (?<desc>.+?) (?<a>[\\d,]+\\.\\d{2}|-) (?<b>[\\d,]+\\.\\d{2}|-))?$",
                       "prices": { "a": "A", "b": "B" } },
              "ignore": [ "^www\\." ],
              "defaults": { "attr:Brand": "Northwind Seating" } }
            """);

        var text = Inspect(pdf, PageRange.All, new PdfInspectOptions { Profile = profile });

        Assert.Contains("Profile 'northwind-pdf' labels each line", text, StringComparison.Ordinal);
        Assert.Contains("size=18.0  section   ARIA SERIES", text, StringComparison.Ordinal);
        Assert.Contains("-> series: ARIA", text, StringComparison.Ordinal);
        Assert.Contains("block     Fabric upholstery", text, StringComparison.Ordinal);
        Assert.Contains("no-price  NW 01", text, StringComparison.Ordinal);
        Assert.Contains("!! WARNING no-prices: 'NW 01' has no price", text, StringComparison.Ordinal);
        Assert.Contains("item      NW 01 Aria task chair", text, StringComparison.Ordinal);
        Assert.Contains("-> attr:Brand: Northwind Seating | attr:Material: Fabric | code: NW 01 | name: Aria task chair | price:A: 1250 | price:B: 1410 | series: ARIA", text, StringComparison.Ordinal);
        Assert.Contains("rejected  NW 02", text, StringComparison.Ordinal);
        Assert.Contains("!! ERROR invalid-price: '1,3900.00' in group 'a'", text, StringComparison.Ordinal);
        Assert.Contains("ignored   www.northwind.example", text, StringComparison.Ordinal);
        Assert.Contains("page 2 (595 x 842 pt, 1 lines)", text, StringComparison.Ordinal);
        Assert.EndsWith("Lines by label: ignored 1, section 1, block 1, item 2, no-price 1, rejected 1" + Environment.NewLine, text, StringComparison.Ordinal);
    }

    [Fact]
    public void Profile_layout_settings_and_tolerance_overrides_are_applied()
    {
        using var pdf = new TestPdf();
        pdf.Page().Text(40, 700, "NW 01").Text(300, 698.8, "1,250.00");
        var profile = (PdfProfile)ProfileLoader.Parse("""
            { "kind": "pdf", "name": "p", "currency": "USD", "columnGap": 20,
              "regions": [ { "minX": 0, "maxX": 595 } ],
              "row": { "pattern": "^(?<code>NW \\d{2})\\t(?<p>\\S+)$", "prices": { "p": "List" } } }
            """);

        var merged = Inspect(pdf, PageRange.All, new PdfInspectOptions { Profile = profile });
        Assert.Contains("item      NW 01\\t1,250.00", merged, StringComparison.Ordinal);
        Assert.Contains("gaps over 20pt are shown as \\t; regions are read in this order: x 0-595.", merged, StringComparison.Ordinal);

        var split = Inspect(pdf, PageRange.All, new PdfInspectOptions { Profile = profile, LineMergeTolerance = 0.5 });
        Assert.Contains("Words within 0.5pt", split, StringComparison.Ordinal);
        Assert.Contains("(595 x 842 pt, 2 lines)", split, StringComparison.Ordinal);
    }

    [Fact]
    public void Selecting_no_existing_page_is_an_error()
    {
        using var pdf = PriceList();

        var error = Assert.Throws<CatalogEngineException>(() => Inspect(pdf, PageRange.Parse("3-4")));

        Assert.Contains("select no page of list.pdf, which has 2", error.Message, StringComparison.Ordinal);
    }

    private (int Code, string Out, string Err) Cli(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var code = CliApp.Run(args, stdout, stderr, new ManualTime());
        return (code, stdout.ToString(), stderr.ToString());
    }

    private string WritePdf()
    {
        using var pdf = PriceList();
        var path = _temp.File("list.pdf");
        File.WriteAllBytes(path, pdf.Build());
        return path;
    }

    private string WriteProfile(string json)
    {
        var path = _temp.File($"profile-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, json);
        return path;
    }

    [Fact]
    public void The_inspect_pdf_command_prints_lines_and_uses_a_profile_page_list()
    {
        var pdf = WritePdf();

        var plain = Cli("inspect-pdf", pdf, "--pages", "2");
        Assert.Equal(CliApp.Success, plain.Code);
        Assert.Contains("list.pdf: page 2 of 2.", plain.Out, StringComparison.Ordinal);
        Assert.Contains("NW 03 Aria stool 640.00 -", plain.Out, StringComparison.Ordinal);

        var profile = WriteProfile(PdfReaderTests.Northwind.Replace("\"currency\"", "\"pages\": \"2\", \"currency\"", StringComparison.Ordinal));
        var labelled = Cli("inspect-pdf", pdf, "--profile", profile, "--tolerance", "1.5");
        Assert.Equal(CliApp.Success, labelled.Code);
        Assert.Contains("page 2 of 2", labelled.Out, StringComparison.Ordinal);
        Assert.Contains("Words within 1.5pt", labelled.Out, StringComparison.Ordinal);
        Assert.Contains("item      NW 03 Aria stool", labelled.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void The_inspect_pdf_command_reports_bad_input()
    {
        var pdf = WritePdf();
        var tabular = RepoPaths.Combine("samples", "profiles", "northwind-csv.json");

        Assert.Equal(CliApp.UsageError, Cli("inspect-pdf", pdf, "--tolerance", "wide").Code);
        Assert.Equal(CliApp.UsageError, Cli("inspect-pdf", pdf, "--tolerance", "0").Code);
        Assert.Contains("is not a pdf profile", Cli("inspect-pdf", pdf, "--profile", tabular).Err, StringComparison.Ordinal);
        Assert.Equal(CliApp.Refused, Cli("inspect-pdf", pdf, "--pages", "5").Code);
        Assert.Equal(CliApp.Refused, Cli("inspect-pdf", _temp.File("missing.pdf")).Code);

        var csv = _temp.File("list-as.pdf");
        File.WriteAllText(csv, "PRODUCT CODE;PRICE\n");
        Assert.Contains("is not a readable PDF", Cli("inspect-pdf", csv).Err, StringComparison.Ordinal);
    }

    [Fact]
    public void The_read_command_reads_pdfs_and_refuses_on_errors()
    {
        var pdf = WritePdf();
        var output = _temp.File("snapshot.json");

        var withError = Cli("read", pdf, "--profile", WriteProfile(PdfReaderTests.Northwind), "-o", output);
        Assert.Equal(CliApp.Refused, withError.Code);
        Assert.Contains("ERROR invalid-price", withError.Err, StringComparison.Ordinal);
        Assert.Contains("WARNING possible-row: Line starts with code 'NW 01' but does not match row.pattern", withError.Err, StringComparison.Ordinal);
        Assert.Contains("Read 2 item(s) from list.pdf", withError.Out, StringComparison.Ordinal);

        var clean = Cli("read", pdf, "--profile", WriteProfile(PdfReaderTests.Northwind.Replace("\"currency\"", "\"pages\": \"2\", \"currency\"", StringComparison.Ordinal)), "-o", output);
        Assert.Equal(CliApp.Success, clean.Code);
        var snapshot = CatalogJson.ReadSnapshot(output);
        Assert.Equal("NW 03", Assert.Single(snapshot.Items).Key);
        Assert.Equal("list.pdf", Assert.Single(snapshot.SourceFiles).Name);
    }
}
