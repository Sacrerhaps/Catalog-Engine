using System.Globalization;
using System.Security.Cryptography;
using CatalogEngine.Profiles;
using CatalogEngine.Readers;
using CatalogEngine.Readers.Pdf;
using CatalogEngine.Reading;
using CatalogEngine.Tests.Support;

namespace CatalogEngine.Tests.Readers.Pdf;

/// <summary>End to end: synthetic PDFs built with PdfPig's PdfDocumentBuilder, read through the public reader.</summary>
public class PdfReaderTests
{
    internal const string Northwind = """
        { "kind": "pdf", "name": "northwind-pdf", "currency": "USD",
          "section": { "pattern": "^(?<value>[A-Z]+) SERIES$", "minFontSize": 14 },
          "block": { "pattern": "^(?<value>Fabric|Leather) upholstery$", "field": "attr:Material" },
          "row": { "pattern": "^(?<code>NW[- ]\\d{2}) (?<desc>.+?) (?<a>\\$?[\\d,]+\\.\\d{2}|-) (?<b>\\$?[\\d,]+\\.\\d{2}|-)$",
                   "prices": { "a": "A", "b": "B" } },
          "ignore": [ "^www\\.", "^Page \\d+ / \\d+$" ],
          "defaults": { "attr:Brand": "Northwind Seating" } }
        """;

    private static ReadResult Read(TestPdf pdf, string profile, string fileName = "northwind-2026.pdf") =>
        new PdfReader(new ManualTime()).Read(pdf.Document(fileName), ProfileLoader.Parse(profile));

    private static CatalogItem Item(ReadResult result, string key) => Assert.Single(result.Snapshot.Items, i => i.Key == key);

    [Fact]
    public void Reads_a_table_drawn_column_by_column()
    {
        using var pdf = new TestPdf();
        pdf.Page().Text(40, 780, "ARIA SERIES", 18).Text(40, 750, "Code").Text(100, 750, "Description").Text(300, 750, "Grade A").Text(370, 750, "Grade B");

        // Every code first, then every description, then every price: the drawing order is not the reading order.
        pdf.Text(40, 720, "NW 01").Text(40, 705, "NW-02");
        pdf.Text(100, 720, "Aria task chair").Text(100, 705, "Aria task chair, high back");
        pdf.Text(300, 720, "1,250.00").Text(300, 705, "1,390.00");
        pdf.Text(370, 720, "1,410.00").Text(370, 705, "-");
        var bytes = pdf.Build();

        var result = new PdfReader(new ManualTime()).Read(SourceDocument.FromBytes(bytes, "northwind-2026.pdf"), ProfileLoader.Parse(Northwind));

        Assert.Empty(result.Problems);
        Assert.Equal(["NW 01", "NW 02"], result.Snapshot.Items.Select(i => i.Key));
        var chair = Item(result, "NW 01");
        Assert.Equal(("Aria task chair", "ARIA", "USD"), (chair.Name, chair.Series, chair.Currency));
        Assert.Equal((1250m, 1410m), (chair.Prices["A"], chair.Prices["B"]));
        Assert.Equal("Northwind Seating", chair.Attributes["Brand"]);
        Assert.Equal(new SourceRef("northwind-2026.pdf", 1, 3, "NW 01 Aria task chair 1,250.00 1,410.00"), chair.Source);

        var highBack = Item(result, "NW 02");
        Assert.Equal("NW-02", highBack.Code);
        Assert.Equal(1390m, Assert.Single(highBack.Prices).Value);

        Assert.Equal("northwind-pdf", result.Snapshot.ProfileName);
        Assert.Equal(Catalog.Epoch, result.Snapshot.CreatedUtc);
        var file = Assert.Single(result.Snapshot.SourceFiles);
        Assert.Equal(("northwind-2026.pdf", Convert.ToHexStringLower(SHA256.HashData(bytes))), (file.Name, file.Sha256));
    }

    [Fact]
    public void Side_by_side_price_tables_are_read_with_regions()
    {
        using var pdf = new TestPdf();
        pdf.Page();
        foreach (var (x, series, codes, price) in new[] { (40.0, "ARIA", new[] { "NW 01", "NW 02" }, 310), (320.0, "COVE", ["NW 21", "NW 22"], 510) })
        {
            pdf.Text(x, 780, $"{series} SERIES", 16);
            for (var i = 0; i < codes.Length; i++)
            {
                var y = 740 - (15 * i);
                pdf.Text(x, y, codes[i]).Text(x + 45, y, "Chair").Text(x + 150, y, $"{price + (10 * i)}.00").Text(x + 200, y, "-");
            }
        }

        const string regions = """, "regions": [ { "minX": 0, "maxX": 297.5 }, { "minX": 297.5, "maxX": 595 } ] }""";
        var result = Read(pdf, Northwind.TrimEnd()[..^1] + regions);

        Assert.Empty(result.Problems);
        Assert.Equal(["NW 01", "NW 02", "NW 21", "NW 22"], result.Snapshot.Items.Select(i => i.Key));
        Assert.Equal(["ARIA", "ARIA", "COVE", "COVE"], result.Snapshot.Items.Select(i => i.Series));
        Assert.Equal([310m, 320m, 510m, 520m], result.Snapshot.Items.Select(i => i.Prices["A"]));
        Assert.Equal((1, 5), (Item(result, "NW 21").Source.Page, Item(result, "NW 21").Source.Row));

        // Without regions each visual line holds a row of both tables, and a lazy pattern happily swallows the
        // right-hand row into the left-hand description. That is why such pages need regions.
        var mixed = Read(pdf, Northwind);
        Assert.Equal(["NW 01", "NW 02"], mixed.Snapshot.Items.Select(i => i.Key));
        Assert.Equal("NW 01 Chair 310.00 - NW 21 Chair 510.00 -", Item(mixed, "NW 01").Source.RawText);
    }

    private static TestPdf TwoPageList()
    {
        var pdf = new TestPdf();
        pdf.Page()
            .Text(40, 790, "ARIA SERIES", 18)
            .Text(40, 760, "Fabric upholstery")
            .Row(740, "NW 01", "Aria task chair", "1,250.00", "1,410.00")
            .Row(725, "NW 02", "Aria high back", "1,390.00", "1,560.00")
            .Text(40, 40, "www.northwind.example").Text(500, 25, "Page 1 / 2");
        pdf.Page()
            .Text(40, 790, "ARIA SERIES", 9)  // a small cross-reference, not a heading
            .Row(740, "NW 03", "Aria stool", "640.00", "720.00")
            .Text(40, 710, "Leather upholstery")
            .Row(690, "NW 04", "Aria task chair", "1,820.00", "-")
            .Text(40, 650, "BORA SERIES", 18)
            .Row(620, "NW 10", "Bora lounge chair", "2,100.00", "2,450.00")
            .Text(40, 40, "www.northwind.example").Text(500, 25, "Page 2 / 2");
        return pdf;
    }

    [Fact]
    public void Sections_and_blocks_carry_into_rows_across_pages_until_the_next_header()
    {
        using var pdf = TwoPageList();

        var result = Read(pdf, Northwind);

        Assert.Empty(result.Problems);
        Assert.Equal(["NW 01", "NW 02", "NW 03", "NW 04", "NW 10"], result.Snapshot.Items.Select(i => i.Key));
        Assert.Equal(["ARIA", "ARIA", "ARIA", "ARIA", "BORA"], result.Snapshot.Items.Select(i => i.Series));
        Assert.Equal(
            ["Fabric", "Fabric", "Fabric", "Leather", null],
            result.Snapshot.Items.Select(i => i.Attributes.GetValueOrDefault("Material")));
        Assert.Equal((2, 2), (Item(result, "NW 03").Source.Page, Item(result, "NW 03").Source.Row));
        Assert.Equal(1820m, Assert.Single(Item(result, "NW 04").Prices).Value);
    }

    [Fact]
    public void A_page_range_reads_only_its_pages_so_headers_on_skipped_pages_are_unknown()
    {
        using var pdf = TwoPageList();

        var result = Read(pdf, Northwind.Replace("\"currency\"", "\"pages\": \"2\", \"currency\"", StringComparison.Ordinal));

        Assert.Empty(result.Problems);
        Assert.Equal(["NW 03", "NW 04", "NW 10"], result.Snapshot.Items.Select(i => i.Key));
        Assert.Null(Item(result, "NW 03").Series);
        Assert.Equal("Leather", Item(result, "NW 04").Attributes["Material"]);
    }

    [Fact]
    public void Page_ranges_beyond_the_document_are_reported()
    {
        using var pdf = TwoPageList();
        string WithPages(string pages) => Northwind.Replace("\"currency\"", $"\"pages\": \"{pages}\", \"currency\"", StringComparison.Ordinal);

        var partly = Read(pdf, WithPages("2-5"));
        Assert.Equal(3, partly.Snapshot.Items.Count);
        var warning = Assert.Single(partly.Problems);
        Assert.Equal((ProblemSeverity.Warning, ProblemCodes.LayoutMismatch), (warning.Severity, warning.Code));
        Assert.Contains("beyond the last page (2)", warning.Message, StringComparison.Ordinal);

        var none = Read(pdf, WithPages("7-"));
        Assert.Empty(none.Snapshot.Items);
        Assert.Contains("selects no page", Assert.Single(none.Errors).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Captions_that_repeat_codes_under_photos_are_not_items()
    {
        using var pdf = new TestPdf();
        pdf.Page()
            .Photo(40, 600).Photo(200, 600)
            .Text(40, 585, "NW 01").Text(200, 585, "NW 02")         // captions side by side on one baseline
            .Photo(40, 480).Text(40, 465, "NW 03 Aria stool")       // a caption with a name
            .Row(400, "NW 01", "Aria task chair", "1,250.00", "1,410.00")
            .Row(385, "NW 02", "Aria high back", "1,390.00", "1,560.00")
            .Row(370, "NW 03", "Aria stool", "640.00", "-");
        var loose = """
            { "kind": "pdf", "name": "p", "currency": "USD",
              "row": { "pattern": "^(?<code>NW \\d{2})(?: (?<desc>.+?))?(?: (?<a>[\\d,]+\\.\\d{2}|-) (?<b>[\\d,]+\\.\\d{2}|-))?$",
                       "prices": { "a": "A", "b": "B" } } }
            """;

        var result = Read(pdf, loose);

        Assert.False(result.HasErrors);  // in particular, no duplicate keys from the captions
        Assert.Equal(["NW 01", "NW 02", "NW 03"], result.Snapshot.Items.Select(i => i.Key));
        Assert.All(result.Snapshot.Items, i => Assert.Equal(1, i.Source.Page));
        Assert.Equal(["NW 01 NW 02", "NW 03 Aria stool"], result.Problems.Select(p => p.Source!.RawText));
        Assert.All(result.Problems, p => Assert.Equal((ProblemSeverity.Info, ProblemCodes.NoPrices), (p.Severity, p.Code)));
    }

    [Fact]
    public void Turkish_text_and_lira_prices_survive_an_embedded_font()
    {
        using var pdf = new TestPdf(unicode: true);
        pdf.Page()
            .Text(40, 790, "ŞEZLONG SERİSİ", 16)
            .Text(40, 760, "Kumaş döşeme")
            .Row(740, "NW 01", "Çalışma koltuğu", "₺22.001", "₺23.500,50")
            .Row(725, "NW-02", "Yönetici koltuğu ığüşöç İĞÜŞÖÇ", "₺1.250", "-")
            .Text(40, 40, "Fiyatlarımıza KDV dahil değildir.");

        var result = Read(pdf, PdfLineInterpreterTests.TurkishProfile);

        Assert.Empty(result.Problems);
        var chair = Item(result, "NW 01");
        Assert.Equal(("Çalışma koltuğu", "ŞEZLONG", "Kumaş döşeme"), (chair.Name, chair.Series, chair.Attributes["Material"]));
        Assert.Equal((22001m, 23500.50m), (chair.Prices["A"], chair.Prices["B"]));
        Assert.Equal("NW 01 Çalışma koltuğu ₺22.001 ₺23.500,50", chair.Source.RawText);

        var manager = Item(result, "NW 02");
        Assert.Equal("Yönetici koltuğu ığüşöç İĞÜŞÖÇ", manager.Name);
        Assert.Equal(1250m, Assert.Single(manager.Prices).Value);
    }

    [Fact]
    public void Column_anchors_and_column_gaps_use_real_word_positions()
    {
        using var pdf = new TestPdf();
        pdf.Page()
            .Row(740, "NW 05", "Desk 160 80", "-", "1,390.00")
            .Row(725, "NW 06", "Desk 180 80", "", "1,490.00");  // the A cell is empty, not even a dash
        var anchored = """
            { "kind": "pdf", "name": "p", "currency": "USD", "columnGap": 20,
              "row": { "pattern": "^(?<code>NW \\d{2})\\t", "prices": { "a": "A", "b": "B" } },
              "columns": [ { "name": "desc", "minX": 90, "maxX": 290 }, { "name": "a", "minX": 290, "maxX": 360 }, { "name": "b", "minX": 360, "maxX": 430 } ] }
            """;

        var result = Read(pdf, anchored);

        Assert.Empty(result.Problems);
        Assert.Equal(["Desk 160 80", "Desk 180 80"], result.Snapshot.Items.Select(i => i.Name));
        Assert.Equal([1390m, 1490m], result.Snapshot.Items.Select(i => i.Prices["B"]));
        Assert.All(result.Snapshot.Items, i => Assert.False(i.Prices.ContainsKey("A")));
        Assert.Equal("NW 06\tDesk 180 80\t1,490.00", Item(result, "NW 06").Source.RawText);
    }

    [Fact]
    public void Rows_with_unreadable_prices_are_errors_and_left_out()
    {
        using var pdf = new TestPdf();
        pdf.Page()
            .Row(740, "NW 01", "Aria task chair", "1,250.00", "1,410.00")
            .Row(725, "NW 02", "Aria high back", "1,3900.00", "1,560.00");

        var result = Read(pdf, Northwind);

        Assert.True(result.HasErrors);
        Assert.Equal(["NW 01"], result.Snapshot.Items.Select(i => i.Key));
        var error = Assert.Single(result.Errors);
        Assert.Equal(ProblemCodes.InvalidPrice, error.Code);
        Assert.Equal(new SourceRef("northwind-2026.pdf", 1, 2, "NW 02 Aria high back 1,3900.00 1,560.00"), error.Source);
    }

    [Fact]
    public void A_profile_that_matches_no_row_is_an_error_rather_than_an_empty_catalog()
    {
        using var pdf = TwoPageList();

        var result = Read(pdf, Northwind.Replace("NW[- ]", "XX[- ]", StringComparison.Ordinal));

        Assert.Empty(result.Snapshot.Items);
        var error = Assert.Single(result.Errors);
        Assert.Equal(ProblemCodes.LayoutMismatch, error.Code);
        Assert.Contains("No item rows on page(s) 1-2", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Duplicate_codes_are_reported_not_merged()
    {
        using var pdf = new TestPdf();
        pdf.Page()
            .Row(740, "NW 01", "Aria task chair", "1,250.00", "1,410.00")
            .Row(725, "NW-01", "Aria task chair", "1,290.00", "1,450.00");

        var result = Read(pdf, Northwind);

        Assert.Equal(2, result.Snapshot.Items.Count);
        var error = Assert.Single(result.Errors);
        Assert.Equal((ProblemCodes.DuplicateKey, "NW 01"), (error.Code, error.Key));
        Assert.Equal([1, 2], error.Related.Select(r => r.Row));
    }

    [Fact]
    public void Long_documents_are_read_page_by_page()
    {
        const int pages = 120, rows = 25;
        using var pdf = new TestPdf();
        for (var page = 0; page < pages; page++)
        {
            pdf.Page().Text(40, 800, "ARIA SERIES", 16);
            for (var row = 0; row < rows; row++)
            {
                var n = (page * rows) + row;
                pdf.Row(760 - (20 * row), $"NW {n:0000}", "Aria chair", string.Create(CultureInfo.InvariantCulture, $"{1000 + n:#,0}.00"), "-");
            }
        }

        var result = Read(pdf, Northwind.Replace("NW[- ]\\\\d{2}", "NW[- ]\\\\d{4}", StringComparison.Ordinal));

        Assert.Empty(result.Problems);
        Assert.Equal(pages * rows, result.Snapshot.Items.Count);
        Assert.Equal(pages, Item(result, $"NW {(pages * rows) - 1:0000}").Source.Page);
        Assert.Equal(1000m + (pages * rows) - 1, Item(result, $"NW {(pages * rows) - 1:0000}").Prices["A"]);
    }

    [Fact]
    public void The_factory_returns_the_pdf_reader()
    {
        Assert.IsType<PdfReader>(ReaderFactory.Create(ReaderFactoryTests.Pdf, "northwind-2026.PDF"));
    }

    [Fact]
    public void Other_profile_kinds_and_invalid_profiles_are_refused()
    {
        using var pdf = TwoPageList();
        var document = pdf.Document();
        var reader = new PdfReader();

        var wrongKind = Assert.Throws<ProfileException>(() => reader.Read(document, ReaderFactoryTests.Tabular));
        Assert.Contains("needs a \"pdf\" profile", wrongKind.Message, StringComparison.Ordinal);

        var invalid = ReaderFactoryTests.Pdf with { LineMergeTolerance = -1 };
        Assert.Contains("lineMergeTolerance", Assert.Throws<ProfileException>(() => reader.Read(document, invalid)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Files_that_are_not_pdfs_raise_a_clear_error()
    {
        var document = SourceDocument.FromBytes("PRODUCT CODE;PRICE\nNW-01;310\n"u8.ToArray(), "price-list.pdf");

        var error = Assert.Throws<CatalogEngineException>(() => new PdfReader().Read(document, ReaderFactoryTests.Pdf));

        Assert.Contains("price-list.pdf is not a readable PDF", error.Message, StringComparison.Ordinal);
    }
}
