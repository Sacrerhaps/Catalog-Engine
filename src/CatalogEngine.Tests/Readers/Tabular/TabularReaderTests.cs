using CatalogEngine.Cli;
using CatalogEngine.Readers;
using CatalogEngine.Tests.Support;

namespace CatalogEngine.Tests.Readers.Tabular;

// Placeholder for the Excel (ClosedXML) and CSV (CsvHelper) reader tests: synthetic workbooks built with ClosedXML
// inside the tests, synthetic CSV text. These assertions are a tripwire; replace them when the readers land.
public class TabularReaderTests
{
    [Theory]
    [InlineData("northwind-2026.xlsx", "Excel")]
    [InlineData("northwind-2026.XLSM", "Excel")]
    [InlineData("northwind-2026.csv", "CSV")]
    [InlineData("northwind-2026.tsv", "CSV")]
    public void Tabular_readers_are_not_implemented_yet(string file, string reader)
    {
        var error = Assert.Throws<NotImplementedException>(() => ReaderFactory.Create(ReaderFactoryTests.Tabular, file));
        Assert.Contains(reader, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_read_command_reports_the_missing_reader()
    {
        using var temp = new TempDirectory();
        using var stderr = new StringWriter();

        var code = CliApp.Run(
            ["read", RepoPaths.Combine("samples", "northwind-2026.csv"), "--profile", RepoPaths.Combine("samples", "profiles", "northwind-csv.json"), "-o", temp.File("snapshot.json")],
            TextWriter.Null,
            stderr);

        Assert.Equal(CliApp.NotImplemented, code);
        Assert.Contains("CSV reader is not implemented yet", stderr.ToString(), StringComparison.Ordinal);
    }
}
