using CatalogEngine.Readers.Tabular;
using CatalogEngine.Reading;

namespace CatalogEngine.Readers;

// Tabular readers: ClosedXML for workbooks, CsvHelper for delimited text. Both share TabularBinder.
public static partial class ReaderFactory
{
    private static ICatalogReader CreateSpreadsheetReader() => new ExcelReader();

    private static ICatalogReader CreateDelimitedReader() => new CsvReader();
}
