using CatalogEngine.Profiles;
using CatalogEngine.Readers;
using CatalogEngine.Readers.Pdf;
using CatalogEngine.Readers.Tabular;

namespace CatalogEngine.Tests.Readers;

public class ReaderFactoryTests
{
    internal static readonly TabularProfile Tabular = (TabularProfile)ProfileLoader.Parse("""
        { "kind": "tabular", "name": "northwind", "currency": "USD", "columns": { "code": "CODE", "prices": { "List": "PRICE" } } }
        """);

    internal static readonly PdfProfile Pdf = (PdfProfile)ProfileLoader.Parse("""
        { "kind": "pdf", "name": "northwind-pdf", "currency": "USD",
          "row": { "pattern": "^(?<code>NW \\d+) (?<p>\\S+)$", "prices": { "p": "List" } } }
        """);

    [Theory]
    [InlineData("list.xlsx", typeof(ExcelReader))]
    [InlineData("LIST.XLSM", typeof(ExcelReader))]
    [InlineData("list.csv", typeof(CsvReader))]
    [InlineData("list.tsv", typeof(CsvReader))]
    [InlineData("list.txt", typeof(CsvReader))]
    public void Tabular_profiles_pick_the_reader_by_extension(string file, Type reader) =>
        Assert.IsType(reader, ReaderFactory.Create(Tabular, file));

    [Theory]
    [InlineData("list.pdf")]
    [InlineData("List.PDF")]
    public void Pdf_profiles_read_pdf_files(string file) =>
        Assert.IsType<PdfReader>(ReaderFactory.Create(Pdf, file));

    [Theory]
    [InlineData("list.pdf", "pdf")]
    [InlineData("list.docx", "docx")]
    public void Tabular_profiles_refuse_non_tabular_files(string file, string extension)
    {
        var error = Assert.Throws<CatalogEngineException>(() => ReaderFactory.Create(Tabular, file));
        Assert.Contains($"not '.{extension}'", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("list.xlsx")]
    [InlineData("list.csv")]
    public void Pdf_profiles_refuse_non_pdf_files(string file) =>
        Assert.Throws<CatalogEngineException>(() => ReaderFactory.Create(Pdf, file));
}
