using CatalogEngine.Profiles;
using CatalogEngine.Readers.Tabular;
using CatalogEngine.Reading;
using CatalogEngine.Tests.Support;
using ClosedXML.Excel;
using static CatalogEngine.Tests.Readers.Tabular.TabularTestKit;

namespace CatalogEngine.Tests.Readers.Tabular;

public class ExcelReaderTests
{
    [Fact]
    public void Reads_items_below_title_rows_with_provenance()
    {
        var document = Workbook(w =>
        {
            var sheet = w.AddWorksheet("Price List");
            sheet.Cell("A1").Value = "Northwind Seating price list 2026";
            sheet.Range("A1:F1").Merge();
            sheet.Cell("A2").Value = "Valid from 1 January 2026";
            Fill(sheet, 3, Header);
            Fill(sheet, 4, ["NW-01", "Aria", "Aria Task Chair", "Task chair", "Black", 325], ["NW-02", "Aria", "Aria Task Chair High Back", "Task chair", "Black", 355.5]);
        });

        var result = ReadExcel(document, Profile("\"headerRow\": 3,"));

        Assert.Empty(result.Problems);
        Assert.Equal("northwind-test", result.Snapshot.ProfileName);
        Assert.Equal(Catalog.Epoch, result.Snapshot.CreatedUtc);
        Assert.Equal([document.Describe()], result.Snapshot.SourceFiles);

        var chair = result.Item("NW 01");
        Assert.Equal("NW-01", chair.Code);
        Assert.Equal("Aria", chair.Series);
        Assert.Equal("Aria Task Chair", chair.Name);
        Assert.Equal("Task chair", chair.Type);
        Assert.Equal("Black", chair.Attributes["Color"]);
        Assert.Equal(325m, chair.Prices["List"]);
        Assert.Equal("USD", chair.Currency);
        Assert.Equal(new SourceRef("northwind.xlsx", null, 4, "NW-01 | Aria | Aria Task Chair | Task chair | Black | 325"), chair.Source);
        Assert.Equal(355.5m, result.Item("NW 02").Prices["List"]);
    }

    [Fact]
    public void Turkish_headers_match_regardless_of_case_spacing_and_dotted_letters()
    {
        var document = Workbook(w => Fill(
            w.AddWorksheet("Fiyat Listesi"),
            1,
            ["ÜRÜN KODU", "Ürün\nAdı", "  FİYAT  (₺) ", "Renk"],
            ["çk-01", "Çalışma Koltuğu", "₺22.001,50", "Füme"],
            ["ÇK 02", "Toplantı Koltuğu", "22.001", "Gri"]));
        var profile = Profile(
            "\"decimalStyle\": \"auto\",",
            """{ "code": "urun kodu", "name": "ÜRÜN ADI", "prices": { "List": "Fiyat (₺)" }, "attributes": { "Renk": "RENK" } }""",
            currency: "TRY");

        var result = ReadExcel(document, profile);

        Assert.Empty(result.Problems);
        var first = result.Item("CK 01");
        Assert.Equal("çk-01", first.Code);
        Assert.Equal("Çalışma Koltuğu", first.Name);
        Assert.Equal("Füme", first.Attributes["Renk"]);
        Assert.Equal(22001.50m, first.Prices["List"]);
        Assert.Equal("TRY", first.Currency);
        Assert.Equal(22001m, result.Item("CK 02").Prices["List"]);
    }

    [Fact]
    public void Merged_header_cells_label_a_two_row_header_and_merged_series_cells_fill_down()
    {
        var document = Workbook(w =>
        {
            var sheet = w.AddWorksheet("Price List");
            Fill(sheet, 1, ["PRODUCT CODE", "SERIES", "PRICE (USD)"], [null, null, "LIST", "FABRIC", "LEATHER"]);
            sheet.Range("A1:A2").Merge();
            sheet.Range("B1:B2").Merge();
            sheet.Range("C1:E1").Merge();
            Fill(
                sheet,
                3,
                ["NW-01", "Aria", 325],
                ["NW-02", null, 355],
                ["NW-10", "Bora", null, 860, 1390],
                ["NW-11", null, null, 1450],
                [null, "Discontinued models"],
                ["NW-90", null, 99]);
            sheet.Range("B3:B4").Merge();
            sheet.Range("B5:B6").Merge();
            sheet.Range("B7:E7").Merge();
        });
        var profile = Profile(
            "\"headerRow\": 2,",
            """{ "code": "Product Code", "series": "SERIES", "prices": { "List": "LIST", "Fabric": "FABRIC", "Leather": "LEATHER" } }""");

        var result = ReadExcel(document, profile);

        Assert.Empty(result.Problems);
        Assert.Equal(["NW 01", "NW 02", "NW 10", "NW 11", "NW 90"], result.Snapshot.Items.Select(i => i.Key));
        Assert.Equal("Aria", result.Item("NW 02").Series);
        Assert.Equal("Bora", result.Item("NW 11").Series);
        Assert.Equal(new Dictionary<string, decimal> { ["Fabric"] = 860m, ["Leather"] = 1390m }, result.Item("NW 10").Prices);

        // The heading merged across the price columns stays in its first column: no stray prices, no stray series.
        Assert.Null(result.Item("NW 90").Series);
        Assert.Equal(8, result.Item("NW 90").Source.Row);

        // Raw text stays verbatim: the covered series cell is empty in the file.
        Assert.Equal("NW-02 |  | 355", result.Item("NW 02").Source.RawText);
    }

    [Fact]
    public void A_title_merged_across_the_header_row_labels_only_its_first_column()
    {
        var document = Workbook(w =>
        {
            var sheet = w.AddWorksheet("Price List");
            Fill(sheet, 1, ["PRODUCT CODE", "PRICE (USD)"], ["NW-01", 325, 9]);
            sheet.Range("B1:C1").Merge();
        });

        var result = ReadExcel(document, Profile(columns: """{ "code": "PRODUCT CODE", "prices": { "List": "PRICE (USD)" } }"""));

        Assert.Empty(result.Problems);
        Assert.Equal(325m, result.Item("NW 01").Prices["List"]);
    }

    [Fact]
    public void Empty_rows_section_titles_and_notes_in_unmapped_columns_are_layout()
    {
        var document = Sheet(
            [.. Header, null, "INTERNAL NOTES"],
            ["NW-01", "Aria", "Aria Task Chair", "Task chair", "Black", 325],
            [],
            [null, null, "Bora lounge family"],
            [null, null, null, null, null, null, null, "check with factory"],
            ["NW-10", "Bora", "Bora Lounge Chair", "Lounge", null, 860],
            []);

        var result = ReadExcel(document);

        Assert.Empty(result.Problems);
        Assert.Equal([2, 6], result.Snapshot.Items.Select(i => i.Source.Row!.Value));
    }

    [Fact]
    public void Formula_cells_are_read_from_the_result_saved_in_the_file()
    {
        var bytes = WorkbookBytes(w => Fill(
            w.AddWorksheet("Price List"),
            1,
            ["PRODUCT CODE", "BASE", "PRICE (USD)"],
            ["=\"NW-\"&\"01\"", 100, "=B2*1.18"],
            ["NW-02", 100, "=B3/0"]));

        // Excel saved 999 as the result; the reader must show what the supplier saw, not what it would recalculate.
        var document = SourceDocument.FromBytes(ReplaceStoredResult(bytes, "C2", "999"), "northwind.xlsx");
        var result = ReadExcel(document, Profile(columns: """{ "code": "PRODUCT CODE", "prices": { "List": "PRICE (USD)" } }"""));

        Assert.Equal(999m, result.Item("NW 01").Prices["List"]);
        Assert.Equal("NW-01", result.Item("NW 01").Code);

        var error = result.ProblemWith(ProblemCodes.InvalidPrice);
        Assert.Equal(3, error.Source!.Row);
        Assert.Equal("#DIV/0!", error.Source.RawText);
        Assert.Contains("spreadsheet error", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(result.Problems, p => p.Code == TabularProblemCodes.FormulaCalculated);
    }

    [Fact]
    public void Formulas_without_a_saved_result_are_calculated_and_reported()
    {
        var document = Workbook(
            w => Fill(w.AddWorksheet("Price List"), 1, ["PRODUCT CODE", "BASE", "PRICE (USD)"], ["NW-01", 100, "=B2*1.18"], ["NW-02", 100, "=B3*2"]),
            storeFormulaResults: false);

        var result = ReadExcel(document, Profile(columns: """{ "code": "PRODUCT CODE", "prices": { "List": "PRICE (USD)" } }"""));

        Assert.Equal(118m, result.Item("NW 01").Prices["List"]);
        Assert.Equal(200m, result.Item("NW 02").Prices["List"]);
        var warning = result.ProblemWith(TabularProblemCodes.FormulaCalculated);
        Assert.Equal(ProblemSeverity.Warning, warning.Severity);
        Assert.StartsWith("2 formula cell(s)", warning.Message, StringComparison.Ordinal);
        Assert.Contains("C2, C3", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Numbers_keep_their_stored_value_for_prices_and_their_displayed_text_for_codes()
    {
        var document = Workbook(w =>
        {
            var sheet = w.AddWorksheet("Price List");
            Fill(sheet, 1, ["PRODUCT CODE", "PRICE (USD)"], [123, 1234.5], [8690000000001d, 0.1 + 0.2], ["NW-03", "1.450"], ["NW-04", "$1,250.00"]);
            sheet.Cell("A2").Style.NumberFormat.Format = "00000";
            sheet.Cell("B2").Style.NumberFormat.Format = "#,##0.00 [$₺-41F]";
        });

        var result = ReadExcel(document, Profile(columns: """{ "code": "PRODUCT CODE", "prices": { "List": "PRICE (USD)" } }"""));

        Assert.Empty(result.Problems);
        Assert.Equal(1234.5m, result.Item("00123").Prices["List"]);
        Assert.Equal("00123", result.Item("00123").Code);
        Assert.Equal(0.3m, result.Item("8690000000001").Prices["List"]);
        Assert.Equal(1450m, result.Item("NW 03").Prices["List"]);
        Assert.Equal(1250m, result.Item("NW 04").Prices["List"]);
    }

    [Theory]
    [InlineData("\"FİYAT LİSTESİ\"", "NW 02")]
    [InlineData("\"fiyat listesi\"", "NW 02")]
    [InlineData("2", "NW 02")]
    [InlineData("1", "NW 01")]
    public void Sheets_are_selected_by_name_or_position(string sheet, string expectedKey)
    {
        var document = Workbook(w =>
        {
            Fill(w.AddWorksheet("Cover"), 1, ["PRODUCT CODE", "PRICE (USD)"], ["NW-01", 1]);
            Fill(w.AddWorksheet("Fiyat Listesi"), 1, ["PRODUCT CODE", "PRICE (USD)"], ["NW-02", 2]);
        });

        var result = ReadExcel(document, Profile($"\"sheet\": {sheet},", """{ "code": "PRODUCT CODE", "prices": { "List": "PRICE (USD)" } }"""));

        Assert.Empty(result.Problems);
        Assert.Equal(expectedKey, Assert.Single(result.Snapshot.Items).Key);
    }

    [Theory]
    [InlineData("\"Prices\"", "Sheet 'Prices' was not found")]
    [InlineData("3", "Sheet #3 was not found")]
    public void A_missing_sheet_is_a_layout_error_listing_the_sheets(string sheet, string expected)
    {
        var document = Workbook(w =>
        {
            w.AddWorksheet("Cover");
            w.AddWorksheet("Fiyat Listesi");
        });

        var result = ReadExcel(document, Profile($"\"sheet\": {sheet},"));

        var error = Assert.Single(result.Problems);
        Assert.Equal(ProblemCodes.LayoutMismatch, error.Code);
        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
        Assert.Contains("1 'Cover', 2 'Fiyat Listesi'", error.Message, StringComparison.Ordinal);
        Assert.Empty(result.Snapshot.Items);
    }

    [Fact]
    public void Every_missing_column_is_reported_and_nothing_is_read()
    {
        var document = Sheet(["PRODUCT CODE", "DESCRIPTION", "PRICE (USD)", "COLOR"], ["NW-01", "Aria Task Chair", 325, "Black"]);
        var profile = Profile(columns: """{ "code": "PRODUCT CODE", "name": "NAME", "prices": { "List": "PRICE (USD)" }, "attributes": { "Color": "COLOUR" } }""");

        var result = ReadExcel(document, profile);

        Assert.Empty(result.Snapshot.Items);
        Assert.Equal(2, result.Errors.Count());
        Assert.All(result.Problems, p => Assert.Equal(ProblemCodes.LayoutMismatch, p.Code));
        Assert.Contains("Column 'NAME' (name) was not found in header row 1", result.Problems[0].Message, StringComparison.Ordinal);
        Assert.Contains("A 'PRODUCT CODE', B 'DESCRIPTION', C 'PRICE (USD)', D 'COLOR'", result.Problems[0].Message, StringComparison.Ordinal);
        Assert.Contains("Column 'COLOUR' (attr:Color)", result.Problems[1].Message, StringComparison.Ordinal);
        Assert.Equal(1, result.Problems[0].Source!.Row);
    }

    [Fact]
    public void A_header_matching_two_columns_is_ambiguous()
    {
        var document = Sheet(["PRODUCT CODE", "Color", "PRICE (USD)", "COLOR ", "NOTE", "Note"], ["NW-01", "Black", 325, "Oak"]);

        var result = ReadExcel(document, Profile(columns: """{ "code": "PRODUCT CODE", "prices": { "List": "PRICE (USD)" }, "attributes": { "Color": "COLOR" } }"""));

        var error = Assert.Single(result.Problems);
        Assert.Equal(ProblemCodes.LayoutMismatch, error.Code);
        Assert.Contains("ambiguous: columns B, D", error.Message, StringComparison.Ordinal);
        Assert.Empty(result.Snapshot.Items);
    }

    [Fact]
    public void Unparsable_prices_are_errors_with_row_and_raw_value_and_the_item_keeps_its_other_prices()
    {
        var document = Workbook(w =>
        {
            var sheet = w.AddWorksheet("Price List");
            Fill(
                sheet,
                1,
                ["PRODUCT CODE", "LIST", "DEALER"],
                ["NW-01", "call us", 300],
                ["NW-02", "22.0011,00", 310],
                ["NW-03", -5, 320],
                ["NW-04", new DateTime(2026, 1, 15), 330],
                ["NW-05", "=NA()", 340]);
        });
        var profile = Profile(columns: """{ "code": "PRODUCT CODE", "prices": { "List": "LIST", "Dealer": "DEALER" } }""");

        var result = ReadExcel(document, profile);

        Assert.True(result.HasErrors);
        var errors = result.Errors.ToList();
        Assert.Equal(5, errors.Count);
        Assert.All(errors, e => Assert.Equal(ProblemCodes.InvalidPrice, e.Code));
        Assert.Equal([2, 3, 4, 5, 6], errors.Select(e => e.Source!.Row!.Value));
        Assert.Equal(["call us", "22.0011,00", "-5", "1/15/2026", "#N/A"], errors.Select(e => e.Source!.RawText));
        Assert.Equal("Row 2, column B 'LIST': 'call us' is not a price (unexpected 'call').", errors[0].Message);
        Assert.Contains("thousands groups", errors[1].Message, StringComparison.Ordinal);
        Assert.Contains("is negative", errors[2].Message, StringComparison.Ordinal);
        Assert.Equal("NW 01", errors[0].Key);

        // The row is still an item, so the diff shows a missing price instead of a vanished product.
        Assert.Equal(new Dictionary<string, decimal> { ["Dealer"] = 300m }, result.Item("NW 01").Prices);
        Assert.Equal(5, result.Snapshot.Items.Count);
    }

    [Fact]
    public void A_currency_marker_that_contradicts_the_profile_is_an_error()
    {
        var result = ReadExcel(Sheet(["PRODUCT CODE", "PRICE (USD)"], ["NW-01", "€310"], ["NW-02", "310 USD"]), Profile(columns: """{ "code": "PRODUCT CODE", "prices": { "List": "PRICE (USD)" } }"""));

        var error = Assert.Single(result.Problems);
        Assert.Equal(ProblemCodes.CurrencyMismatch, error.Code);
        Assert.Contains("is in EUR, but the profile reads USD", error.Message, StringComparison.Ordinal);
        Assert.Empty(result.Item("NW 01").Prices);
        Assert.Equal(310m, result.Item("NW 02").Prices["List"]);
    }

    [Fact]
    public void Duplicate_keys_are_errors_and_both_rows_are_kept()
    {
        var result = ReadExcel(Sheet(Header, ["NW-50", "Fjord", "Fjord Side Table", "Table", null, 180], ["nw 50", "Fjord", "Fjord Side Table Large", "Table", null, 230]));

        var error = Assert.Single(result.Problems);
        Assert.Equal(ProblemCodes.DuplicateKey, error.Code);
        Assert.Equal("NW 50", error.Key);
        Assert.Equal([2, 3], error.Related.Select(r => r.Row!.Value));
        Assert.Equal(2, result.Snapshot.Items.Count);
    }

    [Fact]
    public void Skip_rules_transforms_and_defaults_shape_the_items()
    {
        var document = Sheet(
            Header,
            ["nw-01", null, "  Aria   Task\tChair ", "Task chair", "black", 325],
            ["TOTAL", null, null, null, null, 325],
            [" Subtotal ", null, null, null, null, 325]);
        var profile = Profile("""
            "culture": "en-US",
            "skip": [ "^TOTAL$", "(?i)^subtotal$" ],
            "transforms": { "*": [ "trim", "collapse-spaces" ], "code": [ "uppercase" ], "attr:Color": [ "uppercase" ] },
            "defaults": { "series": "Core", "attr:Brand": "Northwind Seating", "attr:Color": "natural", "attr:Finish": " matte   black " },
            """);

        var result = ReadExcel(document, profile);

        var item = Assert.Single(result.Snapshot.Items);
        Assert.Equal("NW-01", item.Code);
        Assert.Equal("Aria Task Chair", item.Name);
        Assert.Equal("Core", item.Series);
        // The row's own value wins over a default; transforms run on whichever value is used.
        Assert.Equal(new Dictionary<string, string> { ["Brand"] = "Northwind Seating", ["Color"] = "BLACK", ["Finish"] = "matte black" }, item.Attributes);

        Assert.All(result.Problems, p => Assert.Equal((ProblemSeverity.Info, ProblemCodes.Skipped), (p.Severity, p.Code)));
        Assert.Equal([3, 4], result.Problems.Select(p => p.Source!.Row!.Value));
        Assert.Contains("'TOTAL' matches skip rule '^TOTAL$'", result.Problems[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rows_without_prices_without_codes_or_with_error_cells_are_reported()
    {
        var document = Sheet(
            Header,
            ["NW-01", "Aria", "Aria Task Chair", "Task chair", "Black", null],
            ["NW-02", "Aria", "Aria Task Chair High Back", "Task chair", "Black", "-"],
            [null, "Aria", "Unlabelled chair", null, null, 300],
            ["NW-03", "Aria", "=NA()", null, null, 310],
            ["=1/0", null, "Broken code", null, null, 320]);

        var result = ReadExcel(document);

        Assert.Equal(
            [
                (ProblemCodes.NoPrices, ProblemSeverity.Warning, 2),
                (ProblemCodes.NoPrices, ProblemSeverity.Warning, 3),
                (ProblemCodes.MissingCode, ProblemSeverity.Warning, 4),
                (TabularProblemCodes.CellError, ProblemSeverity.Warning, 5),
                (ProblemCodes.MissingCode, ProblemSeverity.Error, 6),
            ],
            result.Problems.Select(p => (p.Code, p.Severity, p.Source!.Row!.Value)));
        Assert.Empty(result.Item("NW 01").Prices);
        Assert.Empty(result.Item("NW 02").Prices);
        Assert.Null(result.Item("NW 03").Name);
        Assert.Contains("shows #DIV/0!", result.Problems[4].Message, StringComparison.Ordinal);
        Assert.Equal(3, result.Snapshot.Items.Count);
    }

    [Fact]
    public void A_sheet_with_no_items_is_an_error_because_it_would_remove_everything()
    {
        var result = ReadExcel(Sheet(Header, [], ["TOTAL", null, null, null, null, 0]), Profile("\"skip\": [ \"^TOTAL$\" ],"));

        var error = Assert.Single(result.Errors);
        Assert.Equal(ProblemCodes.LayoutMismatch, error.Code);
        Assert.Contains("No items were read below header row 1", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_header_row_below_the_data_is_a_layout_error()
    {
        var result = ReadExcel(Sheet(Header, ["NW-01", "Aria", "Aria Task Chair", "Task chair", "Black", 325]), Profile("\"headerRow\": 5,"));

        var error = Assert.Single(result.Problems);
        Assert.Equal(ProblemCodes.LayoutMismatch, error.Code);
        Assert.Contains("Header row 5 is below the last used row (2) of sheet 'Price List'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_empty_sheet_is_a_layout_error()
    {
        var result = ReadExcel(Workbook(w => w.AddWorksheet("Price List")));
        Assert.Equal("Sheet 'Price List' is empty.", Assert.Single(result.Errors).Message);
    }

    [Theory]
    [InlineData(new byte[] { 1, 2, 3, 4 })]
    [InlineData(new byte[] { 0x50, 0x4B, 0x03, 0x04, 0x00 })]
    [InlineData(new byte[0])]
    public void Unreadable_files_are_refused_with_a_clear_error(byte[] bytes)
    {
        var error = Assert.Throws<CatalogEngineException>(() => ReadExcel(SourceDocument.FromBytes(bytes, "broken.xlsx")));
        Assert.Contains("'broken.xlsx' is not a readable .xlsx workbook", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Only_valid_tabular_profiles_are_accepted()
    {
        var document = Sheet(Header);
        var pdf = Assert.Throws<ProfileException>(() => new ExcelReader().Read(document, ReaderFactoryTests.Pdf));
        Assert.Contains("needs a tabular profile, not a pdf profile", pdf.Message, StringComparison.Ordinal);

        var invalid = Profile() with { HeaderRow = 0 };
        Assert.Contains("headerRow", Assert.Throws<ProfileException>(() => new ExcelReader().Read(document, invalid)).Message, StringComparison.Ordinal);
    }
}
