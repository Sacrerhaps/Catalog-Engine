using System.Text;
using CatalogEngine.Readers.Tabular;
using CatalogEngine.Reading;
using static CatalogEngine.Tests.Readers.Tabular.TabularTestKit;

namespace CatalogEngine.Tests.Readers.Tabular;

public class CsvReaderTests
{
    private const string PriceColumns = """{ "code": "PRODUCT CODE", "name": "DESCRIPTION", "prices": { "List": "PRICE (USD)" } }""";

    [Theory]
    [InlineData("PRODUCT CODE;DESCRIPTION;PRICE (USD)\nNW-01;Aria, black;1.450,00\nNW-02;Bora;\"2.150,50\"\n")]
    [InlineData("PRODUCT CODE,DESCRIPTION,PRICE (USD)\nNW-01,\"Aria, black\",\"1,450.00\"\nNW-02,Bora,2150.50\n")]
    [InlineData("PRODUCT CODE\tDESCRIPTION\tPRICE (USD)\nNW-01\tAria, black\t1.450,00\nNW-02\tBora\t2.150,50\n")]
    public void The_delimiter_is_detected_from_the_expected_headers(string text)
    {
        var result = ReadCsv(Csv(text), Profile(columns: PriceColumns));

        Assert.Empty(result.Problems);
        Assert.Equal("Aria, black", result.Item("NW 01").Name);
        Assert.Equal(1450m, result.Item("NW 01").Prices["List"]);
        Assert.Equal(2150.50m, result.Item("NW 02").Prices["List"]);
    }

    [Fact]
    public void Detection_prefers_header_matches_over_separator_counts()
    {
        // Commas outnumber semicolons on every line, but only ';' yields the profile's column names.
        var text = "PRODUCT CODE;DESCRIPTION;PRICE (USD)\nNW-01;Aria, black, mesh, armrests;1,450.00\n";
        Assert.Equal(';', CsvReader.DetectDelimiter(text, Profile(columns: PriceColumns)));
        Assert.Equal(1450m, ReadCsv(Csv(text), Profile(columns: PriceColumns)).Item("NW 01").Prices["List"]);
    }

    [Fact]
    public void A_configured_delimiter_is_used_and_a_wrong_guess_is_explained()
    {
        var text = "PRODUCT CODE|DESCRIPTION|PRICE (USD)\nNW-01|Aria|325\n";

        var configured = ReadCsv(Csv(text), Profile("\"delimiter\": \"|\",", PriceColumns));
        Assert.Empty(configured.Problems);
        Assert.Equal(325m, configured.Item("NW 01").Prices["List"]);

        var guessed = ReadCsv(Csv(text), Profile(columns: PriceColumns));
        Assert.Equal(3, guessed.Errors.Count());
        Assert.Contains("Headers found: A 'PRODUCT CODE|DESCRIPTION|PRICE (USD)'", guessed.Errors.First().Message, StringComparison.Ordinal);
        Assert.Contains(guessed.Problems, p => p.Severity == ProblemSeverity.Info && p.Message.Contains("detected as ';'", StringComparison.Ordinal));
        Assert.Empty(guessed.Snapshot.Items);
    }

    [Fact]
    public void Tab_delimiters_can_be_configured_for_tsv_files()
    {
        var result = ReadCsv(Csv("PRODUCT CODE\tDESCRIPTION\tPRICE (USD)\nNW-01\tAria\t325\n", "northwind.tsv"), Profile("\"delimiter\": \"\\t\",", PriceColumns));

        Assert.Empty(result.Problems);
        Assert.Equal("northwind.tsv", result.Item("NW 01").Source.File);
    }

    private const string TurkishList = "ÜRÜN KODU;AÇIKLAMA;FİYAT\nÇK-01;Çalışma Koltuğu, şişme minder;22.001,50\nİŞ-02;Toplantı Koltuğu;1.250,-\n";

    private static readonly string TurkishColumns = """{ "code": "urun kodu", "name": "Açıklama", "prices": { "List": "FIYAT" } }""";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Utf8_is_read_with_or_without_a_byte_order_mark(bool bom)
    {
        var result = ReadCsv(Csv(TurkishList, bom: bom), Profile(columns: TurkishColumns, currency: "TRY"));

        Assert.Empty(result.Problems);
        Assert.Equal("Çalışma Koltuğu, şişme minder", result.Item("CK 01").Name);
        Assert.Equal("ÇK-01", result.Item("CK 01").Code);
        Assert.Equal(22001.50m, result.Item("CK 01").Prices["List"]);
        Assert.Equal(1250m, result.Item("IS 02").Prices["List"]);
    }

    [Fact]
    public void Text_that_is_not_utf8_falls_back_to_windows_1254()
    {
        var result = ReadCsv(Csv(TurkishList, encoding: TextDecoder.Fallback), Profile(columns: TurkishColumns, currency: "TRY"));

        var info = Assert.Single(result.Problems);
        Assert.Equal((ProblemSeverity.Info, TabularProblemCodes.EncodingFallback), (info.Severity, info.Code));
        Assert.Contains("decoded as windows-1254", info.Message, StringComparison.Ordinal);
        Assert.Equal("Çalışma Koltuğu, şişme minder", result.Item("CK 01").Name);
        Assert.Equal("İŞ-02", result.Item("IS 02").Code);
    }

    [Fact]
    public void A_configured_encoding_is_used_without_guessing_and_a_byte_order_mark_still_wins()
    {
        var profile = Profile("\"encoding\": \"windows-1254\",", TurkishColumns, currency: "TRY");

        var legacy = ReadCsv(Csv(TurkishList, encoding: TextDecoder.Fallback), profile);
        Assert.Empty(legacy.Problems);
        Assert.Equal("Toplantı Koltuğu", legacy.Item("IS 02").Name);

        var utf16 = ReadCsv(Csv(TurkishList, encoding: Encoding.Unicode, bom: true), profile);
        Assert.Empty(utf16.Problems);
        Assert.Equal("Toplantı Koltuğu", utf16.Item("IS 02").Name);
    }

    [Fact]
    public void Utf8_marked_files_with_invalid_bytes_are_refused()
    {
        var document = SourceDocument.FromBytes([0xEF, 0xBB, 0xBF, (byte)'A', 0xFF, (byte)';'], "broken.csv");
        var error = Assert.Throws<CatalogEngineException>(() => ReadCsv(document));
        Assert.Contains("invalid UTF-8", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Row_numbers_count_title_and_blank_lines_and_quoted_line_breaks_stay_in_one_row()
    {
        var text = "Northwind Seating 2026\r\n\r\nPRODUCT CODE;DESCRIPTION;PRICE (USD)\r\nNW-01;\"Aria Task Chair\r\nwith \"\"comfort\"\" arms\";325\r\n\r\nNW-02;Aria High Back;355\r\n;;\r\n";

        var result = ReadCsv(Csv(text), Profile("\"headerRow\": 3,", PriceColumns));

        Assert.Empty(result.Problems);
        var first = result.Item("NW 01");
        Assert.Equal(4, first.Source.Row);
        Assert.Equal("Aria Task Chair\r\nwith \"comfort\" arms", first.Name);
        Assert.Equal("NW-01;\"Aria Task Chair\r\nwith \"\"comfort\"\" arms\";325", first.Source.RawText);
        Assert.Equal(6, result.Item("NW 02").Source.Row);
    }

    [Fact]
    public void Problems_cover_prices_columns_duplicates_and_stray_quotes()
    {
        var text = "PRODUCT CODE;DESCRIPTION;PRICE (USD)\nNW-01;Aria;call us\nNW-02;Desk 12\" wide;355\nnw 01;Aria again;310\nTOTAL;;1020\n";
        var profile = Profile("\"skip\": [ \"^TOTAL$\" ],", PriceColumns);

        var result = ReadCsv(Csv(text), profile);

        var invalid = result.ProblemWith(ProblemCodes.InvalidPrice);
        Assert.Equal((2, "call us"), (invalid.Source!.Row!.Value, invalid.Source.RawText));
        Assert.Contains("'call us' is not a price", invalid.Message, StringComparison.Ordinal);

        var quote = result.ProblemWith(TabularProblemCodes.MalformedField);
        Assert.Equal(ProblemSeverity.Warning, quote.Severity);
        Assert.Equal(3, quote.Source!.Row);
        Assert.Equal("Desk 12\" wide", result.Item("NW 02").Name);

        var duplicate = result.ProblemWith(ProblemCodes.DuplicateKey);
        Assert.Equal([2, 4], duplicate.Related.Select(r => r.Row!.Value));
        Assert.Equal(5, result.ProblemWith(ProblemCodes.Skipped).Source!.Row);
        Assert.Equal(3, result.Snapshot.Items.Count);
    }

    [Fact]
    public void A_quote_that_is_never_closed_is_an_error_because_it_swallows_rows()
    {
        var text = "PRODUCT CODE;DESCRIPTION;PRICE (USD)\nNW-01;\"Aria;325\nNW-02;Bora;355\nNW-03;Cove;400\n";

        var result = ReadCsv(Csv(text), Profile(columns: PriceColumns));

        var error = result.ProblemWith(TabularProblemCodes.MalformedField);
        Assert.Equal((ProblemSeverity.Error, 2), (error.Severity, error.Source!.Row!.Value));
        Assert.Contains("is never closed", error.Message, StringComparison.Ordinal);

        // The swallowed row is short of its price column, so it is not read either.
        Assert.Equal(2, result.ProblemWith(TabularProblemCodes.FieldCount).Source!.Row);
        Assert.Empty(result.Snapshot.Items);
    }

    [Fact]
    public void Missing_columns_and_short_files_are_layout_errors()
    {
        var missing = ReadCsv(Csv("PRODUCT CODE;PRICE\nNW-01;325\n"), Profile("\"delimiter\": \";\",", PriceColumns));
        Assert.Equal(2, missing.Errors.Count());
        Assert.All(missing.Errors, e => Assert.Equal(ProblemCodes.LayoutMismatch, e.Code));
        Assert.DoesNotContain(missing.Problems, p => p.Severity == ProblemSeverity.Info);

        var shortFile = ReadCsv(Csv("PRODUCT CODE;DESCRIPTION;PRICE (USD)\n"), Profile("\"headerRow\": 4,", PriceColumns));
        Assert.Contains("Header row 4 is below the last row (1) of northwind.csv", Assert.Single(shortFile.Errors).Message, StringComparison.Ordinal);

        var headerOnly = ReadCsv(Csv("PRODUCT CODE;DESCRIPTION;PRICE (USD)\n\n"), Profile(columns: PriceColumns));
        Assert.Contains("No items were read", Assert.Single(headerOnly.Errors).Message, StringComparison.Ordinal);
    }

    private const string ColorColumns = """{ "code": "CODE", "name": "NAME", "prices": { "List": "PRICE" }, "attributes": { "Color": "COLOR" } }""";

    [Fact]
    public void A_row_with_more_fields_than_the_header_is_an_error_and_not_read()
    {
        // An unquoted "1,250.00" splits into two fields and shifts every column after it.
        var text = "CODE,NAME,PRICE,COLOR\nA-1,Desk,1,250.00,Black\nA-2,Chair,310.00,Grey\n";

        var result = ReadCsv(Csv(text), Profile(columns: ColorColumns));

        var error = Assert.Single(result.Errors);
        Assert.Equal((TabularProblemCodes.FieldCount, 2, "A 1"), (error.Code, error.Source!.Row!.Value, error.Key));
        Assert.Contains("5 fields", error.Message, StringComparison.Ordinal);
        Assert.Contains("header row 1 has 4", error.Message, StringComparison.Ordinal);
        Assert.Equal("A-1,Desk,1,250.00,Black", error.Source.RawText);
        Assert.Equal("A 2", Assert.Single(result.Snapshot.Items).Key);
    }

    [Fact]
    public void A_row_with_fewer_fields_than_the_header_is_an_error_and_not_read()
    {
        // A field missing in the middle shifts the columns after it to the left; the reader cannot tell where.
        var text = "CODE;NAME;COLOR;PRICE\nA-1;Desk;250,00\nA-2;Chair;Grey;310,00\n";

        var result = ReadCsv(Csv(text), Profile(columns: ColorColumns));

        var error = Assert.Single(result.Errors);
        Assert.Equal((TabularProblemCodes.FieldCount, 2), (error.Code, error.Source!.Row!.Value));
        Assert.Contains("3 fields", error.Message, StringComparison.Ordinal);
        Assert.Equal("A 2", Assert.Single(result.Snapshot.Items).Key);
    }

    [Fact]
    public void Trailing_empty_fields_and_unnamed_trailing_header_columns_do_not_count()
    {
        var text = "CODE;NAME;PRICE;COLOR;\nA-1;Desk;250,00;Black;;\nA-2;Chair;310,00;Grey\n;;;;;;\n";

        var result = ReadCsv(Csv(text), Profile(columns: ColorColumns));

        Assert.Empty(result.Problems);
        Assert.Equal(["A 1", "A 2"], result.Snapshot.Items.Select(i => i.Key));
    }

    [Fact]
    public void Skipped_rows_are_not_checked_for_their_field_count()
    {
        var text = "CODE;NAME;PRICE;COLOR\nA-1;Desk;250,00;Black\n* Prices exclude VAT; delivery; assembly; packaging; and insurance\n";

        var result = ReadCsv(Csv(text), Profile("\"skip\": [ \"^\\\\*\" ],", ColorColumns));

        Assert.Equal(ProblemCodes.Skipped, Assert.Single(result.Problems).Code);
        Assert.Equal("A 1", Assert.Single(result.Snapshot.Items).Key);
    }

    [Fact]
    public void Plain_spaces_in_prices_need_the_profile_opt_in_and_never_join_two_numbers()
    {
        var text = "PRODUCT CODE;DESCRIPTION;PRICE (USD)\nNW-01;Aria;1 250,00\nNW-02;Bora;310 320\n";

        var strict = ReadCsv(Csv(text), Profile(columns: PriceColumns));
        Assert.Equal([2, 3], strict.Errors.Where(e => e.Code == ProblemCodes.InvalidPrice).Select(e => e.Source!.Row!.Value));
        Assert.Contains("spaceThousands", strict.Errors.First().Message, StringComparison.Ordinal);

        var optedIn = ReadCsv(Csv(text), Profile("\"spaceThousands\": true,", PriceColumns));
        Assert.Equal(1250m, optedIn.Item("NW 01").Prices["List"]);
        Assert.Equal(3, Assert.Single(optedIn.Errors, e => e.Code == ProblemCodes.InvalidPrice).Source!.Row);
    }
}
