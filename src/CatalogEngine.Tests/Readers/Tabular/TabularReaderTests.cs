using CatalogEngine.Cli;
using CatalogEngine.Readers;
using CatalogEngine.Readers.Tabular;
using CatalogEngine.Tests.Support;

namespace CatalogEngine.Tests.Readers.Tabular;

/// <summary>Registration, header matching and the CLI path shared by both tabular readers.</summary>
public sealed class TabularReaderTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Theory]
    [InlineData("northwind-2026.xlsx", typeof(ExcelReader))]
    [InlineData("northwind-2026.XLSM", typeof(ExcelReader))]
    [InlineData("northwind-2026.csv", typeof(CsvReader))]
    [InlineData("northwind-2026.tsv", typeof(CsvReader))]
    [InlineData("northwind-2026.txt", typeof(CsvReader))]
    public void The_factory_picks_the_reader_by_extension(string file, Type reader) =>
        Assert.IsType(reader, ReaderFactory.Create(ReaderFactoryTests.Tabular, file));

    [Theory]
    [InlineData("ÜRÜN KODU", "urun kodu")]
    [InlineData("FİYAT (₺)", "Fiyat  (₺)")]
    [InlineData("PRICE\n(USD)", " price (usd) ")]
    [InlineData("Açıklama", "ACIKLAMA")]
    public void Headers_match_across_case_whitespace_and_turkish_letters(string inSource, string inProfile) =>
        Assert.Equal(HeaderText.Normalize(inSource), HeaderText.Normalize(inProfile));

    [Theory]
    [InlineData(0, "A")]
    [InlineData(25, "Z")]
    [InlineData(26, "AA")]
    [InlineData(701, "ZZ")]
    [InlineData(702, "AAA")]
    public void Columns_are_named_like_spreadsheet_columns(int index, string name) =>
        Assert.Equal(name, HeaderText.ColumnName(index));

    [Fact]
    public void The_read_command_writes_a_snapshot_and_reports_problems()
    {
        var csv = _temp.File("list.csv");
        File.WriteAllText(csv, "PRODUCT CODE;PRICE\nNW-01;310\nNW-02;oops\n");
        var profile = _temp.File("profile.json");
        File.WriteAllText(profile, """{ "kind": "tabular", "name": "t", "currency": "USD", "columns": { "code": "PRODUCT CODE", "prices": { "List": "PRICE" } } }""");
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var code = CliApp.Run(["read", csv, "--profile", profile, "-o", _temp.File("snapshot.json")], stdout, stderr);

        Assert.Equal(CliApp.Refused, code);
        Assert.Contains("Read 2 item(s) from list.csv", stdout.ToString(), StringComparison.Ordinal);
        Assert.Contains("ERROR invalid-price: Row 3, column B 'PRICE': 'oops' is not a price", stderr.ToString(), StringComparison.Ordinal);
        Assert.Equal(2, CatalogJson.ReadSnapshot(_temp.File("snapshot.json")).Items.Count);

        File.WriteAllText(csv, "PRODUCT CODE;PRICE\nNW-01;310\n");
        Assert.Equal(CliApp.Success, CliApp.Run(["read", csv, "--profile", profile, "-o", _temp.File("snapshot.json")], TextWriter.Null, TextWriter.Null));
    }
}
