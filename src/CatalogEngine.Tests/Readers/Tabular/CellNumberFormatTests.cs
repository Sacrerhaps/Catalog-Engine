using CatalogEngine.Readers.Tabular;
using CatalogEngine.Reading;
using ClosedXML.Excel;
using static CatalogEngine.Tests.Readers.Tabular.TabularTestKit;

namespace CatalogEngine.Tests.Readers.Tabular;

public class CellNumberFormatTests
{
    private const string PriceColumns = """{ "code": "PRODUCT CODE", "prices": { "List": "PRICE" } }""";

    [Theory]
    [InlineData("General", "General", null, null)]
    [InlineData("0", "Fixed", 0, null)]
    [InlineData("#,##0.00", "Fixed", 2, null)]
    [InlineData("#,##0.000_);[Red](#,##0.000)", "Fixed", 3, null)]
    [InlineData("#,##0.00 [$€-407]", "Fixed", 2, "EUR")]
    [InlineData("[$€-1809]#,##0.00", "Fixed", 2, "EUR")]
    [InlineData("\"₺\"#,##0.00", "Fixed", 2, "TRY")]
    [InlineData("#,##0.00\\ \"TL\"", "Fixed", 2, "TRY")]
    [InlineData("#,##0.00 [$TL-41F]", "Fixed", 2, "TRY")]
    [InlineData("[$USD] #,##0.00", "Fixed", 2, "USD")]
    [InlineData("#,##0.00 \"USD\"", "Fixed", 2, "USD")]
    [InlineData("\\$#,##0", "Fixed", 0, "USD")]
    [InlineData("$#,##0.00", "Fixed", 2, "USD")]
    [InlineData("[$$-C09]#,##0.00", "Fixed", 2, "AUD")]
    [InlineData("[$kr-41D] #,##0.00", "Fixed", 2, "SEK")]
    [InlineData("_-* #,##0.00 \"€\"_-;-* #,##0.00 \"€\"_-;_-* \"-\"?? \"€\"_-;_-@_-", "Fixed", 2, "EUR")]
    [InlineData("#,##0.00 \"adet\"", "Fixed", 2, null)]
    [InlineData("#,##0 \"+KDV\"", "Fixed", 0, null)]
    [InlineData("[Blue][>=1000]#,##0;0.0", "Fixed", 0, null)]
    [InlineData("0%", "Percent", 0, null)]
    [InlineData("0.00%", "Percent", 2, null)]
    [InlineData("yyyy", "DateTime", null, null)]
    [InlineData("[$-41F]dd.mm.yyyy", "DateTime", null, null)]
    [InlineData("[h]:mm", "DateTime", null, null)]
    [InlineData("h:mm AM/PM", "DateTime", null, null)]
    [InlineData("0.00E+00", "General", null, null)]
    [InlineData("# ?/?", "General", null, null)]
    [InlineData("@", "General", null, null)]
    public void Custom_formats_reveal_kind_decimals_and_currency(string code, string kind, int? decimals, string? currency)
    {
        var format = CellNumberFormat.Parse(code);

        Assert.Equal((kind, decimals, currency), (format.Kind.ToString(), format.Decimals, format.Currency));
        Assert.Null(format.CurrencyProblem);
        Assert.False(format.LocalCurrency);
    }

    [Theory]
    [InlineData("#,##0.00 \"€\";-#,##0.00 \"$\"", "both EUR and USD")]
    [InlineData("#,##0.00 \"¤\"", "'¤'")]
    [InlineData("[$Fr.-100C] #,##0.00", "'Fr.'")]
    public void Currencies_that_cannot_be_identified_are_problems(string code, string expected)
    {
        var format = CellNumberFormat.Parse(code);

        Assert.Null(format.Currency);
        Assert.Contains(expected, format.CurrencyProblem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("#,##0.00 \"EURO\"", "EUR")]
    [InlineData("#,##0.00 \"Euro\"", "EUR")]
    [InlineData("#,##0.00 \"euros\"", "EUR")]
    [InlineData("#,##0.00 \"Avro\"", "EUR")]
    [InlineData("[$Euro-407] #,##0.00", "EUR")]
    [InlineData("#,##0.00 \"Türk Lirası\"", "TRY")]
    [InlineData("#,##0.00 \"lira\"", "TRY")]
    [InlineData("#,##0.00 \"Sterlin\"", "GBP")]
    [InlineData("#,##0.00 \"руб.\"", "RUB")]
    [InlineData("#,##0.00 \"Yen\"", "JPY")]
    [InlineData("\"$\"#,##0.00;-#,##0.00 \"Dollar\"", "USD")]  // the symbol settles which dollar
    public void Currencies_written_as_words_are_recognised(string code, string currency)
    {
        var format = CellNumberFormat.Parse(code);

        Assert.Equal(currency, format.Currency);
        Assert.Null(format.CurrencyProblem);
    }

    [Theory]
    [InlineData("#,##0.00 \"Dolar\"", "USD", "CAD")]
    [InlineData("#,##0.00 \"Dollars\"", "USD", "AUD")]
    [InlineData("#,##0.00 \"Franken\"", "CHF", "XOF")]
    public void A_word_shared_by_several_currencies_names_all_of_them(string code, string one, string other)
    {
        var format = CellNumberFormat.Parse(code);

        Assert.Null(format.Currency);
        Assert.Null(format.CurrencyProblem);
        Assert.Contains(one, format.CurrencyCodes);
        Assert.Contains(other, format.CurrencyCodes);
        Assert.DoesNotContain("TRY", format.CurrencyCodes);
    }

    [Theory]
    [InlineData("#,##0 \"kuruş\"", "'kuruş'")]
    [InlineData("0 \"cents\"", "'cents'")]
    [InlineData("#,##0.00 \"€\";-#,##0.00 \"Dolar\"", "both Dolar and EUR")]
    public void Minor_units_and_contradicting_words_are_problems(string code, string expected)
    {
        var format = CellNumberFormat.Parse(code);

        Assert.Empty(format.CurrencyCodes);
        Assert.Contains(expected, format.CurrencyProblem, StringComparison.Ordinal);
    }

    [Fact]
    public void A_price_whose_format_names_another_currency_in_words_is_an_error()
    {
        // Each cell stores 1250; only the format says which currency the supplier meant.
        string[] formats = ["#,##0.00 \"EURO\"", "#,##0.00 \"Euro\"", "#,##0.00 \"Dolar\"", "#,##0.00 \"Avro\"", "#,##0.00 \"Türk Lirası\"", "#,##0.00 \"TL\"", "#,##0 \"kuruş\""];
        var document = Workbook(w =>
        {
            var sheet = w.AddWorksheet("Price List");
            object?[][] rows = [["PRODUCT CODE", "PRICE"], .. formats.Select((_, i) => new object?[] { $"NW-0{i + 1}", 1250 })];
            Fill(sheet, 1, rows);
            for (var i = 0; i < formats.Length; i++)
            {
                sheet.Cell(i + 2, 2).Style.NumberFormat.Format = formats[i];
            }
        });

        var result = ReadExcel(document, Profile(columns: PriceColumns, currency: "TRY"));

        var errors = result.Errors.ToList();
        Assert.Equal([2, 3, 4, 5, 8], errors.Select(e => e.Source!.Row!.Value));
        Assert.All(errors, e => Assert.Equal(ProblemCodes.CurrencyMismatch, e.Code));
        Assert.Contains("is formatted in EURO (EUR)", errors[0].Message, StringComparison.Ordinal);
        Assert.Contains("is formatted in Dolar (", errors[2].Message, StringComparison.Ordinal);
        Assert.Contains("minor unit", errors[4].Message, StringComparison.Ordinal);
        Assert.Equal(1250m, result.Item("NW 05").Prices["List"]);
        Assert.Equal(1250m, result.Item("NW 06").Prices["List"]);
    }

    [Fact]
    public void A_word_shared_by_several_currencies_accepts_any_of_them()
    {
        var document = Workbook(w =>
        {
            var sheet = w.AddWorksheet("Price List");
            Fill(sheet, 1, ["PRODUCT CODE", "PRICE"], ["NW-01", 1250]);
            sheet.Cell("B2").Style.NumberFormat.Format = "#,##0.00 \"Dollars\"";
        });

        var canadian = ReadExcel(document, Profile(columns: PriceColumns, currency: "CAD"));

        Assert.Empty(canadian.Errors);
        Assert.Equal(1250m, canadian.Item("NW 01").Prices["List"]);
    }

    [Theory]
    [InlineData(0, "General", null, false)]
    [InlineData(2, "Fixed", 2, false)]
    [InlineData(4, "Fixed", 2, false)]
    [InlineData(7, "Fixed", 2, true)]
    [InlineData(42, "Fixed", 0, true)]
    [InlineData(9, "Percent", 0, false)]
    [InlineData(10, "Percent", 2, false)]
    [InlineData(14, "DateTime", null, false)]
    [InlineData(46, "DateTime", null, false)]
    [InlineData(11, "General", null, false)]
    public void Built_in_formats_are_known_by_id(int id, string kind, int? decimals, bool localCurrency)
    {
        var format = CellNumberFormat.FromBuiltIn(id);

        Assert.Equal((kind, decimals, localCurrency), (format.Kind.ToString(), format.Decimals, format.LocalCurrency));
        Assert.Null(format.Currency);
    }

    [Fact]
    public void A_price_formatted_in_another_currency_is_an_error()
    {
        var document = Workbook(w =>
        {
            var sheet = w.AddWorksheet("Price List");
            Fill(sheet, 1, ["PRODUCT CODE", "PRICE"], ["NW-01", 1250], ["NW-02", 1300], ["NW-03", 1400], ["NW-04", 1500]);
            sheet.Cell("B2").Style.NumberFormat.Format = "#,##0.00 [$€-407]";
            sheet.Cell("B3").Style.NumberFormat.Format = "\"₺\"#,##0.00";
            sheet.Cell("B4").Style.NumberFormat.Format = "#,##0.00 \"€\";-#,##0.00 \"$\"";
        });

        var result = ReadExcel(document, Profile(columns: PriceColumns, currency: "TRY"));

        var errors = result.Errors.ToList();
        Assert.Equal([(ProblemCodes.CurrencyMismatch, 2), (ProblemCodes.CurrencyMismatch, 4)], errors.Select(e => (e.Code, e.Source!.Row!.Value)));
        Assert.Contains("is formatted in EUR ('#,##0.00 [$€-407]'), but the profile reads TRY", errors[0].Message, StringComparison.Ordinal);
        Assert.Contains("both EUR and USD", errors[1].Message, StringComparison.Ordinal);
        Assert.Empty(result.Item("NW 01").Prices);
        Assert.Equal(1300m, result.Item("NW 02").Prices["List"]);
        Assert.Equal(1500m, result.Item("NW 04").Prices["List"]);
    }

    [Fact]
    public void Excel_and_csv_agree_on_a_currency_mismatch()
    {
        var workbook = Workbook(w =>
        {
            var sheet = w.AddWorksheet("Price List");
            Fill(sheet, 1, ["PRODUCT CODE", "PRICE"], ["NW-01", 1250]);
            sheet.Cell("B2").Style.NumberFormat.Format = "#,##0.00 [$€-407]";
        });
        var profile = Profile(columns: PriceColumns, currency: "TRY");

        var excel = ReadExcel(workbook, profile);
        var csv = ReadCsv(Csv("PRODUCT CODE;PRICE\nNW-01;1.250,00 €\n"), profile);

        Assert.Equal(ProblemCodes.CurrencyMismatch, Assert.Single(excel.Errors).Code);
        Assert.Equal(ProblemCodes.CurrencyMismatch, Assert.Single(csv.Errors).Code);
    }

    [Fact]
    public void Percent_and_date_formats_are_not_prices()
    {
        var document = Workbook(w =>
        {
            var sheet = w.AddWorksheet("Price List");
            Fill(sheet, 1, ["PRODUCT CODE", "PRICE"], ["NW-01", 0.5], ["NW-02", 0.125], ["NW-03", 46000], ["NW-04", 46000], ["NW-05", 310]);
            sheet.Cell("B2").Style.NumberFormat.NumberFormatId = 9;
            sheet.Cell("B3").Style.NumberFormat.Format = "0.0%";
            sheet.Cell("B4").Style.NumberFormat.Format = "yyyy";
            sheet.Cell("B5").Style.NumberFormat.NumberFormatId = 14;
        });

        var result = ReadExcel(document, Profile(columns: PriceColumns));

        var errors = result.Errors.ToList();
        Assert.Equal([2, 3, 4, 5], errors.Select(e => e.Source!.Row!.Value));
        Assert.All(errors, e => Assert.Equal(ProblemCodes.InvalidPrice, e.Code));
        Assert.Equal("Row 2, column B 'PRICE': '50%' is formatted as a percentage ('0%'), not a price.", errors[0].Message);
        Assert.Contains("formatted as a date or time ('yyyy')", errors[2].Message, StringComparison.Ordinal);
        Assert.Empty(result.Item("NW 01").Prices);
        Assert.Empty(result.Item("NW 03").Prices);
        Assert.Equal(310m, result.Item("NW 05").Prices["List"]);
    }

    [Fact]
    public void Prices_are_read_as_displayed_and_the_rounding_is_reported()
    {
        var bytes = WorkbookBytes(w =>
        {
            var sheet = w.AddWorksheet("Price List");
            Fill(
                sheet,
                1,
                ["PRODUCT CODE", "PRICE", "BASE"],
                ["NW-01", "=C2*1.07", 740.218359682068],
                ["NW-02", 0.1 + 0.2, null],
                ["NW-03", 1250.75, null],
                ["NW-04", 99.999, null]);
            sheet.Cell("B2").Style.NumberFormat.Format = "#,##0.00";
            sheet.Cell("B4").Style.NumberFormat.Format = "#,##0.00";
            sheet.Cell("B5").Style.NumberFormat.Format = "#,##0.00";
        });

        // The formula's stored result carries 15 significant digits while the cell shows 792.03.
        var document = SourceDocument.FromBytes(ReplaceStoredResult(bytes, "B2", "792.033644859813"), "northwind.xlsx");
        var result = ReadExcel(document, Profile(columns: PriceColumns));

        Assert.Equal(792.03m, result.Item("NW 01").Prices["List"]);
        Assert.Equal(0.3m, result.Item("NW 02").Prices["List"]);
        Assert.Equal(1250.75m, result.Item("NW 03").Prices["List"]);
        Assert.Equal(100m, result.Item("NW 04").Prices["List"]);

        var info = Assert.Single(result.Problems);
        Assert.Equal((ProblemSeverity.Info, TabularProblemCodes.PriceRounded), (info.Severity, info.Code));
        Assert.StartsWith("2 price cell(s)", info.Message, StringComparison.Ordinal);
        Assert.Contains("B2 792.033644859813 → 792.03", info.Message, StringComparison.Ordinal);
        Assert.Contains("B5 99.999 → 100", info.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("#,##0", 1250.4, "1250", "B2 1250.4 → 1250")]
    [InlineData("General", 1234.5678, "1234.57", "B2 1234.5678 → 1234.57")]
    public void Roundings_that_change_the_price_on_screen_are_warnings(string format, double stored, string expected, string example)
    {
        var document = Workbook(w =>
        {
            var sheet = w.AddWorksheet("Price List");
            Fill(sheet, 1, ["PRODUCT CODE", "PRICE"], ["NW-01", stored]);
            sheet.Cell("B2").Style.NumberFormat.Format = format;
        });

        var result = ReadExcel(document, Profile(columns: PriceColumns));

        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), result.Item("NW 01").Prices["List"]);
        var warning = Assert.Single(result.Problems);
        Assert.Equal((ProblemSeverity.Warning, TabularProblemCodes.PriceRounded), (warning.Severity, warning.Code));
        Assert.Contains(example, warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void General_prices_round_to_the_minor_unit_of_the_profile_currency()
    {
        var document = Workbook(w => Fill(w.AddWorksheet("Price List"), 1, ["PRODUCT CODE", "PRICE"], ["NW-01", 1250.6], ["NW-02", 0.1255]));

        var yen = ReadExcel(document, Profile(columns: PriceColumns, currency: "JPY"));
        var dinar = ReadExcel(document, Profile(columns: PriceColumns, currency: "KWD"));

        Assert.Equal(1251m, yen.Item("NW 01").Prices["List"]);
        Assert.Equal(1250.6m, dinar.Item("NW 01").Prices["List"]);
        Assert.Equal(0.126m, dinar.Item("NW 02").Prices["List"]);
    }

    [Fact]
    public void Built_in_currency_formats_cannot_be_checked_and_are_reported()
    {
        var document = Workbook(w =>
        {
            var sheet = w.AddWorksheet("Price List");
            Fill(sheet, 1, ["PRODUCT CODE", "PRICE"], ["NW-01", 1250], ["NW-02", 1300]);
            sheet.Cell("B2").Style.NumberFormat.NumberFormatId = 7;
            sheet.Cell("B3").Style.NumberFormat.NumberFormatId = 8;
        });

        var result = ReadExcel(document, Profile(columns: PriceColumns, currency: "TRY"));

        Assert.Equal(1250m, result.Item("NW 01").Prices["List"]);
        var warning = Assert.Single(result.Problems);
        Assert.Equal((ProblemSeverity.Warning, TabularProblemCodes.CurrencyUnchecked), (warning.Severity, warning.Code));
        Assert.StartsWith("2 price cell(s) use a built-in currency format", warning.Message, StringComparison.Ordinal);
        Assert.Contains("B2, B3", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Text_columns_keep_the_displayed_text_whatever_the_format()
    {
        var document = Workbook(w =>
        {
            var sheet = w.AddWorksheet("Price List");
            Fill(sheet, 1, ["PRODUCT CODE", "NAME", "PRICE"], ["NW-01", 0.5, 10]);
            sheet.Cell("B2").Style.NumberFormat.NumberFormatId = 9;
        });

        var result = ReadExcel(document, Profile(columns: """{ "code": "PRODUCT CODE", "name": "NAME", "prices": { "List": "PRICE" } }"""));

        Assert.Empty(result.Problems);
        Assert.Equal("50%", result.Item("NW 01").Name);
    }
}
